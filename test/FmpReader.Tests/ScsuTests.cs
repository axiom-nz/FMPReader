using System;
using Xunit;

namespace FmpReader.Tests
{
    public class ScsuTests
    {
        // Decodes in compat mode, which every phase 1 vector pins.
        private static (ScsuStatus Status, byte[] Output, int Written) Decode(byte[] input, int dstLen = 64, bool fmptoolsCompatible = true)
        {
            var dst = new byte[dstLen];
            var result = Scsu.Decode(ByteSlice.Clamped(input, 0, input.Length, input.Length), dst, 0, dstLen, fmptoolsCompatible);
            var written = new byte[result.BytesWritten];
            Array.Copy(dst, written, written.Length);
            return (result.Status, written, result.BytesWritten);
        }

        private static (ScsuStatus Status, byte[] Output, int Written) Faithful(byte[] input, int dstLen = 64) => Decode(input, dstLen, false);

        [Fact]
        public void AsciiPassesThrough()
        {
            var r = Decode(new byte[] { 0x48, 0x65, 0x6C, 0x6C, 0x6F });
            Assert.Equal(ScsuStatus.Ok, r.Status);
            Assert.Equal(new byte[] { 0x48, 0x65, 0x6C, 0x6C, 0x6F }, r.Output);
            Assert.Equal(5, r.Written);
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
            Assert.Equal(1, r.Written);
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
            Assert.Equal(1, r.Written);
        }

        [Fact]
        public void ExactlyFullOutputStopsWithOk()
        {
            var r = Decode(new byte[] { 0x41, 0x42, 0x43 }, 2);
            Assert.Equal(ScsuStatus.Ok, r.Status);
            Assert.Equal(new byte[] { 0x41, 0x42 }, r.Output);
            Assert.Equal(2, r.Written);
        }

        [Fact]
        public void WritesOnlyInsideTheDestinationRegion()
        {
            var input = new byte[] { 0x41, 0x42 };
            var dst = new byte[] { 0xEE, 0xEE, 0xEE, 0xEE, 0xEE, 0xEE };
            var result = Scsu.Decode(ByteSlice.Clamped(input, 0, 2, 2), dst, 2, 3, true);
            Assert.Equal(ScsuStatus.Ok, result.Status);
            Assert.Equal(2, result.BytesWritten);
            Assert.Equal(new byte[] { 0xEE, 0xEE, 0x41, 0x42, 0xEE, 0xEE }, dst);
        }

        [Fact]
        public void TabCrAndLfDecodeAsThemselvesInFaithfulModeB3()
        {
            Assert.Equal(new byte[] { 0x41, 0x09, 0x42 }, Faithful(new byte[] { 0x41, 0x09, 0x42 }).Output);
            Assert.Equal(new byte[] { 0x0D }, Faithful(new byte[] { 0x0D }).Output);
            Assert.Equal(new byte[] { 0x0A }, Faithful(new byte[] { 0x0A }).Output);
        }

        [Fact]
        public void RawCrLfStaysCrLfInFaithfulModeB3()
        {
            var r = Faithful(new byte[] { 0x41, 0x0D, 0x0A, 0x42 });
            Assert.Equal(new byte[] { 0x41, 0x0D, 0x0A, 0x42 }, r.Output);
        }

        [Fact]
        public void QuotedCrKeepsTheFollowingLfInFaithfulModeB3()
        {
            var r = Faithful(new byte[] { 0x01, 0x0D, 0x0A, 0x42 });
            Assert.Equal(new byte[] { 0x0D, 0x0A, 0x42 }, r.Output);
        }

        [Fact]
        public void WindowWithOffsetZeroCrKeepsTheFollowingLfInFaithfulModeB3()
        {
            var r = Faithful(new byte[] { 0x18, 0xA8, 0x8D, 0x0A, 0x42 });
            Assert.Equal(ScsuStatus.Ok, r.Status);
            Assert.Equal(new byte[] { 0x0D, 0x0A, 0x42 }, r.Output);
        }

        [Fact]
        public void VerticalTabIsSdxInFaithfulModeB3()
        {
            var r = Faithful(new byte[] { 0x0B, 0x00, 0x00, 0x41 });
            Assert.Equal(ScsuStatus.Ok, r.Status);
            Assert.Equal(new byte[] { 0x41 }, r.Output);
        }

        [Fact]
        public void SdxWindowDecodesTheSameInBothModesB3()
        {
            // SDX 0x00 0x01 defines window 0 at 0x10080, so 0x81 is U+10081.
            var input = new byte[] { 0x0B, 0x00, 0x01, 0x81 };
            Assert.Equal(new byte[] { 0xF0, 0x90, 0x82, 0x81 }, Decode(input).Output);
            Assert.Equal(new byte[] { 0xF0, 0x90, 0x82, 0x81 }, Faithful(input).Output);
        }

