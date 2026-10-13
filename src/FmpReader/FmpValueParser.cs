using System;
using System.Diagnostics;
using System.Globalization;

namespace FmpReader
{
    // Pure parsers from value text to typed values; no allocation and no exception on any input.
    internal static class FmpValueParser
    {
        private const char NoBreakSpace = '\u00A0';
        private const char NarrowNoBreakSpace = '\u202F';
        private const char FullWidthFullStop = '\uFF0E';
        private const int Radix = 10;
        private const int MaxScale = 28;
        // An exponent magnitude stops growing past this value, which exceeds any scale a string can hold.
        private const long MaxExponentMagnitude = 1000000000000L;
        // The most digits a non-zero 96-bit mantissa can gain from a positive exponent.
        private const int MaxMantissaDigits = 29;
        private const int GroupDigits = 3;
        private const int KeptFractionDigits = 6;
        private const int TickFractionDigits = 7;
        private const int YearDigits = 4;
        private const int MaxDayOrMonthDigits = 2;
        private const int MaxYear = 4000;
        private const int MonthsPerYear = 12;
        private const int MaxMinuteOrSecond = 59;
        private const int MaxMinuteOrSecondDigits = 2;
        private const int HoursPerHalfDay = 12;
        private const int MaxTimestampHour = 23;
        // The largest hour count TimeSpan holds; a digit run stops growing past it.
        private const long MaxDigitValue = long.MaxValue / TimeSpan.TicksPerHour;

        // Types text by the column type: Text always converts, a blank date, time or timestamp is Blank, and Unknown and Container stay text.
        internal static FmpValue Parse(FmpColumnType type, string text, FmpLocale locale, FmpNumberParsing numberParsing)
        {
            switch (type)
            {
                case FmpColumnType.Text:
                    return new FmpValue(type, FmpValueStatus.Converted, text, 0m, 0);
                case FmpColumnType.Number:
                    var status = TryParseNumber(text, locale, numberParsing, out decimal number);
                    return new FmpValue(type, status, text, number, 0);
                case FmpColumnType.Date:
                    if (IsBlank(text))
                        return new FmpValue(type, FmpValueStatus.Blank, text, 0m, 0);
                    return TryParseDate(text, locale, out var date)
                        ? new FmpValue(type, FmpValueStatus.Converted, text, 0m, date.Ticks)
                        : new FmpValue(type, FmpValueStatus.Unconverted, text, 0m, 0);
                case FmpColumnType.Time:
                    if (IsBlank(text))
                        return new FmpValue(type, FmpValueStatus.Blank, text, 0m, 0);
                    return TryParseTime(text, locale, out var time)
                        ? new FmpValue(type, FmpValueStatus.Converted, text, 0m, time.Ticks)
                        : new FmpValue(type, FmpValueStatus.Unconverted, text, 0m, 0);
                case FmpColumnType.Timestamp:
                    if (IsBlank(text))
                        return new FmpValue(type, FmpValueStatus.Blank, text, 0m, 0);
                    return TryParseTimestamp(text, locale, out var timestamp)
                        ? new FmpValue(type, FmpValueStatus.Converted, text, 0m, timestamp.Ticks)
                        : new FmpValue(type, FmpValueStatus.Unconverted, text, 0m, 0);
                default:
                    return new FmpValue(type, FmpValueStatus.Unconverted, text, 0m, 0);
            }
        }

        // Returns Converted, Extracted, Blank or Unconverted; value is set for the first two.
        internal static FmpValueStatus TryParseNumber(string text, FmpLocale locale, FmpNumberParsing numberParsing, out decimal value)
        {
            value = 0m;
            if (text == null)
                return FmpValueStatus.Blank;
            var trimmed = new Text(text).Trim();
            if (trimmed.IsEmpty)
                return FmpValueStatus.Blank;
            var strict = ParseStrictNumber(trimmed, locale, out value);
            if (strict == StrictNumber.Converted)
                return FmpValueStatus.Converted;
            if (strict == StrictNumber.BadShape && numberParsing == FmpNumberParsing.FileMakerDigits
                && TryExtractDigits(trimmed, locale.DecimalSeparator, out value))
                return FmpValueStatus.Extracted;
            value = 0m;
            return FmpValueStatus.Unconverted;
        }

