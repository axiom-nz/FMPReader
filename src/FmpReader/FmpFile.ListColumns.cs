using System;
using System.Collections.Generic;

namespace FmpReader
{
    public sealed partial class FmpFile
    {
        // Lists the table's columns in index order from its [128+t][3][5][c] field nodes; on a walk error returns the partial list and sets error.
        public IReadOnlyList<FmpColumn> ListColumns(FmpTable table, out FmpError error)
        {
            if (table == null)
                throw new ArgumentNullException(nameof(table));
            var columns = new ColumnSet(this);
            long tableNode = TableNodeBase + (long)table.Index;
            long key = new LeafKey(tableNode, FieldCatalogNode).Value;
            var walk = Walk(key, key);
            foreach (var context in walk)
            {
                // A node past the table's ends the leaf; one before it is skipped.
                long node = context.PathValue(0);
                if (node > tableNode)
                {
                    walk.SkipLeaf();
                    continue;
                }
                if (node == tableNode)
                    columns.Apply(context);
            }
            error = walk.Error;
            columns.Items.RemoveAll(c => c.Index == 0);
            return columns.Items;
        }
    }
}
