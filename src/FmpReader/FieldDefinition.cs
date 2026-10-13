namespace FmpReader
{
    // The key 2 field-definition record under a field node, decoded from its first 26 bytes.
    internal readonly struct FieldDefinition
    {
        // The byte count of a usable record; a shorter one is no definition.
        internal const int Length = 26;

        private const int KindOffset = 0;
        private const int TypeOffset = 1;
        private const int IndexedOffset = 8;
        private const int StorageOffset = 9;
        private const int AutoEnterOffset = 11;
        private const int RepetitionsOffset = 24;

        // Storage byte bits: one value per file, and nothing stored.
        private const byte GlobalMask = 0x01;
        private const byte UnstoredMask = 0x02;

        // The auto-enter source is the low four bits of its byte.
        private const byte AutoEnterMask = 0x0F;

        private readonly byte _kind;
        private readonly byte _type;
        private readonly byte _indexed;
        private readonly byte _storage;
        private readonly byte _autoEnter;
        private readonly int _repetitions;

        private FieldDefinition(ByteSlice record)
        {
            _kind = record[KindOffset];
            _type = record[TypeOffset];
            _indexed = record[IndexedOffset];
            _storage = record[StorageOffset];
            _autoEnter = record[AutoEnterOffset];
            _repetitions = (record[RepetitionsOffset] << 8) | record[RepetitionsOffset + 1];
        }

        // The definition the record holds; null when it is shorter than 26 bytes.
        internal static FieldDefinition? From(ByteSlice record) =>
            record.Length < Length ? null : new FieldDefinition(record);

        // Normal, calculation or summary; Unknown outside 1-3.
        public FmpFieldKind Kind => _kind >= 1 && _kind <= 3 ? (FmpFieldKind)_kind : FmpFieldKind.Unknown;

        // The data or result type; Unknown outside 1-6.
        public FmpColumnType Type => _type >= 1 && _type <= 6 ? (FmpColumnType)_type : FmpColumnType.Unknown;

        public bool IsIndexed => _indexed != 0;

        public bool IsGlobal => (_storage & GlobalMask) != 0;

        // False for an unstored calculation and for a summary.
        public bool IsStored => (_storage & UnstoredMask) == 0 && Kind != FmpFieldKind.Summary;

        public FmpAutoEnter AutoEnter => (FmpAutoEnter)(_autoEnter & AutoEnterMask);

        // The declared repetitions, big-endian; 1 when the record reads 0.
        public int MaxRepetitions => _repetitions == 0 ? 1 : _repetitions;
    }
}
