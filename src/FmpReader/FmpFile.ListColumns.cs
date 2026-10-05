// Port of fmptools src/list_columns.c at 2738719.
using System;
using System.Collections.Generic;

namespace FmpReader
{
    public sealed partial class FmpFile
    {
        // State shared by one ListColumns walk; Array is indexed by column index - 1.
        internal sealed class ListColumnsContext
        {
            public readonly int TargetTableIndex;
            public readonly FmpFile File;
            public readonly List<FmpColumn> Array = new List<FmpColumn>();

            public ListColumnsContext(int targetTableIndex, FmpFile file)
            {
                TargetTableIndex = targetTableIndex;
                File = file;
            }
        }

        // Returns the column at 1-based columnIndex, padding the array with unnamed columns up to it.
        internal static FmpColumn ColumnAt(int columnIndex, ListColumnsContext ctx)
        {
            Internal.EnsureCount(ctx.Array, columnIndex, () => new FmpColumn());
            return ctx.Array[columnIndex - 1];
        }

        // Collects column names from the [128+t][3][5][c] nodes of the target table t; Done once path[0] passes 128+t.
        internal static ChunkStatus HandleChunkListColumnsV7(Chunk chunk, ListColumnsContext ctx)
        {
            // Equals C's unsigned path_value(path[0]) compared with target_table_index + 128.
            long tableNode = PathValue(Internal.PathAt(chunk, 0));
            long targetNode = ctx.TargetTableIndex + 128L;
            if (tableNode > targetNode)
                return ChunkStatus.Done;
            if (tableNode < targetNode)
                return ChunkStatus.Next;

            if (chunk.PathLevel >= 4 &&
                PathIs(Internal.PathAt(chunk, 1), 3) && PathIs(Internal.PathAt(chunk, 2), 5) &&
                NameChunk(chunk, 4, out bool first))
            {
                long columnIndex = PathValue(Internal.PathAt(chunk, 3));
                if (columnIndex == 0 || columnIndex > Internal.FmpMaxIndex)
                    return ChunkStatus.Next;
                int index = (int)columnIndex;
                var currentColumn = ColumnAt(index, ctx);
                ctx.File.AppendName(chunk, first, currentColumn.Utf8Name);
                currentColumn.Index = index;
            }
            return ChunkStatus.Next;
        }

        // Lists the table's columns in index order; on a walk error returns the partial list and sets error.
        public IReadOnlyList<FmpColumn> ListColumns(FmpTable table, out FmpError error)
        {
            if (table == null)
                throw new ArgumentNullException(nameof(table));
            var ctx = new ListColumnsContext(table.Index, this);
            FmpError retval = ProcessBlocks(null, chunk => HandleChunkListColumnsV7(chunk, ctx));
            ctx.Array.RemoveAll(c => c.Index == 0);
            error = retval;
            return ctx.Array;
        }
    }
}

// PORT STATUS: confidence=high todos=0
