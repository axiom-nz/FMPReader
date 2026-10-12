// FmpReader phase 2; no fmptools counterpart.
using System.IO;
using System.Text;

namespace FmpReader
{
    public sealed partial class FmpFile
    {
        private const int LocaleSegmentIndex = 13;
        private const int LocaleStringsOffset = 29;

        // Walks the first leaves with diagnostics muted and decodes [2] segment 13; null when it is absent or invalid.
        internal FmpLocale? ReadLocale() => ReadLocale(out _);

        // ReadLocale that also returns the code its walk ended with.
        internal FmpLocale? ReadLocale(out FmpError walkError)
        {
            byte[]? buf = null;
            int used = 0;
            Block? lastBlock = null;
            var saved = _diagnostics;
            _diagnostics = TextWriter.Null;
            FmpError retval;
            try
            {
                retval = ProcessBlocks(
                    block =>
                    {
                        lastBlock = block;
                        return true;
                    },
                    chunk =>
                    {
                        // Aborts on the first chunk under a top-level node above 2; Done would end only this leaf's chain.
                        if (chunk.PathLevel >= 1 && PathValue(Internal.PathAt(chunk, 0)) > 2)
                            return ChunkStatus.Abort;
                        // Appends every [2] segment 13 chunk in walk order, across leaves.
                        if (chunk.Type == ChunkType.DataSegment && chunk.SegmentIndex == LocaleSegmentIndex &&
                            chunk.PathLevel == 1 && PathIs(Internal.PathAt(chunk, 0), 2))
                            AppendBytes(ref buf, ref used, chunk.Data);
                        return ChunkStatus.Next;
                    });
            }
            finally
            {
                _diagnostics = saved;
            }

            walkError = retval;

            // ProcessBlocks stops at the first failed parse, which is the last block it handed over; after a read failure the last block handed over parsed Ok, so nothing is cleared.
            if (retval != FmpError.Ok && retval != FmpError.UserAborted && retval != FmpError.BadSectorCount && lastBlock != null)
                ClearPartialParseKept(lastBlock.ThisId);

            if (buf == null)
                return null;
            return DecodeLocale(new ByteSlice(buf, 0, used), XorMask);
        }

        // Builds a locale from a [2] segment 13 block; null when the block fails any validity check.
        internal static FmpLocale? DecodeLocale(ByteSlice block, byte xorMask)
        {
            if (block.Length < LocaleStringsOffset + 1)
                return null;

            int p = LocaleStringsOffset;
            var strings = new string[4];
            for (int i = 0; i < strings.Length; i++)
            {
                if (p >= block.Length)
                    return null;
                int len = block[p];
                if (p + 1 + len > block.Length)
                    return null;
                strings[i] = DecodeLocaleString(block.Slice(p + 1, len), xorMask);
                p += 1 + len;
            }

            byte order = block[24];
            if (order > (byte)FmpDateOrder.YearMonthDay)
                return null;

            char thousands = Utf16BeChar(block, 15);
            char decimalSeparator = Utf16BeChar(block, 17);
            char date = Utf16BeChar(block, 19);
            char time = Utf16BeChar(block, 21);
            if (decimalSeparator == thousands)
                return null;
            if (!FmpLocale.IsUsableSeparator(thousands) || !FmpLocale.IsUsableSeparator(decimalSeparator) ||
                !FmpLocale.IsUsableSeparator(date) || !FmpLocale.IsUsableSeparator(time))
                return null;

            return new FmpLocale((FmpDateOrder)order, decimalSeparator, thousands, date, time,
                                 strings[0], strings[1], strings[3], block[3]);
        }

        // Sets Locale and LocaleSource by the resolution order and writes one diagnostic line unless the file supplied the locale.
        internal void ResolveLocale(FmpLocale? fileLocale, FmpLocale? defaultLocale)
        {
            if (fileLocale != null)
            {
                Locale = fileLocale;
                LocaleSource = FmpLocaleSource.File;
            }
            else if (defaultLocale != null)
            {
                Locale = defaultLocale;
                LocaleSource = FmpLocaleSource.Option;
                Diagnostics.WriteLine("No locale block in file; using caller default locale");
            }
            else
            {
                Locale = FmpLocale.Default;
                LocaleSource = FmpLocaleSource.Default;
                Diagnostics.WriteLine("No locale block in file; using default locale (MDY, '.' decimal, '/' date, ':' time)");
            }
        }

        // XORs a locale string with the file mask and decodes it as faithful SCSU, keeping leading spaces and control characters.
        private static string DecodeLocaleString(ByteSlice src, byte xorMask)
        {
            var input = new byte[src.Length];
            for (int i = 0; i < input.Length; i++)
                input[i] = (byte)(xorMask ^ src[i]);
            var dst = new byte[4 * input.Length];
            Scsu.Decode(new ByteSlice(input, 0, input.Length), dst, 0, dst.Length, out int left, false);
            return Encoding.UTF8.GetString(dst, 0, dst.Length - left);
        }

        private static char Utf16BeChar(ByteSlice block, int offset) => (char)((block[offset] << 8) | block[offset + 1]);
    }
}

// PORT STATUS: confidence=high todos=0
