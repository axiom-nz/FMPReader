using System;
using System.Globalization;
using Xunit;

namespace FmpReader.Tests
{
    public class FmpValueParserTests
    {
        // Charts: MDY, '.' decimal, ',' thousands, "$".
        private static readonly FmpLocale Charts = new FmpLocale(FmpDateOrder.MonthDayYear, '.', ',', '/', ':', " AM", " PM", "$");

        // data.fp7: DMY, ',' decimal, NBSP thousands, " $".
        private static readonly FmpLocale DataFp7 = new FmpLocale(FmpDateOrder.DayMonthYear, ',', '\u00A0', '/', ':', " am", " pm", " $");

        // A DMY '.' locale like most customer fp7 files.
        private static readonly FmpLocale DmyDot = new FmpLocale(FmpDateOrder.DayMonthYear, '.', ',', '/', ':', "AM", "PM", "$");

        private static FmpLocale LocaleNamed(string name) => name switch
        {
            "charts" => Charts,
            "data" => DataFp7,
            "dmy" => DmyDot,
            _ => throw new ArgumentException(name),
        };

        private static string Invariant(decimal value) => value.ToString(CultureInfo.InvariantCulture);

        // Asserts the status, and the bits and invariant string of the value; a non-converted status must leave value as 0m with scale 0.
        private static void AssertNumber(FmpLocale locale, string text, FmpNumberParsing mode, FmpValueStatus status, string? expected)
        {
            var actual = FmpValueParser.TryParseNumber(text, locale, mode, out var value);
            Assert.Equal(status, actual);
            if (status == FmpValueStatus.Converted || status == FmpValueStatus.Extracted)
            {
                Assert.Equal(decimal.GetBits(decimal.Parse(expected!, NumberStyles.Float, CultureInfo.InvariantCulture)), decimal.GetBits(value));
                Assert.Equal(expected, Invariant(value));
            }
            else
            {
                Assert.Equal(new int[4], decimal.GetBits(value));
            }
        }

        // Asserts that both modes give Converted with the same value.
        private static void AssertConverts(FmpLocale locale, string text, string expected)
        {
            AssertNumber(locale, text, FmpNumberParsing.Strict, FmpValueStatus.Converted, expected);
            AssertNumber(locale, text, FmpNumberParsing.FileMakerDigits, FmpValueStatus.Converted, expected);
        }

        // Asserts that Strict gives Unconverted and FileMakerDigits gives the stated status and value.
        private static void AssertRejects(FmpLocale locale, string text, FmpValueStatus digits, string? extracted)
        {
            AssertNumber(locale, text, FmpNumberParsing.Strict, FmpValueStatus.Unconverted, null);
            AssertNumber(locale, text, FmpNumberParsing.FileMakerDigits, digits, extracted);
        }

        [Theory]
        [InlineData("charts", "56", "56")]
        [InlineData("dmy", "56", "56")]
        [InlineData("data", "56", "56")]
        [InlineData("charts", "0.79 ", "0.79")]
        [InlineData("dmy", "0.79 ", "0.79")]
        [InlineData("data", "0,79 ", "0.79")]
        [InlineData("charts", ".57999999999999996", "0.57999999999999996")]
        [InlineData("dmy", ".57999999999999996", "0.57999999999999996")]
        [InlineData("data", ",57999999999999996", "0.57999999999999996")]
        [InlineData("charts", "202.3618870571564257", "202.3618870571564257")]
        [InlineData("dmy", "202.3618870571564257", "202.3618870571564257")]
        [InlineData("data", "202,3618870571564257", "202.3618870571564257")]
        [InlineData("charts", "31.8750", "31.8750")]
        [InlineData("dmy", "31.8750", "31.8750")]
        [InlineData("data", "31,8750", "31.8750")]
        [InlineData("charts", ".47767319297417998314", "0.47767319297417998314")]
        [InlineData("dmy", ".47767319297417998314", "0.47767319297417998314")]
        [InlineData("data", ",47767319297417998314", "0.47767319297417998314")]
        [InlineData("charts", "$1,234.50", "1234.50")]
        [InlineData("dmy", "$1,234.50", "1234.50")]
        [InlineData("data", "$1\u00A0234,50", "1234.50")]
        [InlineData("data", "1\u00A0234,50 $", "1234.50")]
        [InlineData("charts", "1,234,567", "1234567")]
        [InlineData("dmy", "1,234,567", "1234567")]
        [InlineData("data", "1\u00A0234\u00A0567", "1234567")]
        [InlineData("charts", "-.5", "-0.5")]
        [InlineData("dmy", "-.5", "-0.5")]
        [InlineData("data", "-,5", "-0.5")]
        [InlineData("charts", "5.", "5")]
        [InlineData("dmy", "5.", "5")]
        [InlineData("data", "5,", "5")]
        [InlineData("charts", "1E-05", "0.00001")]
        [InlineData("dmy", "1E-05", "0.00001")]
        [InlineData("data", "1E-05", "0.00001")]
        [InlineData("charts", "007", "7")]
        [InlineData("dmy", "007", "7")]
        [InlineData("data", "007", "7")]
        [InlineData("charts", "-0", "0")]
        [InlineData("dmy", "-0", "0")]
        [InlineData("data", "-0", "0")]
        public void ConvertsInBothModes(string locale, string text, string expected)
        {
            AssertConverts(LocaleNamed(locale), text, expected);
        }

