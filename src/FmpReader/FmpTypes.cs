using System;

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

    public sealed class FmpColumn
    {
        // The decoded key 16 name; the buffer starts at 64 bytes and grows in faithful mode.
        private ByteBuffer _name = new ByteBuffer(FmpFile.CompatNameSize);

        // The decoded key 3 comment and key 12 next serial value; no array when the field node has none.
        private ByteBuffer _comment;
        private ByteBuffer _nextSerial;

        // The decoded strings, each cached until its buffer is next written.
        private string? _nameText;
        private string? _commentText;
        private string? _nextSerialText;

        internal FmpColumn()
        {
        }

        /// <summary>The column's 1-based field index in its table.</summary>
        public int Index { get; internal set; }

        /// <summary>The column name, decoded once until the name next changes.</summary>
        public string Name => _nameText ??= _name.ToString();

        /// <summary>Data type, or the result type of a calculation or summary; Unknown when there is no usable field definition or its type byte is outside 1-6.</summary>
        public FmpColumnType Type => Definition?.Type ?? FmpColumnType.Unknown;

        /// <summary>Normal, calculation or summary; Unknown outside 1-3 or without a field definition.</summary>
        public FmpFieldKind Kind => Definition?.Kind ?? FmpFieldKind.Unknown;

        /// <summary>One value per file, read with ReadGlobals; never in record data.</summary>
        public bool IsGlobal => Definition?.IsGlobal ?? false;

        /// <summary>False for unstored calculations and for summaries: nothing is stored anywhere.</summary>
        public bool IsStored => Definition?.IsStored ?? true;

        /// <summary>True when records hold values for this column; a consumer skips columns where this is false.</summary>
        public bool HasRecordValues => !IsGlobal && IsStored && Kind != FmpFieldKind.Summary;

        /// <summary>Declared repetitions; 1 when the field definition is missing or the field reads 0.</summary>
        public int MaxRepetitions => Definition?.MaxRepetitions ?? 1;

        /// <summary>True when a value index exists for this column.</summary>
        public bool IsIndexed => Definition?.IsIndexed ?? false;

        /// <summary>The auto-enter source of this column.</summary>
        public FmpAutoEnter AutoEnter => Definition?.AutoEnter ?? FmpAutoEnter.None;

        /// <summary>The next serial value as stored; null when the field node has none.</summary>
        public string? NextSerialValue => _nextSerial.Bytes == null ? null : (_nextSerialText ??= _nextSerial.ToString());

        /// <summary>The field comment; null when the field node has none.</summary>
        public string? Comment => _comment.Bytes == null ? null : (_commentText ??= _comment.ToString());

        // The key 2 record; null when the field node has none or its last one is shorter than 26 bytes.
        internal FieldDefinition? Definition { get; set; }

        // The name's UTF-8 bytes, for tests and the dump harness.
        internal ByteBuffer Utf8Name => _name;

        // Appends raw UTF-8 name bytes (tests only).
        internal void AppendNameBytes(ByteSlice bytes)
        {
            _name.Append(bytes);
            _nameText = null;
        }

        // Empties the name (tests only).
        internal void ClearName()
        {
            _name.Clear();
            _nameText = null;
        }

        // Decodes a masked name segment into the name, replacing it when first.
        internal void AppendName(ByteSlice masked, byte xorMask, bool compat, bool first)
        {
            _name.AppendName(masked, xorMask, compat, first);
            _nameText = null;
        }

        // Decodes a masked comment segment into the comment, replacing it when first.
        internal void AppendComment(ByteSlice masked, byte xorMask, bool first)
        {
            _comment.AppendText(masked, xorMask, first);
            _commentText = null;
        }

        // Decodes a masked next-serial segment into the next serial value, replacing it when first.
        internal void AppendNextSerial(ByteSlice masked, byte xorMask, bool first)
        {
            _nextSerial.AppendText(masked, xorMask, first);
            _nextSerialText = null;
        }
    }

    public sealed class FmpTable
    {
        // The decoded name; the buffer starts at 64 bytes and grows in faithful mode.
        private ByteBuffer _name = new ByteBuffer(FmpFile.CompatNameSize);

        // The decoded name string, cached until the buffer is next written.
        private string? _nameText;

        internal FmpTable()
        {
        }

        public int Index { get; internal set; }

        // The table name, decoded once until the name next changes.
        public string Name => _nameText ??= _name.ToString();

        // The name's UTF-8 bytes, for tests and the dump harness.
        internal ByteBuffer Utf8Name => _name;

        // Appends raw UTF-8 name bytes (tests only).
        internal void AppendNameBytes(ByteSlice bytes)
        {
            _name.Append(bytes);
            _nameText = null;
        }

        // Empties the name (tests only).
        internal void ClearName()
        {
            _name.Clear();
            _nameText = null;
        }

        // Decodes a masked name segment into the name, replacing it when first.
        internal void AppendName(ByteSlice masked, byte xorMask, bool compat, bool first)
        {
            _name.AppendName(masked, xorMask, compat, first);
            _nameText = null;
        }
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
