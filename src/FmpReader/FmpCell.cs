namespace FmpReader
{
    /// <summary>One stored repetition that ReadValues delivers to its handler.</summary>
    public readonly struct FmpCell
    {
        internal FmpCell(int row, int recordId, FmpColumn column, int repetition, FmpValue value)
        {
            Row = row;
            RecordId = recordId;
            Column = column;
            Repetition = repetition;
            Value = value;
        }

        /// <summary>The record's 1-based position in file order; a record with no stored values or deleted from the file takes no row.</summary>
        public int Row { get; }

        /// <summary>FileMaker's record id, the record's path key, which stays the same when other records are deleted.</summary>
        public int RecordId { get; }

        /// <summary>The column the value belongs to; match it to ListColumns by Index.</summary>
        public FmpColumn Column { get; }

        /// <summary>The 1-based repetition; 1 for a non-repeating field.</summary>
        public int Repetition { get; }

        /// <summary>The value, typed by the column's type in the file's locale and number mode.</summary>
        public FmpValue Value { get; }
    }
}