        [Theory]
        [InlineData("charts", "1,5", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "15")]
        [InlineData("dmy", "1,5", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "15")]
        [InlineData("data", "1.5", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "15")]
        [InlineData("charts", "1..5", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "1.5")]
        [InlineData("dmy", "1..5", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "1.5")]
        [InlineData("data", "1,,5", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "1.5")]
        [InlineData("charts", "12 kg", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "12")]
        [InlineData("dmy", "12 kg", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "12")]
        [InlineData("data", "12 kg", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "12")]
        [InlineData("charts", "abc", FmpValueStatus.Unconverted, FmpValueStatus.Unconverted, null)]
        [InlineData("dmy", "abc", FmpValueStatus.Unconverted, FmpValueStatus.Unconverted, null)]
        [InlineData("data", "abc", FmpValueStatus.Unconverted, FmpValueStatus.Unconverted, null)]
        [InlineData("charts", "?", FmpValueStatus.Unconverted, FmpValueStatus.Unconverted, null)]
        [InlineData("dmy", "?", FmpValueStatus.Unconverted, FmpValueStatus.Unconverted, null)]
        [InlineData("data", "?", FmpValueStatus.Unconverted, FmpValueStatus.Unconverted, null)]
        [InlineData("charts", "(5)", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "5")]
        [InlineData("dmy", "(5)", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "5")]
        [InlineData("data", "(5)", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "5")]
        [InlineData("charts", "5%", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "5")]
        [InlineData("dmy", "5%", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "5")]
        [InlineData("data", "5%", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "5")]
        [InlineData("charts", "123456789012345678901234567890", FmpValueStatus.Unconverted, FmpValueStatus.Unconverted, null)]
        [InlineData("dmy", "123456789012345678901234567890", FmpValueStatus.Unconverted, FmpValueStatus.Unconverted, null)]
        [InlineData("data", "123456789012345678901234567890", FmpValueStatus.Unconverted, FmpValueStatus.Unconverted, null)]
        [InlineData("charts", "1E40", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "140")]
        [InlineData("dmy", "1E40", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "140")]
        [InlineData("data", "1E40", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "140")]
        [InlineData("charts", "12\r\n34", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "1234")]
        [InlineData("dmy", "12\n34", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "1234")]
        [InlineData("data", "12\r34", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "1234")]
        [InlineData("charts", "", FmpValueStatus.Blank, FmpValueStatus.Blank, null)]
        [InlineData("dmy", "", FmpValueStatus.Blank, FmpValueStatus.Blank, null)]
        [InlineData("data", "", FmpValueStatus.Blank, FmpValueStatus.Blank, null)]
        [InlineData("charts", "  \t ", FmpValueStatus.Blank, FmpValueStatus.Blank, null)]
        [InlineData("dmy", " \r\n\u00A0", FmpValueStatus.Blank, FmpValueStatus.Blank, null)]
        [InlineData("data", "\u202F \u00A0\t", FmpValueStatus.Blank, FmpValueStatus.Blank, null)]
        public void StrictRejectsAndFileMakerDigitsExtracts(string locale, string text, FmpValueStatus strict,
                                                                             FmpValueStatus digits, string? extracted)
        {
            AssertNumber(LocaleNamed(locale), text, FmpNumberParsing.Strict, strict, null);
            AssertNumber(LocaleNamed(locale), text, FmpNumberParsing.FileMakerDigits, digits, extracted);
        }

