using System;
using Xunit;

namespace FmpReader.Tests
{
    public class FmpValueTests
    {
        // data.fp7's locale: DMY, ',' decimal, NBSP thousands, '/' date, ':' time.
        private static readonly FmpLocale Dmy = new FmpLocale(FmpDateOrder.DayMonthYear, ',', ' ', '/', ':', " am", " pm", " $");

        private static FmpValue Parse(FmpColumnType type, string text, FmpNumberParsing numberParsing = FmpNumberParsing.Strict) =>
            FmpValueParser.Parse(type, text, FmpLocale.Default, numberParsing);

        [Theory]
        [InlineData(FmpColumnType.Text, "abc", FmpValueStatus.Converted)]
        [InlineData(FmpColumnType.Text, "", FmpValueStatus.Converted)]
        [InlineData(FmpColumnType.Text, " \t\r\n", FmpValueStatus.Converted)]
        [InlineData(FmpColumnType.Number, "56", FmpValueStatus.Converted)]
        [InlineData(FmpColumnType.Number, " ", FmpValueStatus.Blank)]
        [InlineData(FmpColumnType.Number, "12 kg", FmpValueStatus.Unconverted)]
        [InlineData(FmpColumnType.Date, "1/4/1995", FmpValueStatus.Converted)]
        [InlineData(FmpColumnType.Date, "", FmpValueStatus.Blank)]
        [InlineData(FmpColumnType.Date, " \t", FmpValueStatus.Blank)]
        [InlineData(FmpColumnType.Date, "30/02/2005", FmpValueStatus.Unconverted)]
        [InlineData(FmpColumnType.Time, "5:11 PM", FmpValueStatus.Converted)]
        [InlineData(FmpColumnType.Time, "\r\n", FmpValueStatus.Blank)]
        [InlineData(FmpColumnType.Time, "5", FmpValueStatus.Unconverted)]
        [InlineData(FmpColumnType.Timestamp, "5/1/2013 5:11:52 PM", FmpValueStatus.Converted)]
        [InlineData(FmpColumnType.Timestamp, " ", FmpValueStatus.Blank)]
        [InlineData(FmpColumnType.Timestamp, "5/1/2013 24:00", FmpValueStatus.Unconverted)]
        [InlineData(FmpColumnType.Container, "ABC", FmpValueStatus.Unconverted)]
        [InlineData(FmpColumnType.Container, "", FmpValueStatus.Unconverted)]
        [InlineData(FmpColumnType.Unknown, "5", FmpValueStatus.Unconverted)]
        [InlineData(FmpColumnType.Unknown, "", FmpValueStatus.Unconverted)]
        public void ParseGivesTheStatusOfEachTypeAndKeepsTheTextVerbatim(FmpColumnType type, string text, FmpValueStatus status)
        {
            var value = Parse(type, text);
            Assert.Equal(type, value.Type);
            Assert.Equal(status, value.Status);
            Assert.Same(text, value.Text);
        }

        [Fact]
        public void ParseFillsTheTypedValueOfEachConvertedType()
        {
            Assert.Equal(56m, Parse(FmpColumnType.Number, "56").Number);
            Assert.Equal(new DateTime(1995, 1, 4), Parse(FmpColumnType.Date, "1/4/1995").DateTime);
            Assert.Equal(new TimeSpan(17, 11, 0), Parse(FmpColumnType.Time, "5:11 PM").Time);
            Assert.Equal(new DateTime(2013, 5, 1, 17, 11, 52), Parse(FmpColumnType.Timestamp, "5/1/2013 5:11:52 PM").DateTime);
        }

        [Fact]
        public void ParseUsesTheLocaleItIsGiven()
        {
            var number = FmpValueParser.Parse(FmpColumnType.Number, "0,79 ", Dmy, FmpNumberParsing.Strict);
            Assert.Equal((FmpValueStatus.Converted, (decimal?)0.79m), (number.Status, number.Number));
            var date = FmpValueParser.Parse(FmpColumnType.Date, "17/01/2005", Dmy, FmpNumberParsing.Strict);
            Assert.Equal(new DateTime(2005, 1, 17), date.DateTime);
            Assert.Null(Parse(FmpColumnType.Date, "17/01/2005").DateTime);
        }

