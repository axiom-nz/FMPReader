using System;
using System.Collections.Generic;
using System.IO;

namespace FmpReader
{
    // Decodes block payloads into chunks; one per walk, reusing one scratch list across its blocks.
    internal sealed class BlockDecoder
    {
        // A code byte with both top bits set carries a pop that follows its chunk.
        private const byte DelayedPopFlags = 0xC0;

        // The opcode bits left once the delayed-pop flags are cleared.
        private const byte CodeMask = 0x3F;

        private static readonly Chunk DelayedPop = new Chunk(ChunkType.PathPop, 0x40);

        private readonly List<Chunk> _scratch = new List<Chunk>();

        private enum Outcome
        {
            Chunk,
            NoOp,
            End,
            Overrun,
            Unrecognized,
        }

        // Reads the big-endian unsigned 16-bit integer at buf[offset].
        internal static int ReadUInt16BigEndian(byte[] buf, int offset) => (buf[offset] << 8) | buf[offset + 1];

        // Reads the big-endian 32-bit integer at buf[offset]; a set top bit makes it negative.
        internal static int ReadInt32BigEndian(byte[] buf, int offset) =>
            (buf[offset] << 24) | (buf[offset + 1] << 16) | (buf[offset + 2] << 8) | buf[offset + 3];

        // Reads the two-byte path integer at buf[offset]: 0x80 plus the low 15 bits.
        internal static int ReadPathInt16(byte[] buf, int offset) => 0x80 + ((buf[offset] & 0x7F) << 8) + buf[offset + 1];

        // Builds a block from one sector's header fields and a copy of its payload, laid out as header says.
        internal static Block NewBlockFromSector(in Header header, byte[] sector)
        {
            int payloadLen = header.SectorSize - header.SectorHeadLen;
            // PERF(port): reuse one payload buffer instead of a fresh one per block.
            var payload = new byte[payloadLen];
            int deleted = sector[Block.DeletedOffset];
            int level = ReadUInt16BigEndian(sector, Block.LevelOffset);
            int prevId = ReadInt32BigEndian(sector, header.PrevSectorOffset);
            int nextId = ReadInt32BigEndian(sector, header.NextSectorOffset);
            Array.Copy(sector, header.SectorHeadLen, payload, 0, payloadLen);
            return new Block { Deleted = deleted, Level = level, PrevId = prevId, NextId = nextId, Payload = payload };
        }

        // Decodes block for a walk of file, which decides where diagnostics go and whether an earlier failure is replayed.
        internal FmpError ProcessBlock(FmpFile file, Block? block, out string? diagnostic)
        {
            diagnostic = null;
            if (block == null)
                return FmpError.BadSector;

            // BUG(port) B1: a block whose earlier parse failed after producing chunks is parsed again silently; compat mode counts it as Ok, faithful mode's walk replays its code.
            if (file.IsPartialParseKept(block.ThisId))
            {
                Decode(block, out _);
                return FmpError.Ok;
            }

            return Decode(block, out diagnostic);
        }

        // Parses a block and writes any diagnostic immediately for callers that do not coordinate a walk.
        internal FmpError Decode(Block block, TextWriter diagnostics)
        {
            FmpError error = Decode(block, out string? diagnostic);
            if (diagnostic != null)
                diagnostics.WriteLine(diagnostic);
            return error;
        }

        // Parses block.Payload into chunks and returns any diagnostic for the walk to publish after claiming the error.
        private FmpError Decode(Block block, out string? diagnostic)
        {
            byte[] payload = block.Payload;
            var chunks = _scratch;
            chunks.Clear();
            var reader = new PayloadReader(payload);
            FmpError error = FmpError.Ok;
            int delayedPops = 0;
            int unrecognizedAt = -1;
            byte unrecognizedCode = 0;
            while (reader.Position < payload.Length)
            {
                int start = reader.Position;
                byte code = payload[start];
                if ((code & DelayedPopFlags) == DelayedPopFlags)
                {
                    code &= CodeMask;
                    delayedPops++;
                }
                reader.Skip(1);
                Outcome outcome = ReadChunk(ref reader, code, out Chunk chunk);
                if (outcome == Outcome.NoOp)
                    continue;
                if (outcome == Outcome.Chunk)
                {
                    chunks.Add(chunk);
                    for (; delayedPops > 0; delayedPops--)
                        chunks.Add(DelayedPop);
                    continue;
                }
                error = outcome switch
                {
                    Outcome.Overrun => FmpError.DataExceedsSectorSize,
                    Outcome.Unrecognized => FmpError.UnrecognizedCode,
                    _ => FmpError.Ok,
                };
                if (outcome == Outcome.Unrecognized)
                {
                    unrecognizedAt = start;
                    unrecognizedCode = code;
                }
                break;
            }
            if (reader.Position > payload.Length)
                error = FmpError.DataExceedsSectorSize;
            block.Chunks = chunks.Count == 0 ? Array.Empty<Chunk>() : chunks.ToArray();
            diagnostic = unrecognizedAt >= 0
                ? " **** UNRECOGNIZED CODE 0x" + unrecognizedCode.ToString("x2") + " @ [" + unrecognizedAt + "] *****"
                : null;
            return error;
        }

