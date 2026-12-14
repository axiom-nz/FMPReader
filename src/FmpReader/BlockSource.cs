using System;
using System.IO;

namespace FmpReader
{
    // Reads blocks by 1-based id; one implementation per backing store.
    internal interface IBlockSource : IDisposable
    {
        int Count { get; }

        // A fresh Block for id, or null when its sector cannot be read in full.
        Block? ReadBlock(int id);
    }

    // Reads one sector per call from a seekable stream, which it disposes with itself.
    internal sealed class StreamBlockSource : IBlockSource
    {
        private readonly Stream _stream;
        private readonly Header _header;
        private readonly byte[] _sector;

        // Serializes one sector read at a time, so concurrent walks of one file cannot interleave on the stream cursor or the sector buffer.
        private readonly object _readLock = new object();

        internal StreamBlockSource(Stream stream, int count, in Header header)
        {
            _stream = stream;
            _header = header;
            Count = count;
            _sector = new byte[header.SectorSize];
        }

        public int Count { get; }

        // Seeks to the sector of id only when the stream is elsewhere, then parses its header and copies its payload; the seek, read and copy run as one locked unit, and user handlers never run inside it.
        public Block? ReadBlock(int id)
        {
            long offset = (long)id * _header.SectorSize;
            try
            {
                lock (_readLock)
                {
                    if (_stream.Position != offset)
                        _stream.Seek(offset, SeekOrigin.Begin);
                    if (!_stream.ReadFully(_sector))
                        return null;
                    return BlockDecoder.NewBlockFromSector(_header, _sector);
                }
            }
            // NotSupportedException is a Stream that stopped seeking; a failed seek reads like a short read. ObjectDisposedException is a file disposed underneath the walk, which ends it as a failed read.
            catch (Exception e) when (e is IOException || e is NotSupportedException || e is ObjectDisposedException)
            {
                return null;
            }
        }

        public void Dispose() => _stream.Dispose();
    }
}