        [Fact]
        public void ParsePassesTheNumberParsingModeToTheNumberParser()
        {
            Assert.Equal(FmpValueStatus.Unconverted, Parse(FmpColumnType.Number, "12 kg").Status);
            var extracted = Parse(FmpColumnType.Number, "12 kg", FmpNumberParsing.FileMakerDigits);
            Assert.Equal((FmpValueStatus.Extracted, (decimal?)12m), (extracted.Status, extracted.Number));
            Assert.Equal(FmpValueStatus.Unconverted, Parse(FmpColumnType.Date, "12 kg", FmpNumberParsing.FileMakerDigits).Status);
        }

        [Fact]
        public void ToObjectOfAConvertedValueIsTheBoxedTypedValue()
        {
            Assert.IsType<decimal>(Parse(FmpColumnType.Number, "31.8750").ToObject());
            Assert.Equal("31.8750", ((decimal)Parse(FmpColumnType.Number, "31.8750").ToObject()!).ToString(System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(new DateTime(1995, 1, 4), Assert.IsType<DateTime>(Parse(FmpColumnType.Date, "1/4/1995").ToObject()));
            Assert.Equal(new DateTime(2013, 5, 1, 17, 11, 52), Assert.IsType<DateTime>(Parse(FmpColumnType.Timestamp, "5/1/2013 5:11:52 PM").ToObject()));
            Assert.Equal(new TimeSpan(-1, 0, 0), Assert.IsType<TimeSpan>(Parse(FmpColumnType.Time, "-1:00").ToObject()));
        }

        [Fact]
        public void ToObjectOfAnExtractedValueIsTheBoxedDecimal()
        {
            Assert.Equal(15m, Assert.IsType<decimal>(Parse(FmpColumnType.Number, "1,5", FmpNumberParsing.FileMakerDigits).ToObject()));
        }

        [Fact]
        public void ToObjectOfATextColumnIsItsText()
        {
            Assert.Equal(" ", Assert.IsType<string>(Parse(FmpColumnType.Text, " ").ToObject()));
        }

        [Fact]
        public void ToObjectOfABlankValueIsItsText()
        {
            Assert.Equal(" ", Parse(FmpColumnType.Number, " ").ToObject());
            Assert.Equal("", Parse(FmpColumnType.Timestamp, "").ToObject());
        }

        [Fact]
        public void ToObjectOfAnUnconvertedValueIsItsText()
        {
            Assert.Equal("12 kg", Parse(FmpColumnType.Number, "12 kg").ToObject());
            Assert.Equal("ABC", Parse(FmpColumnType.Container, "ABC").ToObject());
            Assert.Equal("5", Parse(FmpColumnType.Unknown, "5").ToObject());
        }

        [Theory]
        [InlineData(FmpColumnType.Number, "31.8750", "31.8750")]
        [InlineData(FmpColumnType.Number, "56", "56")]
        [InlineData(FmpColumnType.Date, "1/4/1995", "1995-01-04")]
        [InlineData(FmpColumnType.Timestamp, "1/17/2005", "2005-01-17 00:00:00")]
        [InlineData(FmpColumnType.Timestamp, "1/17/2005 23:59:59.999999", "2005-01-17 23:59:59.9999990")]
        [InlineData(FmpColumnType.Time, "5:11 PM", "17:11:00")]
        [InlineData(FmpColumnType.Time, "24:00:00", "24:00:00")]
        [InlineData(FmpColumnType.Time, "-1:02:03", "-1:02:03")]
        public void ToCanonicalStringRendersConvertedValuesInTheirCanonicalForms(FmpColumnType type, string text, string expected)
        {
            Assert.Equal(expected, Parse(type, text).ToCanonicalString());
        }

        [Fact]
        public void ToCanonicalStringIsNullForEveryOtherValue()
        {
            Assert.Null(Parse(FmpColumnType.Number, " ").ToCanonicalString());
            Assert.Null(Parse(FmpColumnType.Number, "12 kg").ToCanonicalString());
            Assert.Null(Parse(FmpColumnType.Text, "abc").ToCanonicalString());
            Assert.Null(Parse(FmpColumnType.Container, "ABC").ToCanonicalString());
        }

        [Fact]
        public void NormalizeTimeSpanWrapsNonNegativeTimesAndKeepsDurations()
        {
            Assert.Equal(new TimeSpan(0, 0, 0), FmpValue.NormalizeTimeSpan(new TimeSpan(24, 0, 0)));
            Assert.Equal(new TimeSpan(1, 0, 0), FmpValue.NormalizeTimeSpan(new TimeSpan(25, 0, 0)));
            Assert.Equal(new TimeSpan(0, 23, 59, 59), FmpValue.NormalizeTimeSpan(new TimeSpan(0, 23, 59, 59)));
            Assert.Equal(new TimeSpan(-1, 0, 0), FmpValue.NormalizeTimeSpan(new TimeSpan(-1, 0, 0)));
        }

        [Fact]
        public void TypedAccessorsAreNullOutsideTheirTypeAndStatus()
        {
            var number = Parse(FmpColumnType.Number, "5");
            Assert.Null(number.DateTime);
            Assert.Null(number.Time);
            Assert.Null(Parse(FmpColumnType.Number, "abc").Number);
            Assert.Null(Parse(FmpColumnType.Text, "5").Number);
            Assert.Null(Parse(FmpColumnType.Time, "5:11 PM").DateTime);
            Assert.Null(Parse(FmpColumnType.Date, "1/4/1995").Time);
            Assert.Null(Parse(FmpColumnType.Date, " ").DateTime);
        }

        [Fact]
        public void DateTimeKindIsUnspecified()
        {
            Assert.Equal(DateTimeKind.Unspecified, Parse(FmpColumnType.Timestamp, "5/1/2013 5:11:52 PM").DateTime!.Value.Kind);
        }

        [Fact]
        public void GetOfTheThreeTypedValuesEqualsTheirAccessors()
        {
            var number = Parse(FmpColumnType.Number, "1E-05");
            Assert.Equal(number.Number, number.Get<decimal>());
            var extracted = Parse(FmpColumnType.Number, "abc12", FmpNumberParsing.FileMakerDigits);
            Assert.Equal((decimal?)12m, extracted.Get<decimal>());
            var date = Parse(FmpColumnType.Date, "1/4/1995");
            Assert.Equal(date.DateTime, date.Get<DateTime>());
            var timestamp = Parse(FmpColumnType.Timestamp, "5/1/2013 5:11:52 PM");
            Assert.Equal(timestamp.DateTime, timestamp.Get<DateTime>());
            var time = Parse(FmpColumnType.Time, "25:30:00");
            Assert.Equal(time.Time, time.Get<TimeSpan>());
            Assert.NotNull(time.Get<TimeSpan>());
        }

        [Fact]
        public void GetOfAnyOtherTypeIsNull()
        {
            var number = Parse(FmpColumnType.Number, "5");
            Assert.Null(number.Get<int>());
            Assert.Null(number.Get<Guid>());
            Assert.Null(number.Get<DateTime>());
            Assert.Null(number.Get<TimeSpan>());
        }

        [Fact]
        public void GetIsNullForBlankAndUnconverted()
        {
            Assert.Null(Parse(FmpColumnType.Number, " ").Get<decimal>());
            Assert.Null(Parse(FmpColumnType.Number, "abc").Get<decimal>());
            Assert.Null(Parse(FmpColumnType.Date, "?").Get<DateTime>());
            Assert.Null(Parse(FmpColumnType.Time, "").Get<TimeSpan>());
        }

        [Fact]
        public void DefaultIsAnUnconvertedUnknownWithEmptyText()
        {
            var value = default(FmpValue);
            Assert.Equal(FmpValueStatus.Unconverted, value.Status);
            Assert.Equal(FmpColumnType.Unknown, value.Type);
            Assert.Equal("", value.Text);
            Assert.Equal("", value.ToString());
            Assert.Equal("", value.ToObject());
            Assert.Null(value.Number);
            Assert.Null(value.Get<decimal>());
        }

        [Fact]
        public void ToStringIsTheText()
        {
            Assert.Equal("0,79 ", FmpValueParser.Parse(FmpColumnType.Number, "0,79 ", Dmy, FmpNumberParsing.Strict).ToString());
        }
    }
}