        // Reads the chunk whose code byte the reader has just passed; an unrecognized code reads nothing.
        private static Outcome ReadChunk(ref PayloadReader reader, byte code, out Chunk chunk)
        {
            chunk = default;
            ChunkType type;
            ByteSlice data = default;
            ByteSlice refLong = default;
            ushort refSimple = 0;
            ushort segmentIndex = 0;
            switch (code)
            {
                case 0x00:
                    type = ChunkType.DataSimple;
                    if (!reader.Has(1) || reader.Current == 0x00)
                        return Outcome.End;
                    data = reader.Take(1);
                    break;
                case >= 0x01 and <= 0x05:
                    type = ChunkType.FieldRefSimple;
                    if (!reader.Has(1))
                        return Outcome.Overrun;
                    refSimple = reader.ReadByte();
                    data = reader.Take(FamilyLength(code, 0x01));
                    break;
                case 0x06:
                    type = ChunkType.FieldRefSimple;
                    if (!reader.Has(2))
                        return Outcome.Overrun;
                    refSimple = reader.ReadByte();
                    data = reader.Take(reader.ReadByte());
                    break;
                case 0x07:
                    type = ChunkType.DataSegment;
                    if (!reader.Has(3))
                        return Outcome.Overrun;
                    segmentIndex = reader.ReadByte();
                    data = reader.Take(reader.ReadUInt16());
                    break;
                case 0x08:
                    type = ChunkType.DataSimple;
                    data = reader.Take(2);
                    break;
                case 0x0E when reader.CurrentOrZero == 0xFF:
                    // The six data bytes start at the 0xFF.
                    type = ChunkType.DataSimple;
                    data = reader.Take(6);
                    break;
                case >= 0x09 and <= 0x0D:
                    type = ChunkType.FieldRefSimple;
                    if (!reader.Has(2))
                        return Outcome.Overrun;
                    refSimple = reader.ReadPathInt();
                    data = reader.Take(FamilyLength(code, 0x09));
                    break;
                case 0x0E:
                    type = ChunkType.FieldRefSimple;
                    if (!reader.Has(3))
                        return Outcome.Overrun;
                    refSimple = reader.ReadPathInt();
                    data = reader.Take(reader.ReadByte());
                    break;
                case 0x0F:
                    type = ChunkType.DataSegment;
                    if (!reader.Has(4))
                        return Outcome.Overrun;
                    segmentIndex = reader.ReadPathInt();
                    data = reader.Take(reader.ReadUInt16());
                    break;
                case 0x10:
                    type = ChunkType.DataSimple;
                    data = reader.Take(3);
                    break;
                case >= 0x11 and <= 0x15:
                    type = ChunkType.DataSimple;
                    data = reader.Take(3 + FamilyLength(code, 0x11));
                    break;
                case 0x16:
                    type = ChunkType.FieldRefLong;
                    refLong = reader.Take(3);
                    if (!reader.TryTakeByteCounted(out data))
                        return Outcome.Overrun;
                    break;
                case 0x17:
                    type = ChunkType.FieldRefLong;
                    refLong = reader.Take(3);
                    if (!reader.TryTakeUInt16Counted(out data))
                        return Outcome.Overrun;
                    break;
                case 0x18:
                    // Length-prefixed key with no trailing value; the 0x18-0x1F family carries a variable-length key.
                    type = ChunkType.DataSimple;
                    if (!reader.TryTakeByteCounted(out data))
                        return Outcome.Overrun;
                    break;
                case 0x1B when reader.CurrentOrZero == 0x00:
                    // The zero byte after the code is skipped.
                    type = ChunkType.FieldRefSimple;
                    reader.Skip(1);
                    if (!reader.Has(1))
                        return Outcome.Overrun;
                    refSimple = reader.ReadByte();
                    data = reader.Take(4);
                    break;
                case >= 0x19 and <= 0x1D:
                    // The data is followed by 1, 2, 4, 6 or 8 bytes that are skipped.
                    type = ChunkType.DataSimple;
                    if (!reader.TryTakeByteCounted(out data))
                        return Outcome.Overrun;
                    reader.Skip(FamilyLength(code, 0x19));
                    break;
                case 0x1E:
                    type = ChunkType.FieldRefLong;
                    if (!reader.TryTakeByteCounted(out refLong) || !reader.TryTakeByteCounted(out data))
                        return Outcome.Overrun;
                    break;
                case 0x1F:
                    type = ChunkType.FieldRefLong;
                    if (!reader.TryTakeByteCounted(out refLong) || !reader.TryTakeUInt16Counted(out data))
                        return Outcome.Overrun;
                    break;
                case 0x20:
                    // A 0xFE prefix marks an eight-byte key.
                    type = ChunkType.PathPush;
                    if (!reader.Has(1))
                        return Outcome.Overrun;
                    if (reader.Current == 0xFE)
                    {
                        reader.Skip(1);
                        data = reader.Take(8);
                    }
                    else
                    {
                        data = reader.Take(1);
                    }
                    break;
                case 0x23:
                    type = ChunkType.DataSimple;
                    if (!reader.TryTakeByteCounted(out data))
                        return Outcome.Overrun;
                    break;
                case 0x28:
                    type = ChunkType.PathPush;
                    data = reader.Take(2);
                    break;
                case 0x30:
                    type = ChunkType.PathPush;
                    data = reader.Take(3);
                    break;
                case 0x38:
                    type = ChunkType.PathPush;
                    if (!reader.TryTakeByteCounted(out data))
                        return Outcome.Overrun;
                    break;
                case 0x3D or 0x40:
                    type = ChunkType.PathPop;
                    break;
                case 0x80 or 0x88:
                    // No-op codes that consume no payload.
                    return Outcome.NoOp;
                default:
                    return Outcome.Unrecognized;
            }
            chunk = new Chunk(type, code, data, refLong, refSimple, segmentIndex);
            return Outcome.Chunk;
        }

