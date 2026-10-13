using System;
using System.Collections.Generic;
using System.IO;

namespace FmpReader
{
    // Decodes block payloads into chunks; one per file, reusing one scratch list across blocks.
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

        // Reads a big-endian integer of 1, 2 or 4 bytes at buf[offset]; any other length yields 0.
        internal static long ReadBigEndian(byte[] buf, int offset, int length) => length switch
        {
            1 => buf[offset],
            2 => (buf[offset] << 8) + buf[offset + 1],
            4 => (ReadBigEndian(buf, offset, 2) << 16) + ReadBigEndian(buf, offset + 2, 2),
            _ => 0,
        };

        // Reads a 1- or 2-byte path integer at buf[offset]; any other length yields 0.
        internal static long ReadPathInt(byte[] buf, int offset, int length) => length switch
        {
            1 => buf[offset],
            2 => 0x80 + ((buf[offset] & 0x7F) << 8) + buf[offset + 1],
            _ => 0,
        };

        // Builds a block from one sector's header fields and a copy of its payload.
        internal static Block NewBlockFromSector(FmpFile file, byte[] sector)
        {
            int payloadLen = file.SectorSize - file.SectorHeadLen;
            // PERF(port): reuse one payload buffer instead of a fresh one per block.
            var payload = new byte[payloadLen];
            int deleted = sector[Block.DeletedOffset];
            int level = unchecked((int)ReadBigEndian(sector, Block.LevelOffset, 2));
            int prevId = unchecked((int)ReadBigEndian(sector, file.PrevSectorOffset, 4));
            int nextId = unchecked((int)ReadBigEndian(sector, file.NextSectorOffset, 4));
            Array.Copy(sector, file.SectorHeadLen, payload, 0, payloadLen);
            return new Block { Deleted = deleted, Level = level, PrevId = prevId, NextId = nextId, Payload = payload };
        }

        // Decodes block for a walk of file, which decides where diagnostics go and whether an earlier failure is replayed.
        internal FmpError ProcessBlock(FmpFile file, Block? block)
        {
            if (block == null)
                return FmpError.BadSector;

            // BUG(port) B1: a block whose earlier parse failed after producing chunks is parsed again silently and counts as Ok.
            if (file.IsPartialParseKept(block.ThisId))
            {
                Decode(block, TextWriter.Null);
                return FmpError.Ok;
            }

            return Decode(block, file.Diagnostics);
        }

        // Parses block.Payload into block.Chunks, which is set even when decoding stops early; the unrecognized-code message goes to diagnostics.
        internal FmpError Decode(Block block, TextWriter diagnostics)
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
            // Written after the chunks are copied out, so a writer that decodes through this file again cannot disturb them.
            if (unrecognizedAt >= 0)
                diagnostics.WriteLine(" **** UNRECOGNIZED CODE 0x" + unrecognizedCode.ToString("x2") + " @ [" + unrecognizedAt + "] *****");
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
                int value = unchecked((int)ReadBigEndian(_payload, Position, 2));
                Position += 2;
                return value;
            }

            public ushort ReadPathInt()
            {
                ushort value = unchecked((ushort)BlockDecoder.ReadPathInt(_payload, Position, 2));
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
