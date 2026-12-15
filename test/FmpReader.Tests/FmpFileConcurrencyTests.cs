using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace FmpReader.Tests
{
    public class FmpFileConcurrencyTests
    {
        [Fact]
        public async Task ConcurrentWalksOverSeveralTablesDeliverExactlyTheSequentialWalks()
        {
            // Charts.fmp12 holds ten tables with record values over a chain of some 680 blocks; eight
            // concurrent walkers over it interleave block reads enough to catch sector and decoder corruption.
            using var file = FmpFile.Open(ProgramTests.FixturePath("fmp12/Charts.fmp12"));
            var tables = new List<FmpTable>();
            foreach (var table in file.ListTables())
            {
                file.TryListColumns(table, out var columns);
                if (columns.Any(c => c.HasRecordValues))
                    tables.Add(table);
            }
            var picks = tables.Take(8).ToList();
            Assert.True(picks.Count >= 2, "the fixture needs tables with record values");

            var sequential = picks.Select(t => WalkCells(file, t)).ToList();

            // Repeat to catch interleaving: each round runs every walk at the same time over the shared file.
            for (int round = 0; round < 10; round++)
            {
                var results = await Task.WhenAll(picks.Select(t => Task.Run(() => WalkCells(file, t))));
                for (int i = 0; i < picks.Count; i++)
                    Assert.Equal(sequential[i], results[i]);
            }
        }

        // The cells of one table's walk, in delivery order; the walk must end Ok. This is the regression check for concurrent corruption.
        private static List<(int Row, int RecordId, int ColumnIndex, int Repetition, string Text)> WalkCells(FmpFile file, FmpTable table)
        {
            var cells = new List<(int Row, int RecordId, int ColumnIndex, int Repetition, string Text)>();
            FmpError error = file.ReadValues(table, cell =>
            {
                cells.Add((cell.Row, cell.RecordId, cell.Column.Index, cell.Repetition, cell.Value.Text));
                // Paces the walk so the concurrent walkers stay in flight together.
                Thread.SpinWait(64);
                return true;
            });
            Assert.Equal(FmpError.Ok, error);
            return cells;
        }
    }
}