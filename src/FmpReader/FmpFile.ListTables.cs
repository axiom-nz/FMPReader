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
        internal static ChunkStatus HandleChunkListTablesV7(ChunkContext chunk, ListTablesContext ctx)
        {
            if (chunk.PathValue(0) > 3)
                return ChunkStatus.Done;

            if (chunk.PathLevel >= 4 &&
                chunk.PathIs(0, 3) && chunk.PathIs(1, 16) &&
                chunk.PathIs(2, 5) && chunk.PathValue(3) >= 128 &&
                chunk.TryGetTextPart(4, 16, out bool first))
            {
                long tableIndex = chunk.PathValue(3) - 128;
                if (tableIndex == 0 || tableIndex > MaxIndex)
                    return ChunkStatus.Next;
                int index = (int)tableIndex;
                while (ctx.Array.Count < index)
                    ctx.Array.Add(new FmpTable());
                var currentTable = ctx.Array[index - 1];
                currentTable.Utf8Name.AppendName(chunk.Chunk.Data, ctx.File.XorMask, ctx.File.FmptoolsCompatibleText, first);
                currentTable.Index = index;
            }
            return ChunkStatus.Next;
        }

        // Lists the tables in index order; throws FmpException when the walk returns an error.
        public IReadOnlyList<FmpTable> ListTables()
        {
            var ctx = new ListTablesContext(this);
            long key = new LeafKey(3, 16).Value;
            var walk = Walk(key, key);
            foreach (var chunk in walk)
            {
                if (HandleChunkListTablesV7(chunk, ctx) == ChunkStatus.Done)
                    walk.SkipLeaf();
            }
            FmpError retval = walk.Error;
            ctx.Array.RemoveAll(t => t.Index == 0);
            if (retval != FmpError.Ok)
                throw new FmpException(retval);
            return ctx.Array;
        }
    }
}
