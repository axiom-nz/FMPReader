// Port of fmptools src/list_tables.c at 2738719.
using System.Collections.Generic;

namespace FmpReader
{
    public sealed partial class FmpFile
    {
        // State shared by one ListTables walk; Array is indexed by table index - 1.
        internal sealed class ListTablesContext
        {
            public readonly FmpFile File;
            public readonly List<FmpTable> Array = new List<FmpTable>();

            public ListTablesContext(FmpFile file)
            {
                File = file;
            }
        }

        // Collects table names from the [3][16][5][128+n] metadata nodes; Done once path[0] passes 3.
        internal static ChunkStatus HandleChunkListTablesV7(Chunk chunk, ListTablesContext ctx)
        {
            if (PathValue(Internal.PathAt(chunk, 0)) > 3)
                return ChunkStatus.Done;

            if (chunk.PathLevel >= 4 &&
                PathIs(Internal.PathAt(chunk, 0), 3) && PathIs(Internal.PathAt(chunk, 1), 16) &&
                PathIs(Internal.PathAt(chunk, 2), 5) && PathValue(Internal.PathAt(chunk, 3)) >= 128 &&
                NameChunk(chunk, 4, 16, out bool first))
            {
                long tableIndex = PathValue(Internal.PathAt(chunk, 3)) - 128;
                if (tableIndex == 0 || tableIndex > Internal.FmpMaxIndex)
                    return ChunkStatus.Next;
                int index = (int)tableIndex;
                Internal.EnsureCount(ctx.Array, index, () => new FmpTable());
                var currentTable = ctx.Array[index - 1];
                ctx.File.AppendName(chunk, first, ref currentTable.Utf8Name, ref currentTable.Utf8NameUsed);
                currentTable.Index = index;
            }
            return ChunkStatus.Next;
        }

        // Lists the tables in index order; throws FmpException when the walk returns an error.
        public IReadOnlyList<FmpTable> ListTables()
        {
            var ctx = new ListTablesContext(this);
            FmpError retval = ProcessBlocks(null, chunk => HandleChunkListTablesV7(chunk, ctx), LeafKey(3, 16), LeafKey(3, 16));
            ctx.Array.RemoveAll(t => t.Index == 0);
            if (retval != FmpError.Ok)
                throw new FmpException(retval);
            return ctx.Array;
        }
    }
}

// PORT STATUS: confidence=high todos=0
