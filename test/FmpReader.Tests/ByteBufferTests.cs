using System;
using System.Text;
using Xunit;

namespace FmpReader.Tests
{
    public class ByteBufferTests
    {
        private static ByteSlice Ascii(string s)
        {
            var bytes = Encoding.ASCII.GetBytes(s);
            return new ByteSlice(bytes, 0, bytes.Length);
        }

        [Fact]
        public void DefaultHoldsNoArray()
        {
            var buffer = default(ByteBuffer);
            Assert.Null(buffer.Bytes);
            Assert.Equal(0, buffer.Capacity);
            Assert.Equal(0, buffer.Length);
            Assert.Equal("", buffer.ToString());
            Assert.Null(buffer.AsSlice().Array);
            Assert.True(buffer.AsSlice().IsEmpty);
        }

        [Fact]
        public void ConstructorAllocatesTheCapacityWithNoContent()
        {
            var buffer = new ByteBuffer(64);
            Assert.NotNull(buffer.Bytes);
            Assert.Equal(64, buffer.Capacity);
            Assert.Equal(0, buffer.Length);
            Assert.Equal("", buffer.ToString());
        }

        [Fact]
        public void AppendAllocatesDoublesAndKeepsATrailingNul()
        {
            var buffer = default(ByteBuffer);
            buffer.Append(Ascii("abc"));
            Assert.Equal(8, buffer.Capacity);
            Assert.Equal(3, buffer.Length);
            Assert.Equal(new byte[] { (byte)'a', (byte)'b', (byte)'c', 0 }, buffer.Bytes![..4]);

            var first = buffer.Bytes;
            buffer.Append(Ascii("de"));
            Assert.Same(first, buffer.Bytes);
            Assert.Equal(5, buffer.Length);

            buffer.Append(Ascii("fghi"));
            Assert.Equal(20, buffer.Capacity);
            Assert.Equal(9, buffer.Length);
            Assert.Equal(Encoding.ASCII.GetBytes("abcdefghi\0"), buffer.Bytes![..10]);
        }

        [Fact]
        public void AppendOfNothingStillAllocatesAndTerminates()
        {
            var buffer = default(ByteBuffer);
            buffer.Append(default(ByteSlice));
            Assert.Equal(new byte[] { 0, 0 }, buffer.Bytes);
            Assert.Equal(0, buffer.Length);
        }

        [Fact]
        public void AppendDoesNotGrowWhenLengthPlusDataPlusOneEqualsCapacity()
        {
            var buffer = new ByteBuffer(4);
            var array = buffer.Bytes;
            buffer.Append(Ascii("abc"));
            Assert.Same(array, buffer.Bytes);
            Assert.Equal(4, buffer.Capacity);
            Assert.Equal(new byte[] { (byte)'a', (byte)'b', (byte)'c', 0 }, buffer.Bytes);
        }

        [Fact]
        public void AppendOneByteShortGrowsToTwiceTheNeed()
        {
            var buffer = new ByteBuffer(3);
            buffer.Append(Ascii("abc"));
            Assert.Equal(8, buffer.Capacity);
            Assert.Equal("abc", buffer.ToString());
            Assert.Equal(0, buffer.Bytes![3]);
        }

        [Fact]
        public void AppendByteUsesTheSameThresholdsAndTrailingNul()
        {
            var buffer = new ByteBuffer(2);
            var array = buffer.Bytes;
            buffer.Append((byte)'x');
            Assert.Same(array, buffer.Bytes);
            Assert.Equal(new byte[] { (byte)'x', 0 }, buffer.Bytes);

            buffer.Append((byte)'y');
            Assert.Equal(6, buffer.Capacity);
            Assert.Equal(2, buffer.Length);
            Assert.Equal(new byte[] { (byte)'x', (byte)'y', 0 }, buffer.Bytes![..3]);
        }

        [Fact]
        public void AppendByteToADefaultBufferAllocatesTwiceTwo()
        {
            var buffer = default(ByteBuffer);
            buffer.Append((byte)'z');
            Assert.Equal(4, buffer.Capacity);
            Assert.Equal("z", buffer.ToString());
        }

