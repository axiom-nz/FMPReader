// FmpReader phase 2; no fmptools counterpart.
using System;
using System.Globalization;

namespace FmpReader
{
    // Pure parsers from value text to typed values; no allocation and no exception on any input.
    internal static class FmpValueParser
    {
        private const char NoBreakSpace = '\u00A0';
        private const char NarrowNoBreakSpace = '\u202F';
        private const int MaxScale = 28;
        // An exponent magnitude stops growing past this value, which exceeds any scale a string can hold.
        private const long MaxExponentMagnitude = 1000000000000L;
        // The most digits a non-zero 96-bit mantissa can gain from a positive exponent.
        private const int MaxMantissaDigits = 29;
        private const int KeptFractionDigits = 6;
        private const int TickFractionDigits = 7;
        private const int MaxYear = 4000;
        // The largest hour count TimeSpan holds; ReadDigits stops growing a value past it.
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
            int start = 0;
            int end = text.Length;
            Trim(text, ref start, ref end);
            if (start == end)
                return FmpValueStatus.Blank;
            var strict = ParseStrictNumber(text, start, end, locale, out value);
            if (strict == StrictNumber.Converted)
                return FmpValueStatus.Converted;
            if (strict == StrictNumber.BadShape && numberParsing == FmpNumberParsing.FileMakerDigits
                && TryExtractDigits(text, start, end, locale.DecimalSeparator, out value))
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
            int start = 0;
            int end = text.Length;
            Trim(text, ref start, ref end);
            if (!ScanDate(text, start, end, locale, out var date, out int next) || next != end)
                return false;
            value = date;
            return true;
        }

        // True when the trimmed text is a time of day or duration in the locale; value is default when false.
        internal static bool TryParseTime(string text, FmpLocale locale, out TimeSpan value)
        {
            value = default;
            if (text == null)
                return false;
            int start = 0;
            int end = text.Length;
            Trim(text, ref start, ref end);
            if (!ScanTime(text, start, end, locale, out bool negative, out _, out long ticks))
                return false;
            value = new TimeSpan(negative ? -ticks : ticks);
            return true;
        }

        // True when the trimmed text is a date, optionally followed by space separators and a 24-hour time of day.
        internal static bool TryParseTimestamp(string text, FmpLocale locale, out DateTime value)
        {
            value = default;
            if (text == null)
                return false;
            int start = 0;
            int end = text.Length;
            Trim(text, ref start, ref end);
            if (!ScanDate(text, start, end, locale, out var date, out int next))
                return false;
            if (next == end)
            {
                value = date;
                return true;
            }
            int timeStart = SkipSpaceSeparators(text, next, end);
            if (timeStart == next || timeStart == end)
                return false;
            if (!ScanTime(text, timeStart, end, locale, out bool negative, out long hours, out long ticks) || negative || hours > 23)
                return false;
            value = new DateTime(date.Ticks + ticks, DateTimeKind.Unspecified);
            return true;
        }

        // The outcome of the strict number grammar: converted, rejected by shape, or of a valid shape but past the exactness limits.
        private enum StrictNumber
        {
            Converted,
            BadShape,
            OutOfRange,
        }

