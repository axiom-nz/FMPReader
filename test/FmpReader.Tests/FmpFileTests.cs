using System.Collections.Generic;
using Xunit;

namespace FmpReader.Tests
{
    public class FmpFileTests
    {
        private const byte Mask = 0x5A;

        private static ByteSlice Slice(params byte[] bytes) => new ByteSlice(bytes, 0, bytes.Length);

        // Returns s as ASCII bytes XORed with the file mask, as stored on disk.
        private static ByteSlice Masked(string s)
        {
            var bytes = new byte[s.Length];
            for (int i = 0; i < s.Length; i++)
                bytes[i] = (byte)(s[i] ^ Mask);
            return Slice(bytes);
        }

        private static byte[] Filled(int length, byte value)
        {
            var buf = new byte[length];
            for (int i = 0; i < length; i++)
                buf[i] = value;
            return buf;
        }

        private static ChunkContext ChunkWithPath(int pathLevel, params byte[][] entries) => ChunkWithPath(default, pathLevel, entries);

        private static ChunkContext ChunkWithPath(Chunk chunk, int pathLevel, params byte[][] entries)
        {
            var path = new List<ByteSlice?>();
            foreach (var e in entries)
                path.Add(Slice(e));
            return new ChunkContext(chunk, Walk.OverPath(path), pathLevel, 0);
        }

        private static ChunkContext AtLevel(int pathLevel, Chunk chunk = default) => new ChunkContext(chunk, Walk.OverPath(new List<ByteSlice?>()), pathLevel, 0);

        [Fact]
        public void PathValueNullIsZero()
        {
            Assert.Equal(0L, FmpFile.PathValue(null));
        }

        [Fact]
        public void PathValueDecodesOneTwoAndThreeByteForms()
        {
            Assert.Equal(0x05L, FmpFile.PathValue(Slice(0x05)));
            Assert.Equal(0x80L + (0x01 << 8) + 0x02, FmpFile.PathValue(Slice(0x81, 0x02)));
            Assert.Equal(0x80L + 0x7F02, FmpFile.PathValue(Slice(0xFF, 0x02)));
            Assert.Equal(0x4080L, FmpFile.PathValue(Slice(0xC0, 0x00, 0x00)));
            Assert.Equal(0x4080L + 0x3F1234, FmpFile.PathValue(Slice(0xFF, 0x12, 0x34)));
        }

        // A 4-byte path continues the scheme past the 3-byte range, where the C yields 0 (B11).
        [Fact]
        public void PathValueDecodesAFourByteFormB11()
        {
            Assert.Equal(0x404080L, FmpFile.PathValue(Slice(0xE0, 0x00, 0x00, 0x00)));
            Assert.Equal(0x404080L + 0x01E020, FmpFile.PathValue(Slice(0xE0, 0x01, 0xE0, 0x20)));
            Assert.Equal(0x404080L + 0x1F123456, FmpFile.PathValue(Slice(0xFF, 0x12, 0x34, 0x56)));
            Assert.Equal(0L, FmpFile.PathValue(Slice(0xE0, 0x00, 0x00, 0x00, 0x00)));
        }

        // A 3-byte first byte below 0xC0 keeps the C's decode, as the 80 00 NN column paths of a real file need (A94).
        [Fact]
        public void PathValueKeepsTheCDecodeForAThreeByteFirstByteBelowC0B11()
        {
            Assert.Equal(0x80L + 3, FmpFile.PathValue(Slice(0x80, 0x00, 0x03)));
            Assert.Equal(0x80L + 0x1234, FmpFile.PathValue(Slice(0x00, 0x12, 0x34)));
            Assert.Equal(0x80L + 0x1234, FmpFile.PathValue(Slice(0xBF, 0x12, 0x34)));
        }

        [Fact]
        public void PathValueOtherLengthsAreZero()
        {
            Assert.Equal(0L, FmpFile.PathValue(default(ByteSlice)));
            Assert.Equal(0L, FmpFile.PathValue(Slice(1, 2, 3, 4, 5)));
        }

        [Fact]
        public void PathIsComparesDecodedValue()
        {
            var chunk = ChunkWithPath(1, new byte[] { 0x10 });
            Assert.True(chunk.PathIs(0, 16));
            Assert.False(chunk.PathIs(0, 17));
            Assert.True(chunk.PathIs(1, 0));
        }

        [Fact]
        public void TableDepthIsPathLevelMinusOne()
        {
            Assert.Equal(2, AtLevel(3).TableDepth);
            Assert.Equal(-1, AtLevel(0).TableDepth);
        }

        [Fact]
        public void IsUnderTableNeedsDepthTableNodeAndValue()
        {
            var chunk = ChunkWithPath(3, new byte[] { 0x80, 0x01 }, new byte[] { 0x05 }, new byte[] { 0x07 });
            Assert.True(chunk.IsUnderTable(2, 5));
            Assert.False(chunk.IsUnderTable(3, 5));
            Assert.False(chunk.IsUnderTable(2, 6));

            var notTable = ChunkWithPath(3, new byte[] { 0x7F }, new byte[] { 0x05 }, new byte[] { 0x07 });
            Assert.False(notTable.IsUnderTable(2, 5));
        }

        [Fact]
        public void IsUnderTableWithTwoNodesNeedsBothValues()
        {
            var chunk = ChunkWithPath(4, new byte[] { 0x80, 0x00 }, new byte[] { 0x03 }, new byte[] { 0x05 }, new byte[] { 0x01 });
            Assert.True(chunk.IsUnderTable(3, 3, 5));
            Assert.False(chunk.IsUnderTable(3, 3, 6));
            Assert.False(chunk.IsUnderTable(2, 3, 5));
        }

        [Fact]
        public void IsUnderTableIgnoresEntriesAtOrAbovePathLevel()
        {
            var chunk = ChunkWithPath(2, new byte[] { 0x80, 0x00 }, new byte[] { 0x03 }, new byte[] { 0x05 });
            Assert.True(chunk.IsUnderTable(1, 3));
            Assert.False(chunk.IsUnderTable(1, 3, 5));
        }

        [Fact]
        public void TryGetTextPartInlineKey16AtNodeLevel()
        {
            var inline = AtLevel(4, new Chunk(ChunkType.FieldRefSimple, 0, refSimple: 16));
            Assert.True(inline.TryGetTextPart(4, 16, out bool first));
            Assert.True(first);

            var other = AtLevel(4, new Chunk(ChunkType.FieldRefSimple, 0, refSimple: 17));
            Assert.False(other.TryGetTextPart(4, 16, out _));
        }

        [Fact]
        public void TryGetTextPartSegmentsUnderSubPath16()
        {
            byte[] p = { 0x01 };
            var refOne = ChunkWithPath(new Chunk(ChunkType.FieldRefSimple, 0, refSimple: 1), 5, p, p, p, p, new byte[] { 0x10 });
            Assert.True(refOne.TryGetTextPart(4, 16, out bool first));
            Assert.True(first);

            refOne = ChunkWithPath(new Chunk(ChunkType.FieldRefSimple, 0, refSimple: 2), 5, p, p, p, p, new byte[] { 0x10 });
            Assert.True(refOne.TryGetTextPart(4, 16, out first));
            Assert.False(first);

            refOne = ChunkWithPath(new Chunk(ChunkType.FieldRefSimple, 0, refSimple: 0), 5, p, p, p, p, new byte[] { 0x10 });
            Assert.False(refOne.TryGetTextPart(4, 16, out _));

            var segment = ChunkWithPath(new Chunk(ChunkType.DataSegment, 0, segmentIndex: 1), 5, p, p, p, p, new byte[] { 0x10 });
            Assert.True(segment.TryGetTextPart(4, 16, out first));
            Assert.True(first);

            segment = ChunkWithPath(new Chunk(ChunkType.DataSegment, 0, segmentIndex: 3), 5, p, p, p, p, new byte[] { 0x10 });
            Assert.True(segment.TryGetTextPart(4, 16, out first));
            Assert.False(first);

            segment = ChunkWithPath(new Chunk(ChunkType.DataSegment, 0, segmentIndex: 0), 5, p, p, p, p, new byte[] { 0x10 });
            Assert.False(segment.TryGetTextPart(4, 16, out _));
        }

        [Fact]
        public void TryGetTextPartRejectsOtherSubPathsAndDepths()
        {
            byte[] p = { 0x01 };
            var wrongKey = ChunkWithPath(new Chunk(ChunkType.FieldRefSimple, 0, refSimple: 1), 5, p, p, p, p, new byte[] { 0x11 });
            Assert.False(wrongKey.TryGetTextPart(4, 16, out _));

            var tooDeep = ChunkWithPath(new Chunk(ChunkType.FieldRefSimple, 0, refSimple: 1), 6, p, p, p, p, new byte[] { 0x10 }, p);
            Assert.False(tooDeep.TryGetTextPart(4, 16, out _));
        }

        [Fact]
        public void ConvertXorsDecodesAndTerminates()
        {
            var dst = Filled(8, 0xFF);
            Assert.Equal(2, FmpFile.Convert(Mask, dst, 0, 8, Masked("AB"), true));
            Assert.Equal(new byte[] { (byte)'A', (byte)'B', 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }, dst);
        }

        [Fact]
        public void ConvertDecodesScsuWindowByteAsUtf8()
        {
            var dst = Filled(4, 0xFF);
            Assert.Equal(2, FmpFile.Convert(Mask, dst, 0, 4, Slice(0xE9 ^ Mask), true));
            Assert.Equal(new byte[] { 0xC3, 0xA9, 0, 0xFF }, dst);
        }

