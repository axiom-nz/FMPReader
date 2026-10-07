// FmpReader phase 2; no fmptools counterpart.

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
}

// PORT STATUS: confidence=high todos=0
