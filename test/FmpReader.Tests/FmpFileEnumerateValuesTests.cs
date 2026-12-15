using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using static FmpReader.Tests.FmpFileReadValuesTests;

namespace FmpReader.Tests
{
    public class FmpFileEnumerateValuesTests
    {
        private static string FixturePath(string relative) => Path.Combine(AppContext.BaseDirectory, "fixtures", relative);

        // Every fixture file, relative to the fixtures directory.
        public static TheoryData<string> AllFixtures
        {
            get
            {
                var names = new TheoryData<string>();
                var root = Path.Combine(AppContext.BaseDirectory, "fixtures");
                foreach (var path in Directory.GetFiles(root, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
                    names.Add(path.Substring(root.Length + 1));
                return names;
            }
        }

        private static (int Row, int RecordId, int Column, int Repetition, string Text, FmpValueStatus Status) Key(FmpCell cell) =>
            (cell.Row, cell.RecordId, cell.Column.Index, cell.Repetition, cell.Value.Text, cell.Value.Status);

        // The callback's cells for the table and its return code.
        private static List<(int, int, int, int, string, FmpValueStatus)> Callback(FmpFile file, FmpTable table, out FmpError error)
        {
            var cells = new List<(int, int, int, int, string, FmpValueStatus)>();
            error = file.ReadValues(table, cell =>
            {
                cells.Add(Key(cell));
                return true;
            });
            return cells;
        }

        // The enumerated cells for the table and the code of the FmpException it threw, Ok when none.
        private static List<(int, int, int, int, string, FmpValueStatus)> Enumerated(FmpFile file, FmpTable table, out FmpError error)
        {
            var cells = new List<(int, int, int, int, string, FmpValueStatus)>();
            error = FmpError.Ok;
            try
            {
                foreach (var cell in file.EnumerateValues(table))
                    cells.Add(Key(cell));
            }
            catch (FmpException e)
            {
                error = e.Code;
            }
            return cells;
        }

        private static FmpTable FixtureTable(FmpFile file, string name) => file.ListTables().First(t => t.Name == name);

        [Theory]
        [MemberData(nameof(AllFixtures))]
        public void EnumerationEqualsTheCallbackOnEveryTableOfEveryFixture(string fixture)
        {
            using var callbackFile = FmpFile.Open(FixturePath(fixture));
            using var enumeratedFile = FmpFile.Open(FixturePath(fixture));
            var callbackTables = callbackFile.ListTables();
            var enumeratedTables = enumeratedFile.ListTables();
            Assert.Equal(callbackTables.Count, enumeratedTables.Count);
            for (int i = 0; i < callbackTables.Count; i++)
            {
                var expected = Callback(callbackFile, callbackTables[i], out var expectedError);
                var actual = Enumerated(enumeratedFile, enumeratedTables[i], out var actualError);
                Assert.Equal(expected, actual);
                Assert.Equal(expectedError, actualError);
                // A second pass gives the same cells and code.
                Assert.Equal(expected, Enumerated(enumeratedFile, enumeratedTables[i], out var againError));
                Assert.Equal(expectedError, againError);
            }
        }

        [Fact]
        public void EnumeratingTwiceGivesTheSameCells()
        {
            using var file = FmpFile.Open(FixturePath(Path.Combine("fmp12", "Charts.fmp12")));
            var table = FixtureTable(file, "NW Line Items");
            var cells = file.EnumerateValues(table);
            var first = cells.Select(Key).ToList();
            Assert.NotEmpty(first);
            Assert.Equal(first, cells.Select(Key).ToList());
        }

        [Fact]
        public void TakeAndBreakStopEarlyAndALaterFullEnumerationEqualsTheCallback()
        {
            using var file = FmpFile.Open(FixturePath(Path.Combine("fmp12", "Charts.fmp12")));
            var table = FixtureTable(file, "NW Line Items");
            var expected = Callback(file, table, out var error);
            Assert.Equal(FmpError.Ok, error);
            Assert.True(expected.Count > 5);

            Assert.Equal(expected.Take(3), file.EnumerateValues(table).Take(3).Select(Key).ToList());
            int seen = 0;
            foreach (var cell in file.EnumerateValues(table))
            {
                if (++seen == 2)
                    break;
            }
            Assert.Equal(expected[0], Key(file.EnumerateValues(table).First()));
            Assert.Equal(expected, file.EnumerateValues(table).Select(Key).ToList());
        }

        // Leaf 1 holds two values, so its first cell is delivered inside it; leaf 2 fails to parse.
        private static FmpFile TwoLeavesWithAFailingSecond() =>
            Chain((0, 3, Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a")), Row(1, 2, Value(1, "b")))), (2, 0, new byte[] { 0x41 }));

        [Fact]
        public void StoppingOnTheFirstCellReadsNoBlockOfTheSecondLeafAndThrowsNothing()
        {
            var file = TwoLeavesWithAFailingSecond();
            var diag = new StringWriter();
            file.Diagnostics = diag;
            var source = (ArrayBlockSource)file.BlockSource!;
            var cell = file.EnumerateValues(Table(1)).First();
            Assert.Equal((1, 1, "a"), (cell.Row, cell.RecordId, cell.Value.Text));
            Assert.Equal(0, source.Reads(3));
            Assert.Null(file.Map);
            Assert.Equal("", diag.ToString());
        }

        [Fact]
        public void CallbackAbortOnTheFirstCellReadsNoBlockOfTheSecondLeaf()
        {
            var file = TwoLeavesWithAFailingSecond();
            var diag = new StringWriter();
            file.Diagnostics = diag;
            var source = (ArrayBlockSource)file.BlockSource!;
            var texts = new List<string>();
            var error = file.ReadValues(Table(1), c =>
            {
                texts.Add(c.Value.Text);
                return false;
            });
            Assert.Equal(FmpError.UserAborted, error);
            Assert.Equal(new[] { "a" }, texts.ToArray());
            Assert.Equal(0, source.Reads(3));
            Assert.Null(file.Map);
            Assert.Equal("", diag.ToString());
        }

        // A parse error in leaf 2 after the start of row 2's value, as in the callback's partial-values test.
        private static FmpFile ParseErrorFile()
        {
            var leaf1 = Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a")));
            var leaf2 = Concat(PushTable(1), Push5, PushValue(2), Value(1, "b"), new byte[] { 0x41 }, Value(1, "never"));
            var file = Chain((0, 3, leaf1), (2, 0, leaf2));
            file.Diagnostics = new StringWriter();
            return file;
        }

        [Fact]
        public void ParseErrorYieldsThePartialCellsIncludingTheFlushedLastThenThrowsTheCallbacksCode()
        {
            var expected = Callback(ParseErrorFile(), Table(1), out var expectedError);
            Assert.Equal(FmpError.UnrecognizedCode, expectedError);
            Assert.Equal(2, expected.Count);

            var cells = new List<(int, int, int, int, string, FmpValueStatus)>();
            var e = Assert.Throws<FmpException>(() =>
            {
                foreach (var cell in ParseErrorFile().EnumerateValues(Table(1)))
                    cells.Add(Key(cell));
            });
            Assert.Equal(expectedError, e.Code);
            Assert.Equal(expected, cells);
        }

        // Leaf 2 fails after its chunks and leaf 3 follows it.
        private static FmpFile BrokenMiddleLeaf(StringWriter diag)
        {
            var leaf1 = Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a")));
            var leaf2 = Concat(Row(1, 2, Value(1, "b")), new byte[] { 0x41 });
            var leaf3 = Row(1, 3, Value(1, "c"));
            var file = Chain((0, 3, leaf1), (2, 4, leaf2), (3, 0, leaf3));
            file.Diagnostics = diag;
            return file;
        }

        [Fact]
        public void EveryEnumerationOfABrokenFileGivesTheSameCellsAndThrowsTheSameCode()
        {
            var diag = new StringWriter();
            var file = BrokenMiddleLeaf(diag);
            var source = (ArrayBlockSource)file.BlockSource!;
            var first = Enumerated(file, Table(1), out var firstError);
            string firstDiag = diag.ToString();
            var second = Enumerated(file, Table(1), out var secondError);
            Assert.Equal(FmpError.UnrecognizedCode, firstError);
            Assert.Equal(firstError, secondError);
            Assert.Equal(new[] { "a", "b" }, first.Select(c => c.Item5).ToArray());
            Assert.Equal(first, second);
            Assert.True(file.IsPartialParseKept(3));
            Assert.Equal(0, source.Reads(4));
            Assert.Null(file.Map);
            // The replayed error writes no second diagnostic.
            Assert.Equal(firstDiag, diag.ToString());
        }

        [Fact]
        public void EveryEnumerationThrowsTheKeptBlocksOwnParseCode()
        {
            // Leaf 2's last chunk overruns the payload after a value, so its kept code is DataExceedsSectorSize.
            var leaf1 = Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a")));
            var leaf2 = Concat(Row(1, 2, Value(1, "b")), new byte[] { 0x06, 0x01, 0x10 });
            var file = Chain((0, 3, leaf1), (2, 4, leaf2), (3, 0, Row(1, 3, Value(1, "c"))));
            file.Diagnostics = new StringWriter();
            var first = Enumerated(file, Table(1), out var firstError);
            var second = Enumerated(file, Table(1), out var secondError);
            Assert.Equal(FmpError.DataExceedsSectorSize, firstError);
            Assert.Equal(FmpError.DataExceedsSectorSize, secondError);
            Assert.True(file.IsPartialParseKept(3));
            Assert.Equal(new[] { "a", "b" }, first.Select(c => c.Item5).ToArray());
            Assert.Equal(first, second);
        }

        // Table 1 in leaf 2; table 2's leaf 3 fails with no trailing pops, so its mapped range misses table 1's.
        private static FmpFile CrossTableBrokenLeaf()
        {
            var leaf1 = Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a")), Column(2, 1, "B"));
            var leaf2 = Concat(PushTable(2), Push5, PushValue(1), Value(1, "y"), new byte[] { 0x41 });
            var file = Chain((0, 3, leaf1), (2, 4, leaf2), (3, 0, Row(2, 2, Value(1, "z"))));
            file.Diagnostics = new StringWriter();
            return file;
        }

        [Fact]
        public void CompatMappedEnumerationStillReadsAnotherTablesKeptLeaf()
        {
            var fresh = Enumerated(CrossTableBrokenLeaf(), Table(1), out var freshError);
            Assert.Equal(FmpError.UnrecognizedCode, freshError);
            Assert.Equal(new[] { "a" }, fresh.Select(c => c.Item5).ToArray());

            // Compat mode, the only one where a map is built over a kept leaf.
            var file = CrossTableBrokenLeaf();
            file.FmptoolsCompatibleText = true;
            var source = (ArrayBlockSource)file.BlockSource!;
            Callback(file, Table(2), out var keptError);
            Assert.Equal(FmpError.UnrecognizedCode, keptError);
            Callback(file, Table(2), out var cleanError);
            Assert.Equal(FmpError.Ok, cleanError);
            Assert.NotNull(file.Map);
            int reads = source.Reads(3);
            var mapped = Enumerated(file, Table(1), out var mappedError);
            Assert.Equal(FmpError.Ok, mappedError);
            Assert.Equal(fresh, mapped);
            Assert.Equal(reads + 1, source.Reads(3));
        }

        [Fact]
        public void CountThenForeachBothThrow()
        {
            var file = BrokenMiddleLeaf(new StringWriter());
            var cells = file.EnumerateValues(Table(1));
            Assert.Equal(FmpError.UnrecognizedCode, Assert.Throws<FmpException>(() => cells.Count()).Code);
            var texts = new List<string>();
            var e = Assert.Throws<FmpException>(() =>
            {
                foreach (var cell in cells)
                    texts.Add(cell.Value.Text);
            });
            Assert.Equal(FmpError.UnrecognizedCode, e.Code);
            Assert.Equal(new[] { "a", "b" }, texts.ToArray());
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void CallbackAfterAnEnumerationReportsTheKeptBlockOnlyInFaithfulModeB1(bool compat)
        {
            var file = BrokenMiddleLeaf(new StringWriter());
            file.FmptoolsCompatibleText = compat;
            Assert.Throws<FmpException>(() => file.EnumerateValues(Table(1)).ToList());
            var texts = new List<string>();
            var error = file.ReadValues(Table(1), c =>
            {
                texts.Add(c.Value.Text);
                return true;
            });
            Assert.Equal(compat ? FmpError.Ok : FmpError.UnrecognizedCode, error);
            Assert.Equal(compat ? new[] { "a", "b", "c" } : new[] { "a", "b" }, texts.ToArray());
        }

        [Fact]
        public void CompatEnumerationReportsTheKeptBlockOnceB1()
        {
            var file = BrokenMiddleLeaf(new StringWriter());
            file.FmptoolsCompatibleText = true;
            var first = Enumerated(file, Table(1), out var firstError);
            var second = Enumerated(file, Table(1), out var secondError);
            Assert.Equal(FmpError.UnrecognizedCode, firstError);
            Assert.Equal(new[] { "a", "b" }, first.Select(c => c.Item5).ToArray());
            Assert.Equal(FmpError.Ok, secondError);
            Assert.Equal(new[] { "a", "b", "c" }, second.Select(c => c.Item5).ToArray());
        }

        // A StringWriter that locks its writes, so a file walked by concurrent walks has the thread-safe Diagnostics FmpFile's remarks require.
        private sealed class LockedStringWriter : StringWriter
        {
            private readonly object _gate = new object();

            public override void Write(char value)
            {
                lock (_gate)
                    base.Write(value);
            }

            public override void Write(string? value)
            {
                lock (_gate)
                    base.Write(value);
            }
        }

        // Bring both walks to the broken block before either can report its error.
        private sealed class SynchronizedBrokenBlockSource : IBlockSource
        {
            private readonly IBlockSource _inner;
            private readonly Barrier _barrier = new Barrier(2);
            public SynchronizedBrokenBlockSource(IBlockSource inner) => _inner = inner;
            public int Count => _inner.Count;
            public Block? ReadBlock(int id)
            {
                var block = _inner.ReadBlock(id);
                if (id == 3 && !_barrier.SignalAndWait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("Both walks did not reach the broken block.");
                return block;
            }
            public void Dispose() { _barrier.Dispose(); _inner.Dispose(); }
        }

        // Hold the first diagnostic until the other walk finishes or also emits one.
        private sealed class CoordinatedDiagnosticWriter : StringWriter
        {
            private readonly ManualResetEventSlim _otherWalkProgressed = new ManualResetEventSlim();
            private readonly object _gate = new object();
            private int _unrecognizedCount;
            public override void WriteLine(string? value)
            {
                if (value != null && value.Contains("UNRECOGNIZED CODE"))
                {
                    if (Interlocked.Increment(ref _unrecognizedCount) == 1)
                    {
                        if (!_otherWalkProgressed.Wait(TimeSpan.FromSeconds(10)))
                            throw new TimeoutException("The other walk did not progress.");
                    }
                    else
                        _otherWalkProgressed.Set();
                }
                lock (_gate) base.WriteLine(value);
            }
            public void WalkFinished() => _otherWalkProgressed.Set();
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ConcurrentWalksEmitTheDecoderDiagnosticOnlyForTheClaimWinner(bool compat)
        {
            var file = BrokenMiddleLeaf(new StringWriter());
            file.BlockSource = new SynchronizedBrokenBlockSource(file.BlockSource!);
            var diag = new CoordinatedDiagnosticWriter();
            file.Diagnostics = diag;
            file.FmptoolsCompatibleText = compat;
            Task<FmpError> Walk() => Task.Factory.StartNew(() =>
            {
                try { return file.ReadValues(Table(1), c => true); }
                finally { diag.WalkFinished(); }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            var results = await Task.WhenAll(Walk(), Walk());
            Assert.Equal(compat ? 1 : 2, results.Count(r => r == FmpError.UnrecognizedCode));
            Assert.Equal(compat ? 1 : 0, results.Count(r => r == FmpError.Ok));
            Assert.Equal(1, diag.ToString().Split("UNRECOGNIZED CODE").Length - 1);
            Assert.Equal(1, diag.ToString().Split("ERROR processing block").Length - 1);
        }

        [Fact]
        public async Task ConcurrentCompatWalksReportAFailedPartialBlockOnce()
        {
            const string partialLine = "ERROR processing block, reporting partial results...";
            for (int round = 0; round < 100; round++)
            {
                // Each round races two walks over a fresh file, so no kept entry can settle the race for later rounds.
                var diag = new LockedStringWriter();
                var file = BrokenMiddleLeaf(diag);
                file.FmptoolsCompatibleText = true;
                var barrier = new Barrier(2);
                Task<(FmpError Error, string[] Texts)> Walk() => Task.Run(() =>
                {
                    barrier.SignalAndWait();
                    var texts = new List<string>();
                    var error = file.ReadValues(Table(1), cell =>
                    {
                        texts.Add(cell.Value.Text);
                        return true;
                    });
                    return (error, texts.ToArray());
                });
                var results = await Task.WhenAll(Walk(), Walk());
                var failed = results.Where(r => r.Error == FmpError.UnrecognizedCode).ToList();
                var clean = results.Where(r => r.Error == FmpError.Ok).ToList();
                Assert.Single(failed);
                Assert.Equal(new[] { "a", "b" }, failed[0].Texts);
                Assert.Single(clean);
                Assert.Equal(new[] { "a", "b", "c" }, clean[0].Texts);
                string lines = diag.ToString();
                int count = 0;
                for (int i = lines.IndexOf(partialLine, StringComparison.Ordinal); i >= 0; i = lines.IndexOf(partialLine, i + partialLine.Length, StringComparison.Ordinal))
                    count++;
                Assert.Equal(1, count);
            }
        }

        [Fact]
        public async Task ConcurrentFaithfulWalksEndClaimLosersAtTheKeptParseCode()
        {
            const string partialLine = "ERROR processing block, reporting partial results...";
            for (int round = 0; round < 100; round++)
            {
                // Each round races two faithful walks over a fresh file, so no kept entry can settle the race for later rounds.
                var diag = new LockedStringWriter();
                var file = BrokenMiddleLeaf(diag);
                var barrier = new Barrier(2);
                Task<(FmpError Error, string[] Texts)> Walk() => Task.Run(() =>
                {
                    barrier.SignalAndWait();
                    var texts = new List<string>();
                    var error = file.ReadValues(Table(1), cell =>
                    {
                        texts.Add(cell.Value.Text);
                        return true;
                    });
                    return (error, texts.ToArray());
                });
                var results = await Task.WhenAll(Walk(), Walk());
                // A faithful walk ends at a kept block with its parse code, whether it claimed the report or lost the claim race.
                Assert.All(results, r =>
                {
                    Assert.Equal(FmpError.UnrecognizedCode, r.Error);
                    Assert.Equal(new[] { "a", "b" }, r.Texts);
                });
                string lines = diag.ToString();
                int count = 0;
                for (int i = lines.IndexOf(partialLine, StringComparison.Ordinal); i >= 0; i = lines.IndexOf(partialLine, i + partialLine.Length, StringComparison.Ordinal))
                    count++;
                Assert.Equal(1, count);
            }
        }

        [Fact]
        public async Task ConcurrentClaimsOfOneBlockReportItOnce()
        {
            var file = Chain((0, 3, Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a")))), (2, 4, Row(1, 2, Value(1, "b"))), (3, 0, Row(1, 3, Value(1, "c"))));
            var barrier = new Barrier(2);
            Task<bool> Claim() => Task.Run(() =>
            {
                barrier.SignalAndWait();
                return file.ClaimPartialParseKept(3, FmpError.UnrecognizedCode);
            });
            var results = await Task.WhenAll(Claim(), Claim());
            Assert.Equal(1, results.Count(r => r));
            Assert.Equal(FmpError.UnrecognizedCode, file.KeptParseCode(3));
        }

        [Fact]
        public void EnumerationAfterTheCallbacksThrowsTheParseCode()
        {
            var file = BrokenMiddleLeaf(new StringWriter());
            var expected = Callback(file, Table(1), out var expectedError);
            Assert.Equal(FmpError.UnrecognizedCode, expectedError);
            Callback(file, Table(1), out var againError);
            Assert.Equal(FmpError.UnrecognizedCode, againError);
            Assert.Null(file.Map);
            var actual = Enumerated(file, Table(1), out var actualError);
            Assert.Equal(expectedError, actualError);
            Assert.Equal(expected, actual);
        }

        [Fact]
        public void NullTableThrowsAtTheCallBeforeAnyWalk()
        {
            var file = Chain((0, 0, new byte[] { 0x41 }));
            var diag = new StringWriter();
            file.Diagnostics = diag;
            var e = Assert.Throws<ArgumentNullException>(() => file.EnumerateValues(null!));
            Assert.Equal("table", e.ParamName);
            Assert.Equal(0, ((ArrayBlockSource)file.BlockSource!).TotalReads);
            Assert.Equal("", diag.ToString());
        }

        [Fact]
        public void TheWalkStartsOnTheFirstMoveNext()
        {
            var file = Chain((0, 0, Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a")))));
            var source = (ArrayBlockSource)file.BlockSource!;
            var cells = file.EnumerateValues(Table(1));
            Assert.Equal(0, source.TotalReads);
            Assert.Equal(new[] { "a" }, cells.Select(c => c.Value.Text).ToArray());
        }

        [Fact]
        public void DisposingTheFileMidEnumerationMakesTheNextMoveNextThrowObjectDisposed()
        {
            using var file = FmpFile.Open(FixturePath(Path.Combine("fmp12", "Charts.fmp12")));
            var table = FixtureTable(file, "NW Line Items");
            var expected = Callback(file, table, out _);
            using var cells = file.EnumerateValues(table).GetEnumerator();
            Assert.True(cells.MoveNext());
            Assert.Equal(expected[0], Key(cells.Current));
            file.Dispose();
            Assert.Throws<ObjectDisposedException>(() => cells.MoveNext());
            Assert.Throws<ObjectDisposedException>(() => file.EnumerateValues(table).GetEnumerator().MoveNext());
        }

        [Fact]
        public void DisposingTheFileAfterTheFlushedLastCellMakesTheNextMoveNextThrowObjectDisposed()
        {
            // The only cell comes from the final flush.
            var file = Chain((0, 0, Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a")))));
            using var cells = file.EnumerateValues(Table(1)).GetEnumerator();
            Assert.True(cells.MoveNext());
            Assert.Equal("a", cells.Current.Value.Text);
            file.Dispose();
            Assert.Throws<ObjectDisposedException>(() => cells.MoveNext());
        }

        [Fact]
        public void DisposingFromTheFinalFlushMakesReadValuesReturnBadSectorCount()
        {
            // The only cell comes from the final flush, so no block read follows the disposal.
            var file = Chain((0, 0, Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a")))));
            int deliveries = 0;
            var error = file.ReadValues(Table(1), cell =>
            {
                Assert.Equal("a", cell.Value.Text);
                deliveries++;
                file.Dispose();
                return true;
            });
            Assert.Equal(1, deliveries);
            Assert.Equal(FmpError.BadSectorCount, error);
        }

        [Fact]
        public void DisposingOnTheLastDeliveryOfARealFileMakesReadValuesReturnBadSectorCount()
        {
            using var file = FmpFile.Open(FixturePath(Path.Combine("fmp12", "FMburgh_2012_11_07_Database.fmp12")));
            // The first table with record-value columns that holds records; FMburgh's first such table is empty, so the counting walk picks.
            FmpTable? table = null;
            int total = 0;
            foreach (var candidate in file.ListTables())
            {
                file.TryListColumns(candidate, out var columns);
                if (!columns.Any(c => c.HasRecordValues))
                    continue;
                int count = 0;
                var countError = file.ReadValues(candidate, cell =>
                {
                    count++;
                    return true;
                });
                if (countError == FmpError.Ok && count > 0)
                {
                    table = candidate;
                    total = count;
                    break;
                }
            }
            Assert.NotNull(table);

            // The second walk disposes on the last delivery, which the final flush makes without a block read to observe it.
            int delivered = 0;
            var error = file.ReadValues(table, cell =>
            {
                if (++delivered == total)
                    file.Dispose();
                return true;
            });
            Assert.Equal(FmpError.BadSectorCount, error);
        }

        [Fact]
        public void ListColumnsBetweenMoveNextsDoesNotChangeTheCells()
        {
            using var file = FmpFile.Open(FixturePath(Path.Combine("fmp12", "Charts.fmp12")));
            var table = FixtureTable(file, "NW Line Items");
            var expected = Callback(file, table, out _);
            var actual = new List<(int, int, int, int, string, FmpValueStatus)>();
            // ListColumns walks the whole table each call, so it runs between the first few MoveNexts only.
            foreach (var cell in file.EnumerateValues(table))
            {
                actual.Add(Key(cell));
                if (actual.Count <= 5)
                    Assert.NotEmpty(file.ListColumns(table));
            }
            Assert.Equal(expected, actual);
        }

        [Fact]
        public void ListColumnsBetweenMoveNextsOfAMaplessChainDoesNotChangeTheCells()
        {
            var leaf1 = Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a")), Row(1, 2, Value(1, "b")));
            var leaf2 = Concat(Row(1, 3, Value(1, "c")), Row(1, 4, Value(1, "d")));
            var file = Chain((0, 3, leaf1), (2, 0, leaf2));
            var texts = new List<string>();
            foreach (var cell in file.EnumerateValues(Table(1)))
            {
                texts.Add(cell.Value.Text);
                Assert.Single(file.ListColumns(Table(1)));
            }
            Assert.Equal(new[] { "a", "b", "c", "d" }, texts.ToArray());
        }

        [Fact]
        public void ConsumerExceptionPropagatesAndLeavesTheFileUsable()
        {
            using var file = FmpFile.Open(FixturePath(Path.Combine("fmp12", "Charts.fmp12")));
            var table = FixtureTable(file, "NW Line Items");
            var expected = Callback(file, table, out _);
            Assert.Throws<InvalidOperationException>(() =>
            {
                foreach (var cell in file.EnumerateValues(table))
                    throw new InvalidOperationException();
            });
            Assert.Equal(expected, file.EnumerateValues(table).Select(Key).ToList());
        }

        [Fact]
        public void HandlerExceptionInTheCallbackLeavesTheFileUsableForAnEnumeration()
        {
            var file = Chain((0, 0, Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a")), Row(1, 2, Value(1, "b")))));
            Assert.Throws<InvalidOperationException>(() => file.ReadValues(Table(1), cell => throw new InvalidOperationException()));
            Assert.Equal(new[] { "a", "b" }, file.EnumerateValues(Table(1)).Select(c => c.Value.Text).ToArray());
        }
    }
}