        [Fact]
        public void ConvertStripsLeadingSpacesB8()
        {
            var dst = Filled(8, 0xFF);
            Assert.Equal(3, FmpFile.Convert(Mask, dst, 0, 8, Masked("  A B"), true));
            Assert.Equal(new byte[] { (byte)'A', (byte)' ', (byte)'B', 0, 0xFF, 0xFF, 0xFF, 0xFF }, dst);
        }

        [Fact]
        public void ConvertPlacesNulAtOffsetPlusLengthMinusLeft()
        {
            var dst = Filled(10, 0xFF);
            Assert.Equal(2, FmpFile.Convert(Mask, dst, 3, 5, Masked("AB"), true));
            Assert.Equal(new byte[] { 0xFF, 0xFF, 0xFF, (byte)'A', (byte)'B', 0, 0xFF, 0xFF, 0xFF, 0xFF }, dst);
        }

        [Fact]
        public void ConvertOverwritesLastByteWhenOutputFillsB2()
        {
            var dst = Filled(5, 0xFF);
            Assert.Equal(3, FmpFile.Convert(Mask, dst, 0, 4, Masked("ABCD"), true));
            Assert.Equal(new byte[] { (byte)'A', (byte)'B', (byte)'C', 0, 0xFF }, dst);
        }

        [Fact]
        public void ConvertWithZeroLengthWritesNothing()
        {
            var dst = Filled(4, 0xFF);
            Assert.Equal(0, FmpFile.Convert(Mask, dst, 2, 0, Masked("AB"), true));
            Assert.Equal(Filled(4, 0xFF), dst);
            Assert.Equal(0, FmpFile.Convert(Mask, dst, 2, 0, Masked("AB"), false));
            Assert.Equal(Filled(4, 0xFF), dst);
        }

        [Fact]
        public void ConvertFaithfulKeepsLeadingSpacesAndWritesNoNulB8()
        {
            var dst = Filled(8, 0xFF);
            Assert.Equal(5, FmpFile.Convert(Mask, dst, 0, 8, Masked("  A B"), false));
            Assert.Equal(new byte[] { 0x20, 0x20, (byte)'A', 0x20, (byte)'B', 0xFF, 0xFF, 0xFF }, dst);
        }

        [Fact]
        public void ConvertFaithfulCountsANulInTheMiddleB4()
        {
            var dst = Filled(6, 0xFF);
            Assert.Equal(3, FmpFile.Convert(Mask, dst, 1, 5, Slice('A' ^ Mask, 0x00 ^ Mask, 'B' ^ Mask), false));
            Assert.Equal(new byte[] { 0xFF, (byte)'A', 0x00, (byte)'B', 0xFF, 0xFF }, dst);
        }

        [Fact]
        public void ConvertFaithfulFillsTheWholeRegionB2()
        {
            var dst = Filled(5, 0xFF);
            Assert.Equal(4, FmpFile.Convert(Mask, dst, 0, 4, Masked("ABCD"), false));
            Assert.Equal(new byte[] { (byte)'A', (byte)'B', (byte)'C', (byte)'D', 0xFF }, dst);
        }

        [Fact]
        public void FmptoolsCompatibleTextIsOffByDefault()
        {
            Assert.False(new FmpFile().FmptoolsCompatibleText);
        }

        [Fact]
        public void AppendNameFirstReplacesAndLaterSegmentsAppend()
        {
            var file = new FmpFile { Header = new Header { XorMask = Mask }, FmptoolsCompatibleText = true };
            var name = new ByteBuffer(64);
            name.Append(Slice(Filled(63, 0xFF)));
            name.Clear();
            name.AppendName(Masked("AB"), file.XorMask, file.FmptoolsCompatibleText, true);
            name.AppendName(Masked("CD"), file.XorMask, file.FmptoolsCompatibleText, false);
            Assert.Equal(4, System.Array.IndexOf(name.Bytes!, (byte)0));
            Assert.Equal(4, name.Length);
            Assert.Equal("ABCD", System.Text.Encoding.ASCII.GetString(name.Bytes!, 0, 4));

            name.AppendName(Masked("XY"), file.XorMask, file.FmptoolsCompatibleText, true);
            Assert.Equal(2, System.Array.IndexOf(name.Bytes!, (byte)0));
            Assert.Equal(2, name.Length);
            Assert.Equal((byte)'X', name.Bytes![0]);
        }

        [Fact]
        public void AppendNameReturnsEarlyWhenOnlyTheNulFits()
        {
            var file = new FmpFile { Header = new Header { XorMask = Mask }, FmptoolsCompatibleText = true };
            var name = new ByteBuffer(64);
            name.Append(Slice(Filled(63, (byte)'a')));
            var before = (byte[])name.Bytes!.Clone();
            Assert.Equal(0, before[63]);
            name.AppendName(Masked("Z"), file.XorMask, file.FmptoolsCompatibleText, false);
            Assert.Equal(before, name.Bytes);
            Assert.Equal(63, name.Length);
        }

        [Fact]
        public void AppendNameReturnsEarlyWhenTheBufferHasNoNul()
        {
            var file = new FmpFile { Header = new Header { XorMask = Mask }, FmptoolsCompatibleText = true };
            var name = new ByteBuffer(64);
            name.Append(Slice(Filled(63, (byte)'a')));
            name.Bytes![63] = (byte)'a';
            name.Length = 64;
            var before = (byte[])name.Bytes.Clone();
            name.AppendName(Masked("Z"), file.XorMask, file.FmptoolsCompatibleText, false);
            Assert.Equal(before, name.Bytes);
            Assert.Equal(64, name.Length);
        }

        [Fact]
        public void AppendNameCutsMidCharacterWhenNameFillsBufferB2()
        {
            var file = new FmpFile { Header = new Header { XorMask = Mask }, FmptoolsCompatibleText = true };
            var raw = new byte[63];
            for (int i = 0; i < 62; i++)
                raw[i] = (byte)('a' ^ Mask);
            raw[62] = 0xE9 ^ Mask;
            var name = new ByteBuffer(64);
            name.AppendName(Slice(raw), file.XorMask, file.FmptoolsCompatibleText, true);
            Assert.Equal(63, System.Array.IndexOf(name.Bytes!, (byte)0));
            Assert.Equal(63, name.Length);
            Assert.Equal(0xC3, name.Bytes![62]);
            Assert.Equal(0, name.Bytes[63]);
        }

        [Fact]
        public void AppendNameFaithfulAppendsAtTheTrackedLength()
        {
            var file = new FmpFile { Header = new Header { XorMask = Mask } };
            var name = new ByteBuffer(64);
            name.Append(Slice(Filled(63, 0xFF)));
            name.Clear();
            name.AppendName(Masked(" A"), file.XorMask, file.FmptoolsCompatibleText, true);
            name.AppendName(Masked("\tB"), file.XorMask, file.FmptoolsCompatibleText, false);
            Assert.Equal(4, name.Length);
            Assert.Equal(" A\tB", name.ToString());
            Assert.Equal(0xFF, name.Bytes![4]);

            name.AppendName(Masked("XY"), file.XorMask, file.FmptoolsCompatibleText, true);
            Assert.Equal(2, name.Length);
            Assert.Equal("XY", name.ToString());
        }

        [Fact]
        public void AppendNameFaithfulGrowsTheBufferForA200ByteNameB2()
        {
            var file = new FmpFile { Header = new Header { XorMask = Mask } };
            var name = new ByteBuffer(64);
            name.AppendName(Masked(new string('a', 100)), file.XorMask, file.FmptoolsCompatibleText, true);
            name.AppendName(Masked(new string('b', 100)), file.XorMask, file.FmptoolsCompatibleText, false);
            Assert.Equal(200, name.Length);
            Assert.Equal(new string('a', 100) + new string('b', 100), name.ToString());

            file.FmptoolsCompatibleText = true;
            name = new ByteBuffer(64);
            name.AppendName(Masked(new string('a', 100)), file.XorMask, file.FmptoolsCompatibleText, true);
            name.AppendName(Masked(new string('b', 100)), file.XorMask, file.FmptoolsCompatibleText, false);
            Assert.Equal(63, name.Length);
            Assert.Equal(64, name.Capacity);
            Assert.Equal(new string('a', 63), name.ToString());
        }

        // The character straddles output bytes 64 and 65, so compat mode cuts cleanly before it.
        [Theory]
        [InlineData(63, new byte[] { 0xE9 }, "\u00E9", 2)]
        [InlineData(62, new byte[] { 0x0E, 0x4E, 0x2D }, "\u4E2D", 3)]
        public void NameWhoseCharacterStraddlesThe64thByteIsCutCleanlyInCompatModeB2(int prefix, byte[] tail, string character, int characterBytes)
        {
            var raw = new byte[prefix + tail.Length];
            for (int i = 0; i < prefix; i++)
                raw[i] = (byte)('a' ^ Mask);
            for (int i = 0; i < tail.Length; i++)
                raw[prefix + i] = (byte)(tail[i] ^ Mask);
            var chunk = new Chunk(ChunkType.PathPush, 0, Slice(raw));

            var faithful = new FmpTable();
            faithful.AppendName(chunk.Data, Mask, false, true);
            Assert.Equal(prefix + characterBytes, faithful.Utf8Name.Length);
            Assert.Equal(new string('a', prefix) + character, faithful.Name);

            var compat = new FmpTable();
            compat.AppendName(chunk.Data, Mask, true, true);
            Assert.Equal(prefix, compat.Utf8Name.Length);
            Assert.Equal(new string('a', prefix), compat.Name);
        }

