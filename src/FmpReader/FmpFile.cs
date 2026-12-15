using System;
using System.IO;

namespace FmpReader
{
    /// <summary>An open .fmp12 file, read through its tables, columns, values and globals.</summary>
    /// <remarks>
    /// Concurrent walks over one FmpFile from multiple threads are supported: block reads serialize internally and content is never materialized.
    /// A walk in progress when Dispose runs ends with BadSectorCount from ReadValues or ObjectDisposedException from EnumerateValues.
    /// A TextWriter shared across concurrent walks, such as Diagnostics, must itself be thread-safe.
    /// </remarks>
    public sealed partial class FmpFile : IDisposable
    {
        private TextWriter _diagnostics = TextWriter.Null;

        internal FmpFile()
        {
        }

        /// <summary>The file name of the opened path, or the name passed with a stream; empty when none was given.</summary>
        public string FileName { get; internal set; } = "";

        // The header ReadHeader read; default until then.
        internal Header Header { get; set; }

        /// <summary>The FileMaker version that wrote the file, as stored in the header.</summary>
        public string VersionString => Header.VersionString;

        /// <summary>The version date stored in the header.</summary>
        public string VersionDateString => Header.VersionDateString;

        internal int VersionNum => Header.VersionNum;

        /// <summary>The file length in bytes.</summary>
        public long FileSize { get; internal set; }

        internal int SectorSize => Header.SectorSize;

        internal int SectorHeadLen => Header.SectorHeadLen;

        internal int PrevSectorOffset => Header.PrevSectorOffset;

        internal int NextSectorOffset => Header.NextSectorOffset;

        internal byte XorMask => Header.XorMask;

        // The sectors after the header, read one block per call by 1-based id.
        internal IBlockSource? BlockSource { get; set; }

        internal int BlockCount => BlockSource?.Count ?? 0;

        // The first leaf's id once a scan has found it; null until then.
        private int? _firstLeafBlock;

        // Per block id - 1, the parse code of a parse that failed after producing chunks, Ok when none; null until the first such failure.
        internal FmpError[]? PartialParseKept { get; private set; }

        // Serializes access to the lazily allocated kept-parse array, so concurrent walks cannot race its allocation or its indexed writes.
        private readonly object _keptParseLock = new object();

        private volatile bool _disposed;

        // The leaves of the first complete ranged walk in chain order, each with the key range its chunks present; null until a walk keeps one.
        // Volatile, so a walk publishes its map to the walks that start after it.
        private volatile LeafMap? _map;

        internal LeafMap? Map { get => _map; set => _map = value; }

        /// <summary>The locale value text is parsed with, resolved once by Open.</summary>
        public FmpLocale Locale { get; internal set; } = FmpLocale.Default;

        /// <summary>Whether Locale came from the file, the caller's default, or FmpLocale.Default.</summary>
        public FmpLocaleSource LocaleSource { get; internal set; } = FmpLocaleSource.Default;

        /// <summary>How number text converts, set once by Open from the options.</summary>
        public FmpNumberParsing NumberParsing { get; internal set; } = FmpNumberParsing.Strict;

        // Selects the fmptools-compatible text decode for names and values and B1's once-per-file error report; Open copies it from the options and it is read at each decode and walk.
        internal bool FmptoolsCompatibleText { get; set; }

        // The C library's name buffer size, which compat mode keeps names within.
        internal const int CompatNameSize = 64;

        // Upper bound on table and column indexes read from the file; larger values are corrupt input.
        internal const int MaxIndex = 100000;

        /// <summary>The writer parser warnings go to, set by Open from FmpOpenOptions.Diagnostics; TextWriter.Null when none was given.</summary>
        public TextWriter Diagnostics
        {
            get => _diagnostics;
            internal set => _diagnostics = value ?? TextWriter.Null;
        }

