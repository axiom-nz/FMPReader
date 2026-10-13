using System.Collections.Generic;
using System.IO;
using Xunit;

namespace FmpReader.Tests
{
    public class FmpFileListTablesTests
    {
        private static readonly byte[] Push3 = { 0x20, 0x03 };
        private static readonly byte[] Push4 = { 0x20, 0x04 };
        private static readonly byte[] Push16 = { 0x20, 0x10 };
        private static readonly byte[] Push5 = { 0x20, 0x05 };
        private static readonly byte[] Pop = { 0x40 };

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

        // Pushes the two-byte path value 128 + n, the node of table n under [3][16][5].
        private static byte[] PushTable(int n) => new byte[] { 0x28, 0x80, (byte)n };

        // A FIELD_REF_SIMPLE with key 16 and the name inline.
        private static byte[] InlineName(string s, byte mask = 0) => Concat(new byte[] { 0x06, 0x10, (byte)s.Length }, Masked(s, mask));

        // A DATA_SEGMENT with index seg carrying one part of a name.
        private static byte[] Segment(int seg, string s) => Concat(new byte[] { 0x07, (byte)seg, 0x00, (byte)s.Length }, Masked(s, 0));

        // The table metadata node [3][16][5][128 + n] holding an inline name, popped back to level 0.
        private static byte[] Table(int n, string name) => Concat(Push3, Push16, Push5, PushTable(n), InlineName(name), Pop, Pop, Pop, Pop);

        private static void AssertTables(IReadOnlyList<FmpTable> tables, params (int Index, string Name)[] expected)
        {
            Assert.Equal(expected.Length, tables.Count);
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.Equal(expected[i].Index, tables[i].Index);
                Assert.Equal(expected[i].Name, tables[i].Name);
            }
        }

        [Fact]
        public void ListsOneTableDecodedWithTheFileMask()
        {
            var file = Chain((0, 0, Concat(Push3, Push16, Push5, PushTable(1), InlineName("Patients", 0x5A))));
            file.Header = new Header { VersionNum = 12, XorMask = 0x5A };
            AssertTables(file.ListTables(), (1, "Patients"));
        }

        [Fact]
        public void ListsTablesInIndexOrderWhenTheFileListsTableTwoFirst()
        {
            var file = Chain((0, 0, Concat(Table(2, "Two"), Table(1, "One"))));
            AssertTables(file.ListTables(), (1, "One"), (2, "Two"));
        }

        [Fact]
        public void TableIndexZeroIsSkipped()
        {
            var file = Chain((0, 0, Table(0, "Zero")));
            Assert.Empty(file.ListTables());
        }

        [Fact]
        public void IndexesWithNoNameAreSquashed()
        {
            var file = Chain((0, 0, Concat(Table(0, "Zero"), Table(3, "Three"))));
            AssertTables(file.ListTables(), (3, "Three"));
        }

        [Fact]
        public void PathPastThreeEndsOnlyTheCurrentBlocksChain()
        {
            // A push is stamped with the level below it and a pop clears its entry first, so only a chunk under [4] sees path[0] = 4.
            var leaf1 = Concat(Table(1, "One"), Push4, new byte[] { 0x06, 0x11, 0x01, (byte)'x' }, Pop, Table(2, "Lost"));
            var leaf2 = Table(3, "Three");
            var file = Chain((0, 3, leaf1), (2, 0, leaf2));
            AssertTables(file.ListTables(), (1, "One"), (3, "Three"));
        }

        [Fact]
        public void SegmentOneResetsTheNameAndLaterSegmentsAppend()
        {
            var payload = Concat(
                Push3, Push16, Push5, PushTable(1), InlineName("Old"),
                Push16, Segment(1, "Abc"), Segment(2, "def"), Pop);
            var file = Chain((0, 0, payload));
            AssertTables(file.ListTables(), (1, "Abcdef"));
        }

        // A table name whose last character ends at byte 64 (FFFD in compat) or straddles bytes 64 and 65 (a clean cut in compat).
        [Theory]
        [InlineData(62, new byte[] { 0xE9 }, "\u00E9", "\uFFFD")]
        [InlineData(61, new byte[] { 0x0E, 0x4E, 0x2D }, "\u4E2D", "\uFFFD")]
        [InlineData(63, new byte[] { 0xE9 }, "\u00E9", "")]
        [InlineData(62, new byte[] { 0x0E, 0x4E, 0x2D }, "\u4E2D", "")]
        public void TableNameAtThe64ByteBoundaryIsWholeOnlyInFaithfulModeB2(int prefix, byte[] tail, string character, string compatTail)
        {
            var raw = Concat(Masked(new string('t', prefix), 0), tail);
            var file = Chain((0, 0, Concat(Push3, Push16, Push5, PushTable(1), new byte[] { 0x06, 0x10, (byte)raw.Length }, raw)));
            AssertTables(file.ListTables(), (1, new string('t', prefix) + character));
            file.FmptoolsCompatibleText = true;
            var compat = file.ListTables();
            AssertTables(compat, (1, new string('t', prefix) + compatTail));
            Assert.Equal(compatTail.Length == 0 ? prefix : 63, compat[0].Utf8Name.Length);
        }

