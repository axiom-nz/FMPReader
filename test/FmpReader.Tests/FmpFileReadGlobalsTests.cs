using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;
using static FmpReader.Tests.FmpFileReadValuesTests;

namespace FmpReader.Tests
{
    public class FmpFileReadGlobalsTests
    {
        internal static readonly byte[] Push8 = { 0x20, 0x08 };

        // A 26-byte key 2 record of the given kind, type, storage flags and repetitions.
        internal static byte[] Definition(FmpColumnType type, int flags, int repetitions = 1, int kind = 1)
        {
            var record = new byte[26];
            record[0] = (byte)kind;
            record[1] = (byte)type;
            record[9] = (byte)flags;
            record[19] = 1;
            record[24] = (byte)(repetitions >> 8);
            record[25] = (byte)repetitions;
            return record;
        }

        // Pushes column index c: one byte below 128, otherwise the two-byte path value 0x80 + ((b0 & 0x7F) << 8) + b1.
        internal static byte[] PushColumn(int c) => c < 128 ? PushValue(c) : new byte[] { 0x28, (byte)((c - 0x80) >> 8), (byte)(c - 0x80) };

        // The column metadata node [128 + t][3][5][c] with an inline name and a key 2 definition, popped back to level 0.
        internal static byte[] DefinedColumn(int t, int c, string name, FmpColumnType type, int flags, int repetitions = 1) =>
            Concat(PushTable(t), Push3, Push5, PushColumn(c), new byte[] { 0x06, 0x10, (byte)name.Length }, Encoding.ASCII.GetBytes(name),
                new byte[] { 0x06, 0x02, 26 }, Definition(type, flags, repetitions), Pop, Pop, Pop, Pop);

        // A global column: byte 9 bit 0x01 set.
        internal static byte[] GlobalColumn(int t, int c, string name, FmpColumnType type = FmpColumnType.Text, int repetitions = 1) =>
            DefinedColumn(t, c, name, type, 0x01, repetitions);

        // A column with a definition and no name, so its Index stays 0.
        private static byte[] NamelessGlobalColumn(int t, int c) =>
            Concat(PushTable(t), Push3, Push5, PushValue(c), new byte[] { 0x06, 0x02, 26 }, Definition(FmpColumnType.Text, 0x01), Pop, Pop, Pop, Pop);

        // The global store [128 + t][8] (level 2) holding chunks, popped back to level 0.
        internal static byte[] Globals(int t, params byte[][] chunks) => Concat(PushTable(t), Push8, Concat(chunks), Pop, Pop);

        // The long global value node [128 + t][8][c] (level 3) holding chunks, popped back to level 0.
        internal static byte[] LongGlobal(int t, byte[] pushColumn, params byte[][] chunks) =>
            Concat(PushTable(t), Push8, pushColumn, Concat(chunks), Pop, Pop, Pop);

        // A FIELD_REF_SIMPLE with key 0 holding raw bytes, the length header of a long value.
        internal static byte[] Key0(params byte[] data) => Concat(new byte[] { 0x06, 0x00, (byte)data.Length }, data);

        private static List<(string Column, int Repetition, FmpValue Value)> Read(FmpFile file, int t, out FmpError error)
        {
            error = file.TryReadGlobals(Table(t), out var globals);
            return globals.Select(g => (g.Column.Name, g.Repetition, g.Value)).ToList();
        }

        private static List<(string Column, int Repetition, string Text)> ReadText(FmpFile file, int t, out FmpError error) =>
            Read(file, t, out error).Select(g => (g.Column, g.Repetition, g.Value.Text)).ToList();

        private static string FixturePath(string relative) => Path.Combine(AppContext.BaseDirectory, "fixtures", relative);

        [Fact]
        public void DynamicFieldsGivesTheGlobalOfFieldValuesAsThatDecimal()
        {
            using var file = FmpFile.Open(FixturePath(Path.Combine("fp7", "Dynamic_Fields.fp7")));
            var table = file.ListTables().Single(t => t.Name == "Field_Values");
            var error = file.TryReadGlobals(table, out var globals);
            var global = Assert.Single(globals);
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(("gTrigger", 4, 1), (global.Column.Name, global.Column.Index, global.Repetition));
            Assert.True(global.Column.IsGlobal);
            Assert.Equal(".47767319297417998314", global.Value.Text);
            Assert.Equal((FmpColumnType.Number, FmpValueStatus.Converted), (global.Value.Type, global.Value.Status));
            Assert.Equal(0.47767319297417998314m, global.Value.Number);
            Assert.Equal(20, global.Value.Number!.Value.Scale);
        }

