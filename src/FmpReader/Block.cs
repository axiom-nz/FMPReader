using System;
using System.Collections.Generic;
using System.IO;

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

    internal sealed class Chunk
    {
        public ByteSlice RefLong;
        public ByteSlice Data;
        public ChunkType Type;
        // The file's live path list, shared by every chunk of the walk.
        public List<ByteSlice?>? Path;
        // Depth of the path when this chunk was handled; int where C wraps a byte (DEV-007).
        public int PathLevel;
        public byte VersionNum;
        public byte Code;
        public ushort SegmentIndex;
        public ushort RefSimple;

        // Decodes path entry level; 0 when level is outside 0..PathLevel-1.
        internal long PathValue(int level) => FmpFile.PathValue(PathAt(level));

        // The byte length of path entry level; 0 when level is outside 0..PathLevel-1.
        internal int PathLength(int level) => PathAt(level)?.Length ?? 0;

        internal bool PathIs(int level, long value) => FmpFile.PathIs(PathAt(level), value);

        private ByteSlice? PathAt(int level) => level < 0 || level >= PathLevel ? null : Path![level];
    }

    internal enum ChunkStatus
    {
        Next,
        Done,
        Abort,
    }

    internal delegate ChunkStatus ChunkHandler(Chunk chunk);

    internal sealed class Block
    {
        public int Deleted;
        public int Level;
        public int Id;
        public int NextId;
        public int PrevId;
        public int ThisId;
        // Parsed chunks; null until the block is first parsed.
        public List<Chunk>? Chunks;
        public byte[] Payload = System.Array.Empty<byte>();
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
                var chunk = new Chunk();
                chunk.Code = c;
                if ((c & 0xC0) == 0xC0)
                {
                    c &= 0x3F;
                    delayedPops++;
                    chunk.Code = c;
                }
                if (c == 0x00)
                {
                    chunk.Type = ChunkType.DataSimple;
                    p++;
                    if (p >= end || payload[p] == 0x00)
                    {
                        // done
                        break;
                    }
                    dataLen = c + 1;
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c <= 0x05)
                {
                    chunk.Type = ChunkType.FieldRefSimple;
                    p++;
                    if (p >= end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    chunk.RefSimple = payload[p++];
                    dataLen = (c == 0x01 ? 1 : 0) + 2 * (c - 0x01);
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x06)
                {
                    chunk.Type = ChunkType.FieldRefSimple;
                    p++;
                    if (p + 2 > end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    chunk.RefSimple = payload[p++];
                    dataLen = payload[p++];
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x07)
                {
                    chunk.Type = ChunkType.DataSegment;
                    p++;
                    if (p + 3 > end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    chunk.SegmentIndex = payload[p++];
                    dataLen = unchecked((int)CopyInt(payload, p, 2));
                    p += 2;
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x08)
                {
                    chunk.Type = ChunkType.DataSimple;
                    p++;
                    dataLen = 2;
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x0E && (p + 1 < payload.Length ? payload[p + 1] : 0) == 0xFF)
                {
                    chunk.Type = ChunkType.DataSimple;
                    p++;
                    dataLen = 6;
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c <= 0x0D)
                {
                    chunk.Type = ChunkType.FieldRefSimple;
                    p++;
                    if (p + 2 > end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    chunk.RefSimple = unchecked((ushort)CopyPathInt(payload, p, 2));
                    p += 2;
                    dataLen = (c == 0x09 ? 1 : 0) + 2 * (c - 0x09);
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x0E)
                {
                    chunk.Type = ChunkType.FieldRefSimple;
                    p++;
                    if (p + 3 > end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    chunk.RefSimple = unchecked((ushort)CopyPathInt(payload, p, 2));
                    p += 2;
                    dataLen = payload[p++];
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x0F)
                {
                    chunk.Type = ChunkType.DataSegment;
                    p++;
                    if (p + 4 > end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    chunk.SegmentIndex = unchecked((ushort)CopyPathInt(payload, p, 2));
                    p += 2;
                    dataLen = unchecked((int)CopyInt(payload, p, 2));
                    p += 2;
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x10)
                {
                    chunk.Type = ChunkType.DataSimple;
                    p++;
                    dataLen = 3;
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c >= 0x11 && c <= 0x15)
                {
                    chunk.Type = ChunkType.DataSimple;
                    p++;
                    dataLen = 3 + (c == 0x11 ? 1 : 0) + 2 * (c - 0x11);
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x16)
                {
                    chunk.Type = ChunkType.FieldRefLong;
                    p++;
                    chunk.RefLong = ByteSlice.Clamped(payload, p, 3, end);
                    p += 3;
                    if (p >= end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    dataLen = payload[p++];
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x17)
                {
                    chunk.Type = ChunkType.FieldRefLong;
                    p++;
                    chunk.RefLong = ByteSlice.Clamped(payload, p, 3, end);
                    p += 3;
                    if (p + 2 > end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    dataLen = unchecked((int)CopyInt(payload, p, 2));
                    p += 2;
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x18)
                {
                    // Length-prefixed key with no trailing value; the 0x18-0x1F family carries a variable-length key.
                    chunk.Type = ChunkType.DataSimple;
                    p++;
                    if (p >= end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    dataLen = payload[p++];
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x1B && (p + 1 < payload.Length ? payload[p + 1] : 0) == 0)
                {
                    chunk.Type = ChunkType.FieldRefSimple;
                    p += 2;
                    if (p >= end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    chunk.RefSimple = payload[p++];
                    dataLen = 4;
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c >= 0x19 && c <= 0x1D)
                {
                    chunk.Type = ChunkType.DataSimple;
                    p++;
                    if (p >= end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    dataLen = payload[p++];
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen + (c == 0x19 ? 1 : 0) + 2 * (c - 0x19);
                }
                else if (c == 0x1E)
                {
                    chunk.Type = ChunkType.FieldRefLong;
                    p++;
                    if (p >= end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    int refLongLen = payload[p++];
                    chunk.RefLong = ByteSlice.Clamped(payload, p, refLongLen, end);
                    p += refLongLen;
                    if (p >= end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    dataLen = payload[p++];
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x1F)
                {
                    chunk.Type = ChunkType.FieldRefLong;
                    p++;
                    if (p >= end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    int refLongLen = payload[p++];
                    chunk.RefLong = ByteSlice.Clamped(payload, p, refLongLen, end);
                    p += refLongLen;
                    if (p + 2 > end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    dataLen = unchecked((int)CopyInt(payload, p, 2));
                    p += 2;
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x20)
                {
                    chunk.Type = ChunkType.PathPush;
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
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x23)
                {
                    chunk.Type = ChunkType.DataSimple;
                    p++;
                    if (p >= end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    dataLen = payload[p++];
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x28)
                {
                    chunk.Type = ChunkType.PathPush;
                    p++;
                    dataLen = 2;
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x30)
                {
                    chunk.Type = ChunkType.PathPush;
                    p++;
                    dataLen = 3;
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x38)
                {
                    chunk.Type = ChunkType.PathPush;
                    p++;
                    if (p >= end)
                    {
                        retval = FmpError.DataExceedsSectorSize;
                        break;
                    }
                    dataLen = payload[p++];
                    chunk.Data = ByteSlice.Clamped(payload, p, dataLen, end);
                    p += dataLen;
                }
                else if (c == 0x3d || c == 0x40)
                {
                    chunk.Type = ChunkType.PathPop;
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
                chunks.Add(chunk);

                while (delayedPops != 0)
                {
                    chunks.Add(new Chunk { Type = ChunkType.PathPop, Code = 0x40 });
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

        // Builds a block from one sector; errorCode is only written on failure, and no failure remains for HBAM7 sectors.
        internal static Block? NewBlockFromSector(FmpFile file, byte[] sector, ref FmpError errorCode)
        {
            int payloadLen = file.SectorSize - file.SectorHeadLen;
            // PERF(port): reuse one payload buffer instead of a fresh one per block.
            var block = new Block { Payload = new byte[payloadLen] };
            block.Deleted = sector[0];
            block.Level = unchecked((int)CopyInt(sector, 12, 2));
            block.PrevId = unchecked((int)CopyInt(sector, file.PrevSectorOffset, 4));
            block.NextId = unchecked((int)CopyInt(sector, file.NextSectorOffset, 4));
            Array.Copy(sector, file.SectorHeadLen, block.Payload, 0, payloadLen);
            return block;
        }
    }
}
