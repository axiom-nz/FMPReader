using System;
using System.Text;

namespace FmpReader
{
    // The file's 1024-byte header and the sector layout it selects.
    internal readonly struct Header
    {
        // Bytes in the header.
        internal const int Length = 1024;

        // Offset of the magic number.
        internal const int MagicOffset = 0;

        // Offset of the five-byte HBAM format tag.
        internal const int FormatTagOffset = 15;

        // Offset of the byte that is VersionFlag12 in a version 12 file.
        internal const int VersionFlagOffset = 521;

        // The version flag value of a version 12 file.
        internal const byte VersionFlag12 = 0x1E;

        // Offset of the version date, a NUL-terminated ASCII string of at most VersionDateLength bytes.
        internal const int VersionDateOffset = 531;

        // Bytes in the version date field.
        internal const int VersionDateLength = 7;

        // Offset of the version string's length byte; the string follows it.
        internal const int VersionLengthOffset = 541;

        // Offset of the version string, a NUL-terminated ASCII string of at most VersionMaxLength bytes.
        internal const int VersionOffset = 542;

        // Bytes decoded from the version string at most, whatever its length byte says.
        internal const int VersionMaxLength = 9;

        // Bytes per sector in the HBAM7 layout.
        internal const int Hbam7SectorSize = 4096;

        // Bytes of sector header before the payload in the HBAM7 layout.
        internal const int Hbam7SectorHeadLen = 20;

        // Offset of the 4-byte previous-sector id in an HBAM7 sector header.
        internal const int Hbam7PrevSectorOffset = 4;

        // Offset of the 4-byte next-sector id in an HBAM7 sector header.
        internal const int Hbam7NextSectorOffset = 8;

        // The byte every name and text chunk is XORed with in an HBAM7 file.
        internal const byte Hbam7XorMask = 0x5A;

        private static readonly byte[] Magic =
        {
            0x00, 0x01, 0x00, 0x00, 0x00, 0x02, 0x00, 0x01, 0x00, 0x05, 0x00, 0x02, 0x00, 0x02, 0xC0,
        };

        private static readonly byte[] HbamEncrypted = { (byte)'H', (byte)'B', (byte)'A', (byte)'M', (byte)'e' };

        private static readonly byte[] Hbam7 = { (byte)'H', (byte)'B', (byte)'A', (byte)'M', (byte)'7' };

        private static readonly ByteSlice MagicSlice = new ByteSlice(Magic, 0, Magic.Length);

        private static readonly ByteSlice HbamEncryptedSlice = new ByteSlice(HbamEncrypted, 0, HbamEncrypted.Length);

        private static readonly ByteSlice Hbam7Slice = new ByteSlice(Hbam7, 0, Hbam7.Length);

        private readonly string? _versionString;

        private readonly string? _versionDateString;

        public int SectorSize { get; init; }

        public int SectorHeadLen { get; init; }

        public int PrevSectorOffset { get; init; }

        public int NextSectorOffset { get; init; }

        public byte XorMask { get; init; }

        public int VersionNum { get; init; }

        public string VersionString
        {
            get => _versionString ?? "";
            init => _versionString = value;
        }

        public string VersionDateString
        {
            get => _versionDateString ?? "";
            init => _versionDateString = value;
        }

        // Checks the magic number, then the encrypted tag, then the HBAM7 tag; Ok sets header to the HBAM7 layout and the version fields.
        internal static FmpError TryRead(byte[] buf, out Header header)
        {
            header = default;
            var all = new ByteSlice(buf, 0, buf.Length);

            if (!all.Slice(MagicOffset, Magic.Length).SequenceEqual(MagicSlice))
                return FmpError.BadMagicNumber;

            var tag = all.Slice(FormatTagOffset, Hbam7.Length);
            if (tag.SequenceEqual(HbamEncryptedSlice))
                return FmpError.EncryptedFile;

            if (!tag.SequenceEqual(Hbam7Slice))
                return FmpError.UnsupportedFormat;

            header = new Header
            {
                SectorSize = Hbam7SectorSize,
                XorMask = Hbam7XorMask,
                PrevSectorOffset = Hbam7PrevSectorOffset,
                NextSectorOffset = Hbam7NextSectorOffset,
                SectorHeadLen = Hbam7SectorHeadLen,
                VersionNum = buf[VersionFlagOffset] == VersionFlag12 ? 12 : 7,
                VersionDateString = AsciiUpToNul(all.Slice(VersionDateOffset, VersionDateLength)),
                VersionString = AsciiUpToNul(all.Slice(VersionOffset, Math.Min((int)buf[VersionLengthOffset], VersionMaxLength))),
            };
            return FmpError.Ok;
        }

        // Decodes field as ASCII up to its first NUL, or all of it when it holds none; a byte above 0x7F decodes as a question mark.
        private static string AsciiUpToNul(ByteSlice field)
        {
            int nul = field.IndexOf(0);
            var text = nul < 0 ? field : field.Slice(0, nul);
            return Encoding.ASCII.GetString(text.Array!, text.Offset, text.Length);
        }
    }
}