        // Every fixture with the global values each table holds under [8], as (table index, column name, text).
        public static readonly TheoryData<string, string> FixtureGlobals = new TheoryData<string, string>
        {
            { "fmp12/Charts.fmp12", "" },
            { "fmp12/FMburgh_2012_11_07_Database.fmp12", "" },
            { "fmp12/PortableCode39-2.fmp12", "" },
            { "fmp12/Standards-unshuffled.fmp12", "" },
            { "fmp12/Standards.fmp12", "" },
            { "fp7/data-unshuffled.fp7", "" },
            { "fp7/data.fp7", "2 _CurrentPortalRow_N 10" },
            { "fp7/Dynamic_Fields.fp7", "3 gRefreshBit 1|5 gTrigger .47767319297417998314" },
            { "fp7/interface.fp7", "2 _ID_L 1|2 _PortalRow_N 10" },
            { "fp7/OpenWaiverDayForm.fp7", "" },
            { "fp7/Standards.fp7", "" },
        };

        // Every fixture's relative path.
        public static TheoryData<string> FixtureNames
        {
            get
            {
                var names = new TheoryData<string>();
                foreach (var row in FixtureGlobals)
                    names.Add((string)row[0]);
                return names;
            }
        }

        [Theory]
        [MemberData(nameof(FixtureGlobals))]
        public void EveryFixtureGivesItsStoredGlobalsAndEachIsAGlobalColumnAtRepetition1(string fixture, string expected)
        {
            using var file = FmpFile.Open(FixturePath(fixture));
            var found = new List<string>();
            foreach (var table in file.ListTables())
            {
                file.TryReadGlobals(table, out var globals);
                foreach (var global in globals)
                {
                    Assert.True(global.Column.IsGlobal);
                    Assert.Equal(1, global.Repetition);
                    found.Add($"{table.Index} {global.Column.Name} {global.Value.Text}");
                }
            }
            Assert.Equal(expected, string.Join("|", found));
        }

        // Every value ReadValues delivers for the fixture, as a line per value.
        private static List<string> AllValues(FmpFile file)
        {
            var lines = new List<string>();
            foreach (var table in file.ListTables())
            {
                var error = file.ReadValues(table, cell =>
                {
                    lines.Add($"{table.Index} {cell.Row} {cell.RecordId} {cell.Column.Index} {cell.Repetition} {cell.Value.Type} {cell.Value.Status} {cell.Value.Text}");
                    return true;
                });
                lines.Add($"{table.Index} {error}");
            }
            return lines;
        }

        [Theory]
        [MemberData(nameof(FixtureNames))]
        public void ReadValuesDeliversTheSameValuesWhetherOrNotReadGlobalsRanFirst(string fixture)
        {
            using var plain = FmpFile.Open(FixturePath(fixture));
            using var globalsFirst = FmpFile.Open(FixturePath(fixture));
            foreach (var table in globalsFirst.ListTables())
                globalsFirst.ReadGlobals(table);
            Assert.Equal(AllValues(plain), AllValues(globalsFirst));
        }

        [Fact]
        public void ASimpleGlobalIsTypedByItsColumnInTheFileLocale()
        {
            var file = Chain((0, 0, Concat(
                GlobalColumn(1, 1, "N", FmpColumnType.Number), GlobalColumn(1, 2, "D", FmpColumnType.Date), GlobalColumn(1, 3, "B", FmpColumnType.Number),
                Globals(1, Value(1, "1.234,5"), Value(2, "17.01.2005"), Value(3, " ")))));
            file.Locale = new FmpLocale(FmpDateOrder.DayMonthYear, ',', '.', '.', ':', "AM", "PM", "\u20AC");
            var globals = Read(file, 1, out var error);
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(3, globals.Count);
            Assert.Equal(("N", 1, FmpValueStatus.Converted, (object?)1234.5m), (globals[0].Column, globals[0].Repetition, globals[0].Value.Status, globals[0].Value.ToObject()));
            Assert.Equal(("D", new DateTime(2005, 1, 17)), (globals[1].Column, globals[1].Value.DateTime));
            Assert.Equal(("B", FmpValueStatus.Blank, " "), (globals[2].Column, globals[2].Value.Status, globals[2].Value.Text));
        }

