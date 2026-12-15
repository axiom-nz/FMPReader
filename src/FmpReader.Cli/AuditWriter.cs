using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FmpReader
{
    // Writes the audit TSV: a header block, then one line per delivered value in callback order and one per global.
    internal static class AuditWriter
    {
        private static readonly string[] TypeNames = { "Unknown", "Text", "Number", "Date", "Time", "Timestamp", "Container" };

        // Writes the audit of tables into the file at path, its T line naming compat or faithful text; 1 when the file cannot be created.
        internal static int WriteFile(FmpFile file, bool compat, IReadOnlyList<FmpTable> tables, string path)
        {
            StreamWriter writer;
            try
            {
                writer = new StreamWriter(path, false, new UTF8Encoding(false), 1 << 16);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException)
            {
                Console.Error.WriteLine("Error opening audit file");
                return 1;
            }
            return WriteTo(file, compat, tables, writer);
        }

        // Writes the audit of tables into writer and disposes it; 1 when a write or the final flush fails.
        internal static int WriteTo(FmpFile file, bool compat, IReadOnlyList<FmpTable> tables, TextWriter writer)
        {
            try
            {
                using (writer)
                    Write(file, compat, tables, writer);
            }
            catch (IOException)
            {
                Console.Error.WriteLine("Error writing audit file");
                return 1;
            }
            return 0;
        }

        // TODO(port): the header lines (T, N, K, D, L), their field order and encodings, a table with no columns written as a D line alone, and the ignored walk code are not fixed by DESIGN.
        // Writes the T, N and K lines, a D line and its L lines per table, then a V line per delivered value of every table, then a G line per global of every table.
        internal static void Write(FmpFile file, bool compat, IReadOnlyList<FmpTable> tables, TextWriter writer)
        {
            var line = new StringBuilder(256);
            writer.Write(compat ? "T\tcompat\n" : "T\tfaithful\n");
            writer.Write(file.NumberParsing == FmpNumberParsing.FileMakerDigits ? "N\tFileMakerDigits\n" : "N\tStrict\n");
            AppendLocale(line, file.Locale, file.LocaleSource);
            writer.Write(line);

            foreach (var table in tables)
            {
                line.Clear().Append("D\t").Append(table.Index).Append('\t');
                AppendEscaped(line, table.Name);
                writer.Write(line.Append('\n'));
                file.TryListColumns(table, out var columns);
                foreach (var column in columns)
                {
                    AppendColumn(line.Clear(), table, column);
                    writer.Write(line);
                }
            }

            foreach (var table in tables)
            {
                int tableIndex = table.Index;
                file.ReadValues(table, cell =>
                {
                    line.Clear().Append("V\t").Append(tableIndex).Append('\t').Append(cell.Row).Append('\t').Append(cell.RecordId).Append('\t');
                    AppendValue(line, cell.Column, cell.Repetition, cell.Value);
                    writer.Write(line);
                    return true;
                });
            }

            // TODO(port): G lines follow every table's V lines, table by table, with row and record_id empty and the V line's other fields; DESIGN fixes only kind and the empty record_id.
            foreach (var table in tables)
            {
                file.TryReadGlobals(table, out var globals);
                foreach (var global in globals)
                {
                    line.Clear().Append("G\t").Append(table.Index).Append("\t\t\t");
                    AppendValue(line, global.Column, global.Repetition, global.Value);
                    writer.Write(line);
                }
            }
        }

        // Appends the column index, repetition, type, status, typed and text fields of a V or G line, then its LF.
        private static void AppendValue(StringBuilder line, FmpColumn column, int repetition, FmpValue value)
        {
            line.Append(column.Index).Append('\t').Append(repetition).Append('\t').Append(TypeName(value.Type)).Append('\t')
                .Append(StatusCode(value.Status)).Append('\t');
            // TODO(port): the typed field is empty for a Text column, so DESIGN's non-empty check on converted lines cannot hold there.
            if (value.Type != FmpColumnType.Text)
                CanonicalFormat.AppendInvariantForm(line, value);
            line.Append('\t');
            AppendEscaped(line, value.Text);
            line.Append('\n');
        }

        // Appends text with backslash, tab, LF, CR, NUL, the other C0 controls and DEL escaped.
        internal static void AppendEscaped(StringBuilder line, string text)
        {
            foreach (char c in text)
            {
                switch (c)
                {
                    case '\\':
                        line.Append("\\\\");
                        break;
                    case '\t':
                        line.Append("\\t");
                        break;
                    case '\n':
                        line.Append("\\n");
                        break;
                    case '\r':
                        line.Append("\\r");
                        break;
                    case '\0':
                        line.Append("\\0");
                        break;
                    default:
                        if (c < 0x20 || c == 0x7F)
                            line.Append("\\x").Append(((int)c).ToString("x2", CultureInfo.InvariantCulture));
                        else
                            line.Append(c);
                        break;
                }
            }
        }

        // The status letter: C, X, B or U.
        internal static char StatusCode(FmpValueStatus status)
        {
            switch (status)
            {
                case FmpValueStatus.Converted:
                    return 'C';
                case FmpValueStatus.Extracted:
                    return 'X';
                case FmpValueStatus.Blank:
                    return 'B';
                default:
                    return 'U';
            }
        }

        private static string TypeName(FmpColumnType type) =>
            (uint)type < (uint)TypeNames.Length ? TypeNames[(int)type] : ((int)type).ToString(CultureInfo.InvariantCulture);

        // Appends the K line: source, date order, the four separators, AM, PM, currency and language code.
        private static void AppendLocale(StringBuilder line, FmpLocale locale, FmpLocaleSource source)
        {
            line.Append("K\t").Append(source.ToString()).Append('\t').Append(locale.DateOrder.ToString()).Append('\t');
            AppendEscaped(line, locale.DecimalSeparator.ToString());
            line.Append('\t');
            AppendEscaped(line, locale.ThousandsSeparator.ToString());
            line.Append('\t');
            AppendEscaped(line, locale.DateSeparator.ToString());
            line.Append('\t');
            AppendEscaped(line, locale.TimeSeparator.ToString());
            line.Append('\t');
            AppendEscaped(line, locale.AmDesignator);
            line.Append('\t');
            AppendEscaped(line, locale.PmDesignator);
            line.Append('\t');
            AppendEscaped(line, locale.CurrencySymbol);
            line.Append('\t').Append(locale.LanguageCode).Append('\n');
        }

        // Appends the L line: table and column index, name, type, kind, the four flags as 0 or 1, auto-enter bits and repetitions.
        private static void AppendColumn(StringBuilder line, FmpTable table, FmpColumn column)
        {
            line.Append("L\t").Append(table.Index).Append('\t').Append(column.Index).Append('\t');
            AppendEscaped(line, column.Name);
            line.Append('\t').Append(TypeName(column.Type)).Append('\t').Append(column.Kind.ToString())
                .Append('\t').Append(column.IsGlobal ? '1' : '0')
                .Append('\t').Append(column.IsStored ? '1' : '0')
                .Append('\t').Append(column.HasRecordValues ? '1' : '0')
                .Append('\t').Append(column.IsIndexed ? '1' : '0')
                .Append('\t').Append((int)column.AutoEnter)
                .Append('\t').Append(column.MaxRepetitions).Append('\n');
        }
    }
}
