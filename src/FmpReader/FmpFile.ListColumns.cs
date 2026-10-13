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

        // Collects column names and field metadata from the [128+t][3][5][c] nodes of the target table t; Done once path[0] passes 128+t.
        internal static ChunkStatus HandleChunkListColumnsV7(ChunkContext chunk, ListColumnsContext ctx)
        {
            // Equals C's unsigned path_value(path[0]) compared with target_table_index + 128.
            long tableNode = chunk.PathValue(0);
            long targetNode = ctx.TargetTableIndex + 128L;
            if (tableNode > targetNode)
                return ChunkStatus.Done;
            if (tableNode < targetNode)
                return ChunkStatus.Next;

            int namedCount = 0;
            HandleColumnMetadata(chunk, ctx.File, ctx.Array, ref namedCount);
            return ChunkStatus.Next;
        }

        // Lists the table's columns in index order; on a walk error returns the partial list and sets error.
        public IReadOnlyList<FmpColumn> ListColumns(FmpTable table, out FmpError error)
        {
            if (table == null)
                throw new ArgumentNullException(nameof(table));
            var ctx = new ListColumnsContext(table.Index, this);
            long key = new LeafKey(128L + table.Index, 3).Value;
            var walk = Walk(key, key);
            foreach (var chunk in walk)
            {
                if (HandleChunkListColumnsV7(chunk, ctx) == ChunkStatus.Done)
                    walk.SkipLeaf();
            }
            FmpError retval = walk.Error;
            ctx.Array.RemoveAll(c => c.Index == 0);
            error = retval;
            return ctx.Array;
        }
    }
}
