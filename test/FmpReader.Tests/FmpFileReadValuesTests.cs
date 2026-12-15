using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace FmpReader.Tests
{
    public class FmpFileReadValuesTests
    {
        internal static readonly byte[] Push3 = { 0x20, 0x03 };
        internal static readonly byte[] Push5 = { 0x20, 0x05 };
        internal static readonly byte[] Pop = { 0x40 };

        // A FIELD_REF_SIMPLE with key 17 at level 1; it lets the handler see the table node pushed above it.
        private static readonly byte[] Key17 = { 0x06, 0x11, 0x01, (byte)'x' };

        // Builds a leaf chain root + leaves, where leaves[i] is (prevId, nextId, payload); ids start at 2.
        internal static FmpFile Chain(params (int Prev, int Next, byte[] Payload)[] leaves)
        {
            var blocks = new Block[leaves.Length + 1];
            blocks[0] = new Block { Level = 2 };
            for (int i = 0; i < leaves.Length; i++)
                blocks[i + 1] = new Block { Level = 0, PrevId = leaves[i].Prev, NextId = leaves[i].Next, Payload = leaves[i].Payload };
            return new FmpFile { Header = new Header { VersionNum = 12 }, BlockSource = new ArrayBlockSource(blocks) };
        }

        internal static byte[] Concat(params byte[][] parts)
        {
            var result = new List<byte>();
            foreach (var part in parts)
                result.AddRange(part);
            return result.ToArray();
        }

        private static byte[] Masked(string s, byte mask)
        {
            var bytes = new byte[s.Length];
            for (int i = 0; i < s.Length; i++)
                bytes[i] = (byte)(s[i] ^ mask);
            return bytes;
        }

        // Pushes the two-byte path value 128 + t, the node of table t.
        internal static byte[] PushTable(int t) => new byte[] { 0x28, 0x80, (byte)t };

        // Pushes the one-byte path value v (v != 0xFE).
        internal static byte[] PushValue(int v) => new byte[] { 0x20, (byte)v };

        // A FIELD_REF_SIMPLE with key 16 and the name inline.
        private static byte[] InlineName(string s, byte mask = 0) => Concat(new byte[] { 0x06, 0x10, (byte)s.Length }, Masked(s, mask));

        // The column metadata node [128 + t][3][5][c] holding an inline name, popped back to level 0.
        internal static byte[] Column(int t, int c, string name, byte mask = 0) =>
            Concat(PushTable(t), Push3, Push5, PushValue(c), InlineName(name, mask), Pop, Pop, Pop, Pop);

        // A 26-byte key 2 record of the given kind, type and storage flags.
        private static byte[] Definition(int kind, FmpColumnType type, int flags)
        {
            var record = new byte[26];
            record[0] = (byte)kind;
            record[1] = (byte)type;
            record[9] = (byte)flags;
            record[19] = 1;
            record[25] = 1;
            return record;
        }

        // A column metadata node with a name and a key 2 field definition.
        private static byte[] TypedColumn(int t, int c, string name, FmpColumnType type, int kind = 1, int flags = 0) =>
            Concat(PushTable(t), Push3, Push5, PushValue(c), InlineName(name), new byte[] { 0x06, 0x02, 26 }, Definition(kind, type, flags), Pop, Pop, Pop, Pop);

        // A FIELD_REF_SIMPLE with the 1-byte key col (KeyLength 1).
        internal static byte[] Value(int col, string s, byte mask = 0) => Concat(new byte[] { 0x06, (byte)col, (byte)s.Length }, Masked(s, mask));

        // A FIELD_REF_SIMPLE with the 2-byte key 0x80 + (col << 8) + rep (KeyLength 2).
        internal static byte[] Rep(int col, int rep, string s) => Concat(new byte[] { 0x0E, (byte)col, (byte)rep, (byte)s.Length }, Masked(s, 0));

        // A DATA_SEGMENT with the 1-byte index seg.
        internal static byte[] Segment(int seg, string s) => Concat(new byte[] { 0x07, (byte)seg, 0x00, (byte)s.Length }, Masked(s, 0));

        // A DATA_SEGMENT with the 2-byte index 0x80 + (col << 8) + rep.
        internal static byte[] Segment2(int col, int rep, string s) => Concat(new byte[] { 0x0F, (byte)col, (byte)rep, 0x00, (byte)s.Length }, Masked(s, 0));

        // The record node [128 + t][5][r] (level 3) holding chunks, popped back to level 0.
        internal static byte[] Row(int t, int r, params byte[][] chunks) =>
            Concat(PushTable(t), Push5, PushValue(r), Concat(chunks), Pop, Pop, Pop);

        // The long-value node [128 + t][5][r][c] (level 4) holding chunks, popped back to level 0.
        internal static byte[] LongValue(int t, int r, int c, params byte[][] chunks) =>
            Concat(PushTable(t), Push5, PushValue(r), PushValue(c), Concat(chunks), Pop, Pop, Pop, Pop);

        // Pushes the two-byte path value 0x80 + (col << 8) + rep, the long-value node of repetition rep of column col.
        internal static byte[] PushRepetition(int col, int rep) => new byte[] { 0x28, (byte)col, (byte)rep };

        // Pushes record id r in its 1-, 2- or 3-byte path form (r != 0xFE).
        internal static byte[] PushRecord(int r)
        {
            if (r < 0x80)
                return PushValue(r);
            if (r < 0x4080)
                return new byte[] { 0x28, (byte)(0x80 | ((r - 0x80) >> 8)), (byte)(r - 0x80) };
            int v = r - 0x4080;
            return new byte[] { 0x30, (byte)(0xC0 | (v >> 16)), (byte)(v >> 8), (byte)v };
        }

        // The record node [128 + t][5][r] with r in its path form, holding chunks, popped back to level 0.
        internal static byte[] RecordAt(int t, int r, params byte[][] chunks) =>
            Concat(PushTable(t), Push5, PushRecord(r), Concat(chunks), Pop, Pop, Pop);

        internal static FmpTable Table(int t) => new FmpTable { Index = t };

        private static List<(int Row, int RecordId, string Column, int Repetition, string Text)> Read(FmpFile file, int table, out FmpError error, bool status = true)
        {
            var values = new List<(int Row, int RecordId, string Column, int Repetition, string Text)>();
            error = file.ReadValues(Table(table), cell =>
            {
                values.Add((cell.Row, cell.RecordId, cell.Column.Name, cell.Repetition, cell.Value.Text));
                return status;
            });
            return values;
        }

        // Every delivered value of table t with its column name.
        private static List<(string Column, FmpValue Value)> ReadTyped(FmpFile file, FmpTable table)
        {
            var values = new List<(string Column, FmpValue Value)>();
            file.ReadValues(table, cell =>
            {
                values.Add((cell.Column.Name, cell.Value));
                return true;
            });
            return values;
        }

        private static void AssertValues(List<(int Row, int RecordId, string Column, int Repetition, string Text)> actual, params (int Row, int RecordId, string Column, int Repetition, string Text)[] expected)
        {
            Assert.Equal(expected, actual.ToArray());
        }

        private static ChunkContext PathChunk(int pathLevel, params byte[] pathValues)
        {
            var path = new List<ByteSlice?>();
            foreach (var v in pathValues)
                path.Add(new ByteSlice(new[] { v }, 0, 1));
            return new ChunkContext(default, Walk.OverPath(path), pathLevel, 0);
        }

        private static ValueAssembler Assembler() =>
            new ValueAssembler(1, new FmpFile(), cell => true);

        private static string FixturePath(string relative) => Path.Combine(AppContext.BaseDirectory, "fixtures", relative);

        [Theory]
        [InlineData(2L, 1, 3, 2, 1)]
        [InlineData(3L, 1, 3, 3, 1)]
        [InlineData(3L, 2, 3, 3, 1)]
        [InlineData(0x80L + (2 << 8) + 3, 2, 3, 2, 3)]
        [InlineData(0x80L + (2 << 8) + 0, 2, 3, 0, 1)]
        [InlineData(5L, 1, 3, 0, 1)]
        [InlineData(0x80L + (2 << 8) + 3, 1, 3, 0, 1)]
        [InlineData(0x80L + (4 << 8) + 1, 2, 3, 0, 1)]
        [InlineData(0L, 1, 3, 0, 1)]
        [InlineData(0x7FL, 2, 3, 0, 1)]
        [InlineData(643L, 2, 1000, 643, 1)]
        [InlineData(643L, 2, 643, 643, 1)]
        [InlineData(643L, 2, 642, 2, 3)]
        public void DecodeColumnKeyMatchesTheC(long key, int keyLen, int numColumns, int column, int repetition)
        {
            (int, int)? expected = column == 0 ? null : (column, repetition);
            Assert.Equal(expected, ValueAssembler.DecodeColumnKey(key, keyLen, numColumns));
        }

        // A key past the column count with a 1-byte length, a packed key whose column is out of range or whose repetition is 0, and key 0 name no column.
        [Theory]
        [InlineData(4L, 1, 3)]
        [InlineData(0x80L + (1 << 8) + 1, 1, 3)]
        [InlineData(0x80L + (4 << 8) + 1, 2, 3)]
        [InlineData(0x80L + (0 << 8) + 1, 2, 3)]
        [InlineData(0x80L + (1 << 8) + 0, 2, 3)]
        [InlineData(0L, 2, 3)]
        [InlineData(1L, 1, 0)]
        public void DecodeColumnKeyIsNullWhenTheKeyNamesNoColumn(long key, int keyLen, int numColumns)
        {
            Assert.Null(ValueAssembler.DecodeColumnKey(key, keyLen, numColumns));
        }

        [Theory]
        [InlineData((int)ChunkType.DataSegment, 0x0F, 2)]
        [InlineData((int)ChunkType.DataSegment, 0x07, 1)]
        [InlineData((int)ChunkType.FieldRefSimple, 0x09, 2)]
        [InlineData((int)ChunkType.FieldRefSimple, 0x0E, 2)]
        [InlineData((int)ChunkType.FieldRefSimple, 0x06, 1)]
        [InlineData((int)ChunkType.FieldRefSimple, 0x08, 1)]
        [InlineData((int)ChunkType.FieldRefSimple, 0x0F, 1)]
        public void KeyLengthCoversAllFourArms(int type, int code, int expected)
        {
            Assert.Equal(expected, new Chunk((ChunkType)type, (byte)code).KeyLength);
        }

        // An assembler over file holding one named column, with raw as its buffered repetition.
        private static ValueAssembler Buffered(FmpFile file, byte[] raw, int rawUsed, List<(int, int, int, string)> delivered)
        {
            var assembler = new ValueAssembler(1, file, cell =>
            {
                delivered.Add((cell.Row, cell.RecordId, cell.Repetition, cell.Value.Text));
                return true;
            });
            assembler.Columns.Items.Add(new FmpColumn { Index = 1 });
            assembler.LastColumn = 1;
            assembler.HaveValue = true;
            assembler.Raw = new ByteBuffer(raw.Length);
            new ByteSlice(raw, 0, raw.Length).CopyTo(assembler.Raw.Bytes!, 0);
            assembler.Raw.Length = rawUsed;
            return assembler;
        }

        [Fact]
        public void FlushSizesTheUtf8BufferAndResetsRaw()
        {
            var delivered = new List<(int, int, int, string)>();
            var assembler = Buffered(new FmpFile { Header = new Header { XorMask = 0x5A } }, Masked("hi", 0x5A), 2, delivered);
            assembler.CurrentRow = 3;
            assembler.LastRow = 7;
            assembler.LastRepetition = 2;
            Assert.True(assembler.Flush());
            // 2 * (4 * 2 + 1) bytes, as phase 1 sized it.
            Assert.Equal(18, assembler.Utf8.Capacity);
            Assert.Equal(2, assembler.Utf8.Length);
            Assert.Equal(0, assembler.Raw.Length);
            Assert.False(assembler.HaveValue);
            Assert.Equal(new[] { (3, 7, 2, "hi") }, delivered.ToArray());
        }

        [Fact]
        public void FlushPastTheArrayLimitThrowsOutOfMemoryDev009()
        {
            var assembler = Buffered(new FmpFile(), new byte[1], 0x20000000, new List<(int, int, int, string)>());
            Assert.Throws<OutOfMemoryException>(() => assembler.Flush());
            Assert.Null(assembler.Utf8.Bytes);
        }

        [Theory]
        [InlineData(0, 0, 1, 1, true)]
        [InlineData(0, 1, 1, 1, false)]
        [InlineData(3, 1, 2, 2, true)]
        [InlineData(3, 1, 2, 1, false)]
        [InlineData(2, 1, 2, 1, true)]
        [InlineData(2, 1, 2, 2, false)]
        [InlineData(2, 1, 3, 1, true)]
        public void IsLongValueComparesRowsAgainstTheLastField(int lastColumn, int lastRow, int columnIndex, int row, bool expected)
        {
            var assembler = Assembler();
            assembler.LastColumn = lastColumn;
            assembler.LastRow = lastRow;
            var chunk = PathChunk(4, 0x81, 5, (byte)row, (byte)columnIndex);
            Assert.Equal(expected, assembler.IsLongValue(chunk, columnIndex));
        }

        public static IEnumerable<object[]> FlushConditions => new[]
        {
            // A different field, with long-value segments so only the field term decides.
            new object[] { Concat(LongValue(1, 1, 1, Segment(1, "a")), LongValue(1, 1, 2, Segment(1, "b"))), new[] { (1, 1, "A", 1, "a"), (1, 1, "B", 1, "b") } },
            // A different row; the row term is implied by the long-value test, so this row also meets the complete-value term.
            new object[] { Concat(Row(1, 1, Value(1, "a")), Row(1, 2, Value(1, "b"))), new[] { (1, 1, "A", 1, "a"), (2, 2, "A", 1, "b") } },
            // Another repetition, with long-value segments so only the repetition term decides.
            new object[] { Concat(PushTable(1), Push5, PushValue(1), PushRepetition(1, 1), Segment(1, "a"), Pop, PushRepetition(1, 2), Segment(1, "b"), Pop, Pop, Pop, Pop), new[] { (1, 1, "A", 1, "a"), (1, 1, "A", 2, "b") } },
            // A second complete value of the same repetition.
            new object[] { Row(1, 1, Value(1, "a"), Value(1, "b")), new[] { (1, 1, "A", 1, "a"), (1, 1, "A", 1, "b") } },
            // A long-value segment extends the buffered repetition.
            new object[] { LongValue(1, 1, 1, Segment(1, "Lo"), Segment(2, "ng")), new[] { (1, 1, "A", 1, "Long") } },
        };

        // One row per flush condition, each over columns A and B of table 1.
        [Theory]
        [MemberData(nameof(FlushConditions))]
        public void FlushRuleDeliversTheBufferedRepetitionOnEachCondition(byte[] values, (int, int, string, int, string)[] expected)
        {
            var file = Chain((0, 0, Concat(Column(1, 1, "A"), Column(1, 2, "B"), values)));
            var actual = Read(file, 1, out var error);
            Assert.Equal(FmpError.Ok, error);
            AssertValues(actual, expected);
        }

        [Fact]
        public void DeliversOneRowOfTwoColumnsInOrderDecodedWithTheFileMask()
        {
            var payload = Concat(
                Column(1, 1, "A", 0x5A), Column(1, 2, "B", 0x5A),
                Row(1, 1, Value(1, "x", 0x5A), Value(2, "yz", 0x5A)));
            var file = Chain((0, 0, payload));
            file.Header = new Header { VersionNum = 12, XorMask = 0x5A };
            var values = Read(file, 1, out var error);
            Assert.Equal(FmpError.Ok, error);
            AssertValues(values, (1, 1, "A", 1, "x"), (1, 1, "B", 1, "yz"));
        }

        // A FIELD_REF_SIMPLE with the 1-byte key col and unmasked raw bytes.
        private static byte[] RawValue(int col, params byte[] raw) => Concat(new byte[] { 0x06, (byte)col, (byte)raw.Length }, raw);

        // Reads table 1 of file in the given text mode.
        private static List<(int Row, int RecordId, string Column, int Repetition, string Text)> ReadIn(FmpFile file, bool fmptoolsCompatible)
        {
            file.FmptoolsCompatibleText = fmptoolsCompatible;
            return Read(file, 1, out _);
        }

        [Fact]
        public void TextKeepsTabsLineBreaksAndLeadingSpacesOnlyInFaithfulModeB3B8()
        {
            string text = "  a\tb\rc\nd\r\ne";
            var file = Chain((0, 0, Concat(Column(1, 1, "A", 0x5A), Row(1, 1, Value(1, text, 0x5A)))));
            file.Header = new Header { VersionNum = 12, XorMask = 0x5A };
            AssertValues(ReadIn(file, false), (1, 1, "A", 1, text));
            AssertValues(ReadIn(file, true), (1, 1, "A", 1, "a b\nc\nd\n\ne"));
        }

        [Fact]
        public void QuotedCrLfIsSwallowedOnlyInCompatModeB3()
        {
            var file = Chain((0, 0, Concat(Column(1, 1, "A"), Row(1, 1, RawValue(1, (byte)'x', 0x01, 0x0D, 0x0A, (byte)'y')))));
            AssertValues(ReadIn(file, false), (1, 1, "A", 1, "x\r\ny"));
            AssertValues(ReadIn(file, true), (1, 1, "A", 1, "x\ry"));
        }

        [Fact]
        public void PlainCrLfIsTwoLineFeedsOnlyInCompatModeB3()
        {
            var file = Chain((0, 0, Concat(Column(1, 1, "A"), Row(1, 1, RawValue(1, (byte)'x', 0x0D, 0x0A, (byte)'y')))));
            AssertValues(ReadIn(file, false), (1, 1, "A", 1, "x\r\ny"));
            AssertValues(ReadIn(file, true), (1, 1, "A", 1, "x\n\ny"));
        }

        [Fact]
        public void NulInTheMiddleIsKeptAtFullLengthOnlyInFaithfulModeB4()
        {
            var file = Chain((0, 0, Concat(Column(1, 1, "A"), Row(1, 1, RawValue(1, (byte)'a', 0x00, (byte)'b', 0x0C, (byte)'c')))));
            var faithful = ReadIn(file, false);
            AssertValues(faithful, (1, 1, "A", 1, "a\0b\fc"));
            Assert.Equal(5, faithful[0].Text.Length);
            AssertValues(ReadIn(file, true), (1, 1, "A", 1, "a\uFFFDb\uFFFDc"));
        }

        [Fact]
        public void LeadingSpacesOfEachRepetitionAreStrippedOnlyInCompatModeB8()
        {
            var file = Chain((0, 0, Concat(Column(1, 1, "A"), Row(1, 1, Rep(1, 1, " a"), Rep(1, 3, "  c")))));
            AssertValues(ReadIn(file, false), (1, 1, "A", 1, " a"), (1, 1, "A", 3, "  c"));
            AssertValues(ReadIn(file, true), (1, 1, "A", 1, "a"), (1, 1, "A", 3, "c"));
        }

        [Fact]
        public void LongValueSegmentsAreDecodedAsOneTextInBothModesB8()
        {
            var file = Chain((0, 0, Concat(Column(1, 1, "A"), LongValue(1, 1, 1, Segment(1, " a"), Segment(2, " b")))));
            AssertValues(ReadIn(file, false), (1, 1, "A", 1, " a b"));
            AssertValues(ReadIn(file, true), (1, 1, "A", 1, "a b"));
        }

        [Fact]
        public void ColumnNameInTheValueWalkFollowsTheTextMode()
        {
            var file = Chain((0, 0, Concat(Column(1, 1, " A"), Row(1, 1, Value(1, "x")))));
            AssertValues(ReadIn(file, false), (1, 1, " A", 1, "x"));
            AssertValues(ReadIn(file, true), (1, 1, "A", 1, "x"));
        }

        [Fact]
        public void SettingTheFlagAfterListTablesChangesLaterValuesButNoB1Flags()
        {
            using var file = FmpFile.Open(FixturePath(Path.Combine("fmp12", "Charts.fmp12")));
            Assert.False(file.FmptoolsCompatibleText);
            var tables = file.ListTables();
            var faithful = new List<string>();
            foreach (var table in tables)
                file.ReadValues(table, cell => { faithful.Add(cell.Value.Text); return true; });
            var flags = new bool[file.BlockCount];
            for (int id = 1; id <= flags.Length; id++)
                flags[id - 1] = file.IsPartialParseKept(id);

            file.FmptoolsCompatibleText = true;
            var compat = new List<string>();
            foreach (var table in tables)
                file.ReadValues(table, cell => { compat.Add(cell.Value.Text); return true; });

            for (int id = 1; id <= flags.Length; id++)
                Assert.Equal(flags[id - 1], file.IsPartialParseKept(id));
            Assert.Equal(faithful.Count, compat.Count);
            int changed = 0;
            for (int i = 0; i < faithful.Count; i++)
            {
                if (faithful[i] == compat[i])
                    continue;
                changed++;
                Assert.True(faithful[i].Contains('\r') || faithful[i].StartsWith(" "));
                Assert.DoesNotContain('\r', compat[i]);
            }
            Assert.True(changed > 0);
        }

        [Fact]
        public void SettingTheFlagLeavesASetB1FlagAndTheOthersUnchanged()
        {
            // Leaf 2 fails after its chunks, so the first walk sets its B1 flag; faithful walks replay its code and compat walks pass it.
            var file = Chain((0, 3, Concat(Column(1, 1, "A"), Row(1, 1, Value(1, " x")), new byte[] { 0x41 })), (2, 0, Row(1, 2, Value(1, " y"))));
            var values = new List<string>();
            FmpError Read() => file.ReadValues(Table(1), cell => { values.Add(cell.Value.Text); return true; });

            Assert.Equal(FmpError.UnrecognizedCode, Read());
            Assert.Equal(FmpError.UnrecognizedCode, Read());
            Assert.Equal(new[] { " x", " x" }, values);
            var flags = new bool[file.BlockCount];
            for (int id = 1; id <= flags.Length; id++)
                flags[id - 1] = file.IsPartialParseKept(id);
            Assert.True(flags[1]);

            file.FmptoolsCompatibleText = true;
            values.Clear();
            Assert.Equal(FmpError.Ok, Read());
            Assert.Equal(new[] { "x", "y" }, values);
            for (int id = 1; id <= flags.Length; id++)
                Assert.Equal(flags[id - 1], file.IsPartialParseKept(id));

            file.FmptoolsCompatibleText = false;
            values.Clear();
            Assert.Equal(FmpError.UnrecognizedCode, Read());
            Assert.Equal(new[] { " x" }, values);
            for (int id = 1; id <= flags.Length; id++)
                Assert.Equal(flags[id - 1], file.IsPartialParseKept(id));
        }

        [Fact]
        public void RowCountsRecordsWhileRecordIdIsThePathKeyAcrossSkippedKeys()
        {
            // Keys 5, 9 and 10 skip as after deleted records; each value is flushed by the next row's chunk.
            var payload = Concat(Column(1, 1, "A"), Row(1, 5, Value(1, "a")), Row(1, 9, Value(1, "b")), Row(1, 10, Value(1, "c")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, 5, "A", 1, "a"), (2, 9, "A", 1, "b"), (3, 10, "A", 1, "c"));
        }

        [Fact]
        public void RecordIdAboveTheTwoByteRangeIsTheWholeThreeBytePathKeyB11()
        {
            // 16512, 82048 and 147584 are where the C's dropped first byte wraps the id back to 128.
            int[] ids = { 16511, 16512, 16513, 82047, 82048, 147584, 4210815 };
            var chunks = new List<byte[]> { Column(1, 1, "A") };
            foreach (int id in ids)
                chunks.Add(RecordAt(1, id, Value(1, "v")));
            var values = Read(Chain((0, 0, Concat(chunks.ToArray()))), 1, out var error);
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(ids.Length, values.Count);
            for (int i = 0; i < ids.Length; i++)
                Assert.Equal((i + 1, ids[i]), (values[i].Row, values[i].RecordId));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void LongValueInALowerColumnRightAfterAWrapIsKeptInBothModesB11(bool fmptoolsCompatible)
        {
            // The C decodes 16512 as 128, below 16511, so its long-value test skipped this long value.
            var payload = Concat(
                Column(1, 1, "A"), Column(1, 2, "B"),
                RecordAt(1, 16511, Value(2, "b")),
                PushTable(1), Push5, PushRecord(16512), PushValue(1), Segment(1, "Lo"), Segment(2, "ng"), Pop, Pop, Pop, Pop);
            AssertValues(ReadIn(Chain((0, 0, payload)), fmptoolsCompatible),
                (1, 16511, "B", 1, "b"), (2, 16512, "A", 1, "Long"));
        }

        [Fact]
        public void RecordIdOfALongValueAndOfItsRepetitionsIsTheirRecordsKey()
        {
            var payload = Concat(
                Column(1, 1, "A"), Column(1, 2, "B"),
                Row(1, 4, Value(1, "a")),
                LongValue(1, 4, 2, Segment(1, "Lo"), Segment(2, "ng")),
                Row(1, 7, Rep(1, 1, "x")),
                PushTable(1), Push5, PushValue(7), PushRepetition(1, 2), Segment(1, "y"), Segment(2, "z"), Pop, Pop, Pop, Pop,
                Row(1, 8, Value(2, "b")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _),
                (1, 4, "A", 1, "a"), (1, 4, "B", 1, "Long"), (2, 7, "A", 1, "x"), (2, 7, "A", 2, "yz"), (3, 8, "B", 1, "b"));
        }

        [Fact]
        public void ColumnGoingBackwardsInTheSamePathRowStartsANewRow()
        {
            var payload = Concat(Column(1, 1, "A"), Column(1, 2, "B"), Row(1, 1, Value(2, "b"), Value(1, "a")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, 1, "B", 1, "b"), (2, 1, "A", 1, "a"));
        }

        [Fact]
        public void SegmentsOfALongValueAreDeliveredOnceWithTheWholeText()
        {
            var payload = Concat(Column(1, 1, "A"), LongValue(1, 1, 1, Segment(1, "Lo"), Segment(2, "ng")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, 1, "A", 1, "Long"));
        }

        [Fact]
        public void LongValueAfterAShortValueInTheSameRow()
        {
            var payload = Concat(
                Column(1, 1, "A"), Column(1, 2, "B"),
                Row(1, 1, Value(1, "a")),
                LongValue(1, 1, 2, Segment(1, "Lo"), Segment(2, "ng")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, 1, "A", 1, "a"), (1, 1, "B", 1, "Long"));
        }

        [Fact]
        public void LongValueWithATwoByteColumnPathCarriesTheRepetition()
        {
            var payload = Concat(
                Column(1, 1, "A"),
                Row(1, 1, Value(1, "a")),
                PushTable(1), Push5, PushValue(1), PushRepetition(1, 2), Segment(1, "b"), Pop, Pop, Pop, Pop);
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, 1, "A", 1, "a"), (1, 1, "A", 2, "b"));
        }

        [Fact]
        public void FreshLongValueWithATwoByteColumnPathIsRepetitionTwo()
        {
            var payload = Concat(
                Column(1, 1, "A"),
                PushTable(1), Push5, PushValue(1), PushRepetition(1, 2), Segment(1, "b"), Pop, Pop, Pop, Pop);
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, 1, "A", 2, "b"));
        }

        [Fact]
        public void LongValueContinuesAcrossALeafBoundary()
        {
            var leaf1 = Concat(Column(1, 1, "A"), PushTable(1), Push5, PushValue(1), PushValue(1), Segment(1, "Lo"));
            var leaf2 = Concat(LongValue(1, 1, 1, Segment(2, "ng")), Row(1, 2, Value(1, "z")));
            var values = Read(Chain((0, 3, leaf1), (2, 0, leaf2)), 1, out var error);
            Assert.Equal(FmpError.Ok, error);
            AssertValues(values, (1, 1, "A", 1, "Long"), (2, 2, "A", 1, "z"));
        }

        [Fact]
        public void LevelFourChunkWhoseRowDoesNotAdvanceIsNotALongValue()
        {
            var payload = Concat(
                Column(1, 1, "A"), Column(1, 2, "B"),
                Row(1, 1, Value(2, "b")),
                LongValue(1, 1, 1, Segment(1, "no")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, 1, "B", 1, "b"));
        }

        [Fact]
        public void SegmentsAtRecordLevelAreSeparateValues()
        {
            var payload = Concat(Column(1, 1, "A"), Row(1, 1, Segment(1, "p"), Segment(1, "q")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, 1, "A", 1, "p"), (1, 1, "A", 1, "q"));
        }

        [Fact]
        public void RepetitionsAreDeliveredOneByOneAndGapsAreNotDelivered()
        {
            var payload = Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a"), Rep(1, 3, "c")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, 1, "A", 1, "a"), (1, 1, "A", 3, "c"));
        }

        [Fact]
        public void FirstStoredRepetitionTwoIsDeliveredAsRepetitionTwo()
        {
            var payload = Concat(Column(1, 1, "A"), Row(1, 1, Rep(1, 2, "b")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, 1, "A", 2, "b"));
        }

        [Fact]
        public void LowerRepetitionAfterAHigherOneIsDeliveredWithItsOwnNumber()
        {
            var payload = Concat(Column(1, 1, "A"), Row(1, 1, Rep(1, 3, "c"), Rep(1, 2, "b")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, 1, "A", 3, "c"), (1, 1, "A", 2, "b"));
        }

        [Fact]
        public void TwoByteSegmentKeyCarriesTheRepetition()
        {
            var payload = Concat(Column(1, 1, "A"), Row(1, 1, Segment2(1, 2, "b")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, 1, "A", 2, "b"));
        }

        [Fact]
        public void SecondCompleteValueForTheSameRepetitionIsDeliveredSeparately()
        {
            var payload = Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "one"), Value(1, "two"), Rep(1, 2, "x"), Rep(1, 2, "y")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _),
                (1, 1, "A", 1, "one"), (1, 1, "A", 1, "two"), (1, 1, "A", 2, "x"), (1, 1, "A", 2, "y"));
        }

        [Fact]
        public void KeyPastTheColumnCountIsIgnored()
        {
            var payload = Concat(Column(1, 1, "A"), Row(1, 1, Value(2, "z"), Value(1, "a")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, 1, "A", 1, "a"));
        }

        [Fact]
        public void B7ValueOfAColumnWithNoNameIsDropped()
        {
            var payload = Concat(Column(1, 2, "B"), Row(1, 1, Value(1, "lost"), Value(2, "b")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, 1, "B", 1, "b"));
        }

        [Fact]
        public void B7Key252IsSkippedEvenWhenItNamesAColumn()
        {
            var payload = Concat(Column(1, 252, "M"), Column(1, 1, "A"), Row(1, 1, Value(252, "meta"), Value(1, "a")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, 1, "A", 1, "a"));
        }

        [Fact]
        public void B7Key252AsADataSegmentIndexIsDelivered()
        {
            var payload = Concat(Column(1, 252, "M"), Row(1, 1, Segment(252, "x")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, 1, "M", 1, "x"));
        }

        [Fact]
        public void B7RichTextKeyZeroOfALongValueIsSkipped()
        {
            var payload = Concat(Column(1, 1, "A"), LongValue(1, 1, 1, Value(0, "rtf"), Segment(1, "v")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, 1, "A", 1, "v"));
        }

        [Theory]
        [InlineData(3, 0)]
        [InlineData(1, 0x01)]
        [InlineData(2, 0x02)]
        public void ValuesOfAColumnWithoutRecordValuesAreDeliveredInBothModesWithTheFlagOnTheColumn(int kind, int flags)
        {
            // Row 2 holds only the flagged column and still counts as a row.
            var payload = Concat(
                TypedColumn(1, 1, "A", FmpColumnType.Text), TypedColumn(1, 2, "S", FmpColumnType.Number, kind, flags),
                Row(1, 1, Value(1, "a"), Value(2, "1")),
                Row(1, 2, Value(2, "2")),
                Row(1, 3, Value(1, "b"), Value(2, "3")));
            var file = Chain((0, 0, payload));
            var expected = new[] { (1, 1, "A", 1, "a"), (1, 1, "S", 1, "1"), (2, 2, "S", 1, "2"), (3, 3, "A", 1, "b"), (3, 3, "S", 1, "3") };
            foreach (bool compat in new[] { false, true })
            {
                file.FmptoolsCompatibleText = compat;
                var hasRecordValues = new List<bool>();
                var values = new List<(int, int, string, int, string)>();
                var error = file.ReadValues(Table(1), cell =>
                {
                    values.Add((cell.Row, cell.RecordId, cell.Column.Name, cell.Repetition, cell.Value.Text));
                    hasRecordValues.Add(cell.Column.HasRecordValues);
                    return true;
                });
                Assert.Equal(FmpError.Ok, error);
                Assert.Equal(expected, values.ToArray());
                Assert.Equal(new[] { true, false, false, true, false }, hasRecordValues.ToArray());
            }
        }

        [Fact]
        public void ValuesAreTypedByTheColumnTypeAndTheFileLocale()
        {
            var payload = Concat(
                TypedColumn(1, 1, "N", FmpColumnType.Number), TypedColumn(1, 2, "D", FmpColumnType.Date),
                TypedColumn(1, 3, "T", FmpColumnType.Time), TypedColumn(1, 4, "S", FmpColumnType.Timestamp),
                TypedColumn(1, 5, "X", FmpColumnType.Text), Column(1, 6, "U"),
                Row(1, 1, Value(1, "1.234,5"), Value(2, "17.01.2005"), Value(3, "17:45"), Value(4, "17.01.2005 5:11"), Value(5, " "), Value(6, "5")),
                Row(1, 2, Value(1, " "), Value(2, "?")));
            var file = Chain((0, 0, payload));
            file.Locale = new FmpLocale(FmpDateOrder.DayMonthYear, ',', '.', '.', ':', "AM", "PM", "\u20AC");
            var values = ReadTyped(file, Table(1));
            Assert.Equal(8, values.Count);
            Assert.Equal((FmpColumnType.Number, FmpValueStatus.Converted, (object?)1234.5m), (values[0].Value.Type, values[0].Value.Status, values[0].Value.ToObject()));
            Assert.Equal(new DateTime(2005, 1, 17), values[1].Value.DateTime);
            Assert.Equal(new TimeSpan(17, 45, 0), values[2].Value.Time);
            Assert.Equal(new DateTime(2005, 1, 17, 5, 11, 0), values[3].Value.DateTime);
            Assert.Equal((FmpColumnType.Text, FmpValueStatus.Converted, " "), (values[4].Value.Type, values[4].Value.Status, values[4].Value.Text));
            Assert.Equal((FmpColumnType.Unknown, FmpValueStatus.Unconverted, (object?)"5"), (values[5].Value.Type, values[5].Value.Status, values[5].Value.ToObject()));
            Assert.Equal((FmpValueStatus.Blank, " "), (values[6].Value.Status, values[6].Value.Text));
            Assert.Equal((FmpValueStatus.Unconverted, (object?)"?"), (values[7].Value.Status, values[7].Value.ToObject()));
        }

        [Theory]
        [InlineData(FmpNumberParsing.Strict, FmpValueStatus.Unconverted, null)]
        [InlineData(FmpNumberParsing.FileMakerDigits, FmpValueStatus.Extracted, 12)]
        public void TheFilesNumberParsingReachesTheParser(FmpNumberParsing numberParsing, FmpValueStatus status, int? number)
        {
            var file = Chain((0, 0, Concat(TypedColumn(1, 1, "N", FmpColumnType.Number), Row(1, 1, Value(1, "12 kg")))));
            file.NumberParsing = numberParsing;
            var value = Assert.Single(ReadTyped(file, Table(1))).Value;
            Assert.Equal(status, value.Status);
            Assert.Equal(number, (int?)value.Number);
            Assert.Equal("12 kg", value.Text);
        }

        [Fact]
        public void OpenOptionsSetTheLocaleAndNumberParsingOfTheAssembler()
        {
            using var stream = File.OpenRead(FixturePath(Path.Combine("fp7", "data.fp7")));
            using var file = FmpFile.Open(stream, "data.fp7", new FmpOpenOptions { NumberParsing = FmpNumberParsing.FileMakerDigits });
            var assembler = new ValueAssembler(1, file, cell => true);
            Assert.Equal(FmpNumberParsing.FileMakerDigits, assembler.NumberParsing);
            Assert.Same(file.Locale, assembler.Locale);
        }

        // The first table named name in the fixture and its delivered values.
        private static List<(string Column, FmpValue Value)> FixtureValues(string fixture, string name, out List<int> recordIds)
        {
            using var file = FmpFile.Open(FixturePath(fixture));
            FmpTable? found = null;
            foreach (var table in file.ListTables())
            {
                if (table.Name == name)
                {
                    found = table;
                    break;
                }
            }
            Assert.NotNull(found);
            var values = new List<(string Column, FmpValue Value)>();
            var ids = new List<int>();
            file.ReadValues(found!, cell =>
            {
                values.Add((cell.Column.Name, cell.Value));
                ids.Add(cell.RecordId);
                return true;
            });
            recordIds = ids;
            return values;
        }

        [Fact]
        public void DataFp7DeliversCommaDecimalsAndDayMonthYearDates()
        {
            var values = FixtureValues(Path.Combine("fp7", "data.fp7"), "Products", out _);
            var price = values.Find(v => v.Column == "Prod_Price").Value;
            Assert.Equal(("0,79 ", FmpValueStatus.Converted, (decimal?)0.79m), (price.Text, price.Status, price.Number));
            var created = values.Find(v => v.Column == "CreationDate").Value;
            Assert.Equal(("17/01/2005", FmpColumnType.Date, (object?)new DateTime(2005, 1, 17)), (created.Text, created.Type, created.ToObject()));
        }

        [Fact]
        public void DataFp7OrdersRecordIdsSkipWhileRowsStayConsecutive()
        {
            var values = FixtureValues(Path.Combine("fp7", "data.fp7"), "Orders", out var recordIds);
            var ids = new List<int>();
            for (int i = 0; i < values.Count; i++)
            {
                if (values[i].Column == "ID_Cde")
                    ids.Add(recordIds[i]);
            }
            Assert.Equal(new[] { 1, 2, 9, 14 }, ids.ToArray());
        }

        [Fact]
        public void ChartsDeliversANumberAndAMonthDayYearDate()
        {
            var year = FixtureValues(Path.Combine("fmp12", "Charts.fmp12"), "US Population", out _).Find(v => v.Column == "Year").Value;
            Assert.Equal(("1790", (decimal?)1790m), (year.Text, year.Get<decimal>()));
            var ordered = FixtureValues(Path.Combine("fmp12", "Charts.fmp12"), "NW Line Items", out _).Find(v => v.Column == "Order Date").Value;
            Assert.Equal(("1/4/1995", (DateTime?)new DateTime(1995, 1, 4)), (ordered.Text, ordered.Get<DateTime>()));
        }

        [Fact]
        public void OnlyTheTargetTablesValuesAreDeliveredAndALaterTableEndsTheBlock()
        {
            // A push is stamped with the level below it and a pop clears its entry first, so only Key17 sees path[0] = 131.
            var leaf1 = Concat(
                Column(1, 1, "Other"), Column(2, 1, "One"),
                Row(1, 1, Value(1, "other")),
                Row(2, 1, Value(1, "a")),
                PushTable(3), Key17, Pop,
                Row(2, 2, Value(1, "lost")));
            var leaf2 = Row(2, 3, Value(1, "b"));
            var file = Chain((0, 3, leaf1), (2, 0, leaf2));
            var values = Read(file, 2, out var error);
            Assert.Equal(FmpError.Ok, error);
            AssertValues(values, (1, 1, "One", 1, "a"), (2, 3, "One", 1, "b"));
        }

        [Fact]
        public void AbortStopsTheWalkWithUserAborted()
        {
            var leaf1 = Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a")), Row(1, 2, Value(1, "b")), Row(1, 3, Value(1, "c")));
            var leaf2 = Row(1, 4, Value(1, "d"));
            var file = Chain((0, 3, leaf1), (2, 0, leaf2));
            var values = Read(file, 1, out var error, false);
            Assert.Equal(FmpError.UserAborted, error);
            AssertValues(values, (1, 1, "A", 1, "a"));
        }

        [Fact]
        public void AbortOnARepetitionMidTableStopsWithUserAborted()
        {
            var payload = Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a"), Rep(1, 2, "b"), Rep(1, 3, "c")), Row(1, 2, Value(1, "d")));
            var values = new List<int>();
            var error = Chain((0, 0, payload)).ReadValues(Table(1), cell =>
            {
                values.Add(cell.Repetition);
                return cell.Repetition != 2;
            });
            Assert.Equal(FmpError.UserAborted, error);
            Assert.Equal(new[] { 1, 2 }, values.ToArray());
        }

        [Fact]
        public void AnAbortOnTheFinalFlushDeliveredCellReturnsUserAborted()
        {
            // Column 2's value only reaches the handler in the assembler's final flush, whose handler result decides the outcome when the walk itself succeeded.
            var payload = Concat(Column(1, 1, "A"), Column(1, 2, "B"), Row(1, 1, Value(1, "a"), Value(2, "b")));
            var values = new List<int>();
            var error = Chain((0, 0, payload)).ReadValues(Table(1), cell =>
            {
                values.Add(cell.Column.Index);
                return values.Count != 2;
            });
            Assert.Equal(FmpError.UserAborted, error);
            Assert.Equal(new[] { 1, 2 }, values.ToArray());
        }

        [Fact]
        public void AbortInsideAFailedBlocksPartialChainIsDiscardedAndTheParseCodeWins()
        {
            var leaf1 = Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a")));
            var leaf2 = Concat(Row(1, 2, Value(1, "b")), PushTable(1), Push5, PushValue(3), Value(1, "c"), new byte[] { 0x41 });
            var values = Read(Chain((0, 3, leaf1), (2, 0, leaf2)), 1, out var error, false);
            Assert.Equal(FmpError.UnrecognizedCode, error);
            AssertValues(values, (1, 1, "A", 1, "a"));
        }

        [Fact]
        public void ReturningTrueContinuesTheWalk()
        {
            var payload = Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a")), Row(1, 2, Value(1, "b")));
            var values = Read(Chain((0, 0, payload)), 1, out var error, true);
            Assert.Equal(FmpError.Ok, error);
            AssertValues(values, (1, 1, "A", 1, "a"), (2, 2, "A", 1, "b"));
        }

        [Fact]
        public void ParseErrorDeliversPartialValuesFlushesTheLastAndReturnsTheCode()
        {
            var leaf1 = Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a")));
            var prefix = Concat(PushTable(1), Push5, PushValue(2), Value(1, "b"));
            var leaf2 = Concat(prefix, new byte[] { 0x41 }, Value(1, "never"));
            var file = Chain((0, 3, leaf1), (2, 0, leaf2));
            var diag = new StringWriter { NewLine = "\n" };
            file.Diagnostics = diag;
            var values = Read(file, 1, out var error);
            Assert.Equal(FmpError.UnrecognizedCode, error);
            AssertValues(values, (1, 1, "A", 1, "a"), (2, 2, "A", 1, "b"));
            Assert.Equal(
                " **** UNRECOGNIZED CODE 0x41 @ [" + prefix.Length + "] *****\nERROR processing block, reporting partial results...\n",
                diag.ToString());
        }

        [Fact]
        public void NullTableThrowsBeforeAnyWalk()
        {
            var file = Chain((0, 0, new byte[] { 0x41 }));
            var diag = new StringWriter();
            file.Diagnostics = diag;
            int calls = 0;
            var e = Assert.Throws<ArgumentNullException>(() => file.ReadValues(null!, cell =>
            {
                calls++;
                return true;
            }));
            Assert.Equal("table", e.ParamName);
            Assert.Equal(0, calls);
            Assert.Equal("", diag.ToString());
        }

        [Fact]
        public void NullHandlerThrowsBeforeAnyWalk()
        {
            var file = Chain((0, 0, new byte[] { 0x41 }));
            var diag = new StringWriter();
            file.Diagnostics = diag;
            var e = Assert.Throws<ArgumentNullException>(() => file.ReadValues(Table(1), null!));
            Assert.Equal("handler", e.ParamName);
            Assert.Equal("", diag.ToString());
        }

        [Fact]
        public void HandlerExceptionsPropagate()
        {
            var payload = Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a")));
            var file = Chain((0, 0, payload));
            Assert.Throws<InvalidOperationException>(() =>
                file.ReadValues(Table(1), cell => throw new InvalidOperationException()));
        }
    }

    public class FmpFileReadJoinedValuesTests
    {
        // The (row, column index, text) calls ReadJoinedValues makes and the walk's code, continuing while continueAt holds.
        private static (List<(int Row, int ColumnIndex, string Text)> Calls, FmpError Error) Join(FmpFile file, int table, Func<int, int, bool> continueAt)
        {
            var calls = new List<(int Row, int ColumnIndex, string Text)>();
            FmpError error = file.ReadJoinedValues(FmpFileReadValuesTests.Table(table), (row, column, text) =>
            {
                calls.Add((row, column.Index, text));
                return continueAt(calls.Count, column.Index);
            });
            return (calls, error);
        }

        [Fact]
        public void StoredRepetitionsJoinWithASeparatorPerMissingRepetition()
        {
            var payload = FmpFileReadValuesTests.Concat(FmpFileReadValuesTests.Column(1, 1, "A"),
                FmpFileReadValuesTests.Row(1, 1, FmpFileReadValuesTests.Value(1, "a"), FmpFileReadValuesTests.Rep(1, 3, "c")));
            var (calls, error) = Join(FmpFileReadValuesTests.Chain((0, 0, payload)), 1, (count, _) => true);
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(new[] { (1, 1, "a\u001D\u001Dc") }, calls.ToArray());
        }

        [Fact]
        public void AFirstStoredRepetitionAboveOneJoinsAsEmptySegments()
        {
            var payload = FmpFileReadValuesTests.Concat(FmpFileReadValuesTests.Column(1, 1, "A"),
                FmpFileReadValuesTests.Row(1, 1, FmpFileReadValuesTests.Rep(1, 3, "c")));
            var (calls, error) = Join(FmpFileReadValuesTests.Chain((0, 0, payload)), 1, (count, _) => true);
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(new[] { (1, 1, "\u001D\u001Dc") }, calls.ToArray());
        }

        [Fact]
        public void TwoValuesOfOneRepetitionAreDeliveredAsTwoJoinedValues()
        {
            var payload = FmpFileReadValuesTests.Concat(FmpFileReadValuesTests.Column(1, 1, "A"),
                FmpFileReadValuesTests.Row(1, 1, FmpFileReadValuesTests.Value(1, "one"), FmpFileReadValuesTests.Value(1, "two")));
            var (calls, error) = Join(FmpFileReadValuesTests.Chain((0, 0, payload)), 1, (count, _) => true);
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(new[] { (1, 1, "one"), (1, 1, "two") }, calls.ToArray());
        }

        [Fact]
        public void AnAbortStopsTheWalkWithUserAbortedAfterTheEarlierJoinedValue()
        {
            // The abort lands when row 3's chunk delivers row 2's value; row 3's own value is never bound.
            var payload = FmpFileReadValuesTests.Concat(FmpFileReadValuesTests.Column(1, 1, "A"),
                FmpFileReadValuesTests.Row(1, 1, FmpFileReadValuesTests.Value(1, "a")),
                FmpFileReadValuesTests.Row(1, 2, FmpFileReadValuesTests.Value(1, "b")),
                FmpFileReadValuesTests.Row(1, 3, FmpFileReadValuesTests.Value(1, "c")));
            var file = FmpFileReadValuesTests.Chain((0, 0, payload));
            var (calls, error) = Join(file, 1, (count, _) => count != 1);
            Assert.Equal(FmpError.UserAborted, error);
            Assert.Equal(new[] { (1, 1, "a") }, calls.ToArray());
        }

        [Fact]
        public void AnAbortOnTheFinalBindReturnsUserAborted()
        {
            var payload = FmpFileReadValuesTests.Concat(FmpFileReadValuesTests.Column(1, 1, "A"),
                FmpFileReadValuesTests.Row(1, 1, FmpFileReadValuesTests.Value(1, "a")),
                FmpFileReadValuesTests.Row(1, 2, FmpFileReadValuesTests.Value(1, "b")));
            var file = FmpFileReadValuesTests.Chain((0, 0, payload));
            var calls = new List<(int Row, int ColumnIndex, string Text)>();
            var error = file.ReadJoinedValues(FmpFileReadValuesTests.Table(1), (row, column, text) =>
            {
                calls.Add((row, column.Index, text));
                return calls.Count != 2;
            });
            Assert.Equal(FmpError.UserAborted, error);
            Assert.Equal(new[] { (1, 1, "a"), (2, 1, "b") }, calls.ToArray());
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void DisposingInTheFinalJoinedCallbackReturnsBadSectorCount(bool keepGoing)
        {
            var payload = FmpFileReadValuesTests.Concat(FmpFileReadValuesTests.Column(1, 1, "A"),
                FmpFileReadValuesTests.Row(1, 1, FmpFileReadValuesTests.Value(1, "a")));
            var file = FmpFileReadValuesTests.Chain((0, 0, payload));
            int calls = 0;
            var error = file.ReadJoinedValues(FmpFileReadValuesTests.Table(1), (row, column, text) =>
            {
                calls++;
                file.Dispose();
                return keepGoing;
            });
            Assert.Equal(1, calls);
            Assert.Equal(FmpError.BadSectorCount, error);
        }

        [Fact]
        public void ParseErrorWinsWhenTheFinalJoinedCallbackDisposesTheFile()
        {
            var payload = FmpFileReadValuesTests.Concat(FmpFileReadValuesTests.Column(1, 1, "A"),
                FmpFileReadValuesTests.Row(1, 1, FmpFileReadValuesTests.Value(1, "a")), new byte[] { 0x41 });
            var file = FmpFileReadValuesTests.Chain((0, 0, payload));
            var error = file.ReadJoinedValues(FmpFileReadValuesTests.Table(1), (row, column, text) =>
            {
                file.Dispose();
                return true;
            });
            Assert.Equal(FmpError.UnrecognizedCode, error);
        }

        [Fact]
        public void AnAbortOnTheFlushTimeJoinBindReturnsUserAborted()
        {
            // The walk buffers column 1's value and the final flush delivers column 2's value, so joiner.Add binds the pending value during the assembler's final flush, whose handler result the walk drops.
            var payload = FmpFileReadValuesTests.Concat(
                FmpFileReadValuesTests.Column(1, 1, "A"),
                FmpFileReadValuesTests.Column(1, 2, "B"),
                FmpFileReadValuesTests.Row(1, 1, FmpFileReadValuesTests.Value(1, "a"), FmpFileReadValuesTests.Value(2, "b")));
            var file = FmpFileReadValuesTests.Chain((0, 0, payload));
            var calls = new List<(int Row, int ColumnIndex, string Text)>();
            var error = file.ReadJoinedValues(FmpFileReadValuesTests.Table(1), (row, column, text) =>
            {
                calls.Add((row, column.Index, text));
                return false;
            });
            Assert.Equal(FmpError.UserAborted, error);
            Assert.Equal(new[] { (1, 1, "a") }, calls.ToArray());
        }

        [Fact]
        public void AnAbortOnTheSecondToLastJoinedValueOfComicsNormalizedReturnsUserAborted()
        {
            // The final joined delivery always binds in ReadJoinedValues' own joiner flush; the reviewer's repro stops one earlier, where the assembler's final flush makes joiner.Add bind the penultimate value and the walk drops the handler's result.
            using var file = FmpFile.Open(ProgramTests.FixturePath("fmp12/FMburgh_2012_11_07_Database.fmp12"));
            var table = file.ListTables().First(t => t.Name == "Comics_Normalized");
            int total = 0;
            FmpError counted = file.ReadJoinedValues(table, (row, column, text) =>
            {
                total++;
                return true;
            });
            Assert.Equal(FmpError.Ok, counted);
            var calls = new List<(int Row, int ColumnIndex, string Text)>();
            var error = file.ReadJoinedValues(table, (row, column, text) =>
            {
                calls.Add((row, column.Index, text));
                return calls.Count != total - 1;
            });
            Assert.Equal(FmpError.UserAborted, error);
            Assert.Equal(total - 1, calls.Count);
        }

        [Fact]
        public void AFailedBlocksParseCodeWinsOverAHandlerStop()
        {
            // The handler stops on its first bind, but the failed block's parse code outranks the stop, as it does in ReadValues.
            var leaf1 = FmpFileReadValuesTests.Concat(FmpFileReadValuesTests.Column(1, 1, "A"),
                FmpFileReadValuesTests.Row(1, 1, FmpFileReadValuesTests.Value(1, "a")));
            var leaf2 = FmpFileReadValuesTests.Concat(FmpFileReadValuesTests.Row(1, 2, FmpFileReadValuesTests.Value(1, "b")),
                FmpFileReadValuesTests.PushTable(1), FmpFileReadValuesTests.Push5, FmpFileReadValuesTests.PushValue(3),
                FmpFileReadValuesTests.Value(1, "c"), new byte[] { 0x41 });
            var file = FmpFileReadValuesTests.Chain((0, 3, leaf1), (2, 0, leaf2));
            var (calls, error) = Join(file, 1, (_, _) => false);
            Assert.Equal(FmpError.UnrecognizedCode, error);
            Assert.Single(calls);
        }

        [Fact]
        public void NullTableAndHandlerThrowBeforeAnyWalk()
        {
            var file = FmpFileReadValuesTests.Chain((0, 0, new byte[] { 0x41 }));
            var e = Assert.Throws<ArgumentNullException>(() => file.ReadJoinedValues(null!, (row, column, text) => true));
            Assert.Equal("table", e.ParamName);
            e = Assert.Throws<ArgumentNullException>(() => file.ReadJoinedValues(FmpFileReadValuesTests.Table(1), null!));
            Assert.Equal("handler", e.ParamName);
        }
    }
}
