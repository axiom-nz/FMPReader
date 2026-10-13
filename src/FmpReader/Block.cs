using System;
using System.Collections.Generic;
using System.IO;

namespace FmpReader
{
    // A sector's header fields and payload; Chunks is null until the payload is parsed.
    internal sealed class Block
    {
        // Offset of the deleted flag in the sector header.
        internal const int DeletedOffset = 0;

        // Offset of the 2-byte tree level in the sector header.
        internal const int LevelOffset = 12;

        public int Deleted { get; init; }

        public int Level { get; init; }

        public int Id { get; init; }

        public int NextId { get; init; }

        public int PrevId { get; init; }

        // The block's 1-based id, set by the walk that reads it.
        public int ThisId { get; internal set; }

        // Parsed chunks, set by the parser; null until the block is first parsed.
        public IReadOnlyList<Chunk>? Chunks { get; internal set; }

        public byte[] Payload { get; init; } = Array.Empty<byte>();
    }

    internal static class BlockParser
    {
        // Reads a big-endian integer of 1, 2 or 4 bytes at buf[offset]; any other length yields 0.
        internal static long CopyInt(byte[] buf, int offset, int intLen) => intLen switch
        {
            1 => buf[offset],
            2 => (buf[offset] << 8) + buf[offset + 1],
            4 => (CopyInt(buf, offset, 2) << 16) + CopyInt(buf, offset + 2, 2),
            _ => 0,
        };

        // Reads a 1- or 2-byte path integer at buf[offset]; any other length yields 0.
        internal static long CopyPathInt(byte[] buf, int offset, int intLen) => intLen switch
        {
            1 => buf[offset],
            2 => 0x80 + ((buf[offset] & 0x7F) << 8) + buf[offset + 1],
            _ => 0,
        };

