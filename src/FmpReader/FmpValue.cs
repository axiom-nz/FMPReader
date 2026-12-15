// FmpReader phase 2; no fmptools counterpart.
using System;

namespace FmpReader
{
    /// <summary>How a value's text was interpreted.</summary>
    public enum FmpValueStatus : byte
    {
        /// <summary>The text parsed as the column type by the strict rules; every value of a Text column, blank or not.</summary>
        Converted = 1,

        /// <summary>A number converted by FileMaker-style digit extraction after the strict grammar rejected it; only under FileMakerDigits.</summary>
        Extracted = 2,

        /// <summary>An empty or whitespace-only value of a non-text column.</summary>
        Blank = 3,

        /// <summary>Text the parsing rules reject, and every value of an Unknown-type column.</summary>
        Unconverted = 0,
    }

    /// <summary>One stored repetition of a field: its text as the file holds it and, when it converts, its typed value.</summary>
    public readonly struct FmpValue
    {
        private readonly string? text;
        // The converted number; meaningful only for a Number value that is Converted or Extracted.
        private readonly decimal number;
        // The ticks of the converted DateTime or TimeSpan; meaningful only for a Converted date, time or timestamp.
        private readonly long ticks;

        internal FmpValue(FmpColumnType type, FmpValueStatus status, string text, decimal number, long ticks)
        {
            Type = type;
            Status = status;
            this.text = text;
            this.number = number;
            this.ticks = ticks;
        }

        /// <summary>The column's data type when the value was read; Unknown when the column has no usable field definition.</summary>
        public FmpColumnType Type { get; }

        /// <summary>How Text was interpreted: Converted, Extracted, Blank or Unconverted.</summary>
        public FmpValueStatus Status { get; }

        /// <summary>The value as the file holds it, decoded faithfully and never trimmed or normalized by the parser.</summary>
        public string Text => text ?? "";

        /// <summary>The exact value when Type is Number and Status is Converted or Extracted; otherwise null.</summary>
        public decimal? Number =>
            Type == FmpColumnType.Number && (Status == FmpValueStatus.Converted || Status == FmpValueStatus.Extracted) ? number : (decimal?)null;

        /// <summary>For Date, midnight of that day; for Timestamp, the date and time; DateTimeKind.Unspecified; null unless Converted.</summary>
        public DateTime? DateTime =>
            (Type == FmpColumnType.Date || Type == FmpColumnType.Timestamp) && Status == FmpValueStatus.Converted ? new System.DateTime(ticks) : (DateTime?)null;

        /// <summary>For Time, the time of day or duration; null unless Converted.</summary>
        public TimeSpan? Time => Type == FmpColumnType.Time && Status == FmpValueStatus.Converted ? new TimeSpan(ticks) : (TimeSpan?)null;

        /// <summary>Number when T is decimal, DateTime when T is DateTime and Time when T is TimeSpan; null for any other T, and for Blank and Unconverted.</summary>
        public T? Get<T>() where T : struct => Getter<T>.Read?.Invoke(this);

        /// <summary>The typed value boxed when Converted or Extracted, and Text for every other status (Text, Container, Blank, Unconverted).</summary>
        public object? ToObject()
        {
            switch (Status)
            {
                case FmpValueStatus.Blank:
                    return Text;
                case FmpValueStatus.Converted:
                case FmpValueStatus.Extracted:
                    switch (Type)
                    {
                        case FmpColumnType.Number:
                            return number;
                        case FmpColumnType.Date:
                        case FmpColumnType.Timestamp:
                            return new System.DateTime(ticks);
                        case FmpColumnType.Time:
                            return new TimeSpan(ticks);
                        default:
                            return Text;
                    }
                default:
                    return Text;
            }
        }

        /// <summary>The culture-invariant canonical text of a Converted or Extracted Number, Date, Time or Timestamp — numbers keep their scale (31.8750), dates are yyyy-MM-dd, timestamps yyyy-MM-dd HH:mm:ss with .fffffff when fractional, times [-]H:mm:ss with unbounded hours and .fffffff when fractional — and null for any other value. Identical to the typed form the CLI writes; never depends on the current culture.</summary>
        public string? ToCanonicalString() => CanonicalFormat.InvariantForm(this);

        /// <summary>Wraps a time to time-of-day: a non-negative value at or beyond 24 hours loses whole days (24:00:00 becomes 00:00:00, 25:00:00 becomes 01:00:00); negative values, which are durations, are returned unchanged. FileMaker renders end-of-day midnight as 24:00:00, so a Time column can hold TimeSpan values of 24 hours or more.</summary>
        public static TimeSpan NormalizeTimeSpan(TimeSpan time) =>
            time.Ticks < 0 ? time : time.Subtract(TimeSpan.FromDays(time.Ticks / TimeSpan.TicksPerDay));

        /// <summary>Text.</summary>
        public override string ToString() => Text;

        // The accessor Get<T> reads through, chosen once per T by typeof; null for an unsupported T.
        private static class Getter<T> where T : struct
        {
            internal static readonly Func<FmpValue, T?>? Read =
                typeof(T) == typeof(decimal) ? (Func<FmpValue, T?>)(object)(Func<FmpValue, decimal?>)(v => v.Number)
                : typeof(T) == typeof(System.DateTime) ? (Func<FmpValue, T?>)(object)(Func<FmpValue, DateTime?>)(v => v.DateTime)
                : typeof(T) == typeof(TimeSpan) ? (Func<FmpValue, T?>)(object)(Func<FmpValue, TimeSpan?>)(v => v.Time)
                : null;
        }
    }
}

// PORT STATUS: confidence=high todos=0