        // 1, 2, 4, 6 or 8 for the first through fifth code of a family that starts at first.
        private static int FamilyLength(byte code, byte first) => (code == first ? 1 : 0) + 2 * (code - first);

        // A cursor over a payload; slices are clamped to the payload while the position advances by the declared length.
        private struct PayloadReader
        {
            private readonly byte[] _payload;

            internal PayloadReader(byte[] payload)
            {
                _payload = payload;
                Position = 0;
            }

            public int Position { get; private set; }

            public byte Current => _payload[Position];

            // The current byte, or 0 when the position is past the end.
            public byte CurrentOrZero => Position < _payload.Length ? _payload[Position] : (byte)0;

            // True when at least count bytes remain.
            public bool Has(int count) => Position + count <= _payload.Length;

            public void Skip(int count) => Position += count;

            public byte ReadByte() => _payload[Position++];

            public int ReadUInt16()
            {
                int value = ReadUInt16BigEndian(_payload, Position);
                Position += 2;
                return value;
            }

            public ushort ReadPathInt()
            {
                ushort value = (ushort)ReadPathInt16(_payload, Position);
                Position += 2;
                return value;
            }

            // Views the next length bytes, clamped to the payload, and advances by length.
            public ByteSlice Take(int length)
            {
                var slice = ByteSlice.Clamped(_payload, Position, length, _payload.Length);
                Position += length;
                return slice;
            }

            // Takes a slice prefixed by its one-byte length; false when the length byte is past the end.
            public bool TryTakeByteCounted(out ByteSlice slice)
            {
                slice = default;
                if (!Has(1))
                    return false;
                slice = Take(ReadByte());
                return true;
            }

            // Takes a slice prefixed by its big-endian two-byte length; false when the length is past the end.
            public bool TryTakeUInt16Counted(out ByteSlice slice)
            {
                slice = default;
                if (!Has(2))
                    return false;
                slice = Take(ReadUInt16());
                return true;
            }
        }
    }
}
