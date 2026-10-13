using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FmpReader
{
    public sealed partial class FmpFile : IDisposable
    {
        private static readonly byte[] Magick =
        {
            0x00, 0x01, 0x00, 0x00, 0x00, 0x02, 0x00, 0x01, 0x00, 0x05, 0x00, 0x02, 0x00, 0x02, 0xC0,
        };

        private static readonly byte[] HbamEncrypted = { (byte)'H', (byte)'B', (byte)'A', (byte)'M', (byte)'e' };

        private static readonly byte[] Hbam7 = { (byte)'H', (byte)'B', (byte)'A', (byte)'M', (byte)'7' };

        private TextWriter _diagnostics = TextWriter.Null;

        internal FmpFile()
        {
        }

        public string FileName { get; internal set; } = "";

        public string VersionString { get; internal set; } = "";

        public string VersionDateString { get; internal set; } = "";

        public int VersionNum { get; internal set; }

        public long FileSize { get; internal set; }

        public int SectorSize { get; internal set; }

        public int SectorHeadLen { get; internal set; }

        public int PrevSectorOffset { get; internal set; }

        public int NextSectorOffset { get; internal set; }

        public byte XorMask { get; internal set; }

        // The live path of the current walk; entries at or above PathLevel are null or stale.
        internal List<ByteSlice?> Path { get; } = new List<ByteSlice?>();

        internal int PathLevel { get; set; }

        // The sectors after the header, read one block per call by 1-based id.
        internal IBlockSource? BlockSource { get; set; }

        internal int BlockCount => BlockSource?.Count ?? 0;

        // The first leaf's id once a scan has found it; null until then.
        private int? _firstLeafBlock;

        // Per block id - 1, set when a parse failed after producing chunks; null until the first such failure.
        internal bool[]? PartialParseKept { get; private set; }

        private bool _disposed;

        // The leaves of the first complete walk in chain order, each with the key range its chunks present; null until a walk keeps one.
        internal LeafMap? Map { get; private set; }

        // Per leaf in chain order: its id and the least and greatest key of its keyed chunks, or MaxValue and MinValue when it has none.
        internal sealed class LeafMap
        {
            public int Count;
            public readonly int[] Ids;
            public readonly long[] MinKey;
            public readonly long[] MaxKey;

            public LeafMap(int blockCount)
            {
                Ids = new int[blockCount];
                MinKey = new long[blockCount];
                MaxKey = new long[blockCount];
            }
        }

        /// <summary>The locale value text is parsed with, resolved once by Open.</summary>
        public FmpLocale Locale { get; internal set; } = FmpLocale.Default;

        /// <summary>Whether Locale came from the file, the caller's default, or FmpLocale.Default.</summary>
        public FmpLocaleSource LocaleSource { get; internal set; } = FmpLocaleSource.Default;

        /// <summary>How number text converts, set once by Open from the options.</summary>
        public FmpNumberParsing NumberParsing { get; internal set; } = FmpNumberParsing.Strict;

        // Selects the fmptools-compatible text decode for names and values; read at each decode, and never touches the B1 flags.
        internal bool FmptoolsCompatibleText { get; set; }

        // The C library's name buffer size, which compat mode keeps names within.
        internal const int CompatNameSize = 64;

        // Upper bound on table and column indexes read from the file; larger values are corrupt input.
        internal const int MaxIndex = 100000;

        public TextWriter Diagnostics
        {
            get => _diagnostics;
            set => _diagnostics = value ?? TextWriter.Null;
        }

        // Decodes buf[offset, offset + maxLen) as ASCII up to the first NUL.
        private static string AsciiCString(byte[] buf, int offset, int maxLen)
        {
            int len = 0;
            while (len < maxLen && buf[offset + len] != 0)
                len++;
            return Encoding.ASCII.GetString(buf, offset, len);
        }

        private static bool BytesEqual(byte[] buf, int offset, byte[] expected)
        {
            for (int i = 0; i < expected.Length; i++)
            {
                if (buf[offset + i] != expected[i])
                    return false;
            }
            return true;
        }

        // Fills buffer from stream; false when EOF or an I/O error comes first, like a zero-count fread of one element.
        internal static bool ReadFully(Stream stream, byte[] buffer)
        {
            int total = 0;
            try
            {
                while (total < buffer.Length)
                {
                    int n = stream.Read(buffer, total, buffer.Length - total);
                    if (n == 0)
                        return false;
                    total += n;
                }
            }
            // NotSupportedException is a non-readable stream, where C's fread returns 0.
            catch (Exception e) when (e is IOException || e is NotSupportedException)
            {
                return false;
            }
            return true;
        }

        // Reads the 1024-byte header, sets the HBAM7 sector layout, and leaves stream at the first block.
        internal FmpError ReadHeader(Stream stream)
        {
            var buf = new byte[1024];
            if (!ReadFully(stream, buf))
                return FmpError.Read;

            if (!BytesEqual(buf, 0, Magick))
                return FmpError.BadMagicNumber;

            if (BytesEqual(buf, 15, HbamEncrypted))
                return FmpError.EncryptedFile;

            if (!BytesEqual(buf, 15, Hbam7))
                return FmpError.UnsupportedFormat;

            SectorSize = 4096;
            XorMask = 0x5A;
            PrevSectorOffset = 4;
            NextSectorOffset = 8;
            SectorHeadLen = 20;
            VersionNum = buf[521] == 0x1E ? 12 : 7;

            VersionDateString = AsciiCString(buf, 531, 7);
            // Equals C: len = buf[541]; if (len >= 10) len = 9;
            VersionString = AsciiCString(buf, 542, Math.Min((int)buf[541], 9));

            // Skips the throwaway sector after the header; C ignores fseek's return value.
            try
            {
                stream.Seek(SectorSize, SeekOrigin.Begin);
            }
            // A seek failure leaves the stream where it is, as a failed fseek does.
            catch (Exception e) when (e is IOException || e is NotSupportedException)
            {
            }

            return FmpError.Ok;
        }

        // Decodes a 1- to 4-byte path integer; null and other lengths yield 0.
        internal static long PathValue(ByteSlice? path)
        {
            if (path is not ByteSlice p)
                return 0;
            return p.Length switch
            {
                1 => p[0],
                2 => 0x80 + ((p[0] & 0x7F) << 8) + p[1],
                // BUG(port) B11: the C drops p[0]; from 0xC0 both text modes decode in full, below it they keep the C's 0x80 + (p[1] << 8) + p[2].
                // TODO(port): p[0] below 0xC0 is seen only as 0x80 (fmp12-cust-09 column paths that are 128 + p[2]) (A94).
                3 => p[0] >= 0xC0 ? 0x4080 + ((p[0] & 0x3F) << 16) + (p[1] << 8) + p[2] : 0x80 + (p[1] << 8) + p[2],
                // BUG(port) B11: the C yields 0 for a 4-byte path; both text modes continue the 1-3 byte scheme (record ids past 0x40407F).
                4 => 0x404080 + ((p[0] & 0x1F) << 24) + (p[1] << 16) + (p[2] << 8) + p[3],
                _ => 0,
            };
        }

        internal static bool PathIs(ByteSlice? path, long value) => PathValue(path) == value;

        // XORs src and decodes it as SCSU into dst[dstOffset, dstOffset + dstLen); returns the UTF-8 byte count, which excludes compat mode's NUL.
        internal static int Convert(byte xorMask, byte[] dst, int dstOffset, int dstLen, ByteSlice src, bool fmptoolsCompatible)
        {
            // PERF(port): XOR in place over a reusable buffer instead of allocating per call.
            var input = new byte[src.Length];
            for (int i = 0; i < input.Length; i++)
                input[i] = (byte)(xorMask ^ src[i]);

            if (!fmptoolsCompatible)
            {
                Scsu.Decode(new ByteSlice(input, 0, input.Length), dst, dstOffset, dstLen, out int unused, false);
                return dstLen - unused;
            }

            int start = 0;
            // BUG(port) B8: leading ASCII spaces are stripped from every name and value.
            while (start < input.Length && input[start] == 0x20)
                start++;

            Scsu.Decode(new ByteSlice(input, start, input.Length - start), dst, dstOffset, dstLen, out int left, true);

            // Compat output holds no 0x00, so the count is the strlen of the terminated text.
            if (left != 0)
            {
                dst[dstOffset + dstLen - left] = 0;
                return dstLen - left;
            }
            if (dstLen != 0)
            {
                dst[dstOffset + dstLen - 1] = 0;
                return dstLen - 1;
            }
            return 0;
        }

        internal static int TablePathDepth(Chunk chunk) => chunk.PathLevel - 1;

        // True when the chunk sits at depth under a table node (path[0] >= 128) whose path[1] is val.
        internal static bool TablePathMatchStart1(Chunk chunk, int depth, int val) =>
            TablePathDepth(chunk) == depth &&
            chunk.PathValue(0) >= 128 &&
            chunk.PathIs(1, val);

        // True when the chunk sits at depth under a table node (path[0] >= 128) whose path[1..2] are val1, val2.
        internal static bool TablePathMatchStart2(Chunk chunk, int depth, int val1, int val2) =>
            TablePathDepth(chunk) == depth &&
            chunk.PathValue(0) >= 128 &&
            chunk.PathIs(1, val1) &&
            chunk.PathIs(2, val2);

        // The largest p0 a key holds, so every key stays non-negative.
        private const long MaxKeyP0 = 0x7FFFFFFFL;

        // Packs (p0, p1), p0 clamped to 0..MaxKeyP0 and p1 to 0..0xFFFFFFFF, so keys order by p0 then p1.
        internal static long LeafKey(long p0, long p1)
        {
            if (p0 < 0)
                p0 = 0;
            else if (p0 > MaxKeyP0)
                p0 = MaxKeyP0;
            if (p1 < 0)
                p1 = 0;
            else if (p1 > 0xFFFFFFFFL)
                p1 = 0xFFFFFFFFL;
            return (p0 << 32) | p1;
        }

        // Sets key from the chunk's stamped path[0] and path[1]; false when the chunk sits at level 0.
        internal static bool TryChunkKey(Chunk chunk, out long key)
        {
            if (chunk.PathLevel < 1)
            {
                key = 0;
                return false;
            }
            long p0 = chunk.PathValue(0);
            long p1 = chunk.PathLevel >= 2 ? chunk.PathValue(1) : 0;
            key = LeafKey(p0, p1);
            return true;
        }

        // Widens minKey and maxKey to the chunk's key, if it has one.
        private static void FoldChunkKey(Chunk chunk, ref long minKey, ref long maxKey)
        {
            if (!TryChunkKey(chunk, out long key))
                return;
            if (key < minKey)
                minKey = key;
            if (key > maxKey)
                maxKey = key;
        }

        // Stamps the chunk with the current path, applies its push or pop, then runs the handler.
        internal ChunkStatus ProcessChunk(Chunk chunk, ChunkHandler handleChunk)
        {
            StepPath(chunk);
            return handleChunk(chunk);
        }

        // Stamps the chunk with the current path and applies its push or pop.
        private void StepPath(Chunk chunk)
        {
            chunk.Path = Path;
            chunk.PathLevel = PathLevel;
            chunk.VersionNum = (byte)VersionNum;
            if (chunk.Type == ChunkType.PathPop)
            {
                // Clears the popped entry so handlers that look past the current depth see nothing.
                if (PathLevel != 0)
                    Path[--PathLevel] = null;
            }
            else if (chunk.Type == ChunkType.PathPush)
            {
                if (PathLevel < Path.Count)
                    Path[PathLevel] = chunk.Data;
                else
                    Path.Add(chunk.Data);
                PathLevel++;
            }
        }

        // Resets the path and feeds each chunk to the handler until it returns Done or Abort.
        internal FmpError ProcessChunkChain(List<Chunk>? chunks, ChunkHandler handleChunk)
        {
            long minKey = long.MaxValue;
            long maxKey = long.MinValue;
            return ProcessChunkChain(chunks, handleChunk, false, ref minKey, ref maxKey);
        }

        // ProcessChunkChain that, when record is set, folds every chunk's key into minKey and maxKey, stepping the path past a Done without the handler.
        private FmpError ProcessChunkChain(List<Chunk>? chunks, ChunkHandler handleChunk, bool record, ref long minKey, ref long maxKey)
        {
            PathLevel = 0;
            for (int i = 0; i < Path.Count; i++)
                Path[i] = null;

            if (chunks == null)
                return FmpError.Ok;

            bool done = false;
            foreach (var chunk in chunks)
            {
                if (done)
                {
                    StepPath(chunk);
                    FoldChunkKey(chunk, ref minKey, ref maxKey);
                    continue;
                }
                var status = ProcessChunk(chunk, handleChunk);
                if (record)
                    FoldChunkKey(chunk, ref minKey, ref maxKey);
                if (status == ChunkStatus.Abort)
                    return FmpError.UserAborted;
                if (status == ChunkStatus.Done)
                {
                    if (!record)
                        break;
                    done = true;
                }
            }
            return FmpError.Ok;
        }

        // Sets firstLeaf to the lowest id from 2 up of a leaf block with no predecessor, or 2 when there is none; BadSectorCount when a sector cannot be read.
        internal static FmpError FirstLeafBlock(FmpFile file, out int firstLeaf)
        {
            firstLeaf = 2;
            int count = file.BlockCount;
            for (int id = 2; id <= count; id++)
            {
                var block = file.BlockSource!.ReadBlock(id);
                if (block == null)
                    return FmpError.BadSectorCount;
                if (block.Level == 0 && block.PrevId == 0)
                {
                    firstLeaf = id;
                    return FmpError.Ok;
                }
            }
            return FmpError.Ok;
        }

        // True when the parse of block id failed after producing chunks on an earlier walk.
        internal bool IsPartialParseKept(int id) =>
            PartialParseKept != null && id > 0 && id <= PartialParseKept.Length && PartialParseKept[id - 1];

        // Records that the parse of block id failed after producing chunks.
        private void SetPartialParseKept(int id)
        {
            if (PartialParseKept == null)
                PartialParseKept = new bool[BlockCount];
            PartialParseKept[id - 1] = true;
        }

        // Forgets a failed parse of block id, so the next walk reports it again.
        internal void ClearPartialParseKept(int id)
        {
            if (PartialParseKept != null && id > 0 && id <= PartialParseKept.Length)
                PartialParseKept[id - 1] = false;
        }

        // True when the chunk carries part of the text under key of the metadata node at nodeLevel; first marks the first part.
        internal static bool NameChunk(Chunk chunk, int nodeLevel, int key, out bool first)
        {
            first = false;
            if (chunk.PathLevel == nodeLevel)
            {
                if (chunk.Type == ChunkType.FieldRefSimple && chunk.RefSimple == key)
                {
                    first = true;
                    return true;
                }
                return false;
            }
            if (chunk.PathLevel == nodeLevel + 1 && chunk.PathIs(nodeLevel, key))
            {
                if (chunk.Type == ChunkType.FieldRefSimple && chunk.RefSimple >= 1)
                {
                    first = chunk.RefSimple == 1;
                    return true;
                }
                if (chunk.Type == ChunkType.DataSegment && chunk.SegmentIndex >= 1)
                {
                    first = chunk.SegmentIndex == 1;
                    return true;
                }
            }
            return false;
        }

        // Decodes chunk.Data into name, replacing the name when first, else appending.
        internal void AppendName(Chunk chunk, bool first, ref Utf8Buffer name)
        {
            if (FmptoolsCompatibleText)
            {
                // Compat mode appends after the first NUL and keeps the name within the buffer's first 64 bytes.
                const int size = CompatNameSize;
                byte[] bytes = name.EnsureCapacity(size);
                int used = 0;
                if (!first)
                {
                    used = Array.IndexOf(bytes, (byte)0);
                    if (used < 0)
                        used = bytes.Length;
                }
                if (used + 1 >= size)
                    return;
                // BUG(port) B2: a name that fills the buffer loses its last byte, which can split a UTF-8 sequence.
                name.Length = used + Convert(XorMask, bytes, used, size - used, chunk.Data, true);
                return;
            }

            AppendFaithful(chunk.Data, first, 4L * chunk.Data.Length, ref name);
        }

        // Decodes data faithfully into room bytes at the end of buffer, or at its start when first, growing it to fit.
        private void AppendFaithful(ByteSlice data, bool first, long room, ref Utf8Buffer buffer)
        {
            int start = first ? 0 : buffer.Length;
            byte[] bytes = buffer.EnsureCapacity(start + room);
            buffer.Length = start + Convert(XorMask, bytes, start, (int)room, data, false);
        }

        // Walks the whole leaf chain from the first leaf, parsing each block and feeding its chunks to handleChunk.
        internal FmpError ProcessBlocks(Func<Block, bool>? handleBlock, ChunkHandler handleChunk) =>
            ProcessBlocks(handleBlock, handleChunk, 0, long.MaxValue);

        // Walks the leaf chain, or with a map and a range narrower than 0..MaxValue only the mapped leaves whose key range meets keyLo..keyHi; a ranged walk with no map records one.
        internal FmpError ProcessBlocks(Func<Block, bool>? handleBlock, ChunkHandler handleChunk, long keyLo, long keyHi)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(FmpFile));
            FmpError retval;
            if (_firstLeafBlock == null)
            {
                retval = FirstLeafBlock(this, out int firstLeaf);
                if (retval != FmpError.Ok)
                    return retval;
                _firstLeafBlock = firstLeaf;
            }
            int nextBlock = _firstLeafBlock.Value;
            // A one-block file puts the first leaf id past the last block, which C reads out of bounds.
            if (nextBlock - 1 >= BlockCount)
                return FmpError.BadSector;
            var source = BlockSource!;
            var map = Map;
            bool ranged = keyLo > 0 || keyHi < long.MaxValue;
            if (map != null && ranged)
            {
                for (int i = 0; i < map.Count; i++)
                {
                    int id = map.Ids[i];
                    if (!IsPartialParseKept(id) && !(map.MinKey[i] <= keyHi && map.MaxKey[i] >= keyLo))
                        continue;
                    var block = source.ReadBlock(id);
                    if (block == null)
                        return FmpError.BadSectorCount;
                    block.ThisId = id;
                    retval = BlockParser.ProcessBlock(this, block);
                    if (retval != FmpError.Ok)
                    {
                        Diagnostics.WriteLine("ERROR processing block, reporting partial results...");
                        if (block.Chunks != null && block.Chunks.Count > 0)
                            SetPartialParseKept(id);
                        if (handleBlock == null || handleBlock(block))
                            ProcessChunkChain(block.Chunks, handleChunk);
                        return retval;
                    }
                    if (handleBlock == null || handleBlock(block))
                    {
                        retval = ProcessChunkChain(block.Chunks, handleChunk);
                        if (retval != FmpError.Ok)
                            return retval;
                    }
                }
                return FmpError.Ok;
            }

            var built = map == null && ranged ? new LeafMap(BlockCount) : null;
            var blocksVisited = new bool[BlockCount];
            do
            {
                var block = source.ReadBlock(nextBlock);
                if (block == null)
                    return FmpError.BadSectorCount;
                block.ThisId = nextBlock;
                retval = BlockParser.ProcessBlock(this, block);
                blocksVisited[nextBlock - 1] = true;
                if (retval != FmpError.Ok)
                {
                    Diagnostics.WriteLine("ERROR processing block, reporting partial results...");
                    if (block.Chunks != null && block.Chunks.Count > 0)
                        SetPartialParseKept(nextBlock);
                    if (handleBlock == null || handleBlock(block))
                        ProcessChunkChain(block.Chunks, handleChunk);
                    break;
                }
                long minKey = long.MaxValue;
                long maxKey = long.MinValue;
                if (handleBlock == null || handleBlock(block))
                    retval = ProcessChunkChain(block.Chunks, handleChunk, built != null, ref minKey, ref maxKey);
                else
                {
                    // TODO(port): a walk whose block handler declines a leaf keeps no map; DESIGN is silent (A100).
                    built = null;
                }
                if (built != null)
                {
                    built.Ids[built.Count] = nextBlock;
                    built.MinKey[built.Count] = minKey;
                    built.MaxKey[built.Count] = maxKey;
                    built.Count++;
                }
                nextBlock = block.NextId;
            }
            // Equals C's unsigned `next_block - 1 < num_blocks`, where a negative id ends the walk.
            while (nextBlock > 0 && nextBlock - 1 < BlockCount &&
                   !blocksVisited[nextBlock - 1] && retval == FmpError.Ok);

            if (built != null && retval == FmpError.Ok)
                Map = built;
            return retval;
        }

        // Throws ArgumentOutOfRangeException when options carries an undefined NumberParsing.
        private static void CheckOptions(FmpOpenOptions? options)
        {
            if (options != null && options.NumberParsing != FmpNumberParsing.Strict && options.NumberParsing != FmpNumberParsing.FileMakerDigits)
                throw new ArgumentOutOfRangeException(nameof(options), "NumberParsing is not a defined FmpNumberParsing value.");
        }

        // Reads the header and first sector of stream, finds the first leaf and resolves the locale; the new FmpFile reads its blocks from stream.
        private static FmpFile FileFromStream(Stream stream, string? fileName, FmpOpenOptions? options)
        {
            if (stream == null)
                throw new ArgumentNullException(nameof(stream));
            CheckOptions(options);
            if (!stream.CanSeek)
                throw new FmpException(FmpError.Seek);

            var file = new FmpFile();
            try
            {
                file.FileSize = stream.Length;
                stream.Seek(0, SeekOrigin.Begin);
            }
            // NotSupportedException is a Stream that claims CanSeek but cannot report Length or seek.
            catch (Exception e) when (e is IOException || e is NotSupportedException)
            {
                throw new FmpException(FmpError.Seek);
            }

            if (fileName != null)
                file.FileName = fileName;

            FmpError retval = file.ReadHeader(stream);
            if (retval != FmpError.Ok)
                throw new FmpException(retval);

            var sector = new byte[file.SectorSize];
            if (!ReadFully(stream, sector))
                throw new FmpException(FmpError.Read);

            var firstBlock = BlockParser.NewBlockFromSector(file, sector, ref retval);
            if (firstBlock == null)
                throw new FmpException(retval);

            if (firstBlock.NextId == 0 || (firstBlock.NextId + 1L) * file.SectorSize != file.FileSize)
                throw new FmpException(FmpError.BadSectorCount);

            file.BlockSource = new StreamBlockSource(stream, firstBlock.NextId, file);

            if (FirstLeafBlock(file, out int firstLeaf) != FmpError.Ok)
                throw new FmpException(FmpError.BadSectorCount);
            file._firstLeafBlock = firstLeaf;

            if (options?.Diagnostics != null)
                file.Diagnostics = options.Diagnostics;
            file.NumberParsing = options?.NumberParsing ?? FmpNumberParsing.Strict;
            var locale = file.ReadLocale(out FmpError localeError);
            if (localeError == FmpError.BadSectorCount)
                throw new FmpException(FmpError.BadSectorCount);
            file.ResolveLocale(locale, options?.DefaultLocale);
            return file;
        }

        /// <summary>Opens a file from a seekable stream, read from position 0.</summary>
        /// <remarks>
        /// The returned FmpFile owns the stream: it keeps it open, reads it on every walk and disposes it in Dispose.
        /// The caller must not use, move or close the stream afterwards. When Open throws, the stream is left open.
        /// FmpFile is not thread-safe; open one per concurrent reader.
        /// </remarks>
        public static FmpFile Open(Stream stream, string? fileName = null, FmpOpenOptions? options = null) =>
            FileFromStream(stream, fileName, options);

        /// <summary>Opens the file at path; any failure to open it throws FmpError.Open.</summary>
        /// <remarks>
        /// The returned FmpFile owns the file stream: it keeps it open, reads it on every walk and disposes it in Dispose.
        /// When Open throws, the file is already closed. FmpFile is not thread-safe; open one per concurrent reader.
        /// </remarks>
        public static FmpFile Open(string path, FmpOpenOptions? options = null)
        {
            if (path == null)
                throw new ArgumentNullException(nameof(path));
            CheckOptions(options);
            FileStream stream;
            try
            {
                stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException)
            {
                throw new FmpException(FmpError.Open);
            }

            FmpFile? file = null;
            try
            {
                file = FileFromStream(stream, System.IO.Path.GetFileName(path), options);
                return file;
            }
            finally
            {
                if (file == null)
                    stream.Dispose();
            }
        }

        /// <summary>Disposes the stream the file reads; later walks throw ObjectDisposedException, and properties stay readable.</summary>
        /// <remarks>Safe to call more than once. This disposes the stream passed to Open(Stream) as well.</remarks>
        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            Map = null;
            BlockSource?.Dispose();
        }
    }
}
