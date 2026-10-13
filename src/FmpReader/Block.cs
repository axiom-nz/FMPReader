using System;
using System.Collections.Generic;

namespace FmpReader
{
    // A sector's header fields and payload; Chunks is null until the payload is decoded.
    internal sealed class Block
    {
        // Offset of the deleted flag in the sector header.
        internal const int DeletedOffset = 0;

        // Offset of the 2-byte tree level in the sector header.
        internal const int LevelOffset = 12;

        public int Deleted { get; init; }

        public int Level { get; init; }

        public int NextId { get; init; }

        public int PrevId { get; init; }

        // The block's 1-based id, set by the walk that reads it.
        public int ThisId { get; internal set; }

        // Decoded chunks, set by the decoder; null until the block is first decoded.
        public IReadOnlyList<Chunk>? Chunks { get; internal set; }

        public byte[] Payload { get; init; } = Array.Empty<byte>();
    }
}