        // The 64th output byte ends a two-byte (U+00E9) or a three-byte (U+4E2D through SQU) character.
        [Theory]
        [InlineData(62, new byte[] { 0xE9 }, "\u00E9")]
        [InlineData(61, new byte[] { 0x0E, 0x4E, 0x2D }, "\u4E2D")]
        public void NameWhose64thByteEndsACharacterIsWholeOnlyInFaithfulModeB2(int prefix, byte[] tail, string character)
        {
            var raw = new byte[prefix + tail.Length];
            for (int i = 0; i < prefix; i++)
                raw[i] = (byte)('a' ^ Mask);
            for (int i = 0; i < tail.Length; i++)
                raw[prefix + i] = (byte)(tail[i] ^ Mask);
            var chunk = new Chunk(ChunkType.PathPush, 0, Slice(raw));

            var faithful = new FmpTable();
            faithful.AppendName(chunk.Data, Mask, false, true);
            Assert.Equal(new string('a', prefix) + character, faithful.Name);

            var compat = new FmpTable();
            compat.AppendName(chunk.Data, Mask, true, true);
            Assert.Equal(63, compat.Utf8Name.Length);
            Assert.Equal(new string('a', prefix) + "\uFFFD", compat.Name);
        }

        // Each of payloads is one leaf of a chain in order; ids start at 2.
        private static FmpFile Leaves(params byte[][] payloads)
        {
            var leaves = new (int Prev, int Next, byte[] Payload)[payloads.Length];
            for (int i = 0; i < payloads.Length; i++)
                leaves[i] = (i == 0 ? 0 : i + 1, i + 1 < payloads.Length ? i + 3 : 0, payloads[i]);
            return Chain(leaves);
        }

        [Fact]
        public void WalkTracksPushAndPop()
        {
            // Push 3, push 5, pop, a data chunk; then an empty leaf.
            var file = Leaves(new byte[] { 0x20, 0x03, 0x20, 0x05, 0x40, 0x00, 0x01 }, new byte[0]);
            var walk = file.Walk();
            var levels = new List<int>();
            walk.LeafFilter = b =>
            {
                if (b.ThisId == 3)
                {
                    Assert.Equal(1, walk.PathLevel);
                    Assert.Equal(2, walk.Path.Count);
                    Assert.Null(walk.Path[1]);
                }
                return true;
            };
            foreach (var c in walk)
            {
                levels.Add(c.PathLevel);
                for (int i = 0; i < c.PathLevel; i++)
                    Assert.Equal(FmpFile.PathValue(walk.Path[i]), c.PathValue(i));
                Assert.Equal(12, c.VersionNum);
            }
            Assert.Equal(FmpError.Ok, walk.Error);
            Assert.Equal(new[] { 0, 1, 2, 1 }, levels);

            Assert.Equal(0, walk.PathLevel);
            Assert.Null(walk.Path[0]);
        }

        [Fact]
        public void WalkSkipsTheRestOfALeafOnDoneAndStopsOnAbort()
        {
            var file = Leaves(new byte[] { 0x00, 0x01, 0x00, 0x01 });
            int seen = 0;
            Assert.Equal(FmpError.Ok, file.RunWalk(null, c => { seen++; return ChunkStatus.Done; }));
            Assert.Equal(1, seen);
            Assert.Equal(FmpError.UserAborted, file.RunWalk(null, c => ChunkStatus.Abort));
        }

        [Fact]
        public void WalkPopAtLevelZeroIsIgnored()
        {
            var walk = Leaves(new byte[] { 0x40 }).Walk();
            int level = -1;
            foreach (var c in walk)
                level = c.PathLevel;
            Assert.Equal(0, walk.PathLevel);
            Assert.Equal(0, level);
            Assert.Empty(walk.Path);
        }

        [Fact]
        public void WalkPushAfterPopReusesTheSlot()
        {
            // Push 3, push 5, pop, push 7.
            var walk = Leaves(new byte[] { 0x20, 0x03, 0x20, 0x05, 0x40, 0x20, 0x07 }).Walk();
            foreach (var c in walk)
            {
                if (c.Chunk.Type == ChunkType.PathPop)
                {
                    Assert.Equal(1, walk.PathLevel);
                    Assert.Null(walk.Path[1]);
                }
            }
            Assert.Equal(2, walk.PathLevel);
            Assert.Equal(2, walk.Path.Count);
            Assert.Equal(7L, FmpFile.PathValue(walk.Path[1]));
        }

        [Fact]
        public void AContextReadAfterTheWalkMovesOnThrows()
        {
            var walk = Leaves(Push3, Push5).Walk();
            ChunkContext? first = null;
            foreach (var c in walk)
            {
                if (first == null)
                {
                    Assert.Equal(0L, c.PathValue(0));
                    first = c;
                    continue;
                }
                Assert.Throws<System.InvalidOperationException>(() => first.Value.PathValue(0));
                Assert.Throws<System.InvalidOperationException>(() => first.Value.PathLength(0));
                Assert.Throws<System.InvalidOperationException>(() => first.Value.PathIs(0, 0));
            }
            Assert.NotNull(first);
            Assert.Equal(0, first!.Value.PathLevel);
            Assert.Throws<System.InvalidOperationException>(() => first.Value.PathValue(5));

            var walk2 = Leaves(new byte[] { 0x20, 0x03, 0x00, 0x01 }).Walk();
            foreach (var c in walk2)
            {
                walk2.SkipLeaf();
                Assert.Throws<System.InvalidOperationException>(() => c.PathValue(0));
            }
        }

        [Fact]
        public void SkipLeafOnTheLastChunkOfALeafStepsNothingAndTheNextLeafIsDelivered()
        {
            var file = Leaves(new byte[] { 0x20, 0x03, 0x20, 0x05 }, new byte[] { 0x20, 0x07, 0x00, 0x01 });
            var walk = file.Walk();
            var seen = new List<string>();
            walk.LeafFilter = b => { seen.Add("B" + b.ThisId); return true; };
            foreach (var c in walk)
            {
                seen.Add("C" + c.PathLevel + "/" + FmpFile.PathValue(c.Chunk.Data));
                if (c.PathLevel == 1 && walk.CurrentBlock!.ThisId == 2)
                {
                    walk.SkipLeaf();
                    Assert.Equal(2, walk.PathLevel);
                    walk.SkipLeaf();
                    Assert.Equal(2, walk.PathLevel);
                }
            }
            Assert.Equal(FmpError.Ok, walk.Error);
            Assert.Equal(new[] { "B2", "C0/3", "C1/5", "B3", "C0/7", "C1/1" }, seen);
        }

        [Fact]
        public void ErrorAfterABreakIsOkOrTheFailedBlocksCode()
        {
            var walk = Leaves(Push3, Push5).Walk();
            int seen = 0;
            foreach (var c in walk)
            {
                seen++;
                break;
            }
            Assert.Equal(1, seen);
            Assert.Equal(FmpError.Ok, walk.Error);

            var file = Leaves(new byte[] { 0x20, 0x03, 0x20, 0x05, 0x41 }, Push5);
            walk = file.Walk();
            var blocks = new List<int>();
            walk.LeafFilter = b => { blocks.Add(b.ThisId); return true; };
            foreach (var c in walk)
            {
                Assert.Equal(FmpError.UnrecognizedCode, walk.Error);
                break;
            }
            Assert.Equal(FmpError.UnrecognizedCode, walk.Error);
            Assert.Equal(new[] { 2 }, blocks);
        }

        [Fact]
        public void FirstLeafBlockSkipsBlockZeroAndReturnsTheOneBasedId()
        {
            var file = new FmpFile
            {
                BlockSource = new ArrayBlockSource(new[]
                {
                    new Block { Level = 0, PrevId = 0 },
                    new Block { Level = 1, PrevId = 0 },
                    new Block { Level = 0, PrevId = 5 },
                    new Block { Level = 0, PrevId = 0 },
                }),
            };
            Assert.Equal(4, file.FirstLeafBlock());

            file.BlockSource = new ArrayBlockSource(new[] { new Block { Level = 0, PrevId = 0 }, null, new Block { Level = 1, PrevId = 0 } });
            Assert.Null(file.FirstLeafBlock());

            file.BlockSource = new ArrayBlockSource(new[] { new Block { Level = 0, PrevId = 0 }, new Block { Level = 1, PrevId = 0 } });
            Assert.Equal(2, file.FirstLeafBlock());

            file.BlockSource = new ArrayBlockSource(new[] { new Block { Level = 0, PrevId = 0 } });
            Assert.Equal(2, file.FirstLeafBlock());
        }

        // Builds a leaf chain root + leaves, where leaves[i] is (prevId, nextId, payload); ids start at 2.
        private static FmpFile Chain(params (int Prev, int Next, byte[] Payload)[] leaves)
        {
            var blocks = new Block[leaves.Length + 1];
            blocks[0] = new Block { Level = 2 };
            for (int i = 0; i < leaves.Length; i++)
                blocks[i + 1] = new Block { Level = 0, PrevId = leaves[i].Prev, NextId = leaves[i].Next, Payload = leaves[i].Payload };
            return new FmpFile { Header = new Header { VersionNum = 12 }, BlockSource = new ArrayBlockSource(blocks) };
        }

        private static readonly byte[] Push3 = { 0x20, 0x03 };
        private static readonly byte[] Push5 = { 0x20, 0x05 };

        [Fact]
        public void WalkFollowsNextIdsAndStampsThisId()
        {
            var file = Chain((0, 3, Push3), (2, 0, Push5));
            var seen = new List<string>();
            var error = file.RunWalk(
                b => { seen.Add("B" + b.ThisId); return true; },
                c => { seen.Add("C" + c.PathLevel + "/" + FmpFile.PathValue(c.Chunk.Data)); return ChunkStatus.Next; });
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(new[] { "B2", "C0/3", "B3", "C0/5" }, seen);
        }

