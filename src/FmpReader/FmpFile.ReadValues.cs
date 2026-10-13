using System;
using System.Collections.Generic;

namespace FmpReader
{
    public sealed partial class FmpFile
    {
        // State shared by one ReadValues walk; buffer capacities are the arrays' lengths and NumColumns is the highest named column index.
        internal sealed class ReadValuesContext
        {
            public int CurrentRow;
            public int LastRow;
            public int LastColumn;
            public int LastRepetition;
            // A value is buffered but not yet delivered.
            public bool HaveValue;
            // Raw bytes of the repetition being assembled.
            public ByteBuffer Raw;
            // UTF-8 text of the repetition being delivered.
            public ByteBuffer Utf8;
            public readonly int TargetTableIndex;
            public readonly FmpFile File;
            // The file's locale and number mode, which type every delivered value.
            public readonly FmpLocale Locale;
            public readonly FmpNumberParsing NumberParsing;
            // Indexed by column index - 1.
            public readonly List<FmpColumn> Columns = new List<FmpColumn>();
            // The highest named column index, the column count DecodeColumnKey compares keys against.
            public int NumColumns;
            public readonly FmpValueHandler HandleValue;

            public ReadValuesContext(int targetTableIndex, FmpFile file, FmpValueHandler handleValue)
            {
                TargetTableIndex = targetTableIndex;
                File = file;
                Locale = file.Locale;
                NumberParsing = file.NumberParsing;
                HandleValue = handleValue;
            }
        }

        private static bool PathIsTableData(ChunkContext chunk) => chunk.IsUnderTable(2, 5);

        private static bool PathIsColumnData(ChunkContext chunk) => chunk.IsUnderTable(3, 5);

        private static int PathRow(ChunkContext chunk) => unchecked((int)chunk.PathValue(2));

        // Decodes a value key: a column index is repetition 1; a 2-byte key past the column count packs (column, repetition); column 0 means none.
        internal static void DecodeColumnKey(long key, int keyLen, int numColumns, out int column, out int repetition)
        {
            column = 0;
            repetition = 1;
            if (key >= 1 && key <= numColumns)
            {
                column = (int)key;
            }
            else if (keyLen == 2 && key >= 0x80)
            {
                long candidate = (key - 0x80) >> 8;
                long rep = (key - 0x80) & 0xFF;
                if (candidate >= 1 && candidate <= numColumns && rep >= 1)
                {
                    column = (int)candidate;
                    repetition = (int)rep;
                }
            }
        }

        // True when a [table][5][row][column] chunk is a long value: the row advances in step with the column.
        internal static bool PathIsLongString(ChunkContext chunk, ReadValuesContext ctx, int columnIndex)
        {
            int row = PathRow(chunk);
            if (ctx.LastColumn == 0 || columnIndex < ctx.LastColumn)
                return row > ctx.LastRow;
            return row == ctx.LastRow;
        }

        // Decodes the buffered repetition in the file's text mode, types it and delivers it.
        internal static ChunkStatus FlushValue(ReadValuesContext ctx)
        {
            if (!ctx.HaveValue)
                return ChunkStatus.Next;
            var column = ctx.Columns[ctx.LastColumn - 1];
            long utf8Len = 4L * ctx.Raw.Length + 1;
            byte[] utf8 = ctx.Utf8.EnsureCapacity(utf8Len);
            ctx.Utf8.Length = Convert(ctx.File.XorMask, utf8, 0, (int)utf8Len, ctx.Raw.AsSlice(), ctx.File.FmptoolsCompatibleText);
            ctx.Raw.Clear();
            ctx.HaveValue = false;
            // PERF(port): hand the consumer the UTF-8 bytes instead of allocating a string per value.
            string text = ctx.Utf8.ToString();
            var value = FmpValueParser.Parse(column.Type, text, ctx.Locale, ctx.NumberParsing);
            if (ctx.HandleValue(ctx.CurrentRow, ctx.LastRow, column, ctx.LastRepetition, value) == FmpHandlerStatus.Abort)
                return ChunkStatus.Abort;
            return ChunkStatus.Next;
        }