        // True when the trimmed text is a date in the locale; value is midnight of that day, or default when false.
        internal static bool TryParseDate(string text, FmpLocale locale, out DateTime value)
        {
            value = default;
            if (text == null)
                return false;
            var date = ScanDate(new Text(text).Trim(), locale);
            if (!date.Matched || !date.Rest.IsEmpty)
                return false;
            value = date.Date;
            return true;
        }

        // True when the trimmed text is a time of day or duration in the locale; value is default when false.
        internal static bool TryParseTime(string text, FmpLocale locale, out TimeSpan value)
        {
            value = default;
            if (text == null)
                return false;
            var time = ScanTime(new Text(text).Trim(), locale);
            if (!time.Matched)
                return false;
            value = new TimeSpan(time.Negative ? -time.Ticks : time.Ticks);
            return true;
        }

        // True when the trimmed text is a date, optionally followed by space separators and a 24-hour time of day.
        internal static bool TryParseTimestamp(string text, FmpLocale locale, out DateTime value)
        {
            value = default;
            if (text == null)
                return false;
            var date = ScanDate(new Text(text).Trim(), locale);
            if (!date.Matched)
                return false;
            if (date.Rest.IsEmpty)
            {
                value = date.Date;
                return true;
            }
            var timeText = SkipSpaceSeparators(date.Rest);
            if (timeText.Length == date.Rest.Length || timeText.IsEmpty)
                return false;
            var time = ScanTime(timeText, locale);
            if (!time.Matched || time.Negative || time.Hours > MaxTimestampHour)
                return false;
            value = new DateTime(date.Date.Ticks + time.Ticks, DateTimeKind.Unspecified);
            return true;
        }

        // The outcome of the strict number grammar: converted, rejected by shape, or of a valid shape but past the exactness limits.
        private enum StrictNumber
        {
            Converted,
            BadShape,
            OutOfRange,
        }

        // Parses non-empty text by the strict number grammar of the locale; the shape is checked to the end before any range failure is reported.
        private static StrictNumber ParseStrictNumber(Text text, FmpLocale locale, out decimal value)
        {
            value = 0m;
            char decimalSeparator = locale.DecimalSeparator;
            char groupSeparator = locale.ThousandsSeparator;
            bool spaceGroups = groupSeparator == NoBreakSpace;
            var currency = new Text(locale.CurrencySymbol).Trim();

            var rest = text;
            bool negative = false;
            bool signed = false;
            bool leadingCurrency = false;
            if (IsSign(rest[0]))
            {
                negative = rest[0] == '-';
                signed = true;
                rest = rest.Slice(1);
            }
            if (!currency.IsEmpty && rest.StartsWith(currency))
            {
                leadingCurrency = true;
                rest = SkipSpaceSeparators(rest.Slice(currency.Length));
                // A sign after C follows its whitespace ("$ -5"), never precedes it ("$- 5").
                if (!signed && !rest.IsEmpty && IsSign(rest[0]))
                {
                    negative = rest[0] == '-';
                    rest = rest.Slice(1);
                }
            }

            var mantissa = default(UInt96);
            bool outOfRange = false;
            int integerDigits = 0;
            int groupDigits = 0;
            bool grouped = false;
            while (!rest.IsEmpty)
            {
                char c = rest[0];
                if (IsAsciiDigit(c))
                {
                    if (!outOfRange && !UInt96.TryMultiplyAdd(mantissa, Radix, (uint)(c - '0'), out mantissa))
                        outOfRange = true;
                    integerDigits++;
                    groupDigits++;
                    rest = rest.Slice(1);
                }
                else if (c != decimalSeparator && IsGroupSeparator(c, groupSeparator, spaceGroups) && IsGroup(rest.Slice(1)))
                {
                    // The first group takes one to three digits; IsGroup makes every later group exactly three.
                    if (groupDigits == 0 || (!grouped && groupDigits > GroupDigits))
                        return StrictNumber.BadShape;
                    grouped = true;
                    groupDigits = 0;
                    rest = rest.Slice(1);
                }
                else
                {
                    break;
                }
            }

            int scale = 0;
            if (rest.StartsWith(decimalSeparator))
            {
                rest = rest.Slice(1);
                while (!rest.IsEmpty && IsAsciiDigit(rest[0]))
                {
                    if (!outOfRange && !UInt96.TryMultiplyAdd(mantissa, Radix, (uint)(rest[0] - '0'), out mantissa))
                        outOfRange = true;
                    scale++;
                    rest = rest.Slice(1);
                }
            }
            if (integerDigits == 0 && scale == 0)
                return StrictNumber.BadShape;

            long exponent = 0;
            if (rest.StartsWith('e') || rest.StartsWith('E'))
            {
                var digits = rest.Slice(1);
                bool exponentNegative = false;
                if (!digits.IsEmpty && IsSign(digits[0]))
                {
                    exponentNegative = digits[0] == '-';
                    digits = digits.Slice(1);
                }
                var magnitude = ReadDigits(digits, MaxExponentMagnitude);
                // An exponent of any length is part of the shape and is judged by its value.
                if (magnitude.Count >= 1)
                {
                    exponent = exponentNegative ? -magnitude.Value : magnitude.Value;
                    rest = digits.Slice(magnitude.Count);
                }
            }

            if (!leadingCurrency && !currency.IsEmpty)
            {
                var trailing = SkipSpaceSeparators(rest);
                if (trailing.StartsWith(currency))
                    rest = trailing.Slice(currency.Length);
            }
            if (!rest.IsEmpty)
                return StrictNumber.BadShape;
            if (outOfRange)
                return StrictNumber.OutOfRange;
            long folded = scale - exponent;
            if (folded > MaxScale || (folded < -MaxMantissaDigits && !mantissa.IsZero))
                return StrictNumber.OutOfRange;
            if (folded < 0 && mantissa.IsZero)
                folded = 0;
            if (!TryBuild(mantissa, negative, (int)folded, out value))
                return StrictNumber.OutOfRange;
            return StrictNumber.Converted;
        }

