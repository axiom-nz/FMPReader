using System.Collections.Generic;

namespace FmpReader
{
    public sealed partial class FmpFile
    {
        // path[0..2] of the table catalog [3][16][5]; each table t is a node 128+t below it.
        private const int SchemaNode = 3;
        private const int TableCatalogNode = 16;
        private const int TableListNode = 5;

        // The path value of table 0's node; table and per-table nodes are 128 + the table index.
        private const int TableNodeBase = 128;

        // The path level of a table node [3][16][5][128+t].
        private const int TableNodeLevel = 4;

        // Lists the tables in index order from the names under [3][16][5][128+t]; throws FmpException when the walk returns an error.
        public IReadOnlyList<FmpTable> ListTables()
        {
            var tables = new List<FmpTable>();
            long key = new LeafKey(SchemaNode, TableCatalogNode).Value;
            var walk = Walk(key, key);
            foreach (var context in walk)
            {
                if (context.PathValue(0) > SchemaNode)
                {
                    walk.SkipLeaf();
                    continue;
                }
                if (context.PathLevel < TableNodeLevel ||
                    !context.PathIs(0, SchemaNode) || !context.PathIs(1, TableCatalogNode) ||
                    !context.PathIs(2, TableListNode) || context.PathValue(3) < TableNodeBase ||
                    !context.TryGetTextPart(TableNodeLevel, NameKey, out bool first))
                    continue;

                long tableIndex = context.PathValue(3) - TableNodeBase;
                if (tableIndex == 0 || tableIndex > MaxIndex)
                    continue;
                int index = (int)tableIndex;
                while (tables.Count < index)
                    tables.Add(new FmpTable());
                var table = tables[index - 1];
                table.AppendName(context.Chunk.Data, XorMask, FmptoolsCompatibleText, first);
                table.Index = index;
            }
            var error = walk.Error;
            tables.RemoveAll(t => t.Index == 0);
            if (error != FmpError.Ok)
                throw new FmpException(error);
            return tables;
        }
    }
}
