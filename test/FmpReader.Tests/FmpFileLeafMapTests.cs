using System.Collections.Generic;
using System.Text;
using Xunit;
using static FmpReader.Tests.FmpFileReadGlobalsTests;
using static FmpReader.Tests.FmpFileReadValuesTests;

namespace FmpReader.Tests
{
    public class FmpFileLeafMapTests
    {
        private static readonly byte[] BadCode = { 0x41 };

        // A range that meets every key but counts as ranged, so a walk with no map records one.
        private const long NearlyFull = long.MaxValue - 1;

        // A whole-chain ranged walk with no handler side effect.
        private static FmpError Build(FmpFile file) => file.ProcessBlocks(null, c => ChunkStatus.Next, 0, NearlyFull);

        private static byte[] Name(string name) => Concat(new byte[] { 0x06, 0x10, (byte)name.Length }, Encoding.ASCII.GetBytes(name));

        // The table node [3][16][5][128 + n] with an unmasked inline name, popped back to level 0.
        private static byte[] TableDef(int n, string name) => Concat(Push3, PushValue(16), Push5, PushTable(n), Name(name), Pop, Pop, Pop, Pop);

        // Column 1 of table t under [128 + t][3][5][1], then row r under [128 + t][5][r] holding value, left open so every key stays under t.
        private static byte[] TableLeaf(int t, string column, int r, string value) =>
            Concat(PushTable(t), Push3, Push5, PushValue(1), Name(column), Pop, Pop, Pop, Push5, PushValue(r), Value(1, value));

        // Row r of table t holding chunks, left open.
        private static byte[] OpenRow(int t, int r, params byte[][] chunks) => Concat(PushTable(t), Push5, PushValue(r), Concat(chunks));

        // Leaves with ids 2, 3, ... behind a root, chained in id order; Blocks is the source's live array.
        private static (FmpFile File, ArrayBlockSource Source, Block?[] Blocks) MapChain(params byte[][] leaves)
        {
            var order = new int[leaves.Length];
            for (int i = 0; i < order.Length; i++)
                order[i] = i + 2;
            return MapChain(order, leaves);
        }

        // Leaves where leaves[i] is the payload of id i + 2, chained in the order of chainIds.
        private static (FmpFile File, ArrayBlockSource Source, Block?[] Blocks) MapChain(int[] chainIds, params byte[][] leaves)
        {
            var blocks = new Block?[leaves.Length + 1];
            blocks[0] = new Block { Level = 2 };
            for (int i = 0; i < chainIds.Length; i++)
            {
                int id = chainIds[i];
                blocks[id - 1] = new Block
                {
                    Level = 0,
                    PrevId = i == 0 ? 0 : chainIds[i - 1],
                    NextId = i + 1 < chainIds.Length ? chainIds[i + 1] : 0,
                    Payload = leaves[id - 2],
                };
            }
            var source = new ArrayBlockSource(blocks);
            return (new FmpFile { Header = new Header { VersionNum = 12 }, BlockSource = source }, source, blocks);
        }

        private static int[] Reads(ArrayBlockSource source)
        {
            var reads = new int[source.Count];
            for (int id = 1; id <= source.Count; id++)
                reads[id - 1] = source.Reads(id);
            return reads;
        }

        // The ids read since before, in id order, once per read.
        private static List<int> ReadSince(ArrayBlockSource source, int[] before)
        {
            var ids = new List<int>();
            for (int id = 1; id <= source.Count; id++)
            {
                for (int n = before[id - 1]; n < source.Reads(id); n++)
                    ids.Add(id);
            }
            return ids;
        }

        private static List<string> Values(FmpFile file, int t, out FmpError error)
        {
            var values = new List<string>();
            error = file.ReadValues(Table(t), (row, recordId, column, repetition, value) =>
            {
                values.Add(row + ":" + column.Name + "=" + value.Text);
                return FmpHandlerStatus.Ok;
            });
            return values;
        }

        private static List<string> TableNames(FmpFile file)
        {
            var names = new List<string>();
            foreach (var table in file.ListTables())
                names.Add(table.Index + ":" + table.Name);
            return names;
        }

        private static List<string> GlobalTexts(FmpFile file, int t, out FmpError error)
        {
            var texts = new List<string>();
            foreach (var g in file.ReadGlobals(Table(t), out error))
                texts.Add(g.Column.Name + "=" + g.Value.Text);
            return texts;
        }

