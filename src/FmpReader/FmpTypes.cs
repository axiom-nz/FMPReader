// Port of fmptools src/fmp.h at 2738719.
using System;
using System.Text;

namespace FmpReader
{
    public enum FmpError
    {
        Ok = 0,
        Open,
        Read,
        Seek,
        Malloc,
        NoFmemopen,
        BadMagicNumber,
        BadSector,
        BadSectorCount,
        DataExceedsSectorSize,
        IncompleteSector,
        UnrecognizedCode,
        UnsupportedCharacterSet,
        UserAborted,
        EncryptedFile,
        UnsupportedFormat,
    }

    public enum FmpColumnType
    {
        Unknown,
        Text,
        Number,
        Date,
        Time,
        Container,
        Calc,
        Summary,
        Global,
    }

    public enum FmpColumnCollation
    {
        English = 0x00,
        French = 0x01,
        German = 0x03,
        Italian = 0x04,
        Dutch = 0x05,
        Swedish = 0x07,
        Spanish = 0x08,
        Danish = 0x09,
        Portuguese = 0x0A,
        Norwegian = 0x0C,
        Finnish = 0x11,
        Greek = 0x14,
        Icelandic = 0x15,
        Turkish = 0x18,
        Romanian = 0x27,
        Polish = 0x2a,
        Hungarian = 0x2b,
        Russian = 0x31,
        Czech = 0x38,
        Ukrainian = 0x3e,
        Croatian = 0x42,
        Catalan = 0x49,
        FinnishAlt = 0x62,
        SwedishAlt = 0x63,
        GermanAlt = 0x64,
        SpanishAlt = 0x65,
        Ascii = 0x66,
    }

    public enum FmpHandlerStatus
    {
        Ok,
        Skip,
        Abort,
    }

    // Type and Collation are only read by the fp3/fp5 parser, so they stay Unknown and English for fp7/fmp12.
    public sealed class FmpColumn
    {
        internal FmpColumn()
        {
        }

        public int Index { get; internal set; }

        public FmpColumnType Type { get; internal set; }

        public FmpColumnCollation Collation { get; internal set; }

        // Decodes Utf8Name up to its first NUL on every call.
        public string Name => Encoding.UTF8.GetString(Utf8Name, 0, Internal.Strlen(Utf8Name));

        internal byte[] Utf8Name = new byte[64];
    }

    public sealed class FmpTable
    {
        internal FmpTable()
        {
        }

        public int Index { get; internal set; }

        // Decodes Utf8Name up to its first NUL on every call.
        public string Name => Encoding.UTF8.GetString(Utf8Name, 0, Internal.Strlen(Utf8Name));

        internal byte[] Utf8Name = new byte[64];
    }

    public delegate FmpHandlerStatus FmpValueHandler(int row, FmpColumn column, string value);

    public sealed class FmpException : Exception
    {
        internal FmpException(FmpError code)
            : base("FileMaker file error " + (int)code + " (" + code + ")")
        {
            Code = code;
        }

        public FmpError Code { get; }
    }
}

// PORT STATUS: confidence=high todos=0
