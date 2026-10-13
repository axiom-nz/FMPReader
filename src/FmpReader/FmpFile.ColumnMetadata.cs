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

        // The columns a walk collects from a table's [128+t][3][5][c] field nodes, with the highest named index.
        internal sealed class ColumnSet
        {
            private readonly byte _xorMask;
            private readonly bool _compat;

            public ColumnSet(FmpFile file)
            {
                _xorMask = file.XorMask;
                _compat = file.FmptoolsCompatibleText;
            }

            // Indexed by column index - 1; padded with unnamed columns up to the highest index a metadata chunk names.
            public List<FmpColumn> Items { get; } = new List<FmpColumn>();

            // The highest named column index.
            public int NamedCount { get; private set; }

            // Applies a [128+t][3][5][c] metadata chunk to its column and raises NamedCount to the highest named index; false when the chunk is not column metadata.
            public bool Apply(ChunkContext context)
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
                while (Items.Count < index)
                    Items.Add(new FmpColumn());
                var column = Items[index - 1];

                var data = context.Chunk.Data;
                switch (key)
                {
                    case NameKey:
                        column.AppendName(data, _xorMask, _compat, first);
                        column.Index = index;
                        if (index > NamedCount)
                            NamedCount = index;
                        break;
                    case DefinitionKey:
                        column.Definition = FieldDefinition.From(data);
                        break;
                    case CommentKey:
                        column.AppendComment(data, _xorMask, first);
                        break;
                    case NextSerialKey:
                        column.AppendNextSerial(data, _xorMask, first);
                        break;
                }
                return true;
            }
        }
    }
}