        [Theory]
        [InlineData("12 kg", "12")]
        [InlineData("abc12", "12")]
        [InlineData("€1,234.50", "1234.50")]
        [InlineData("1,5", "15")]
        [InlineData("1.2.3", "1.23")]
        [InlineData("(5)", "5")]
        [InlineData("-$5 approx", "-5")]
        [InlineData("5-3", "53")]
        [InlineData("call 555-1234", "5551234")]
        public void FileMakerDigitsExampleTable(string text, string expected)
        {
            AssertRejects(Charts, text, FmpValueStatus.Extracted, expected);
        }

        [Theory]
        [InlineData("a.5", "0.5")]
        [InlineData("x.5.5", "0.55")]
        [InlineData(".-5", "-0.5")]
        [InlineData("--5", "-5")]
        [InlineData("+-5", "-5")]
        [InlineData("-$-5", "-5")]
        [InlineData("+5-", "5")]
        [InlineData("-0 kg", "0")]
        [InlineData("5.kg", "5")]
        [InlineData("1E0005", "10005")]
        [InlineData(".5-.75", "0.575")]
        [InlineData("1-2", "12")]
        [InlineData("1/2", "12")]
        [InlineData(".5\"", "0.5")]
        [InlineData("5#", "5")]
        [InlineData("AB123456789", "123456789")]
        public void FileMakerDigitsSeparatorAndSign(string text, string expected)
        {
            AssertRejects(Charts, text, FmpValueStatus.Extracted, expected);
        }

        [Theory]
        [InlineData("-")]
        [InlineData(".")]
        [InlineData("-.")]
        [InlineData("$")]
        public void FileMakerDigitsWithoutDigitIsUnconverted(string text)
        {
            AssertRejects(Charts, text, FmpValueStatus.Unconverted, null);
        }

        [Theory]
        [InlineData("1234567890123456789012345678", "1234567890123456789012345678")]
        [InlineData("12345678901234567890123456789", "12345678901234567890123456789")]
        [InlineData("79228162514264337593543950335", "79228162514264337593543950335")]
        [InlineData("-79228162514264337593543950335", "-79228162514264337593543950335")]
        [InlineData("0.1234567890123456789012345678", "0.1234567890123456789012345678")]
        [InlineData("1.0000000000000000000000000000", "1.0000000000000000000000000000")]
        [InlineData("1.2345678901234567890123456789", "1.2345678901234567890123456789")]
        [InlineData("00000000000000000000000000000000001", "1")]
        public void ExactAtTheBoundary(string text, string expected)
        {
            AssertConverts(Charts, text, expected);
        }

        [Theory]
        [InlineData("99999999999999999999999999999")]
        [InlineData("79228162514264337593543950336")]
        [InlineData("-79228162514264337593543950336")]
        [InlineData("0.12345678901234567890123456789")]
        [InlineData("1.00000000000000000000000000000")]
        [InlineData("123456789012.345678901234567890")]
        public void PastTheBoundaryIsUnconvertedInBothModes(string text)
        {
            AssertRejects(Charts, text, FmpValueStatus.Unconverted, null);
        }

        [Theory]
        [InlineData("x79228162514264337593543950335", FmpValueStatus.Extracted, "79228162514264337593543950335")]
        [InlineData("x79228162514264337593543950336", FmpValueStatus.Unconverted, null)]
        [InlineData("x0.1234567890123456789012345678", FmpValueStatus.Extracted, "0.1234567890123456789012345678")]
        [InlineData("x0.12345678901234567890123456789", FmpValueStatus.Unconverted, null)]
        [InlineData("x1234567890123456789012345678", FmpValueStatus.Extracted, "1234567890123456789012345678")]
        [InlineData("x99999999999999999999999999999", FmpValueStatus.Unconverted, null)]
        public void ExtractionAppliesTheSameLimits(string text, FmpValueStatus status, string? expected)
        {
            AssertRejects(Charts, text, status, expected);
        }

