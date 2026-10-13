using System;
using System.Collections.Generic;

namespace FmpReader
{
    public sealed partial class FmpFile
    {
        /// <summary>Lists the table's columns in index order; throws FmpException when the walk returns an error. A block's parse error is reported once per FmpFile: a later walk over the same block returns what parsed, with Ok.</summary>
        public IReadOnlyList<FmpColumn> ListColumns(FmpTable table)
        {
            FmpError error = TryListColumns(table, out var columns);
            if (error != FmpError.Ok)
                throw new FmpException(error);
            return columns;
        }

        /// <summary>Lists the table's columns in index order from its [128+t][3][5][c] field nodes; returns the walk's code, and on a walk error columns holds the columns read so far.</summary>
        public FmpError TryListColumns(FmpTable table, out IReadOnlyList<FmpColumn> columns)
        {
            if (table == null)
                throw new ArgumentNullException(nameof(table));
            var set = new ColumnSet(this);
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
                    set.Apply(context);
            }
            FmpError error = walk.Error;
            set.Items.RemoveAll(c => c.Index == 0);
            columns = set.Items;
            return error;
        }
    }
}