        [Fact]
        public void WalkStopsOnCycleNegativeAndOutOfRangeIds()
        {
            foreach (int next in new[] { 2, 3, -1, int.MinValue, 99 })
            {
                var file = Chain((0, 3, Push3), (2, next, Push5));
                int blocks = 0;
                Assert.Equal(FmpError.Ok, file.RunWalk(b => { blocks++; return true; }, c => ChunkStatus.Next));
                Assert.Equal(2, blocks);
            }
        }

        [Fact]
        public void WalkOneBlockFileReturnsBadSectorWithoutHandlers()
        {
            var file = Chain();
            var diag = new System.IO.StringWriter();
            file.Diagnostics = diag;
            int calls = 0;
            Assert.Equal(FmpError.BadSector, file.RunWalk(b => { calls++; return true; }, c => { calls++; return ChunkStatus.Next; }));
            Assert.Equal(0, calls);
            Assert.Equal("", diag.ToString());
        }

        [Fact]
        public void WalkReportsPartialResultsOnParseError()
        {
            var file = Chain((0, 3, new byte[] { 0x20, 0x03, 0x41 }), (2, 0, Push5));
            var diag = new System.IO.StringWriter { NewLine = "\n" };
            file.Diagnostics = diag;
            var seen = new List<string>();
            var error = file.RunWalk(
                b => { seen.Add("B" + b.ThisId); return true; },
                c => { seen.Add("C" + FmpFile.PathValue(c.Chunk.Data)); return ChunkStatus.Next; });
            Assert.Equal(FmpError.UnrecognizedCode, error);
            Assert.Equal(new[] { "B2", "C3" }, seen);
            Assert.Equal(" **** UNRECOGNIZED CODE 0x41 @ [2] *****\nERROR processing block, reporting partial results...\n", diag.ToString());
        }

        [Fact]
        public void WalkSkipsLeavesTheLeafFilterDeclinesAndStopsOnAbort()
        {
            var file = Chain((0, 3, Push3), (2, 0, Push5));
            var values = new List<long>();
            Assert.Equal(FmpError.Ok, file.RunWalk(b => b.ThisId != 2, c => { values.Add(FmpFile.PathValue(c.Chunk.Data)); return ChunkStatus.Next; }));
            Assert.Equal(new[] { 5L }, values);

            int calls = 0;
            Assert.Equal(FmpError.UserAborted, file.RunWalk(null, c => { calls++; return ChunkStatus.Abort; }));
            Assert.Equal(1, calls);
        }

        [Fact]
        public void DiagnosticsNullBecomesTextWriterNull()
        {
            var file = new FmpFile();
            file.Diagnostics = null!;
            Assert.Same(System.IO.TextWriter.Null, file.Diagnostics);
        }

        private static readonly byte[] Magick = { 0x00, 0x01, 0x00, 0x00, 0x00, 0x02, 0x00, 0x01, 0x00, 0x05, 0x00, 0x02, 0x00, 0x02, 0xC0 };

        // Builds a 1024-byte HBAM7 header followed by filler up to totalLength.
        private static byte[] Header(int totalLength = 8192, string tag = "HBAM7", byte flag = 0x1E, string version = "Pro 12.0")
        {
            var buf = new byte[totalLength];
            Magick.CopyTo(buf, 0);
            System.Text.Encoding.ASCII.GetBytes(tag).CopyTo(buf, 15);
            buf[521] = flag;
            System.Text.Encoding.ASCII.GetBytes("25JAN11").CopyTo(buf, 531);
            buf[541] = (byte)version.Length;
            System.Text.Encoding.ASCII.GetBytes(version).CopyTo(buf, 542);
            return buf;
        }

        [Fact]
        public void ReadHeaderSetsTheHbam7LayoutAndSeeksPastTheThrowawaySector()
        {
            var stream = new System.IO.MemoryStream(Header());
            var file = new FmpFile();
            Assert.Equal(FmpError.Ok, file.ReadHeader(stream));
            Assert.Equal(12, file.VersionNum);
            Assert.Equal(4096, file.SectorSize);
            Assert.Equal(20, file.SectorHeadLen);
            Assert.Equal(4, file.PrevSectorOffset);
            Assert.Equal(8, file.NextSectorOffset);
            Assert.Equal(0x5A, file.XorMask);
            Assert.Equal("25JAN11", file.VersionDateString);
            Assert.Equal("Pro 12.0", file.VersionString);
            Assert.Equal(4096, stream.Position);
        }

        [Fact]
        public void ReadHeaderDetectsVersion7AndCapsThePascalString()
        {
            var file = new FmpFile();
            Assert.Equal(FmpError.Ok, file.ReadHeader(new System.IO.MemoryStream(Header(flag: 0x00, version: "Pro 11.0ABCD"))));
            Assert.Equal(7, file.VersionNum);
            Assert.Equal("Pro 11.0A", file.VersionString);
        }

        [Fact]
        public void ReadHeaderReturnsTheCErrorCodes()
        {
            Assert.Equal(FmpError.Read, new FmpFile().ReadHeader(new System.IO.MemoryStream(new byte[500])));
            var badMagic = Header();
            badMagic[0] = 0xFF;
            Assert.Equal(FmpError.BadMagicNumber, new FmpFile().ReadHeader(new System.IO.MemoryStream(badMagic)));
            Assert.Equal(FmpError.EncryptedFile, new FmpFile().ReadHeader(new System.IO.MemoryStream(Header(tag: "HBAMe"))));
            Assert.Equal(FmpError.UnsupportedFormat, new FmpFile().ReadHeader(new System.IO.MemoryStream(Header(tag: "HBAM5"))));
        }

        [Fact]
        public void HeaderTryReadChecksMagicThenEncryptedThenFormatAndLeavesTheDefaultOnFailure()
        {
            var good = Header(totalLength: FmpReader.Header.Length);
            Assert.Equal(FmpError.Ok, FmpReader.Header.TryRead(good, out var header));
            Assert.Equal(4096, header.SectorSize);
            Assert.Equal(20, header.SectorHeadLen);
            Assert.Equal(4, header.PrevSectorOffset);
            Assert.Equal(8, header.NextSectorOffset);
            Assert.Equal(0x5A, header.XorMask);
            Assert.Equal(12, header.VersionNum);
            Assert.Equal("25JAN11", header.VersionDateString);
            Assert.Equal("Pro 12.0", header.VersionString);

            var encryptedBadMagic = Header(totalLength: FmpReader.Header.Length, tag: "HBAMe");
            encryptedBadMagic[14] = 0x00;
            Assert.Equal(FmpError.BadMagicNumber, FmpReader.Header.TryRead(encryptedBadMagic, out header));
            Assert.Equal(0, header.SectorSize);
            Assert.Equal("", header.VersionString);
            Assert.Equal("", header.VersionDateString);
            Assert.Equal(FmpError.EncryptedFile, FmpReader.Header.TryRead(Header(totalLength: FmpReader.Header.Length, tag: "HBAMe"), out header));
            Assert.Equal(0, header.VersionNum);
            Assert.Equal(FmpError.UnsupportedFormat, FmpReader.Header.TryRead(Header(totalLength: FmpReader.Header.Length, tag: "HBAM5"), out header));
            Assert.Equal(0, header.XorMask);
        }

        [Fact]
        public void HeaderStringsStopAtTheFirstNulAndAreEmptyForALeadingNul()
        {
            var buf = Header(totalLength: FmpReader.Header.Length, version: "Pro\0 12.0");
            buf[531] = 0;
            Assert.Equal(FmpError.Ok, FmpReader.Header.TryRead(buf, out var header));
            Assert.Equal("", header.VersionDateString);
            Assert.Equal("Pro", header.VersionString);

            buf = Header(totalLength: FmpReader.Header.Length, version: "\0Pro");
            Assert.Equal(FmpError.Ok, FmpReader.Header.TryRead(buf, out header));
            Assert.Equal("", header.VersionString);

            buf = Header(totalLength: FmpReader.Header.Length, version: "Pro 12.0");
            buf[541] = 0;
            Assert.Equal(FmpError.Ok, FmpReader.Header.TryRead(buf, out header));
            Assert.Equal("", header.VersionString);

            // A byte above 0x7F is ASCII-decoded as a question mark, not as UTF-8 or Latin-1.
            buf = Header(totalLength: FmpReader.Header.Length, version: "Pro 12.0");
            buf[541] = 3;
            buf[542] = (byte)'P';
            buf[543] = 0xE9;
            buf[544] = (byte)'1';
            buf[532] = 0xC3;
            buf[533] = 0xA9;
            Assert.Equal(FmpError.Ok, FmpReader.Header.TryRead(buf, out header));
            Assert.Equal("P?1", header.VersionString);
            Assert.Equal("??", header.VersionDateString.Substring(1, 2));
        }

        // Writes one 4096-byte sector with the HBAM7 header layout into image at sectorIndex.
        private static void Sector(byte[] image, int sectorIndex, int level, int prev, int next, byte[] payload)
        {
            int o = sectorIndex * 4096;
            image[o + 4] = (byte)(prev >> 24); image[o + 5] = (byte)(prev >> 16); image[o + 6] = (byte)(prev >> 8); image[o + 7] = (byte)prev;
            image[o + 8] = (byte)(next >> 24); image[o + 9] = (byte)(next >> 16); image[o + 10] = (byte)(next >> 8); image[o + 11] = (byte)next;
            image[o + 12] = (byte)(level >> 8); image[o + 13] = (byte)level;
            payload.CopyTo(image, o + 20);
        }

