using System;
using System.Runtime.InteropServices;

namespace FmpReader
{
    // The leaves of the first complete ranged walk in chain order, each with the key range its chunks present.
    internal sealed class LeafMap
    {
        private readonly LeafRange[] _ranges;

        internal LeafMap(LeafRange[] ranges, int count)
        {
            _ranges = ranges;
            Count = count;
        }

        public int Count { get; }

        public LeafRange this[int index] => _ranges[index];
    }

    // One leaf's id and the least and greatest key of its keyed chunks, or MaxValue and MinValue when it has none; packed to 20 bytes.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal readonly struct LeafRange
    {
        internal LeafRange(int id, long minKey, long maxKey)
        {
            Id = id;
            MinKey = minKey;
            MaxKey = maxKey;
        }

        public int Id { get; }

        public long MinKey { get; }

        public long MaxKey { get; }

        // The range of a leaf with no keyed chunk yet.
        public static LeafRange Empty(int id) => new LeafRange(id, long.MaxValue, long.MinValue);

        // This range widened to take in key.
        public LeafRange Union(LeafKey key) => new LeafRange(Id, Math.Min(MinKey, key.Value), Math.Max(MaxKey, key.Value));

        // True when some key in keyLo..keyHi lies in this range.
        public bool Meets(long keyLo, long keyHi) => MinKey <= keyHi && MaxKey >= keyLo;
    }

    // A chunk's (path[0], path[1]) packed into one non-negative long that orders by path[0] then path[1].
    internal readonly struct LeafKey
    {
        // The largest path[0] a key holds, so every key stays non-negative.
        private const long MaxP0 = 0x7FFFFFFFL;

        // The largest path[1] a key holds.
        private const long MaxP1 = 0xFFFFFFFFL;

        // Packs p0 clamped to 0..MaxP0 and p1 clamped to 0..MaxP1.
        public LeafKey(long p0, long p1)
        {
            if (p0 < 0)
                p0 = 0;
            else if (p0 > MaxP0)
                p0 = MaxP0;
            if (p1 < 0)
                p1 = 0;
            else if (p1 > MaxP1)
                p1 = MaxP1;
            Value = (p0 << 32) | p1;
        }

        public long Value { get; }

        // The key of the chunk's path[0] and path[1]; null when the chunk sits at level 0.
        public static LeafKey? From(ChunkContext chunk) =>
            chunk.PathLevel < 1 ? null : new LeafKey(chunk.PathValue(0), chunk.PathLevel >= 2 ? chunk.PathValue(1) : 0);
    }
}