        [Fact]
        public void QuotedVerticalTabDecodesAsItselfInBothModesB3()
        {
            Assert.Equal(new byte[] { 0x0B }, Faithful(new byte[] { 0x01, 0x0B }).Output);
            Assert.Equal(new byte[] { 0x0B }, Faithful(new byte[] { 0x0F, 0x00, 0x0B }).Output);
            Assert.Equal(new byte[] { 0x0B }, Decode(new byte[] { 0x01, 0x0B }).Output);
        }

        [Fact]
        public void NulAndFormFeedDecodeAsThemselvesInFaithfulModeB4()
        {
            var r = Faithful(new byte[] { 0x41, 0x00, 0x0C, 0x42 });
            Assert.Equal(new byte[] { 0x41, 0x00, 0x0C, 0x42 }, r.Output);
            Assert.Equal(4, r.Written);
        }

        [Fact]
        public void QuotedNulIsDroppedInCompatModeAndKeptInFaithfulModeB4()
        {
            Assert.Equal(new byte[] { 0x41, 0x42 }, Decode(new byte[] { 0x41, 0x01, 0x00, 0x42 }).Output);
            Assert.Equal(new byte[] { 0x41, 0x00, 0x42 }, Faithful(new byte[] { 0x41, 0x01, 0x00, 0x42 }).Output);
            Assert.Equal(new byte[] { 0x00 }, Faithful(new byte[] { 0x0F, 0x00, 0x00 }).Output);
        }

        [Fact]
        public void DelPassesThroughInFaithfulModeB4()
        {
            Assert.Equal(new byte[] { 0x7F }, Faithful(new byte[] { 0x7F }).Output);
        }

        [Fact]
        public void LoneLowSurrogateIsFabricatedInCompatModeAndReplacedInFaithfulMode()
        {
            var input = new byte[] { 0x0E, 0xDC, 0x00, 0x41 };
            Assert.Equal(new byte[] { 0xF0, 0x90, 0x80, 0x80, 0x41 }, Decode(input).Output);
            Assert.Equal(new byte[] { 0xEF, 0xBF, 0xBD, 0x41 }, Faithful(input).Output);
        }

        [Fact]
        public void HighSurrogateWithoutALowOneIsDroppedInCompatModeAndReplacedInFaithfulMode()
        {
            var input = new byte[] { 0x0E, 0xD8, 0x00, 0x41 };
            Assert.Equal(new byte[] { 0x41 }, Decode(input).Output);
            Assert.Equal(new byte[] { 0xEF, 0xBF, 0xBD, 0x41 }, Faithful(input).Output);
        }

        [Fact]
        public void HighSurrogateAtTheEndIsDroppedInCompatModeAndReplacedInFaithfulMode()
        {
            var input = new byte[] { 0x0E, 0xD8, 0x00 };
            Assert.Empty(Decode(input).Output);
            var r = Faithful(input);
            Assert.Equal(ScsuStatus.Ok, r.Status);
            Assert.Equal(new byte[] { 0xEF, 0xBF, 0xBD }, r.Output);
        }

        [Fact]
        public void HighSurrogateFollowedByAPairIsReplacedOnlyInFaithfulMode()
        {
            var input = new byte[] { 0x0E, 0xD8, 0x00, 0x0E, 0xD8, 0x3D, 0x0E, 0xDE, 0x00 };
            Assert.Equal(new byte[] { 0xF0, 0x9F, 0x98, 0x80 }, Decode(input).Output);
            Assert.Equal(new byte[] { 0xEF, 0xBF, 0xBD, 0xF0, 0x9F, 0x98, 0x80 }, Faithful(input).Output);
        }

        [Fact]
        public void SurrogatePairThroughSquIsOneCharacterInBothModes()
        {
            var input = new byte[] { 0x0E, 0xD8, 0x3D, 0x0E, 0xDE, 0x00 };
            Assert.Equal(new byte[] { 0xF0, 0x9F, 0x98, 0x80 }, Decode(input).Output);
            Assert.Equal(new byte[] { 0xF0, 0x9F, 0x98, 0x80 }, Faithful(input).Output);
            Assert.Equal(new byte[] { 0xF0, 0x9F, 0x98, 0x80 }, Faithful(new byte[] { 0x0F, 0xD8, 0x3D, 0xDE, 0x00 }).Output);
        }

        [Fact]
        public void PendingHighSurrogateReplacementThatDoesNotFitIsOutputFullInFaithfulMode()
        {
            var r = Faithful(new byte[] { 0x41, 0x0E, 0xD8, 0x00 }, 3);
            Assert.Equal(ScsuStatus.OutputFull, r.Status);
            Assert.Equal(new byte[] { 0x41 }, r.Output);
        }

        [Fact]
        public void ReservedWindowByteZeroYieldsAc00InBothModesB9()
        {
            // SD0 0x00 sets window 0 to 0xAC00, so 0x80 is U+AC00.
            var input = new byte[] { 0x18, 0x00, 0x80 };
            Assert.Equal(new byte[] { 0xEA, 0xB0, 0x80 }, Decode(input).Output);
            Assert.Equal(new byte[] { 0xEA, 0xB0, 0x80 }, Faithful(input).Output);
        }

