using System;
using System.IO;

namespace FmpReader
{
    // Whole-buffer reads over a Stream.
    internal static class StreamExtensions
    {
        // Fills buffer from stream; false when EOF or an I/O error comes first.
        internal static bool ReadFully(this Stream stream, byte[] buffer)
        {
            int total = 0;
            try
            {
                while (total < buffer.Length)
                {
                    int n = stream.Read(buffer, total, buffer.Length - total);
                    if (n == 0)
                        return false;
                    total += n;
                }
            }
            // NotSupportedException is a non-readable stream, which reads as a short read.
            catch (Exception e) when (e is IOException || e is NotSupportedException)
            {
                return false;
            }
            return true;
        }
    }
}
