using System;

namespace FmpReader
{
    /// <summary>The code Open or a walk ends with; the values are fixed because the CLI prints them.</summary>
    public enum FmpError
    {
        /// <summary>The call succeeded.</summary>
        Ok = 0,
        /// <summary>The file could not be opened.</summary>
        Open = 1,
        /// <summary>A read from the file failed or came up short.</summary>
        Read = 2,
        /// <summary>The stream cannot seek or report its length.</summary>
        Seek = 3,
        /// <summary>The header does not start with the FileMaker magic number.</summary>
        BadMagicNumber = 6,
        /// <summary>A block id points outside the file.</summary>
        BadSector = 7,
        /// <summary>The file size does not match its block count, or a block could not be read.</summary>
        BadSectorCount = 8,
        /// <summary>A chunk runs past the end of its block.</summary>
        DataExceedsSectorSize = 9,
        /// <summary>A block holds a chunk code the decoder does not know.</summary>
        UnrecognizedCode = 11,
        /// <summary>The handler stopped the walk.</summary>
        UserAborted = 13,
        /// <summary>The file is encrypted.</summary>
        EncryptedFile = 14,
        /// <summary>The file is not in the HBAM7 (.fmp12) format.</summary>
        UnsupportedFormat = 15,
    }

    /// <summary>The data type of a column.</summary>
    public enum FmpColumnType
    {
        /// <summary>No usable field definition.</summary>
        Unknown = 0,
        /// <summary>Text.</summary>
        Text = 1,
        /// <summary>Number.</summary>
        Number = 2,
        /// <summary>Date.</summary>
        Date = 3,
        /// <summary>Time.</summary>
        Time = 4,
        /// <summary>Timestamp.</summary>
        Timestamp = 5,
        /// <summary>Container.</summary>
        Container = 6,
    }

    /// <summary>Whether a column is a normal, calculation or summary field.</summary>
    public enum FmpFieldKind
    {
        /// <summary>No usable field definition.</summary>
        Unknown = 0,
        /// <summary>A data field.</summary>
        Normal = 1,
        /// <summary>A calculation field.</summary>
        Calculation = 2,
        /// <summary>A summary field.</summary>
        Summary = 3,
    }

    /// <summary>The auto-enter options set on a column.</summary>
    [Flags]
    public enum FmpAutoEnter
    {
        /// <summary>No auto-enter.</summary>
        None = 0,
        /// <summary>A creation or modification value such as a date or account name.</summary>
        CreationOrModification = 0x01,
        /// <summary>A serial number.</summary>
        Serial = 0x02,
        /// <summary>A fixed data value.</summary>
        Data = 0x04,
        /// <summary>A calculated value.</summary>
        Calculated = 0x08,
    }

    /// <summary>A field of a table, read with FmpFile.ListColumns.</summary>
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

    /// <summary>A table of the file, read with FmpFile.ListTables.</summary>
    public sealed class FmpTable
    {
        // The decoded name; the buffer starts at 64 bytes and grows in faithful mode.
        private ByteBuffer _name = new ByteBuffer(FmpFile.CompatNameSize);

        // The decoded name string, cached until the buffer is next written.
        private string? _nameText;

        internal FmpTable()
        {
        }

        /// <summary>The table's 1-based index in the file.</summary>
        public int Index { get; internal set; }

        /// <summary>The table name, decoded once until the name next changes.</summary>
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

    /// <summary>Receives one stored repetition; returns true to continue the walk and false to stop it.</summary>
    public delegate bool FmpValueHandler(FmpCell cell);

    /// <summary>Receives one joined value of a repeating cell; returns true to continue the walk and false to stop it.</summary>
    public delegate bool FmpJoinedValueHandler(int row, FmpColumn column, string value);

    /// <summary>Thrown when a call fails with an FmpError code.</summary>
    public sealed class FmpException : Exception
    {
        internal FmpException(FmpError code)
            : base("FileMaker file error: " + code)
        {
            Code = code;
        }

        /// <summary>The code the failing call ended with.</summary>
        public FmpError Code { get; }
    }
}