        // Keeps ASCII and full-width digits and the first decimal separator; negates when the first sign mark before any digit and any opening parenthesis is a minus mark, or when a parenthesis is open at the first digit and a closing one follows it.
        private static bool TryExtractDigits(Text text, char decimalSeparator, out decimal value)
        {
            value = 0m;
            var mantissa = default(UInt96);
            int scale = 0;
            bool signNegative = false;
            bool signDecided = false;
            bool parenSeen = false;
            bool parenOpen = false;
            bool openAtDigit = false;
            bool closedAfterDigit = false;
            bool seenDigit = false;
            bool seenSeparator = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                int digit = ExtractionDigit(c);
                if (digit >= 0)
                {
                    if (!UInt96.TryMultiplyAdd(mantissa, Radix, (uint)digit, out mantissa))
                        return false;
                    if (seenSeparator)
                        scale++;
                    if (!seenDigit)
                        openAtDigit = parenOpen;
                    seenDigit = true;
                }
                else if (c == decimalSeparator || (decimalSeparator == '.' && c == FullWidthFullStop))
                {
                    seenSeparator = true;
                }
                else if (seenDigit)
                {
                    if (IsCloseParen(c))
                        closedAfterDigit = true;
                }
                else if (IsOpenParen(c))
                {
                    parenSeen = true;
                    parenOpen = true;
                }
                else if (IsCloseParen(c))
                {
                    parenOpen = false;
                }
                else if (!signDecided && !parenSeen)
                {
                    if (IsMinusMark(c))
                    {
                        signDecided = true;
                        signNegative = true;
                    }
                    else if (IsPlusMark(c))
                    {
                        signDecided = true;
                    }
                }
            }
            if (!seenDigit)
                return false;
            return TryBuild(mantissa, signNegative || (openAtDigit && closedAfterDigit), scale, out value);
        }

        // Returns the value of an ASCII or full-width digit, or -1.
        private static int ExtractionDigit(char c) => c switch
        {
            >= '0' and <= '9' => c - '0',
            >= '\uFF10' and <= '\uFF19' => c - '\uFF10',
            _ => -1,
        };

        private static bool IsMinusMark(char c) =>
            c == '-' || c == '\u2212' || c == '\uFF0D' || c == '\uFE63' || c == '\u2010' || c == '\u2011' || c == '\u00AD';

