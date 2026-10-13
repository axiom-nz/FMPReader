using System;
using System.IO;
using System.Text;

namespace FmpReader
{
    public sealed partial class FmpFile
    {
        // Walks the first leaves with diagnostics muted and decodes [2] segment 13; null when it is absent or invalid.
        internal FmpLocale? ReadLocale() => ReadLocale(out _);

        // ReadLocale that also returns the code its walk ended with.
        internal FmpLocale? ReadLocale(out FmpError walkError)
        {
            var buf = default(ByteBuffer);
            Block? lastBlock = null;
            using var _ = MuteDiagnostics();
            var walk = Walk();
            walk.LeafFilter = block =>
            {
                lastBlock = block;
                return true;
            };
            bool aborted = false;
            foreach (var chunk in walk)
            {
                if (HandleLocaleChunk(chunk) == ChunkStatus.Abort)
                {
                    aborted = true;
                    break;
                }
            }
            // An abort over a failed block's partial chunks leaves the parse code.
            FmpError retval = aborted && walk.Error == FmpError.Ok ? FmpError.UserAborted : walk.Error;

            ChunkStatus HandleLocaleChunk(ChunkContext chunk)
            {
                // Aborts on the first chunk under a top-level node above 2; Done would end only this leaf's chain.
                if (chunk.PathLevel >= 1 && chunk.PathValue(0) > 2)
                    return ChunkStatus.Abort;
                // Appends every [2] segment 13 chunk in walk order, across leaves.
                if (chunk.Chunk.Type == ChunkType.DataSegment && chunk.Chunk.SegmentIndex == LocaleRecord.SegmentIndex &&
                    chunk.PathLevel == 1 && chunk.PathIs(0, 2))
                    buf.Append(chunk.Chunk.Data);
                return ChunkStatus.Next;
            }

            walkError = retval;

            // The walk stops at the first failed parse, which is the last block it handed over; after a read failure the last block handed over parsed Ok, so nothing is cleared.
            if (retval != FmpError.Ok && retval != FmpError.UserAborted && retval != FmpError.BadSectorCount && lastBlock != null)
                ClearPartialParseKept(lastBlock.ThisId);

            if (buf.Bytes == null)
                return null;
            return DecodeLocale(buf.AsSlice(), XorMask);
        }

        // Sends Diagnostics to TextWriter.Null until the returned scope is disposed.
        private DiagnosticsMute MuteDiagnostics()
        {
            var mute = new DiagnosticsMute(this, _diagnostics);
            _diagnostics = TextWriter.Null;
            return mute;
        }

        // Restores the writer Diagnostics had when the mute began.
        private readonly struct DiagnosticsMute : IDisposable
        {
            private readonly FmpFile _file;
            private readonly TextWriter _saved;

            internal DiagnosticsMute(FmpFile file, TextWriter saved)
            {
                _file = file;
                _saved = saved;
            }

            public void Dispose() => _file._diagnostics = _saved;
        }

        // Builds a locale from a [2] segment 13 block; null when the block fails any validity check.
        internal static FmpLocale? DecodeLocale(ByteSlice block, byte xorMask)
        {
            if (block.Length < LocaleRecord.StringsOffset + 1)
                return null;

            int p = LocaleRecord.StringsOffset;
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

            byte order = block[LocaleRecord.DateOrderOffset];
            if (order > (byte)FmpDateOrder.YearMonthDay)
                return null;

            char thousands = Utf16BeChar(block, LocaleRecord.ThousandsSeparatorOffset);
            char decimalSeparator = Utf16BeChar(block, LocaleRecord.DecimalSeparatorOffset);
            char date = Utf16BeChar(block, LocaleRecord.DateSeparatorOffset);
            char time = Utf16BeChar(block, LocaleRecord.TimeSeparatorOffset);
            if (decimalSeparator == thousands)
                return null;
            if (!FmpLocale.IsUsableSeparator(thousands) || !FmpLocale.IsUsableSeparator(decimalSeparator) ||
                !FmpLocale.IsUsableSeparator(date) || !FmpLocale.IsUsableSeparator(time))
                return null;

            return new FmpLocale((FmpDateOrder)order, decimalSeparator, thousands, date, time,
                                 strings[0], strings[1], strings[3], block[LocaleRecord.LanguageCodeOffset]);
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
            var dst = new byte[4 * src.Length];
            return Encoding.UTF8.GetString(dst, 0, Convert(xorMask, dst, 0, dst.Length, src, false));
        }

        private static char Utf16BeChar(ByteSlice block, int offset) => (char)((block[offset] << 8) | block[offset + 1]);
    }

    // The layout of the [2] segment 13 locale record.
    internal static class LocaleRecord
    {
        // The data segment index that carries the record under [2].
        internal const int SegmentIndex = 13;

        // The language code byte.
        internal const int LanguageCodeOffset = 3;

        // The UTF-16BE thousands separator.
        internal const int ThousandsSeparatorOffset = 15;

        // The UTF-16BE decimal separator.
        internal const int DecimalSeparatorOffset = 17;

        // The UTF-16BE date separator.
        internal const int DateSeparatorOffset = 19;

        // The UTF-16BE time separator.
        internal const int TimeSeparatorOffset = 21;

        // The date order byte, an FmpDateOrder value.
        internal const int DateOrderOffset = 24;

        // The first of four masked Pascal strings: AM designator, PM designator, a third the reader skips, currency symbol.
        internal const int StringsOffset = 29;
    }
}
