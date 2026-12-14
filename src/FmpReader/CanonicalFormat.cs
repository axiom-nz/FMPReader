using System;
using System.Globalization;
using System.Text;

namespace FmpReader
{
    // The culture-invariant canonical text of a value, shared by FmpValue.ToCanonicalString and the CLI's typed and audit writers.
    internal static class CanonicalFormat
    {
        // Appends the invariant form of a converted number, date, time or timestamp; false, appending nothing, for every other value.
        internal static bool AppendInvariantForm(StringBuilder line, FmpValue value)
        {
            if (value.Status != FmpValueStatus.Converted && value.Status != FmpValueStatus.Extracted)
                return false;
            switch (value.Type)
            {
                case FmpColumnType.Number:
                    AppendDecimal(line, value.Number!.Value);
                    return true;
                case FmpColumnType.Date:
                    AppendDate(line, value.DateTime!.Value);
                    return true;
                case FmpColumnType.Timestamp:
                    DateTime timestamp = value.DateTime!.Value;
                    AppendDate(line, timestamp);
                    line.Append(' ');
                    AppendClock(line, (ulong)timestamp.TimeOfDay.Ticks, 2);
                    return true;
                case FmpColumnType.Time:
                    AppendTime(line, value.Time!.Value);
                    return true;
                default:
                    return false;
            }
        }

        // The invariant form of a converted number, date, time or timestamp; null for every other value.
        internal static string? InvariantForm(FmpValue value)
        {
            var form = new StringBuilder(32);
            return AppendInvariantForm(form, value) ? form.ToString() : null;
        }

        // Appends time as [-]H:mm:ss with unbounded hours and seven fraction digits when the ticks below a second are nonzero.
        private static void AppendTime(StringBuilder line, TimeSpan time)
        {
            long ticks = time.Ticks;
            if (ticks < 0)
                line.Append('-');
            AppendClock(line, ticks < 0 ? (ulong)(-(ticks + 1)) + 1 : (ulong)ticks, 1);
        }

        // Appends ticks as hours of at least hourWidth digits, then :mm:ss and seven fraction digits when the ticks below a second are nonzero.
        private static void AppendClock(StringBuilder line, ulong ticks, int hourWidth)
        {
            AppendDigits(line, ticks / (ulong)TimeSpan.TicksPerHour, hourWidth);
            line.Append(':');
            AppendDigits(line, ticks / (ulong)TimeSpan.TicksPerMinute % 60, 2);
            line.Append(':');
            AppendDigits(line, ticks / (ulong)TimeSpan.TicksPerSecond % 60, 2);
            ulong fraction = ticks % (ulong)TimeSpan.TicksPerSecond;
            if (fraction != 0)
            {
                line.Append('.');
                AppendDigits(line, fraction, 7);
            }
        }

        // Appends date as yyyy-MM-dd.
        private static void AppendDate(StringBuilder line, DateTime date)
        {
            AppendDigits(line, (ulong)date.Year, 4);
            line.Append('-');
            AppendDigits(line, (ulong)date.Month, 2);
            line.Append('-');
            AppendDigits(line, (ulong)date.Day, 2);
        }

        // Appends number as decimal.ToString(CultureInfo.InvariantCulture) writes it, scale kept.
        private static void AppendDecimal(StringBuilder line, decimal number)
        {
            // decimal.Scale is .NET 7+; netstandard2.0 reads the scale from the flags word of GetBits.
            int scale = (decimal.GetBits(number)[3] >> 16) & 0xFF;
            decimal magnitude = number < 0 ? -number : number;
            decimal mantissa = scale < Pow10.Length ? magnitude * Pow10[scale] : decimal.MaxValue;
            if (mantissa > ulong.MaxValue)
            {
                // PERF(port): a mantissa above 64 bits allocates its string; such values are rare.
                line.Append(number.ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (number < 0)
                line.Append('-');
            AppendDigits(line, (ulong)mantissa, scale + 1);
            if (scale > 0)
                line.Insert(line.Length - scale, '.');
        }

        private static readonly decimal[] Pow10 =
        {
            1m, 10m, 100m, 1000m, 10000m, 100000m, 1000000m, 10000000m, 100000000m, 1000000000m,
            10000000000m, 100000000000m, 1000000000000m, 10000000000000m, 100000000000000m,
            1000000000000000m, 10000000000000000m, 100000000000000000m, 1000000000000000000m, 10000000000000000000m,
        };

        // Appends value in decimal digits, zero-padded to at least width digits.
        private static void AppendDigits(StringBuilder line, ulong value, int width)
        {
            int digits = 1;
            for (ulong rest = value / 10; rest != 0; rest /= 10)
                digits++;
            if (width > digits)
                line.Append('0', width - digits);
            int end = line.Length + digits;
            line.Append('0', digits);
            for (int i = end - 1; i >= end - digits; i--)
            {
                line[i] = (char)('0' + (int)(value % 10));
                value /= 10;
            }
        }
    }
}