        // Parses block.Payload into block.Chunks; the unrecognized-code message goes to diagnostics.
        internal static FmpError ProcessBlockV7(Block block, TextWriter diagnostics)
        {
            byte[] payload = block.Payload;
            var chunks = new List<Chunk>();
            int p = 0;
            int end = payload.Length;
            FmpError retval = FmpError.Ok;
            byte c;
            int delayedPops = 0;
            int dataLen;
            while (p < payload.Length)
            {
                c = payload[p];
                ChunkType type;
                ByteSlice data = default;
                ByteSlice refLong = default;
                ushort refSimple = 0;
                ushort segmentIndex = 0;
                if ((c & 0xC0) == 0xC0)
                {
                    c &= 0x3F;
                    delayedPops++;
                }
                if (c == 0x00)
                {
                    type = ChunkType.DataSimple;
                    p++;
                    if (p >= end || payload[p] == 0x00)
                    {
                        // done
                        break;
                    }
                    dataLen = c + 1;
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c <= 0x05)
                {
                    type = ChunkType.FieldRefSimple;
                    p++;
                    if (p >= end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    refSimple = payload[p++];
                    dataLen = (c == 0x01 ? 1 : 0) + 2 * (c - 0x01);
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x06)
                {
                    type = ChunkType.FieldRefSimple;
                    p++;
                    if (p + 2 > end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    refSimple = payload[p++];
                    dataLen = payload[p++];
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x07)
                {
                    type = ChunkType.DataSegment;
                    p++;
                    if (p + 3 > end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    segmentIndex = payload[p++];
                    dataLen = unchecked((int)CopyInt(payload, p, 2));
                    p += 2;
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x08)
                {
                    type = ChunkType.DataSimple;
                    p++;
                    dataLen = 2;
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x0E && (p + 1 < payload.Length ? payload[p + 1] : 0) == 0xFF)
                {
                    type = ChunkType.DataSimple;
                    p++;
                    dataLen = 6;
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c <= 0x0D)
                {
                    type = ChunkType.FieldRefSimple;
                    p++;
                    if (p + 2 > end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    refSimple = unchecked((ushort)CopyPathInt(payload, p, 2));
                    p += 2;
                    dataLen = (c == 0x09 ? 1 : 0) + 2 * (c - 0x09);
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x0E)
                {
                    type = ChunkType.FieldRefSimple;
                    p++;
                    if (p + 3 > end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    refSimple = unchecked((ushort)CopyPathInt(payload, p, 2));
                    p += 2;
                    dataLen = payload[p++];
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x0F)
                {
                    type = ChunkType.DataSegment;
                    p++;
                    if (p + 4 > end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    segmentIndex = unchecked((ushort)CopyPathInt(payload, p, 2));
                    p += 2;
                    dataLen = unchecked((int)CopyInt(payload, p, 2));
                    p += 2;
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x10)
                {
                    type = ChunkType.DataSimple;
                    p++;
                    dataLen = 3;
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c >= 0x11 && c <= 0x15)
                {
                    type = ChunkType.DataSimple;
                    p++;
                    dataLen = 3 + (c == 0x11 ? 1 : 0) + 2 * (c - 0x11);
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x16)
                {
                    type = ChunkType.FieldRefLong;
                    p++;
                    refLong = ByteSlice.Clamped(payload, p, 3, end);
                    p += 3;
                    if (p >= end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    dataLen = payload[p++];
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x17)
                {
                    type = ChunkType.FieldRefLong;
                    p++;
                    refLong = ByteSlice.Clamped(payload, p, 3, end);
                    p += 3;
                    if (p + 2 > end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    dataLen = unchecked((int)CopyInt(payload, p, 2));
                    p += 2;
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x18)
                {
                    // Length-prefixed key with no trailing value; the 0x18-0x1F family carries a variable-length key.
                    type = ChunkType.DataSimple;
                    p++;
                    if (p >= end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    dataLen = payload[p++];
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x1B && (p + 1 < payload.Length ? payload[p + 1] : 0) == 0)
                {
                    type = ChunkType.FieldRefSimple;
                    p += 2;
                    if (p >= end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    refSimple = payload[p++];
                    dataLen = 4;
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c >= 0x19 && c <= 0x1D)
                {
                    type = ChunkType.DataSimple;
                    p++;
                    if (p >= end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    dataLen = payload[p++];
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen + (c == 0x19 ? 1 : 0) + 2 * (c - 0x19);
                }
                else if (c == 0x1E)
                {
                    type = ChunkType.FieldRefLong;
                    p++;
                    if (p >= end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    int refLongLen = payload[p++];
                    refLong = ByteSlice.Clamped(payload, p, refLongLen, end);
                    p += refLongLen;
                    if (p >= end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    dataLen = payload[p++];
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x1F)
                {
                    type = ChunkType.FieldRefLong;
                    p++;
                    if (p >= end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    int refLongLen = payload[p++];
                    refLong = ByteSlice.Clamped(payload, p, refLongLen, end);
                    p += refLongLen;
                    if (p + 2 > end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    dataLen = unchecked((int)CopyInt(payload, p, 2));
                    p += 2;
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x20)
                {
                    type = ChunkType.PathPush;
                    p++;
                    if (p >= end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    if (payload[p] == 0xFE)
                    {
                        p++;
                        dataLen = 8;
                    }
                    else
                    {
                        dataLen = 1;
                    }
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x23)
                {
                    type = ChunkType.DataSimple;
                    p++;
                    if (p >= end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    dataLen = payload[p++];
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x28)
                {
                    type = ChunkType.PathPush;
                    p++;
                    dataLen = 2;
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x30)
                {
                    type = ChunkType.PathPush;
                    p++;
                    dataLen = 3;
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x38)
                {
                    type = ChunkType.PathPush;
                    p++;
                    if (p >= end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    dataLen = payload[p++];
                    data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x3d || c == 0x40)
                {
                    type = ChunkType.PathPop;
                    p++;
                }
                else if (c == 0x80 || c == 0x88)
                {
                    // No-op codes that consume no payload.
                    p++;
                    continue;
                }
                else
                {
                    diagnostics.WriteLine(" **** UNRECOGNIZED CODE 0x" + c.ToString("x2") + " @ [" + p + "] *****");
                    retval = FmpError.UnrecognizedCode;
                    break;
                }
                chunks.Add(new Chunk(type, c, data, refLong, refSimple, segmentIndex));

                while (delayedPops != 0)
                {
                    chunks.Add(new Chunk(ChunkType.PathPop, 0x40));
                    delayedPops--;
                }
            }
            if (p > payload.Length)
            {
                retval = FmpError.DataExceedsSectorSize;
            }
            block.Chunks = chunks;
            return retval;
        }

        // Parses block with the v7 parser, which serves both fp7 and fmp12.
        internal static FmpError ProcessBlock(FmpFile file, Block? block)
        {
            if (block == null)
                return FmpError.BadSector;

            // BUG(port) B1: a block whose earlier parse failed after producing chunks is parsed again silently and counts as Ok.
            if (file.IsPartialParseKept(block.ThisId))
            {
                ProcessBlockV7(block, TextWriter.Null);
                return FmpError.Ok;
            }

            return ProcessBlockV7(block, file.Diagnostics);
        }

        // Builds a block from one sector's header fields and a copy of its payload.
        internal static Block NewBlockFromSector(FmpFile file, byte[] sector)
        {
            int payloadLen = file.SectorSize - file.SectorHeadLen;
            // PERF(port): reuse one payload buffer instead of a fresh one per block.
            var payload = new byte[payloadLen];
            int deleted = sector[Block.DeletedOffset];
            int level = unchecked((int)CopyInt(sector, Block.LevelOffset, 2));
            int prevId = unchecked((int)CopyInt(sector, file.PrevSectorOffset, 4));
            int nextId = unchecked((int)CopyInt(sector, file.NextSectorOffset, 4));
            Array.Copy(sector, file.SectorHeadLen, payload, 0, payloadLen);
            return new Block { Deleted = deleted, Level = level, PrevId = prevId, NextId = nextId, Payload = payload };
        }
    }
}