        [Theory]
        [InlineData(65)]
        [InlineData(200)]
        public void LongTableNameIsWholeInFaithfulModeAndCutAt63BytesInCompatModeB2(int length)
        {
            string name = new string('t', length - 1) + "z";
            var file = Chain((0, 0, Table(1, name)));
            AssertTables(file.ListTables(), (1, name));
            file.FmptoolsCompatibleText = true;
            AssertTables(file.ListTables(), (1, name.Substring(0, 63)));
        }

        [Fact]
        public void SegmentedTableNamePast64BytesIsWholeInFaithfulModeB2()
        {
            var payload = Concat(
                Push3, Push16, Push5, PushTable(1),
                Push16, Segment(1, new string('a', 100)), Segment(2, new string('b', 100)), Pop);
            var file = Chain((0, 0, payload));
            AssertTables(file.ListTables(), (1, new string('a', 100) + new string('b', 100)));
            file.FmptoolsCompatibleText = true;
            AssertTables(file.ListTables(), (1, new string('a', 63)));
        }

        [Fact]
        public void TableNameKeepsLeadingSpacesAndTabsOnlyInFaithfulModeB3B8()
        {
            var file = Chain((0, 0, Table(1, "  a\tb")));
            AssertTables(file.ListTables(), (1, "  a\tb"));
            file.FmptoolsCompatibleText = true;
            AssertTables(file.ListTables(), (1, "a b"));
        }

        [Fact]
        public void SegmentTwoAloneStartsAFreshTableName()
        {
            var payload = Concat(Push3, Push16, Push5, PushTable(1), Push16, Segment(2, "def"), Pop);
            var file = Chain((0, 0, payload));
            AssertTables(file.ListTables(), (1, "def"));
        }

        public static IEnumerable<object[]> PathForms => new[]
        {
            new object[] { Concat(Push3, Push16, Push5, new byte[] { 0x20, 0x81 }, InlineName("One")), 1, "One" },
            new object[] { Concat(Push3, Push16, Push5, new byte[] { 0x30, 0xC0, 0x00, 0x02 }, InlineName("Two")), 16386, "Two" },
            new object[] { Concat(Push3, Push16, Push5, new byte[] { 0x30, 0xC1, 0x46, 0xA1 }, InlineName("Big")), 0, "" },
            new object[] { Concat(new byte[] { 0x28, 0x00, 0x01 }, Push16, Pop, Pop, Table(1, "One")), 0, "" },
            new object[] { Concat(Push3, Push16, Push5, new byte[] { 0x30, 0xC1, 0x46, 0xA0 }, InlineName("Max")), 100000, "Max" },
            new object[] { Concat(Push3, Push16, Push5, new byte[] { 0x20, 0x7F }, InlineName("Low")), 0, "" },
        };

        // 1-byte 0x81 and 3-byte 0x4082 table nodes list; a 3-byte node past 128 + FmpMaxIndex is dropped; a 2-byte path[0] of 129 ends the chain before table 1.
        [Theory]
        [MemberData(nameof(PathForms))]
        public void PathValueFormsReachTheHandler(byte[] payload, int index, string name)
        {
            var tables = Chain((0, 0, payload)).ListTables();
            if (index == 0)
                Assert.Empty(tables);
            else
                AssertTables(tables, (index, name));
        }

        [Fact]
        public void ParseErrorThrowsAfterReportingPartialResults()
        {
            var leaf1 = Table(1, "One");
            var leaf2 = Concat(Push3, Push16, Push5, PushTable(2), InlineName("Two"), new byte[] { 0x41 });
            var file = Chain((0, 3, leaf1), (2, 0, leaf2));
            var diag = new StringWriter { NewLine = "\n" };
            file.Diagnostics = diag;
            var e = Assert.Throws<FmpException>(() => file.ListTables());
            Assert.Equal(FmpError.UnrecognizedCode, e.Code);
            Assert.Equal(" **** UNRECOGNIZED CODE 0x41 @ [15] *****\nERROR processing block, reporting partial results...\n", diag.ToString());
        }

        [Fact]
        public void ANameUnderSchemaNodeTwoIsNotATable()
        {
            var under2 = Concat(new byte[] { 0x20, 0x02 }, Push16, Push5, PushTable(1), InlineName("X"), Pop, Pop, Pop, Pop);
            var file = Chain((0, 0, Concat(under2, Table(2, "Two"))));
            AssertTables(file.ListTables(), (2, "Two"));
        }

        [Fact]
        public void NonNameChunksUnderATableNodeAreIgnored()
        {
            var key17 = Concat(new byte[] { 0x06, 0x11, 0x01 }, Masked("x", 0));
            var file = Chain((0, 0, Concat(Push3, Push16, Push5, PushTable(1), key17, Pop, Pop, Pop, Pop, Table(2, "Two"))));
            AssertTables(file.ListTables(), (2, "Two"));
        }
    }
}
