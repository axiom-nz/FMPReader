// FmpReader phase 2; no fmptools counterpart.
using System;
using System.Collections.Generic;

namespace FmpReader
{
    public sealed partial class FmpFile
    {
        // The key of the field-definition record under a field node.
        private const int DefinitionKey = 2;

        // The key of the field comment under a field node.
        private const int CommentKey = 3;

        // The key of the next serial value under a field node.
        private const int NextSerialKey = 12;

        // The key of the field name under a field node.
        private const int NameKey = 16;

        // Applies a [128+t][3][5][c] metadata chunk to its column and raises namedCount to the highest named index; false when the chunk is not column metadata.
        internal static bool HandleColumnMetadata(Chunk chunk, FmpFile file, List<FmpColumn> columns, ref int namedCount)
        {
            if (chunk.PathLevel < 4 ||
                !PathIs(Internal.PathAt(chunk, 1), 3) || !PathIs(Internal.PathAt(chunk, 2), 5))
                return false;

            bool first;
            int key;
            if (NameChunk(chunk, 4, NameKey, out first))
                key = NameKey;
            else if (chunk.PathLevel == 4 && chunk.Type == ChunkType.FieldRefSimple && chunk.RefSimple == DefinitionKey)
                key = DefinitionKey;
            else if (NameChunk(chunk, 4, CommentKey, out first))
                key = CommentKey;
            else if (NameChunk(chunk, 4, NextSerialKey, out first))
                key = NextSerialKey;
            else
                return false;

            long columnIndex = PathValue(Internal.PathAt(chunk, 3));
            if (columnIndex == 0 || columnIndex > Internal.FmpMaxIndex)
                return true;
            int index = (int)columnIndex;
            Internal.EnsureCount(columns, index, () => new FmpColumn());
            var column = columns[index - 1];

            switch (key)
            {
                case NameKey:
                    file.AppendName(chunk, first, ref column.Utf8Name, ref column.Utf8NameUsed);
                    column.Index = index;
                    if (index > namedCount)
                        namedCount = index;
                    break;
                case DefinitionKey:
                    column.Definition = chunk.Data.ToArray();
                    break;
                case CommentKey:
                    AppendText(file, chunk, first, ref column.Utf8Comment, ref column.CommentUsed);
                    break;
                case NextSerialKey:
                    AppendText(file, chunk, first, ref column.Utf8NextSerial, ref column.NextSerialUsed);
                    break;
            }
            return true;
        }

        // Decodes chunk.Data faithfully into buf whatever the text mode, replacing its text when first, else appending; the buffer grows so nothing is truncated.
        private static void AppendText(FmpFile file, Chunk chunk, bool first, ref byte[]? buf, ref int used)
        {
            if (first)
                used = 0;
            long dstLen = 4L * chunk.Data.Length + 1;
            long need = used + dstLen;
            if (buf == null || buf.Length < need)
                Array.Resize(ref buf, GrownLength(need));
            used += Convert(file.XorMask, buf, used, (int)dstLen, chunk.Data, false);
        }
    }
}

// PORT STATUS: confidence=high todos=0