        private static (FmpFile File, ArrayBlockSource Source, Block?[] Blocks) TwoTables() => MapChain(
            Concat(TableDef(1, "A"), TableDef(2, "B")),
            Concat(PushTable(1), Push3, Push5, PushValue(1), Name("a")),
            OpenRow(1, 1, Value(1, "x")),
            Concat(PushTable(2), Push3, Push5, PushValue(1), Name("b")),
            OpenRow(2, 1, Value(1, "y")));

        [Fact]
        public void Test1TheFirstCompleteWalkBuildsTheMapInChainOrderWithEachLeafsKeyRange()
        {
            var (file, _, _) = TwoTables();
            Assert.Null(file.Map);
            Assert.Equal(FmpError.Ok, Build(file));
            var map = file.Map;
            Assert.NotNull(map);
            Assert.Equal(5, map!.Count);
            Assert.Equal(new[] { 2, 3, 4, 5, 6 }, map.Ids[..5]);
            Assert.Equal(new[] { FmpFile.LeafKey(0, 0), FmpFile.LeafKey(129, 0), FmpFile.LeafKey(129, 0), FmpFile.LeafKey(130, 0), FmpFile.LeafKey(130, 0) }, map.MinKey[..5]);
            Assert.Equal(new[] { FmpFile.LeafKey(3, 16), FmpFile.LeafKey(129, 3), FmpFile.LeafKey(129, 5), FmpFile.LeafKey(130, 3), FmpFile.LeafKey(130, 5) }, map.MaxKey[..5]);
        }

        [Fact]
        public void Test1ARangedWalkReadsExactlyTheLeavesWhoseRangeMeetsItInMapOrder()
        {
            var (file, source, _) = TwoTables();
            Assert.Equal(new[] { "1:A", "2:B" }, TableNames(file));
            Assert.NotNull(file.Map);

            var before = Reads(source);
            Assert.Equal(new[] { "1:A", "2:B" }, TableNames(file));
            Assert.Equal(new[] { 2 }, ReadSince(source, before));

            before = Reads(source);
            var columns = file.ListColumns(Table(1), out var error);
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal("a", Assert.Single(columns).Name);
            Assert.Equal(new[] { 3, 4 }, ReadSince(source, before));

            before = Reads(source);
            Assert.Equal(new[] { "1:b=y" }, Values(file, 2, out error));
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(new[] { 5, 6 }, ReadSince(source, before));

            before = Reads(source);
            Assert.Empty(GlobalTexts(file, 1, out error));
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(new[] { 3, 4, 5 }, ReadSince(source, before));

            var seen = new List<int>();
            Assert.Equal(FmpError.Ok, file.ProcessBlocks(b => { seen.Add(b.ThisId); return true; }, c => ChunkStatus.Next, FmpFile.LeafKey(129, 5), FmpFile.LeafKey(130, 3)));
            Assert.Equal(new[] { 4, 5, 6 }, seen);
        }

        [Fact]
        public void Test2AParseFailureLeavesNoMapAndTheNextCompleteWalkBuildsIt()
        {
            var (file, _, _) = MapChain(TableDef(1, "A"), Concat(OpenRow(1, 1, Value(1, "x")), BadCode));
            Assert.Equal(FmpError.UnrecognizedCode, Build(file));
            Assert.Null(file.Map);
            Assert.True(file.IsPartialParseKept(3));
            Assert.Equal(FmpError.Ok, Build(file));
            Assert.Equal(2, file.Map!.Count);

            (file, _, _) = MapChain(TableDef(1, "A"), BadCode);
            Assert.Equal(FmpError.UnrecognizedCode, Build(file));
            Assert.Equal(FmpError.UnrecognizedCode, Build(file));
            Assert.Null(file.Map);
        }

        [Fact]
        public void Test2AReadFailureLeavesNoMapAndTheNextCompleteWalkBuildsIt()
        {
            var (file, _, blocks) = TwoTables();
            var leaf = blocks[3];
            blocks[3] = null;
            Assert.Equal(FmpError.BadSectorCount, Build(file));
            Assert.Null(file.Map);
            blocks[3] = leaf;
            Assert.Equal(FmpError.Ok, Build(file));
            Assert.Equal(5, file.Map!.Count);
        }