        private static bool IsPlusMark(char c) => c == '+' || c == '\uFF0B';

        private static bool IsOpenParen(char c) => c == '(' || c == '\uFF08';

        private static bool IsCloseParen(char c) => c == ')' || c == '\uFF09';

        // Scans three digit groups with two identical date separators from the start of text; Rest is the text after the third group.
        private static DateScan ScanDate(Text text, FmpLocale locale)
        {
            var first = ReadDigits(text, MaxDigitValue);
            var rest = text.Slice(first.Count);
            if (first.Count == 0 || rest.IsEmpty || !IsDateSeparator(rest[0], locale.DateSeparator))
                return default;
            char separator = rest[0];
            rest = rest.Slice(1);
            var second = ReadDigits(rest, MaxDigitValue);
            rest = rest.Slice(second.Count);
            if (second.Count == 0 || !rest.StartsWith(separator))
                return default;
            rest = rest.Slice(1);
            var third = ReadDigits(rest, MaxDigitValue);
            rest = rest.Slice(third.Count);

            DigitRun year, month, day;
            switch (locale.DateOrder)
            {
                case FmpDateOrder.YearMonthDay:
                    year = first;
                    month = second;
                    day = third;
                    break;
                case FmpDateOrder.MonthDayYear:
                    month = first;
                    day = second;
                    year = third;
                    break;
                default:
                    day = first;
                    month = second;
                    year = third;
                    break;
            }
            if (year.Count != YearDigits || month.Count < 1 || month.Count > MaxDayOrMonthDigits || day.Count < 1 || day.Count > MaxDayOrMonthDigits)
                return default;
            if (year.Value < 1 || year.Value > MaxYear || month.Value < 1 || month.Value > MonthsPerYear
                || day.Value < 1 || day.Value > DateTime.DaysInMonth((int)year.Value, (int)month.Value))
                return default;
            return new DateScan(new DateTime((int)year.Value, (int)month.Value, (int)day.Value, 0, 0, 0, DateTimeKind.Unspecified), rest);
        }

        // Scans the whole text as a time; Hours is after 12-hour mapping and Ticks is the unsigned duration.
        private static TimeScan ScanTime(Text text, FmpLocale locale)
        {
            var rest = text;
            bool negative = false;
            if (rest.StartsWith('-'))
            {
                negative = true;
                rest = rest.Slice(1);
            }
            var hourRun = ReadDigits(rest, MaxDigitValue);
            rest = rest.Slice(hourRun.Count);
            if (hourRun.Count == 0 || rest.IsEmpty || !IsTimeSeparator(rest[0], locale.TimeSeparator))
                return default;
            // The second time separator must equal the first, as the date separators must.
            char separator = rest[0];
            rest = rest.Slice(1);
            var minute = ReadDigits(rest, MaxDigitValue);
            rest = rest.Slice(minute.Count);
            if (!IsMinuteOrSecond(minute))
                return default;
            long second = 0;
            long fraction = 0;
            if (rest.StartsWith(separator))
            {
                rest = rest.Slice(1);
                var secondRun = ReadDigits(rest, MaxDigitValue);
                rest = rest.Slice(secondRun.Count);
                if (!IsMinuteOrSecond(secondRun))
                    return default;
                second = secondRun.Value;
                if (rest.StartsWith(locale.DecimalSeparator) || rest.StartsWith('.'))
                {
                    rest = rest.Slice(1);
                    // The first six fraction digits are kept and any further digits are truncated.
                    int fractionDigits = 0;
                    while (fractionDigits < rest.Length && IsAsciiDigit(rest[fractionDigits]))
                    {
                        if (fractionDigits < KeptFractionDigits)
                            fraction = fraction * Radix + (rest[fractionDigits] - '0');
                        fractionDigits++;
                    }
                    if (fractionDigits == 0)
                        return default;
                    rest = rest.Slice(fractionDigits);
                    for (int k = Math.Min(fractionDigits, KeptFractionDigits); k < TickFractionDigits; k++)
                        fraction *= Radix;
                }
            }

            long hour = hourRun.Value;
            // Only plain spaces may precede the designator.
            var designator = rest.TrimStart(' ');
            if (!designator.IsEmpty)
            {
                bool pm;
                if (IsDesignator(designator, locale.AmDesignator) || IsDesignator(designator, "AM"))
                    pm = false;
                else if (IsDesignator(designator, locale.PmDesignator) || IsDesignator(designator, "PM"))
                    pm = true;
                else
                    return default;
                if (negative || hour < 1 || hour > HoursPerHalfDay)
                    return default;
                hour = (hour == HoursPerHalfDay ? 0 : hour) + (pm ? HoursPerHalfDay : 0);
            }

            long belowHour = minute.Value * TimeSpan.TicksPerMinute + second * TimeSpan.TicksPerSecond + fraction;
            // Hours past TimeSpan.MaxValue, including a saturated digit run, are rejected here.
            if (hour > (long.MaxValue - belowHour) / TimeSpan.TicksPerHour)
                return default;
            return new TimeScan(negative, hour, hour * TimeSpan.TicksPerHour + belowHour);
        }

