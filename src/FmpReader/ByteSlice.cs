using System;
using System.Diagnostics;

namespace FmpReader
{
    // A read-only view of Length bytes of Array starting at Offset; default is the empty view with a null Array.
    internal readonly struct ByteSlice
    {
        internal ByteSlice(byte[] array, int offset, int length)
        {
            Array = array;
            Offset = offset;
            Length = length;
        }

        public byte[]? Array { get; }

        public int Offset { get; }

        public int Length { get; }

        public bool IsEmpty => Length == 0;

        public byte this[int index]
        {
            get
            {
                if (index < 0 || index >= Length)
                    throw new IndexOutOfRangeException();
                Debug.Assert(Array != null);
                return Array![Offset + index];
            }
        }

        public ByteSlice Slice(int start, int length)
        {
            if (start < 0 || start > Length)
                throw new ArgumentOutOfRangeException(nameof(start));
            if (length < 0 || start > Length - length)
                throw new ArgumentOutOfRangeException(nameof(length));
            // A zero-length slice may keep the default's null Array.
            Debug.Assert(Array != null || length == 0);
            return new ByteSlice(Array!, Offset + start, length);
        }

        // True when other holds the same bytes, wherever either view starts.
        public bool SequenceEqual(ByteSlice other)
        {
            if (Length != other.Length)
                return false;
            for (int i = 0; i < Length; i++)
            {
                if (Array![Offset + i] != other.Array![other.Offset + i])
                    return false;
            }
            return true;
        }

        // True when the view begins with the bytes of prefix; false when prefix is longer.
        public bool StartsWith(ByteSlice prefix) =>
            prefix.Length <= Length && new ByteSlice(Array!, Offset, prefix.Length).SequenceEqual(prefix);

        // Returns the index of the first value in the view, or -1 when there is none.
        public int IndexOf(byte value)
        {
            if (Length == 0)
                return -1;
            int found = System.Array.IndexOf(Array!, value, Offset, Length);
            return found < 0 ? -1 : found - Offset;
        }

        public void CopyTo(byte[] dst, int dstOffset)
        {
            if (Length == 0)
                return;
            Debug.Assert(Array != null);
            Buffer.BlockCopy(Array!, Offset, dst, dstOffset, Length);
        }

        public byte[] ToArray()
        {
            var result = new byte[Length];
            CopyTo(result, 0);
            return result;
        }

        public Enumerator GetEnumerator() => new Enumerator(this);

        // Views declaredLength bytes of payload at start, shortened so it never extends past end.
        public static ByteSlice Clamped(byte[] payload, int start, int declaredLength, int end)
        {
            if (start > end)
                start = end;
            int length = declaredLength;
            if (length > end - start)
                length = end - start;
            if (length < 0)
                length = 0;
            return new ByteSlice(payload, start, length);
        }

        // Walks the view's bytes straight from the array, with no per-byte bounds check against Length.
        public struct Enumerator
        {
            private readonly byte[]? _array;
            private readonly int _end;
            private int _index;

            internal Enumerator(ByteSlice slice)
            {
                _array = slice.Array;
                _index = slice.Offset - 1;
                _end = slice.Offset + slice.Length;
            }

            public byte Current => _array![_index];

            public bool MoveNext() => ++_index < _end;
        }
    }
}