        [Fact]
        public void OpenStreamCountsTheBlocksAndReadsTheStreamOnEachWalk()
        {
            var image = Header(3 * 4096);
            Sector(image, 1, 2, 0, 2, new byte[0]);
            Sector(image, 2, 0, 0, 0, Push3);
            var stream = new ReadCountingStream(image);
            var file = FmpFile.Open(stream, "x.fmp12");
            Assert.Equal("x.fmp12", file.FileName);
            Assert.Equal(3L * 4096, file.FileSize);
            Assert.Equal(2, file.BlockCount);
            Assert.True(stream.CanRead);
            int reads = stream.Reads;
            var values = new List<long>();
            Assert.Equal(FmpError.Ok, file.RunWalk(null, c => { values.Add(FmpFile.PathValue(c.Chunk.Data)); return ChunkStatus.Next; }));
            Assert.Equal(new[] { 3L }, values);
            Assert.True(stream.Reads > reads);
        }

        [Fact]
        public void OpenStreamThrowsTheCErrorCodes()
        {
            Assert.Equal(FmpError.Read, Assert.Throws<FmpException>(() => FmpFile.Open(new System.IO.MemoryStream(new byte[0]))).Code);
            Assert.Equal(FmpError.Read, Assert.Throws<FmpException>(() => FmpFile.Open(new System.IO.MemoryStream(Header(4096 + 100)))).Code);

            var nextZero = Header(3 * 4096);
            Sector(nextZero, 1, 2, 0, 0, new byte[0]);
            Assert.Equal(FmpError.BadSectorCount, Assert.Throws<FmpException>(() => FmpFile.Open(new System.IO.MemoryStream(nextZero))).Code);

            var wrongSize = Header(2 * 4096);
            Sector(wrongSize, 1, 2, 0, 2, new byte[0]);
            Assert.Equal(FmpError.BadSectorCount, Assert.Throws<FmpException>(() => FmpFile.Open(new System.IO.MemoryStream(wrongSize))).Code);

            Assert.Equal(FmpError.Seek, Assert.Throws<FmpException>(() => FmpFile.Open(new NonSeekableStream(Header()))).Code);
        }

        [Fact]
        public void OpenStreamMapsAReadFailureLikeAShortRead()
        {
            Assert.Equal(FmpError.Read, Assert.Throws<FmpException>(() => FmpFile.Open(new FailingStream(Header(3 * 4096), failAt: 0))).Code);
            Assert.Equal(FmpError.Read, Assert.Throws<FmpException>(() => FmpFile.Open(new FailingStream(Header(3 * 4096), failAt: 4096))).Code);

            var image = Header(3 * 4096);
            Sector(image, 1, 2, 0, 2, new byte[0]);
            Assert.Equal(FmpError.BadSectorCount, Assert.Throws<FmpException>(() => FmpFile.Open(new FailingStream(image, failAt: 8192))).Code);
        }

        [Fact]
        public void OpenStreamMapsANonReadableStreamToRead()
        {
            Assert.Equal(FmpError.Read, Assert.Throws<FmpException>(() => FmpFile.Open(new NonReadableStream(Header(3 * 4096)))).Code);
        }

        [Fact]
        public void OpenStreamIgnoresAFailingThrowawaySeek()
        {
            var image = Header(3 * 4096);
            Sector(image, 1, 2, 0, 2, new byte[0]);
            Sector(image, 2, 0, 0, 0, Push3);
            // The throwaway seek fails; as a failed fseek does, the stream stays put and later reads misparse.
            var stream = new FailingSeekStream(image, failAfter: 1024);
            var error = Assert.Throws<FmpException>(() => FmpFile.Open(stream, "x.fmp12"));
            Assert.Equal(FmpError.BadSectorCount, error.Code);
            Assert.Equal(0, stream.ReadStarts[0]);
            Assert.Equal(1024, stream.ReadStarts[1]);
        }

        [Fact]
        public void OpenStreamMapsAnUnsupportedLengthToSeek()
        {
            Assert.Equal(FmpError.Seek, Assert.Throws<FmpException>(() => FmpFile.Open(new NoLengthStream(Header(3 * 4096)))).Code);
        }

        [Fact]
        public void OpenNullArgumentsThrowArgumentNullException()
        {
            Assert.Throws<System.ArgumentNullException>(() => FmpFile.Open((System.IO.Stream)null!));
            Assert.Throws<System.ArgumentNullException>(() => FmpFile.Open((string)null!));
        }

