using System;
using System.Text;

namespace FmpReader
{
    // A growable byte buffer whose first Length bytes are the content; default holds no array.
    internal struct Utf8Buffer
    {
        // The largest byte[] .NET allocates; a buffer that needs more throws OutOfMemoryException.
        internal const long MaxArrayLength = 0x7FFFFFC7;

        private byte[]? _bytes;
        private int _length;

        internal Utf8Buffer(int capacity)
        {
            _bytes = new byte[capacity];
            _length = 0;
        }

        // The backing array; null until the first append or EnsureCapacity.
        public byte[]? Bytes => _bytes;

        public int Capacity => _bytes?.Length ?? 0;

        // The content's byte count; a decoder that wrote into EnsureCapacity's array sets it.
        public int Length
        {
            get => _length;
            set => _length = value;
        }

        // Grows the array to twice need when it is null or shorter than need, and returns it.
        public byte[] EnsureCapacity(long need)
        {
            if (_bytes == null || _bytes.Length < need)
                Array.Resize(ref _bytes, GrownLength(need));
            return _bytes;
        }

        // Appends bytes and writes a 0 after them, growing to hold Length + bytes.Length + 1.
        public void Append(ByteSlice bytes)
        {
            byte[] dst = EnsureCapacity(_length + (long)bytes.Length + 1);
            bytes.CopyTo(dst, _length);
            _length += bytes.Length;
            dst[_length] = 0;
        }

        // Appends value and writes a 0 after it, growing to hold Length + 2.
        public void Append(byte value)
        {
            byte[] dst = EnsureCapacity(_length + 2L);
            dst[_length++] = value;
            dst[_length] = 0;
        }

        public void Clear() => _length = 0;

        public ByteSlice AsSlice() => _bytes == null ? default : new ByteSlice(_bytes, 0, _length);

        // Decodes the content as UTF-8.
        public override string ToString() => _bytes == null ? "" : Encoding.UTF8.GetString(_bytes, 0, _length);

        // Returns twice need, capped at the array limit; past the limit the growth cannot succeed.
        private static int GrownLength(long need)
        {
            if (need > MaxArrayLength)
                throw new OutOfMemoryException();
            return (int)Math.Min(2 * need, MaxArrayLength);
        }
    }
}
