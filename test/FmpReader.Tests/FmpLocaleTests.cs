using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace FmpReader.Tests
{
    public class FmpLocaleTests
    {
        private const byte Mask = 0x5A;

        private static string FixturePath(string relative) => Path.Combine(AppContext.BaseDirectory, "fixtures", relative);

        private static byte[] Concat(params byte[][] parts)
        {
            var result = new List<byte>();
            foreach (var part in parts)
                result.AddRange(part);
            return result.ToArray();
        }

        // Builds the 29 fixed bytes of a [2] segment 13 block followed by the given masked Pascal strings.
        private static byte[] LocaleBlock(int order = 0, char thousands = ',', char decimalSeparator = '.', char date = '/', char time = ':',
                                          byte language = 0x15, params byte[][] strings)
        {
            var head = new byte[29];
            head[3] = language;
            head[15] = (byte)(thousands >> 8); head[16] = (byte)thousands;
            head[17] = (byte)(decimalSeparator >> 8); head[18] = (byte)decimalSeparator;
            head[19] = (byte)(date >> 8); head[20] = (byte)date;
            head[21] = (byte)(time >> 8); head[22] = (byte)time;
            head[23] = 0x02;
            head[24] = (byte)order;
            var parts = new List<byte[]> { head };
            foreach (var s in strings)
            {
                parts.Add(new[] { (byte)s.Length });
                parts.Add(MaskBytes(s));
            }
            return Concat(parts.ToArray());
        }

        private static byte[] MaskBytes(byte[] raw)
        {
            var result = new byte[raw.Length];
            for (int i = 0; i < raw.Length; i++)
                result[i] = (byte)(raw[i] ^ Mask);
            return result;
        }

        private static byte[] Ascii(string s) => System.Text.Encoding.ASCII.GetBytes(s);

        // The four strings Charts holds: " AM", " PM", "" and "$".
        private static byte[][] ChartsStrings => new[] { Ascii(" AM"), Ascii(" PM"), Ascii(""), Ascii("$") };

        private static FmpLocale? Decode(byte[] block) => FmpFile.DecodeLocale(new ByteSlice(block, 0, block.Length), Mask);

        private static void AssertLocale(FmpLocale locale, FmpDateOrder order, char decimalSeparator, char thousands, char date, char time,
                                         string am, string pm, string currency, int language)
        {
            Assert.Equal(order, locale.DateOrder);
            Assert.Equal(decimalSeparator, locale.DecimalSeparator);
            Assert.Equal(thousands, locale.ThousandsSeparator);
            Assert.Equal(date, locale.DateSeparator);
            Assert.Equal(time, locale.TimeSeparator);
            Assert.Equal(am, locale.AmDesignator);
            Assert.Equal(pm, locale.PmDesignator);
            Assert.Equal(currency, locale.CurrencySymbol);
            Assert.Equal(language, locale.LanguageCode);
        }

        [Theory]
        [InlineData("fmp12/Charts.fmp12")]
        [InlineData("fmp12/FMburgh_2012_11_07_Database.fmp12")]
        [InlineData("fp7/Dynamic_Fields.fp7")]
        public void FixtureWithTheEnglishBlockReadsItFromTheFile(string fixture)
        {
            var diag = new StringWriter();
            using var file = FmpFile.Open(FixturePath(fixture), new FmpOpenOptions { Diagnostics = diag });
            Assert.Equal(FmpLocaleSource.File, file.LocaleSource);
            AssertLocale(file.Locale, FmpDateOrder.MonthDayYear, '.', ',', '/', ':', " AM", " PM", "$", 0x15);
            Assert.Equal("", diag.ToString());
        }

        [Fact]
        public void DataFp7ReadsTheFrenchBlockFromTheFile()
        {
            var diag = new StringWriter();
            using var file = FmpFile.Open(FixturePath("fp7/data.fp7"), new FmpOpenOptions { Diagnostics = diag });
            Assert.Equal(FmpLocaleSource.File, file.LocaleSource);
            AssertLocale(file.Locale, FmpDateOrder.DayMonthYear, ',', '\u00A0', '/', ':', " am", " pm", " $", 0x18);
            Assert.Equal("", diag.ToString());
        }

        [Fact]
        public void StandardsHasNoBlockAndFallsBackToTheDefault()
        {
            var diag = new StringWriter { NewLine = "\n" };
            using var file = FmpFile.Open(FixturePath("fmp12/Standards.fmp12"), new FmpOpenOptions { Diagnostics = diag });
            Assert.Equal(FmpLocaleSource.Default, file.LocaleSource);
            Assert.Same(FmpLocale.Default, file.Locale);
            Assert.Equal("No locale block in file; using default locale (MDY, '.' decimal, '/' date, ':' time)\n", diag.ToString());
        }

        [Fact]
        public void StandardsUsesTheCallerDefaultWhenGiven()
        {
            var diag = new StringWriter { NewLine = "\n" };
            var mine = new FmpLocale(FmpDateOrder.DayMonthYear, ',', '.', '.', ':', "am", "pm", "\u20AC");
            using var file = FmpFile.Open(FixturePath("fmp12/Standards.fmp12"), new FmpOpenOptions { Diagnostics = diag, DefaultLocale = mine });
            Assert.Equal(FmpLocaleSource.Option, file.LocaleSource);
            Assert.Same(mine, file.Locale);
            Assert.Equal("No locale block in file; using caller default locale\n", diag.ToString());
        }

        [Fact]
        public void TheFileBlockWinsOverTheCallerDefault()
        {
            var mine = new FmpLocale(FmpDateOrder.DayMonthYear, ',', '.', '.', ':', "am", "pm", "\u20AC");
            using var file = FmpFile.Open(FixturePath("fmp12/Charts.fmp12"), new FmpOpenOptions { DefaultLocale = mine });
            Assert.Equal(FmpLocaleSource.File, file.LocaleSource);
            Assert.Equal('.', file.Locale.DecimalSeparator);
        }

        [Fact]
        public void DecodeReadsEveryFieldAtItsOffset()
        {
            var locale = Decode(LocaleBlock(1, '\u00A0', ',', '-', '.', 0x2A, ChartsStrings));
            Assert.NotNull(locale);
            AssertLocale(locale!, FmpDateOrder.DayMonthYear, ',', '\u00A0', '-', '.', " AM", " PM", "$", 0x2A);
        }

        [Fact]
        public void DecodeKeepsLeadingSpacesAndDecodesScsuWindowBytes()
        {
            var strings = new[] { Ascii("  am"), Ascii(" pm"), Ascii("x"), new byte[] { 0x20, 0xA3 } };
            var locale = Decode(LocaleBlock(0, strings: strings));
            Assert.NotNull(locale);
            Assert.Equal("  am", locale!.AmDesignator);
            Assert.Equal(" \u00A3", locale.CurrencySymbol);
        }

        [Fact]
        public void DecodeKeepsTabsLineBreaksAndNulInTheStrings()
        {
            var strings = new[] { Ascii(" \tam"), Ascii(" pm\r\n"), Ascii(""), new byte[] { 0x00, 0x0C, 0x24 } };
            var locale = Decode(LocaleBlock(0, strings: strings));
            Assert.NotNull(locale);
            Assert.Equal(" \tam", locale!.AmDesignator);
            Assert.Equal(" pm\r\n", locale.PmDesignator);
            Assert.Equal("\0\f$", locale.CurrencySymbol);
        }

        [Fact]
        public void DecodeAcceptsYearMonthDay()
        {
            Assert.Equal(FmpDateOrder.YearMonthDay, Decode(LocaleBlock(2, strings: ChartsStrings))!.DateOrder);
        }

        [Fact]
        public void DecodeRejectsATwentyNineByteBlock()
        {
            Assert.Null(Decode(new byte[29]));
            var prefix = new byte[29];
            Array.Copy(LocaleBlock(strings: ChartsStrings), prefix, 29);
            Assert.Null(Decode(prefix));
        }

        [Fact]
        public void DecodeRejectsAThirtyByteBlockWhoseLaterStringsAreMissing()
        {
            Assert.Null(Decode(LocaleBlock(strings: new[] { Ascii("") })));
        }

        [Fact]
        public void DecodeAcceptsFourEmptyStringsInThirtyThreeBytes()
        {
            var block = LocaleBlock(strings: new[] { Ascii(""), Ascii(""), Ascii(""), Ascii("") });
            Assert.Equal(33, block.Length);
            var locale = Decode(block);
            Assert.NotNull(locale);
            Assert.Equal("", locale!.CurrencySymbol);
        }

        [Fact]
        public void DecodeRejectsAStringThatOverrunsTheBlock()
        {
            var block = LocaleBlock(strings: ChartsStrings);
            Assert.NotNull(Decode(block));
            block[block.Length - 2] = 2;
            Assert.Null(Decode(block));
        }

        [Fact]
        public void DecodeRejectsDateOrderThree()
        {
            Assert.Null(Decode(LocaleBlock(3, strings: ChartsStrings)));
        }

        [Fact]
        public void DecodeRejectsEqualDecimalAndThousands()
        {
            Assert.Null(Decode(LocaleBlock(thousands: '.', decimalSeparator: '.', strings: ChartsStrings)));
        }

        [Theory]
        [InlineData('5', '.', '/', ':')]
        [InlineData(',', '0', '/', ':')]
        [InlineData(',', '.', '9', ':')]
        [InlineData(',', '.', '/', '1')]
        [InlineData('\u0000', '.', '/', ':')]
        [InlineData(',', '\t', '/', ':')]
        [InlineData(',', '.', '\u001F', ':')]
        [InlineData(',', '.', '/', '\u007F')]
        public void DecodeRejectsADigitOrControlSeparator(char thousands, char decimalSeparator, char date, char time)
        {
            Assert.Null(Decode(LocaleBlock(0, thousands, decimalSeparator, date, time, strings: ChartsStrings)));
        }

        [Fact]
        public void ConstructorThrowsForANullString()
        {
            Assert.Throws<ArgumentNullException>(() => new FmpLocale(FmpDateOrder.MonthDayYear, '.', ',', '/', ':', null!, "PM", "$"));
            Assert.Throws<ArgumentNullException>(() => new FmpLocale(FmpDateOrder.MonthDayYear, '.', ',', '/', ':', "AM", null!, "$"));
            Assert.Throws<ArgumentNullException>(() => new FmpLocale(FmpDateOrder.MonthDayYear, '.', ',', '/', ':', "AM", "PM", null!));
        }

        [Fact]
        public void ConstructorThrowsForEqualDecimalAndThousands()
        {
            Assert.Throws<ArgumentException>(() => new FmpLocale(FmpDateOrder.MonthDayYear, ',', ',', '/', ':', "AM", "PM", "$"));
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(3)]
        [InlineData(7)]
        public void ConstructorThrowsForAnUndefinedDateOrder(int order)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new FmpLocale((FmpDateOrder)order, '.', ',', '/', ':', "AM", "PM", "$"));
        }

        [Theory]
        [InlineData('5', ',', '/', ':')]
        [InlineData('.', '0', '/', ':')]
        [InlineData('.', ',', '9', ':')]
        [InlineData('.', ',', '/', '1')]
        [InlineData('\u0000', ',', '/', ':')]
        [InlineData('.', '\t', '/', ':')]
        [InlineData('.', ',', '\u001F', ':')]
        [InlineData('.', ',', '/', '\u007F')]
        public void ConstructorThrowsForADigitOrControlSeparator(char decimalSeparator, char thousands, char date, char time)
        {
            Assert.Throws<ArgumentException>(() => new FmpLocale(FmpDateOrder.MonthDayYear, decimalSeparator, thousands, date, time, "AM", "PM", "$"));
        }

        [Fact]
        public void OpenThrowsForAnUndefinedNumberParsingBeforeAnyIo()
        {
            var options = new FmpOpenOptions { NumberParsing = (FmpNumberParsing)2 };
            Assert.Throws<ArgumentOutOfRangeException>(() => FmpFile.Open(new ThrowingStream(), null, options));
            Assert.Throws<ArgumentOutOfRangeException>(() => FmpFile.Open(Path.Combine(Path.GetTempPath(), "fmp-reader-no-such-file.fmp12"), options));
            Assert.Throws<ArgumentOutOfRangeException>(() => FmpFile.Open(FixturePath("fmp12/Charts.fmp12"), new FmpOpenOptions { NumberParsing = (FmpNumberParsing)(-1) }));
            Assert.Throws<ArgumentNullException>(() => FmpFile.Open((Stream)null!, null, options));
            Assert.Throws<ArgumentNullException>(() => FmpFile.Open((string)null!, options));
        }

        // A stream whose every member throws, so any I/O before the options check fails the test.
        private sealed class ThrowingStream : Stream
        {
            public override bool CanRead => throw new InvalidOperationException();
            public override bool CanSeek => throw new InvalidOperationException();
            public override bool CanWrite => throw new InvalidOperationException();
            public override long Length => throw new InvalidOperationException();
            public override long Position { get => throw new InvalidOperationException(); set => throw new InvalidOperationException(); }
            public override void Flush() => throw new InvalidOperationException();
            public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException();
            public override long Seek(long offset, SeekOrigin origin) => throw new InvalidOperationException();
            public override void SetLength(long value) => throw new InvalidOperationException();
            public override void Write(byte[] buffer, int offset, int count) => throw new InvalidOperationException();
        }

        [Fact]
        public void ConstructorSetsLanguageCodeZero()
        {
            var locale = new FmpLocale(FmpDateOrder.YearMonthDay, ',', ' ', '-', '.', "a", "p", "kr");
            AssertLocale(locale, FmpDateOrder.YearMonthDay, ',', ' ', '-', '.', "a", "p", "kr", 0);
        }

        [Fact]
        public void DefaultIsMonthDayYearWithDotDecimal()
        {
            AssertLocale(FmpLocale.Default, FmpDateOrder.MonthDayYear, '.', ',', '/', ':', "AM", "PM", "$", 0);
        }

        [Fact]
        public void OpenOptionsDefaultToStrictWithNoLocaleOrWriter()
        {
            var options = new FmpOpenOptions();
            Assert.Equal(FmpNumberParsing.Strict, options.NumberParsing);
            Assert.Null(options.DefaultLocale);
            Assert.Null(options.Diagnostics);
        }

        [Fact]
        public void NumberParsingIsStrictWithoutOptionsAndFollowsTheOption()
        {
            using (var file = FmpFile.Open(FixturePath("fmp12/Charts.fmp12")))
                Assert.Equal(FmpNumberParsing.Strict, file.NumberParsing);
            using (var file = FmpFile.Open(FixturePath("fmp12/Charts.fmp12"), new FmpOpenOptions()))
                Assert.Equal(FmpNumberParsing.Strict, file.NumberParsing);
            using (var file = FmpFile.Open(FixturePath("fmp12/Charts.fmp12"), new FmpOpenOptions { NumberParsing = FmpNumberParsing.FileMakerDigits }))
                Assert.Equal(FmpNumberParsing.FileMakerDigits, file.NumberParsing);
        }

        // Builds a leaf chain root + leaves, where leaves[i] is (prevId, nextId, payload); ids start at 2.
        private static FmpFile Chain(params (int Prev, int Next, byte[] Payload)[] leaves)
        {
            var blocks = new Block[leaves.Length + 1];
            blocks[0] = new Block { Level = 2 };
            for (int i = 0; i < leaves.Length; i++)
                blocks[i + 1] = new Block { Level = 0, PrevId = leaves[i].Prev, NextId = leaves[i].Next, Payload = leaves[i].Payload };
            return new FmpFile { Header = new Header { VersionNum = 12, XorMask = Mask }, BlockSource = new ArrayBlockSource(blocks) };
        }

        private static readonly byte[] Push2 = { 0x20, 0x02 };
        private static readonly byte[] Push3 = { 0x20, 0x03 };
        private static readonly byte[] Pop = { 0x40 };
        private static readonly byte[] BadCode = { 0x41 };

        // A DATA_SEGMENT with the 1-byte index seg and a two-byte length.
        private static byte[] Segment(int seg, byte[] data) => Concat(new byte[] { 0x07, (byte)seg, (byte)(data.Length >> 8), (byte)data.Length }, data);

        [Fact]
        public void ReadLocaleConcatenatesSegment13ChunksUnderPath2()
        {
            var block = LocaleBlock(strings: ChartsStrings);
            var first = new byte[20];
            var rest = new byte[block.Length - 20];
            Array.Copy(block, first, 20);
            Array.Copy(block, 20, rest, 0, rest.Length);
            var file = Chain((0, 0, Concat(Push2, Segment(13, first), Segment(13, rest), Pop)));
            var locale = file.ReadLocale();
            Assert.NotNull(locale);
            Assert.Equal(" AM", locale!.AmDesignator);
        }

        [Fact]
        public void ReadLocaleIgnoresOtherSegmentsAndDepths()
        {
            var block = LocaleBlock(strings: ChartsStrings);
            Assert.Null(Chain((0, 0, Concat(Push2, Segment(12, block), Pop))).ReadLocale());
            Assert.Null(Chain((0, 0, Concat(Push2, Push3, Segment(13, block), Pop, Pop))).ReadLocale());
            Assert.Null(Chain((0, 0, Concat(Push3, Segment(13, block), Pop))).ReadLocale());
        }

        [Fact]
        public void ReadLocaleStopsOncePathZeroPassesTwo()
        {
            var file = Chain((0, 3, Concat(Push2, Pop, Push3, Segment(1, Ascii("x")), Pop)), (2, 0, Concat(Push3, Pop)));
            Assert.Null(file.ReadLocale());
            var source = (ArrayBlockSource)file.BlockSource!;
            Assert.Equal(2, source.Reads(2));
            Assert.Equal(0, source.Reads(3));
        }

        [Fact]
        public void ReadLocaleWritesNothingAndKeepsTheWriter()
        {
            var diag = new StringWriter();
            var file = Chain((0, 0, Concat(Push2, Pop, BadCode)));
            file.Diagnostics = diag;
            Assert.Null(file.ReadLocale());
            Assert.Same(diag, file.Diagnostics);
            Assert.Equal("", diag.ToString());
        }

        [Fact]
        public void ReadLocaleRestoresTheWriterWhenItsWalkThrows()
        {
            var diag = new StringWriter();
            var file = Chain((0, 0, Concat(Push2, Pop)));
            file.Diagnostics = diag;
            file.Dispose();
            Assert.Throws<ObjectDisposedException>(() => file.ReadLocale());
            Assert.Same(diag, file.Diagnostics);
        }

        [Fact]
        public void LocaleRecordOffsetsNameTheFieldsOfAHandBuiltRecord()
        {
            var block = LocaleBlock(order: 2, thousands: '\u00A0', decimalSeparator: ',', date: '.', time: '-', language: 0x21, strings: ChartsStrings);
            Assert.Equal(13, LocaleRecord.SegmentIndex);
            Assert.Equal(0x21, block[LocaleRecord.LanguageCodeOffset]);
            Assert.Equal(new byte[] { 0x00, 0xA0 }, new[] { block[LocaleRecord.ThousandsSeparatorOffset], block[LocaleRecord.ThousandsSeparatorOffset + 1] });
            Assert.Equal((byte)',', block[LocaleRecord.DecimalSeparatorOffset + 1]);
            Assert.Equal((byte)'.', block[LocaleRecord.DateSeparatorOffset + 1]);
            Assert.Equal((byte)'-', block[LocaleRecord.TimeSeparatorOffset + 1]);
            Assert.Equal(2, block[LocaleRecord.DateOrderOffset]);
            Assert.Equal(3, block[LocaleRecord.StringsOffset]);
            var locale = Decode(block);
            Assert.NotNull(locale);
            AssertLocale(locale!, (FmpDateOrder)2, ',', '\u00A0', '.', '-', " AM", " PM", "$", 0x21);
        }

        [Fact]
        public void ReadLocaleResetsAFailedParseThatProducedChunksB1()
        {
            var file = Chain((0, 0, Concat(Push3, BadCode)));
            Assert.Null(file.ReadLocale());
            Assert.NotNull(file.PartialParseKept);
            Assert.False(file.IsPartialParseKept(2));
        }

        [Fact]
        public void ReadLocaleAbortOverAFailedLeafsPartialChunksKeepsTheParseCode()
        {
            // The push to 3 aborts the walk while the leaf's parse has already failed: the parse code wins and the B1 flag is cleared.
            var file = Chain((0, 0, new byte[] { 0x20, 0x03, 0x00, 0x01, 0x41 }));
            Assert.Null(file.ReadLocale(out FmpError walkError));
            Assert.Equal(FmpError.UnrecognizedCode, walkError);
            Assert.False(file.IsPartialParseKept(2));
        }

        [Fact]
        public void ReadLocaleKeepsABlockFoundBeforeTheFailedParse()
        {
            var file = Chain((0, 0, Concat(Push2, Segment(13, LocaleBlock(strings: ChartsStrings)), Pop, BadCode)));
            Assert.NotNull(file.ReadLocale());
            Assert.False(file.IsPartialParseKept(2));
        }

        private static readonly byte[] Magick = { 0x00, 0x01, 0x00, 0x00, 0x00, 0x02, 0x00, 0x01, 0x00, 0x05, 0x00, 0x02, 0x00, 0x02, 0xC0 };

        // Builds an HBAM7 image of a header, a throwaway sector, a root sector and one leaf holding payload.
        private static byte[] Image(byte[] payload)
        {
            var image = new byte[3 * 4096];
            Magick.CopyTo(image, 0);
            System.Text.Encoding.ASCII.GetBytes("HBAM7").CopyTo(image, 15);
            image[521] = 0x1E;
            image[4096 + 11] = 2;
            image[4096 + 13] = 2;
            payload.CopyTo(image, 2 * 4096 + 20);
            return image;
        }

        [Fact]
        public void OpenReadsASyntheticBlock()
        {
            var image = Image(Concat(Push2, Segment(13, LocaleBlock(1, ' ', ',', '.', '.', 0x07, ChartsStrings)), Pop));
            using var file = FmpFile.Open(new MemoryStream(image));
            Assert.Equal(FmpLocaleSource.File, file.LocaleSource);
            AssertLocale(file.Locale, FmpDateOrder.DayMonthYear, ',', ' ', '.', '.', " AM", " PM", "$", 7);
        }

        [Fact]
        public void OpenFallsBackOnAMalformedBlock()
        {
            var diag = new StringWriter { NewLine = "\n" };
            var image = Image(Concat(Push2, Segment(13, LocaleBlock(3, strings: ChartsStrings)), Pop));
            using var file = FmpFile.Open(new MemoryStream(image), null, new FmpOpenOptions { Diagnostics = diag });
            Assert.Equal(FmpLocaleSource.Default, file.LocaleSource);
            Assert.Same(FmpLocale.Default, file.Locale);
            Assert.Equal("No locale block in file; using default locale (MDY, '.' decimal, '/' date, ':' time)\n", diag.ToString());
        }

        [Fact]
        public void ListTablesStillThrowsAfterTheLocaleWalkMetAFailingFirstLeafB1()
        {
            var diag = new StringWriter { NewLine = "\n" };
            using var file = FmpFile.Open(new MemoryStream(Image(Concat(Push3, BadCode))), null, new FmpOpenOptions { Diagnostics = diag });
            Assert.Equal("No locale block in file; using default locale (MDY, '.' decimal, '/' date, ':' time)\n", diag.ToString());
            Assert.Equal(FmpError.UnrecognizedCode, Assert.Throws<FmpException>(() => file.ListTables()).Code);
            Assert.Equal("No locale block in file; using default locale (MDY, '.' decimal, '/' date, ':' time)\n" +
                         " **** UNRECOGNIZED CODE 0x41 @ [2] *****\nERROR processing block, reporting partial results...\n", diag.ToString());
        }
    }
}