        [Theory]
        [InlineData(FmpNumberParsing.Strict, FmpValueStatus.Unconverted, null)]
        [InlineData(FmpNumberParsing.FileMakerDigits, FmpValueStatus.Extracted, 12)]
        public void TheFilesNumberParsingTypesGlobals(FmpNumberParsing numberParsing, FmpValueStatus status, int? number)
        {
            var file = Chain((0, 0, Concat(GlobalColumn(1, 1, "N", FmpColumnType.Number), Globals(1, Value(1, "12 kg")))));
            file.NumberParsing = numberParsing;
            var value = Assert.Single(Read(file, 1, out _)).Value;
            Assert.Equal((status, number, "12 kg"), (value.Status, (int?)value.Number, value.Text));
        }

        [Theory]
        [InlineData(false, " a\tb")]
        [InlineData(true, "a b")]
        public void GlobalsAreDecodedInTheFilesTextMode(bool compat, string expected)
        {
            var file = Chain((0, 0, Concat(GlobalColumn(1, 1, "G"), Globals(1, Value(1, " a\tb")))));
            file.FmptoolsCompatibleText = compat;
            Assert.Equal(("G", 1, expected), Assert.Single(ReadText(file, 1, out _)));
        }

        [Fact]
        public void SegmentsDirectlyUnderTheStoreAreCompleteValuesKeyedByTheirIndex()
        {
            var file = Chain((0, 0, Concat(
                GlobalColumn(1, 1, "A"), GlobalColumn(1, 2, "B", repetitions: 3),
                Globals(1, Segment(1, "one"), Segment(1, "two"), Segment2(2, 3, "b3")))));
            Assert.Equal(new[] { ("A", 1, "one"), ("A", 1, "two"), ("B", 3, "b3") }, ReadText(file, 1, out var error).ToArray());
            Assert.Equal(FmpError.Ok, error);
        }

        [Fact]
        public void RepetitionKeyedGlobalsAreDeliveredOncePerRepetitionInFileOrder()
        {
            var file = Chain((0, 0, Concat(
                GlobalColumn(1, 1, "R", FmpColumnType.Number, repetitions: 3), GlobalColumn(1, 2, "S"),
                Globals(1, Value(1, "1"), Rep(1, 3, "3"), Rep(1, 2, "2"), Value(2, "s")))));
            var globals = Read(file, 1, out _);
            Assert.Equal(new[] { ("R", 1, "1"), ("R", 3, "3"), ("R", 2, "2"), ("S", 1, "s") }, globals.Select(g => (g.Column, g.Repetition, g.Value.Text)).ToArray());
            Assert.Equal(3m, globals[1].Value.Number);
        }

        [Fact]
        public void ALongGlobalJoinsItsSegmentsAndTailAndSkipsTheKey0LengthHeader()
        {
            var file = Chain((0, 0, Concat(
                GlobalColumn(1, 1, "L"), GlobalColumn(1, 2, "M"),
                LongGlobal(1, PushValue(1), Key0(0, 0, 0, 9, 0, 0, 0, 7, 0, 0, 0, 4), Segment(1, "Lo"), Segment(2, "ng"), Value(6, " tail")),
                LongGlobal(1, PushValue(2), Key0(0, 0, 0, 3, 0, 0, 0, 3), Value(1, "ref")))));
            Assert.Equal(new[] { ("L", 1, "Long tail"), ("M", 1, "ref") }, ReadText(file, 1, out var error).ToArray());
            Assert.Equal(FmpError.Ok, error);
        }

        [Fact]
        public void ALongGlobalUnderARepetitionKeyCarriesThatRepetition()
        {
            var file = Chain((0, 0, Concat(
                GlobalColumn(1, 1, "R", repetitions: 2),
                LongGlobal(1, PushRepetition(1, 2), Segment(1, "a"), Segment(2, "b")),
                LongGlobal(1, PushRepetition(1, 1), Segment(1, "c")))));
            Assert.Equal(new[] { ("R", 2, "ab"), ("R", 1, "c") }, ReadText(file, 1, out _).ToArray());
        }

        [Fact]
        public void AContainerGlobalIsUnconvertedAndKeepsItsReferenceText()
        {
            var file = Chain((0, 0, Concat(
                GlobalColumn(1, 1, "C", FmpColumnType.Container),
                LongGlobal(1, PushValue(1), Key0(0, 0, 0, 5, 0, 0, 0, 3), Value(1, "1A2B3")))));
            var global = Assert.Single(Read(file, 1, out _));
            Assert.Equal((FmpColumnType.Container, FmpValueStatus.Unconverted, "1A2B3", (object?)"1A2B3"),
                (global.Value.Type, global.Value.Status, global.Value.Text, global.Value.ToObject()));
        }