        [Fact]
        public void Test2AnAbortLeavesNoMapAndTheNextCompleteWalkBuildsIt()
        {
            var (file, _, _) = TwoTables();
            Assert.Equal(FmpError.UserAborted, file.ProcessBlocks(null, c => ChunkStatus.Abort, 0, NearlyFull));
            Assert.Null(file.Map);

            Assert.Empty(GlobalTexts(file, 1, out var error));
            Assert.Equal(FmpError.Ok, error);
            Assert.Null(file.Map);

            Assert.Equal(FmpError.Ok, Build(file));
            Assert.Equal(5, file.Map!.Count);
        }

        [Fact]
        public void Test2AWalkWhoseBlockHandlerDeclinesALeafLeavesNoMap()
        {
            var (file, _, _) = TwoTables();
            Assert.Equal(FmpError.Ok, file.ProcessBlocks(b => b.ThisId != 4, c => ChunkStatus.Next, 0, NearlyFull));
            Assert.Null(file.Map);
            Assert.Equal(FmpError.Ok, file.ProcessBlocks(b => true, c => ChunkStatus.Next, 0, NearlyFull));
            Assert.NotNull(file.Map);
        }

        [Fact]
        public void Test3AB1LeafWhoseRangeMissesTheWalkersRangeIsStillRead()
        {
            var (file, source, _) = MapChain(
                Concat(TableDef(1, "A"), TableDef(2, "B")),
                Concat(OpenRow(2, 1, Value(1, "y")), BadCode),
                OpenRow(2, 2, Value(1, "z")));
            Assert.Equal(FmpError.UnrecognizedCode, Build(file));
            Assert.True(file.IsPartialParseKept(3));
            Assert.Equal(FmpError.Ok, Build(file));
            var map = file.Map!;
            Assert.True(map.MinKey[1] > FmpFile.LeafKey(3, 16));

            var before = Reads(source);
            Assert.Equal(new[] { "1:A", "2:B" }, TableNames(file));
            Assert.Equal(new[] { 2, 3 }, ReadSince(source, before));
        }

        [Fact]
        public void Test4ALeafWithNoKeyedChunkIsNeverReadOnAMapWalk()
        {
            var (file, source, _) = MapChain(TableDef(1, "A"), Push3, OpenRow(1, 1, Value(1, "x")));
            Assert.Equal(FmpError.Ok, Build(file));
            var map = file.Map!;
            Assert.Equal(3, map.Ids[1]);
            Assert.Equal(long.MaxValue, map.MinKey[1]);
            Assert.Equal(long.MinValue, map.MaxKey[1]);

            var before = Reads(source);
            Assert.Equal(FmpError.Ok, file.ProcessBlocks(null, c => ChunkStatus.Next, 0, long.MaxValue - 1));
            Assert.Empty(GlobalTexts(file, 1, out var error));
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(new[] { 2, 4, 4 }, ReadSince(source, before));
        }

        [Fact]
        public void Test5AnUnsortedChainGivesTheSameReadValuesOutputOnTheMapWalkAsOnTheFullWalk()
        {
            // Chain 2 -> 5 -> 3 -> 4: table 1's leaf, table 2's leaf, then table 1's late row.
            var (file, source, _) = MapChain(new[] { 2, 5, 3, 4 },
                Concat(TableDef(1, "A"), TableDef(2, "B")),
                TableLeaf(2, "b", 1, "y"),
                OpenRow(1, 2, Value(1, "z")),
                TableLeaf(1, "a", 1, "x"));
            var full = Values(file, 1, out var error);
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(new[] { "1:a=x", "2:a=z" }, full);
            Assert.Equal(new[] { 2, 5, 3, 4 }, file.Map!.Ids[..4]);

            var before = Reads(source);
            Assert.Equal(full, Values(file, 1, out error));
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(new[] { 4, 5 }, ReadSince(source, before));

            var seen = new List<int>();
            Assert.Equal(FmpError.Ok, file.ProcessBlocks(b => { seen.Add(b.ThisId); return true; }, c => ChunkStatus.Next, FmpFile.LeafKey(129, 3), FmpFile.LeafKey(129, 5)));
            Assert.Equal(new[] { 5, 4 }, seen);
        }

