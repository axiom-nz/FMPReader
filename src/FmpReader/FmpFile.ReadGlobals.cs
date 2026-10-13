using System;
using System.Collections.Generic;

namespace FmpReader
{
    public sealed partial class FmpFile
    {
        /// <summary>Lists every stored global value of the table in file order, typed by its column; on a walk error returns the partial list and sets error.</summary>
        public IReadOnlyList<FmpGlobalValue> ReadGlobals(FmpTable table, out FmpError error)
        {
            if (table == null)
                throw new ArgumentNullException(nameof(table));
            var globals = new List<FmpGlobalValue>();
            var assembler = new ValueAssembler(table.Index, this, (row, recordId, column, repetition, value) =>
            {
                globals.Add(new FmpGlobalValue(column, repetition, value));
                return FmpHandlerStatus.Ok;
            });
            long tableNode = TableNodeBase + (long)table.Index;
            var walk = Walk(new LeafKey(tableNode, FieldCatalogNode).Value, long.MaxValue);
            foreach (var context in walk)
            {
                // TODO(port): the walk ends with Abort, not Done, once the path passes [128+t][8], so no later block is parsed; DESIGN gives the values walk's Done test (A92).
                // A node past the table's ends the walk; one before it is skipped.
                long node = context.PathValue(0);
                if (node > tableNode)
                    break;
                if (node < tableNode)
                    continue;
                // Nodes after [128+t][8], such as the blob store, hold no globals.
                if (context.PathLevel >= 2 && context.PathValue(1) > ValueAssembler.GlobalsNode)
                    break;
                if (context.Chunk.Type != ChunkType.FieldRefSimple && context.Chunk.Type != ChunkType.DataSegment)
                    continue;
                if (assembler.Columns.Apply(context))
                    continue;
                assembler.AddGlobal(context);
            }
            // Leaving the loop past the global store keeps the walk's code.
            error = walk.Error;
            assembler.Flush();
            return globals;
        }
    }
}
