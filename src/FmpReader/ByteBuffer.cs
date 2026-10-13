using System;
using System.Text;

namespace FmpReader
{
    // A growable byte buffer whose first Length bytes are the content, raw or decoded UTF-8; default holds no array.
    internal struct ByteBuffer
    {
        // The largest byte[] .NET allocates; a buffer that needs more throws OutOfMemoryException.
        internal const long MaxArrayLength = 0x7FFFFFC7;

        private byte[]? _bytes;
        private int _length;

        internal ByteBuffer(int capacity)
        {
            _bytes = new byte[capacity];
            _length = 0;
        }

        // The backing array; null until the first append or EnsureCapacity.
        public byte[]? Bytes => _bytes;

        public int Capacity => _bytes?.Length ?? 0;

        // The content's byte count; tests set it to fake a content length.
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

        // Decodes a masked name segment, replacing the name when first, else appending; compat keeps it within the first 64 bytes.
        public void AppendName(ByteSlice masked, byte xorMask, bool compat, bool first)
        {
            if (compat)
            {
                // Compat mode appends after the first NUL and keeps the name within the buffer's first 64 bytes.
                const int size = FmpFile.CompatNameSize;
                byte[] bytes = EnsureCapacity(size);
                int used = 0;
                if (!first)
                {
                    used = Array.IndexOf(bytes, (byte)0);
                    if (used < 0)
                        used = bytes.Length;
                }
                if (used + 1 >= size)
                    return;
                // BUG(port) B2: a name that fills the buffer loses its last byte, which can split a UTF-8 sequence.
                _length = used + FmpFile.Convert(xorMask, bytes, used, size - used, masked, true);
                return;
            }

            AppendFaithful(masked, xorMask, first, 4L * masked.Length);
        }

        // Replaces the content with masked decoded in the given text mode into room bytes, growing to fit.
        public void Decode(ByteSlice masked, byte xorMask, bool compat, long room) =>
            DecodeAt(0, masked, xorMask, compat, room);

        // Decodes a masked text segment faithfully whatever the text mode, replacing it when first, else appending; the buffer grows so nothing is truncated.
        public void AppendText(ByteSlice masked, byte xorMask, bool first) =>
            AppendFaithful(masked, xorMask, first, 4L * masked.Length + 1);

        public void Clear() => _length = 0;

        public ByteSlice AsSlice() => _bytes == null ? default : new ByteSlice(_bytes, 0, _length);

        // Decodes the content as UTF-8.
        public override string ToString() => _bytes == null ? "" : Encoding.UTF8.GetString(_bytes, 0, _length);

        // Decodes masked faithfully into room bytes after the content, or at the start when first, growing to fit.
        private void AppendFaithful(ByteSlice masked, byte xorMask, bool first, long room) =>
            DecodeAt(first ? 0 : _length, masked, xorMask, false, room);

        // Decodes masked in the given text mode into room bytes at start, which becomes the content's end, growing to fit.
        private void DecodeAt(int start, ByteSlice masked, byte xorMask, bool compat, long room)
        {
            byte[] bytes = EnsureCapacity(start + room);
            _length = start + FmpFile.Convert(xorMask, bytes, start, (int)room, masked, compat);
        }

        // Returns twice need, capped at the array limit; past the limit the growth cannot succeed.
        private static int GrownLength(long need)
        {
            if (need > MaxArrayLength)
                throw new OutOfMemoryException();
            return (int)Math.Min(2 * need, MaxArrayLength);
        }
    }
}
