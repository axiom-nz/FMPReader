using System;
using System.Collections.Generic;

namespace FmpReader
{
    public sealed partial class FmpFile
    {
        /// <summary>Lists every stored global value of the table in file order, typed by its column; throws FmpException when the walk returns an error. A block's parse error is reported once per FmpFile: a later walk over the same block returns what parsed, with Ok.</summary>
        public IReadOnlyList<FmpGlobalValue> ReadGlobals(FmpTable table)
        {
            FmpError error = TryReadGlobals(table, out var globals);
            if (error != FmpError.Ok)
                throw new FmpException(error);
            return globals;
        }

        /// <summary>Lists every stored global value of the table in file order, typed by its column; returns the walk's code, and on a walk error globals holds the values read so far.</summary>
        public FmpError TryReadGlobals(FmpTable table, out IReadOnlyList<FmpGlobalValue> globals)
        {
            if (table == null)
                throw new ArgumentNullException(nameof(table));
            var list = new List<FmpGlobalValue>();
            var assembler = new ValueAssembler(table.Index, this, cell =>
            {
                list.Add(new FmpGlobalValue(cell.Column, cell.Repetition, cell.Value));
                return true;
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
            FmpError error = walk.Error;
            assembler.Flush();
            globals = list;
            return error;
        }
    }
}