        [Fact]
        public void ValuesOfColumnsThatAreNotGlobalOrHaveNoNameAreIgnored()
        {
            var file = Chain((0, 0, Concat(
                DefinedColumn(1, 1, "Plain", FmpColumnType.Text, 0), Column(1, 2, "NoDefinition"), NamelessGlobalColumn(1, 3), GlobalColumn(1, 4, "G"),
                Globals(1, Value(1, "p"), Value(2, "n"), Value(3, "x"), Value(4, "g"), Value(9, "past the columns")),
                LongGlobal(1, PushValue(1), Segment(1, "long p")))));
            Assert.Equal(new[] { ("G", 1, "g") }, ReadText(file, 1, out _).ToArray());
        }

        [Fact]
        public void DepthsSeparateTheGlobalStoreFromRecordsAndDeeperNodes()
        {
            var file = Chain((0, 0, Concat(
                GlobalColumn(1, 1, "G"),
                Row(1, 1, Value(1, "record")),
                Concat(PushTable(1), Push5, Value(1, "under [5]"), Pop, Pop),
                Concat(PushTable(1), Push8, PushValue(1), PushValue(255), Value(1, "style"), Segment(1, "style"), Pop, Pop, Pop, Pop),
                Concat(PushTable(1), Push8, PushValue(1), PushValue(1), Value(1, "deeper"), Segment(1, "deeper"), Pop, Pop, Pop, Pop),
                Concat(PushTable(1), Push3, Value(1, "under [3]"), Pop, Pop),
                Globals(1, Value(1, "global")),
                Concat(PushTable(1), PushValue(9), Value(1, "under [9]"), Pop, Pop))));
            Assert.Equal(new[] { ("G", 1, "global") }, ReadText(file, 1, out _).ToArray());

            var records = new List<string>();
            file.ReadValues(Table(1), cell =>
            {
                records.Add(cell.Value.Text);
                return true;
            });
            Assert.Equal(new[] { "record" }, records.ToArray());
        }

        [Fact]
        public void OnlyTheTargetTablesStoreIsRead()
        {
            var file = Chain((0, 0, Concat(
                GlobalColumn(1, 1, "One"), Globals(1, Value(1, "t1")),
                GlobalColumn(2, 1, "Two"), Globals(2, Value(1, "t2")))));
            Assert.Equal(new[] { ("One", 1, "t1") }, ReadText(file, 1, out _).ToArray());
            Assert.Equal(new[] { ("Two", 1, "t2") }, ReadText(file, 2, out _).ToArray());
            Assert.Empty(ReadText(file, 3, out var error));
            Assert.Equal(FmpError.Ok, error);
        }

        [Fact]
        public void AParseErrorReturnsThePartialListAndTheCode()
        {
            var leaf1 = Concat(GlobalColumn(1, 1, "A"), GlobalColumn(1, 2, "B"), Globals(1, Value(1, "a")));
            var leaf2 = Concat(PushTable(1), Push8, Value(2, "b"), new byte[] { 0x41 }, Value(1, "never"));
            var file = Chain((0, 3, leaf1), (2, 0, leaf2));
            var diag = new StringWriter { NewLine = "\n" };
            file.Diagnostics = diag;
            Assert.Equal(new[] { ("A", 1, "a"), ("B", 1, "b") }, ReadText(file, 1, out var error).ToArray());
            Assert.Equal(FmpError.UnrecognizedCode, error);
            Assert.EndsWith("ERROR processing block, reporting partial results...\n", diag.ToString());
        }

        [Fact]
        public void ReadGlobalsThrowsTheCodeWhereTryReadGlobalsReturnsThePartialList()
        {
            FmpFile Failing() => Chain(
                (0, 3, Concat(GlobalColumn(1, 1, "A"), GlobalColumn(1, 2, "B"), Globals(1, Value(1, "a")))),
                (2, 0, Concat(PushTable(1), Push8, Value(2, "b"), new byte[] { 0x41 }, Value(1, "never"))));
            var e = Assert.Throws<FmpException>(() => Failing().ReadGlobals(Table(1)));
            Assert.Equal(FmpError.UnrecognizedCode, e.Code);
            var error = Failing().TryReadGlobals(Table(1), out var globals);
            Assert.Equal(FmpError.UnrecognizedCode, error);
            Assert.Equal(new[] { ("A", 1, "a"), ("B", 1, "b") }, globals.Select(g => (g.Column.Name, g.Repetition, g.Value.Text)).ToArray());
        }

