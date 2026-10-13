using System;
using System.Collections.Generic;

namespace FmpReader
{
    public sealed partial class FmpFile
    {
        /// <summary>Delivers every stored repetition of the table to handler in file order; returns the walk's code, UserAborted when the handler returned false (the parse code when that was inside a block that failed to parse), and never throws for a walk error.</summary>
        public FmpError ReadValues(FmpTable table, FmpValueHandler handler)
        {
            if (table == null)
                throw new ArgumentNullException(nameof(table));
            if (handler == null)
                throw new ArgumentNullException(nameof(handler));
            return ReadValues(new ValueAssembler(table.Index, this, handler));
        }

        // Walks [128+t][3] to [128+t][5], collecting the column metadata and assembling the values, and flushes the last value unless the handler aborted; returns the walk's code.
        internal FmpError ReadValues(ValueAssembler assembler)
        {
            long tableNode = TableNodeBase + (long)assembler.TargetTableIndex;
            var walk = Walk(new LeafKey(tableNode, FieldCatalogNode).Value, new LeafKey(tableNode, ValueAssembler.RecordsNode).Value);
            bool aborted = false;
            foreach (var context in ValueChunks(walk, assembler, tableNode))
            {
                if (!assembler.AddValue(context))
                {
                    aborted = true;
                    break;
                }
            }
            // An abort over a failed block's partial chunks leaves the parse code.
            FmpError retval = aborted && walk.Error == FmpError.Ok ? FmpError.UserAborted : walk.Error;
            if (retval != FmpError.UserAborted)
                assembler.Flush();
            return retval;
        }

        // Yields the walk's value chunks for the table after applying its column metadata to the assembler; read each context before the next MoveNext.
        private static IEnumerable<ChunkContext> ValueChunks(Walk walk, ValueAssembler assembler, long tableNode)
        {
            foreach (var context in walk)
            {
                // path[0], unsigned, against the table's node: a node past it ends the leaf, one before it is skipped.
                long node = context.PathValue(0);
                if (node > tableNode)
                {
                    walk.SkipLeaf();
                    continue;
                }
                if (node < tableNode)
                    continue;
                if (context.Chunk.Type != ChunkType.FieldRefSimple && context.Chunk.Type != ChunkType.DataSegment)
                    continue;
                if (assembler.Columns.Apply(context))
                    continue;
                // Other column metadata.
                if (context.IsUnderTable(3, FieldCatalogNode, FieldListNode) || context.IsUnderTable(4, FieldCatalogNode, FieldListNode))
                    continue;
                yield return context;
            }
        }
    }
}
