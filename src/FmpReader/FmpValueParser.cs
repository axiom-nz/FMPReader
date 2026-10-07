// FmpReader phase 2; no fmptools counterpart.
using System.Globalization;

namespace FmpReader
{
    // Pure parsers from value text to typed values; no allocation and no exception on any input.
    internal static class FmpValueParser
    {
        private const char NoBreakSpace = '\u00A0';
        private const char NarrowNoBreakSpace = '\u202F';
        private const int MaxScale = 28;
        private const int MaxExponentDigits = 3;

        // Returns Converted, Extracted, Blank or Unconverted; value is set for the first two.
        internal static FmpValueStatus TryParseNumber(string text, FmpLocale locale, FmpNumberParsing numberParsing, out decimal value)
        {
            value = 0m;
            if (text == null)
                return FmpValueStatus.Blank;
            int start = 0;
            int end = text.Length;
            while (start < end && char.IsWhiteSpace(text[start]))
                start++;
            while (end > start && char.IsWhiteSpace(text[end - 1]))
                end--;
            if (start == end)
                return FmpValueStatus.Blank;
            if (TryParseStrictNumber(text, start, end, locale, out value))
                return FmpValueStatus.Converted;
            if (numberParsing == FmpNumberParsing.FileMakerDigits && TryExtractDigits(text, start, end, locale.DecimalSeparator, out value))
                return FmpValueStatus.Extracted;
            value = 0m;
            return FmpValueStatus.Unconverted;
        }

        // Parses text[start..end) by the strict number grammar of the locale; false on any mismatch or inexact value.
        private static bool TryParseStrictNumber(string text, int start, int end, FmpLocale locale, out decimal value)
        {
            value = 0m;
            char decimalSeparator = locale.DecimalSeparator;
            char groupSeparator = locale.ThousandsSeparator;
            bool spaceGroups = groupSeparator == NoBreakSpace;
            string currency = locale.CurrencySymbol;
            int currencyStart = 0;
            int currencyEnd = currency.Length;
            while (currencyStart < currencyEnd && char.IsWhiteSpace(currency[currencyStart]))
                currencyStart++;
            while (currencyEnd > currencyStart && char.IsWhiteSpace(currency[currencyEnd - 1]))
                currencyEnd--;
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
            int integerDigits = 0;
            int groupDigits = 0;
            bool grouped = false;
            while (i < end)
            {
                char c = text[i];
                if (IsAsciiDigit(c))
                {
                    if (!MultiplyAdd(ref lo, ref mid, ref hi, (uint)(c - '0')))
                        return false;
                    integerDigits++;
                    groupDigits++;
                    i++;
                }
                else if (c != decimalSeparator && IsGroupSeparator(c, groupSeparator, spaceGroups) && IsGroup(text, i + 1, end))
                {
                    // The first group takes one to three digits; IsGroup makes every later group exactly three.
                    if (groupDigits == 0 || (!grouped && groupDigits > 3))
                        return false;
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
                    if (!MultiplyAdd(ref lo, ref mid, ref hi, (uint)(text[i] - '0')))
                        return false;
                    scale++;
                    i++;
                }
            }
            if (integerDigits == 0 && scale == 0)
                return false;

            int exponent = 0;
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
                int magnitude = 0;
                while (j < end && IsAsciiDigit(text[j]) && exponentDigits <= MaxExponentDigits)
                {
                    magnitude = magnitude * 10 + (text[j] - '0');
                    exponentDigits++;
                    j++;
                }
                // An exponent of four or more digits is left unconsumed, so the value fails the end test.
                if (exponentDigits >= 1 && exponentDigits <= MaxExponentDigits)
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
                return false;

            return TryBuild(lo, mid, hi, negative, scale - exponent, out value);
        }

        // Keeps the ASCII digits, the first decimal separator and a '-' before the first digit, and drops everything else.
        private static bool TryExtractDigits(string text, int start, int end, char decimalSeparator, out decimal value)
        {
            value = 0m;
            uint lo = 0, mid = 0, hi = 0;
            int scale = 0;
            bool negative = false;
            bool seenDigit = false;
            bool seenSeparator = false;
            for (int i = start; i < end; i++)
            {
                char c = text[i];
                if (IsAsciiDigit(c))
                {
                    if (!MultiplyAdd(ref lo, ref mid, ref hi, (uint)(c - '0')))
                        return false;
                    if (seenSeparator)
                        scale++;
                    seenDigit = true;
                }
                else if (c == decimalSeparator)
                {
                    seenSeparator = true;
                }
                else if (c == '-' && !seenDigit)
                {
                    negative = true;
                }
            }
            if (!seenDigit)
                return false;
            return TryBuild(lo, mid, hi, negative, scale, out value);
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