        [Fact]
        public void ReadGlobalsAndTryReadGlobalsAgreeOnACleanWalk()
        {
            var payload = Concat(GlobalColumn(1, 1, "A"), Globals(1, Value(1, "a")));
            Assert.Equal(FmpError.Ok, Chain((0, 0, payload)).TryReadGlobals(Table(1), out var tried));
            var thrown = Chain((0, 0, payload)).ReadGlobals(Table(1));
            Assert.Equal(tried.Select(g => (g.Column.Index, g.Repetition, g.Value.Text)), thrown.Select(g => (g.Column.Index, g.Repetition, g.Value.Text)));
        }

        // Three leaves of table 1: leaf 2 fails after row 2, and leaf 3 holds row 3 and the global store.
        private static FmpFile FailingChain()
        {
            var leaf1 = Concat(Column(1, 1, "A"), GlobalColumn(1, 2, "G"), Row(1, 1, Value(1, "r1")));
            var leaf2 = Concat(Row(1, 2, Value(1, "r2")), PushTable(1), Push5, PushValue(3), new byte[] { 0x41 });
            var leaf3 = Concat(Row(1, 3, Value(1, "r3")), Globals(1, Value(2, "g")));
            return Chain((0, 3, leaf1), (2, 4, leaf2), (3, 0, leaf3));
        }

