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
        Unknown = 0,
        Text = 1,
        Number = 2,
        Date = 3,
        Time = 4,
        Timestamp = 5,
        Container = 6,
    }

    public enum FmpFieldKind
    {
        Unknown = 0,
        Normal = 1,
        Calculation = 2,
        Summary = 3,
    }

    [Flags]
    public enum FmpAutoEnter
    {
        None = 0,
        CreationOrModification = 0x01,
        Serial = 0x02,
        Data = 0x04,
        Calculated = 0x08,
    }

    public enum FmpHandlerStatus
    {
        Ok,
        Skip,
        Abort,
    }

    // The field-definition properties decode Definition, the raw key 2 record, on every call.
    public sealed class FmpColumn
    {
        // The length of the key 2 field-definition record.
        internal const int DefinitionLength = 26;

        internal FmpColumn()
        {
        }

        /// <summary>The column's 1-based field index in its table.</summary>
        public int Index { get; internal set; }

        /// <summary>The column name, decoded from the first Utf8NameUsed bytes of Utf8Name on every call.</summary>
        public string Name => Encoding.UTF8.GetString(Utf8Name, 0, Utf8NameUsed);

        /// <summary>Data type, or the result type of a calculation or summary; Unknown when there is no usable field definition or its type byte is outside 1-6.</summary>
        public FmpColumnType Type
        {
            get
            {
                if (!HasDefinition)
                    return FmpColumnType.Unknown;
                byte type = Definition![1];
                return type >= 1 && type <= 6 ? (FmpColumnType)type : FmpColumnType.Unknown;
            }
        }

        /// <summary>Normal, calculation or summary; Unknown outside 1-3 or without a field definition.</summary>
        public FmpFieldKind Kind
        {
            get
            {
                if (!HasDefinition)
                    return FmpFieldKind.Unknown;
                byte kind = Definition![0];
                return kind >= 1 && kind <= 3 ? (FmpFieldKind)kind : FmpFieldKind.Unknown;
            }
        }

        /// <summary>One value per file, read with ReadGlobals; never in record data.</summary>
        public bool IsGlobal => HasDefinition && (Definition![9] & 0x01) != 0;

        /// <summary>False for unstored calculations and for summaries: nothing is stored anywhere.</summary>
        public bool IsStored => !HasDefinition || ((Definition![9] & 0x02) == 0 && Kind != FmpFieldKind.Summary);

        /// <summary>True when records hold values for this column; a consumer skips columns where this is false.</summary>
        public bool HasRecordValues => !IsGlobal && IsStored && Kind != FmpFieldKind.Summary;

        /// <summary>Declared repetitions; 1 when the field definition is missing or the field reads 0.</summary>
        public int MaxRepetitions
        {
            get
            {
                if (!HasDefinition)
                    return 1;
                int repetitions = (Definition![24] << 8) | Definition[25];
                return repetitions == 0 ? 1 : repetitions;
            }
        }

        /// <summary>True when a value index exists for this column.</summary>
        public bool IsIndexed => HasDefinition && Definition![8] != 0;

        /// <summary>The auto-enter source of this column.</summary>
        public FmpAutoEnter AutoEnter => HasDefinition ? (FmpAutoEnter)(Definition![11] & 0x0F) : FmpAutoEnter.None;

        /// <summary>The next serial value as stored; null when the field node has none.</summary>
        public string? NextSerialValue => Utf8NextSerial == null ? null : Encoding.UTF8.GetString(Utf8NextSerial, 0, NextSerialUsed);

        /// <summary>The field comment; null when the field node has none.</summary>
        public string? Comment => Utf8Comment == null ? null : Encoding.UTF8.GetString(Utf8Comment, 0, CommentUsed);

        // The decoded key 16 name and its byte count; the buffer starts at 64 bytes and grows in faithful mode.
        internal byte[] Utf8Name = new byte[FmpFile.CompatNameSize];
        internal int Utf8NameUsed;

        // The raw key 2 record; null when the field node has none.
        internal byte[]? Definition;

        // The decoded key 3 comment and its byte count; null when the field node has none.
        internal byte[]? Utf8Comment;
        internal int CommentUsed;

        // The decoded key 12 next serial value and its byte count; null when the field node has none.
        internal byte[]? Utf8NextSerial;
        internal int NextSerialUsed;

        private bool HasDefinition => Definition != null && Definition.Length >= DefinitionLength;
    }

    public sealed class FmpTable
    {
        internal FmpTable()
        {
        }

        public int Index { get; internal set; }

        // Decodes the first Utf8NameUsed bytes of Utf8Name on every call.
        public string Name => Encoding.UTF8.GetString(Utf8Name, 0, Utf8NameUsed);

        // The decoded name and its byte count; the buffer starts at 64 bytes and grows in faithful mode.
        internal byte[] Utf8Name = new byte[FmpFile.CompatNameSize];
        internal int Utf8NameUsed;
    }

    /// <summary>One stored repetition of a global field, read with FmpFile.ReadGlobals.</summary>
    public sealed class FmpGlobalValue
    {
        internal FmpGlobalValue(FmpColumn column, int repetition, FmpValue value)
        {
            Column = column;
            Repetition = repetition;
            Value = value;
        }

        /// <summary>The global column the value belongs to.</summary>
        public FmpColumn Column { get; }

        /// <summary>The 1-based repetition; 1 for a non-repeating field.</summary>
        public int Repetition { get; }

        /// <summary>The value, typed by the column's type in the file's locale and number mode.</summary>
        public FmpValue Value { get; }
    }

    /// <summary>Receives one stored repetition: row counts records in file order, recordId is the record's path key, and repetition is 1-based.</summary>
    public delegate FmpHandlerStatus FmpValueHandler(int row, int recordId, FmpColumn column, int repetition, FmpValue value);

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