        // Parses text[start..end) by the strict number grammar of the locale; the shape is checked to the end before any range failure is reported.
        private static StrictNumber ParseStrictNumber(string text, int start, int end, FmpLocale locale, out decimal value)
        {
            value = 0m;
            char decimalSeparator = locale.DecimalSeparator;
            char groupSeparator = locale.ThousandsSeparator;
            bool spaceGroups = groupSeparator == NoBreakSpace;
            string currency = locale.CurrencySymbol;
            int currencyStart = 0;
            int currencyEnd = currency.Length;
            Trim(currency, ref currencyStart, ref currencyEnd);
            int currencyLength = currencyEnd - currencyStart;

            int i = start;
            bool negative = false;
            bool signed = false;
            bool leadingCurrency = false;
            if (IsSign(text[i]))
            {
                negative = text[i] == '-';
                signed = true;
                i++;
            }
            if (currencyLength > 0 && Matches(text, i, end, currency, currencyStart, currencyLength))
            {
                leadingCurrency = true;
                i = SkipSpaceSeparators(text, i + currencyLength, end);
                // A sign after C follows its whitespace ("$ -5"), never precedes it ("$- 5").
                if (!signed && i < end && IsSign(text[i]))
                {
                    negative = text[i] == '-';
                    i++;
                }
            }

            uint lo = 0, mid = 0, hi = 0;
            bool outOfRange = false;
            int integerDigits = 0;
            int groupDigits = 0;
            bool grouped = false;
            while (i < end)
            {
                char c = text[i];
                if (IsAsciiDigit(c))
                {
                    if (!outOfRange && !MultiplyAdd(ref lo, ref mid, ref hi, (uint)(c - '0')))
                        outOfRange = true;
                    integerDigits++;
                    groupDigits++;
                    i++;
                }
                else if (c != decimalSeparator && IsGroupSeparator(c, groupSeparator, spaceGroups) && IsGroup(text, i + 1, end))
                {
                    // The first group takes one to three digits; IsGroup makes every later group exactly three.
                    if (groupDigits == 0 || (!grouped && groupDigits > 3))
                        return StrictNumber.BadShape;
                    grouped = true;
                    groupDigits = 0;
                    i++;
                }
                else
                {
                    break;
                }
            }

            int scale = 0;
            if (i < end && text[i] == decimalSeparator)
            {
                i++;
                while (i < end && IsAsciiDigit(text[i]))
                {
                    if (!outOfRange && !MultiplyAdd(ref lo, ref mid, ref hi, (uint)(text[i] - '0')))
                        outOfRange = true;
                    scale++;
                    i++;
                }
            }
            if (integerDigits == 0 && scale == 0)
                return StrictNumber.BadShape;

            long exponent = 0;
            if (i < end && (text[i] == 'e' || text[i] == 'E'))
            {
                int j = i + 1;
                bool exponentNegative = false;
                if (j < end && IsSign(text[j]))
                {
                    exponentNegative = text[j] == '-';
                    j++;
                }
                int exponentDigits = 0;
                long magnitude = 0;
                while (j < end && IsAsciiDigit(text[j]))
                {
                    if (magnitude <= MaxExponentMagnitude)
                        magnitude = magnitude * 10 + (text[j] - '0');
                    exponentDigits++;
                    j++;
                }
                // An exponent of any length is part of the shape and is judged by its value.
                if (exponentDigits >= 1)
                {
                    exponent = exponentNegative ? -magnitude : magnitude;
                    i = j;
                }
            }

            if (!leadingCurrency && currencyLength > 0)
            {
                int j = SkipSpaceSeparators(text, i, end);
                if (Matches(text, j, end, currency, currencyStart, currencyLength))
                    i = j + currencyLength;
            }
            if (i != end)
                return StrictNumber.BadShape;
            if (outOfRange)
                return StrictNumber.OutOfRange;
            long folded = scale - exponent;
            bool zero = (lo | mid | hi) == 0;
            if (folded > MaxScale || (folded < -MaxMantissaDigits && !zero))
                return StrictNumber.OutOfRange;
            if (folded < 0 && zero)
                folded = 0;
            if (!TryBuild(lo, mid, hi, negative, (int)folded, out value))
                return StrictNumber.OutOfRange;
            return StrictNumber.Converted;
        }