        // Buffers a value chunk, first delivering the buffered repetition unless this chunk continues it as a long-value segment.
        internal static ChunkStatus ProcessValue(ChunkContext chunk, ReadValuesContext ctx)
        {
            bool longString = false;
            int columnIndex = 0;
            int repetition = 1;
            if (PathIsColumnData(chunk))
            {
                int keyLevel = chunk.PathLevel - 1;
                DecodeColumnKey(chunk.PathValue(keyLevel), chunk.PathLength(keyLevel), ctx.NumColumns, out columnIndex, out repetition);
                if (columnIndex == 0 || !PathIsLongString(chunk, ctx, columnIndex))
                    return ChunkStatus.Next;
                // BUG(port) B7: a rich-text formatting chunk (key 0) of a long value is skipped.
                if (chunk.Chunk.Type == ChunkType.FieldRefSimple && chunk.Chunk.RefSimple == 0)
                    return ChunkStatus.Next;
                longString = true;
            }
            else if (PathIsTableData(chunk))
            {
                if (chunk.Chunk.Type == ChunkType.FieldRefSimple)
                {
                    // BUG(port) B7: a value with key 252 is skipped as special metadata.
                    if (chunk.Chunk.RefSimple == 252)
                        return ChunkStatus.Next;
                    DecodeColumnKey(chunk.Chunk.RefSimple, chunk.Chunk.KeyLength, ctx.NumColumns, out columnIndex, out repetition);
                }
                else if (chunk.Chunk.Type == ChunkType.DataSegment)
                {
                    DecodeColumnKey(chunk.Chunk.SegmentIndex, chunk.Chunk.KeyLength, ctx.NumColumns, out columnIndex, out repetition);
                }
            }
            if (columnIndex == 0)
                return ChunkStatus.Next;

            var column = ctx.Columns[columnIndex - 1];

            // BUG(port) B7: a value whose column has no name is dropped.
            if (column.Index == 0)
                return ChunkStatus.Next;

            int row = PathRow(chunk);
            // A different field, another repetition or a second complete value delivers the buffered repetition; a long-value segment extends it.
            if (ctx.HaveValue && (columnIndex != ctx.LastColumn || row != ctx.LastRow || repetition != ctx.LastRepetition || !longString))
            {
                if (FlushValue(ctx) == ChunkStatus.Abort)
                    return ChunkStatus.Abort;
            }
            if (row != ctx.LastRow || columnIndex < ctx.LastColumn)
                ctx.CurrentRow++;
            ctx.HaveValue = true;
            ctx.Raw.Append(chunk.Chunk.Data);
            ctx.LastRow = row;
            ctx.LastColumn = columnIndex;
            ctx.LastRepetition = repetition;
            return ChunkStatus.Next;
        }

        // Collects the target table's column metadata and buffers its values; Done once path[0] passes 128+t.
        internal static ChunkStatus HandleChunkReadValuesV7(ChunkContext chunk, ReadValuesContext ctx)
        {
            // Equals C's unsigned path_value(path[0]) compared with target_table_index + 128.
            long tableNode = chunk.PathValue(0);
            long targetNode = ctx.TargetTableIndex + 128L;
            if (tableNode > targetNode)
                return ChunkStatus.Done;
            if (tableNode < targetNode)
                return ChunkStatus.Next;
            if (chunk.Chunk.Type != ChunkType.FieldRefSimple && chunk.Chunk.Type != ChunkType.DataSegment)
                return ChunkStatus.Next;

            if (HandleColumnMetadata(chunk, ctx.File, ctx.Columns, ref ctx.NumColumns))
                return ChunkStatus.Next;
            // Other column metadata.
            if (chunk.IsUnderTable(3, 3, 5) || chunk.IsUnderTable(4, 3, 5))
                return ChunkStatus.Next;

            return ProcessValue(chunk, ctx);
        }

        // Delivers every stored repetition of the table to handler in file order; returns the walk's code and never throws for a walk error.
        public FmpError ReadValues(FmpTable table, FmpValueHandler handler)
        {
            if (table == null)
                throw new ArgumentNullException(nameof(table));
            if (handler == null)
                throw new ArgumentNullException(nameof(handler));
            return ReadValues(new ReadValuesContext(table.Index, this, handler));
        }

        // Runs the values walk over ctx and flushes the last value unless the handler aborted; returns the walk's code.
        internal FmpError ReadValues(ReadValuesContext ctx)
        {
            var walk = Walk(new LeafKey(128L + ctx.TargetTableIndex, 3).Value, new LeafKey(128L + ctx.TargetTableIndex, 5).Value);
            bool aborted = false;
            foreach (var chunk in walk)
            {
                ChunkStatus status = HandleChunkReadValuesV7(chunk, ctx);
                if (status == ChunkStatus.Done)
                    walk.SkipLeaf();
                else if (status == ChunkStatus.Abort)
                {
                    aborted = true;
                    break;
                }
            }
            // An abort over a failed block's partial chunks leaves the parse code.
            FmpError retval = aborted && walk.Error == FmpError.Ok ? FmpError.UserAborted : walk.Error;
            if (retval != FmpError.UserAborted)
                FlushValue(ctx);
            return retval;
        }
    }
}