        private static (string Values, FmpError Error) RecordValues(FmpFile file)
        {
            var texts = new List<string>();
            var error = file.ReadValues(Table(1), cell =>
            {
                texts.Add(cell.Value.Text);
                return true;
            });
            return (string.Join(",", texts), error);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void B1ReadGlobalsKeepsTheFailedLeafForReadValuesLikeAnyWalk(bool compat)
        {
            Assert.Equal(("r1,r2", FmpError.UnrecognizedCode), RecordValues(FailingChain()));

            var file = FailingChain();
            file.FmptoolsCompatibleText = compat;
            Assert.Empty(ReadText(file, 1, out var error));
            Assert.Equal(FmpError.UnrecognizedCode, error);
            Assert.True(file.IsPartialParseKept(3));
            // Compat mode passes the kept leaf with its partial chunks; faithful mode stops there again.
            Assert.Equal(compat ? ("r1,r2,r3", FmpError.Ok) : ("r1,r2", FmpError.UnrecognizedCode), RecordValues(file));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void B1ReadGlobalsAfterReadValuesSeesTheLeafThatWalkKept(bool compat)
        {
            var fresh = FailingChain();
            Assert.Empty(ReadText(fresh, 1, out var freshError));
            Assert.Equal(FmpError.UnrecognizedCode, freshError);

            var file = FailingChain();
            file.FmptoolsCompatibleText = compat;
            Assert.Equal(("r1,r2", FmpError.UnrecognizedCode), RecordValues(file));
            var globals = ReadText(file, 1, out var error).ToArray();
            if (compat)
            {
                Assert.Equal(new[] { ("G", 1, "g") }, globals);
                Assert.Equal(FmpError.Ok, error);
            }
            else
            {
                Assert.Empty(globals);
                Assert.Equal(FmpError.UnrecognizedCode, error);
            }
        }

        [Fact]
        public void TheWalkEndsAtTheFirstNodeAfterTheGlobalStoreWithoutParsingLaterBlocks()
        {
            var leaf1 = Concat(GlobalColumn(1, 1, "G"), Globals(1, Value(1, "g")),
                Concat(PushTable(1), PushValue(31), Value(1, "blob"), Pop, Pop));
            var leaf2 = Concat(PushTable(1), PushValue(31), new byte[] { 0x41 });
            var file = Chain((0, 3, leaf1), (2, 0, leaf2));
            var diag = new StringWriter();
            file.Diagnostics = diag;
            Assert.Equal(new[] { ("G", 1, "g") }, ReadText(file, 1, out var error).ToArray());
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal("", diag.ToString());
            Assert.Equal(0, ((ArrayBlockSource)file.BlockSource!).Reads(3));
        }

        [Fact]
        public void AOneByteKey252UnderTheStoreIsDeliveredToColumn252()
        {
            var file = Chain((0, 0, Concat(GlobalColumn(1, 252, "G252"), Globals(1, Value(252, "x")))));
            var global = Assert.Single(file.ReadGlobals(Table(1)));
            Assert.Equal((252, 1, "x"), (global.Column.Index, global.Repetition, global.Value.Text));
        }

        [Fact]
        public void ATwoByteKeyWithinTheColumnCountIsAColumnNotARepetition()
        {
            // Key 0x80 + (1 << 8) + 6 is 390: column 390 in a 400-column table, not repetition 6 of column 1.
            var file = Chain((0, 0, Concat(
                GlobalColumn(1, 1, "R", repetitions: 10), GlobalColumn(1, 390, "C390"), DefinedColumn(1, 400, "Last", FmpColumnType.Text, 0),
                Globals(1, Rep(1, 6, "k")))));
            var global = Assert.Single(file.ReadGlobals(Table(1)));
            Assert.Equal((390, 1, "k"), (global.Column.Index, global.Repetition, global.Value.Text));
        }

        [Fact]
        public void RepeatingContainerGlobalsInTheLongFormAndTwoByteKeysCarryEachRepetition()
        {
            var file = Chain((0, 0, Concat(
                GlobalColumn(1, 3, "Pics", FmpColumnType.Container, repetitions: 81),
                GlobalColumn(1, 84, "Codes", repetitions: 5), DefinedColumn(1, 100, "Last", FmpColumnType.Text, 0),
                Globals(1, Rep(84, 2, "b"), Rep(84, 4, "d")),
                LongGlobal(1, PushRepetition(3, 1), Key0(0, 0, 0, 2, 0, 0, 0, 3), Value(1, "A1")),
                LongGlobal(1, PushRepetition(3, 2), Key0(0, 0, 0, 2, 0, 0, 0, 3), Value(1, "A2")),
                LongGlobal(1, PushRepetition(3, 81), Key0(0, 0, 0, 3, 0, 0, 0, 3), Value(1, "A81")))));
            var error = file.TryReadGlobals(Table(1), out var globals);
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(new[] { (84, 2, "b"), (84, 4, "d"), (3, 1, "A1"), (3, 2, "A2"), (3, 81, "A81") },
                globals.Select(g => (g.Column.Index, g.Repetition, g.Value.Text)).ToArray());
            Assert.All(globals.Skip(2), g => Assert.Equal(FmpValueStatus.Unconverted, g.Value.Status));
        }

        [Fact]
        public void RepetitionsAboveOneOfANonGlobalColumnAreIgnoredBesideAKeptGlobalRepetition()
        {
            var file = Chain((0, 0, Concat(
                DefinedColumn(1, 1, "Stale", FmpColumnType.Container, 0), GlobalColumn(1, 2, "G", repetitions: 5),
                Globals(1, Rep(1, 5, "short stale"), Rep(2, 5, "kept")),
                LongGlobal(1, PushRepetition(1, 5), Key0(0, 0, 0, 4, 0, 0, 0, 3), Value(1, "long")),
                LongGlobal(1, PushRepetition(2, 4), Key0(0, 0, 0, 4, 0, 0, 0, 3), Value(1, "long")))));
            Assert.Equal(new[] { ("G", 5, "kept"), ("G", 4, "long") }, ReadText(file, 1, out var error).ToArray());
            Assert.Equal(FmpError.Ok, error);
        }

        [Fact]
        public void ALongFormRightAfterAShortValueOfTheSameRepetitionJoinsIt()
        {
            var file = Chain((0, 0, Concat(
                GlobalColumn(1, 1, "G"),
                Globals(1, Value(1, "a")),
                LongGlobal(1, PushValue(1), Segment(1, "b")))));
            Assert.Equal(new[] { ("G", 1, "ab") }, ReadText(file, 1, out _).ToArray());
        }

        [Fact]
        public void NullTableThrowsBeforeAnyWalk()
        {
            var file = Chain((0, 0, new byte[] { 0x41 }));
            var diag = new StringWriter();
            file.Diagnostics = diag;
            var e = Assert.Throws<ArgumentNullException>(() => file.ReadGlobals(null!));
            Assert.Equal("table", e.ParamName);
            Assert.Equal("", diag.ToString());
        }

        [Fact]
        public void TryReadGlobalsWithANullTableThrowsBeforeAnyWalk()
        {
            var file = Chain((0, 0, new byte[] { 0x41 }));
            var diag = new StringWriter();
            file.Diagnostics = diag;
            Assert.Equal("table", Assert.Throws<ArgumentNullException>(() => file.TryReadGlobals(null!, out _)).ParamName);
            Assert.Equal("", diag.ToString());
        }
    }
}