        // Reads the 1024-byte header into Header and leaves stream at the first block.
        internal FmpError ReadHeader(Stream stream)
        {
            var buf = new byte[Header.Length];
            if (!stream.ReadFully(buf))
                return FmpError.Read;

            FmpError error = Header.TryRead(buf, out Header header);
            if (error != FmpError.Ok)
                return error;
            Header = header;

            // Skips the throwaway sector after the header, ignoring a failed seek.
            try
            {
                stream.Seek(SectorSize, SeekOrigin.Begin);
            }
            // A seek failure leaves the stream where it is.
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

        // XORs src and decodes it as SCSU into dst[dstOffset, dstOffset + dstLen); returns the UTF-8 byte count, which excludes compat mode's NUL.
        internal static int Convert(byte xorMask, byte[] dst, int dstOffset, int dstLen, ByteSlice src, bool fmptoolsCompatible)
        {
            // PERF(port): XOR in place over a reusable buffer instead of allocating per call.
            var input = new byte[src.Length];
            for (int i = 0; i < input.Length; i++)
                input[i] = (byte)(xorMask ^ src[i]);

            if (!fmptoolsCompatible)
                return Scsu.Decode(new ByteSlice(input, 0, input.Length), dst, dstOffset, dstLen, false).BytesWritten;

            int start = 0;
            // BUG(port) B8: leading ASCII spaces are stripped from every name and value.
            while (start < input.Length && input[start] == 0x20)
                start++;

            int written = Scsu.Decode(new ByteSlice(input, start, input.Length - start), dst, dstOffset, dstLen, true).BytesWritten;

            // Compat output holds no 0x00, so the count is the strlen of the terminated text.
            if (written != dstLen)
            {
                dst[dstOffset + written] = 0;
                return written;
            }
            if (dstLen != 0)
            {
                dst[dstOffset + dstLen - 1] = 0;
                return dstLen - 1;
            }
            return 0;
        }

        // The lowest id from 2 up of a leaf block with no predecessor, or 2 when there is none; null when a sector cannot be read.
        internal int? FirstLeafBlock()
        {
            int count = BlockCount;
            for (int id = 2; id <= count; id++)
            {
                var block = BlockSource!.ReadBlock(id);
                if (block == null)
                    return null;
                if (block.Level == 0 && block.PrevId == 0)
                    return id;
            }
            return 2;
        }

        // True when the parse of block id failed after producing chunks on an earlier walk.
        internal bool IsPartialParseKept(int id) => KeptParseCode(id) != FmpError.Ok;

        // The parse code of block id's kept partial parse; Ok when none is kept.
        internal FmpError KeptParseCode(int id)
        {
            lock (_keptParseLock)
                return PartialParseKept != null && id > 0 && id <= PartialParseKept.Length ? PartialParseKept[id - 1] : FmpError.Ok;
        }

        // Records that the parse of block id failed with code after producing chunks; true when this call is the first report of that failure, false when a failure was already kept.
        internal bool ClaimPartialParseKept(int id, FmpError code)
        {
            lock (_keptParseLock)
            {
                if (PartialParseKept == null)
                    PartialParseKept = new FmpError[BlockCount];
                if (PartialParseKept[id - 1] != FmpError.Ok)
                    return false;
                PartialParseKept[id - 1] = code;
                return true;
            }
        }

        // Forgets a failed parse of block id, so the next walk reports it again.
        internal void ClearPartialParseKept(int id)
        {
            lock (_keptParseLock)
            {
                if (PartialParseKept != null && id > 0 && id <= PartialParseKept.Length)
                    PartialParseKept[id - 1] = FmpError.Ok;
            }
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
            if (!stream.ReadFully(sector))
                throw new FmpException(FmpError.Read);

            var firstBlock = BlockDecoder.NewBlockFromSector(file.Header, sector);

            if (firstBlock.NextId == 0 || (firstBlock.NextId + 1L) * file.SectorSize != file.FileSize)
                throw new FmpException(FmpError.BadSectorCount);

            file.BlockSource = new StreamBlockSource(stream, firstBlock.NextId, file.Header);

            file._firstLeafBlock = file.FirstLeafBlock() ?? throw new FmpException(FmpError.BadSectorCount);

            if (options?.Diagnostics != null)
                file.Diagnostics = options.Diagnostics;
            file.NumberParsing = options?.NumberParsing ?? FmpNumberParsing.Strict;
            var locale = file.ReadLocale(out FmpError localeError);
            if (localeError == FmpError.BadSectorCount)
                throw new FmpException(FmpError.BadSectorCount);
            file.ResolveLocale(locale, options?.DefaultLocale);
            file.FmptoolsCompatibleText = (options?.TextMode ?? FmpTextMode.Faithful) == FmpTextMode.Fmptools;
            return file;
        }

        /// <summary>Opens a file from a seekable stream, read from position 0.</summary>
        /// <remarks>
        /// The returned FmpFile owns the stream: it keeps it open, reads it on every walk and disposes it in Dispose.
        /// The caller must not use, move or close the stream afterwards. When Open throws, the stream is left open.
        /// Concurrent walks over the returned file are supported; see the class remarks.
        /// </remarks>
        public static FmpFile Open(Stream stream, string? fileName = null, FmpOpenOptions? options = null) =>
            FileFromStream(stream, fileName, options);

        /// <summary>Opens the file at path; any failure to open it throws FmpError.Open.</summary>
        /// <remarks>
        /// The returned FmpFile owns the file stream: it keeps it open, reads it on every walk and disposes it in Dispose.
        /// When Open throws, the file is already closed. Concurrent walks over the returned file are supported; see the class remarks.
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
