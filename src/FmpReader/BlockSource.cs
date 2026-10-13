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

        internal StreamBlockSource(Stream stream, int count, in Header header)
        {
            _stream = stream;
            _header = header;
            Count = count;
            _sector = new byte[header.SectorSize];
        }

        public int Count { get; }

        // Seeks to the sector of id only when the stream is elsewhere, then parses its header and copies its payload.
        public Block? ReadBlock(int id)
        {
            long offset = (long)id * _header.SectorSize;
            try
            {
                if (_stream.Position != offset)
                    _stream.Seek(offset, SeekOrigin.Begin);
            }
            // NotSupportedException is a Stream that stopped seeking; a failed seek reads like a short read.
            catch (Exception e) when (e is IOException || e is NotSupportedException)
            {
                return null;
            }
            if (!_stream.ReadFully(_sector))
                return null;
            return BlockDecoder.NewBlockFromSector(_header, _sector);
        }

        public void Dispose() => _stream.Dispose();
    }
}
