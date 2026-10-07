using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace FmpReader.Tests
{
    public class FmpFileReadValuesTests
    {
        private static readonly byte[] Push3 = { 0x20, 0x03 };
        private static readonly byte[] Push5 = { 0x20, 0x05 };
        private static readonly byte[] Pop = { 0x40 };

        // A FIELD_REF_SIMPLE with key 17 at level 1; it lets the handler see the table node pushed above it.
        private static readonly byte[] Key17 = { 0x06, 0x11, 0x01, (byte)'x' };

        // Builds a leaf chain root + leaves, where leaves[i] is (prevId, nextId, payload); ids start at 2.
        private static FmpFile Chain(params (int Prev, int Next, byte[] Payload)[] leaves)
        {
            var blocks = new Block[leaves.Length + 1];
            blocks[0] = new Block { Level = 2 };
            for (int i = 0; i < leaves.Length; i++)
                blocks[i + 1] = new Block { Level = 0, PrevId = leaves[i].Prev, NextId = leaves[i].Next, Payload = leaves[i].Payload };
            return new FmpFile { VersionNum = 12, Blocks = blocks };
        }

        private static byte[] Concat(params byte[][] parts)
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
        private static byte[] PushTable(int t) => new byte[] { 0x28, 0x80, (byte)t };

        // Pushes the one-byte path value v (v != 0xFE).
        private static byte[] PushValue(int v) => new byte[] { 0x20, (byte)v };

        // A FIELD_REF_SIMPLE with key 16 and the name inline.
        private static byte[] InlineName(string s, byte mask = 0) => Concat(new byte[] { 0x06, 0x10, (byte)s.Length }, Masked(s, mask));

        // The column metadata node [128 + t][3][5][c] holding an inline name, popped back to level 0.
        private static byte[] Column(int t, int c, string name, byte mask = 0) =>
            Concat(PushTable(t), Push3, Push5, PushValue(c), InlineName(name, mask), Pop, Pop, Pop, Pop);

        // A FIELD_REF_SIMPLE with the 1-byte key col (KeyLenForChunk 1).
        private static byte[] Value(int col, string s, byte mask = 0) => Concat(new byte[] { 0x06, (byte)col, (byte)s.Length }, Masked(s, mask));

        // A FIELD_REF_SIMPLE with the 2-byte key 0x80 + (col << 8) + rep (KeyLenForChunk 2).
        private static byte[] Rep(int col, int rep, string s) => Concat(new byte[] { 0x0E, (byte)col, (byte)rep, (byte)s.Length }, Masked(s, 0));

        // A DATA_SEGMENT with the 1-byte index seg.
        private static byte[] Segment(int seg, string s) => Concat(new byte[] { 0x07, (byte)seg, 0x00, (byte)s.Length }, Masked(s, 0));

        // A DATA_SEGMENT with the 2-byte index 0x80 + (col << 8) + rep.
        private static byte[] Segment2(int col, int rep, string s) => Concat(new byte[] { 0x0F, (byte)col, (byte)rep, 0x00, (byte)s.Length }, Masked(s, 0));

        // The record node [128 + t][5][r] (level 3) holding chunks, popped back to level 0.
        private static byte[] Row(int t, int r, params byte[][] chunks) =>
            Concat(PushTable(t), Push5, PushValue(r), Concat(chunks), Pop, Pop, Pop);

        // The long-value node [128 + t][5][r][c] (level 4) holding chunks, popped back to level 0.
        private static byte[] LongValue(int t, int r, int c, params byte[][] chunks) =>
            Concat(PushTable(t), Push5, PushValue(r), PushValue(c), Concat(chunks), Pop, Pop, Pop, Pop);

        private static FmpTable Table(int t) => new FmpTable { Index = t };

        private static List<(int Row, string Column, string Value)> Read(FmpFile file, int table, out FmpError error, FmpHandlerStatus status = FmpHandlerStatus.Ok)
        {
            var values = new List<(int Row, string Column, string Value)>();
            error = file.ReadValues(Table(table), (row, column, value) =>
            {
                values.Add((row, column.Name, value));
                return status;
            });
            return values;
        }

        private static void AssertValues(List<(int Row, string Column, string Value)> actual, params (int Row, string Column, string Value)[] expected)
        {
            Assert.Equal(expected, actual.ToArray());
        }

        private static Chunk PathChunk(int pathLevel, params byte[] pathValues)
        {
            var path = new List<ByteSlice?>();
            foreach (var v in pathValues)
                path.Add(new ByteSlice(new[] { v }, 0, 1));
            return new Chunk { Path = path, PathLevel = pathLevel };
        }

        private static FmpFile.ReadValuesContext Context() =>
            new FmpFile.ReadValuesContext(1, new FmpFile(), (row, column, value) => FmpHandlerStatus.Ok);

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
            FmpFile.DecodeColumnKey(key, keyLen, numColumns, out int actualColumn, out int actualRepetition);
            Assert.Equal(column, actualColumn);
            Assert.Equal(repetition, actualRepetition);
        }

        [Theory]
        [InlineData((int)ChunkType.DataSegment, 0x0F, 2)]
        [InlineData((int)ChunkType.DataSegment, 0x07, 1)]
        [InlineData((int)ChunkType.FieldRefSimple, 0x09, 2)]
        [InlineData((int)ChunkType.FieldRefSimple, 0x0E, 2)]
        [InlineData((int)ChunkType.FieldRefSimple, 0x06, 1)]
        [InlineData((int)ChunkType.FieldRefSimple, 0x08, 1)]
        [InlineData((int)ChunkType.FieldRefSimple, 0x0F, 1)]
        public void KeyLenForChunkCoversAllFourArms(int type, int code, int expected)
        {
            Assert.Equal(expected, FmpFile.KeyLenForChunk(new Chunk { Type = (ChunkType)type, Code = (byte)code }));
        }

        [Fact]
        public void AppendBytesAllocatesDoublesAndKeepsATrailingNul()
        {
            byte[]? buf = null;
            int used = 0;
            FmpFile.AppendBytes(ref buf, ref used, new ByteSlice(Masked("abc", 0), 0, 3));
            Assert.NotNull(buf);
            Assert.Equal(8, buf!.Length);
            Assert.Equal(3, used);
            Assert.Equal(new byte[] { (byte)'a', (byte)'b', (byte)'c', 0 }, buf[..4]);

            var first = buf;
            FmpFile.AppendBytes(ref buf, ref used, new ByteSlice(Masked("de", 0), 0, 2));
            Assert.Same(first, buf);
            Assert.Equal(5, used);

            FmpFile.AppendBytes(ref buf, ref used, new ByteSlice(Masked("fghi", 0), 0, 4));
            Assert.Equal(20, buf!.Length);
            Assert.Equal(9, used);
            Assert.Equal(Masked("abcdefghi\0", 0), buf[..10]);
        }

        [Fact]
        public void AppendBytesOfNothingStillAllocatesAndTerminates()
        {
            byte[]? buf = null;
            int used = 0;
            FmpFile.AppendBytes(ref buf, ref used, default);
            Assert.Equal(new byte[] { 0, 0 }, buf);
            Assert.Equal(0, used);
        }

        [Fact]
        public void FinishRepetitionSizesTheUtf8BufferAndResetsRaw()
        {
            var ctx = Context();
            ctx.File.XorMask = 0x5A;
            FmpFile.AppendBytes(ref ctx.RawBuf, ref ctx.RawUsed, new ByteSlice(Masked("hi", 0x5A), 0, 2));
            FmpFile.FinishRepetition(ctx);
            Assert.Equal(18, ctx.Utf8Buf!.Length);
            Assert.Equal(2, ctx.Utf8Used);
            Assert.Equal(0, ctx.RawUsed);
            Assert.Equal(Masked("hi\0", 0), ctx.Utf8Buf[..3]);
        }

        [Fact]
        public void AppendBytesPastTheArrayLimitThrowsOutOfMemoryDev009()
        {
            byte[]? buf = new byte[1];
            int used = 0x7FFFFFC7;
            Assert.Throws<OutOfMemoryException>(() => FmpFile.AppendBytes(ref buf, ref used, new ByteSlice(new byte[] { 1 }, 0, 1)));
            Assert.Single(buf!);
        }

        [Fact]
        public void FinishRepetitionPastTheArrayLimitThrowsOutOfMemoryDev009()
        {
            var ctx = Context();
            ctx.RawBuf = new byte[1];
            ctx.RawUsed = 0x20000000;
            Assert.Throws<OutOfMemoryException>(() => FmpFile.FinishRepetition(ctx));
            Assert.Null(ctx.Utf8Buf);
        }

        [Theory]
        [InlineData(0, 0, 1, 1, true)]
        [InlineData(0, 1, 1, 1, false)]
        [InlineData(3, 1, 2, 2, true)]
        [InlineData(3, 1, 2, 1, false)]
        [InlineData(2, 1, 2, 1, true)]
        [InlineData(2, 1, 2, 2, false)]
        [InlineData(2, 1, 3, 1, true)]
        public void PathIsLongStringComparesRowsAgainstTheLastField(int lastColumn, int lastRow, int columnIndex, int row, bool expected)
        {
            var ctx = Context();
            ctx.LastColumn = lastColumn;
            ctx.LastRow = lastRow;
            var chunk = PathChunk(4, 0x81, 5, (byte)row, (byte)columnIndex);
            Assert.Equal(expected, FmpFile.PathIsLongString(chunk, ctx, columnIndex));
        }

        [Fact]
        public void DeliversOneRowOfTwoColumnsInOrderDecodedWithTheFileMask()
        {
            var payload = Concat(
                Column(1, 1, "A", 0x5A), Column(1, 2, "B", 0x5A),
                Row(1, 1, Value(1, "x", 0x5A), Value(2, "yz", 0x5A)));
            var file = Chain((0, 0, payload));
            file.XorMask = 0x5A;
            var values = Read(file, 1, out var error);
            Assert.Equal(FmpError.Ok, error);
            AssertValues(values, (1, "A", "x"), (1, "B", "yz"));
        }

        // A FIELD_REF_SIMPLE with the 1-byte key col and unmasked raw bytes.
        private static byte[] RawValue(int col, params byte[] raw) => Concat(new byte[] { 0x06, (byte)col, (byte)raw.Length }, raw);

        // Reads table 1 of file in the given text mode.
        private static List<(int Row, string Column, string Value)> ReadIn(FmpFile file, bool fmptoolsCompatible)
        {
            file.FmptoolsCompatibleText = fmptoolsCompatible;
            return Read(file, 1, out _);
        }

        [Fact]
        public void TextKeepsTabsLineBreaksAndLeadingSpacesOnlyInFaithfulModeB3B8()
        {
            string text = "  a\tb\rc\nd\r\ne";
            var file = Chain((0, 0, Concat(Column(1, 1, "A", 0x5A), Row(1, 1, Value(1, text, 0x5A)))));
            file.XorMask = 0x5A;
            AssertValues(ReadIn(file, false), (1, "A", text));
            AssertValues(ReadIn(file, true), (1, "A", "a b\nc\nd\n\ne"));
        }

        [Fact]
        public void QuotedCrLfIsSwallowedOnlyInCompatModeB3()
        {
            var file = Chain((0, 0, Concat(Column(1, 1, "A"), Row(1, 1, RawValue(1, (byte)'x', 0x01, 0x0D, 0x0A, (byte)'y')))));
            AssertValues(ReadIn(file, false), (1, "A", "x\r\ny"));
            AssertValues(ReadIn(file, true), (1, "A", "x\ry"));
        }

        [Fact]
        public void PlainCrLfIsTwoLineFeedsOnlyInCompatModeB3()
        {
            var file = Chain((0, 0, Concat(Column(1, 1, "A"), Row(1, 1, RawValue(1, (byte)'x', 0x0D, 0x0A, (byte)'y')))));
            AssertValues(ReadIn(file, false), (1, "A", "x\r\ny"));
            AssertValues(ReadIn(file, true), (1, "A", "x\n\ny"));
        }

        [Fact]
        public void NulInTheMiddleIsKeptAtFullLengthOnlyInFaithfulModeB4()
        {
            var file = Chain((0, 0, Concat(Column(1, 1, "A"), Row(1, 1, RawValue(1, (byte)'a', 0x00, (byte)'b', 0x0C, (byte)'c')))));
            var faithful = ReadIn(file, false);
            AssertValues(faithful, (1, "A", "a\0b\fc"));
            Assert.Equal(5, faithful[0].Value.Length);
            AssertValues(ReadIn(file, true), (1, "A", "a\uFFFDb\uFFFDc"));
        }

        [Fact]
        public void LeadingSpacesOfEachRepetitionAreStrippedOnlyInCompatModeB8()
        {
            var file = Chain((0, 0, Concat(Column(1, 1, "A"), Row(1, 1, Rep(1, 1, " a"), Rep(1, 3, "  c")))));
            AssertValues(ReadIn(file, false), (1, "A", " a\u001D\u001D  c"));
            AssertValues(ReadIn(file, true), (1, "A", "a\u001D\u001Dc"));
        }

        [Fact]
        public void LongValueSegmentsAreDecodedAsOneTextInBothModesB8()
        {
            var file = Chain((0, 0, Concat(Column(1, 1, "A"), LongValue(1, 1, 1, Segment(1, " a"), Segment(2, " b")))));
            AssertValues(ReadIn(file, false), (1, "A", " a b"));
            AssertValues(ReadIn(file, true), (1, "A", "a b"));
        }

        [Fact]
        public void ColumnNameInTheValueWalkFollowsTheTextMode()
        {
            var file = Chain((0, 0, Concat(Column(1, 1, " A"), Row(1, 1, Value(1, "x")))));
            AssertValues(ReadIn(file, false), (1, " A", "x"));
            AssertValues(ReadIn(file, true), (1, "A", "x"));
        }

        [Fact]
        public void SettingTheFlagAfterListTablesChangesLaterValuesButNoBlocksChunks()
        {
            using var file = FmpFile.Open(Path.Combine(AppContext.BaseDirectory, "fixtures", "fmp12", "Charts.fmp12"));
            Assert.False(file.FmptoolsCompatibleText);
            var tables = file.ListTables();
            var chunks = new List<Chunk>?[file.Blocks.Length];
            var counts = new int[file.Blocks.Length];
            var faithful = new List<string>();
            foreach (var table in tables)
                file.ReadValues(table, (row, column, value) => { faithful.Add(value); return FmpHandlerStatus.Ok; });
            for (int i = 0; i < file.Blocks.Length; i++)
            {
                chunks[i] = file.Blocks[i].Chunks;
                counts[i] = chunks[i]?.Count ?? -1;
            }

            file.FmptoolsCompatibleText = true;
            var compat = new List<string>();
            foreach (var table in tables)
                file.ReadValues(table, (row, column, value) => { compat.Add(value); return FmpHandlerStatus.Ok; });

            for (int i = 0; i < file.Blocks.Length; i++)
            {
                Assert.Same(chunks[i], file.Blocks[i].Chunks);
                Assert.Equal(counts[i], file.Blocks[i].Chunks?.Count ?? -1);
            }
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
        public void RowNumbersCountRecordsNotPathValues()
        {
            var payload = Concat(Column(1, 1, "A"), Row(1, 5, Value(1, "a")), Row(1, 9, Value(1, "b")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, "A", "a"), (2, "A", "b"));
        }

        [Fact]
        public void ColumnGoingBackwardsInTheSamePathRowStartsANewRow()
        {
            var payload = Concat(Column(1, 1, "A"), Column(1, 2, "B"), Row(1, 1, Value(2, "b"), Value(1, "a")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, "B", "b"), (2, "A", "a"));
        }

        [Fact]
        public void SegmentsOfALongValueAreJoinedIntoOneValue()
        {
            var payload = Concat(Column(1, 1, "A"), LongValue(1, 1, 1, Segment(1, "Lo"), Segment(2, "ng")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, "A", "Long"));
        }

        [Fact]
        public void LongValueAfterAShortValueInTheSameRow()
        {
            var payload = Concat(
                Column(1, 1, "A"), Column(1, 2, "B"),
                Row(1, 1, Value(1, "a")),
                LongValue(1, 1, 2, Segment(1, "Lo"), Segment(2, "ng")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, "A", "a"), (1, "B", "Long"));
        }

        // Pushes the two-byte path value 0x80 + (col << 8) + rep, the long-value node of repetition rep of column col.
        private static byte[] PushRepetition(int col, int rep) => new byte[] { 0x28, (byte)col, (byte)rep };

        [Fact]
        public void LongValueWithATwoByteColumnPathCarriesTheRepetition()
        {
            var payload = Concat(
                Column(1, 1, "A"),
                Row(1, 1, Value(1, "a")),
                PushTable(1), Push5, PushValue(1), PushRepetition(1, 2), Segment(1, "b"), Pop, Pop, Pop, Pop);
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, "A", "a\u001Db"));
        }

        [Fact]
        public void FreshLongValueWithATwoByteColumnPathStartsWithOneSeparator()
        {
            var payload = Concat(
                Column(1, 1, "A"),
                PushTable(1), Push5, PushValue(1), PushRepetition(1, 2), Segment(1, "b"), Pop, Pop, Pop, Pop);
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, "A", "\u001Db"));
        }

        [Fact]
        public void LongValueContinuesAcrossALeafBoundary()
        {
            var leaf1 = Concat(Column(1, 1, "A"), PushTable(1), Push5, PushValue(1), PushValue(1), Segment(1, "Lo"));
            var leaf2 = Concat(LongValue(1, 1, 1, Segment(2, "ng")), Row(1, 2, Value(1, "z")));
            var values = Read(Chain((0, 3, leaf1), (2, 0, leaf2)), 1, out var error);
            Assert.Equal(FmpError.Ok, error);
            AssertValues(values, (1, "A", "Long"), (2, "A", "z"));
        }

        [Fact]
        public void LevelFourChunkWhoseRowDoesNotAdvanceIsNotALongValue()
        {
            var payload = Concat(
                Column(1, 1, "A"), Column(1, 2, "B"),
                Row(1, 1, Value(2, "b")),
                LongValue(1, 1, 1, Segment(1, "no")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, "B", "b"));
        }

        [Fact]
        public void SegmentsAtRecordLevelAreSeparateValues()
        {
            var payload = Concat(Column(1, 1, "A"), Row(1, 1, Segment(1, "p"), Segment(1, "q")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, "A", "p"), (1, "A", "q"));
        }

        [Fact]
        public void RepetitionsAreJoinedWithEmptySlotsForMissingOnes()
        {
            var payload = Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a"), Rep(1, 3, "c")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, "A", "a\u001D\u001Dc"));
        }

        [Fact]
        public void FirstStoredRepetitionTwoStartsWithOneSeparator()
        {
            var payload = Concat(Column(1, 1, "A"), Row(1, 1, Rep(1, 2, "b")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, "A", "\u001Db"));
        }

        [Fact]
        public void LowerRepetitionAfterAHigherOneAddsOneSeparator()
        {
            var payload = Concat(Column(1, 1, "A"), Row(1, 1, Rep(1, 3, "c"), Rep(1, 2, "b")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, "A", "\u001D\u001Dc\u001Db"));
        }

        [Fact]
        public void TwoByteSegmentKeyCarriesTheRepetition()
        {
            var payload = Concat(Column(1, 1, "A"), Row(1, 1, Segment2(1, 2, "b")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, "A", "\u001Db"));
        }

        [Fact]
        public void SecondCompleteValueForTheSameFieldIsDeliveredSeparately()
        {
            var payload = Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "one"), Value(1, "two")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, "A", "one"), (1, "A", "two"));
        }

        [Fact]
        public void KeyPastTheColumnCountIsIgnored()
        {
            var payload = Concat(Column(1, 1, "A"), Row(1, 1, Value(2, "z"), Value(1, "a")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, "A", "a"));
        }

        [Fact]
        public void B7ValueOfAColumnWithNoNameIsDropped()
        {
            var payload = Concat(Column(1, 2, "B"), Row(1, 1, Value(1, "lost"), Value(2, "b")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, "B", "b"));
        }

        [Fact]
        public void B7Key252IsSkippedEvenWhenItNamesAColumn()
        {
            var payload = Concat(Column(1, 252, "M"), Column(1, 1, "A"), Row(1, 1, Value(252, "meta"), Value(1, "a")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, "A", "a"));
        }

        [Fact]
        public void B7RichTextKeyZeroOfALongValueIsSkipped()
        {
            var payload = Concat(Column(1, 1, "A"), LongValue(1, 1, 1, Value(0, "rtf"), Segment(1, "v")));
            AssertValues(Read(Chain((0, 0, payload)), 1, out _), (1, "A", "v"));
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
            AssertValues(values, (1, "One", "a"), (2, "One", "b"));
        }

        [Fact]
        public void AbortStopsTheWalkWithUserAborted()
        {
            var leaf1 = Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a")), Row(1, 2, Value(1, "b")), Row(1, 3, Value(1, "c")));
            var leaf2 = Row(1, 4, Value(1, "d"));
            var file = Chain((0, 3, leaf1), (2, 0, leaf2));
            var values = Read(file, 1, out var error, FmpHandlerStatus.Abort);
            Assert.Equal(FmpError.UserAborted, error);
            AssertValues(values, (1, "A", "a"));
        }

        [Fact]
        public void AbortInsideAFailedBlocksPartialChainIsDiscardedAndTheParseCodeWins()
        {
            var leaf1 = Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a")));
            var leaf2 = Concat(Row(1, 2, Value(1, "b")), PushTable(1), Push5, PushValue(3), Value(1, "c"), new byte[] { 0x41 });
            var values = Read(Chain((0, 3, leaf1), (2, 0, leaf2)), 1, out var error, FmpHandlerStatus.Abort);
            Assert.Equal(FmpError.UnrecognizedCode, error);
            AssertValues(values, (1, "A", "a"));
        }

        [Fact]
        public void SkipBehavesLikeOk()
        {
            var payload = Concat(Column(1, 1, "A"), Row(1, 1, Value(1, "a")), Row(1, 2, Value(1, "b")));
            var values = Read(Chain((0, 0, payload)), 1, out var error, FmpHandlerStatus.Skip);
            Assert.Equal(FmpError.Ok, error);
            AssertValues(values, (1, "A", "a"), (2, "A", "b"));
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
            AssertValues(values, (1, "A", "a"), (2, "A", "b"));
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
            var e = Assert.Throws<ArgumentNullException>(() => file.ReadValues(null!, (row, column, value) =>
            {
                calls++;
                return FmpHandlerStatus.Ok;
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
                file.ReadValues(Table(1), (row, column, value) => throw new InvalidOperationException()));
        }
    }
}