        [Fact]
        public void Test6AValueSplitAcrossTwoLeavesIsDeliveredOnceAndWhole()
        {
            var (file, source, _) = MapChain(
                Concat(TableDef(1, "A"), TableDef(2, "B")),
                Concat(PushTable(1), Push3, Push5, PushValue(1), Name("a"), Pop, Pop, Pop, Push5, PushValue(1), PushValue(1), Segment(1, "Lo")),
                Concat(PushTable(1), Push5, PushValue(1), PushValue(1), Segment(2, "ng")),
                TableLeaf(2, "b", 1, "y"));
            var full = Values(file, 1, out var error);
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(new[] { "1:a=Long" }, full);
            Assert.NotNull(file.Map);

            var before = Reads(source);
            Assert.Equal(full, Values(file, 1, out error));
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(new[] { 3, 4 }, ReadSince(source, before));
        }

        [Fact]
        public void Test7ReadGlobalsOnAMapWalkStopsAtTheAbortingLeafAndNeverDeliversALaterOne()
        {
            var leaves = new[]
            {
                Concat(TableDef(1, "A"), TableDef(2, "B")),
                Concat(GlobalColumn(1, 1, "g"), Globals(1, Value(1, "v1"))),
                TableLeaf(2, "b", 1, "y"),
                Globals(1, Value(1, "late")),
            };
            var (fresh, _, _) = MapChain(leaves);
            var full = GlobalTexts(fresh, 1, out var error);
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(new[] { "g=v1" }, full);
            Assert.Null(fresh.Map);

            var (file, source, _) = MapChain(leaves);
            Assert.Equal(new[] { "1:A", "2:B" }, TableNames(file));
            var map = file.Map!;
            Assert.True(map.MaxKey[3] >= FmpFile.LeafKey(129, 3));

            var before = Reads(source);
            Assert.Equal(full, GlobalTexts(file, 1, out error));
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(new[] { 3, 4 }, ReadSince(source, before));
        }

        [Fact]
        public void Test8ListTablesTwiceGivesTheSameListTheSecondFromTheMap()
        {
            var (file, source, _) = MapChain(Concat(TableDef(1, "A"), TableDef(2, "B")), TableLeaf(1, "a", 1, "x"), TableLeaf(2, "b", 1, "y"));
            var before = Reads(source);
            var first = TableNames(file);
            // The first walk also scans for the first leaf, which reads leaf 2 once more.
            Assert.Equal(new[] { 2, 2, 3, 4 }, ReadSince(source, before));
            before = Reads(source);
            Assert.Equal(first, TableNames(file));
            Assert.Equal(new[] { 2 }, ReadSince(source, before));
        }

        [Fact]
        public void Test8OpenStreamKeepsNoMapUntilListTablesAndDisposeDropsIt()
        {
            var file = FmpFile.Open(new System.IO.MemoryStream(FmpFileTests.TableImage()));
            Assert.Null(file.Map);
            var first = TableNames(file);
            Assert.Equal(new[] { "1:T" }, first);
            Assert.NotNull(file.Map);
            Assert.Equal(first, TableNames(file));
            file.Dispose();
            Assert.Null(file.Map);
        }

        // Table 1 in leaves 3 and 4, table 2 in leaf 5.
        private static (FmpFile File, ArrayBlockSource Source, Block?[] Blocks) SplitTable() => MapChain(
            Concat(TableDef(1, "A"), TableDef(2, "B")),
            TableLeaf(1, "a", 1, "x"),
            OpenRow(1, 2, Value(1, "z")),
            TableLeaf(2, "b", 1, "y"));

        [Fact]
        public void Test9AMapWalkThatHitsASectorReadFailureReturnsBadSectorCount()
        {
            var (file, _, blocks) = SplitTable();
            var diag = new System.IO.StringWriter();
            file.Diagnostics = diag;
            Assert.Equal(new[] { "1:A", "2:B" }, TableNames(file));
            blocks[3] = null;

            Assert.Equal(new[] { "1:a=x" }, Values(file, 1, out var error));
            Assert.Equal(FmpError.BadSectorCount, error);
            Assert.Equal("", diag.ToString());
            Assert.NotNull(file.Map);

            Assert.Equal(new[] { "1:b=y" }, Values(file, 2, out error));
            Assert.Equal(FmpError.Ok, error);
        }

