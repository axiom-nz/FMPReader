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
        [InlineData("charts", "(5)", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "-5")]
        [InlineData("dmy", "(5)", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "-5")]
        [InlineData("data", "(5)", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "-5")]
        [InlineData("charts", "5%", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "5")]
        [InlineData("dmy", "5%", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "5")]
        [InlineData("data", "5%", FmpValueStatus.Unconverted, FmpValueStatus.Extracted, "5")]
        [InlineData("charts", "123456789012345678901234567890", FmpValueStatus.Unconverted, FmpValueStatus.Unconverted, null)]
        [InlineData("dmy", "123456789012345678901234567890", FmpValueStatus.Unconverted, FmpValueStatus.Unconverted, null)]
        [InlineData("data", "123456789012345678901234567890", FmpValueStatus.Unconverted, FmpValueStatus.Unconverted, null)]
        [InlineData("charts", "1E40", FmpValueStatus.Unconverted, FmpValueStatus.Unconverted, null)]
        [InlineData("dmy", "1E40", FmpValueStatus.Unconverted, FmpValueStatus.Unconverted, null)]
        [InlineData("data", "1E40", FmpValueStatus.Unconverted, FmpValueStatus.Unconverted, null)]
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
        [InlineData("(5)", "-5")]
        [InlineData("($5)", "-5")]
        [InlineData("$(5)", "-5")]
        [InlineData("(5)x", "-5")]
        [InlineData("+(5)", "-5")]
        [InlineData("(5", "5")]
        [InlineData("(x)5", "5")]
        [InlineData("(-5", "5")]
        [InlineData("()5", "5")]
        [InlineData("-$5 approx", "-5")]
        [InlineData("+-5", "5")]
        [InlineData("\u22125x", "-5")]
        [InlineData("5-3", "53")]
        [InlineData("call 555-1234", "5551234")]
        [InlineData("1\r2", "12")]
        public void FileMakerDigitsExampleTable(string text, string expected)
        {
            AssertRejects(Charts, text, FmpValueStatus.Extracted, expected);
        }

        [Theory]
        [InlineData("a.5", "0.5")]
        [InlineData("x.5.5", "0.55")]
        [InlineData(".-5", "-0.5")]
        [InlineData("--5", "-5")]
        [InlineData("+-5", "5")]
        [InlineData("-$-5", "-5")]
        [InlineData("+5-", "5")]
        [InlineData("-0 kg", "0")]
        [InlineData("5.kg", "5")]
        [InlineData(".5-.75", "0.575")]
        [InlineData("1-2", "12")]
        [InlineData("1/2", "12")]
        [InlineData(".5\"", "0.5")]
        [InlineData("5#", "5")]
        [InlineData("AB123456789", "123456789")]
        [InlineData("(1e999)", "-1999")]
        [InlineData("1e999 kg", "1999")]
        public void FileMakerDigitsSeparatorAndSign(string text, string expected)
        {
            AssertRejects(Charts, text, FmpValueStatus.Extracted, expected);
        }

        [Theory]
        [InlineData("(1)2", "-12")]
        [InlineData("(5", "5")]
        [InlineData("(()5)", "5")]
        [InlineData("((5)", "-5")]
        [InlineData("5(3)", "53")]
        [InlineData("1(2)", "12")]
        [InlineData("x(5)x", "-5")]
        [InlineData("()5", "5")]
        [InlineData("(x)-5", "5")]
        [InlineData("-(x)5", "-5")]
        [InlineData(")-5", "-5")]
        [InlineData("-(5)", "-5")]
        [InlineData("(-5)", "-5")]
        [InlineData("+-5", "5")]
        [InlineData("-+5", "-5")]
        [InlineData("\u22125", "-5")]
        [InlineData("\u22125x", "-5")]
        [InlineData("5\u22123", "53")]
        [InlineData("\u20135x", "5")]
        [InlineData("(\u22125)", "-5")]
        [InlineData("+(\u22125)", "-5")]
        [InlineData("(.5)", "-0.5")]
        [InlineData("(1,234.50)", "-1234.50")]
        [InlineData("(-0)", "0")]
        [InlineData("A-5", "-5")]
        [InlineData("(5)-3", "-53")]
        [InlineData("(5)(3)", "-53")]
        [InlineData(")(5)", "-5")]
        public void FileMakerDigitsSignMarksAndParentheses(string text, string expected)
        {
            AssertRejects(Charts, text, FmpValueStatus.Extracted, expected);
        }

        [Theory]
        [InlineData("12\uFF13", "123")]
        [InlineData("\uFF11\uFF12\uFF13x", "123")]
        [InlineData("(\uFF15)", "-5")]
        [InlineData("\uFF0D5", "-5")]
        [InlineData("\uFE635", "-5")]
        [InlineData("\u20105", "-5")]
        [InlineData("\u20115", "-5")]
        [InlineData("\u00AD5", "-5")]
        [InlineData("\uFF0B\uFF0D5", "5")]
        [InlineData("\uFF085\uFF09", "-5")]
        [InlineData("(5\uFF09", "-5")]
        [InlineData("\uFF08x\uFF09-5", "5")]
        [InlineData("\uFF15\uFF0E\uFF15", "5.5")]
        [InlineData("1\uFF0E5", "1.5")]
        [InlineData("\uFF11\uFF0C\uFF15", "15")]
        [InlineData("\u20135", "5")]
        [InlineData("\u20145", "5")]
        [InlineData("\u20125", "5")]
        [InlineData("\u207B5", "5")]
        [InlineData("\u20155", "5")]
        [InlineData("\u208B5", "5")]
        [InlineData("\uFE585", "5")]
        [InlineData("\uFF085)", "-5")]
        [InlineData("\uFF0D(5)", "-5")]
        [InlineData("5\uFF0D3", "53")]
        [InlineData("\uFF11e3", "13")]
        public void FileMakerDigitsUnicodeForms(string text, string expected)
        {
            AssertRejects(Charts, text, FmpValueStatus.Extracted, expected);
        }

        [Theory]
        [InlineData("1\uFF0E5", "15")]
        [InlineData("\uFF15\uFF0C\uFF15", "55")]
        public void FileMakerDigitsFullWidthStopIsNotTheCommaDecimal(string text, string expected)
        {
            AssertRejects(DataFp7, text, FmpValueStatus.Extracted, expected);
        }

        [Fact]
        public void FileMakerDigitsParenthesesInACommaLocale()
        {
            AssertRejects(DataFp7, "(1.234,50)", FmpValueStatus.Extracted, "-1234.50");
        }

        [Theory]
        [InlineData("-")]
        [InlineData(".")]
        [InlineData("-.")]
        [InlineData("$")]
        [InlineData("\u0665x")]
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
        [InlineData("0E1000", "0")]
        [InlineData("1E0005", "100000")]
        [InlineData("1E-0003", "0.001")]
        [InlineData("1E0000000028", "10000000000000000000000000000")]
        [InlineData("-0E1000", "0")]
        [InlineData("$1.5E3", "1500")]
        [InlineData("1.5E3 $", "1500")]
        public void FoldsTheExponentIntoTheScale(string text, string expected)
        {
            AssertConverts(Charts, text, expected);
        }

        [Theory]
        [InlineData("1E", "1")]
        [InlineData("1E+", "1")]
        [InlineData("E5", "5")]
        [InlineData("1E 5", "15")]
        [InlineData("1E5.", "15")]
        [InlineData("1E--5", "15")]
        [InlineData("1e3x", "13")]
        public void RejectsABadExponent(string text, string extracted)
        {
            AssertRejects(Charts, text, FmpValueStatus.Extracted, extracted);
        }

        [Theory]
        [InlineData("1e999")]
        [InlineData("1e4000")]
        [InlineData("1E1000")]
        [InlineData("1E0040")]
        [InlineData("1E-0029")]
        [InlineData("1E29")]
        [InlineData("1E-29")]
        [InlineData("1E40")]
        [InlineData("-1e999")]
        [InlineData("$1e999")]
        [InlineData("123456789012345678901234567890")]
        [InlineData("1,234,567,890,123,456,789,012,345,678,901")]
        [InlineData(".12345678901234567890123456789")]
        [InlineData("0.12345678901234567890123456789")]
        [InlineData("123456789012345678901234567890e-5")]
        public void AValidShapePastTheLimitsIsNeverExtracted(string text)
        {
            AssertRejects(Charts, text, FmpValueStatus.Unconverted, null);
        }

        [Fact]
        public void AThousandDigitExponentIsOutOfRange()
        {
            AssertRejects(Charts, "1E" + new string('9', 1000), FmpValueStatus.Unconverted, null);
            AssertRejects(Charts, "1E-" + new string('9', 1000), FmpValueStatus.Unconverted, null);
            AssertRejects(Charts, "1E" + new string('4', 1000), FmpValueStatus.Unconverted, null);
        }

        [Fact]
        public void ALongExponentIsFoldedByItsWholeValue()
        {
            AssertRejects(Charts, "0." + new string('0', 199998) + "1e1999999", FmpValueStatus.Unconverted, null);
            AssertRejects(Charts, "0." + new string('0', 199998) + "15e1999999", FmpValueStatus.Unconverted, null);
            AssertConverts(Charts, "0." + new string('0', 99999) + "1e100000", "1");
            AssertConverts(Charts, "0." + new string('0', 100000) + "1e100001", "1");
            AssertConverts(Charts, "0." + new string('0', 100000) + "15e100001", "1.5");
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
        [InlineData("+-5", "5")]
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
            AssertRejects(locale, "5eur", FmpValueStatus.Extracted, "5");
            AssertRejects(locale, "eur 5", FmpValueStatus.Extracted, "5");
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

        // A DMY locale whose own date separator is none of the fixed ones.
        private static readonly FmpLocale Underscore = new FmpLocale(FmpDateOrder.DayMonthYear, '.', ',', '_', ':', "AM", "PM", "$");

        // A YMD locale.
        private static readonly FmpLocale Ymd = new FmpLocale(FmpDateOrder.YearMonthDay, '.', ',', '/', ':', "AM", "PM", "$");

        // A locale whose time separator is '.' and whose designators are multi-character.
        private static readonly FmpLocale DotTime = new FmpLocale(FmpDateOrder.DayMonthYear, ',', '.', '/', '.', " a.m. ", " p.m. ", "$");

        // A locale with empty designators.
        private static readonly FmpLocale NoDesignators = new FmpLocale(FmpDateOrder.MonthDayYear, '.', ',', '/', ':', "", "  ", "$");

        private static FmpLocale DateLocaleNamed(string name) => name switch
        {
            "underscore" => Underscore,
            "ymd" => Ymd,
            "dottime" => DotTime,
            "nodesignators" => NoDesignators,
            _ => LocaleNamed(name),
        };

        private static void AssertDate(FmpLocale locale, string text, int year, int month, int day)
        {
            Assert.True(FmpValueParser.TryParseDate(text, locale, out var value));
            Assert.Equal(new DateTime(year, month, day), value);
            Assert.Equal(DateTimeKind.Unspecified, value.Kind);
            Assert.Equal(TimeSpan.Zero, value.TimeOfDay);
        }

        private static void AssertNoDate(FmpLocale locale, string text)
        {
            Assert.False(FmpValueParser.TryParseDate(text, locale, out var value));
            Assert.Equal(default, value);
        }

        private static void AssertTime(FmpLocale locale, string text, string expected)
        {
            Assert.True(FmpValueParser.TryParseTime(text, locale, out var value));
            Assert.Equal(TimeSpan.ParseExact(expected, "c", CultureInfo.InvariantCulture), value);
        }

        private static void AssertNoTime(FmpLocale locale, string text)
        {
            Assert.False(FmpValueParser.TryParseTime(text, locale, out var value));
            Assert.Equal(default, value);
        }

        private static void AssertTimestamp(FmpLocale locale, string text, string expected)
        {
            Assert.True(FmpValueParser.TryParseTimestamp(text, locale, out var value));
            Assert.Equal(DateTime.ParseExact(expected, "yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture), value);
            Assert.Equal(DateTimeKind.Unspecified, value.Kind);
        }

        private static void AssertNoTimestamp(FmpLocale locale, string text)
        {
            Assert.False(FmpValueParser.TryParseTimestamp(text, locale, out var value));
            Assert.Equal(default, value);
        }

        [Theory]
        [InlineData("data", "17/01/2005", 2005, 1, 17)]
        [InlineData("data", "1/02/2005", 2005, 2, 1)]
        [InlineData("data", "01/02/2005", 2005, 2, 1)]
        [InlineData("data", "17-01-2005", 2005, 1, 17)]
        [InlineData("data", "17.01.2005", 2005, 1, 17)]
        [InlineData("data", "17\\01\\2005", 2005, 1, 17)]
        [InlineData("dmy", "17/01/2005", 2005, 1, 17)]
        [InlineData("dmy", "1/02/2005", 2005, 2, 1)]
        [InlineData("dmy", "01/02/2005", 2005, 2, 1)]
        [InlineData("dmy", "17-01-2005", 2005, 1, 17)]
        [InlineData("dmy", "17.01.2005", 2005, 1, 17)]
        [InlineData("dmy", "17\\01\\2005", 2005, 1, 17)]
        [InlineData("charts", "01/17/2005", 2005, 1, 17)]
        [InlineData("charts", "1/02/2005", 2005, 1, 2)]
        [InlineData("charts", "01/02/2005", 2005, 1, 2)]
        [InlineData("charts", "01-17-2005", 2005, 1, 17)]
        [InlineData("charts", "01.17.2005", 2005, 1, 17)]
        [InlineData("charts", "01\\17\\2005", 2005, 1, 17)]
        [InlineData("underscore", "17_01_2005", 2005, 1, 17)]
        [InlineData("underscore", "17/01/2005", 2005, 1, 17)]
        [InlineData("ymd", "2005/01/17", 2005, 1, 17)]
        [InlineData("ymd", "2005-1-7", 2005, 1, 7)]
        [InlineData("ymd", "2005-01-17", 2005, 1, 17)]
        [InlineData("ymd", "2005.01.17", 2005, 1, 17)]
        [InlineData("ymd", "2005\\01\\7", 2005, 1, 7)]
        [InlineData("charts", "1/17/4000", 4000, 1, 17)]
        [InlineData("data", " 17/01/2005\t", 2005, 1, 17)]
        [InlineData("data", "\u0085 17/01/2005\u2028", 2005, 1, 17)]
        [InlineData("data", "\u00A017/01/2005\r\n", 2005, 1, 17)]
        public void ParsesDates(string locale, string text, int year, int month, int day)
        {
            AssertDate(DateLocaleNamed(locale), text, year, month, day);
        }

        [Theory]
        [InlineData("data", "30/02/2005")]
        [InlineData("data", "17/01/05")]
        [InlineData("data", "17/01/-2005")]
        [InlineData("data", "17/01-2005")]
        [InlineData("data", "17-01/2005")]
        [InlineData("data", "17.01/2005")]
        [InlineData("data", "2005-01/17")]
        [InlineData("data", "?")]
        [InlineData("data", "Springfield")]
        [InlineData("data", "17/01/2005 5:00 PM")]
        [InlineData("data", "17/01/2005 17:00")]
        [InlineData("data", "Monday 17/01/2005")]
        [InlineData("data", "17/01/2005x")]
        [InlineData("data", "17/01/2005/")]
        [InlineData("dmy", "30/02/2005")]
        [InlineData("dmy", "17/01/05")]
        [InlineData("dmy", "17/01-2005")]
        [InlineData("dmy", "?")]
        [InlineData("dmy", "Springfield")]
        [InlineData("dmy", "17/01/2005 5:00 PM")]
        [InlineData("charts", "02/30/2005")]
        [InlineData("charts", "01/17/05")]
        [InlineData("charts", "01/17-2005")]
        [InlineData("charts", "?")]
        [InlineData("charts", "Springfield")]
        [InlineData("charts", "01/17/2005 5:00 PM")]
        [InlineData("charts", "17/01/2005")]
        [InlineData("data", "01/17/2005")]
        [InlineData("data", "17/01/205")]
        [InlineData("data", "17/01/02005")]
        [InlineData("data", "017/01/2005")]
        [InlineData("data", "17/001/2005")]
        [InlineData("data", "205-01-17")]
        [InlineData("data", "02005-01-17")]
        [InlineData("data", "2005-001-17")]
        [InlineData("data", "2005-01-017")]
        [InlineData("data", "2005-17-01")]
        [InlineData("data", "2005-01-1705")]
        [InlineData("data", "17/13/2005")]
        [InlineData("data", "32/01/2005")]
        [InlineData("data", "0/01/2005")]
        [InlineData("data", "17/0/2005")]
        [InlineData("data", "17/01")]
        [InlineData("data", "17/01/")]
        [InlineData("data", "/01/2005")]
        [InlineData("data", "17//2005")]
        [InlineData("data", "17 01 2005")]
        [InlineData("data", "17 /01/2005")]
        [InlineData("data", "17/ 01/2005")]
        [InlineData("data", "+17/01/2005")]
        [InlineData("data", "17,01,2005")]
        [InlineData("data", "17_01_2005")]
        [InlineData("data", "١٧/01/2005")]
        [InlineData("data", "17/01/２００５")]
        [InlineData("data", "17/01\t/2005")]
        [InlineData("data", "17/2005/01")]
        [InlineData("dmy", "17/2005/01")]
        [InlineData("charts", "1/2005/17")]
        [InlineData("charts", "1/17/2005/")]
        [InlineData("data", "17/01\u000B/2005")]
        [InlineData("data", "17/01\u000C/2005")]
        [InlineData("data", "17/01\u2028/2005")]
        [InlineData("data", "17/01\u0085/2005")]
        [InlineData("data", "17/01/2005\n17/01/2005")]
        [InlineData("data", "")]
        [InlineData("data", "  \t ")]
        [InlineData("ymd", "17/01/2005")]
        [InlineData("ymd", "05/01/17")]
        [InlineData("ymd", "2005/17/01")]
        [InlineData("data", "2005-01-17")]
        [InlineData("dmy", "2005-01-17")]
        [InlineData("charts", "2005-01-17")]
        [InlineData("charts", "2005/1/17")]
        [InlineData("charts", "2005.01.17")]
        [InlineData("charts", "2005\\01\\7")]
        [InlineData("dmy", "2005/01/17")]
        [InlineData("underscore", "2005_01_17")]
        [InlineData("charts", "1/17/4001")]
        [InlineData("charts", "12/31/9999")]
        public void LeavesNonDatesUnconverted(string locale, string text)
        {
            AssertNoDate(DateLocaleNamed(locale), text);
        }

        [Theory]
        [InlineData("29/02/2004", true)]
        [InlineData("29/02/2000", true)]
        [InlineData("29/02/2005", false)]
        [InlineData("29/02/1900", false)]
        [InlineData("28/02/1900", true)]
        [InlineData("31/04/2005", false)]
        [InlineData("30/04/2005", true)]
        [InlineData("31/12/2005", true)]
        public void ChecksTheDaysInTheMonth(string text, bool converts)
        {
            Assert.Equal(converts, FmpValueParser.TryParseDate(text, DmyDot, out _));
        }

        [Theory]
        [InlineData("dmy", "1/1/0001", 1, 1, 1)]
        [InlineData("dmy", "31/12/4000", 4000, 12, 31)]
        [InlineData("ymd", "0001-01-01", 1, 1, 1)]
        [InlineData("ymd", "4000-12-31", 4000, 12, 31)]
        [InlineData("charts", "12/31/4000", 4000, 12, 31)]
        public void AcceptsYearsOneTo4000(string locale, string text, int year, int month, int day)
        {
            AssertDate(DateLocaleNamed(locale), text, year, month, day);
        }

        [Theory]
        [InlineData("dmy", "1/1/0000")]
        [InlineData("ymd", "0000-01-01")]
        [InlineData("dmy", "01/01/4001")]
        [InlineData("dmy", "31/12/9999")]
        [InlineData("ymd", "4001-01-01")]
        [InlineData("ymd", "9999-12-31")]
        [InlineData("dmy", "1/1/10000")]
        [InlineData("ymd", "10000-01-01")]
        [InlineData("dmy", "31/12/99999")]
        public void RejectsYearsOutsideOneTo4000(string locale, string text)
        {
            AssertNoDate(DateLocaleNamed(locale), text);
        }

        [Theory]
        [InlineData("charts", "5:11:52 PM", "17:11:52")]
        [InlineData("charts", "5:11 PM", "17:11:00")]
        [InlineData("charts", "5:11PM", "17:11:00")]
        [InlineData("charts", "12:00 AM", "00:00:00")]
        [InlineData("charts", "12:30 PM", "12:30:00")]
        [InlineData("charts", "17:45", "17:45:00")]
        [InlineData("charts", "25:30:00", "1.01:30:00")]
        [InlineData("charts", "-1:00", "-01:00:00")]
        [InlineData("charts", "5:11:52.123 PM", "17:11:52.1230000")]
        [InlineData("charts", "5:11 am", "05:11:00")]
        [InlineData("charts", "5:11 pm", "17:11:00")]
        [InlineData("dmy", "5:11:52 PM", "17:11:52")]
        [InlineData("dmy", "5:11 PM", "17:11:00")]
        [InlineData("dmy", "5:11PM", "17:11:00")]
        [InlineData("dmy", "12:00 AM", "00:00:00")]
        [InlineData("dmy", "12:30 PM", "12:30:00")]
        [InlineData("dmy", "17:45", "17:45:00")]
        [InlineData("dmy", "25:30:00", "1.01:30:00")]
        [InlineData("dmy", "-1:00", "-01:00:00")]
        [InlineData("dmy", "5:11:52.123 PM", "17:11:52.1230000")]
        [InlineData("dmy", "5:11 am", "05:11:00")]
        [InlineData("dmy", "5:11 pm", "17:11:00")]
        [InlineData("data", "5:11:52 PM", "17:11:52")]
        [InlineData("data", "5:11 PM", "17:11:00")]
        [InlineData("data", "5:11PM", "17:11:00")]
        [InlineData("data", "12:00 AM", "00:00:00")]
        [InlineData("data", "12:30 PM", "12:30:00")]
        [InlineData("data", "17:45", "17:45:00")]
        [InlineData("data", "25:30:00", "1.01:30:00")]
        [InlineData("data", "-1:00", "-01:00:00")]
        [InlineData("data", "5:11:52.123 PM", "17:11:52.1230000")]
        [InlineData("data", "5:11 am", "05:11:00")]
        [InlineData("data", "5:11 pm", "17:11:00")]
        [InlineData("data", "5:11:52 pm", "17:11:52")]
        [InlineData("data", "5:11:52,5", "05:11:52.5000000")]
        [InlineData("data", "5:11:52,5 pm", "17:11:52.5000000")]
        [InlineData("data", "5:11 Am", "05:11:00")]
        public void ParsesTimes(string locale, string text, string expected)
        {
            AssertTime(LocaleNamed(locale), text, expected);
        }

        [Theory]
        [InlineData("12:00 AM", "00:00:00")]
        [InlineData("12:59:59 AM", "00:59:59")]
        [InlineData("1:00 AM", "01:00:00")]
        [InlineData("11:59 AM", "11:59:00")]
        [InlineData("12:00 PM", "12:00:00")]
        [InlineData("12:59:59 PM", "12:59:59")]
        [InlineData("1:00 PM", "13:00:00")]
        [InlineData("11:59:59.999999 PM", "23:59:59.9999990")]
        [InlineData("05:11 PM", "17:11:00")]
        [InlineData("012:00 PM", "12:00:00")]
        public void MapsTheTwelveHourEdges(string text, string expected)
        {
            AssertTime(Charts, text, expected);
        }

        [Theory]
        [InlineData("0:00", "00:00:00")]
        [InlineData("-0:00", "00:00:00")]
        [InlineData("0:0", "00:00:00")]
        [InlineData("5:7:3", "05:07:03")]
        [InlineData("100:00", "4.04:00:00")]
        [InlineData("0005:00", "05:00:00")]
        [InlineData("0:00:00.1", "00:00:00.1000000")]
        [InlineData("0:00:00.123456", "00:00:00.1234560")]
        [InlineData("0:00:00.000001", "00:00:00.0000010")]
        [InlineData("0:00:00.999999", "00:00:00.9999990")]
        [InlineData("-0:00:00.000001", "-00:00:00.0000010")]
        [InlineData("256204778:48:05.477580", "10675199.02:48:05.4775800")]
        [InlineData("256204778:48:05.4775808", "10675199.02:48:05.4775800")]
        [InlineData("-256204778:48:05.477580", "-10675199.02:48:05.4775800")]
        [InlineData("5:11  PM", "17:11:00")]
        [InlineData("5:11   pm", "17:11:00")]
        [InlineData("\t5:11 PM\r\n", "17:11:00")]
        [InlineData("\u00855:11 PM\u000C", "17:11:00")]
        public void ParsesTimeComponents(string text, string expected)
        {
            AssertTime(Charts, text, expected);
        }

        [Theory]
        [InlineData("charts", "13:00 PM")]
        [InlineData("charts", "0:30 AM")]
        [InlineData("charts", "5")]
        [InlineData("charts", "5:61")]
        [InlineData("dmy", "13:00 PM")]
        [InlineData("dmy", "0:30 AM")]
        [InlineData("dmy", "5")]
        [InlineData("dmy", "5:61")]
        [InlineData("data", "13:00 PM")]
        [InlineData("data", "0:30 AM")]
        [InlineData("data", "5")]
        [InlineData("data", "5:61")]
        [InlineData("charts", "5:11 PMX")]
        [InlineData("charts", "5:11 APM")]
        [InlineData("charts", "5:11 XPM")]
        [InlineData("charts", "5:11 AMPM")]
        [InlineData("charts", "5:11 PM PM")]
        [InlineData("charts", "5:11 P M")]
        [InlineData("charts", "5:11 P")]
        [InlineData("charts", "5:11 PM.")]
        [InlineData("charts", "-5:00 PM")]
        [InlineData("charts", "-12:00 AM")]
        [InlineData("charts", "0:00 PM")]
        [InlineData("charts", "99999999999:00")]
        [InlineData("charts", "-99999999999:00")]
        [InlineData("charts", "99999999999999999999999999999:00")]
        [InlineData("charts", "256204778:48:05.477581")]
        [InlineData("charts", "5:11\u00A0PM")]
        [InlineData("charts", "5:11\u202FPM")]
        [InlineData("charts", "5:11 \u00A0 PM")]
        [InlineData("charts", "5:11\u00A0 PM")]
        [InlineData("charts", "5:11\u2003PM")]
        [InlineData("charts", "5:11\u3000PM")]
        [InlineData("data", "5:11\u00A0pm")]
        [InlineData("dmy", "5:11\u202FPM")]
        [InlineData("charts", "256204779:00")]
        [InlineData("charts", "5:11:60")]
        [InlineData("charts", "5:111")]
        [InlineData("charts", "5:11:111")]
        [InlineData("charts", "5:")]
        [InlineData("charts", ":11")]
        [InlineData("charts", "5::11")]
        [InlineData("charts", "5:11:")]
        [InlineData("charts", "5:11:52.")]
        [InlineData("charts", "5:11.5")]
        [InlineData("charts", "5.11")]
        [InlineData("charts", "5:11:52,5")]
        [InlineData("charts", "+5:00")]
        [InlineData("charts", "- 5:00")]
        [InlineData("charts", "--5:00")]
        [InlineData("charts", "5 :11")]
        [InlineData("charts", "5: 11")]
        [InlineData("charts", "5:11\tPM")]
        [InlineData("charts", "5:11\rPM")]
        [InlineData("charts", "5:11\nPM")]
        [InlineData("charts", "5:11\u2028PM")]
        [InlineData("charts", "5:11\u0085PM")]
        [InlineData("charts", "5:11\u000BPM")]
        [InlineData("charts", "5:11\u000CPM")]
        [InlineData("charts", "5:11 \u2028PM")]
        [InlineData("charts", "5:11 PM\n5:12 PM")]
        [InlineData("charts", "٥:11")]
        [InlineData("charts", "5/1/2013 5:11 PM")]
        [InlineData("charts", "")]
        [InlineData("charts", " \t ")]
        [InlineData("charts", "?")]
        public void LeavesNonTimesUnconverted(string locale, string text)
        {
            AssertNoTime(LocaleNamed(locale), text);
        }

        [Theory]
        [InlineData("5.11.52", "05:11:52")]
        [InlineData("5:11:52", "05:11:52")]
        [InlineData("5.11.52,5", "05:11:52.5000000")]
        [InlineData("5.11.52.5", "05:11:52.5000000")]
        [InlineData("5.11 a.m.", "05:11:00")]
        [InlineData("5.11 P.M.", "17:11:00")]
        [InlineData("5.11p.m.", "17:11:00")]
        [InlineData("5.11 AM", "05:11:00")]
        [InlineData("5.11 pm", "17:11:00")]
        public void UsesTheLocaleTimeSeparatorAndDesignators(string text, string expected)
        {
            AssertTime(DotTime, text, expected);
        }

        [Theory]
        [InlineData("5:11:52.1234567", "05:11:52.1234560")]
        [InlineData("5:11:52.12345678", "05:11:52.1234560")]
        [InlineData("5:11:52.123456789", "05:11:52.1234560")]
        [InlineData("5:11:52.999999999", "05:11:52.9999990")]
        [InlineData("5:11:52.0000009", "05:11:52")]
        [InlineData("5:11:52.123456", "05:11:52.1234560")]
        [InlineData("5:11:52.12345678901234567890123", "05:11:52.1234560")]
        [InlineData("5:11:52.1234567 PM", "17:11:52.1234560")]
        [InlineData("-5:11:52.1234567", "-05:11:52.1234560")]
        [InlineData("-0:00:00.0000009", "00:00:00")]
        public void TruncatesTheFractionToSixDigits(string text, string expected)
        {
            AssertTime(Charts, text, expected);
        }

        [Theory]
        [InlineData("charts", "0:00:00.12345678", "00:00:00.1234560")]
        [InlineData("dmy", "0:00:00.12345678", "00:00:00.1234560")]
        [InlineData("data", "0:00:00,12345678", "00:00:00.1234560")]
        [InlineData("data", "5:11:52,12345678 pm", "17:11:52.1234560")]
        public void TruncatesAnEightDigitFractionInEachLocale(string locale, string text, string expected)
        {
            AssertTime(LocaleNamed(locale), text, expected);
        }

        [Theory]
        [InlineData("5.11:52")]
        [InlineData("5:11.52")]
        [InlineData("5.11 a.m")]
        [InlineData("5.11 a.m.x")]
        [InlineData("5.11 am.")]
        public void RejectsMixedTimeSeparatorsAndPartialDesignators(string text)
        {
            AssertNoTime(DotTime, text);
        }

        [Theory]
        [InlineData("5:11 AM", "05:11:00")]
        [InlineData("5:11 pm", "17:11:00")]
        [InlineData("17:11", "17:11:00")]
        public void EmptyLocaleDesignatorsLeaveTheInvariantOnes(string text, string expected)
        {
            AssertTime(NoDesignators, text, expected);
        }

        [Theory]
        [InlineData("charts", "5/1/2013 5:11:52 PM", "2013-05-01 17:11:52.0000000")]
        [InlineData("charts", "5/1/2013", "2013-05-01 00:00:00.0000000")]
        [InlineData("charts", "5/1/2013  17:11", "2013-05-01 17:11:00.0000000")]
        [InlineData("dmy", "5/1/2013 5:11:52 PM", "2013-01-05 17:11:52.0000000")]
        [InlineData("dmy", "5/1/2013", "2013-01-05 00:00:00.0000000")]
        [InlineData("dmy", "5/1/2013  17:11", "2013-01-05 17:11:00.0000000")]
        [InlineData("data", "5/1/2013 5:11:52 pm", "2013-01-05 17:11:52.0000000")]
        [InlineData("data", "5/1/2013", "2013-01-05 00:00:00.0000000")]
        [InlineData("data", "5/1/2013  17:11", "2013-01-05 17:11:00.0000000")]
        [InlineData("data", "5/1/2013 17:11:52,25", "2013-01-05 17:11:52.2500000")]
        [InlineData("charts", "5/1/2013 12:00 AM", "2013-05-01 00:00:00.0000000")]
        [InlineData("charts", "5/1/2013 12:30 PM", "2013-05-01 12:30:00.0000000")]
        [InlineData("charts", "5/1/2013 11:59:59 PM", "2013-05-01 23:59:59.0000000")]
        [InlineData("charts", "5/1/2013 0:00", "2013-05-01 00:00:00.0000000")]
        [InlineData("charts", "5/1/2013 23:59:59.999999", "2013-05-01 23:59:59.9999990")]
        [InlineData("charts", "5/1/2013 23:59:59.9999999", "2013-05-01 23:59:59.9999990")]
        [InlineData("charts", "5-1-2013 5:11 PM", "2013-05-01 17:11:00.0000000")]
        [InlineData("charts", "5/1/2013\u00A017:11", "2013-05-01 17:11:00.0000000")]
        [InlineData("charts", "5/1/2013\u202F5:11 PM", "2013-05-01 17:11:00.0000000")]
        [InlineData("charts", "5/1/2013\u00A05:11 PM", "2013-05-01 17:11:00.0000000")]
        [InlineData("charts", " 5/1/2013 5:11 PM \r\n", "2013-05-01 17:11:00.0000000")]
        [InlineData("charts", "\u00855/1/2013 17:11\u000B", "2013-05-01 17:11:00.0000000")]
        [InlineData("charts", "5/1/2013\t", "2013-05-01 00:00:00.0000000")]
        [InlineData("charts", "12/31/4000 23:59:59.9999999", "4000-12-31 23:59:59.9999990")]
        [InlineData("charts", "1/1/0001 0:00", "0001-01-01 00:00:00.0000000")]
        public void ParsesTimestamps(string locale, string text, string expected)
        {
            AssertTimestamp(LocaleNamed(locale), text, expected);
        }

        [Fact]
        public void AYearFirstTimestampConvertsOnlyInAYmdLocale()
        {
            AssertTimestamp(Ymd, "2013-05-01 17:11:52.5", "2013-05-01 17:11:52.5000000");
            AssertNoTimestamp(Charts, "2013-05-01 17:11:52.5");
            AssertNoTimestamp(DmyDot, "2013-05-01");
        }

        [Theory]
        [InlineData("charts", "5/1/2013 24:00")]
        [InlineData("data", "5/1/2013 24:00")]
        [InlineData("dmy", "5/1/2013 24:00")]
        [InlineData("charts", "5/1/2013 25:30:00")]
        [InlineData("charts", "5/1/2013 100:00")]
        [InlineData("charts", "5/1/2013 -1:00")]
        [InlineData("charts", "5/1/2013 -0:00")]
        [InlineData("charts", "5/1/2013 13:00 PM")]
        [InlineData("charts", "5/1/2013 0:30 AM")]
        [InlineData("charts", "5/1/2013 5:61")]
        [InlineData("charts", "5/1/2013 5")]
        [InlineData("charts", "5/1/2013 5:11 PMX")]
        [InlineData("charts", "5/1/2013 x")]
        [InlineData("charts", "5/1/201317:11")]
        [InlineData("charts", "5/1/2013T17:11")]
        [InlineData("charts", "5/1/2013\t17:11")]
        [InlineData("charts", "5/1/2013\r17:11")]
        [InlineData("charts", "5/1/2013\n17:11")]
        [InlineData("charts", "5/1/2013\u0085 17:11")]
        [InlineData("charts", "5/1/2013\u2028 17:11")]
        [InlineData("charts", "5/1/2013\u000B17:11")]
        [InlineData("charts", "5/1/2013\u000C17:11")]
        [InlineData("charts", "5/1/2013 \t17:11")]
        [InlineData("charts", "5/1/2013 99999999999:00")]
        [InlineData("charts", "17:11")]
        [InlineData("charts", "5:11:52 PM")]
        [InlineData("charts", "Springfield")]
        [InlineData("charts", "?")]
        [InlineData("charts", "")]
        [InlineData("charts", "   ")]
        [InlineData("charts", "5/1/13 17:11")]
        [InlineData("charts", "5/1-2013 17:11")]
        [InlineData("charts", "13/1/2013 17:11")]
        [InlineData("charts", "2/30/2013 17:11")]
        [InlineData("charts", "5/1/2013 5:11 PM extra")]
        [InlineData("charts", "Wednesday 5/1/2013 17:11")]
        [InlineData("data", "5/1/2013 5:11:52 PM 5:11:52 PM")]
        [InlineData("data", "30/02/2005 1:00")]
        [InlineData("charts", "2013-05-01 17:11:52.5")]
        [InlineData("charts", "1/17/4001")]
        [InlineData("charts", "12/31/9999 23:59:59")]
        [InlineData("charts", "5/1/2013 5:11\u00A0PM")]
        [InlineData("charts", "5/1/2013\u202F5:11\u202FPM")]
        public void LeavesNonTimestampsUnconverted(string locale, string text)
        {
            AssertNoTimestamp(LocaleNamed(locale), text);
        }

        [Fact]
        public void NullIsNotADateTimeOrTimestamp()
        {
            AssertNoDate(Charts, null!);
            AssertNoTime(Charts, null!);
            AssertNoTimestamp(Charts, null!);
        }

        [Fact]
        public void DatesAndTimesIgnoreTheCurrentCulture()
        {
            var saved = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("fr-FR");
                ParsesDates("charts", "01/17/2005", 2005, 1, 17);
                ParsesDates("data", "17.01.2005", 2005, 1, 17);
                AssertNoDate(Charts, "17/01/2005");
                ParsesTimes("charts", "5:11:52.123 PM", "17:11:52.1230000");
                LeavesNonTimesUnconverted("charts", "5:11:52,5");
                ParsesTimestamps("charts", "5/1/2013 5:11:52 PM", "2013-05-01 17:11:52.0000000");
            }
            finally
            {
                CultureInfo.CurrentCulture = saved;
            }
        }
    }
}
