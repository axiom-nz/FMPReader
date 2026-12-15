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

        /// <summary>Delivers every cell of the table with its repetitions joined by U+001D exactly as the CLI's --text mode renders them — a leading empty segment per missing repetition before the first stored one, one per skipped repetition between stored ones — and returns the walk's code, UserAborted when the handler returned false; never throws for a walk error.</summary>
        public FmpError ReadJoinedValues(FmpTable table, FmpJoinedValueHandler handler)
        {
            if (table == null)
                throw new ArgumentNullException(nameof(table));
            if (handler == null)
                throw new ArgumentNullException(nameof(handler));
            var joiner = new RepetitionJoiner((row, column, text) => handler(row, column, text));
            FmpError error = ReadValues(new ValueAssembler(table.Index, this,
                cell => joiner.Add(cell.Row, cell.Column, cell.Repetition, cell.Value.Text)));
            // The trailing flush binds the last joined value; its handler result decides the outcome only when the walk itself succeeded.
            bool stopped = !joiner.Flush();
            if (error == FmpError.Ok && _disposed)
                return FmpError.BadSectorCount;
            return error != FmpError.Ok ? error : stopped ? FmpError.UserAborted : FmpError.Ok;
        }

        /// <summary>Lazily yields every stored repetition of the table in file order, the cells ReadValues delivers to a handler that always returns true; each enumeration starts a fresh walk, and breaking out of the loop stops it. Throws FmpException after the cells read so far when the walk returns an error. A block's parse error is reported on every enumeration.</summary>
        public IEnumerable<FmpCell> EnumerateValues(FmpTable table)
        {
            if (table == null)
                throw new ArgumentNullException(nameof(table));
            return EnumerateValues(table.Index);
        }

        // Yields each cell as AddValue or the final Flush delivers it, then throws the walk's error; MoveNext after Dispose throws ObjectDisposedException.
        private IEnumerable<FmpCell> EnumerateValues(int tableIndex)
        {
            FmpCell? delivered = null;
            var assembler = new ValueAssembler(tableIndex, this, cell =>
            {
                delivered = cell;
                return true;
            });
            var walk = ValueWalk(tableIndex, out long tableNode);
            foreach (var context in ValueChunks(walk, assembler, tableNode))
            {
                assembler.AddValue(context);
                // One chunk delivers at most one cell.
                if (delivered is FmpCell cell)
                {
                    delivered = null;
                    yield return cell;
                    if (_disposed)
                        throw new ObjectDisposedException(nameof(FmpFile));
                }
            }
            assembler.Flush();
            if (delivered is FmpCell last)
            {
                delivered = null;
                yield return last;
                if (_disposed)
                    throw new ObjectDisposedException(nameof(FmpFile));
            }
            if (walk.Error != FmpError.Ok)
            {
                // A disposal that failed the walk's block read ends the enumeration as a disposal, per the class contract, not as a failed read.
                if (_disposed && walk.Error == FmpError.BadSectorCount)
                    throw new ObjectDisposedException(nameof(FmpFile));
                throw new FmpException(walk.Error);
            }
        }

        // A walk of [128+t][3] to [128+t][5] for table index t, and the table's node 128+t.
        private Walk ValueWalk(int tableIndex, out long tableNode)
        {
            tableNode = TableNodeBase + (long)tableIndex;
            return Walk(new LeafKey(tableNode, FieldCatalogNode).Value, new LeafKey(tableNode, ValueAssembler.RecordsNode).Value);
        }

        // Walks [128+t][3] to [128+t][5], collecting the column metadata and assembling the values, and flushes the last value unless the handler aborted; returns the walk's code, or UserAborted when the handler returned false and the walk itself succeeded.
        internal FmpError ReadValues(ValueAssembler assembler)
        {
            var walk = ValueWalk(assembler.TargetTableIndex, out long tableNode);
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
            {
                // The final flush delivers the last value; its handler's false decides the outcome only when the walk itself succeeded.
                bool stopped = !assembler.Flush();
                if (retval == FmpError.Ok && stopped)
                    retval = FmpError.UserAborted;
            }
            // A walk in progress when Dispose ran ends as a failed read even when no block read follows the flush.
            if (retval == FmpError.Ok && _disposed)
                retval = FmpError.BadSectorCount;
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
