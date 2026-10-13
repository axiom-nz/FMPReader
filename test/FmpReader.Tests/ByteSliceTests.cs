using System;
using System.Collections.Generic;
using Xunit;

namespace FmpReader.Tests
{
    public class ByteSliceTests
    {
        private static ByteSlice Slice(params byte[] bytes) => new ByteSlice(bytes, 0, bytes.Length);

        private static List<byte> Enumerate(ByteSlice slice)
        {
            var result = new List<byte>();
            foreach (byte b in slice)
                result.Add(b);
            return result;
        }

        [Fact]
        public void ConstructorKeepsArrayOffsetAndLength()
        {
            var array = new byte[] { 1, 2, 3, 4 };
            var slice = new ByteSlice(array, 1, 2);
            Assert.Same(array, slice.Array);
            Assert.Equal(1, slice.Offset);
            Assert.Equal(2, slice.Length);
            Assert.False(slice.IsEmpty);
            Assert.True(new ByteSlice(array, 4, 0).IsEmpty);
        }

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
            Assert.Equal(0, ByteSlice.Clamped(payload, 2, -1, 10).Length);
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
            Assert.Throws<IndexOutOfRangeException>(() => slice[-1]);
        }

        [Fact]
        public void SliceValidInputsAreUnchanged()
        {
            var slice = ByteSlice.Clamped(new byte[] { 1, 2, 3, 4 }, 1, 3, 4);
            var sub = slice.Slice(1, 2);
            Assert.Equal(2, sub.Length);
            Assert.Equal(3, sub[0]);
            Assert.Equal(4, sub[1]);
            Assert.True(default(ByteSlice).Slice(0, 0).IsEmpty);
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
        public void CopyToAndToArrayCopyOnlyTheView()
        {
            var slice = new ByteSlice(new byte[] { 1, 2, 3, 4 }, 1, 2);
            var dst = new byte[] { 9, 9, 9, 9 };
            slice.CopyTo(dst, 1);
            Assert.Equal(new byte[] { 9, 2, 3, 9 }, dst);
            Assert.Equal(new byte[] { 2, 3 }, slice.ToArray());
            default(ByteSlice).CopyTo(dst, 4);
            Assert.Equal(new byte[] { 9, 2, 3, 9 }, dst);
        }

        [Fact]
        public void SequenceEqualComparesBytesAcrossDifferentOffsets()
        {
            var a = new ByteSlice(new byte[] { 0, 0, 5, 6, 7 }, 2, 3);
            var b = new ByteSlice(new byte[] { 5, 6, 7, 8 }, 0, 3);
            Assert.True(a.SequenceEqual(b));
            Assert.True(b.SequenceEqual(a));
            Assert.False(a.SequenceEqual(new ByteSlice(new byte[] { 5, 6, 8 }, 0, 3)));
            Assert.False(a.SequenceEqual(b.Slice(0, 2)));
        }

        [Fact]
        public void SequenceEqualTreatsEveryEmptyViewAsEqual()
        {
            Assert.True(default(ByteSlice).SequenceEqual(default));
            Assert.True(default(ByteSlice).SequenceEqual(new ByteSlice(new byte[] { 1 }, 1, 0)));
            Assert.True(new ByteSlice(new byte[] { 1 }, 0, 0).SequenceEqual(default));
            Assert.False(default(ByteSlice).SequenceEqual(Slice(1)));
            Assert.False(Slice(1).SequenceEqual(default));
        }

        [Fact]
        public void StartsWithMatchesAPrefixAtAnyOffset()
        {
            var slice = new ByteSlice(new byte[] { 9, 1, 2, 3 }, 1, 3);
            Assert.True(slice.StartsWith(Slice(1, 2)));
            Assert.True(slice.StartsWith(new ByteSlice(new byte[] { 0, 1, 2, 3 }, 1, 3)));
            Assert.False(slice.StartsWith(Slice(2)));
            Assert.True(slice.StartsWith(default));
        }

        [Fact]
        public void StartsWithAPrefixLongerThanTheSliceIsFalse()
        {
            var slice = new ByteSlice(new byte[] { 1, 2, 3, 4 }, 0, 2);
            Assert.False(slice.StartsWith(Slice(1, 2, 3)));
            Assert.False(default(ByteSlice).StartsWith(Slice(1)));
            Assert.True(default(ByteSlice).StartsWith(default));
        }

        [Fact]
        public void IndexOfIsRelativeToTheView()
        {
            var slice = new ByteSlice(new byte[] { 0, 7, 0, 7 }, 1, 3);
            Assert.Equal(1, slice.IndexOf(0));
            Assert.Equal(0, slice.IndexOf(7));
        }

        [Fact]
        public void IndexOfAMissIsMinusOne()
        {
            var slice = new ByteSlice(new byte[] { 0, 1, 2, 0 }, 1, 2);
            Assert.Equal(-1, slice.IndexOf(0));
            Assert.Equal(-1, slice.IndexOf(3));
            Assert.Equal(-1, default(ByteSlice).IndexOf(0));
        }

        [Fact]
        public void EnumeratorYieldsOnlyTheSubSlice()
        {
            var slice = new ByteSlice(new byte[] { 1, 2, 3, 4, 5 }, 1, 3);
            Assert.Equal(new byte[] { 2, 3, 4 }, Enumerate(slice));
            Assert.Equal(new byte[] { 3 }, Enumerate(slice.Slice(1, 1)));
        }

        [Fact]
        public void EnumeratorOverAnEmptyOrDefaultSliceYieldsNothing()
        {
            Assert.Empty(Enumerate(default));
            Assert.Empty(Enumerate(new ByteSlice(new byte[] { 1, 2 }, 2, 0)));
        }
    }
}
