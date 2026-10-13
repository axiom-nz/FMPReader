using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace FmpReader.Tests
{
    public class FmpFileColumnMetadataTests
    {
        private static readonly byte[] Push3 = { 0x20, 0x03 };
        private static readonly byte[] Push4 = { 0x20, 0x04 };
        private static readonly byte[] Push5 = { 0x20, 0x05 };
        private static readonly byte[] Push12 = { 0x20, 0x0C };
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

        // Pushes the two-byte path value 128 + t, the node of table t.
        private static byte[] PushTable(int t) => new byte[] { 0x28, 0x80, (byte)t };

        // Pushes the one-byte path value v (v != 0xFE).
        private static byte[] PushValue(int v) => new byte[] { 0x20, (byte)v };

        // A FIELD_REF_SIMPLE with a one-byte key and its data inline (code 0x06).
        private static byte[] Ref(int key, byte[] data) => Concat(new byte[] { 0x06, (byte)key, (byte)data.Length }, data);

        private static byte[] Ref(int key, string s, byte mask = 0) => Ref(key, Masked(s, mask));

        // A DATA_SEGMENT with index seg.
        private static byte[] Segment(int seg, string s, byte mask = 0) => Concat(new byte[] { 0x07, (byte)seg, 0x00, (byte)s.Length }, Masked(s, mask));

        // A FIELD_REF_SIMPLE with the 2-byte key 0x80 + (col << 8) + rep (code 0x0E).
        private static byte[] Rep(int col, int rep, string s) => Concat(new byte[] { 0x0E, (byte)col, (byte)rep, (byte)s.Length }, Masked(s, 0));

        // The field node [128 + t][3][5][c] holding chunks, popped back to level 0.
        private static byte[] Field(int t, int c, params byte[][] chunks) =>
            Concat(PushTable(t), Push3, Push5, PushValue(c), Concat(chunks), Pop, Pop, Pop, Pop);

        // A 26-byte key 2 record with the given bytes set.
        private static byte[] Definition(params (int Offset, byte Value)[] bytes)
        {
            var record = new byte[26];
            record[19] = 1;
            record[25] = 1;
            foreach (var (offset, value) in bytes)
                record[offset] = value;
            return record;
        }

        // Lists table 1 of a one-leaf chain holding column 1 with a name and the given extra chunks.
        private static FmpColumn OneColumn(params byte[][] chunks)
        {
            var columns = Chain((0, 0, Field(1, 1, Concat(Ref(16, "F"), Concat(chunks))))).ListColumns(Table(1), out var error);
            Assert.Equal(FmpError.Ok, error);
            return Assert.Single(columns);
        }

        private static FmpColumn WithDefinition(params (int Offset, byte Value)[] bytes) => OneColumn(Ref(2, Definition(bytes)));

        private static FmpTable Table(int t) => new FmpTable { Index = t };

        private static string FixturePath(string relative) => Path.Combine(AppContext.BaseDirectory, "fixtures", relative);

        private static FmpColumn FixtureColumn(string fixture, string tableName, string columnName)
        {
            using var file = FmpFile.Open(FixturePath(fixture));
            foreach (var table in file.ListTables())
            {
                if (table.Name != tableName)
                    continue;
                foreach (var column in file.ListColumns(table, out _))
                {
                    if (column.Name == columnName)
                        return column;
                }
            }
            throw new InvalidOperationException(tableName + "::" + columnName + " not found");
        }

        private static void AssertDefaults(FmpColumn column)
        {
            Assert.Equal(FmpColumnType.Unknown, column.Type);
            Assert.Equal(FmpFieldKind.Unknown, column.Kind);
            Assert.False(column.IsGlobal);
            Assert.True(column.IsStored);
            Assert.True(column.HasRecordValues);
            Assert.Equal(1, column.MaxRepetitions);
            Assert.False(column.IsIndexed);
            Assert.Equal(FmpAutoEnter.None, column.AutoEnter);
        }

        [Theory]
        [InlineData(0, FmpFieldKind.Unknown)]
        [InlineData(1, FmpFieldKind.Normal)]
        [InlineData(2, FmpFieldKind.Calculation)]
        [InlineData(3, FmpFieldKind.Summary)]
        [InlineData(4, FmpFieldKind.Unknown)]
        [InlineData(0xFF, FmpFieldKind.Unknown)]
        public void Byte0IsTheKind(int value, FmpFieldKind kind)
        {
            Assert.Equal(kind, WithDefinition((0, (byte)value)).Kind);
        }

        [Theory]
        [InlineData(0, FmpColumnType.Unknown)]
        [InlineData(1, FmpColumnType.Text)]
        [InlineData(2, FmpColumnType.Number)]
        [InlineData(3, FmpColumnType.Date)]
        [InlineData(4, FmpColumnType.Time)]
        [InlineData(5, FmpColumnType.Timestamp)]
        [InlineData(6, FmpColumnType.Container)]
        [InlineData(7, FmpColumnType.Unknown)]
        [InlineData(0xFF, FmpColumnType.Unknown)]
        public void Byte1IsTheType(int value, FmpColumnType type)
        {
            Assert.Equal(type, WithDefinition((0, 1), (1, (byte)value)).Type);
        }

        [Theory]
        [InlineData(1, 0x00, false, true, true)]
        [InlineData(1, 0x01, true, true, false)]
        [InlineData(2, 0x02, false, false, false)]
        [InlineData(2, 0x03, true, false, false)]
        [InlineData(1, 0x04, false, true, true)]
        [InlineData(1, 0x0C, false, true, true)]
        [InlineData(3, 0x00, false, false, false)]
        [InlineData(0, 0x00, false, true, true)]
        [InlineData(0, 0x01, true, true, false)]
        public void Byte9AndKindGiveTheStorageFlags(int kind, int flags, bool isGlobal, bool isStored, bool hasRecordValues)
        {
            var column = WithDefinition((0, (byte)kind), (1, 1), (9, (byte)flags));
            Assert.Equal(isGlobal, column.IsGlobal);
            Assert.Equal(isStored, column.IsStored);
            Assert.Equal(hasRecordValues, column.HasRecordValues);
        }

        [Theory]
        [InlineData(0x00, false)]
        [InlineData(0x20, true)]
        [InlineData(0x80, true)]
        [InlineData(0xA0, true)]
        [InlineData(0x01, true)]
        public void Byte8NonzeroIsIndexed(int value, bool indexed)
        {
            Assert.Equal(indexed, WithDefinition((0, 1), (8, (byte)value)).IsIndexed);
        }

        [Theory]
        [InlineData(0x00, FmpAutoEnter.None)]
        [InlineData(0x01, FmpAutoEnter.CreationOrModification)]
        [InlineData(0x02, FmpAutoEnter.Serial)]
        [InlineData(0x04, FmpAutoEnter.Data)]
        [InlineData(0x08, FmpAutoEnter.Calculated)]
        [InlineData(0x0A, FmpAutoEnter.Serial | FmpAutoEnter.Calculated)]
        [InlineData(0x20, FmpAutoEnter.None)]
        [InlineData(0x80, FmpAutoEnter.None)]
        [InlineData(0xA2, FmpAutoEnter.Serial)]
        [InlineData(0xFF, FmpAutoEnter.CreationOrModification | FmpAutoEnter.Serial | FmpAutoEnter.Data | FmpAutoEnter.Calculated)]
        public void Byte11LowFourBitsAreTheAutoEnterSource(int value, FmpAutoEnter autoEnter)
        {
            Assert.Equal(autoEnter, WithDefinition((0, 1), (11, (byte)value)).AutoEnter);
        }

        [Theory]
        [InlineData(0x00, 0x00, 1)]
        [InlineData(0x00, 0x01, 1)]
        [InlineData(0x00, 0x64, 100)]
        [InlineData(0x01, 0xF4, 500)]
        [InlineData(0xFF, 0xFF, 65535)]
        public void Bytes24And25AreTheRepetitionsBigEndian(int high, int low, int repetitions)
        {
            Assert.Equal(repetitions, WithDefinition((0, 1), (24, (byte)high), (25, (byte)low)).MaxRepetitions);
        }

        [Fact]
        public void MissingKey2GivesTheDefaults()
        {
            AssertDefaults(OneColumn());
        }

        [Fact]
        public void Key2ShorterThan26BytesGivesTheDefaults()
        {
            var shortRecord = new byte[25];
            shortRecord[0] = 3;
            shortRecord[1] = 2;
            shortRecord[9] = 0x03;
            shortRecord[8] = 0x80;
            shortRecord[11] = 0x02;
            shortRecord[24] = 0x01;
            AssertDefaults(OneColumn(Ref(2, shortRecord)));
        }

        [Fact]
        public void Key2IsCopiedOutOfTheBlockPayload()
        {
            var payload = Field(1, 1, Ref(16, "F"), Ref(2, Definition((0, 1), (1, 3), (25, 7))));
            var column = Assert.Single(Chain((0, 0, payload)).ListColumns(Table(1), out _));
            Array.Clear(payload, 0, payload.Length);
            Assert.True(column.Definition.HasValue);
            Assert.Equal(FmpColumnType.Date, column.Type);
            Assert.Equal(FmpFieldKind.Normal, column.Kind);
            Assert.Equal(7, column.MaxRepetitions);
        }

        [Fact]
        public void Key2LongerThan26BytesIsDecodedFromItsFirst26()
        {
            var record = Concat(Definition((0, 2), (1, 4), (9, 0x01), (24, 0x00), (25, 0x05)), new byte[] { 0xFF });
            var column = OneColumn(Ref(2, record));
            Assert.True(column.Definition.HasValue);
            Assert.Equal(FmpFieldKind.Calculation, column.Kind);
            Assert.Equal(FmpColumnType.Time, column.Type);
            Assert.True(column.IsGlobal);
            Assert.Equal(5, column.MaxRepetitions);
        }

        [Theory]
        [InlineData(1, 1, 0x00, 0x00, 0x00, 0x00, 0x01, FmpFieldKind.Normal, FmpColumnType.Text, false, false, true, FmpAutoEnter.None, 1)]
        [InlineData(2, 6, 0x20, 0x01, 0x0A, 0x01, 0xF4, FmpFieldKind.Calculation, FmpColumnType.Container, true, true, true, FmpAutoEnter.Serial | FmpAutoEnter.Calculated, 500)]
        [InlineData(3, 2, 0x00, 0x00, 0x00, 0x00, 0x00, FmpFieldKind.Summary, FmpColumnType.Number, false, false, false, FmpAutoEnter.None, 1)]
        [InlineData(0, 0, 0x01, 0x02, 0xF0, 0x00, 0x00, FmpFieldKind.Unknown, FmpColumnType.Unknown, true, false, false, FmpAutoEnter.None, 1)]
        [InlineData(4, 7, 0x00, 0x03, 0xFF, 0xFF, 0xFF, FmpFieldKind.Unknown, FmpColumnType.Unknown, false, true, false, FmpAutoEnter.CreationOrModification | FmpAutoEnter.Serial | FmpAutoEnter.Data | FmpAutoEnter.Calculated, 65535)]
        [InlineData(0xFF, 0xFF, 0x80, 0xFC, 0x05, 0x00, 0x02, FmpFieldKind.Unknown, FmpColumnType.Unknown, true, false, true, FmpAutoEnter.CreationOrModification | FmpAutoEnter.Data, 2)]
        public void FieldDefinitionDecodesEveryPropertyOfAHandBuiltRecord(
            int kind, int type, int indexed, int storage, int autoEnter, int repetitionsHigh, int repetitionsLow,
            FmpFieldKind expectedKind, FmpColumnType expectedType, bool isIndexed, bool isGlobal, bool isStored, FmpAutoEnter expectedAutoEnter, int maxRepetitions)
        {
            var record = Definition((0, (byte)kind), (1, (byte)type), (8, (byte)indexed), (9, (byte)storage), (11, (byte)autoEnter), (24, (byte)repetitionsHigh), (25, (byte)repetitionsLow));
            var definition = FieldDefinition.From(new ByteSlice(record, 0, record.Length))!.Value;
            Assert.Equal(expectedKind, definition.Kind);
            Assert.Equal(expectedType, definition.Type);
            Assert.Equal(isIndexed, definition.IsIndexed);
            Assert.Equal(isGlobal, definition.IsGlobal);
            Assert.Equal(isStored, definition.IsStored);
            Assert.Equal(expectedAutoEnter, definition.AutoEnter);
            Assert.Equal(maxRepetitions, definition.MaxRepetitions);
        }

        [Fact]
        public void FieldDefinitionOfA25ByteRecordIsAbsent()
        {
            var record = Definition((0, 1), (1, 2));
            Assert.Null(FieldDefinition.From(new ByteSlice(record, 0, 25)));
            Assert.Null(FieldDefinition.From(default));
            Assert.True(FieldDefinition.From(new ByteSlice(record, 0, 26)).HasValue);
        }

        [Fact]
        public void AShortKey2AfterAFullOneLeavesNoDefinition()
        {
            var column = OneColumn(Ref(2, Definition((0, 1), (1, 2), (9, 0x01), (25, 4))), Ref(2, new byte[25]));
            Assert.Null(column.Definition);
            AssertDefaults(column);
        }

        [Fact]
        public void CachedNamesFollowASecondAppend()
        {
            var column = new FmpColumn();
            column.AppendName(Slice("ab"), 0, false, true);
            Assert.Equal("ab", column.Name);
            column.AppendName(Slice("cd"), 0, false, false);
            Assert.Equal("abcd", column.Name);
            column.AppendName(Slice("e"), 0, false, true);
            Assert.Equal("e", column.Name);
            column.AppendNameBytes(Slice("f"));
            Assert.Equal("ef", column.Name);

            Assert.Null(column.Comment);
            Assert.Null(column.NextSerialValue);
            column.AppendComment(Slice("no"), 0, true);
            column.AppendNextSerial(Slice("1"), 0, true);
            Assert.Equal("no", column.Comment);
            Assert.Equal("1", column.NextSerialValue);
            column.AppendComment(Slice("te"), 0, false);
            column.AppendNextSerial(Slice("0"), 0, false);
            Assert.Equal("note", column.Comment);
            Assert.Equal("10", column.NextSerialValue);

            var table = new FmpTable();
            table.AppendName(Slice("T"), 0, true, true);
            Assert.Equal("T", table.Name);
            table.AppendName(Slice("wo"), 0, true, false);
            Assert.Equal("Two", table.Name);
            table.ClearName();
            Assert.Equal("", table.Name);
        }

        private static ByteSlice Slice(string s)
        {
            var bytes = Masked(s, 0);
            return new ByteSlice(bytes, 0, bytes.Length);
        }

        public static IEnumerable<object[]> MetadataAtColumnZero => new[]
        {
            new object[] { Ref(2, Definition((0, 1), (1, 2))) },
            new object[] { Ref(3, "note") },
            new object[] { Concat(Push3, Segment(1, "note"), Pop) },
            new object[] { Ref(12, "11") },
            new object[] { Concat(Push12, Segment(1, "11"), Pop) },
        };

        // Column index 0 fails the range guard.
        [Theory]
        [MemberData(nameof(MetadataAtColumnZero))]
        public void MetadataUnderColumnZeroIsConsumedWithoutPadding(byte[] chunks)
        {
            var file = Chain((0, 0, Field(1, 0, chunks)));
            var columns = new List<FmpColumn>();
            int namedCount = 0;
            int consumed = 0;
            file.RunWalk(null, chunk =>
            {
                if (chunk.Chunk.Type != ChunkType.PathPush && chunk.Chunk.Type != ChunkType.PathPop &&
                    FmpFile.HandleColumnMetadata(chunk, file, columns, ref namedCount))
                    consumed++;
                return ChunkStatus.Next;
            });
            Assert.Equal(1, consumed);
            Assert.Empty(columns);
            Assert.Equal(0, namedCount);
            Assert.Empty(file.ListColumns(Table(1), out var error));
            Assert.Equal(FmpError.Ok, error);
        }

        // 3-byte column paths 0x14620 and 0x14621 past 0x4080 are FmpMaxIndex, which lists, and FmpMaxIndex + 1, which the range guard drops.
        [Theory]
        [InlineData(0x20, 100000)]
        [InlineData(0x21, 0)]
        public void ThreeByteColumnPathIsBoundedByFmpMaxIndexB11(int low, int expected)
        {
            var payload = Concat(PushTable(1), Push3, Push5, new byte[] { 0x30, 0xC1, 0x46, (byte)low }, Ref(16, "A"), Pop, Pop, Pop, Pop);
            var columns = Chain((0, 0, payload)).ListColumns(Table(1), out var error);
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(expected == 0 ? 0 : 1, columns.Count);
            if (expected != 0)
                Assert.Equal(expected, columns[0].Index);
        }

        [Fact]
        public void DefinitionOnlyNodeAboveTheNamedColumnsKeepsTheRepetitionKeys()
        {
            // Two-byte keys 385 and 386 are (column 1, rep 1) and (column 1, rep 2) while the highest named index is 1.
            var payload = Concat(
                Field(1, 1, Ref(16, "A"), Ref(2, Definition((0, 1), (1, 1), (25, 2)))),
                PushTable(1), Push3, Push5, new byte[] { 0x28, 0x81, 0x10 }, Ref(2, Definition((0, 1), (1, 1))), Pop, Pop, Pop, Pop,
                PushTable(1), Push5, PushValue(1), Rep(1, 1, "x"), Rep(1, 2, "y"), Pop, Pop, Pop);
            var file = Chain((0, 0, payload));
            var values = new List<(int, int, int, string)>();
            var error = file.ReadValues(Table(1), (row, recordId, column, repetition, value) =>
            {
                values.Add((row, column.Index, repetition, value.Text));
                return FmpHandlerStatus.Ok;
            });
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(new[] { (1, 1, 1, "x"), (1, 1, 2, "y") }, values.ToArray());
            var ctx = new FmpFile.ReadValuesContext(1, file, (row, recordId, column, repetition, value) => FmpHandlerStatus.Ok);
            file.RunWalk(null, chunk => FmpFile.HandleChunkReadValuesV7(chunk, ctx));
            Assert.Equal(400, ctx.Columns.Count);
            Assert.Equal(1, ctx.NumColumns);
        }

        public static IEnumerable<object[]> Key2ElsewhereThanLevel4 => new[]
        {
            // [c][2] holding a key 2 at level 5.
            new object[] { Field(1, 1, Ref(16, "F"), PushValue(2), Ref(2, Definition((0, 1), (1, 2))), Pop) },
            // [c][5] holding a key 2 at level 5.
            new object[] { Field(1, 1, Ref(16, "F"), Push5, Ref(2, Definition((0, 1), (1, 2))), Pop) },
            // A data segment with index 2 at level 4.
            new object[] { Field(1, 1, Ref(16, "F"), Concat(new byte[] { 0x07, 0x02, 0x00, 26 }, Definition((0, 1), (1, 2)))) },
            // A key 2 under [128+t][3][4][c] for the same column, and one under [128+t][4][5][c].
            new object[]
            {
                Concat(
                    Field(1, 1, Ref(16, "F")),
                    PushTable(1), Push3, Push4, PushValue(1), Ref(2, Definition((0, 1), (1, 2))), Pop, Pop, Pop, Pop,
                    PushTable(1), Push4, Push5, PushValue(1), Ref(2, Definition((0, 1), (1, 2))), Pop, Pop, Pop, Pop)
            },
        };

        // Key 2 is a field definition only as a FIELD_REF_SIMPLE at level 4 under [128+t][3][5][c].
        [Theory]
        [MemberData(nameof(Key2ElsewhereThanLevel4))]
        public void Key2ElsewhereIsNotAFieldDefinition(byte[] payload)
        {
            var column = Assert.Single(Chain((0, 0, payload)).ListColumns(Table(1), out _));
            Assert.Null(column.Definition);
            Assert.Equal(FmpColumnType.Unknown, column.Type);
        }

        [Fact]
        public void Key2OfAnotherTableIsIgnored()
        {
            var payload = Concat(Field(1, 1, Ref(16, "F")), Field(2, 1, Ref(16, "G"), Ref(2, Definition((0, 1), (1, 2)))));
            var column = Assert.Single(Chain((0, 0, payload)).ListColumns(Table(1), out _));
            Assert.Equal(FmpColumnType.Unknown, column.Type);
        }

        [Fact]
        public void DefinitionBeforeTheNameStillReachesTheColumn()
        {
            var payload = Field(1, 1, Ref(2, Definition((0, 1), (1, 4))), Ref(16, "When"));
            var column = Assert.Single(Chain((0, 0, payload)).ListColumns(Table(1), out _));
            Assert.Equal(1, column.Index);
            Assert.Equal("When", column.Name);
            Assert.Equal(FmpColumnType.Time, column.Type);
        }

        [Fact]
        public void DefinitionOnlyColumnKeepsIndexZeroAndIsDropped()
        {
            var payload = Concat(
                Field(1, 1, Ref(16, "A")),
                Field(1, 2, Ref(2, Definition((0, 1), (1, 2))), Ref(3, "note"), Ref(12, "7")),
                Field(1, 3, Ref(16, "C"), Ref(2, Definition((0, 1), (1, 3)))));
            var columns = Chain((0, 0, payload)).ListColumns(Table(1), out var error);
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(2, columns.Count);
            Assert.Equal((1, "A", FmpColumnType.Unknown), (columns[0].Index, columns[0].Name, columns[0].Type));
            Assert.Equal((3, "C", FmpColumnType.Date), (columns[1].Index, columns[1].Name, columns[1].Type));
        }

        [Fact]
        public void DefinitionOnlyColumnInTheValueWalkKeepsIndexZero()
        {
            var ctx = new FmpFile.ReadValuesContext(1, new FmpFile(), (row, recordId, column, repetition, value) => FmpHandlerStatus.Ok);
            var file = Chain((0, 0, Field(1, 2, Ref(2, Definition((0, 1), (1, 2))))));
            file.RunWalk(null, chunk => FmpFile.HandleChunkReadValuesV7(chunk, ctx));
            Assert.Equal(2, ctx.Columns.Count);
            Assert.Equal(0, ctx.Columns[1].Index);
            Assert.Equal(FmpColumnType.Number, ctx.Columns[1].Type);
            Assert.Equal(0, ctx.NumColumns);
        }

        [Fact]
        public void B7ValueOfADefinitionOnlyColumnIsDropped()
        {
            var payload = Concat(
                Field(1, 1, Ref(16, "A"), Ref(2, Definition((0, 1), (1, 2)))),
                Field(1, 2, Ref(2, Definition((0, 1), (1, 2)))),
                PushTable(1), Push5, PushValue(1), Ref(1, "5"), Ref(2, "lost"), Pop, Pop, Pop);
            var values = new List<(int, string, string)>();
            Chain((0, 0, payload)).ReadValues(Table(1), (row, recordId, column, repetition, value) =>
            {
                values.Add((row, column.Name, value.Text));
                return FmpHandlerStatus.Ok;
            });
            Assert.Equal(new[] { (1, "A", "5") }, values.ToArray());
        }

        [Fact]
        public void CommentInSimpleFormAtLevel4()
        {
            Assert.Equal("A note", OneColumn(Ref(3, "A note")).Comment);
        }

        [Fact]
        public void CommentSplitAcrossSegmentsAtLevel5()
        {
            var column = OneColumn(Push3, Segment(1, "First half, "), Segment(2, "second half"), Pop);
            Assert.Equal("First half, second half", column.Comment);
        }

        [Fact]
        public void NextSerialValueInSimpleFormAtLevel4()
        {
            Assert.Equal("11", OneColumn(Ref(12, "11")).NextSerialValue);
        }

        [Fact]
        public void NextSerialValueSplitAcrossSegmentsAtLevel5()
        {
            Assert.Equal("1000", OneColumn(Push12, Segment(1, "10"), Segment(2, "00"), Pop).NextSerialValue);
        }

        [Fact]
        public void SegmentOneReplacesAnEarlierComment()
        {
            var column = OneColumn(Ref(3, "Old"), Push3, Segment(1, "New"), Segment(2, "er"), Pop);
            Assert.Equal("Newer", column.Comment);
        }

        [Fact]
        public void CommentAndNextSerialAreDecodedWithTheFileMask()
        {
            var file = Chain((0, 0, Field(1, 1, Ref(16, "F", 0x5A), Ref(3, "Masked", 0x5A), Ref(12, "42", 0x5A))));
            file.Header = new Header { VersionNum = 12, XorMask = 0x5A };
            var column = Assert.Single(file.ListColumns(Table(1), out _));
            Assert.Equal("F", column.Name);
            Assert.Equal("Masked", column.Comment);
            Assert.Equal("42", column.NextSerialValue);
        }

        [Fact]
        public void LongCommentIsNotTruncated()
        {
            string part = new string('c', 200);
            var column = OneColumn(Push3, Segment(1, part), Segment(2, part), Pop);
            Assert.Equal(part + part, column.Comment);
        }

        [Fact]
        public void EmptyCommentIsEmptyNotNull()
        {
            Assert.Equal("", OneColumn(Ref(3, "")).Comment);
        }

        [Fact]
        public void EmptyNextSerialValueIsEmptyNotNull()
        {
            Assert.Equal("", OneColumn(Ref(12, "")).NextSerialValue);
        }

        [Fact]
        public void B2LongNameIsCutAt63BytesOnlyInCompatMode()
        {
            string name = new string('n', 70);
            var payload = Field(1, 1, Ref(16, name), Ref(3, name));
            var file = Chain((0, 0, payload));
            var faithful = Assert.Single(file.ListColumns(Table(1), out _));
            Assert.Equal(name, faithful.Name);
            Assert.Equal(name, faithful.Comment);

            file.FmptoolsCompatibleText = true;
            var compat = Assert.Single(file.ListColumns(Table(1), out _));
            Assert.Equal(new string('n', 63), compat.Name);
            Assert.Equal(name, compat.Comment);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CommentAndNextSerialAreFaithfulWhateverTheTextMode(bool fmptoolsCompatible)
        {
            string text = " a\tb\r\nc";
            var file = Chain((0, 0, Field(1, 1, Ref(16, "F"), Ref(3, text, 0x5A), Ref(12, text, 0x5A))));
            file.Header = new Header { VersionNum = 12, XorMask = 0x5A };
            file.FmptoolsCompatibleText = fmptoolsCompatible;
            var column = Assert.Single(file.ListColumns(Table(1), out _));
            Assert.Equal(text, column.Comment);
            Assert.Equal(text, column.NextSerialValue);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SegmentedCommentAndNextSerialInTheValueWalkAreFaithfulWhateverTheTextMode(bool fmptoolsCompatible)
        {
            var payload = Concat(
                PushTable(1), Push3, Push5, PushValue(1), Ref(16, "F"),
                Push3, Segment(1, "  x\r"), Segment(2, "\n\ty"), Pop,
                Push12, Segment(1, " 1\r"), Segment(2, "\n2"), Pop,
                Pop, Pop, Pop, Pop,
                PushTable(1), Push5, PushValue(1), Ref(1, "v"), Pop, Pop, Pop);
            var file = Chain((0, 0, payload));
            file.FmptoolsCompatibleText = fmptoolsCompatible;
            var seen = new List<(string?, string?)>();
            file.ReadValues(Table(1), (row, recordId, column, repetition, value) =>
            {
                seen.Add((column.Comment, column.NextSerialValue));
                return FmpHandlerStatus.Ok;
            });
            Assert.Equal(new (string?, string?)[] { ("  x\r\n\ty", " 1\r\n2") }, seen.ToArray());
        }

        [Fact]
        public void ValueWalkColumnsCarryTheSameMetadataAsListColumns()
        {
            var payload = Concat(
                Field(1, 1, Ref(16, "Amount"), Ref(2, Definition((0, 1), (1, 2), (24, 0x00), (25, 0x03))), Ref(3, "c")),
                Field(1, 2, Ref(16, "When"), Ref(2, Definition((0, 1), (1, 5)))),
                PushTable(1), Push5, PushValue(1), Ref(1, "5"), Ref(2, "x"), Pop, Pop, Pop);
            var file = Chain((0, 0, payload));
            var listed = file.ListColumns(Table(1), out _);
            var seen = new List<(string, FmpColumnType, int, string?, string)>();
            var error = file.ReadValues(Table(1), (row, recordId, column, repetition, value) =>
            {
                seen.Add((column.Name, column.Type, column.MaxRepetitions, column.Comment, value.Text));
                return FmpHandlerStatus.Ok;
            });
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(FmpColumnType.Number, listed[0].Type);
            Assert.Equal(FmpColumnType.Timestamp, listed[1].Type);
            Assert.Equal(new[]
            {
                ("Amount", listed[0].Type, 3, (string?)"c", "5"),
                ("When", listed[1].Type, 1, (string?)null, "x"),
            }, seen.ToArray());
        }

        [Fact]
        public void ValueWalkStillSkipsEveryOtherMetadataChunk()
        {
            // Keys 252 and 251 at level 4, a formula sub-node, the comment and serial segments, and key 2 all stay out of the values.
            var payload = Concat(
                Field(1, 1,
                    Ref(16, "A"),
                    Ref(2, Definition((0, 2), (1, 2))),
                    Ref(252, new byte[] { 0x01, 0x01 }),
                    Ref(251, new byte[] { 0x01, 0x01 }),
                    Ref(3, "note"),
                    Push3, Segment(1, "seg"), Pop,
                    Push12, Segment(1, "9"), Pop,
                    Push5, Ref(4, "formula"), Segment(1, "f"), Pop,
                    Ref(1, "notvalue")),
                PushTable(1), Push5, PushValue(1), Ref(1, "v"), Pop, Pop, Pop);
            var values = new List<(int, string, string)>();
            Chain((0, 0, payload)).ReadValues(Table(1), (row, recordId, column, repetition, value) =>
            {
                values.Add((row, column.Name, value.Text));
                return FmpHandlerStatus.Ok;
            });
            Assert.Equal(new[] { (1, "A", "v") }, values.ToArray());
        }

        [Fact]
        public void HandleColumnMetadataReturnsFalseForNonMetadata()
        {
            var columns = new List<FmpColumn>();
            var seen = new List<bool>();
            int namedCount = 0;
            var payload = Concat(
                PushTable(1), Push3, Push5, PushValue(1), Ref(252, new byte[] { 1, 1 }), Ref(2, Definition((0, 1))), Pop, Pop, Pop, Pop,
                PushTable(1), Push5, PushValue(1), Ref(2, "x"), Pop, Pop, Pop);
            var file = Chain((0, 0, payload));
            file.RunWalk(null, chunk =>
            {
                if (chunk.Chunk.Type == ChunkType.FieldRefSimple)
                    seen.Add(FmpFile.HandleColumnMetadata(chunk, file, columns, ref namedCount));
                return ChunkStatus.Next;
            });
            Assert.Equal(new[] { false, true, false }, seen.ToArray());
            Assert.Single(columns);
            Assert.Equal(0, namedCount);
        }

        [Fact]
        public void ChartsDemoRepeatsOneHundredTimes()
        {
            var column = FixtureColumn("fmp12/Charts.fmp12", "Demo", "SeriesX");
            Assert.Equal(100, column.MaxRepetitions);
            Assert.Equal(FmpColumnType.Text, column.Type);
            Assert.Equal(1, FixtureColumn("fmp12/Charts.fmp12", "Demo", "ChartTitle").MaxRepetitions);
        }

        [Fact]
        public void PortableCode39BarcodeDisplayRepeats500Times()
        {
            var column = FixtureColumn("fmp12/PortableCode39-2.fmp12", "Data", "barcodeDisplay");
            Assert.Equal(500, column.MaxRepetitions);
            Assert.Equal(FmpFieldKind.Calculation, column.Kind);
            Assert.Equal(FmpColumnType.Number, column.Type);
        }

        [Fact]
        public void DataFp7IdProdIsASerialWithNextValue11()
        {
            var column = FixtureColumn("fp7/data.fp7", "Products", "ID_Prod");
            Assert.True(column.AutoEnter.HasFlag(FmpAutoEnter.Serial));
            Assert.Equal(FmpAutoEnter.Serial, column.AutoEnter);
            Assert.Equal("11", column.NextSerialValue);
            Assert.True(column.IsIndexed);
            Assert.Equal(FmpColumnType.Number, column.Type);
        }

        [Fact]
        public void ChartsSummariesHaveNoRecordValues()
        {
            using var file = FmpFile.Open(FixturePath("fmp12/Charts.fmp12"));
            int summaries = 0;
            foreach (var table in file.ListTables())
            {
                foreach (var column in file.ListColumns(table, out _))
                {
                    if (column.Kind != FmpFieldKind.Summary)
                        continue;
                    summaries++;
                    Assert.False(column.HasRecordValues);
                    Assert.False(column.IsStored);
                }
            }
            Assert.Equal(11, summaries);
            var average = FixtureColumn("fmp12/Charts.fmp12", "Congress", "Comp_C_Average");
            Assert.Equal(FmpFieldKind.Summary, average.Kind);
            Assert.Equal(FmpColumnType.Number, average.Type);
        }

        [Fact]
        public void ChartsUnstoredCalculationIsNotStored()
        {
            var column = FixtureColumn("fmp12/Charts.fmp12", "NW Customers", "Total Sales");
            Assert.Equal(FmpFieldKind.Calculation, column.Kind);
            Assert.False(column.IsStored);
            Assert.False(column.HasRecordValues);
        }

        [Fact]
        public void ChartsSummaryCarriesItsComment()
        {
            var column = FixtureColumn("fmp12/Charts.fmp12", "US Coasters", "LocationState Count");
            Assert.Equal("Generated by Quick Charting on 2013-10-01 15:01:53", column.Comment);
            Assert.Null(FixtureColumn("fmp12/Charts.fmp12", "US Coasters", "LocationState").Comment);
        }

        [Fact]
        public void DynamicFieldsGlobalsHaveNoRecordValues()
        {
            var column = FixtureColumn("fp7/Dynamic_Fields.fp7", "Field_Values", "gTrigger");
            Assert.True(column.IsGlobal);
            Assert.False(column.HasRecordValues);
            Assert.True(column.IsStored);
            Assert.False(FixtureColumn("fp7/Dynamic_Fields.fp7", "Field_Values", "field_Value").IsGlobal);
        }

        [Fact]
        public void DataFp7CreationDateIsADateWithCreationAutoEnter()
        {
            var column = FixtureColumn("fp7/data.fp7", "Orders", "Date_crea");
            Assert.Equal(FmpColumnType.Date, column.Type);
            Assert.Equal(FmpAutoEnter.CreationOrModification, column.AutoEnter);
        }
    }
}
