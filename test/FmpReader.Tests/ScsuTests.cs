using System;
using Xunit;

namespace FmpReader.Tests
{
    public class ScsuTests
    {
        private static (ScsuStatus Status, byte[] Output, int Left) Decode(byte[] input, int dstLen = 64)
        {
            var dst = new byte[dstLen];
            var status = Scsu.Decode(ByteSlice.Clamped(input, 0, input.Length, input.Length), dst, 0, dstLen, out int left);
            var written = new byte[dstLen - left];
            Array.Copy(dst, written, written.Length);
            return (status, written, left);
        }

        [Fact]
        public void AsciiPassesThrough()
        {
            var r = Decode(new byte[] { 0x48, 0x65, 0x6C, 0x6C, 0x6F });
            Assert.Equal(ScsuStatus.Ok, r.Status);
            Assert.Equal(new byte[] { 0x48, 0x65, 0x6C, 0x6C, 0x6F }, r.Output);
            Assert.Equal(64 - 5, r.Left);
        }

        [Fact]
        public void HighByteUsesDynamicWindowZeroAsLatin1()
        {
            var r = Decode(new byte[] { 0xE9 });
            Assert.Equal(ScsuStatus.Ok, r.Status);
            Assert.Equal(new byte[] { 0xC3, 0xA9 }, r.Output);
        }

        [Fact]
        public void SqnQuotesLowByteFromStaticWindow()
        {
            var r = Decode(new byte[] { 0x02, 0x41 });
            Assert.Equal(new byte[] { 0xC3, 0x81 }, r.Output);
        }

        [Fact]
        public void SqnQuotesHighByteFromDynamicWindow()
        {
            var r = Decode(new byte[] { 0x02, 0x85 });
            Assert.Equal(new byte[] { 0xC3, 0x85 }, r.Output);
        }

        [Fact]
        public void SquQuotesUtf16Unit()
        {
            var r = Decode(new byte[] { 0x0E, 0x4E, 0x2D });
            Assert.Equal(ScsuStatus.Ok, r.Status);
            Assert.Equal(new byte[] { 0xE4, 0xB8, 0xAD }, r.Output);
        }

        [Fact]
        public void SdnDefinesAndSelectsWindow()
        {
            var r = Decode(new byte[] { 0x19, 0x08, 0x90 });
            Assert.Equal(ScsuStatus.Ok, r.Status);
            Assert.Equal(new byte[] { 0xD0, 0x90 }, r.Output);
        }

        [Fact]
        public void ScnSelectsPredefinedWindow()
        {
            var r = Decode(new byte[] { 0x12, 0x90 });
            Assert.Equal(new byte[] { 0xD0, 0x90 }, r.Output);
        }

        [Fact]
        public void ScuEntersUnicodeModeAndUc0Leaves()
        {
            var r = Decode(new byte[] { 0x0F, 0x4E, 0x2D, 0xE0, 0xE9 });
            Assert.Equal(ScsuStatus.Ok, r.Status);
            Assert.Equal(new byte[] { 0xE4, 0xB8, 0xAD, 0xC3, 0xA9 }, r.Output);
        }

        [Fact]
        public void SurrogatePairInUnicodeModeBecomesFourBytes()
        {
            var r = Decode(new byte[] { 0x0F, 0xD8, 0x3D, 0xDE, 0x00 });
            Assert.Equal(ScsuStatus.Ok, r.Status);
            Assert.Equal(new byte[] { 0xF0, 0x9F, 0x98, 0x80 }, r.Output);
        }

        [Fact]
        public void TabBecomesSpaceB3()
        {
            var r = Decode(new byte[] { 0x41, 0x09, 0x42 });
            Assert.Equal(new byte[] { 0x41, 0x20, 0x42 }, r.Output);
        }

        [Fact]
        public void CrAndLfEachBecomeLfB3()
        {
            Assert.Equal(new byte[] { 0x0A }, Decode(new byte[] { 0x0D }).Output);
            Assert.Equal(new byte[] { 0x0A }, Decode(new byte[] { 0x0A }).Output);
        }

        [Fact]
        public void RawCrLfBecomesTwoLineFeedsB3()
        {
            var r = Decode(new byte[] { 0x41, 0x0D, 0x0A, 0x42 });
            Assert.Equal(new byte[] { 0x41, 0x0A, 0x0A, 0x42 }, r.Output);
        }

        [Fact]
        public void QuotedCrSwallowsFollowingLfB3()
        {
            var r = Decode(new byte[] { 0x01, 0x0D, 0x0A, 0x42 });
            Assert.Equal(new byte[] { 0x0D, 0x42 }, r.Output);
        }

