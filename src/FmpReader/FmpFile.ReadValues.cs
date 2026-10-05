// Port of fmptools src/read_values.c at 2738719.
using System;
using System.Collections.Generic;
using System.Text;

namespace FmpReader
{
    public sealed partial class FmpFile
    {
        // FileMaker joins the repetitions of a repeating field with the ASCII group separator.
        private const byte FmpRepetitionSeparator = 0x1D;

        private static readonly ByteSlice RepetitionSeparator = new ByteSlice(new[] { FmpRepetitionSeparator }, 0, 1);

        // State shared by one ReadValues walk; buffer capacities are the arrays' lengths and the column count is Columns.Count.
        internal sealed class ReadValuesContext
        {
            public int CurrentRow;
            public int LastRow;
            public int LastColumn;
            public int LastRepetition;
            // A value is buffered but not yet delivered.
            public bool HaveValue;
            // Raw bytes of the repetition being assembled.
            public byte[]? RawBuf;
            public int RawUsed;
            // UTF-8 text of the buffered value so far.
            public byte[]? Utf8Buf;
            public int Utf8Used;
            public readonly int TargetTableIndex;
            public readonly FmpFile File;
            // Indexed by column index - 1.
            public readonly List<FmpColumn> Columns = new List<FmpColumn>();
            public readonly FmpValueHandler HandleValue;

            public ReadValuesContext(int targetTableIndex, FmpFile file, FmpValueHandler handleValue)
            {
                TargetTableIndex = targetTableIndex;
                File = file;
                HandleValue = handleValue;
            }
        }

        private static bool PathIsTableData(Chunk chunk) => TablePathMatchStart1(chunk, 2, 5);

        private static bool PathIsColumnData(Chunk chunk) => TablePathMatchStart1(chunk, 3, 5);

        private static int PathRow(Chunk chunk) => unchecked((int)PathValue(Internal.PathAt(chunk, 2)));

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

        // Returns the byte length of the key a value chunk was encoded with.
        internal static int KeyLenForChunk(Chunk chunk)
        {
            if (chunk.Type == ChunkType.DataSegment)
                return chunk.Code == 0x0F ? 2 : 1;
            return chunk.Code >= 0x09 && chunk.Code <= 0x0E ? 2 : 1;
        }

        // True when a [table][5][row][column] chunk is a long value: the row advances in step with the column.
        internal static bool PathIsLongString(Chunk chunk, ReadValuesContext ctx, int columnIndex)
        {
            int row = PathRow(chunk);
            if (ctx.LastColumn == 0 || columnIndex < ctx.LastColumn)
                return row > ctx.LastRow;
            return row == ctx.LastRow;
        }

        // The largest byte[] .NET allocates; C's realloc of a bigger buffer fails, which is OutOfMemoryException here (DEV-009).
        private const long MaxArrayLength = 0x7FFFFFC7;

        // Returns C's doubled capacity 2 * need, capped at the array limit; past the limit the growth cannot succeed.
        private static int GrownLength(long need)
        {
            if (need > MaxArrayLength)
                throw new OutOfMemoryException();
            return (int)Math.Min(2 * need, MaxArrayLength);
        }

        // Appends bytes at buf[used], doubling the buffer to 2 * (used + len + 1) when it is short, and keeps a trailing NUL.
        internal static void AppendBytes(ref byte[]? buf, ref int used, ByteSlice bytes)
        {
            long need = used + (long)bytes.Length + 1;
            if (buf == null || buf.Length < need)
                Array.Resize(ref buf, GrownLength(need));
            bytes.CopyTo(buf, used);
            used += bytes.Length;
            buf[used] = 0;
        }

        // Decodes the raw bytes of the current repetition and appends them to the UTF-8 value.
        internal static void FinishRepetition(ReadValuesContext ctx)
        {
            long utf8Len = 4L * ctx.RawUsed + 1;
            long need = ctx.Utf8Used + utf8Len;
            if (ctx.Utf8Buf == null || ctx.Utf8Buf.Length < need)
                Array.Resize(ref ctx.Utf8Buf, GrownLength(need));
            // RawBuf is non-null: ProcessValue appends to it right after setting HaveValue, and every caller runs under HaveValue.
            Convert(ctx.File.XorMask, ctx.Utf8Buf, ctx.Utf8Used, (int)utf8Len, new ByteSlice(ctx.RawBuf!, 0, ctx.RawUsed));
            ctx.Utf8Used += Internal.Strlen(ctx.Utf8Buf, ctx.Utf8Used);
            ctx.RawUsed = 0;
        }

        // Appends count repetition separators to the UTF-8 value.
        internal static void AppendSeparators(ReadValuesContext ctx, int count)
        {
            for (int i = 0; i < count; i++)
                AppendBytes(ref ctx.Utf8Buf, ref ctx.Utf8Used, RepetitionSeparator);
        }

        // Delivers the buffered value to the handler; Abort when the handler aborts.
        internal static ChunkStatus FlushValue(ReadValuesContext ctx)
        {
            if (!ctx.HaveValue)
                return ChunkStatus.Next;
            FinishRepetition(ctx);
            ctx.HaveValue = false;
            // Utf8Buf is non-null: FinishRepetition allocates it. Scsu.Decode emits no 0x00, so Utf8Used is C's strlen.
            // PERF(port): hand the consumer the UTF-8 bytes instead of allocating a string per value.
            string value = Encoding.UTF8.GetString(ctx.Utf8Buf!, 0, ctx.Utf8Used);
            ctx.Utf8Used = 0;
            if (ctx.HandleValue(ctx.CurrentRow, ctx.Columns[ctx.LastColumn - 1], value) == FmpHandlerStatus.Abort)
                return ChunkStatus.Abort;
            return ChunkStatus.Next;
        }