        // Keeps ASCII and full-width digits and the first decimal separator; negates when the first sign mark before any digit and any opening parenthesis is a minus mark, or when a parenthesis is open at the first digit and a closing one follows it.
        private static bool TryExtractDigits(string text, int start, int end, char decimalSeparator, out decimal value)
        {
            value = 0m;
            uint lo = 0, mid = 0, hi = 0;
            int scale = 0;
            bool signNegative = false;
            bool signDecided = false;
            bool parenSeen = false;
            bool parenOpen = false;
            bool openAtDigit = false;
            bool closedAfterDigit = false;
            bool seenDigit = false;
            bool seenSeparator = false;
            for (int i = start; i < end; i++)
            {
                char c = text[i];
                int digit = ExtractionDigit(c);
                if (digit >= 0)
                {
                    if (!MultiplyAdd(ref lo, ref mid, ref hi, (uint)digit))
                        return false;
                    if (seenSeparator)
                        scale++;
                    if (!seenDigit)
                        openAtDigit = parenOpen;
                    seenDigit = true;
                }
                else if (c == decimalSeparator || (decimalSeparator == '.' && c == '\uFF0E'))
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
            return TryBuild(lo, mid, hi, signNegative || (openAtDigit && closedAfterDigit), scale, out value);
        }

        // Returns the value of an ASCII or full-width digit, or -1.
        private static int ExtractionDigit(char c)
        {
            if (c >= '0' && c <= '9')
                return c - '0';
            if (c >= '\uFF10' && c <= '\uFF19')
                return c - '\uFF10';
            return -1;
        }

        private static bool IsMinusMark(char c) =>
            c == '-' || c == '\u2212' || c == '\uFF0D' || c == '\uFE63' || c == '\u2010' || c == '\u2011' || c == '\u00AD';

        private static bool IsPlusMark(char c) => c == '+' || c == '\uFF0B';

        private static bool IsOpenParen(char c) => c == '(' || c == '\uFF08';

        private static bool IsCloseParen(char c) => c == ')' || c == '\uFF09';

        // Scans three digit groups with two identical date separators from start; next is the index after the third group.
        private static bool ScanDate(string text, int start, int end, FmpLocale locale, out DateTime date, out int next)
        {
            date = default;
            int i = start;
            int firstDigits = ReadDigits(text, ref i, end, out long first);
            if (firstDigits == 0 || i == end || !IsDateSeparator(text[i], locale.DateSeparator))
            {
                next = i;
                return false;
            }
            char separator = text[i++];
            int secondDigits = ReadDigits(text, ref i, end, out long second);
            if (secondDigits == 0 || i == end || text[i] != separator)
            {
                next = i;
                return false;
            }
            i++;
            int thirdDigits = ReadDigits(text, ref i, end, out long third);
            next = i;

            long year, month, day;
            int yearDigits, monthDigits, dayDigits;
            if (locale.DateOrder == FmpDateOrder.YearMonthDay)
            {
                year = first; yearDigits = firstDigits;
                month = second; monthDigits = secondDigits;
                day = third; dayDigits = thirdDigits;
            }
            else if (locale.DateOrder == FmpDateOrder.MonthDayYear)
            {
                month = first; monthDigits = firstDigits;
                day = second; dayDigits = secondDigits;
                year = third; yearDigits = thirdDigits;
            }
            else
            {
                day = first; dayDigits = firstDigits;
                month = second; monthDigits = secondDigits;
                year = third; yearDigits = thirdDigits;
            }
            if (yearDigits != 4 || monthDigits < 1 || monthDigits > 2 || dayDigits < 1 || dayDigits > 2)
                return false;
            if (year < 1 || year > MaxYear || month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth((int)year, (int)month))
                return false;
            date = new DateTime((int)year, (int)month, (int)day, 0, 0, 0, DateTimeKind.Unspecified);
            return true;
        }

        // Scans text[start..end) as a whole time; hours is after 12-hour mapping and ticks is the unsigned duration.
        private static bool ScanTime(string text, int start, int end, FmpLocale locale, out bool negative, out long hours, out long ticks)
        {
            negative = false;
            hours = 0;
            ticks = 0;
            int i = start;
            if (i < end && text[i] == '-')
            {
                negative = true;
                i++;
            }
            int hourDigits = ReadDigits(text, ref i, end, out long hour);
            if (hourDigits == 0 || i == end || !IsTimeSeparator(text[i], locale.TimeSeparator))
                return false;
            // The second time separator must equal the first, as the date separators must.
            char separator = text[i++];
            int minuteDigits = ReadDigits(text, ref i, end, out long minute);
            if (minuteDigits < 1 || minuteDigits > 2 || minute > 59)
                return false;
            long second = 0;
            long fraction = 0;
            if (i < end && text[i] == separator)
            {
                i++;
                int secondDigits = ReadDigits(text, ref i, end, out second);
                if (secondDigits < 1 || secondDigits > 2 || second > 59)
                    return false;
                if (i < end && (text[i] == locale.DecimalSeparator || text[i] == '.'))
                {
                    i++;
                    // The first six fraction digits are kept and any further digits are truncated.
                    int fractionDigits = 0;
                    while (i < end && IsAsciiDigit(text[i]))
                    {
                        if (fractionDigits < KeptFractionDigits)
                            fraction = fraction * 10 + (text[i] - '0');
                        fractionDigits++;
                        i++;
                    }
                    if (fractionDigits == 0)
                        return false;
                    for (int k = Math.Min(fractionDigits, KeptFractionDigits); k < TickFractionDigits; k++)
                        fraction *= 10;
                }
            }

            // Only plain spaces may precede the designator.
            int tail = i;
            while (tail < end && text[tail] == ' ')
                tail++;
            if (tail < end)
            {
                bool pm;
                if (IsDesignator(text, tail, end, locale.AmDesignator) || IsDesignator(text, tail, end, "AM"))
                    pm = false;
                else if (IsDesignator(text, tail, end, locale.PmDesignator) || IsDesignator(text, tail, end, "PM"))
                    pm = true;
                else
                    return false;
                if (negative || hour < 1 || hour > 12)
                    return false;
                hour = (hour == 12 ? 0 : hour) + (pm ? 12 : 0);
            }

            long rest = minute * TimeSpan.TicksPerMinute + second * TimeSpan.TicksPerSecond + fraction;
            // Hours past TimeSpan.MaxValue, including a saturated digit run, are rejected here.
            if (hour > (long.MaxValue - rest) / TimeSpan.TicksPerHour)
                return false;
            hours = hour;
            ticks = hour * TimeSpan.TicksPerHour + rest;
            return true;
        }

        // True when text[index..end) equals the trimmed designator, ordinal case-insensitive, and holds no tab, CR or LF.
        private static bool IsDesignator(string text, int index, int end, string designator)
        {
            int designatorStart = 0;
            int designatorEnd = designator.Length;
            Trim(designator, ref designatorStart, ref designatorEnd);
            int length = designatorEnd - designatorStart;
            if (length == 0 || end - index != length)
                return false;
            for (int k = index; k < end; k++)
            {
                char c = text[k];
                if (c == '\t' || c == '\r' || c == '\n')
                    return false;
            }
            return string.Compare(text, index, designator, designatorStart, length, StringComparison.OrdinalIgnoreCase) == 0;
        }

        // Reads ASCII digits from i and returns their count; value saturates above MaxDigitValue instead of overflowing.
        private static int ReadDigits(string text, ref int i, int end, out long value)
        {
            value = 0;
            int count = 0;
            while (i < end && IsAsciiDigit(text[i]))
            {
                if (value <= MaxDigitValue)
                    value = value * 10 + (text[i] - '0');
                count++;
                i++;
            }
            return count;
        }

        private static bool IsDateSeparator(char c, char localeSeparator) =>
            c == localeSeparator || c == '/' || c == '-' || c == '.' || c == '\\';

        private static bool IsTimeSeparator(char c, char localeSeparator) => c == localeSeparator || c == ':';

        // True when text trims to nothing.
        private static bool IsBlank(string text)
        {
            int start = 0;
            int end = text.Length;
            Trim(text, ref start, ref end);
            return start == end;
        }

        // Narrows text[start..end) past every char.IsWhiteSpace character at both ends.
        private static void Trim(string text, ref int start, ref int end)
        {
            while (start < end && char.IsWhiteSpace(text[start]))
                start++;
            while (end > start && char.IsWhiteSpace(text[end - 1]))
                end--;
        }

        // Builds the decimal for mantissa * 10^-scale, scaling a negative scale into the mantissa; false when inexact.
        private static bool TryBuild(uint lo, uint mid, uint hi, bool negative, int scale, out decimal value)
        {
            value = 0m;
            while (scale < 0)
            {
                if (!MultiplyAdd(ref lo, ref mid, ref hi, 0))
                    return false;
                scale++;
            }
            if (scale > MaxScale)
                return false;
            bool isZero = (lo | mid | hi) == 0;
            value = new decimal(unchecked((int)lo), unchecked((int)mid), unchecked((int)hi), negative && !isZero, (byte)scale);
            return true;
        }

        // Sets the 96-bit mantissa to mantissa * 10 + digit; false, leaving it unchanged, when the result needs more than 96 bits.
        private static bool MultiplyAdd(ref uint lo, ref uint mid, ref uint hi, uint digit)
        {
            ulong low = (ulong)lo * 10 + digit;
            ulong middle = (ulong)mid * 10 + (low >> 32);
            ulong high = (ulong)hi * 10 + (middle >> 32);
            if ((high >> 32) != 0)
                return false;
            lo = unchecked((uint)low);
            mid = unchecked((uint)middle);
            hi = unchecked((uint)high);
            return true;
        }

        // True when text[start..start+3) is three ASCII digits not followed by a fourth.
        private static bool IsGroup(string text, int start, int end)
        {
            if (end - start < 3)
                return false;
            if (!IsAsciiDigit(text[start]) || !IsAsciiDigit(text[start + 1]) || !IsAsciiDigit(text[start + 2]))
                return false;
            return start + 3 == end || !IsAsciiDigit(text[start + 3]);
        }

        // True when c is the thousands separator, or a plain or narrow no-break space where that separator is a no-break space.
        private static bool IsGroupSeparator(char c, char groupSeparator, bool spaceGroups) =>
            c == groupSeparator || (spaceGroups && (c == ' ' || c == NarrowNoBreakSpace));

        // True when text at index starts with the ordinal characters symbol[symbolStart..symbolStart+length), within end.
        private static bool Matches(string text, int index, int end, string symbol, int symbolStart, int length)
        {
            if (end - index < length)
                return false;
            for (int k = 0; k < length; k++)
            {
                if (text[index + k] != symbol[symbolStart + k])
                    return false;
            }
            return true;
        }

        // Returns the first index at or after start, within end, that is not a Unicode space separator.
        private static int SkipSpaceSeparators(string text, int start, int end)
        {
            while (start < end && char.GetUnicodeCategory(text[start]) == UnicodeCategory.SpaceSeparator)
                start++;
            return start;
        }

        private static bool IsAsciiDigit(char c) => c >= '0' && c <= '9';

        private static bool IsSign(char c) => c == '+' || c == '-';
    }
}

// PORT STATUS: confidence=high todos=0