        [Fact]
        public void Test9AMapWalkThatHitsAParseFailureGivesTheDiagnosticsLineAndPartialResults()
        {
            var (file, _, blocks) = SplitTable();
            var diag = new System.IO.StringWriter { NewLine = "\n" };
            file.Diagnostics = diag;
            Assert.Equal(new[] { "1:A", "2:B" }, TableNames(file));
            var leaf = blocks[3]!;
            blocks[3] = new Block { Level = 0, PrevId = leaf.PrevId, NextId = leaf.NextId, Payload = Concat(leaf.Payload!, BadCode) };

            var partial = Values(file, 1, out var error);
            Assert.Equal(FmpError.UnrecognizedCode, error);
            Assert.Equal(new[] { "1:a=x", "2:a=z" }, partial);
            Assert.StartsWith(" **** UNRECOGNIZED CODE 0x41 @ [", diag.ToString());
            Assert.EndsWith("*****\nERROR processing block, reporting partial results...\n", diag.ToString());
            Assert.True(file.IsPartialParseKept(4));

            var lines = diag.ToString();
            Assert.Equal(partial, Values(file, 1, out error));
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(lines, diag.ToString());
        }

        [Fact]
        public void Test10TheKeyOrdersP0ThenP1IncludingValuesAbove2To31AndClampsP0To0x7FFFFFFF()
        {
            var pairs = new (long P0, long P1)[]
            {
                (0, 0), (0, 1), (0, 0x7FFFFFFF), (0, 0x80000000), (0, 0xFFFFFFFF), (1, 0), (3, 16), (3, 0x80000001),
                (129, 3), (129, 5), (130, 0), (0x2040407F, 0xFFFFFFFF), (0x7FFFFFFF, 0), (0x7FFFFFFF, 0xFFFFFFFF),
            };
            for (int i = 1; i < pairs.Length; i++)
                Assert.True(FmpFile.LeafKey(pairs[i - 1].P0, pairs[i - 1].P1) < FmpFile.LeafKey(pairs[i].P0, pairs[i].P1), pairs[i].ToString());

            Assert.Equal((3L << 32) | 16, FmpFile.LeafKey(3, 16));
            Assert.Equal(0xFFFFFFFFL, FmpFile.LeafKey(0, 0xFFFFFFFF));
            Assert.Equal(FmpFile.LeafKey(0, 0), FmpFile.LeafKey(-5, -1));
            Assert.Equal(FmpFile.LeafKey(1, 0xFFFFFFFF), FmpFile.LeafKey(1, 0x100000000));
            Assert.True(FmpFile.LeafKey(1, 0x100000000) < FmpFile.LeafKey(2, 0));
            Assert.Equal(FmpFile.LeafKey(0x7FFFFFFF, 0), FmpFile.LeafKey(0x80000000, 0));
            Assert.Equal(FmpFile.LeafKey(0x7FFFFFFF, 5), FmpFile.LeafKey(long.MaxValue, 5));
            Assert.Equal(long.MaxValue, FmpFile.LeafKey(0xFFFFFFFF, 0xFFFFFFFF));
            Assert.True(FmpFile.LeafKey(0x80000000, 0) > FmpFile.LeafKey(0x7FFFFFFE, 0xFFFFFFFF));
        }

        // The table node [3][16][5][128 + n] with a name masked as Open's files are.
        private static byte[] MaskedTableDef(int n, string name)
        {
            var masked = Encoding.ASCII.GetBytes(name);
            for (int i = 0; i < masked.Length; i++)
                masked[i] ^= 0x5A;
            return Concat(Push3, PushValue(16), Push5, PushTable(n), new byte[] { 0x06, 0x10, (byte)masked.Length }, masked, Pop, Pop, Pop, Pop);
        }

        [Fact]
        public void Test11AStreamTruncatedAtALeafOutsideTheListTablesRangeGivesOkFromTheMapAndBadSectorCountFromTheFullWalk()
        {
            // Leaf 4 sits under table 1's node with no pop to level 0, so its range is (129, 0)..(129, 5).
            var image = FmpFileTests.LeafImage(
                (0, 3, MaskedTableDef(1, "T")),
                (2, 4, TableLeaf(1, "a", 1, "x")),
                (3, 0, OpenRow(1, 2, Value(1, "z"))));
            var stream = new System.IO.MemoryStream();
            stream.Write(image, 0, image.Length);
            using var file = FmpFile.Open(stream);
            Assert.Equal(new[] { "1:T" }, TableNames(file));
            Assert.Equal(FmpFile.LeafKey(129, 0), file.Map!.MinKey[2]);
            stream.SetLength(image.Length - 100);

            Assert.Equal(new[] { "1:T" }, TableNames(file));
            Assert.Equal(FmpError.BadSectorCount, file.ProcessBlocks(null, c => ChunkStatus.Next));
        }

