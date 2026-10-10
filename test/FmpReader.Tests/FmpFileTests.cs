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

        private static Chunk ChunkWithPath(int pathLevel, params byte[][] entries)
        {
            var path = new List<ByteSlice?>();
            foreach (var e in entries)
                path.Add(Slice(e));
            return new Chunk { Path = path, PathLevel = pathLevel };
        }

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
            Assert.True(FmpFile.PathIs(Slice(0x10), 16));
            Assert.False(FmpFile.PathIs(Slice(0x10), 17));
            Assert.True(FmpFile.PathIs(null, 0));
        }

        [Fact]
        public void TablePathDepthIsPathLevelMinusOne()
        {
            Assert.Equal(2, FmpFile.TablePathDepth(new Chunk { PathLevel = 3 }));
            Assert.Equal(-1, FmpFile.TablePathDepth(new Chunk { PathLevel = 0 }));
        }

        [Fact]
        public void TablePathMatchStart1NeedsDepthTableNodeAndValue()
        {
            var chunk = ChunkWithPath(3, new byte[] { 0x80, 0x01 }, new byte[] { 0x05 }, new byte[] { 0x07 });
            Assert.True(FmpFile.TablePathMatchStart1(chunk, 2, 5));
            Assert.False(FmpFile.TablePathMatchStart1(chunk, 3, 5));
            Assert.False(FmpFile.TablePathMatchStart1(chunk, 2, 6));

            var notTable = ChunkWithPath(3, new byte[] { 0x7F }, new byte[] { 0x05 }, new byte[] { 0x07 });
            Assert.False(FmpFile.TablePathMatchStart1(notTable, 2, 5));
        }

        [Fact]
        public void TablePathMatchStart2NeedsBothValues()
        {
            var chunk = ChunkWithPath(4, new byte[] { 0x80, 0x00 }, new byte[] { 0x03 }, new byte[] { 0x05 }, new byte[] { 0x01 });
            Assert.True(FmpFile.TablePathMatchStart2(chunk, 3, 3, 5));
            Assert.False(FmpFile.TablePathMatchStart2(chunk, 3, 3, 6));
            Assert.False(FmpFile.TablePathMatchStart2(chunk, 2, 3, 5));
        }

        [Fact]
        public void TablePathMatchIgnoresEntriesAtOrAbovePathLevel()
        {
            var chunk = ChunkWithPath(2, new byte[] { 0x80, 0x00 }, new byte[] { 0x03 }, new byte[] { 0x05 });
            Assert.True(FmpFile.TablePathMatchStart1(chunk, 1, 3));
            Assert.False(FmpFile.TablePathMatchStart2(chunk, 1, 3, 5));
        }

        [Fact]
        public void NameChunkInlineKey16AtNodeLevel()
        {
            var inline = new Chunk { PathLevel = 4, Type = ChunkType.FieldRefSimple, RefSimple = 16 };
            Assert.True(FmpFile.NameChunk(inline, 4, 16, out bool first));
            Assert.True(first);

            var other = new Chunk { PathLevel = 4, Type = ChunkType.FieldRefSimple, RefSimple = 17 };
            Assert.False(FmpFile.NameChunk(other, 4, 16, out _));
        }

        [Fact]
        public void NameChunkSegmentsUnderSubPath16()
        {
            byte[] p = { 0x01 };
            var refOne = ChunkWithPath(5, p, p, p, p, new byte[] { 0x10 });
            refOne.Type = ChunkType.FieldRefSimple;
            refOne.RefSimple = 1;
            Assert.True(FmpFile.NameChunk(refOne, 4, 16, out bool first));
            Assert.True(first);

            refOne.RefSimple = 2;
            Assert.True(FmpFile.NameChunk(refOne, 4, 16, out first));
            Assert.False(first);

            refOne.RefSimple = 0;
            Assert.False(FmpFile.NameChunk(refOne, 4, 16, out _));

            var segment = ChunkWithPath(5, p, p, p, p, new byte[] { 0x10 });
            segment.Type = ChunkType.DataSegment;
            segment.SegmentIndex = 1;
            Assert.True(FmpFile.NameChunk(segment, 4, 16, out first));
            Assert.True(first);

            segment.SegmentIndex = 3;
            Assert.True(FmpFile.NameChunk(segment, 4, 16, out first));
            Assert.False(first);

            segment.SegmentIndex = 0;
            Assert.False(FmpFile.NameChunk(segment, 4, 16, out _));
        }

        [Fact]
        public void NameChunkRejectsOtherSubPathsAndDepths()
        {
            byte[] p = { 0x01 };
            var wrongKey = ChunkWithPath(5, p, p, p, p, new byte[] { 0x11 });
            wrongKey.Type = ChunkType.FieldRefSimple;
            wrongKey.RefSimple = 1;
            Assert.False(FmpFile.NameChunk(wrongKey, 4, 16, out _));

            var tooDeep = ChunkWithPath(6, p, p, p, p, new byte[] { 0x10 }, p);
            tooDeep.Type = ChunkType.FieldRefSimple;
            tooDeep.RefSimple = 1;
            Assert.False(FmpFile.NameChunk(tooDeep, 4, 16, out _));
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
            var file = new FmpFile { XorMask = Mask, FmptoolsCompatibleText = true };
            var name = Filled(64, 0xFF);
            int used = 0;
            file.AppendName(new Chunk { Data = Masked("AB") }, true, ref name, ref used);
            file.AppendName(new Chunk { Data = Masked("CD") }, false, ref name, ref used);
            Assert.Equal(4, Internal.Strlen(name));
            Assert.Equal(4, used);
            Assert.Equal("ABCD", System.Text.Encoding.ASCII.GetString(name, 0, 4));

            file.AppendName(new Chunk { Data = Masked("XY") }, true, ref name, ref used);
            Assert.Equal(2, Internal.Strlen(name));
            Assert.Equal(2, used);
            Assert.Equal((byte)'X', name[0]);
        }

        [Fact]
        public void AppendNameReturnsEarlyWhenOnlyTheNulFits()
        {
            var file = new FmpFile { XorMask = Mask, FmptoolsCompatibleText = true };
            var name = Filled(64, (byte)'a');
            name[63] = 0;
            int used = 63;
            var before = (byte[])name.Clone();
            file.AppendName(new Chunk { Data = Masked("Z") }, false, ref name, ref used);
            Assert.Equal(before, name);
            Assert.Equal(63, used);
        }

        [Fact]
        public void AppendNameCutsMidCharacterWhenNameFillsBufferB2()
        {
            var file = new FmpFile { XorMask = Mask, FmptoolsCompatibleText = true };
            var raw = new byte[63];
            for (int i = 0; i < 62; i++)
                raw[i] = (byte)('a' ^ Mask);
            raw[62] = 0xE9 ^ Mask;
            var name = new byte[64];
            int used = 0;
            file.AppendName(new Chunk { Data = Slice(raw) }, true, ref name, ref used);
            Assert.Equal(63, Internal.Strlen(name));
            Assert.Equal(63, used);
            Assert.Equal(0xC3, name[62]);
            Assert.Equal(0, name[63]);
        }

        [Fact]
        public void AppendNameFaithfulAppendsAtTheTrackedLength()
        {
            var file = new FmpFile { XorMask = Mask };
            var name = Filled(64, 0xFF);
            int used = 0;
            file.AppendName(new Chunk { Data = Masked(" A") }, true, ref name, ref used);
            file.AppendName(new Chunk { Data = Masked("\tB") }, false, ref name, ref used);
            Assert.Equal(4, used);
            Assert.Equal(" A\tB", System.Text.Encoding.ASCII.GetString(name, 0, used));
            Assert.Equal(0xFF, name[4]);

            file.AppendName(new Chunk { Data = Masked("XY") }, true, ref name, ref used);
            Assert.Equal(2, used);
            Assert.Equal("XY", System.Text.Encoding.ASCII.GetString(name, 0, used));
        }

        [Fact]
        public void AppendNameFaithfulGrowsTheBufferForA200ByteNameB2()
        {
            var file = new FmpFile { XorMask = Mask };
            var name = new byte[64];
            int used = 0;
            file.AppendName(new Chunk { Data = Masked(new string('a', 100)) }, true, ref name, ref used);
            file.AppendName(new Chunk { Data = Masked(new string('b', 100)) }, false, ref name, ref used);
            Assert.Equal(200, used);
            Assert.Equal(new string('a', 100) + new string('b', 100), System.Text.Encoding.ASCII.GetString(name, 0, used));

            file.FmptoolsCompatibleText = true;
            name = new byte[64];
            used = 0;
            file.AppendName(new Chunk { Data = Masked(new string('a', 100)) }, true, ref name, ref used);
            file.AppendName(new Chunk { Data = Masked(new string('b', 100)) }, false, ref name, ref used);
            Assert.Equal(63, used);
            Assert.Equal(new string('a', 63), System.Text.Encoding.ASCII.GetString(name, 0, used));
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
            var chunk = new Chunk { Data = Slice(raw) };

            var faithful = new FmpTable();
            new FmpFile { XorMask = Mask }.AppendName(chunk, true, ref faithful.Utf8Name, ref faithful.Utf8NameUsed);
            Assert.Equal(prefix + characterBytes, faithful.Utf8NameUsed);
            Assert.Equal(new string('a', prefix) + character, faithful.Name);

            var compat = new FmpTable();
            new FmpFile { XorMask = Mask, FmptoolsCompatibleText = true }.AppendName(chunk, true, ref compat.Utf8Name, ref compat.Utf8NameUsed);
            Assert.Equal(prefix, compat.Utf8NameUsed);
            Assert.Equal(new string('a', prefix), compat.Name);
        }

        // The 64th output byte ends a two-byte (U+00E9) or a three-byte (U+4E2D through SQU) character.
        [Theory]
        [InlineData(62, new byte[] { 0xE9 }, "é")]
        [InlineData(61, new byte[] { 0x0E, 0x4E, 0x2D }, "中")]
        public void NameWhose64thByteEndsACharacterIsWholeOnlyInFaithfulModeB2(int prefix, byte[] tail, string character)
        {
            var raw = new byte[prefix + tail.Length];
            for (int i = 0; i < prefix; i++)
                raw[i] = (byte)('a' ^ Mask);
            for (int i = 0; i < tail.Length; i++)
                raw[prefix + i] = (byte)(tail[i] ^ Mask);
            var chunk = new Chunk { Data = Slice(raw) };

            var faithful = new FmpTable();
            new FmpFile { XorMask = Mask }.AppendName(chunk, true, ref faithful.Utf8Name, ref faithful.Utf8NameUsed);
            Assert.Equal(new string('a', prefix) + character, faithful.Name);

            var compat = new FmpTable();
            new FmpFile { XorMask = Mask, FmptoolsCompatibleText = true }.AppendName(chunk, true, ref compat.Utf8Name, ref compat.Utf8NameUsed);
            Assert.Equal(63, compat.Utf8NameUsed);
            Assert.Equal(new string('a', prefix) + "�", compat.Name);
        }

        [Fact]
        public void ProcessChunkChainTracksPushAndPop()
        {
            var file = new FmpFile { VersionNum = 12 };
            var chunks = new List<Chunk>
            {
                new Chunk { Type = ChunkType.PathPush, Data = Slice(0x03) },
                new Chunk { Type = ChunkType.PathPush, Data = Slice(0x05) },
                new Chunk { Type = ChunkType.PathPop },
                new Chunk { Type = ChunkType.DataSimple },
            };
            var levels = new List<int>();
            var error = file.ProcessChunkChain(chunks, c =>
            {
                levels.Add(c.PathLevel);
                Assert.Same(file.Path, c.Path);
                Assert.Equal(12, c.VersionNum);
                return ChunkStatus.Next;
            });
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(new[] { 0, 1, 2, 1 }, levels);
            Assert.Equal(1, file.PathLevel);
            Assert.Equal(2, file.Path.Count);
            Assert.Null(file.Path[1]);

            file.ProcessChunkChain(null, c => ChunkStatus.Next);
            Assert.Equal(0, file.PathLevel);
            Assert.Null(file.Path[0]);
        }

        [Fact]
        public void ProcessChunkChainStopsOnDoneAndAbort()
        {
            var file = new FmpFile();
            var chunks = new List<Chunk> { new Chunk { Type = ChunkType.DataSimple }, new Chunk { Type = ChunkType.DataSimple } };
            int seen = 0;
            Assert.Equal(FmpError.Ok, file.ProcessChunkChain(chunks, c => { seen++; return ChunkStatus.Done; }));
            Assert.Equal(1, seen);
            Assert.Equal(FmpError.UserAborted, file.ProcessChunkChain(chunks, c => ChunkStatus.Abort));
        }

        [Fact]
        public void ProcessChunkPopAtLevelZeroIsIgnored()
        {
            var file = new FmpFile();
            var chunk = new Chunk { Type = ChunkType.PathPop };
            Assert.Equal(ChunkStatus.Next, file.ProcessChunk(chunk, c => ChunkStatus.Next));
            Assert.Equal(0, file.PathLevel);
            Assert.Equal(0, chunk.PathLevel);
            Assert.Empty(file.Path);
        }

        [Fact]
        public void ProcessChunkPushAfterPopReusesTheSlot()
        {
            var file = new FmpFile();
            ChunkHandler next = c => ChunkStatus.Next;
            file.ProcessChunk(new Chunk { Type = ChunkType.PathPush, Data = Slice(0x03) }, next);
            file.ProcessChunk(new Chunk { Type = ChunkType.PathPush, Data = Slice(0x05) }, next);
            file.ProcessChunk(new Chunk { Type = ChunkType.PathPop }, next);
            Assert.Equal(1, file.PathLevel);
            Assert.Null(file.Path[1]);
            file.ProcessChunk(new Chunk { Type = ChunkType.PathPush, Data = Slice(0x07) }, next);
            Assert.Equal(2, file.PathLevel);
            Assert.Equal(2, file.Path.Count);
            Assert.Equal(7L, FmpFile.PathValue(file.Path[1]));
        }

        [Fact]
        public void FirstLeafBlockSkipsBlockZeroAndReturnsTheOneBasedId()
        {
            var file = new FmpFile
            {
                Blocks = new[]
                {
                    new Block { Level = 0, PrevId = 0 },
                    new Block { Level = 1, PrevId = 0 },
                    new Block { Level = 0, PrevId = 5 },
                    new Block { Level = 0, PrevId = 0 },
                },
            };
            Assert.Equal(4, FmpFile.FirstLeafBlock(file));

            file.Blocks = new[] { new Block { Level = 0, PrevId = 0 }, null!, new Block { Level = 1, PrevId = 0 } };
            Assert.Equal(2, FmpFile.FirstLeafBlock(file));

            file.Blocks = new[] { new Block { Level = 0, PrevId = 0 } };
            Assert.Equal(2, FmpFile.FirstLeafBlock(file));
        }

        // Builds a leaf chain root + leaves, where leaves[i] is (prevId, nextId, payload); ids start at 2.
        private static FmpFile Chain(params (int Prev, int Next, byte[] Payload)[] leaves)
        {
            var blocks = new Block[leaves.Length + 1];
            blocks[0] = new Block { Level = 2 };
            for (int i = 0; i < leaves.Length; i++)
                blocks[i + 1] = new Block { Level = 0, PrevId = leaves[i].Prev, NextId = leaves[i].Next, Payload = leaves[i].Payload };
            return new FmpFile { VersionNum = 12, Blocks = blocks };
        }

        private static readonly byte[] Push3 = { 0x20, 0x03 };
        private static readonly byte[] Push5 = { 0x20, 0x05 };

        [Fact]
        public void ProcessBlocksFollowsNextIdsAndStampsThisId()
        {
            var file = Chain((0, 3, Push3), (2, 0, Push5));
            var seen = new List<string>();
            var error = file.ProcessBlocks(
                b => { seen.Add("B" + b.ThisId); return true; },
                c => { seen.Add("C" + c.PathLevel + "/" + FmpFile.PathValue(c.Data)); return ChunkStatus.Next; });
            Assert.Equal(FmpError.Ok, error);
            Assert.Equal(new[] { "B2", "C0/3", "B3", "C0/5" }, seen);
        }

        [Fact]
        public void ProcessBlocksStopsOnCycleNegativeAndOutOfRangeIds()
        {
            foreach (int next in new[] { 2, 3, -1, int.MinValue, 99 })
            {
                var file = Chain((0, 3, Push3), (2, next, Push5));
                int blocks = 0;
                Assert.Equal(FmpError.Ok, file.ProcessBlocks(b => { blocks++; return true; }, c => ChunkStatus.Next));
                Assert.Equal(2, blocks);
            }
        }

        [Fact]
        public void ProcessBlocksOneBlockFileReturnsBadSectorWithoutHandlers()
        {
            var file = Chain();
            var diag = new System.IO.StringWriter();
            file.Diagnostics = diag;
            int calls = 0;
            Assert.Equal(FmpError.BadSector, file.ProcessBlocks(b => { calls++; return true; }, c => { calls++; return ChunkStatus.Next; }));
            Assert.Equal(0, calls);
            Assert.Equal("", diag.ToString());
        }

        [Fact]
        public void ProcessBlocksReportsPartialResultsOnParseError()
        {
            var file = Chain((0, 3, new byte[] { 0x20, 0x03, 0x41 }), (2, 0, Push5));
            var diag = new System.IO.StringWriter { NewLine = "\n" };
            file.Diagnostics = diag;
            var seen = new List<string>();
            var error = file.ProcessBlocks(
                b => { seen.Add("B" + b.ThisId); return true; },
                c => { seen.Add("C" + FmpFile.PathValue(c.Data)); return ChunkStatus.Next; });
            Assert.Equal(FmpError.UnrecognizedCode, error);
            Assert.Equal(new[] { "B2", "C3" }, seen);
            Assert.Equal(" **** UNRECOGNIZED CODE 0x41 @ [2] *****\nERROR processing block, reporting partial results...\n", diag.ToString());
        }

        [Fact]
        public void ProcessBlocksSkipsChainsTheBlockHandlerRejectsAndStopsOnAbort()
        {
            var file = Chain((0, 3, Push3), (2, 0, Push5));
            var values = new List<long>();
            Assert.Equal(FmpError.Ok, file.ProcessBlocks(b => b.ThisId != 2, c => { values.Add(FmpFile.PathValue(c.Data)); return ChunkStatus.Next; }));
            Assert.Equal(new[] { 5L }, values);

            int calls = 0;
            Assert.Equal(FmpError.UserAborted, file.ProcessBlocks(null, c => { calls++; return ChunkStatus.Abort; }));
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
        public void OpenStreamLoadsEveryBlockAndKeepsTheCallersStream()
        {
            var image = Header(3 * 4096);
            Sector(image, 1, 2, 0, 2, new byte[0]);
            Sector(image, 2, 0, 0, 0, Push3);
            var stream = new System.IO.MemoryStream(image);
            var file = FmpFile.Open(stream, "x.fmp12");
            Assert.Equal("x.fmp12", file.FileName);
            Assert.Equal(3L * 4096, file.FileSize);
            Assert.Equal(2, file.Blocks.Length);
            Assert.Equal(2, file.Blocks[0].NextId);
            Assert.Equal(0, file.Blocks[1].Level);
            Assert.Equal(4076, file.Blocks[1].Payload.Length);
            Assert.True(stream.CanRead);
            Assert.Equal(FmpError.Ok, file.ProcessBlocks(null, c => ChunkStatus.Next));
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
}