        [Fact]
        public void AppendPastTheArrayLimitThrowsOutOfMemoryDev009()
        {
            var buffer = new ByteBuffer(1) { Length = 0x7FFFFFC7 };
            Assert.Throws<OutOfMemoryException>(() => buffer.Append(Ascii("a")));
            Assert.Equal(1, buffer.Capacity);
            Assert.Equal(0x7FFFFFC7, buffer.Length);
        }

        [Fact]
        public void EnsureCapacityPastTheArrayLimitThrowsWithoutAllocating()
        {
            var buffer = default(ByteBuffer);
            Assert.Throws<OutOfMemoryException>(() => buffer.EnsureCapacity(ByteBuffer.MaxArrayLength + 1));
            Assert.Null(buffer.Bytes);
            Assert.Throws<OutOfMemoryException>(() => buffer.EnsureCapacity(4L * 0x20000000 + 1));
            Assert.Null(buffer.Bytes);
        }

        [Fact]
        public void EnsureCapacityKeepsALargeEnoughArrayAndDoublesAShortOne()
        {
            var buffer = new ByteBuffer(8);
            var array = buffer.Bytes;
            Assert.Same(array, buffer.EnsureCapacity(8));
            Assert.Same(array, buffer.EnsureCapacity(0));

            buffer.Append(Ascii("ab"));
            var grown = buffer.EnsureCapacity(9);
            Assert.Same(grown, buffer.Bytes);
            Assert.Equal(18, grown.Length);
            Assert.Equal("ab", buffer.ToString());

            var fresh = default(ByteBuffer);
            Assert.Equal(10, fresh.EnsureCapacity(5).Length);
            Assert.Equal(0, fresh.Length);
        }

        [Fact]
        public void LengthSetsTheContentADecoderWrote()
        {
            var buffer = default(ByteBuffer);
            var bytes = buffer.EnsureCapacity(4);
            bytes[0] = 0xC3;
            bytes[1] = 0xA9;
            buffer.Length = 2;
            Assert.Equal("\u00E9", buffer.ToString());
        }

        // Faithful mode keeps the leading spaces; compat mode strips them (B8).
        [Theory]
        [InlineData(false, "  hi")]
        [InlineData(true, "hi")]
        public void DecodeReplacesTheContentInEitherTextMode(bool compat, string expected)
        {
            const byte mask = 0x5A;
            var masked = new byte[] { (byte)(' ' ^ mask), (byte)(' ' ^ mask), (byte)('h' ^ mask), (byte)('i' ^ mask) };
            var buffer = default(ByteBuffer);
            buffer.Append(Ascii("old content"));
            buffer.Decode(new ByteSlice(masked, 0, masked.Length), mask, compat, 4L * masked.Length + 1);
            Assert.Equal(expected.Length, buffer.Length);
            Assert.Equal(expected, buffer.ToString());
        }

        [Fact]
        public void ClearKeepsTheArrayAndDropsTheContent()
        {
            var buffer = default(ByteBuffer);
            buffer.Append(Ascii("abc"));
            var array = buffer.Bytes;
            buffer.Clear();
            Assert.Equal(0, buffer.Length);
            Assert.Same(array, buffer.Bytes);
            Assert.Equal("", buffer.ToString());
            buffer.Append(Ascii("d"));
            Assert.Equal("d", buffer.ToString());
        }

        [Fact]
        public void ToStringDecodesOnlyTheFirstLengthBytes()
        {
            var buffer = default(ByteBuffer);
            buffer.Append(new ByteSlice(new byte[] { (byte)'a', 0xC3, 0xA9, (byte)'b' }, 0, 4));
            buffer.Length = 3;
            Assert.Equal("a\u00E9", buffer.ToString());
        }

        [Fact]
        public void AsSliceViewsTheContent()
        {
            var buffer = new ByteBuffer(16);
            buffer.Append(Ascii("xyz"));
            var slice = buffer.AsSlice();
            Assert.Same(buffer.Bytes, slice.Array);
            Assert.Equal(0, slice.Offset);
            Assert.Equal(3, slice.Length);
            Assert.True(slice.SequenceEqual(Ascii("xyz")));
        }
    }
}