        // True when a minute or second run has one or two digits and a value up to 59.
        private static bool IsMinuteOrSecond(DigitRun run) =>
            run.Count >= 1 && run.Count <= MaxMinuteOrSecondDigits && run.Value <= MaxMinuteOrSecond;

        // True when text equals the trimmed designator, ordinal case-insensitive, and holds no tab, CR or LF.
        private static bool IsDesignator(Text text, string designator)
        {
            var trimmed = new Text(designator).Trim();
            if (trimmed.IsEmpty || text.Length != trimmed.Length)
                return false;
            for (int k = 0; k < text.Length; k++)
            {
                char c = text[k];
                if (c == '\t' || c == '\r' || c == '\n')
                    return false;
            }
            return text.EqualsOrdinalIgnoreCase(trimmed);
        }

        // Reads the ASCII digits at the start of text; Value saturates above saturation instead of overflowing.
        private static DigitRun ReadDigits(Text text, long saturation)
        {
            long value = 0;
            int count = 0;
            while (count < text.Length && IsAsciiDigit(text[count]))
            {
                if (value <= saturation)
                    value = value * Radix + (text[count] - '0');
                count++;
            }
            return new DigitRun(count, value);
        }

        private static bool IsDateSeparator(char c, char localeSeparator) =>
            c == localeSeparator || c == '/' || c == '-' || c == '.' || c == '\\';

        private static bool IsTimeSeparator(char c, char localeSeparator) => c == localeSeparator || c == ':';

        // True when text trims to nothing.
        private static bool IsBlank(string text) => new Text(text).Trim().IsEmpty;

        // Builds the decimal for mantissa * 10^-scale, scaling a negative scale into the mantissa; false when inexact.
        private static bool TryBuild(UInt96 mantissa, bool negative, int scale, out decimal value)
        {
            value = 0m;
            while (scale < 0)
            {
                if (!UInt96.TryMultiplyAdd(mantissa, Radix, 0, out mantissa))
                    return false;
                scale++;
            }
            if (scale > MaxScale)
                return false;
            value = new decimal(unchecked((int)mantissa.Low), unchecked((int)mantissa.Mid), unchecked((int)mantissa.High), negative && !mantissa.IsZero, (byte)scale);
            return true;
        }

        // True when text starts with three ASCII digits not followed by a fourth.
        private static bool IsGroup(Text text)
        {
            if (text.Length < GroupDigits)
                return false;
            for (int i = 0; i < GroupDigits; i++)
                if (!IsAsciiDigit(text[i]))
                    return false;
            return text.Length == GroupDigits || !IsAsciiDigit(text[GroupDigits]);
        }

        // True when c is the thousands separator, or a plain or narrow no-break space where that separator is a no-break space.
        private static bool IsGroupSeparator(char c, char groupSeparator, bool spaceGroups) =>
            c == groupSeparator || (spaceGroups && (c == ' ' || c == NarrowNoBreakSpace));

        // Drops every leading Unicode space separator.
        private static Text SkipSpaceSeparators(Text text)
        {
            int count = 0;
            while (count < text.Length && char.GetUnicodeCategory(text[count]) == UnicodeCategory.SpaceSeparator)
                count++;
            return text.Slice(count);
        }

        private static bool IsAsciiDigit(char c) => c >= '0' && c <= '9';

