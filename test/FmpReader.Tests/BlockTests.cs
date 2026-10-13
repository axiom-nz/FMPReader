using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace FmpReader.Tests
{
    public class BlockTests
    {
        private static (FmpError Error, Block Block, string Diagnostics) Parse(params byte[] payload)
        {
            var block = new Block { Payload = payload };
            var writer = new StringWriter();
            var error = new BlockDecoder().Decode(block, writer);
            return (error, block, writer.ToString());
        }

        [Fact]
        public void ReadBigEndianReadsOneTwoAndFourBytes()
        {
            var buf = new byte[] { 0xAB, 0x12, 0x34, 0x56, 0x78 };
            Assert.Equal(0xABL, BlockDecoder.ReadBigEndian(buf, 0, 1));
            Assert.Equal(0x1234L, BlockDecoder.ReadBigEndian(buf, 1, 2));
            Assert.Equal(0x12345678L, BlockDecoder.ReadBigEndian(buf, 1, 4));
            Assert.Equal(0L, BlockDecoder.ReadBigEndian(buf, 0, 3));
        }

        [Fact]
        public void ReadBigEndianFourBytesWithTopBitSetStaysPositiveAndWrapsOnIntCast()
        {
            var buf = new byte[] { 0xFF, 0xFF, 0xFF, 0xFE };
            long value = BlockDecoder.ReadBigEndian(buf, 0, 4);
            Assert.Equal(0xFFFFFFFEL, value);
            Assert.Equal(-2, unchecked((int)value));
            Assert.Equal(0x8000L, BlockDecoder.ReadBigEndian(new byte[] { 0x80, 0x00 }, 0, 2));
        }

        [Fact]
        public void ReadPathIntReadsOneAndTwoByteForms()
        {
            Assert.Equal(0x05L, BlockDecoder.ReadPathInt(new byte[] { 0x05 }, 0, 1));
            Assert.Equal(0x80L, BlockDecoder.ReadPathInt(new byte[] { 0x80, 0x00 }, 0, 2));
            Assert.Equal(0x182L, BlockDecoder.ReadPathInt(new byte[] { 0x81, 0x02 }, 0, 2));
            Assert.Equal(0x807FL, BlockDecoder.ReadPathInt(new byte[] { 0xFF, 0xFF }, 0, 2));
            Assert.Equal(0L, BlockDecoder.ReadPathInt(new byte[] { 1, 2, 3 }, 0, 3));
        }

        [Fact]
        public void PushFieldRefPopAndTerminator()
        {
            var r = Parse(0x20, 0x03, 0x01, 0x07, 0xAA, 0x40, 0x00, 0x00);
            Assert.Equal(FmpError.Ok, r.Error);
            var chunks = r.Block.Chunks!;
            Assert.Equal(3, chunks.Count);

            Assert.Equal(ChunkType.PathPush, chunks[0].Type);
            Assert.Equal(0x20, chunks[0].Code);
            Assert.Equal(new byte[] { 0x03 }, chunks[0].Data.ToArray());

            Assert.Equal(ChunkType.FieldRefSimple, chunks[1].Type);
            Assert.Equal(0x01, chunks[1].Code);
            Assert.Equal(7, chunks[1].RefSimple);
            Assert.Equal(new byte[] { 0xAA }, chunks[1].Data.ToArray());

            Assert.Equal(ChunkType.PathPop, chunks[2].Type);
            Assert.Equal(0x40, chunks[2].Code);
            Assert.Equal("", r.Diagnostics);
        }

        [Fact]
        public void ZeroCodeFollowedByDataIsOneByteDataSimple()
        {
            var r = Parse(0x00, 0x41, 0x00, 0x00);
            Assert.Equal(FmpError.Ok, r.Error);
            var chunk = Assert.Single(r.Block.Chunks!);
            Assert.Equal(ChunkType.DataSimple, chunk.Type);
            Assert.Equal(new byte[] { 0x41 }, chunk.Data.ToArray());
        }

        [Fact]
        public void ZeroCodeInLastPositionEndsParse()
        {
            var r = Parse(0x40, 0x00);
            Assert.Equal(FmpError.Ok, r.Error);
            Assert.Single(r.Block.Chunks!);
        }

        [Fact]
        public void FieldRefSimpleCodeFiveHasEightValueBytes()
        {
            var r = Parse(0x05, 0x10, 1, 2, 3, 4, 5, 6, 7, 8);
            Assert.Equal(FmpError.Ok, r.Error);
            var chunk = Assert.Single(r.Block.Chunks!);
            Assert.Equal(ChunkType.FieldRefSimple, chunk.Type);
            Assert.Equal(0x10, chunk.RefSimple);
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, chunk.Data.ToArray());
        }

        [Fact]
        public void PushWithFePrefixHasEightValueBytes()
        {
            var r = Parse(0x20, 0xFE, 1, 2, 3, 4, 5, 6, 7, 8, 0x00, 0x00);
            Assert.Equal(FmpError.Ok, r.Error);
            var chunk = Assert.Single(r.Block.Chunks!);
            Assert.Equal(ChunkType.PathPush, chunk.Type);
            Assert.Equal(2, chunk.Data.Offset);
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, chunk.Data.ToArray());
        }

        [Fact]
        public void TopTwoBitsProduceDelayedPop()
        {
            var r = Parse(0xE0, 0x05, 0x00, 0x00);
            Assert.Equal(FmpError.Ok, r.Error);
            var chunks = r.Block.Chunks!;
            Assert.Equal(2, chunks.Count);
            Assert.Equal(ChunkType.PathPush, chunks[0].Type);
            Assert.Equal(0x20, chunks[0].Code);
            Assert.Equal(new byte[] { 0x05 }, chunks[0].Data.ToArray());
            Assert.Equal(ChunkType.PathPop, chunks[1].Type);
            Assert.Equal(0x40, chunks[1].Code);
        }

        [Fact]
        public void DelayedPopAfterKeyValue()
        {
            var r = Parse(0xC3, 0x01, 0x0A, 0x0B, 0x0C, 0x0D);
            Assert.Equal(FmpError.Ok, r.Error);
            var chunks = r.Block.Chunks!;
            Assert.Equal(2, chunks.Count);
            Assert.Equal(ChunkType.FieldRefSimple, chunks[0].Type);
            Assert.Equal(0x03, chunks[0].Code);
            Assert.Equal(new byte[] { 0x0A, 0x0B, 0x0C, 0x0D }, chunks[0].Data.ToArray());
            Assert.Equal(ChunkType.PathPop, chunks[1].Type);
        }

        [Fact]
        public void NoOpCodesProduceNoChunks()
        {
            var r = Parse(0x80, 0x88, 0x40);
            Assert.Equal(FmpError.Ok, r.Error);
            var chunk = Assert.Single(r.Block.Chunks!);
            Assert.Equal(ChunkType.PathPop, chunk.Type);
        }

        [Fact]
        public void TrailingBytesOfOneAThroughOneDAreSkippedNotSliced()
        {
            var r = Parse(0x1A, 0x02, 0x0A, 0x0B, 0x0C, 0x0D, 0x40);
            Assert.Equal(FmpError.Ok, r.Error);
            var chunks = r.Block.Chunks!;
            Assert.Equal(2, chunks.Count);
            Assert.Equal(new byte[] { 0x0A, 0x0B }, chunks[0].Data.ToArray());
            Assert.Equal(ChunkType.PathPop, chunks[1].Type);
        }

        [Fact]
        public void ZeroEFfIsSixByteDataSimple()
        {
            var r = Parse(0x0E, 0xFF, 1, 2, 3, 4, 5);
            Assert.Equal(FmpError.Ok, r.Error);
            var chunk = Assert.Single(r.Block.Chunks!);
            Assert.Equal(ChunkType.DataSimple, chunk.Type);
            Assert.Equal(new byte[] { 0xFF, 1, 2, 3, 4, 5 }, chunk.Data.ToArray());
        }

        [Fact]
        public void UnrecognizedCodeStopsWithDiagnostic()
        {
            var r = Parse(0x40, 0x21, 0x40);
            Assert.Equal(FmpError.UnrecognizedCode, r.Error);
            Assert.Single(r.Block.Chunks!);
            Assert.Equal(" **** UNRECOGNIZED CODE 0x21 @ [1] *****" + Environment.NewLine, r.Diagnostics);
        }

        [Fact]
        public void UnrecognizedMaskedCodeReportsMaskedValue()
        {
            var r = Parse(0xE1);
            Assert.Equal(FmpError.UnrecognizedCode, r.Error);
            Assert.Empty(r.Block.Chunks!);
            Assert.Equal(" **** UNRECOGNIZED CODE 0x21 @ [0] *****" + Environment.NewLine, r.Diagnostics);
        }

        [Fact]
        public void DeclaredLengthOverrunReportsErrorWithClampedSlice()
        {
            var r = Parse(0x06, 0x01, 0x05, 0xAA, 0xBB);
            Assert.Equal(FmpError.DataExceedsSectorSize, r.Error);
            var chunk = Assert.Single(r.Block.Chunks!);
            Assert.Equal(ChunkType.FieldRefSimple, chunk.Type);
            Assert.Equal(1, chunk.RefSimple);
            Assert.Equal(new byte[] { 0xAA, 0xBB }, chunk.Data.ToArray());
        }

        [Fact]
        public void FieldRefWithNoKeyByteReportsError()
        {
            var r = Parse(0x01);
            Assert.Equal(FmpError.DataExceedsSectorSize, r.Error);
            Assert.Empty(r.Block.Chunks!);
        }

        [Fact]
        public void PeekRuleAtLastByteFallsThroughToLengthChecks()
        {
            Assert.Equal(FmpError.DataExceedsSectorSize, Parse(0x0E).Error);
            Assert.Equal(FmpError.DataExceedsSectorSize, Parse(0x1B).Error);
        }

        [Fact]
        public void EmptyPayloadYieldsEmptyNonNullChunks()
        {
            var r = Parse();
            Assert.Equal(FmpError.Ok, r.Error);
            Assert.NotNull(r.Block.Chunks);
            Assert.Empty(r.Block.Chunks!);
        }

        [Fact]
        public void OneDecoderKeepsEachBlocksChunksDistinct()
        {
            var decoder = new BlockDecoder();
            var first = new Block { Payload = new byte[] { 0x20, 0x03, 0x01, 0x07, 0xAA, 0x40 } };
            var second = new Block { Payload = new byte[] { 0x28, 0x01, 0x02 } };
            var failed = new Block { Payload = new byte[] { 0x21 } };
            Assert.Equal(FmpError.Ok, decoder.Decode(first, TextWriter.Null));
            Assert.Equal(FmpError.Ok, decoder.Decode(second, TextWriter.Null));
            Assert.Equal(FmpError.UnrecognizedCode, decoder.Decode(failed, TextWriter.Null));

            Assert.Equal(3, first.Chunks!.Count);
            Assert.Equal(new byte[] { 0x20, 0x01, 0x40 }, new[] { first.Chunks[0].Code, first.Chunks[1].Code, first.Chunks[2].Code });
            Assert.Same(first.Payload, first.Chunks[1].Data.Array);
            var only = Assert.Single(second.Chunks!);
            Assert.Equal(0x28, only.Code);
            Assert.Same(second.Payload, only.Data.Array);
            Assert.Empty(failed.Chunks!);
            Assert.NotSame(first.Chunks, second.Chunks);
        }

        [Fact]
        public void DefaultChunkIsAnEmptyPushWithAOneByteKey()
        {
            var chunk = default(Chunk);
            Assert.Equal(ChunkType.PathPush, chunk.Type);
            Assert.Equal(0, chunk.Code);
            Assert.Null(chunk.Data.Array);
            Assert.Equal(0, chunk.Data.Length);
            Assert.Null(chunk.RefLong.Array);
            Assert.Equal(0, chunk.RefLong.Length);
            Assert.Equal(0, chunk.RefSimple);
            Assert.Equal(0, chunk.SegmentIndex);
            Assert.Equal(1, chunk.KeyLength);
        }

        [Fact]
        public void ChunkContextReadsTheLivePathBelowItsLevel()
        {
            var path = new List<ByteSlice?> { new ByteSlice(new byte[] { 0x03 }, 0, 1), new ByteSlice(new byte[] { 0x07 }, 0, 1) };
            var context = new ChunkContext(default, path, 1, 12);
            Assert.Equal(3L, context.PathValue(0));
            Assert.Equal(0L, context.PathValue(1));
            Assert.Equal(0, context.PathLength(1));
            Assert.Equal(0L, context.PathValue(-1));

            path[0] = new ByteSlice(new byte[] { 0x81, 0x02 }, 0, 2);
            Assert.Equal(0x80L + 0x0102, context.PathValue(0));
            Assert.Equal(2, context.PathLength(0));
            Assert.True(context.PathIs(0, 0x182));

            path[0] = null;
            Assert.Equal(0L, context.PathValue(0));
            Assert.Equal(0, context.PathLength(0));
            Assert.Equal(12, context.VersionNum);

            var empty = default(ChunkContext);
            Assert.Equal(0, empty.PathLevel);
            Assert.Equal(0L, empty.PathValue(0));
            Assert.Equal(0, empty.PathLength(0));
        }

        [Fact]
        public void NewBlockFromSectorReadsTheHeaderAndCopiesThePayload()
        {
            var file = new FmpFile { SectorSize = 32, SectorHeadLen = 20, PrevSectorOffset = 4, NextSectorOffset = 8 };
            var sector = new byte[32];
            sector[0] = 1;
            sector[4] = 0x01; sector[5] = 0x02; sector[6] = 0x03; sector[7] = 0x04;
            sector[8] = 0xFF; sector[9] = 0xFF; sector[10] = 0xFF; sector[11] = 0xFE;
            sector[12] = 0x01; sector[13] = 0x02;
            for (int i = 20; i < 32; i++)
                sector[i] = (byte)i;
            var block = BlockDecoder.NewBlockFromSector(file, sector);
            Assert.Equal(1, block.Deleted);
            Assert.Equal(0x0102, block.Level);
            Assert.Equal(0x01020304, block.PrevId);
            Assert.Equal(-2, block.NextId);
            Assert.Null(block.Chunks);
            Assert.Equal(new byte[] { 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31 }, block.Payload);
            sector[20] = 0;
            Assert.Equal(20, block.Payload[0]);
        }
        // One row per ladder arm. The arm's bytes are followed by a 0x08 trailer chunk and the terminator,
        // so a wrong consumed length shows up as a wrong second chunk. Hex strings are big-endian bytes.
        [Theory]
        [InlineData("00 41", (int)ChunkType.DataSimple, 0x00, "41", "", 0, 0)]
        [InlineData("03 07 01 02 03 04", (int)ChunkType.FieldRefSimple, 0x03, "01 02 03 04", "", 7, 0)]
        [InlineData("01 07 A1", (int)ChunkType.FieldRefSimple, 0x01, "A1", "", 7, 0)]
        [InlineData("06 09 02 AA BB", (int)ChunkType.FieldRefSimple, 0x06, "AA BB", "", 9, 0)]
        [InlineData("07 05 00 03 A1 A2 A3", (int)ChunkType.DataSegment, 0x07, "A1 A2 A3", "", 0, 5)]
        [InlineData("08 AA BB", (int)ChunkType.DataSimple, 0x08, "AA BB", "", 0, 0)]
        [InlineData("0E FF 01 02 03 04 05", (int)ChunkType.DataSimple, 0x0E, "FF 01 02 03 04 05", "", 0, 0)]
        [InlineData("09 81 02 A1", (int)ChunkType.FieldRefSimple, 0x09, "A1", "", 0x182, 0)]
        [InlineData("0B 81 02 A1 A2 A3 A4", (int)ChunkType.FieldRefSimple, 0x0B, "A1 A2 A3 A4", "", 0x182, 0)]
        [InlineData("0E 81 02 03 A1 A2 A3", (int)ChunkType.FieldRefSimple, 0x0E, "A1 A2 A3", "", 0x182, 0)]
        [InlineData("0F 81 02 00 02 A1 A2", (int)ChunkType.DataSegment, 0x0F, "A1 A2", "", 0, 0x182)]
        [InlineData("10 A1 A2 A3", (int)ChunkType.DataSimple, 0x10, "A1 A2 A3", "", 0, 0)]
        [InlineData("11 A1 A2 A3 A4", (int)ChunkType.DataSimple, 0x11, "A1 A2 A3 A4", "", 0, 0)]
        [InlineData("13 01 02 03 04 05 06 07", (int)ChunkType.DataSimple, 0x13, "01 02 03 04 05 06 07", "", 0, 0)]
        [InlineData("16 F1 F2 F3 02 A1 A2", (int)ChunkType.FieldRefLong, 0x16, "A1 A2", "F1 F2 F3", 0, 0)]
        [InlineData("17 F1 F2 F3 00 02 A1 A2", (int)ChunkType.FieldRefLong, 0x17, "A1 A2", "F1 F2 F3", 0, 0)]
        [InlineData("18 02 A1 A2", (int)ChunkType.DataSimple, 0x18, "A1 A2", "", 0, 0)]
        [InlineData("1B 00 07 A1 A2 A3 A4", (int)ChunkType.FieldRefSimple, 0x1B, "A1 A2 A3 A4", "", 7, 0)]
        [InlineData("19 02 A1 A2 EE", (int)ChunkType.DataSimple, 0x19, "A1 A2", "", 0, 0)]
        [InlineData("1B 02 A1 A2 EE EE EE EE", (int)ChunkType.DataSimple, 0x1B, "A1 A2", "", 0, 0)]
        [InlineData("1D 01 A1 EE EE EE EE EE EE EE EE", (int)ChunkType.DataSimple, 0x1D, "A1", "", 0, 0)]
        [InlineData("1E 02 F1 F2 01 A1", (int)ChunkType.FieldRefLong, 0x1E, "A1", "F1 F2", 0, 0)]
        [InlineData("1F 02 F1 F2 00 01 A1", (int)ChunkType.FieldRefLong, 0x1F, "A1", "F1 F2", 0, 0)]
        [InlineData("20 05", (int)ChunkType.PathPush, 0x20, "05", "", 0, 0)]
        [InlineData("20 FE 01 02 03 04 05 06 07 08", (int)ChunkType.PathPush, 0x20, "01 02 03 04 05 06 07 08", "", 0, 0)]
        [InlineData("23 02 A1 A2", (int)ChunkType.DataSimple, 0x23, "A1 A2", "", 0, 0)]
        [InlineData("28 01 02", (int)ChunkType.PathPush, 0x28, "01 02", "", 0, 0)]
        [InlineData("30 01 02 03", (int)ChunkType.PathPush, 0x30, "01 02 03", "", 0, 0)]
        [InlineData("38 02 01 02", (int)ChunkType.PathPush, 0x38, "01 02", "", 0, 0)]
        [InlineData("3D", (int)ChunkType.PathPop, 0x3D, "", "", 0, 0)]
        [InlineData("40", (int)ChunkType.PathPop, 0x40, "", "", 0, 0)]
        public void EveryLadderArmSetsItsFields(string armHex, int type, int code, string dataHex, string refLongHex, int refSimple, int segmentIndex)
        {
            var payload = new List<byte>(Hex(armHex)) { 0x08, 0xCA, 0xFE, 0x00, 0x00 };
            var r = Parse(payload.ToArray());
            Assert.Equal(FmpError.Ok, r.Error);
            Assert.Equal("", r.Diagnostics);
            var chunks = r.Block.Chunks!;
            Assert.Equal(2, chunks.Count);
            var chunk = chunks[0];
            Assert.Equal((ChunkType)type, chunk.Type);
            Assert.Equal(code, chunk.Code);
            Assert.Equal(Hex(dataHex), chunk.Data.ToArray());
            Assert.Equal(Hex(refLongHex), chunk.RefLong.ToArray());
            Assert.Equal(refSimple, chunk.RefSimple);
            Assert.Equal(segmentIndex, chunk.SegmentIndex);
            Assert.Equal(ChunkType.DataSimple, chunks[1].Type);
            Assert.Equal(0x08, chunks[1].Code);
            Assert.Equal(new byte[] { 0xCA, 0xFE }, chunks[1].Data.ToArray());
        }

        // One row per arm with a bounds check, cut one byte short of the check: the decoder stops with no chunk.
        [Theory]
        [InlineData("01")]
        [InlineData("06 09")]
        [InlineData("07 05 00")]
        [InlineData("0B 81")]
        [InlineData("0E 81 02")]
        [InlineData("0F 81 02 00")]
        [InlineData("16 F1 F2 F3")]
        [InlineData("17 F1 F2 F3 00")]
        [InlineData("18")]
        [InlineData("1B 00")]
        [InlineData("19")]
        [InlineData("1E 02 F1 F2")]
        [InlineData("1F 02 F1 F2 00")]
        [InlineData("20")]
        [InlineData("23")]
        [InlineData("38")]
        public void ArmCutShortOfItsBoundsCheckStopsWithNoChunk(string armHex)
        {
            var r = Parse(Hex(armHex));
            Assert.Equal(FmpError.DataExceedsSectorSize, r.Error);
            Assert.Empty(r.Block.Chunks!);
            Assert.Equal("", r.Diagnostics);
        }

        private static byte[] Hex(string hex) => Array.ConvertAll(
            hex.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries), b => Convert.ToByte(b, 16));
    }
}
