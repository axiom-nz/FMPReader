using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace FmpReader.Tests
{
    public class FmpFileListColumnsTests
    {
        private static readonly byte[] Push3 = { 0x20, 0x03 };
        private static readonly byte[] Push4 = { 0x20, 0x04 };
        private static readonly byte[] Push5 = { 0x20, 0x05 };
        private static readonly byte[] Push16 = { 0x20, 0x10 };
        private static readonly byte[] Pop = { 0x40 };

        // A FIELD_REF_SIMPLE with key 17, which no walker reads; it lets the handler see the path pushed above it.
        private static readonly byte[] Key17 = { 0x06, 0x11, 0x01, (byte)'x' };

        // Builds a leaf chain root + leaves, where leaves[i] is (prevId, nextId, payload); ids start at 2.
        private static FmpFile Chain(params (int Prev, int Next, byte[] Payload)[] leaves)
        {
            var blocks = new Block[leaves.Length + 1];
            blocks[0] = new Block { Level = 2 };
            for (int i = 0; i < leaves.Length; i++)
                blocks[i + 1] = new Block { Level = 0, PrevId = leaves[i].Prev, NextId = leaves[i].Next, Payload = leaves[i].Payload };
            return new FmpFile { Header = new Header { VersionNum = 12 }, BlockSource = new ArrayBlockSource(blocks) };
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

        // Pushes the one-byte path value c, the node of column c (c < 128).
        private static byte[] PushColumn(int c) => new byte[] { 0x20, (byte)c };

        // A FIELD_REF_SIMPLE with key 16 and the name inline.
        private static byte[] InlineName(string s, byte mask = 0) => Concat(new byte[] { 0x06, 0x10, (byte)s.Length }, Masked(s, mask));

        // A DATA_SEGMENT with index seg carrying one part of a name.
        private static byte[] Segment(int seg, string s) => Concat(new byte[] { 0x07, (byte)seg, 0x00, (byte)s.Length }, Masked(s, 0));

        // The column metadata node [128 + t][3][5][c] holding an inline name, popped back to level 0.
        private static byte[] Column(int t, int c, string name) =>
            Concat(PushTable(t), Push3, Push5, PushColumn(c), InlineName(name), Pop, Pop, Pop, Pop);

        private static FmpTable Table(int t) => new FmpTable { Index = t };

        private static void AssertColumns(IReadOnlyList<FmpColumn> columns, params (int Index, string Name)[] expected)
        {
            Assert.Equal(expected.Length, columns.Count);
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.Equal(expected[i].Index, columns[i].Index);
                Assert.Equal(expected[i].Name, columns[i].Name);
            }
        }

        [Fact]
        public void ListsOneColumnDecodedWithTheFileMask()
        {
            var file = Chain((0, 0, Concat(PushTable(1), Push3, Push5, PushColumn(1), InlineName("Name", 0x5A))));
            file.Header = new Header { VersionNum = 12, XorMask = 0x5A };
            var error = file.TryListColumns(Table(1), out var columns);
            Assert.Equal(FmpError.Ok, error);
            AssertColumns(columns, (1, "Name"));
        }

        [Fact]
        public void ColumnWithoutAFieldDefinitionHasTheDefaults()
        {
            var columns = Chain((0, 0, Column(1, 1, "Name"))).ListColumns(Table(1));
            Assert.Equal(FmpColumnType.Unknown, columns[0].Type);
            Assert.Equal(FmpFieldKind.Unknown, columns[0].Kind);
            Assert.True(columns[0].HasRecordValues);
            Assert.Equal(1, columns[0].MaxRepetitions);
            Assert.Null(columns[0].Comment);
            Assert.Null(columns[0].NextSerialValue);
        }

        [Fact]
        public void ListsColumnsInIndexOrderWhenTheFileListsColumnTwoFirst()
        {
            var file = Chain((0, 0, Concat(Column(1, 2, "Two"), Column(1, 1, "One"))));
            AssertColumns(file.ListColumns(Table(1)), (1, "One"), (2, "Two"));
        }

        [Fact]
        public void ColumnIndexZeroIsSkipped()
        {
            var error = Chain((0, 0, Column(1, 0, "Zero"))).TryListColumns(Table(1), out var columns);
            Assert.Equal(FmpError.Ok, error);
            Assert.Empty(columns);
        }

        [Fact]
        public void IndexesWithNoNameAreSquashed()
        {
            var file = Chain((0, 0, Concat(Column(1, 1, "A"), Column(1, 3, "C"))));
            AssertColumns(file.ListColumns(Table(1)), (1, "A"), (3, "C"));
        }

        [Fact]
        public void NamesOutsideTheThreeFiveNodeAreIgnored()
        {
            var payload = Concat(
                PushTable(1), Push4, Push5, PushColumn(1), InlineName("Wrong"), Pop, Pop, Pop, Pop,
                PushTable(1), Push3, Push16, PushColumn(2), InlineName("Wrong"), Pop, Pop, Pop, Pop);
            Assert.Empty(Chain((0, 0, payload)).ListColumns(Table(1)));
        }

        [Fact]
        public void OnlyTheTargetTablesColumnsAreListedAndALaterTableEndsTheBlock()
        {
            // A push is stamped with the level below it and a pop clears its entry first, so only Key17 sees path[0] = 131.
            var leaf1 = Concat(
                Column(1, 3, "Other"), Column(2, 1, "One"),
                PushTable(3), Key17, Pop,
                Column(2, 3, "Lost"));
            var leaf2 = Column(2, 2, "Two");
            var file = Chain((0, 3, leaf1), (2, 0, leaf2));
            var error = file.TryListColumns(Table(2), out var columns);
            Assert.Equal(FmpError.Ok, error);
            AssertColumns(columns, (1, "One"), (2, "Two"));
        }

        [Theory]
        [InlineData(65)]
        [InlineData(200)]
        public void LongColumnNameIsWholeInFaithfulModeAndCutAt63BytesInCompatModeB2(int length)
        {
            string name = new string('c', length - 1) + "z";
            var file = Chain((0, 0, Column(1, 1, name)));
            AssertColumns(file.ListColumns(Table(1)), (1, name));
            file.FmptoolsCompatibleText = true;
            AssertColumns(file.ListColumns(Table(1)), (1, name.Substring(0, 63)));
        }

        // A column name whose last character ends at byte 64 (FFFD in compat) or straddles bytes 64 and 65 (a clean cut in compat).
        [Theory]
        [InlineData(62, new byte[] { 0xE9 }, "\u00E9", "\uFFFD")]
        [InlineData(61, new byte[] { 0x0E, 0x4E, 0x2D }, "\u4E2D", "\uFFFD")]
        [InlineData(63, new byte[] { 0xE9 }, "\u00E9", "")]
        [InlineData(62, new byte[] { 0x0E, 0x4E, 0x2D }, "\u4E2D", "")]
        public void ColumnNameAtThe64ByteBoundaryIsWholeOnlyInFaithfulModeB2(int prefix, byte[] tail, string character, string compatTail)
        {
            var raw = Concat(Masked(new string('c', prefix), 0), tail);
            var payload = Concat(PushTable(1), Push3, Push5, PushColumn(1), new byte[] { 0x06, 0x10, (byte)raw.Length }, raw, Pop, Pop, Pop, Pop);
            var file = Chain((0, 0, payload));
            AssertColumns(file.ListColumns(Table(1)), (1, new string('c', prefix) + character));
            file.FmptoolsCompatibleText = true;
            var compat = Assert.Single(file.ListColumns(Table(1)));
            Assert.Equal(new string('c', prefix) + compatTail, compat.Name);
            Assert.Equal(compatTail.Length == 0 ? prefix : 63, compat.Utf8Name.Length);
        }

        [Fact]
        public void ColumnNameKeepsLeadingSpacesOnlyInFaithfulModeB8()
        {
            var file = Chain((0, 0, Column(1, 1, " Notes")));
            AssertColumns(file.ListColumns(Table(1)), (1, " Notes"));
            file.FmptoolsCompatibleText = true;
            AssertColumns(file.ListColumns(Table(1)), (1, "Notes"));
        }

        [Fact]
        public void SegmentOneResetsTheNameAndLaterSegmentsAppend()
        {
            var payload = Concat(
                PushTable(1), Push3, Push5, PushColumn(1), InlineName("Old"),
                Push16, Segment(1, "Abc"), Segment(2, "def"), Pop);
            AssertColumns(Chain((0, 0, payload)).ListColumns(Table(1)), (1, "Abcdef"));
        }

        [Fact]
        public void ParseErrorReturnsTheFirstLeafsColumnsAndTheCode()
        {
            var leaf1 = Column(1, 1, "One");
            var leaf2 = Concat(PushTable(1), Push3, Push5, PushColumn(2), new byte[] { 0x41 }, InlineName("Two"));
            var file = Chain((0, 3, leaf1), (2, 0, leaf2));
            var diag = new StringWriter { NewLine = "\n" };
            file.Diagnostics = diag;
            var error = file.TryListColumns(Table(1), out var columns);
            Assert.Equal(FmpError.UnrecognizedCode, error);
            AssertColumns(columns, (1, "One"));
            Assert.Equal(" **** UNRECOGNIZED CODE 0x41 @ [9] *****\nERROR processing block, reporting partial results...\n", diag.ToString());
        }

        [Fact]
        public void ParseErrorStillHandlesTheChunksBeforeIt()
        {
            var leaf1 = Column(1, 1, "One");
            var leaf2 = Concat(PushTable(1), Push3, Push5, PushColumn(2), InlineName("Two"), new byte[] { 0x41 });
            var file = Chain((0, 3, leaf1), (2, 0, leaf2));
            var error = file.TryListColumns(Table(1), out var columns);
            Assert.Equal(FmpError.UnrecognizedCode, error);
            AssertColumns(columns, (1, "One"), (2, "Two"));
        }

        [Fact]
        public void SegmentTwoAloneStartsAFreshColumnName()
        {
            var payload = Concat(PushTable(1), Push3, Push5, PushColumn(1), Push16, Segment(2, "def"), Pop);
            AssertColumns(Chain((0, 0, payload)).ListColumns(Table(1)), (1, "def"));
        }

        public static IEnumerable<object[]> PathForms => new[]
        {
            new object[] { Concat(PushTable(1), Push3, Push5, new byte[] { 0x20, 0x81 }, InlineName("Q")), 129, 1 },
            new object[] { Concat(PushTable(1), Push3, Push5, new byte[] { 0x28, 0x80, 0x05 }, InlineName("Q")), 133, 1 },
            new object[] { Concat(PushTable(1), Push3, Push5, new byte[] { 0x30, 0xC0, 0x00, 0x02 }, InlineName("Q")), 16514, 1 },
            new object[] { Concat(new byte[] { 0x30, 0xC0, 0x00, 0x01 }, Push3, Push5, PushColumn(1), InlineName("Q")), 1, 16385 },
            new object[] { Concat(new byte[] { 0x20, 0x81 }, Push3, Push5, PushColumn(1), InlineName("Q")), 1, 1 },
        };

        // Column indexes are the raw path value (no - 128); the table node matches in 1-, 2- and 3-byte forms (3-byte node 0x4081 is table 16385).
        [Theory]
        [MemberData(nameof(PathForms))]
        public void PathValueFormsReachTheHandler(byte[] payload, int index, int table)
        {
            AssertColumns(Chain((0, 0, payload)).ListColumns(Table(table)), (index, "Q"));
        }

        public static IEnumerable<object[]> NonNameChunks => new[]
        {
            new object[] { Concat(PushTable(1), Push3, Push5, PushColumn(1), Key17) },
            new object[] { Concat(PushTable(1), Push3, Push5, PushColumn(1), Segment(1, "z")) },
            new object[] { Concat(PushTable(1), Push3, Push5, PushColumn(1), new byte[] { 0x20, 0x11 }, Segment(1, "z")) },
            new object[] { Concat(PushTable(1), Push3, Push5, PushColumn(1), Push16, new byte[] { 0x20, 0x01 }, Segment(1, "z")) },
        };

        // A key-17 ref or a segment at level 4, a segment under [17], and a segment at level 6 carry no name.
        [Theory]
        [MemberData(nameof(NonNameChunks))]
        public void HandlerIgnoresNonNameChunksUnderAColumnNode(byte[] payload)
        {
            Assert.Empty(Chain((0, 0, payload)).ListColumns(Table(1)));
        }

        [Fact]
        public void EmptyNameStillListsTheColumn()
        {
            var payload = Concat(PushTable(1), Push3, Push5, PushColumn(1), new byte[] { 0x06, 0x10, 0x00 });
            AssertColumns(Chain((0, 0, payload)).ListColumns(Table(1)), (1, ""));
        }

        [Fact]
        public void NullTableThrowsBeforeAnyWalk()
        {
            var file = Chain((0, 0, new byte[] { 0x41 }));
            var diag = new StringWriter();
            file.Diagnostics = diag;
            var e = Assert.Throws<ArgumentNullException>(() => file.ListColumns(null!));
            Assert.Equal("table", e.ParamName);
            Assert.Equal("", diag.ToString());
        }

        [Fact]
        public void TryListColumnsWithANullTableThrowsBeforeAnyWalk()
        {
            var file = Chain((0, 0, new byte[] { 0x41 }));
            var diag = new StringWriter();
            file.Diagnostics = diag;
            Assert.Equal("table", Assert.Throws<ArgumentNullException>(() => file.TryListColumns(null!, out _)).ParamName);
            Assert.Equal("", diag.ToString());
        }

        [Fact]
        public void ListColumnsThrowsTheCodeWhereTryListColumnsReturnsThePartialList()
        {
            FmpFile Failing() => Chain((0, 3, Column(1, 1, "One")), (2, 0, Concat(PushTable(1), Push3, Push5, PushColumn(2), new byte[] { 0x41 }, InlineName("Two"))));
            var e = Assert.Throws<FmpException>(() => Failing().ListColumns(Table(1)));
            Assert.Equal(FmpError.UnrecognizedCode, e.Code);
            var error = Failing().TryListColumns(Table(1), out var columns);
            Assert.Equal(FmpError.UnrecognizedCode, error);
            AssertColumns(columns, (1, "One"));
        }

        [Fact]
        public void ListColumnsAndTryListColumnsAgreeOnACleanWalk()
        {
            var payload = Concat(Column(1, 1, "One"), Column(1, 2, "Two"));
            Assert.Equal(FmpError.Ok, Chain((0, 0, payload)).TryListColumns(Table(1), out var tried));
            AssertColumns(tried, (1, "One"), (2, "Two"));
            AssertColumns(Chain((0, 0, payload)).ListColumns(Table(1)), (1, "One"), (2, "Two"));
        }
    }
}