        [Theory]
        [InlineData("1E-05", "0.00001")]
        [InlineData("1e-5", "0.00001")]
        [InlineData("1.5E3", "1500")]
        [InlineData("1.5e+3", "1500")]
        [InlineData("1.50E1", "15.0")]
        [InlineData("12E-1", "1.2")]
        [InlineData(".5E1", "5")]
        [InlineData("5.E2", "500")]
        [InlineData("-1E-2", "-0.01")]
        [InlineData("2E0", "2")]
        [InlineData("1E005", "100000")]
        [InlineData("1E28", "10000000000000000000000000000")]
        [InlineData("1E-28", "0.0000000000000000000000000001")]
        [InlineData("0.00000000000000000000000000000001E10", "0.0000000000000000000001")]
        [InlineData("0E999", "0")]
        [InlineData("$1.5E3", "1500")]
        [InlineData("1.5E3 $", "1500")]
        public void FoldsTheExponentIntoTheScale(string text, string expected)
        {
            AssertConverts(Charts, text, expected);
        }

        [Theory]
        [InlineData("1E29", "129")]
        [InlineData("1E-29", "129")]
        [InlineData("1E0005", "10005")]
        [InlineData("1E1000", "11000")]
        [InlineData("1E", "1")]
        [InlineData("1E+", "1")]
        [InlineData("E5", "5")]
        [InlineData("1E 5", "15")]
        [InlineData("1E5.", "15")]
        [InlineData("1E--5", "15")]
        public void RejectsABadExponent(string text, string extracted)
        {
            AssertRejects(Charts, text, FmpValueStatus.Extracted, extracted);
        }

        [Theory]
        [InlineData("31.8750", 318750, 4)]
        [InlineData("5.", 5, 0)]
        [InlineData("1E-05", 1, 5)]
        [InlineData("1.5E3", 1500, 0)]
        [InlineData("1.50E1", 150, 1)]
        [InlineData(".000", 0, 3)]
        public void KeepsTheScale(string text, int mantissa, int scale)
        {
            Assert.Equal(FmpValueStatus.Converted, FmpValueParser.TryParseNumber(text, Charts, FmpNumberParsing.Strict, out var value));
            Assert.Equal(new[] { mantissa, 0, 0, scale << 16 }, decimal.GetBits(value));
            Assert.Equal(FmpValueStatus.Converted, FmpValueParser.TryParseNumber(text, Charts, FmpNumberParsing.FileMakerDigits, out value));
            Assert.Equal(new[] { mantissa, 0, 0, scale << 16 }, decimal.GetBits(value));
        }

        [Fact]
        public void NegativeZeroHasNoSignBit()
        {
            Assert.Equal(FmpValueStatus.Converted, FmpValueParser.TryParseNumber("-0.00", Charts, FmpNumberParsing.Strict, out var value));
            Assert.Equal(new[] { 0, 0, 0, 2 << 16 }, decimal.GetBits(value));
            Assert.Equal(FmpValueStatus.Extracted, FmpValueParser.TryParseNumber("-0 kg", Charts, FmpNumberParsing.FileMakerDigits, out value));
            Assert.Equal(new int[4], decimal.GetBits(value));
        }

        [Theory]
        [InlineData("1\u00A0234", "1234")]
        [InlineData("1\u202F234", "1234")]
        [InlineData("1 234", "1234")]
        [InlineData("1 234\u202F567\u00A0890,5", "1234567890.5")]
        [InlineData("$ 1 234", "1234")]
        [InlineData("1 234 $", "1234")]
        public void SpaceGroupsInTheNoBreakSpaceLocale(string text, string expected)
        {
            AssertConverts(DataFp7, text, expected);
        }

        [Theory]
        [InlineData("charts", "1\u00A0234", "1234")]
        [InlineData("charts", "1 234", "1234")]
        [InlineData("charts", "1\u202F234", "1234")]
        [InlineData("charts", "12,34", "1234")]
        [InlineData("charts", "1,2345", "12345")]
        [InlineData("charts", "1234,567", "1234567")]
        [InlineData("charts", ",123", "123")]
        [InlineData("charts", "1,,234", "1234")]
        [InlineData("charts", "1,234,", "1234")]
        [InlineData("charts", "1.234,5", "1.2345")]
        [InlineData("charts", "1.2,345", "1.2345")]
        [InlineData("dmy", "12,34", "1234")]
        [InlineData("dmy", "1,2345", "12345")]
        [InlineData("dmy", "1.234,5", "1.2345")]
        [InlineData("data", "12\u00A034", "1234")]
        [InlineData("data", "1\u00A02345", "12345")]
        [InlineData("data", "1234\u00A0567", "1234567")]
        [InlineData("data", "1,234\u00A0567", "1.234567")]
        [InlineData("data", "1.234,5", "1234.5")]
        public void RejectsABadGrouping(string locale, string text, string extracted)
        {
            AssertRejects(LocaleNamed(locale), text, FmpValueStatus.Extracted, extracted);
        }

