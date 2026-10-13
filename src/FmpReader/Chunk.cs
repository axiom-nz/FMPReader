using System.Collections.Generic;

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

    // A chunk with the walk's live path, its depth when handled and the file version; valid only during the handler call it is passed to.
    internal readonly struct ChunkContext
    {
        private readonly List<ByteSlice?>? _path;

        internal ChunkContext(Chunk chunk, List<ByteSlice?> path, int pathLevel, byte versionNum)
        {
            Chunk = chunk;
            _path = path;
            PathLevel = pathLevel;
            VersionNum = versionNum;
        }

        public Chunk Chunk { get; }

        // Path depth when the chunk was handled; an int, so it does not wrap at 256 (DEV-007).
        public int PathLevel { get; }

        public byte VersionNum { get; }

        // Decodes path entry level; 0 when level is outside 0..PathLevel-1.
        internal long PathValue(int level) => FmpFile.PathValue(PathAt(level));

        // The byte length of path entry level; 0 when level is outside 0..PathLevel-1.
        internal int PathLength(int level) => PathAt(level)?.Length ?? 0;

        internal bool PathIs(int level, long value) => FmpFile.PathIs(PathAt(level), value);

        private ByteSlice? PathAt(int level) => level < 0 || level >= PathLevel ? null : _path![level];
    }

    internal enum ChunkStatus
    {
        Next,
        Done,
        Abort,
    }

    internal delegate ChunkStatus ChunkHandler(ChunkContext chunk);
}
