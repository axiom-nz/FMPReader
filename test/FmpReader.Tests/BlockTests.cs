using System;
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
            var error = BlockParser.ProcessBlockV7(block, writer);
            return (error, block, writer.ToString());
        }

        [Fact]
        public void CopyIntReadsOneTwoAndFourBytesBigEndian()
        {
            var buf = new byte[] { 0xAB, 0x12, 0x34, 0x56, 0x78 };
            Assert.Equal(0xABL, BlockParser.CopyInt(buf, 0, 1));
            Assert.Equal(0x1234L, BlockParser.CopyInt(buf, 1, 2));
            Assert.Equal(0x12345678L, BlockParser.CopyInt(buf, 1, 4));
            Assert.Equal(0L, BlockParser.CopyInt(buf, 0, 3));
        }

        [Fact]
        public void CopyIntFourBytesWithTopBitSetStaysPositiveAndWrapsOnIntCast()
        {
            var buf = new byte[] { 0xFF, 0xFF, 0xFF, 0xFE };
            long value = BlockParser.CopyInt(buf, 0, 4);
            Assert.Equal(0xFFFFFFFEL, value);
            Assert.Equal(-2, unchecked((int)value));
            Assert.Equal(0x8000L, BlockParser.CopyInt(new byte[] { 0x80, 0x00 }, 0, 2));
        }

        [Fact]
        public void CopyPathIntReadsOneAndTwoByteForms()
        {
            Assert.Equal(0x05L, BlockParser.CopyPathInt(new byte[] { 0x05 }, 0, 1));
            Assert.Equal(0x80L, BlockParser.CopyPathInt(new byte[] { 0x80, 0x00 }, 0, 2));
            Assert.Equal(0x182L, BlockParser.CopyPathInt(new byte[] { 0x81, 0x02 }, 0, 2));
            Assert.Equal(0x807FL, BlockParser.CopyPathInt(new byte[] { 0xFF, 0xFF }, 0, 2));
            Assert.Equal(0L, BlockParser.CopyPathInt(new byte[] { 1, 2, 3 }, 0, 3));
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
    }
}
