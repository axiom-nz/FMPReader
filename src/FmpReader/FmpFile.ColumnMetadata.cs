using System.Collections.Generic;

namespace FmpReader
{
    public sealed partial class FmpFile
    {
        // The path level of a field node [128+t][3][5][c]; its metadata keys sit here or one level below.
        private const int FieldNodeLevel = 4;

        // path[1] and path[2] of a field node: the table's field catalog and its field list.
        private const int FieldCatalogNode = 3;
        private const int FieldListNode = 5;

        // The key of the field-definition record under a field node.
        private const int DefinitionKey = 2;

        // The key of the field comment under a field node.
        private const int CommentKey = 3;

        // The key of the next serial value under a field node.
        private const int NextSerialKey = 12;

        // The key of a name under a table or field node.
        private const int NameKey = 16;

        // Applies a [128+t][3][5][c] metadata chunk to its column and raises namedCount to the highest named index; false when the chunk is not column metadata.
        internal static bool HandleColumnMetadata(ChunkContext context, FmpFile file, List<FmpColumn> columns, ref int namedCount)
        {
            if (context.PathLevel < FieldNodeLevel ||
                !context.PathIs(1, FieldCatalogNode) || !context.PathIs(2, FieldListNode))
                return false;

            bool first;
            int key;
            if (context.TryGetTextPart(FieldNodeLevel, NameKey, out first))
                key = NameKey;
            else if (context is { PathLevel: FieldNodeLevel, Chunk: { Type: ChunkType.FieldRefSimple, RefSimple: DefinitionKey } })
                key = DefinitionKey;
            else if (context.TryGetTextPart(FieldNodeLevel, CommentKey, out first))
                key = CommentKey;
            else if (context.TryGetTextPart(FieldNodeLevel, NextSerialKey, out first))
                key = NextSerialKey;
            else
                return false;

            long columnIndex = context.PathValue(3);
            if (columnIndex == 0 || columnIndex > MaxIndex)
                return true;
            int index = (int)columnIndex;
            while (columns.Count < index)
                columns.Add(new FmpColumn());
            var column = columns[index - 1];

            var data = context.Chunk.Data;
            switch (key)
            {
                case NameKey:
                    column.AppendName(data, file.XorMask, file.FmptoolsCompatibleText, first);
                    column.Index = index;
                    if (index > namedCount)
                        namedCount = index;
                    break;
                case DefinitionKey:
                    column.Definition = FieldDefinition.From(data);
                    break;
                case CommentKey:
                    column.AppendComment(data, file.XorMask, first);
                    break;
                case NextSerialKey:
                    column.AppendNextSerial(data, file.XorMask, first);
                    break;
            }
            return true;
        }
    }
}