        // Buffers a value chunk, delivering the previous value when this one starts a different field.
        internal static ChunkStatus ProcessValue(Chunk chunk, ReadValuesContext ctx)
        {
            bool longString = false;
            int columnIndex = 0;
            int repetition = 1;
            if (PathIsColumnData(chunk))
            {
                var columnPath = Internal.PathAt(chunk, chunk.PathLevel - 1) ?? default;
                DecodeColumnKey(PathValue(columnPath), columnPath.Length, ctx.Columns.Count, out columnIndex, out repetition);
                if (columnIndex == 0 || !PathIsLongString(chunk, ctx, columnIndex))
                    return ChunkStatus.Next;
                // BUG(port) B7: a rich-text formatting chunk (key 0) of a long value is skipped.
                if (chunk.Type == ChunkType.FieldRefSimple && chunk.RefSimple == 0)
                    return ChunkStatus.Next;
                longString = true;
            }
            else if (PathIsTableData(chunk))
            {
                if (chunk.Type == ChunkType.FieldRefSimple)
                {
                    // BUG(port) B7: a value with key 252 is skipped as special metadata.
                    if (chunk.RefSimple == 252)
                        return ChunkStatus.Next;
                    DecodeColumnKey(chunk.RefSimple, KeyLenForChunk(chunk), ctx.Columns.Count, out columnIndex, out repetition);
                }
                else if (chunk.Type == ChunkType.DataSegment)
                {
                    DecodeColumnKey(chunk.SegmentIndex, KeyLenForChunk(chunk), ctx.Columns.Count, out columnIndex, out repetition);
                }
            }
            if (columnIndex == 0)
                return ChunkStatus.Next;

            var column = ctx.Columns[columnIndex - 1];

            // BUG(port) B7: a value whose column has no name is dropped.
            if (column.Index == 0)
                return ChunkStatus.Next;

            int row = PathRow(chunk);
            if (ctx.HaveValue)
            {
                if (columnIndex != ctx.LastColumn || row != ctx.LastRow)
                {
                    // A different field: deliver what is buffered.
                    if (FlushValue(ctx) == ChunkStatus.Abort)
                        return ChunkStatus.Abort;
                }
                else if (repetition != ctx.LastRepetition)
                {
                    // The next repetition of the same field.
                    FinishRepetition(ctx);
                    AppendSeparators(ctx, repetition > ctx.LastRepetition ? repetition - ctx.LastRepetition : 1);
                }
                else if (!longString)
                {
                    // A second complete value for the same field: deliver the first on its own.
                    if (FlushValue(ctx) == ChunkStatus.Abort)
                        return ChunkStatus.Abort;
                }
            }
            if (row != ctx.LastRow || columnIndex < ctx.LastColumn)
                ctx.CurrentRow++;
            if (!ctx.HaveValue)
            {
                // Leaves empty slots for the repetitions before this one.
                AppendSeparators(ctx, repetition - 1);
                ctx.HaveValue = true;
            }
            AppendBytes(ref ctx.RawBuf, ref ctx.RawUsed, chunk.Data);
            ctx.LastRow = row;
            ctx.LastColumn = columnIndex;
            ctx.LastRepetition = repetition;
            return ChunkStatus.Next;
        }

        // Collects the target table's column names and buffers its values; Done once path[0] passes 128+t.
        internal static ChunkStatus HandleChunkReadValuesV7(Chunk chunk, ReadValuesContext ctx)
        {
            // Equals C's unsigned path_value(path[0]) compared with target_table_index + 128.
            long tableNode = PathValue(Internal.PathAt(chunk, 0));
            long targetNode = ctx.TargetTableIndex + 128L;
            if (tableNode > targetNode)
                return ChunkStatus.Done;
            if (tableNode < targetNode)
                return ChunkStatus.Next;
            if (chunk.Type != ChunkType.FieldRefSimple && chunk.Type != ChunkType.DataSegment)
                return ChunkStatus.Next;

            if (chunk.PathLevel >= 4 &&
                PathIs(Internal.PathAt(chunk, 1), 3) && PathIs(Internal.PathAt(chunk, 2), 5) &&
                NameChunk(chunk, 4, out bool first))
            {
                long columnIndex = PathValue(Internal.PathAt(chunk, 3));
                if (columnIndex == 0 || columnIndex > Internal.FmpMaxIndex)
                    return ChunkStatus.Next;
                int index = (int)columnIndex;
                Internal.EnsureCount(ctx.Columns, index, () => new FmpColumn());
                var currentColumn = ctx.Columns[index - 1];
                ctx.File.AppendName(chunk, first, currentColumn.Utf8Name);
                currentColumn.Index = index;
                return ChunkStatus.Next;
            }
            // Other column metadata.
            if (TablePathMatchStart2(chunk, 3, 3, 5) || TablePathMatchStart2(chunk, 4, 3, 5))
                return ChunkStatus.Next;

            return ProcessValue(chunk, ctx);
        }

        // Delivers every value of the table to handler in file order; returns the walk's code and never throws for a walk error.
        public FmpError ReadValues(FmpTable table, FmpValueHandler handler)
        {
            if (table == null)
                throw new ArgumentNullException(nameof(table));
            if (handler == null)
                throw new ArgumentNullException(nameof(handler));
            var ctx = new ReadValuesContext(table.Index, this, handler);
            FmpError retval = ProcessBlocks(null, chunk => HandleChunkReadValuesV7(chunk, ctx));
            if (retval != FmpError.UserAborted)
                FlushValue(ctx);
            return retval;
        }
    }
}

// PORT STATUS: confidence=high todos=0