        [Fact]
        public void WindowWithOffsetZeroProducesCrThatSwallowsFollowingLfB3()
        {
            var r = Decode(new byte[] { 0x18, 0xA8, 0x8D, 0x0A, 0x42 });
            Assert.Equal(ScsuStatus.Ok, r.Status);
            Assert.Equal(new byte[] { 0x0D, 0x42 }, r.Output);
        }

        [Fact]
        public void VerticalTabIsSdxNotLineFeedB3()
        {
            var r = Decode(new byte[] { 0x0B, 0x00, 0x00, 0x41 });
            Assert.Equal(ScsuStatus.Ok, r.Status);
            Assert.Equal(new byte[] { 0x41 }, r.Output);
        }

        [Fact]
        public void NulAndFormFeedBecomeReplacementCharacterB4()
        {
            var r = Decode(new byte[] { 0x00, 0x0C });
            Assert.Equal(new byte[] { 0xEF, 0xBF, 0xBD, 0xEF, 0xBF, 0xBD }, r.Output);
        }

        [Fact]
        public void DelPassesThroughB4()
        {
            var r = Decode(new byte[] { 0x7F });
            Assert.Equal(new byte[] { 0x7F }, r.Output);
        }

        [Fact]
        public void InputEndingMidSequenceIsInvalid()
        {
            var r = Decode(new byte[] { 0x41, 0x0E, 0x4E });
            Assert.Equal(ScsuStatus.Invalid, r.Status);
            Assert.Equal(new byte[] { 0x41 }, r.Output);
            Assert.Equal(63, r.Left);
        }

        [Fact]
        public void TruncatedSdxIsInvalid()
        {
            var r = Decode(new byte[] { 0x0B, 0x41 });
            Assert.Equal(ScsuStatus.Invalid, r.Status);
            Assert.Empty(r.Output);
        }

        [Fact]
        public void MultibyteCharacterThatDoesNotFitIsOutputFull()
        {
            var r = Decode(new byte[] { 0x41, 0xE9 }, 2);
            Assert.Equal(ScsuStatus.OutputFull, r.Status);
            Assert.Equal(new byte[] { 0x41 }, r.Output);
            Assert.Equal(1, r.Left);
        }

        [Fact]
        public void ExactlyFullOutputStopsWithOk()
        {
            var r = Decode(new byte[] { 0x41, 0x42, 0x43 }, 2);
            Assert.Equal(ScsuStatus.Ok, r.Status);
            Assert.Equal(new byte[] { 0x41, 0x42 }, r.Output);
            Assert.Equal(0, r.Left);
        }

        [Fact]
        public void WritesOnlyInsideTheDestinationRegion()
        {
            var input = new byte[] { 0x41, 0x42 };
            var dst = new byte[] { 0xEE, 0xEE, 0xEE, 0xEE, 0xEE, 0xEE };
            var status = Scsu.Decode(ByteSlice.Clamped(input, 0, 2, 2), dst, 2, 3, out int left);
            Assert.Equal(ScsuStatus.Ok, status);
            Assert.Equal(1, left);
            Assert.Equal(new byte[] { 0xEE, 0xEE, 0x41, 0x42, 0xEE, 0xEE }, dst);
        }

        // The 0x00 row pins BUG(port) B9: a reserved window byte yields 0xAC00.
        [Theory]
        [InlineData(0x00, 0xAC00)]
        [InlineData(0x01, 0x0080)]
        [InlineData(0x08, 0x0400)]
        [InlineData(0x67, 0x3380)]
        [InlineData(0x68, 0xE000)]
        [InlineData(0xA7, 0xFF80)]
        [InlineData(0xA8, 0x0000)]
        [InlineData(0xF8, 0x0000)]
        [InlineData(0xF9, 0x00C0)]
        [InlineData(0xFA, 0x0250)]
        [InlineData(0xFB, 0x0370)]
        [InlineData(0xFC, 0x0530)]
        [InlineData(0xFD, 0x3040)]
        [InlineData(0xFE, 0x30A0)]
        [InlineData(0xFF, 0xFF60)]
        public void OffsetTableMatchesReference(int x, int expected)
        {
            Assert.Equal((ushort)expected, Scsu.OffsetTable((byte)x));
        }

        [Theory]
        [InlineData(0x00, 0x00, 0x10000u)]
        [InlineData(0x00, 0x01, 0x10080u)]
        [InlineData(0xE0, 0x01, 0x10080u)]
        [InlineData(0x1F, 0xFF, 0x10FF80u)]
        public void ExtendedOffsetMatchesReference(int hbyte, int lbyte, uint expected)
        {
            Assert.Equal(expected, Scsu.ExtendedOffset((byte)hbyte, (byte)lbyte));
        }
    }
}