        [Theory]
        [InlineData("--5", "-5")]
        [InlineData("+-5", "-5")]
        [InlineData("-+5", "-5")]
        [InlineData("-$-5", "-5")]
        [InlineData("+$+5", "5")]
        [InlineData("- 5", "-5")]
        [InlineData("$- 5", "-5")]
        [InlineData("5-", "5")]
        [InlineData("$5 $", "5")]
        [InlineData("€5", "5")]
        [InlineData("5 €", "5")]
        [InlineData("5 approx", "5")]
        [InlineData("1\t5", "15")]
        [InlineData("5\r6", "56")]
        [InlineData("$\t5", "5")]
        [InlineData("5\t$", "5")]
        [InlineData("$$5", "5")]
        public void RejectsSignCurrencyAndControlMisuse(string text, string extracted)
        {
            AssertRejects(Charts, text, FmpValueStatus.Extracted, extracted);
        }

        [Theory]
        [InlineData("charts", "5 $", "5")]
        [InlineData("dmy", "5 $", "5")]
        [InlineData("data", "5 $", "5")]
        [InlineData("charts", "5$", "5")]
        [InlineData("charts", "$5", "5")]
        [InlineData("charts", "$ 5", "5")]
        [InlineData("charts", "$\u00A05", "5")]
        [InlineData("charts", "-$5", "-5")]
        [InlineData("charts", "$-5", "-5")]
        [InlineData("charts", "$ -5", "-5")]
        [InlineData("charts", "+5", "5")]
        [InlineData("charts", "-5 $", "-5")]
        [InlineData("data", "$-5", "-5")]
        public void AcceptsTheFileCurrencyAndOneSign(string locale, string text, string expected)
        {
            AssertConverts(LocaleNamed(locale), text, expected);
        }

        [Theory]
        [InlineData("\t56", "56")]
        [InlineData("56\r\n", "56")]
        [InlineData("\n\r56\t", "56")]
        [InlineData("\u00A056\u00A0", "56")]
        [InlineData("\u202F 5.5 \u202F", "5.5")]
        public void TrimsWhitespaceAtBothEnds(string text, string expected)
        {
            AssertConverts(Charts, text, expected);
        }

        [Theory]
        [InlineData("")]
        [InlineData("  ")]
        public void EmptyCurrencyAcceptsNone(string currency)
        {
            var locale = new FmpLocale(FmpDateOrder.DayMonthYear, '.', ',', '/', ':', "AM", "PM", currency);
            AssertConverts(locale, "5", "5");
            AssertRejects(locale, "$5", FmpValueStatus.Extracted, "5");
            AssertConverts(locale, "5 ", "5");
        }

        [Fact]
        public void MultiCharacterCurrency()
        {
            var locale = new FmpLocale(FmpDateOrder.DayMonthYear, ',', '.', '/', ':', "AM", "PM", " EUR ");
            AssertConverts(locale, "5EUR", "5");
            AssertConverts(locale, "EUR 1.234,5", "1234.5");
            AssertConverts(locale, "1E2 EUR", "100");
            AssertRejects(locale, "5 EU", FmpValueStatus.Extracted, "5");
        }

        [Fact]
        public void NullIsBlank()
        {
            AssertNumber(Charts, null!, FmpNumberParsing.Strict, FmpValueStatus.Blank, null);
            AssertNumber(Charts, null!, FmpNumberParsing.FileMakerDigits, FmpValueStatus.Blank, null);
        }

        [Fact]
        public void IgnoresTheCurrentCulture()
        {
            var saved = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("fr-FR");
                ConvertsInBothModes("charts", "202.3618870571564257", "202.3618870571564257");
                ConvertsInBothModes("charts", "$1,234.50", "1234.50");
                ConvertsInBothModes("data", "1\u00A0234,50 $", "1234.50");
                StrictRejectsAndFileMakerDigitsExtracts("charts", "1,5", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "15");
                FoldsTheExponentIntoTheScale("1.5E3", "1500");
            }
            finally
            {
                CultureInfo.CurrentCulture = saved;
            }
        }
    }
}