        [Fact]
        public void Test12ALeafWhoseMinimumKeyEqualsKeyHiIsRead()
        {
            var (file, _, _) = MapChain(Concat(TableDef(1, "A"), TableDef(2, "B")), TableLeaf(1, "a", 1, "x"), TableLeaf(2, "b", 1, "y"));
            Assert.Equal(FmpError.Ok, Build(file));
            Assert.Equal(FmpFile.LeafKey(129, 5), file.Map!.MaxKey[1]);
            Assert.Equal(FmpFile.LeafKey(130, 0), file.Map.MinKey[2]);

            var seen = new List<int>();
            Assert.Equal(FmpError.Ok, file.ProcessBlocks(b => { seen.Add(b.ThisId); return true; }, c => ChunkStatus.Next, FmpFile.LeafKey(129, 6), FmpFile.LeafKey(130, 0)));
            Assert.Equal(new[] { 4 }, seen);
        }

        [Fact]
        public void Test13AnUnrangedWalkLeavesNoMapAfterOpenOrAFullWalkAndARangedWalkBuildsIt()
        {
            // Both leaves hold only [2], so the locale walk at Open runs the whole chain and ends with Ok.
            var only2 = Concat(new byte[] { 0x20, 0x02 }, Pop);
            using var file = FmpFile.Open(new System.IO.MemoryStream(FmpFileTests.LeafImage((0, 3, only2), (2, 0, only2))));
            Assert.Null(file.Map);
            Assert.Equal(FmpError.Ok, file.ProcessBlocks(null, c => ChunkStatus.Next));
            Assert.Null(file.Map);
            Assert.Empty(file.ListTables());
            Assert.Equal(2, file.Map!.Count);
        }

        [Fact]
        public void Test13AnUnrangedWalkNeverKeepsAMapWhetherItCompletesOrFails()
        {
            var (file, source, _) = TwoTables();
            Assert.Equal(FmpError.Ok, file.ProcessBlocks(null, c => ChunkStatus.Next));
            Assert.Null(file.Map);
            var before = Reads(source);
            Assert.Equal(FmpError.Ok, file.ProcessBlocks(null, c => ChunkStatus.Next));
            Assert.Null(file.Map);
            Assert.Equal(new[] { 2, 3, 4, 5, 6 }, ReadSince(source, before));

            (file, _, _) = MapChain(TableDef(1, "A"), BadCode);
            Assert.Equal(FmpError.UnrecognizedCode, file.ProcessBlocks(null, c => ChunkStatus.Next));
            Assert.Equal(FmpError.UnrecognizedCode, file.ProcessBlocks(null, c => ChunkStatus.Next));
            Assert.Null(file.Map);
            Assert.Equal(FmpError.UnrecognizedCode, Build(file));
            Assert.Null(file.Map);
        }

        [Fact]
        public void Test10TryChunkKeyTakesPath0AndPath1OfTheStampedPath()
        {
            static ChunkContext At(int level, params byte[][] entries)
            {
                var path = new List<ByteSlice?>();
                foreach (var e in entries)
                    path.Add(new ByteSlice(e, 0, e.Length));
                return new ChunkContext(default, path, level, 0);
            }

            Assert.False(FmpFile.TryChunkKey(At(0, new byte[] { 3 }), out _));
            Assert.True(FmpFile.TryChunkKey(At(1, new byte[] { 3 }, new byte[] { 16 }), out long key));
            Assert.Equal(FmpFile.LeafKey(3, 0), key);
            Assert.True(FmpFile.TryChunkKey(At(2, new byte[] { 3 }, new byte[] { 16 }), out key));
            Assert.Equal(FmpFile.LeafKey(3, 16), key);
            Assert.True(FmpFile.TryChunkKey(At(4, new byte[] { 0x80, 0x01 }, new byte[] { 5 }, new byte[] { 7 }, new byte[] { 9 }), out key));
            Assert.Equal(FmpFile.LeafKey(129, 5), key);
            Assert.True(FmpFile.TryChunkKey(At(2, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }), out key));
            Assert.Equal(FmpFile.LeafKey(0x2040407F, 0x2040407F), key);
            Assert.True(FmpFile.TryChunkKey(new ChunkContext(default, new List<ByteSlice?> { null }, 1, 0), out key));
            Assert.Equal(FmpFile.LeafKey(0, 0), key);
        }
    }
}
