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
        internal static bool HandleColumnMetadata(ChunkContext chunk, FmpFile file, List<FmpColumn> columns, ref int namedCount)
        {
            if (chunk.PathLevel < 4 ||
                !chunk.PathIs(1, 3) || !chunk.PathIs(2, 5))
                return false;

            bool first;
            int key;
            if (chunk.TryGetTextPart(4, NameKey, out first))
                key = NameKey;
            else if (chunk.PathLevel == 4 && chunk.Chunk.Type == ChunkType.FieldRefSimple && chunk.Chunk.RefSimple == DefinitionKey)
                key = DefinitionKey;
            else if (chunk.TryGetTextPart(4, CommentKey, out first))
                key = CommentKey;
            else if (chunk.TryGetTextPart(4, NextSerialKey, out first))
                key = NextSerialKey;
            else
                return false;

            long columnIndex = chunk.PathValue(3);
            if (columnIndex == 0 || columnIndex > MaxIndex)
                return true;
            int index = (int)columnIndex;
            while (columns.Count < index)
                columns.Add(new FmpColumn());
            var column = columns[index - 1];

            switch (key)
            {
                case NameKey:
                    column.Utf8Name.AppendName(chunk.Chunk.Data, file.XorMask, file.FmptoolsCompatibleText, first);
                    column.Index = index;
                    if (index > namedCount)
                        namedCount = index;
                    break;
                case DefinitionKey:
                    column.Definition = chunk.Chunk.Data.ToArray();
                    break;
                case CommentKey:
                    column.Utf8Comment.AppendText(chunk.Chunk.Data, file.XorMask, first);
                    break;
                case NextSerialKey:
                    column.Utf8NextSerial.AppendText(chunk.Chunk.Data, file.XorMask, first);
                    break;
            }
            return true;
        }
    }
}
