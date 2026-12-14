using System;
using System.Text;

namespace FmpReader
{
    // Rebuilds fmptools' 0x1D-joined value from consecutive per-repetition callbacks of the same row and column.
    internal sealed class RepetitionJoiner
    {
        private const char RepetitionSeparator = '\u001D';

        private readonly Func<int, FmpColumn, string, bool> bind;
        private readonly StringBuilder pending = new StringBuilder();
        // The column of the pending value; null when nothing is pending.
        private FmpColumn? column;
        private int row;
        private int lastRepetition;

        public RepetitionJoiner(Func<int, FmpColumn, string, bool> bind)
        {
            this.bind = bind;
        }

        // True when a callback for this row, column and repetition would extend the pending value.
        public bool Continues(int row, FmpColumn column, int repetition) =>
            this.column != null && row == this.row && column.Index == this.column.Index && repetition != lastRepetition;

        // Appends a repetition to the pending value, or binds the pending value and starts a new one with this repetition.
        public bool Add(int row, FmpColumn column, int repetition, string text)
        {
            if (Continues(row, column, repetition))
            {
                pending.Append(RepetitionSeparator, repetition > lastRepetition ? repetition - lastRepetition : 1);
            }
            else
            {
                if (!Flush())
                    return false;
                pending.Append(RepetitionSeparator, repetition - 1);
                this.row = row;
                this.column = column;
            }
            pending.Append(text);
            lastRepetition = repetition;
            return true;
        }

        // Binds the pending value, if any, and clears it before binding so an abort leaves nothing pending.
        public bool Flush()
        {
            if (column == null)
                return true;
            var pendingColumn = column;
            column = null;
            string joined = pending.ToString();
            pending.Clear();
            return bind(row, pendingColumn, joined);
        }
    }
}