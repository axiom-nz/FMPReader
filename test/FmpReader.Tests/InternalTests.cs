using System;
using Xunit;

namespace FmpReader.Tests
{
    public class InternalTests
    {
        [Fact]
        public void ClampedShortensDeclaredLengthPastEnd()
        {
            var payload = new byte[10];
            Assert.Equal(3, ByteSlice.Clamped(payload, 2, 3, 10).Length);
            var tail = ByteSlice.Clamped(payload, 8, 5, 10);
            Assert.Equal(8, tail.Offset);
            Assert.Equal(2, tail.Length);
            Assert.Equal(0, ByteSlice.Clamped(payload, 10, 3, 10).Length);
            var past = ByteSlice.Clamped(payload, 12, 3, 10);
            Assert.Equal(0, past.Length);
            Assert.Equal(10, past.Offset);
        }

        [Fact]
        public void DefaultByteSliceIsEmpty()
        {
            var empty = default(ByteSlice);
            Assert.True(empty.IsEmpty);
            Assert.Null(empty.Array);
            Assert.Empty(empty.ToArray());
            Assert.Throws<IndexOutOfRangeException>(() => empty[0]);
        }

        [Fact]
        public void ByteSliceIndexerThrowsPastEnd()
        {
            var slice = ByteSlice.Clamped(new byte[] { 1, 2, 3 }, 1, 2, 3);
            Assert.Equal(2, slice[0]);
            Assert.Equal(3, slice[1]);
            Assert.Throws<IndexOutOfRangeException>(() => slice[2]);
        }

        [Fact]
        public void SliceValidInputsAreUnchanged()
        {
            var slice = ByteSlice.Clamped(new byte[] { 1, 2, 3, 4 }, 1, 3, 4);
            var sub = slice.Slice(1, 2);
            Assert.Equal(2, sub.Length);
            Assert.Equal(3, sub[0]);
            Assert.Equal(4, sub[1]);
        }

        [Fact]
        public void SliceBlamesTheInvalidArgument()
        {
            var slice = ByteSlice.Clamped(new byte[] { 1, 2, 3, 4 }, 0, 4, 4);
            var negativeStart = Assert.Throws<ArgumentOutOfRangeException>(() => slice.Slice(-1, 1));
            Assert.Equal("start", negativeStart.ParamName);
            var startPastEnd = Assert.Throws<ArgumentOutOfRangeException>(() => slice.Slice(5, 0));
            Assert.Equal("start", startPastEnd.ParamName);
            var negativeLength = Assert.Throws<ArgumentOutOfRangeException>(() => slice.Slice(0, -1));
            Assert.Equal("length", negativeLength.ParamName);
            var lengthPastEnd = Assert.Throws<ArgumentOutOfRangeException>(() => slice.Slice(2, 3));
            Assert.Equal("length", lengthPastEnd.ParamName);
        }

        [Fact]
        public void PeekPastEndReturnsZero()
        {
            var payload = new byte[] { 1, 2, 3 };
            Assert.Equal(3, Internal.Peek(payload, 2));
            Assert.Equal(0, Internal.Peek(payload, 3));
            Assert.Equal(0, Internal.Peek(payload, 100));
        }

        [Fact]
        public void StrlenStopsAtFirstNul()
        {
            var buf = new byte[] { 0x41, 0x42, 0x00, 0x43 };
            Assert.Equal(2, Internal.Strlen(buf));
            Assert.Equal(1, Internal.Strlen(buf, 1));
            Assert.Equal(1, Internal.Strlen(buf, 3));
            Assert.Equal(0, Internal.Strlen(new byte[64]));
        }
    }
}
