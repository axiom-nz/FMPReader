// Port of fmptools src/fmp.c at 2738719.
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

        // Every sector after the header, indexed by block id - 1.
        internal Block[] Blocks { get; set; } = Array.Empty<Block>();

        /// <summary>The locale value text is parsed with, resolved once by Open.</summary>
        public FmpLocale Locale { get; internal set; } = FmpLocale.Default;

        /// <summary>Whether Locale came from the file, the caller's default, or FmpLocale.Default.</summary>
        public FmpLocaleSource LocaleSource { get; internal set; } = FmpLocaleSource.Default;

        /// <summary>How number text converts, set once by Open from the options.</summary>
        public FmpNumberParsing NumberParsing { get; internal set; } = FmpNumberParsing.Strict;

        // Selects the fmptools-compatible text decode for names and values; read at each decode, and never touches the parse cache.
        internal bool FmptoolsCompatibleText { get; set; }

        // The C library's name buffer size, which compat mode keeps names within.
        internal const int CompatNameSize = 64;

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
        private static bool ReadFully(Stream stream, byte[] buffer)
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
            PathValue(Internal.PathAt(chunk, 0)) >= 128 &&
            PathIs(Internal.PathAt(chunk, 1), val);

        // True when the chunk sits at depth under a table node (path[0] >= 128) whose path[1..2] are val1, val2.
        internal static bool TablePathMatchStart2(Chunk chunk, int depth, int val1, int val2) =>
            TablePathDepth(chunk) == depth &&
            PathValue(Internal.PathAt(chunk, 0)) >= 128 &&
            PathIs(Internal.PathAt(chunk, 1), val1) &&
            PathIs(Internal.PathAt(chunk, 2), val2);

        // Stamps the chunk with the current path, applies its push or pop, then runs the handler.
        internal ChunkStatus ProcessChunk(Chunk chunk, ChunkHandler handleChunk)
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
            return handleChunk(chunk);
        }

        // Resets the path and feeds each chunk to the handler until it returns Done or Abort.
        internal FmpError ProcessChunkChain(List<Chunk>? chunks, ChunkHandler handleChunk)
        {
            PathLevel = 0;
            for (int i = 0; i < Path.Count; i++)
                Path[i] = null;

            if (chunks == null)
                return FmpError.Ok;

            foreach (var chunk in chunks)
            {
                var status = ProcessChunk(chunk, handleChunk);
                if (status == ChunkStatus.Abort)
                    return FmpError.UserAborted;
                if (status == ChunkStatus.Done)
                    break;
            }
            return FmpError.Ok;
        }

        // Returns the 1-based id of the leaf block with no predecessor, or 2 when there is none.
        internal static int FirstLeafBlock(FmpFile file)
        {
            for (int i = 1; i < file.Blocks.Length; i++)
            {
                if (file.Blocks[i] is { Level: 0, PrevId: 0 })
                    return i + 1;
            }
            return 2;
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
            if (chunk.PathLevel == nodeLevel + 1 && PathIs(Internal.PathAt(chunk, nodeLevel), key))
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

        // Decodes chunk.Data into utf8Name and sets utf8NameUsed to the name's byte count, replacing the name when first, else appending.
        internal void AppendName(Chunk chunk, bool first, ref byte[] utf8Name, ref int utf8NameUsed)
        {
            if (FmptoolsCompatibleText)
            {
                // Compat mode appends after the first NUL and keeps the name within the buffer's first 64 bytes.
                const int size = CompatNameSize;
                int used = first ? 0 : Internal.Strlen(utf8Name);
                if (used + 1 >= size)
                    return;
                // BUG(port) B2: a name that fills the buffer loses its last byte, which can split a UTF-8 sequence.
                utf8NameUsed = used + Convert(XorMask, utf8Name, used, size - used, chunk.Data, true);
                return;
            }

            int start = first ? 0 : utf8NameUsed;
            long dstLen = 4L * chunk.Data.Length;
            long need = start + dstLen;
            if (utf8Name.Length < need)
                Array.Resize(ref utf8Name, GrownLength(need));
            utf8NameUsed = start + Convert(XorMask, utf8Name, start, (int)dstLen, chunk.Data, false);
        }

        // Walks the leaf chain from the first leaf, parsing each block and feeding its chunks to handleChunk.
        internal FmpError ProcessBlocks(Func<Block, bool>? handleBlock, ChunkHandler handleChunk)
        {
            FmpError retval;
            int nextBlock = FirstLeafBlock(this);
            // A one-block file puts the first leaf id past the array, which C reads out of bounds.
            if (nextBlock - 1 >= Blocks.Length)
                return FmpError.BadSector;
            var blocksVisited = new bool[Blocks.Length];
            do
            {
                var block = Blocks[nextBlock - 1];
                retval = BlockParser.ProcessBlock(this, block);
                blocksVisited[nextBlock - 1] = true;
                if (retval != FmpError.Ok)
                {
                    Diagnostics.WriteLine("ERROR processing block, reporting partial results...");
                    block.ThisId = nextBlock;
                    if (handleBlock == null || handleBlock(block))
                        ProcessChunkChain(block.Chunks, handleChunk);
                    break;
                }
                block.ThisId = nextBlock;
                if (handleBlock == null || handleBlock(block))
                    retval = ProcessChunkChain(block.Chunks, handleChunk);
                nextBlock = block.NextId;
            }
            // Equals C's unsigned `next_block - 1 < num_blocks`, where a negative id ends the walk.
            while (nextBlock > 0 && nextBlock - 1 < Blocks.Length &&
                   !blocksVisited[nextBlock - 1] && retval == FmpError.Ok);

            return retval;
        }

        // Throws ArgumentOutOfRangeException when options carries an undefined NumberParsing.
        private static void CheckOptions(FmpOpenOptions? options)
        {
            if (options != null && options.NumberParsing != FmpNumberParsing.Strict && options.NumberParsing != FmpNumberParsing.FileMakerDigits)
                throw new ArgumentOutOfRangeException(nameof(options), "NumberParsing is not a defined FmpNumberParsing value.");
        }

        // Reads the header and every sector of stream into a new FmpFile, then resolves its locale; the caller owns the stream.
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

            file.Blocks = new Block[firstBlock.NextId];
            file.Blocks[0] = firstBlock;

            int index = 1;
            while (ReadFully(stream, sector) && index < file.Blocks.Length)
            {
                var block = BlockParser.NewBlockFromSector(file, sector, ref retval);
                if (block == null)
                    throw new FmpException(retval);
                file.Blocks[index++] = block;
            }

            if (index != file.Blocks.Length)
                throw new FmpException(FmpError.BadSectorCount);

            if (options?.Diagnostics != null)
                file.Diagnostics = options.Diagnostics;
            file.NumberParsing = options?.NumberParsing ?? FmpNumberParsing.Strict;
            file.ResolveLocale(file.ReadLocale(), options?.DefaultLocale);
            return file;
        }

        /// <summary>Loads a file from stream, read from position 0; the stream is not disposed, the caller owns it.</summary>
        public static FmpFile Open(Stream stream, string? fileName = null, FmpOpenOptions? options = null) =>
            FileFromStream(stream, fileName, options);

        /// <summary>Loads the file at path and closes it before returning; any failure to open it throws FmpError.Open.</summary>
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

            try
            {
                return FileFromStream(stream, System.IO.Path.GetFileName(path), options);
            }
            finally
            {
                stream.Dispose();
            }
        }

        // Nothing to release: Open closes its stream before returning. Safe to call more than once.
        public void Dispose()
        {
        }
    }
}

// PORT STATUS: confidence=high todos=1
