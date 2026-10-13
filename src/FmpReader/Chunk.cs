using System;

namespace FmpReader
{
    internal enum ChunkType
    {
        PathPush,
        PathPop,
        DataSimple,
        FieldRefSimple,
        FieldRefLong,
        DataSegment,
    }

    // One decoded chunk of a block payload; default is a PathPush with code 0 and empty slices.
    internal readonly struct Chunk
    {
        internal Chunk(ChunkType type, byte code, ByteSlice data = default, ByteSlice refLong = default, ushort refSimple = 0, ushort segmentIndex = 0)
        {
            Type = type;
            Code = code;
            Data = data;
            RefLong = refLong;
            RefSimple = refSimple;
            SegmentIndex = segmentIndex;
        }

        public ChunkType Type { get; }

        public byte Code { get; }

        public ByteSlice Data { get; }

        public ByteSlice RefLong { get; }

        public ushort RefSimple { get; }

        public ushort SegmentIndex { get; }

        // The byte length of the key a value chunk was encoded with.
        public int KeyLength => Type == ChunkType.DataSegment
            ? (Code == 0x0F ? 2 : 1)
            : (Code >= 0x09 && Code <= 0x0E ? 2 : 1);
    }

    // A chunk with its walk's live path, its depth when stepped and the file version; valid until the walk moves on.
    internal readonly struct ChunkContext
    {
        private readonly Walk? _walk;

        // The walk's step when this context was made.
        private readonly int _step;

        internal ChunkContext(Chunk chunk, Walk walk, int pathLevel, byte versionNum)
        {
            Chunk = chunk;
            _walk = walk;
            _step = walk.Step;
            PathLevel = pathLevel;
            VersionNum = versionNum;
        }

        public Chunk Chunk { get; }

        // Path depth when the chunk was stepped; an int, so it does not wrap at 256 (DEV-007).
        public int PathLevel { get; }

        public byte VersionNum { get; }

        // The depth below the table node, path[0], at which the chunk sits.
        internal int TableDepth => PathLevel - 1;

        // Decodes path entry level; 0 when level is outside 0..PathLevel-1.
        internal long PathValue(int level) => FmpFile.PathValue(PathAt(level));

        // The byte length of path entry level; 0 when level is outside 0..PathLevel-1.
        internal int PathLength(int level) => PathAt(level)?.Length ?? 0;

        internal bool PathIs(int level, long value) => PathValue(level) == value;

        // True when the chunk sits at depth under a table node (path[0] >= 128) whose path[1] is node.
        internal bool IsUnderTable(int depth, int node) =>
            TableDepth == depth &&
            PathValue(0) >= 128 &&
            PathIs(1, node);

        // True when the chunk sits at depth under a table node (path[0] >= 128) whose path[1..2] are node1, node2.
        internal bool IsUnderTable(int depth, int node1, int node2) =>
            TableDepth == depth &&
            PathValue(0) >= 128 &&
            PathIs(1, node1) &&
            PathIs(2, node2);

        // True when the chunk carries part of the text under key of the metadata node at nodeLevel; first marks the first part.
        internal bool TryGetTextPart(int nodeLevel, int key, out bool first)
        {
            first = false;
            if (PathLevel == nodeLevel)
            {
                if (Chunk.Type == ChunkType.FieldRefSimple && Chunk.RefSimple == key)
                {
                    first = true;
                    return true;
                }
                return false;
            }
            if (PathLevel == nodeLevel + 1 && PathIs(nodeLevel, key))
            {
                if (Chunk.Type == ChunkType.FieldRefSimple && Chunk.RefSimple >= 1)
                {
                    first = Chunk.RefSimple == 1;
                    return true;
                }
                if (Chunk.Type == ChunkType.DataSegment && Chunk.SegmentIndex >= 1)
                {
                    first = Chunk.SegmentIndex == 1;
                    return true;
                }
            }
            return false;
        }

        // The path entry at level, or null outside 0..PathLevel-1 or for a default context; throws once the walk has moved on.
        private ByteSlice? PathAt(int level)
        {
            if (_walk == null)
                return null;
            if (_walk.Step != _step)
                throw new InvalidOperationException("the chunk context was read after the walk moved on");
            return level < 0 || level >= PathLevel ? null : _walk.Path[level];
        }
    }

    internal enum ChunkStatus
    {
        Next,
        Done,
        Abort,
    }
}