        private static bool IsSign(char c) => c == '+' || c == '-';

        // A read-only view of Length characters of a string from a start index.
        private readonly struct Text
        {
            private readonly string _source;
            private readonly int _start;

            internal Text(string source)
                : this(source, 0, source.Length)
            {
            }

            private Text(string source, int start, int length)
            {
                _source = source;
                _start = start;
                Length = length;
            }

            internal int Length { get; }

            internal bool IsEmpty => Length == 0;

            internal char this[int index]
            {
                get
                {
                    Debug.Assert((uint)index < (uint)Length);
                    return _source[_start + index];
                }
            }

            // The view from start to the end.
            internal Text Slice(int start) => Slice(start, Length - start);

            internal Text Slice(int start, int length)
            {
                Debug.Assert((uint)start <= (uint)Length && (uint)length <= (uint)(Length - start));
                return new Text(_source, _start + start, length);
            }

            // Drops every char.IsWhiteSpace character at both ends.
            internal Text Trim()
            {
                int start = 0;
                int end = Length;
                while (start < end && char.IsWhiteSpace(this[start]))
                    start++;
                while (end > start && char.IsWhiteSpace(this[end - 1]))
                    end--;
                return Slice(start, end - start);
            }

            // Drops every leading occurrence of c.
            internal Text TrimStart(char c)
            {
                int count = 0;
                while (count < Length && this[count] == c)
                    count++;
                return Slice(count);
            }

            internal bool StartsWith(char c) => Length > 0 && this[0] == c;

            // True when the view begins with the ordinal characters of prefix; false when prefix is longer.
            internal bool StartsWith(Text prefix) =>
                prefix.Length <= Length && string.CompareOrdinal(_source, _start, prefix._source, prefix._start, prefix.Length) == 0;

            // True when other holds the same characters, ordinal case-insensitive.
            internal bool EqualsOrdinalIgnoreCase(Text other) =>
                Length == other.Length
                && string.Compare(_source, _start, other._source, other._start, Length, StringComparison.OrdinalIgnoreCase) == 0;
        }

        // An unsigned 96-bit integer in three 32-bit parts, the mantissa of a decimal.
        private readonly struct UInt96
        {
            private UInt96(uint low, uint mid, uint high)
            {
                Low = low;
                Mid = mid;
                High = high;
            }

            internal uint Low { get; }

            internal uint Mid { get; }

            internal uint High { get; }

            internal bool IsZero => (Low | Mid | High) == 0;

            // Sets result to value * multiplier + addend; false, with result equal to value, when the product needs more than 96 bits.
            internal static bool TryMultiplyAdd(UInt96 value, uint multiplier, uint addend, out UInt96 result)
            {
                ulong low = (ulong)value.Low * multiplier + addend;
                ulong mid = (ulong)value.Mid * multiplier + (low >> 32);
                ulong high = (ulong)value.High * multiplier + (mid >> 32);
                if ((high >> 32) != 0)
                {
                    result = value;
                    return false;
                }
                result = new UInt96(unchecked((uint)low), unchecked((uint)mid), unchecked((uint)high));
                return true;
            }
        }

        // A run of ASCII digits: how many there were and their value, saturated by the reader.
        private readonly struct DigitRun
        {
            internal DigitRun(int count, long value)
            {
                Count = count;
                Value = value;
            }

            internal int Count { get; }

            internal long Value { get; }
        }

        // A date at the start of a text and the text after it; default when no date matched.
        private readonly struct DateScan
        {
            internal DateScan(DateTime date, Text rest)
            {
                Matched = true;
                Date = date;
                Rest = rest;
            }

            internal bool Matched { get; }

            internal DateTime Date { get; }

            internal Text Rest { get; }
        }

        // A whole-text time: its sign, its hour after 12-hour mapping and its unsigned ticks; default when no time matched.
        private readonly struct TimeScan
        {
            internal TimeScan(bool negative, long hours, long ticks)
            {
                Matched = true;
                Negative = negative;
                Hours = hours;
                Ticks = ticks;
            }

            internal bool Matched { get; }

            internal bool Negative { get; }

            internal long Hours { get; }

            internal long Ticks { get; }
        }
    }
}
