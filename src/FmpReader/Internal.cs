// Port of fmptools src/fmp_internal.h at 2738719.
using System;
using System.Collections.Generic;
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
    }

    internal enum ChunkStatus
    {
        Next,
        Done,
        Abort,
    }

    internal delegate ChunkStatus ChunkHandler(Chunk chunk);

    internal static class Internal
    {
        // Upper bound on table and column indexes read from the file; larger values are corrupt input.
        internal const int FmpMaxIndex = 100000;

        // Returns path entry i of the chunk, or null when i is outside the chunk's path level.
        internal static ByteSlice? PathAt(Chunk chunk, int i)
        {
            if (i < 0 || i >= chunk.PathLevel)
                return null;
            return chunk.Path![i];
        }

        // Returns payload[index], or 0 when index is past the end.
        internal static byte Peek(byte[] payload, int index)
        {
            if (index >= payload.Length)
                return 0;
            return payload[index];
        }

        // Returns the index of the first NUL in buf.
        internal static int Strlen(byte[] buf)
        {
            return Strlen(buf, 0);
        }

        // Returns the number of bytes from offset to the first NUL in buf, or to the end when there is none.
        internal static int Strlen(byte[] buf, int offset)
        {
            for (int i = offset; i < buf.Length; i++)
            {
                if (buf[i] == 0)
                    return i - offset;
            }
            return buf.Length - offset;
        }

        // Pads list with factory() objects until it holds at least n entries.
        internal static void EnsureCount<T>(List<T> list, int n, Func<T> factory)
        {
            while (list.Count < n)
                list.Add(factory());
        }
    }
}

// PORT STATUS: confidence=high todos=0
