// FmpReader phase 2; no fmptools counterpart.
using System;
using System.Collections.Generic;

namespace FmpReader
{
    public sealed partial class FmpFile
    {
        // The node under a table that holds its global field values.
        private const int GlobalsNode = 8;

        // True for a chunk directly under [128+t][8], where a value's key is its column.
        private static bool PathIsGlobalData(Chunk chunk) => TablePathMatchStart1(chunk, 1, GlobalsNode);

        // True for a chunk under [128+t][8][c], a segment of a long global value whose path key is its column.
        private static bool PathIsGlobalLongValue(Chunk chunk) => TablePathMatchStart1(chunk, 2, GlobalsNode);

        // Buffers a global value chunk of an IsGlobal column, first delivering the buffered repetition unless this chunk continues it as a long-value segment.
        internal static ChunkStatus ProcessGlobal(Chunk chunk, ReadValuesContext ctx)
        {
            bool longValue = false;
            int columnIndex = 0;
            int repetition = 1;
            if (PathIsGlobalLongValue(chunk))
            {
                var columnPath = Internal.PathAt(chunk, chunk.PathLevel - 1) ?? default;
                DecodeColumnKey(PathValue(columnPath), columnPath.Length, ctx.NumColumns, out columnIndex, out repetition);
                // TODO(port): key 0 of a long global value, its length header, is skipped as record long values skip it (B7); DESIGN is silent (A87).
                if (chunk.Type == ChunkType.FieldRefSimple && chunk.RefSimple == 0)
                    return ChunkStatus.Next;
                longValue = true;
            }
            else if (PathIsGlobalData(chunk))
            {
                if (chunk.Type == ChunkType.FieldRefSimple)
                    DecodeColumnKey(chunk.RefSimple, KeyLenForChunk(chunk), ctx.NumColumns, out columnIndex, out repetition);
                else if (chunk.Type == ChunkType.DataSegment)
                    DecodeColumnKey(chunk.SegmentIndex, KeyLenForChunk(chunk), ctx.NumColumns, out columnIndex, out repetition);
            }
            if (columnIndex == 0)
                return ChunkStatus.Next;

            // A value of a nameless column, or of a column that is not global, is ignored.
            var column = ctx.Columns[columnIndex - 1];
            if (column.Index == 0 || !column.IsGlobal)
                return ChunkStatus.Next;

            // A different field, another repetition or a second complete value delivers the buffered repetition; a long-value segment extends it.
            if (ctx.HaveValue && (columnIndex != ctx.LastColumn || repetition != ctx.LastRepetition || !longValue))
                FlushValue(ctx);
            ctx.HaveValue = true;
            AppendBytes(ref ctx.RawBuf, ref ctx.RawUsed, chunk.Data);
            ctx.LastColumn = columnIndex;
            ctx.LastRepetition = repetition;
            return ChunkStatus.Next;
        }

        // TODO(port): the walk ends with Abort, not Done, once the path passes [128+t][8], so no later block is parsed; DESIGN gives the values walk's Done test (A92).
        // Collects the target table's column metadata and buffers its global values; Abort once the path passes [128+t][8].
        internal static ChunkStatus HandleChunkReadGlobalsV7(Chunk chunk, ReadValuesContext ctx)
        {
            // Compares path[0], unsigned, with 128 + t.
            long tableNode = PathValue(Internal.PathAt(chunk, 0));
            long targetNode = ctx.TargetTableIndex + 128L;
            if (tableNode > targetNode)
                return ChunkStatus.Abort;
            if (tableNode < targetNode)
                return ChunkStatus.Next;
            // Nodes after [128+t][8], such as the blob store, hold no globals.
            if (chunk.PathLevel >= 2 && PathValue(Internal.PathAt(chunk, 1)) > GlobalsNode)
                return ChunkStatus.Abort;
            if (chunk.Type != ChunkType.FieldRefSimple && chunk.Type != ChunkType.DataSegment)
                return ChunkStatus.Next;

            if (HandleColumnMetadata(chunk, ctx.File, ctx.Columns, ref ctx.NumColumns))
                return ChunkStatus.Next;

            return ProcessGlobal(chunk, ctx);
        }

        /// <summary>Lists every stored global value of the table in file order, typed by its column; on a walk error returns the partial list and sets error.</summary>
        public IReadOnlyList<FmpGlobalValue> ReadGlobals(FmpTable table, out FmpError error)
        {
            if (table == null)
                throw new ArgumentNullException(nameof(table));
            var globals = new List<FmpGlobalValue>();
            var ctx = new ReadValuesContext(table.Index, this, (row, recordId, column, repetition, value) =>
            {
                globals.Add(new FmpGlobalValue(column, repetition, value));
                return FmpHandlerStatus.Ok;
            });
            FmpError retval = ProcessBlocks(null, chunk => HandleChunkReadGlobalsV7(chunk, ctx), LeafKey(128L + table.Index, 3), long.MaxValue);
            // UserAborted is the walk's normal end past the global store.
            error = retval == FmpError.UserAborted ? FmpError.Ok : retval;
            FlushValue(ctx);
            return globals;
        }
    }
}

// PORT STATUS: confidence=high todos=2