        [Fact]
        public void FaithfulNulCountsTowardTheOutputLimit()
        {
            var r = Faithful(new byte[] { 0x00, 0x00, 0x41 }, 2);
            Assert.Equal(ScsuStatus.Ok, r.Status);
            Assert.Equal(new byte[] { 0x00, 0x00 }, r.Output);
            Assert.Equal(2, r.Written);
        }

        // Decodes into the first dstLen bytes of a 0xEE-filled array two bytes longer, so a write past the region shows.
        private static (ScsuResult Result, byte[] Dst) DecodePrefilled(byte[] input, int dstLen, bool fmptoolsCompatible)
        {
            var dst = new byte[dstLen + 2];
            for (int i = 0; i < dst.Length; i++)
                dst[i] = 0xEE;
            var result = Scsu.Decode(ByteSlice.Clamped(input, 0, input.Length, input.Length), dst, 0, dstLen, fmptoolsCompatible);
            return (result, dst);
        }

        // A two-, three- or four-byte character one byte short of room writes none of its bytes.
        [Theory]
        [InlineData(new byte[] { 0x41, 0xE9 }, 2)]
        [InlineData(new byte[] { 0x41, 0x0E, 0x4E, 0x2D }, 3)]
        [InlineData(new byte[] { 0x41, 0x0E, 0xD8, 0x3D, 0x0E, 0xDE, 0x00 }, 4)]
        public void CharacterOneByteShortOfRoomWritesNothingOfIt(byte[] input, int dstLen)
        {
            foreach (bool compat in new[] { true, false })
            {
                var (result, dst) = DecodePrefilled(input, dstLen, compat);
                Assert.Equal(ScsuStatus.OutputFull, result.Status);
                Assert.Equal(1, result.BytesWritten);
                Assert.Equal(0x41, dst[0]);
                for (int i = 1; i < dst.Length; i++)
                    Assert.Equal(0xEE, dst[i]);
            }
        }

        // A two-, three- or four-byte character that exactly fills the room is written whole.
        [Theory]
        [InlineData(new byte[] { 0xE9 }, new byte[] { 0xC3, 0xA9 })]
        [InlineData(new byte[] { 0x0E, 0x4E, 0x2D }, new byte[] { 0xE4, 0xB8, 0xAD })]
        [InlineData(new byte[] { 0x0E, 0xD8, 0x3D, 0x0E, 0xDE, 0x00 }, new byte[] { 0xF0, 0x9F, 0x98, 0x80 })]
        public void CharacterThatExactlyFillsTheRoomIsWrittenWhole(byte[] input, byte[] expected)
        {
            foreach (bool compat in new[] { true, false })
            {
                var (result, dst) = DecodePrefilled(input, expected.Length, compat);
                Assert.Equal(ScsuStatus.Ok, result.Status);
                Assert.Equal(expected.Length, result.BytesWritten);
                var whole = new byte[expected.Length + 2];
                expected.CopyTo(whole, 0);
                whole[expected.Length] = 0xEE;
                whole[expected.Length + 1] = 0xEE;
                Assert.Equal(whole, dst);
            }
        }

        [Fact]
        public void PendingHighSurrogateReplacementBeforeACharacterThatDoesNotFitIsOutputFullInFaithfulMode()
        {
            var (result, dst) = DecodePrefilled(new byte[] { 0x41, 0x0E, 0xD8, 0x00, 0x42 }, 3, false);
            Assert.Equal(ScsuStatus.OutputFull, result.Status);
            Assert.Equal(1, result.BytesWritten);
            Assert.Equal(new byte[] { 0x41, 0xEE, 0xEE, 0xEE, 0xEE }, dst);
        }

        [Fact]
        public void PendingHighSurrogateReplacementAtTheEndThatExactlyFillsTheRoomIsOkInFaithfulMode()
        {
            var (result, dst) = DecodePrefilled(new byte[] { 0x0E, 0xD8, 0x00 }, 3, false);
            Assert.Equal(ScsuStatus.Ok, result.Status);
            Assert.Equal(3, result.BytesWritten);
            Assert.Equal(new byte[] { 0xEF, 0xBF, 0xBD, 0xEE, 0xEE }, dst);
        }

        // The one-byte write has no room check, so a replacement that fills the room lets the next ASCII byte land past it.
        [Fact]
        public void AsciiAfterAReplacementThatFillsTheRoomIsWrittenPastItInFaithfulMode()
        {
            var (result, dst) = DecodePrefilled(new byte[] { 0x0E, 0xD8, 0x00, 0x41, 0x42 }, 3, false);
            Assert.Equal(ScsuStatus.Ok, result.Status);
            Assert.Equal(5, result.BytesWritten);
            Assert.Equal(new byte[] { 0xEF, 0xBF, 0xBD, 0x41, 0x42 }, dst);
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
