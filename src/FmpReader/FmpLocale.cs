using System;
using System.IO;

namespace FmpReader
{
    /// <summary>The order of day, month and year in date text.</summary>
    public enum FmpDateOrder
    {
        /// <summary>Month, day, year.</summary>
        MonthDayYear = 0,
        /// <summary>Day, month, year.</summary>
        DayMonthYear = 1,
        /// <summary>Year, month, day.</summary>
        YearMonthDay = 2,
    }

    /// <summary>Where FmpFile.Locale came from: the file's locale block, the caller's default, or FmpLocale.Default.</summary>
    public enum FmpLocaleSource
    {
        /// <summary>The file's locale block.</summary>
        File,
        /// <summary>The caller's default locale option.</summary>
        Option,
        /// <summary>FmpLocale.Default.</summary>
        Default,
    }

    /// <summary>How number text converts: the strict grammar only, or also FileMaker-style digit extraction.</summary>
    public enum FmpNumberParsing
    {
        /// <summary>Only text matching the strict number grammar converts.</summary>
        Strict = 0,
        /// <summary>Text the strict grammar rejects converts by FileMaker-style digit extraction.</summary>
        FileMakerDigits = 1,
    }

    /// <summary>How names and values are decoded: faithfully as the file holds them, or as the fmptools C library does.</summary>
    public enum FmpTextMode
    {
        /// <summary>Faithful text: values decode as stored, and a block's parse error is reported on every walk over it.</summary>
        Faithful = 0,
        /// <summary>fmptools text: tabs become spaces, CR and LF become LF, leading spaces are stripped from names and values, and a block's parse error is reported only on the first walk over it.</summary>
        Fmptools = 1,
    }

    /// <summary>The date order, separators, designators and currency symbol that value text is parsed with.</summary>
    public sealed class FmpLocale
    {
        /// <summary>Builds a locale with LanguageCode 0; throws for a null string, an undefined date order, equal decimal and thousands separators, or a digit or control separator.</summary>
        public FmpLocale(FmpDateOrder dateOrder, char decimalSeparator, char thousandsSeparator,
                         char dateSeparator, char timeSeparator,
                         string amDesignator, string pmDesignator, string currencySymbol)
            : this(dateOrder, decimalSeparator, thousandsSeparator, dateSeparator, timeSeparator,
                   amDesignator, pmDesignator, currencySymbol, 0)
        {
        }

        // Builds a locale with the language code of a file's locale block.
        internal FmpLocale(FmpDateOrder dateOrder, char decimalSeparator, char thousandsSeparator,
                           char dateSeparator, char timeSeparator,
                           string amDesignator, string pmDesignator, string currencySymbol, int languageCode)
        {
            AmDesignator = amDesignator ?? throw new ArgumentNullException(nameof(amDesignator));
            PmDesignator = pmDesignator ?? throw new ArgumentNullException(nameof(pmDesignator));
            CurrencySymbol = currencySymbol ?? throw new ArgumentNullException(nameof(currencySymbol));
            if (dateOrder < FmpDateOrder.MonthDayYear || dateOrder > FmpDateOrder.YearMonthDay)
                throw new ArgumentOutOfRangeException(nameof(dateOrder));
            if (decimalSeparator == thousandsSeparator)
                throw new ArgumentException("The decimal and thousands separators must differ.", nameof(thousandsSeparator));
            if (!IsUsableSeparator(decimalSeparator))
                throw new ArgumentException("A separator must not be a digit or a control character.", nameof(decimalSeparator));
            if (!IsUsableSeparator(thousandsSeparator))
                throw new ArgumentException("A separator must not be a digit or a control character.", nameof(thousandsSeparator));
            if (!IsUsableSeparator(dateSeparator))
                throw new ArgumentException("A separator must not be a digit or a control character.", nameof(dateSeparator));
            if (!IsUsableSeparator(timeSeparator))
                throw new ArgumentException("A separator must not be a digit or a control character.", nameof(timeSeparator));
            DateOrder = dateOrder;
            DecimalSeparator = decimalSeparator;
            ThousandsSeparator = thousandsSeparator;
            DateSeparator = dateSeparator;
            TimeSeparator = timeSeparator;
            LanguageCode = languageCode;
        }

        // True when c is neither a digit nor a control character.
        internal static bool IsUsableSeparator(char c) => !char.IsDigit(c) && !char.IsControl(c);

        /// <summary>The order of day, month and year in date text.</summary>
        public FmpDateOrder DateOrder { get; }

        /// <summary>The character between the integer and fractional digits of a number.</summary>
        public char DecimalSeparator { get; }

        /// <summary>The character between groups of three integer digits.</summary>
        public char ThousandsSeparator { get; }

        /// <summary>The character between the components of a date.</summary>
        public char DateSeparator { get; }

        /// <summary>The character between the components of a time.</summary>
        public char TimeSeparator { get; }

        /// <summary>The AM designator as stored, untrimmed.</summary>
        public string AmDesignator { get; }

        /// <summary>The PM designator as stored, untrimmed.</summary>
        public string PmDesignator { get; }

        /// <summary>The currency symbol as stored, untrimmed.</summary>
        public string CurrencySymbol { get; }

        /// <summary>The language code byte of the file's locale block; 0 for a caller-built locale.</summary>
        public int LanguageCode { get; }

        /// <summary>MonthDayYear, '.' decimal, ',' thousands, '/' date, ':' time, "AM", "PM" and "$".</summary>
        public static FmpLocale Default { get; } =
            new FmpLocale(FmpDateOrder.MonthDayYear, '.', ',', '/', ':', "AM", "PM", "$");
    }

    /// <summary>Settings that FmpFile.Open applies while it loads a file.</summary>
    public sealed class FmpOpenOptions
    {
        /// <summary>The locale used when the file has no valid locale block; FmpLocale.Default when null.</summary>
        public FmpLocale? DefaultLocale { get; set; }

        /// <summary>The writer Open copies into FmpFile.Diagnostics before it reads the locale; TextWriter.Null when null.</summary>
        public TextWriter? Diagnostics { get; set; }

        /// <summary>How number text converts in ReadValues and ReadGlobals; Strict by default.</summary>
        public FmpNumberParsing NumberParsing { get; set; } = FmpNumberParsing.Strict;

        /// <summary>How Open decodes names and values; Faithful by default.</summary>
        public FmpTextMode TextMode { get; set; }
    }
}
