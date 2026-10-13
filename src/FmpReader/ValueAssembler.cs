namespace FmpReader
{
    // Assembles one walk's value chunks into repetitions and delivers each, typed, to the handler.
    internal sealed class ValueAssembler
    {
        // The node under a table that holds its records, [128+t][5][r].
        internal const int RecordsNode = 5;

        // The node under a table that holds its global field values, [128+t][8].
        internal const int GlobalsNode = 8;

        // The value key a record walk skips as special metadata.
        private const int SpecialKey = 252;

        // The first 2-byte key that packs (column, repetition).
        private const int PackedKeyBase = 0x80;

        private readonly byte _xorMask;
        private readonly bool _compat;
        private readonly FmpValueHandler _handler;

        // Raw bytes of the repetition being assembled.
        public ByteBuffer Raw;

        // UTF-8 text of the repetition being delivered.
        public ByteBuffer Utf8;

        public ValueAssembler(int targetTableIndex, FmpFile file, FmpValueHandler handler)
        {
            TargetTableIndex = targetTableIndex;
            Columns = new FmpFile.ColumnSet(file);
            Locale = file.Locale;
            NumberParsing = file.NumberParsing;
            _xorMask = file.XorMask;
            _compat = file.FmptoolsCompatibleText;
            _handler = handler;
        }

        public int TargetTableIndex { get; }

        // The table's columns, whose highest named index bounds every value key.
        public FmpFile.ColumnSet Columns { get; }

        // The file's locale and number mode, which type every delivered value.
        public FmpLocale Locale { get; }

        public FmpNumberParsing NumberParsing { get; }

        // Counts records in file order: advances when the record key changes or the column index falls.
        public int CurrentRow { get; set; }

        // The record key of the buffered repetition.
        public int LastRow { get; set; }

        public int LastColumn { get; set; }

        public int LastRepetition { get; set; }

        // A value is buffered but not yet delivered.
        public bool HaveValue { get; set; }

        // Decodes a value key: a column index is repetition 1; a 2-byte key past the column count packs (column, repetition); null when it names no column.
        internal static (int Column, int Repetition)? DecodeColumnKey(long key, int keyLength, int columnCount)
        {
            if (key >= 1 && key <= columnCount)
                return ((int)key, 1);
            if (keyLength == 2 && key >= PackedKeyBase)
            {
                long column = (key - PackedKeyBase) >> 8;
                long repetition = (key - PackedKeyBase) & 0xFF;
                if (column >= 1 && column <= columnCount && repetition >= 1)
                    return ((int)column, (int)repetition);
            }
            return null;
        }

        // Buffers a [128+t][5] value chunk; false when delivering the buffered repetition made the handler abort.
        public bool AddValue(ChunkContext context) => Add(context, global: false);

        // Buffers a [128+t][8] value chunk of an IsGlobal column.
        public void AddGlobal(ChunkContext context) => Add(context, global: true);

        // Decodes the buffered repetition in the file's text mode, types it and delivers it; false when the handler aborts.
        public bool Flush()
        {
            if (!HaveValue)
                return true;
            var column = Columns.Items[LastColumn - 1];
            Utf8.Decode(Raw.AsSlice(), _xorMask, _compat, 4L * Raw.Length + 1);
            Raw.Clear();
            HaveValue = false;
            // PERF(port): hand the consumer the UTF-8 bytes instead of allocating a string per value.
            string text = Utf8.ToString();
            var value = FmpValueParser.Parse(column.Type, text, Locale, NumberParsing);
            return _handler(CurrentRow, LastRow, column, LastRepetition, value) != FmpHandlerStatus.Abort;
        }

        // True when a [128+t][5][r][c] chunk is a long value: the record key advances in step with the column.
        internal bool IsLongValue(ChunkContext context, int column)
        {
            int row = RecordKey(context);
            if (LastColumn == 0 || column < LastColumn)
                return row > LastRow;
            return row == LastRow;
        }

        private static int RecordKey(ChunkContext context) => unchecked((int)context.PathValue(2));

        // Buffers a value chunk, first delivering the buffered repetition unless this chunk continues it as a long-value segment.
        private bool Add(ChunkContext context, bool global)
        {
            var chunk = context.Chunk;
            int node = global ? GlobalsNode : RecordsNode;
            // A complete value sits under [128+t][5][r] or [128+t][8]; a long-value segment one level below is keyed by its path.
            int valueDepth = global ? 1 : 2;
            bool longValue = false;
            (int Column, int Repetition)? key = null;
            if (context.IsUnderTable(valueDepth + 1, node))
            {
                int keyLevel = context.PathLevel - 1;
                key = DecodeColumnKey(context.PathValue(keyLevel), context.PathLength(keyLevel), Columns.NamedCount);
                if (global)
                {
                    // TODO(port): key 0 of a long global value, its length header, is skipped as record long values skip it (B7); DESIGN is silent (A87).
                    if (chunk is { Type: ChunkType.FieldRefSimple, RefSimple: 0 })
                        return true;
                }
                else
                {
                    if (key is not (var keyColumn, _) || !IsLongValue(context, keyColumn))
                        return true;
                    // BUG(port) B7: a rich-text formatting chunk (key 0) of a long value is skipped.
                    if (chunk is { Type: ChunkType.FieldRefSimple, RefSimple: 0 })
                        return true;
                }
                longValue = true;
            }
            else if (context.IsUnderTable(valueDepth, node))
            {
                if (chunk.Type == ChunkType.FieldRefSimple)
                {
                    // BUG(port) B7: a value with key 252 is skipped as special metadata.
                    if (!global && chunk.RefSimple == SpecialKey)
                        return true;
                    key = DecodeColumnKey(chunk.RefSimple, chunk.KeyLength, Columns.NamedCount);
                }
                else if (chunk.Type == ChunkType.DataSegment)
                {
                    key = DecodeColumnKey(chunk.SegmentIndex, chunk.KeyLength, Columns.NamedCount);
                }
            }
            if (key is not (var columnIndex, var repetition))
                return true;

            var column = Columns.Items[columnIndex - 1];
            if (global)
            {
                // A value of a nameless column, or of a column that is not global, is ignored.
                if (column.Index == 0 || !column.IsGlobal)
                    return true;
            }
            else
            {
                // BUG(port) B7: a value whose column has no name is dropped.
                if (column.Index == 0)
                    return true;
            }

            int? row = global ? null : RecordKey(context);
            // A different field, row or repetition, or a second complete value, delivers the buffered repetition; a long-value segment extends it.
            if (HaveValue && (columnIndex != LastColumn || (row is int changed && changed != LastRow) || repetition != LastRepetition || !longValue))
            {
                // A record walk stops when the handler aborts; a globals walk reads no handler status.
                if (!Flush() && !global)
                    return false;
            }
            if (row is int current && (current != LastRow || columnIndex < LastColumn))
                CurrentRow++;
            HaveValue = true;
            Raw.Append(chunk.Data);
            if (row is int buffered)
                LastRow = buffered;
            LastColumn = columnIndex;
            LastRepetition = repetition;
            return true;
        }
    }
}