        [Fact]
        public void OpenUnopenablePathsThrowOpen()
        {
            Assert.Equal(FmpError.Open, Assert.Throws<FmpException>(() => FmpFile.Open("")).Code);
            Assert.Equal(FmpError.Open, Assert.Throws<FmpException>(() => FmpFile.Open(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fmp-reader-no-such-file.fmp12"))).Code);
            Assert.Equal(FmpError.Open, Assert.Throws<FmpException>(() => FmpFile.Open(System.IO.Path.GetTempPath())).Code);
        }

        [Fact]
        public void OpenWithOptionsThrowsTheSameCodesAndWritesNothing()
        {
            var diag = new System.IO.StringWriter();
            var options = new FmpOpenOptions { Diagnostics = diag };
            FmpError Code(System.IO.Stream stream) => Assert.Throws<FmpException>(() => FmpFile.Open(stream, null, options)).Code;

            Assert.Equal(FmpError.Read, Code(new System.IO.MemoryStream(new byte[0])));
            Assert.Equal(FmpError.Read, Code(new System.IO.MemoryStream(Header(4096 + 100))));
            var nextZero = Header(3 * 4096);
            Sector(nextZero, 1, 2, 0, 0, new byte[0]);
            Assert.Equal(FmpError.BadSectorCount, Code(new System.IO.MemoryStream(nextZero)));
            var wrongSize = Header(2 * 4096);
            Sector(wrongSize, 1, 2, 0, 2, new byte[0]);
            Assert.Equal(FmpError.BadSectorCount, Code(new System.IO.MemoryStream(wrongSize)));
            Assert.Equal(FmpError.Seek, Code(new NonSeekableStream(Header())));
            Assert.Equal(FmpError.Read, Code(new FailingStream(Header(3 * 4096), failAt: 0)));
            Assert.Equal(FmpError.Read, Code(new FailingStream(Header(3 * 4096), failAt: 4096)));
            var image = Header(3 * 4096);
            Sector(image, 1, 2, 0, 2, new byte[0]);
            Assert.Equal(FmpError.BadSectorCount, Code(new FailingStream(image, failAt: 8192)));
            Assert.Equal(FmpError.Read, Code(new NonReadableStream(Header(3 * 4096))));
            Assert.Equal(FmpError.Seek, Code(new NoLengthStream(Header(3 * 4096))));
            Assert.Equal(FmpError.BadMagicNumber, Code(new System.IO.MemoryStream(new byte[3 * 4096])));
            Assert.Equal(FmpError.EncryptedFile, Code(new System.IO.MemoryStream(Header(tag: "HBAMe"))));
            Assert.Equal(FmpError.UnsupportedFormat, Code(new System.IO.MemoryStream(Header(tag: "HBAM5"))));

            var seekImage = Header(3 * 4096);
            Sector(seekImage, 1, 2, 0, 2, new byte[0]);
            Sector(seekImage, 2, 0, 0, 0, Push3);
            Assert.Equal(FmpError.BadSectorCount, Assert.Throws<FmpException>(() => FmpFile.Open(new FailingSeekStream(seekImage, failAfter: 1024), "x.fmp12", options)).Code);

            Assert.Equal(FmpError.Open, Assert.Throws<FmpException>(() => FmpFile.Open("", options)).Code);
            Assert.Equal(FmpError.Open, Assert.Throws<FmpException>(() => FmpFile.Open(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fmp-reader-no-such-file.fmp12"), options)).Code);
            Assert.Equal(FmpError.Open, Assert.Throws<FmpException>(() => FmpFile.Open(System.IO.Path.GetTempPath(), options)).Code);
            Assert.Throws<System.ArgumentNullException>(() => FmpFile.Open((System.IO.Stream)null!, null, options));
            Assert.Throws<System.ArgumentNullException>(() => FmpFile.Open((string)null!, options));
            Assert.Equal("", diag.ToString());
        }

        [Fact]
        public void OpenCopiesDiagnosticsFromTheOptions()
        {
            var image = Header(3 * 4096);
            Sector(image, 1, 2, 0, 2, new byte[0]);
            Sector(image, 2, 0, 0, 0, Push3);
            var diag = new System.IO.StringWriter();
            using (var file = FmpFile.Open(new System.IO.MemoryStream(image), "x.fmp12", new FmpOpenOptions { Diagnostics = diag }))
            {
                Assert.Same(diag, file.Diagnostics);
                Assert.Equal(FmpLocaleSource.Default, file.LocaleSource);
            }
            using (var file = FmpFile.Open(new System.IO.MemoryStream(image), "x.fmp12", new FmpOpenOptions()))
                Assert.Same(System.IO.TextWriter.Null, file.Diagnostics);
            using (var file = FmpFile.Open(new System.IO.MemoryStream(image)))
                Assert.Same(System.IO.TextWriter.Null, file.Diagnostics);
        }

        [Fact]
        public void OpenCopiesTheCompatFlagFromTheOptions()
        {
            var image = Header(3 * 4096);
            Sector(image, 1, 2, 0, 2, new byte[0]);
            Sector(image, 2, 0, 0, 0, Push3);
            Assert.Equal(FmpTextMode.Faithful, new FmpOpenOptions().TextMode);
            using (var file = FmpFile.Open(new System.IO.MemoryStream(image), "x.fmp12", new FmpOpenOptions { TextMode = FmpTextMode.Fmptools }))
                Assert.True(file.FmptoolsCompatibleText);
            using (var file = FmpFile.Open(new System.IO.MemoryStream(image), "x.fmp12", new FmpOpenOptions()))
                Assert.False(file.FmptoolsCompatibleText);
            using (var file = FmpFile.Open(new System.IO.MemoryStream(image)))
                Assert.False(file.FmptoolsCompatibleText);
        }

        [Fact]
        public void TheCompatFlagFromTheOptionsDecodesValuesAsSettingItAfterOpenDoes()
        {
            string path = System.IO.Path.Combine(System.AppContext.BaseDirectory, "fixtures", "fmp12", "Charts.fmp12");
            List<string> Values(FmpFile file)
            {
                var values = new List<string>();
                foreach (var table in file.ListTables())
                    file.ReadValues(table, cell => { values.Add(cell.Column.Name + "=" + cell.Value.Text); return true; });
                return values;
            }
            List<string> faithful, afterOpen, fromOptions;
            using (var file = FmpFile.Open(path))
                faithful = Values(file);
            using (var file = FmpFile.Open(path))
            {
                file.FmptoolsCompatibleText = true;
                afterOpen = Values(file);
            }
            using (var file = FmpFile.Open(path, new FmpOpenOptions { TextMode = FmpTextMode.Fmptools }))
                fromOptions = Values(file);
            Assert.Equal(afterOpen, fromOptions);
            Assert.NotEqual(faithful, fromOptions);
        }

        [Fact]
        public void FmpExceptionMessageNamesTheCode()
        {
            var e = Assert.Throws<FmpException>(() => FmpFile.Open(new System.IO.MemoryStream(new byte[0])));
            Assert.Equal(FmpError.Read, e.Code);
            Assert.Equal("FileMaker file error: Read", e.Message);
            Assert.Equal("FileMaker file error: BadSectorCount", new FmpException(FmpError.BadSectorCount).Message);
        }

        [Fact]
        public void FmpErrorValuesKeepTheirNumbers()
        {
            var expected = new (FmpError Code, int Value)[]
            {
                (FmpError.Ok, 0), (FmpError.Open, 1), (FmpError.Read, 2), (FmpError.Seek, 3), (FmpError.BadMagicNumber, 6),
                (FmpError.BadSector, 7), (FmpError.BadSectorCount, 8), (FmpError.DataExceedsSectorSize, 9), (FmpError.UnrecognizedCode, 11),
                (FmpError.UserAborted, 13), (FmpError.EncryptedFile, 14), (FmpError.UnsupportedFormat, 15),
            };
            Assert.Equal(System.Array.ConvertAll(expected, e => e.Code), (FmpError[])System.Enum.GetValues(typeof(FmpError)));
            Assert.All(expected, e => Assert.Equal(e.Value, (int)e.Code));
        }

        // Builds an HBAM7 image of a header, a root sector whose NextId is the block count, and one level-0 sector per leaf from id 2.
        internal static byte[] LeafImage(params (int Prev, int Next, byte[] Payload)[] leaves)
        {
            var image = Header((leaves.Length + 2) * 4096);
            Sector(image, 1, 2, 0, leaves.Length + 1, new byte[0]);
            for (int i = 0; i < leaves.Length; i++)
                Sector(image, i + 2, 0, leaves[i].Prev, leaves[i].Next, leaves[i].Payload);
            return image;
        }

        // The table metadata node [3][16][5][128 + n] holding a masked inline name, popped back to level 0.
        private static byte[] TableNode(int n, string name) =>
            FmpFileReadValuesTests.Concat(new byte[] { 0x20, 0x03, 0x20, 0x10, 0x20, 0x05, 0x28, 0x80, (byte)n, 0x06, 0x10, (byte)name.Length },
                Masked(name).ToArray(), new byte[] { 0x40, 0x40, 0x40, 0x40 });

        // Leaf 2 holds table 1 "T", column 1 "A" and rows 1-2; leaf 3 holds row 3.
        internal static byte[] TableImage() => LeafImage(
            (0, 3, FmpFileReadValuesTests.Concat(TableNode(1, "T"), FmpFileReadValuesTests.Column(1, 1, "A", Mask),
                FmpFileReadValuesTests.Row(1, 1, FmpFileReadValuesTests.Value(1, "a", Mask)),
                FmpFileReadValuesTests.Row(1, 2, FmpFileReadValuesTests.Value(1, "b", Mask)))),
            (2, 0, FmpFileReadValuesTests.Row(1, 3, FmpFileReadValuesTests.Value(1, "c", Mask))));

        // Lists the tables, then reads every value of each as "table:row:column=text".
        private static (List<string> Values, FmpError Error) ReadAll(FmpFile file)
        {
            var values = new List<string>();
            var error = FmpError.Ok;
            foreach (var table in file.ListTables())
            {
                file.ListColumns(table);
                error = file.ReadValues(table, cell =>
                {
                    values.Add(table.Name + ":" + cell.Row + ":" + cell.Column.Name + "=" + cell.Value.Text);
                    return true;
                });
            }
            return (values, error);
        }

        [Fact]
        public void StreamWalkEndsACyclicChainAtTheFirstRevisit()
        {
            using var file = FmpFile.Open(new System.IO.MemoryStream(LeafImage((0, 3, Push3), (2, 2, Push5))));
            var seen = new List<string>();
            Assert.Equal(FmpError.Ok, file.RunWalk(
                b => { seen.Add("B" + b.ThisId); return true; },
                c => { seen.Add("C" + FmpFile.PathValue(c.Chunk.Data)); return ChunkStatus.Next; }));
            Assert.Equal(new[] { "B2", "C3", "B3", "C5" }, seen);
        }

        [Fact]
        public void StreamWalkEndsWithOkAtANextIdPastTheLastBlockWithoutReadingPastTheFile()
        {
            foreach (int next in new[] { 4, int.MaxValue })
            {
                var stream = new ReadCountingStream(LeafImage((0, 3, Push3), (2, next, Push5)));
                using var file = FmpFile.Open(stream);
                Assert.Equal(3, file.BlockCount);
                stream.ReadStarts.Clear();
                var seen = new List<int>();
                Assert.Equal(FmpError.Ok, file.RunWalk(b => { seen.Add(b.ThisId); return true; }, c => ChunkStatus.Next));
                Assert.Equal(new[] { 2, 3 }, seen);
                Assert.Equal(new long[] { 2 * 4096, 3 * 4096 }, stream.ReadStarts);
            }
        }

        [Fact]
        public void TruncatedLastSectorFailsOpenOrTheWalkThatReachesIt()
        {
            var image = TableImage();
            Assert.Equal(FmpError.BadSectorCount, Assert.Throws<FmpException>(() => FmpFile.Open(new System.IO.MemoryStream(image, 0, image.Length - 100))).Code);

            var stream = new System.IO.MemoryStream();
            stream.Write(image, 0, image.Length);
            using var file = FmpFile.Open(stream);
            var diag = new System.IO.StringWriter();
            file.Diagnostics = diag;
            var table = Assert.Single(file.ListTables());
            // Leaf 3's closing pop to level 0 keys (0, 0), which puts that leaf in the ListTables range.
            stream.SetLength(image.Length - 100);

            var values = new List<string>();
            var error = file.ReadValues(table, cell => { values.Add(cell.Value.Text); return true; });
            Assert.Equal(FmpError.BadSectorCount, error);
            Assert.Equal(new[] { "a", "b" }, values);
            Assert.Equal("", diag.ToString());
            Assert.Equal(FmpError.BadSectorCount, Assert.Throws<FmpException>(() => file.ListTables()).Code);
            Assert.Equal("", diag.ToString());
        }

        [Fact]
        public void NonSeekableStreamFailsOpenAndAMovedPositionDoesNotChangeTheOutput()
        {
            Assert.Equal(FmpError.Seek, Assert.Throws<FmpException>(() => FmpFile.Open(new NonSeekableStream(TableImage()))).Code);

            var stream = new System.IO.MemoryStream(TableImage());
            using var file = FmpFile.Open(stream);
            var first = ReadAll(file);
            Assert.Equal(FmpError.Ok, first.Error);
            Assert.Equal(new[] { "T:1:A=a", "T:2:A=b", "T:3:A=c" }, first.Values);
            stream.Position = 1234;
            var second = ReadAll(file);
            Assert.Equal(first.Error, second.Error);
            Assert.Equal(first.Values, second.Values);
            stream.Position = 3 * 4096;
            var third = ReadAll(file);
            Assert.Equal(first.Error, third.Error);
            Assert.Equal(first.Values, third.Values);
        }

        [Fact]
        public void WalksAfterDisposeThrowAndPropertiesStayReadable()
        {
            var stream = new System.IO.MemoryStream(TableImage());
            var file = FmpFile.Open(stream, "x.fmp12");
            var table = Assert.Single(file.ListTables());
            file.Dispose();
            Assert.False(stream.CanRead);
            Assert.Throws<System.ObjectDisposedException>(() => file.ListTables());
            Assert.Throws<System.ObjectDisposedException>(() => file.ListColumns(table));
            Assert.Throws<System.ObjectDisposedException>(() => file.ReadValues(table, cell => true));
            Assert.Throws<System.ObjectDisposedException>(() => file.ReadGlobals(table));
            file.Dispose();
            Assert.Equal("x.fmp12", file.FileName);
            Assert.NotNull(file.Locale);
        }

        [Fact]
        public void DisposeReleasesAFileOpenedByPath()
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fmp-reader-dispose-" + System.Guid.NewGuid().ToString("N") + ".fmp12");
            System.IO.File.WriteAllBytes(path, TableImage());
            try
            {
                var file = FmpFile.Open(path);
                Assert.Equal(new[] { "T:1:A=a", "T:2:A=b", "T:3:A=c" }, ReadAll(file).Values);
                file.Dispose();
                using (new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
                {
                }
                System.IO.File.Delete(path);
                Assert.False(System.IO.File.Exists(path));
            }
            finally
            {
                if (System.IO.File.Exists(path))
                    System.IO.File.Delete(path);
            }
        }

        [Fact]
        public void AFailedOpenLeavesTheCallersStreamOpen()
        {
            var badMagic = new System.IO.MemoryStream(new byte[3 * 4096]);
            Assert.Equal(FmpError.BadMagicNumber, Assert.Throws<FmpException>(() => FmpFile.Open(badMagic)).Code);
            Assert.True(badMagic.CanRead);

            var nonSeekable = new NonSeekableStream(TableImage());
            Assert.Equal(FmpError.Seek, Assert.Throws<FmpException>(() => FmpFile.Open(nonSeekable)).Code);
            Assert.True(nonSeekable.CanRead);

            var image = Header(3 * 4096);
            Sector(image, 1, 2, 0, 2, new byte[0]);
            var failing = new FailingStream(image, failAt: 8192);
            Assert.Equal(FmpError.BadSectorCount, Assert.Throws<FmpException>(() => FmpFile.Open(failing)).Code);
            Assert.True(failing.CanRead);
        }

        [Fact]
        public void AStreamTheCallerClosesBeforeAWalkEndsTheWalkAsAFailedRead()
        {
            var stream = new System.IO.MemoryStream(TableImage());
            using var file = FmpFile.Open(stream);
            stream.Dispose();
            // A read from a disposed stream now ends the walk as a failed read instead of crashing the walk with ObjectDisposedException.
            Assert.Equal(FmpError.BadSectorCount, Assert.Throws<FmpException>(() => file.ListTables()).Code);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void B1AFailureAfterAChunkIsReportedOnceInCompatModeAndAFailureWithNoChunkOnEveryWalk(bool compat)
        {
            const string Lines = " **** UNRECOGNIZED CODE 0x41 @ [2] *****\nERROR processing block, reporting partial results...\n";
            using (var file = FmpFile.Open(new System.IO.MemoryStream(LeafImage((0, 3, new byte[] { 0x20, 0x03, 0x41 }), (2, 0, Push5)))))
            {
                var diag = new System.IO.StringWriter { NewLine = "\n" };
                file.Diagnostics = diag;
                file.FmptoolsCompatibleText = compat;
                var seen = new List<string>();
                FmpError Walk() => file.RunWalk(
                    b => { seen.Add("B" + b.ThisId); return true; },
                    c => { seen.Add("C" + FmpFile.PathValue(c.Chunk.Data)); return ChunkStatus.Next; });

                Assert.Equal(FmpError.UnrecognizedCode, Walk());
                Assert.Equal(new[] { "B2", "C3" }, seen);
                Assert.Equal(Lines, diag.ToString());
                Assert.True(file.IsPartialParseKept(2));

                seen.Clear();
                if (compat)
                {
                    Assert.Equal(FmpError.Ok, Walk());
                    Assert.Equal(new[] { "B2", "C3", "B3", "C5" }, seen);
                }
                else
                {
                    Assert.Equal(FmpError.UnrecognizedCode, Walk());
                    Assert.Equal(new[] { "B2", "C3" }, seen);
                }
                Assert.Equal(Lines, diag.ToString());
            }

            const string NoChunkLines = " **** UNRECOGNIZED CODE 0x41 @ [0] *****\nERROR processing block, reporting partial results...\n";
            using (var file = FmpFile.Open(new System.IO.MemoryStream(LeafImage((0, 3, new byte[] { 0x41 }), (2, 0, Push5)))))
            {
                var diag = new System.IO.StringWriter { NewLine = "\n" };
                file.Diagnostics = diag;
                int blocks = 0;
                Assert.Equal(FmpError.UnrecognizedCode, file.RunWalk(b => { blocks++; return true; }, c => ChunkStatus.Next));
                Assert.Equal(NoChunkLines, diag.ToString());
                Assert.Equal(FmpError.UnrecognizedCode, file.RunWalk(b => { blocks++; return true; }, c => ChunkStatus.Next));
                Assert.Equal(NoChunkLines + NoChunkLines, diag.ToString());
                Assert.Equal(2, blocks);
                Assert.False(file.IsPartialParseKept(2));
            }
        }

        [Fact]
        public void ABlockPastTwoGigabytesIsReadAtItsLongOffset()
        {
            const int far = 524289;
            var sectors = new Dictionary<long, byte[]>();
            sectors[0] = Header(4096);
            var image = new byte[2 * 4096];
            Sector(image, 1, 2, 0, far + 1, new byte[0]);
            sectors[1] = image[4096..];
            image = new byte[2 * 4096];
            Sector(image, 1, 0, 0, far, Push3);
            sectors[2] = image[4096..];
            image = new byte[2 * 4096];
            Sector(image, 1, 0, 2, 0, Push5);
            sectors[far] = image[4096..];
            var stream = new SparseSectorStream(sectors, (far + 2L) * 4096);

            using var file = FmpFile.Open(stream);
            Assert.Equal(far + 1, file.BlockCount);
            var seen = new List<string>();
            Assert.Equal(FmpError.Ok, file.RunWalk(
                b => { seen.Add("B" + b.ThisId); return true; },
                c => { seen.Add("C" + FmpFile.PathValue(c.Chunk.Data)); return ChunkStatus.Next; }));
            Assert.Equal(new[] { "B2", "C3", "B" + far, "C5" }, seen);
            Assert.True((long)far * 4096 > int.MaxValue);
            Assert.Contains((long)far * 4096, stream.ReadStarts);
        }

        [Fact]
        public void FirstLeafScanStopsAtTheFirstMatchAndIsCachedOnlyWhenItSucceeds()
        {
            var source = new ArrayBlockSource(new[]
            {
                new Block { Level = 2 },
                new Block { Level = 1, PrevId = 0 },
                new Block { Level = 0, PrevId = 0, Payload = Push3 },
                new Block { Level = 0, PrevId = 0 },
            });
            Assert.Equal(3, new FmpFile { BlockSource = source }.FirstLeafBlock());
            Assert.Equal(new[] { 0, 1, 1, 0 }, new[] { source.Reads(1), source.Reads(2), source.Reads(3), source.Reads(4) });

            source = new ArrayBlockSource(new[]
            {
                new Block { Level = 2 },
                new Block { Level = 1, PrevId = 0 },
                new Block { Level = 0, PrevId = 0, Payload = Push3 },
            });
            var file = new FmpFile { Header = new Header { VersionNum = 12 }, BlockSource = source };
            Assert.Equal(FmpError.Ok, file.RunWalk(null, c => ChunkStatus.Next));
            Assert.Equal(FmpError.Ok, file.RunWalk(null, c => ChunkStatus.Next));
            Assert.Equal(1, source.Reads(2));
            Assert.Equal(3, source.Reads(3));

            var unreadable = new ArrayBlockSource(new[] { new Block { Level = 2 }, null, new Block { Level = 0, PrevId = 0 } });
            file = new FmpFile { Header = new Header { VersionNum = 12 }, BlockSource = unreadable };
            var diag = new System.IO.StringWriter();
            file.Diagnostics = diag;
            int calls = 0;
            Assert.Equal(FmpError.BadSectorCount, file.RunWalk(b => { calls++; return true; }, c => { calls++; return ChunkStatus.Next; }));
            Assert.Equal(FmpError.BadSectorCount, file.RunWalk(b => { calls++; return true; }, c => { calls++; return ChunkStatus.Next; }));
            Assert.Equal(2, unreadable.Reads(2));
            Assert.Equal(0, unreadable.Reads(3));
            Assert.Equal(0, calls);
            Assert.Equal("", diag.ToString());
        }

        [Fact]
        public void AnUnreadableSectorEndsTheWalkWithBadSectorCountAfterTheBlocksBeforeIt()
        {
            var source = new ArrayBlockSource(new[] { new Block { Level = 2 }, new Block { Level = 0, NextId = 3, Payload = Push3 }, null });
            var file = new FmpFile { Header = new Header { VersionNum = 12 }, BlockSource = source };
            var diag = new System.IO.StringWriter();
            file.Diagnostics = diag;
            var seen = new List<string>();
            Assert.Equal(FmpError.BadSectorCount, file.RunWalk(
                b => { seen.Add("B" + b.ThisId); return true; },
                c => { seen.Add("C" + FmpFile.PathValue(c.Chunk.Data)); return ChunkStatus.Next; }));
            Assert.Equal(new[] { "B2", "C3" }, seen);
            Assert.Equal("", diag.ToString());
        }

        [Fact]
        public void AReadFailureInTheLocaleWalkFailsOpenWithBadSectorCountAndLeavesTheStreamOpen()
        {
            // Leaf 2 holds only [2], so the locale walk reads leaf 3, the first sector the read fails at.
            var image = LeafImage((0, 3, FmpFileReadValuesTests.Concat(new byte[] { 0x20, 0x02 }, FmpFileReadValuesTests.Pop)), (2, 0, Push3));
            var stream = new FailingStream(image, failAt: 3 * 4096);
            Assert.Equal(FmpError.BadSectorCount, Assert.Throws<FmpException>(() => FmpFile.Open(stream)).Code);
            Assert.True(stream.CanRead);

            var diag = new System.IO.StringWriter();
            stream = new FailingStream(image, failAt: 3 * 4096);
            Assert.Equal(FmpError.BadSectorCount, Assert.Throws<FmpException>(() => FmpFile.Open(stream, null, new FmpOpenOptions { Diagnostics = diag })).Code);
            Assert.True(stream.CanRead);
            Assert.Equal("", diag.ToString());

            using (var file = FmpFile.Open(new System.IO.MemoryStream(image)))
                Assert.Equal(FmpLocaleSource.Default, file.LocaleSource);
        }

        [Fact]
        public void AFailedOpenByPathClosesTheFile()
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fmp-reader-badmagic-" + System.Guid.NewGuid().ToString("N") + ".fmp12");
            System.IO.File.WriteAllBytes(path, new byte[3 * 4096]);
            try
            {
                Assert.Equal(FmpError.BadMagicNumber, Assert.Throws<FmpException>(() => FmpFile.Open(path)).Code);
                using (new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
                {
                }
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        // The node [3][5], whose second chunk ends the locale walk.
        private static readonly byte[] AboveTwo = { 0x20, 0x03, 0x20, 0x05, 0x40, 0x40 };

        [Fact]
        public void AReadFailurePastTheSectorsOpenReadsSurfacesAtWalkTime()
        {
            // Leaf 2 holds a node above [2], so the locale walk stops there and Open never reads leaf 3.
            var image = LeafImage((0, 3, AboveTwo), (2, 4, Push5), (3, 0, Push5));
            using (var file = FmpFile.Open(new FailingStream(image, failAt: 3 * 4096)))
                Assert.Equal(FmpError.BadSectorCount, Assert.Throws<FmpException>(() => file.ListTables()).Code);

            // Leaf 2 holds [2] and leaf 3 a node above it, so the locale walk stops before leaf 4.
            image = LeafImage((0, 3, FmpFileReadValuesTests.Concat(new byte[] { 0x20, 0x02 }, FmpFileReadValuesTests.Pop)), (2, 4, AboveTwo), (3, 0, Push5));
            using (var file = FmpFile.Open(new FailingStream(image, failAt: 4 * 4096)))
                Assert.Equal(FmpError.BadSectorCount, Assert.Throws<FmpException>(() => file.ListTables()).Code);
        }

        [Fact]
        public void WalksAfterDisposeThrowFromTheDisposedCheckWhileTheSourceStillReads()
        {
            var source = new ArrayBlockSource(new[] { new Block { Level = 2 }, new Block { Level = 0, Payload = Push3 } });
            var file = new FmpFile { Header = new Header { VersionNum = 12 }, BlockSource = source };
            var table = FmpFileReadValuesTests.Table(1);
            Assert.Equal(FmpError.Ok, file.RunWalk(null, c => ChunkStatus.Next));
            file.Dispose();
            Assert.True(source.Disposed);
            Assert.NotNull(source.ReadBlock(2));
            int reads = source.TotalReads;
            Assert.Throws<System.ObjectDisposedException>(() => file.ListTables());
            Assert.Throws<System.ObjectDisposedException>(() => file.ListColumns(table));
            Assert.Throws<System.ObjectDisposedException>(() => file.ReadValues(table, cell => true));
            Assert.Throws<System.ObjectDisposedException>(() => file.ReadGlobals(table));
            Assert.Equal(reads, source.TotalReads);
        }

        [Fact]
        public void ReadLocaleKeepsTheB1FlagWhenItsWalkEndsInAReadFailure()
        {
            var source = new ArrayBlockSource(new[] { new Block { Level = 2 }, new Block { Level = 0, NextId = 3, Payload = new byte[] { 0x20, 0x02, 0x41 } }, null });
            // Compat mode, where the locale walk passes the kept block and reaches the read failure.
            var file = new FmpFile { Header = new Header { VersionNum = 12 }, BlockSource = source, FmptoolsCompatibleText = true };
            Assert.Equal(FmpError.UnrecognizedCode, file.RunWalk(null, c => ChunkStatus.Next));
            Assert.True(file.IsPartialParseKept(2));
            Assert.Null(file.ReadLocale(out FmpError walkError));
            Assert.Equal(FmpError.BadSectorCount, walkError);
            Assert.True(file.IsPartialParseKept(2));
        }

        [Fact]
        public void AMovedPositionIsSeekedFromEvenWhenTheLastWalkEndedAtTheFirstLeaf()
        {
            // Id 2 is not a leaf, so the first leaf is 3; the chain 3 -> 2 ends with the stream at leaf 3's offset.
            var image = Header(4 * 4096);
            Sector(image, 1, 2, 0, 3, new byte[0]);
            Sector(image, 2, 1, 0, 0, Push5);
            Sector(image, 3, 0, 0, 2, Push3);
            var stream = new System.IO.MemoryStream(image);
            using var file = FmpFile.Open(stream);
            var first = new List<string>();
            Assert.Equal(FmpError.Ok, file.RunWalk(b => { first.Add("B" + b.ThisId); return true; }, c => { first.Add("C" + FmpFile.PathValue(c.Chunk.Data)); return ChunkStatus.Next; }));
            Assert.Equal(new[] { "B3", "C3", "B2", "C5" }, first);
            Assert.Equal(3 * 4096, stream.Position);
            stream.Position = 0;
            var second = new List<string>();
            Assert.Equal(FmpError.Ok, file.RunWalk(b => { second.Add("B" + b.ThisId); return true; }, c => { second.Add("C" + FmpFile.PathValue(c.Chunk.Data)); return ChunkStatus.Next; }));
            Assert.Equal(first, second);
        }

        // Counts Read calls and records the position each starts at.
        private sealed class ReadCountingStream : System.IO.MemoryStream
        {
            public ReadCountingStream(byte[] data) : base(data) { }
            public int Reads { get; private set; }
            public List<long> ReadStarts { get; } = new List<long>();
            public override int Read(byte[] buffer, int offset, int count)
            {
                Reads++;
                ReadStarts.Add(Position);
                return base.Read(buffer, offset, count);
            }
        }

        // A seekable read-only stream of the given length whose sectors are zero except those in the map; records each Read's start.
        private sealed class SparseSectorStream : System.IO.Stream
        {
            private readonly Dictionary<long, byte[]> _sectors;
            private readonly long _length;
            private long _position;

            public SparseSectorStream(Dictionary<long, byte[]> sectors, long length)
            {
                _sectors = sectors;
                _length = length;
            }

            public List<long> ReadStarts { get; } = new List<long>();
            public override bool CanRead => true;
            public override bool CanSeek => true;
            public override bool CanWrite => false;
            public override long Length => _length;

            public override long Position
            {
                get => _position;
                set => _position = value;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                ReadStarts.Add(_position);
                int n = (int)System.Math.Min(count, System.Math.Max(0, _length - _position));
                for (int i = 0; i < n; i++)
                {
                    long pos = _position + i;
                    buffer[offset + i] = _sectors.TryGetValue(pos / 4096, out var sector) && pos % 4096 < sector.Length ? sector[pos % 4096] : (byte)0;
                }
                _position += n;
                return n;
            }

            public override long Seek(long offset, System.IO.SeekOrigin origin)
            {
                _position = origin switch
                {
                    System.IO.SeekOrigin.Begin => offset,
                    System.IO.SeekOrigin.Current => _position + offset,
                    _ => _length + offset,
                };
                return _position;
            }

            public override void Flush() { }
            public override void SetLength(long value) => throw new System.NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new System.NotSupportedException();
        }

        private sealed class NonSeekableStream : System.IO.MemoryStream
        {
            public NonSeekableStream(byte[] data) : base(data) { }
            public override bool CanSeek => false;
        }

        // Reads the underlying stream but reports that it cannot read, like a write-only FileStream.
        private sealed class NonReadableStream : System.IO.MemoryStream
        {
            public NonReadableStream(byte[] data) : base(data) { }
            public override bool CanRead => false;
            public override int Read(byte[] buffer, int offset, int count) => throw new System.NotSupportedException();
        }

        // Throws IOException on the first Read that starts at or past failAt.
        private sealed class FailingStream : System.IO.MemoryStream
        {
            private readonly long _failAt;
            public FailingStream(byte[] data, long failAt) : base(data) { _failAt = failAt; }
            public override int Read(byte[] buffer, int offset, int count)
            {
                if (Position >= _failAt)
                    throw new System.IO.IOException("disk error");
                return base.Read(buffer, offset, count);
            }
        }

        // Throws IOException from Seek once the position is at or past failAfter, as a failing fseek does.
        private sealed class NoLengthStream : System.IO.MemoryStream
        {
            public NoLengthStream(byte[] data) : base(data) { }
            public override long Length => throw new System.NotSupportedException();
        }

        private sealed class FailingSeekStream : System.IO.MemoryStream
        {
            private readonly long _failAfter;
            public FailingSeekStream(byte[] data, long failAfter) : base(data) { _failAfter = failAfter; }
            public System.Collections.Generic.List<long> ReadStarts { get; } = new System.Collections.Generic.List<long>();
            public override int Read(byte[] buffer, int offset, int count)
            {
                ReadStarts.Add(Position);
                return base.Read(buffer, offset, count);
            }
            public override long Seek(long offset, System.IO.SeekOrigin origin)
            {
                if (Position >= _failAfter)
                    throw new System.IO.IOException("seek error");
                return base.Seek(offset, origin);
            }
        }
    }

    // What a test handler asks of RunWalk: go on, skip the rest of the leaf, or stop the walk.
    internal enum ChunkStatus
    {
        Next,
        Done,
        Abort,
    }

    internal static class WalkTestExtensions
    {
        // Runs a walk as the walkers do: Done skips the rest of the leaf; Abort leaves the loop and reads as UserAborted unless a block had failed.
        public static FmpError RunWalk(this FmpFile file, System.Func<Block, bool>? leafFilter, System.Func<ChunkContext, ChunkStatus> handler, long keyLo = 0, long keyHi = long.MaxValue)
        {
            var walk = file.Walk(keyLo, keyHi);
            walk.LeafFilter = leafFilter;
            foreach (var c in walk)
            {
                var status = handler(c);
                if (status == ChunkStatus.Done)
                    walk.SkipLeaf();
                else if (status == ChunkStatus.Abort)
                    return walk.Error == FmpError.Ok ? FmpError.UserAborted : walk.Error;
            }
            return walk.Error;
        }
    }
}
