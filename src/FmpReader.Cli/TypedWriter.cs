using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;

namespace FmpReader
{
    // Builds the STRICT typed SQLite tables, the cells bound into them and the _fmp_globals table.
    internal static class TypedWriter
    {
        // The STRICT declared type of a column: TEXT for a repeating column, ANY for a number or container, TEXT otherwise.
        internal static string DeclaredType(FmpColumn column)
        {
            if (column.MaxRepetitions > 1)
                return "TEXT";
            return column.Type == FmpColumnType.Number || column.Type == FmpColumnType.Container ? "ANY" : "TEXT";
        }

        // Quotes a name as an SQL identifier, doubling every embedded quote.
        private static string Identifier(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

        // TODO(port): typed names replace spaces in column names with underscores and double embedded quotes; DESIGN is silent on it.
        // Builds `CREATE TABLE "t" ("c" ANY, ...) STRICT;` with spaces in column names replaced by underscores.
        internal static string CreateTableSql(FmpTable table, IReadOnlyList<FmpColumn> columns) =>
            $"CREATE TABLE {Identifier(table.Name)} ({string.Join(", ", columns.Select(c => $"{Identifier(c.Name.Replace(' ', '_'))} {DeclaredType(c)}"))}) STRICT;";

        // Builds the typed INSERT, where a blob parameter, the UTF-8 of a text holding U+0000, is stored as that text.
        internal static string InsertSql(FmpTable table, IReadOnlyList<FmpColumn> columns) =>
            $"INSERT INTO {Identifier(table.Name)} ({string.Join(", ", columns.Select(c => Identifier(c.Name.Replace(' ', '_'))))}) " +
            $"VALUES ({string.Join(", ", columns.Select(c => $"CASE WHEN typeof(@p{c.Index}) = 'blob' THEN CAST(@p{c.Index} AS TEXT) ELSE @p{c.Index} END"))});";

        // The parameter value for a cell: a string holding U+0000 as its UTF-8 bytes, which the typed INSERT casts back to text.
        internal static object? Bindable(object? cell) =>
            cell is string text && text.IndexOf('\0') >= 0 ? Encoding.UTF8.GetBytes(text) : cell;

        // The cell a non-repeating value is stored as: null for a blank, a long for an integral number within long, otherwise text.
        internal static object? TypedCell(FmpValue value)
        {
            if (value.Status == FmpValueStatus.Blank)
                return null;
            if (value.Type == FmpColumnType.Number && value.Number is decimal number && IsInt64(number))
                return (long)number;
            return CanonicalFormat.InvariantForm(value) ?? value.Text;
        }

        // TODO(port): a cell with more than one repetition, or a repetition above 1, is stored as the joined text of --text; of two values of one repetition the later is kept; a column without record values still opens its row; DESIGN is silent on all three.
        // Walks table into bind: joined text for a cell with repetitions, null for a column without record values, otherwise the typed cell.
        internal static FmpError ReadTypedValues(FmpFile file, FmpTable table, Func<int, FmpColumn, object?, bool> bind)
        {
            // The first value of the pending run, and whether the run is that one value at repetition 1.
            FmpValue first = default;
            bool single = false;
            var joiner = new RepetitionJoiner((row, column, text) =>
                bind(row, column, single && column.MaxRepetitions <= 1 ? TypedCell(first) : text));
            FmpError error = file.ReadValues(table, cell =>
            {
                if (!cell.Column.HasRecordValues)
                {
                    if (!joiner.Flush())
                        return false;
                    return bind(cell.Row, cell.Column, null);
                }
                if (joiner.Continues(cell.Row, cell.Column, cell.Repetition))
                {
                    single = false;
                    return joiner.Add(cell.Row, cell.Column, cell.Repetition, cell.Value.Text);
                }
                if (!joiner.Flush())
                    return false;
                first = cell.Value;
                single = cell.Repetition == 1;
                return joiner.Add(cell.Row, cell.Column, cell.Repetition, cell.Value.Text);
            });
            joiner.Flush();
            return error;
        }

        // The STRICT table holding one row per global value of every table.
        internal const string CreateGlobalsSql =
            "CREATE TABLE \"_fmp_globals\" (\"table\" TEXT, \"column\" TEXT, \"repetition\" INTEGER, \"value\" ANY) STRICT;";

        // The globals INSERT, where a blob parameter, the UTF-8 of a text holding U+0000, is stored as that text.
        internal const string InsertGlobalsSql =
            "INSERT INTO \"_fmp_globals\" (\"table\", \"column\", \"repetition\", \"value\") VALUES (" +
            "CASE WHEN typeof(@table) = 'blob' THEN CAST(@table AS TEXT) ELSE @table END, " +
            "CASE WHEN typeof(@column) = 'blob' THEN CAST(@column AS TEXT) ELSE @column END, " +
            "@repetition, " +
            "CASE WHEN typeof(@value) = 'blob' THEN CAST(@value AS TEXT) ELSE @value END);";

        // TODO(port): _fmp_globals is created after every FileMaker table, so any table that fails before it leaves it out, and a FileMaker table of that name makes its CREATE fail with exit 1; it names the column as the typed table declares it; DESIGN is silent on all three.
        // Creates _fmp_globals and inserts one row per stored repetition of every global, table by table in file order; 1 on an SQLite error.
        internal static int WriteGlobals(FmpFile file, IReadOnlyList<FmpTable> tables, SqliteConnection db)
        {
            Console.Error.WriteLine("CREATE TABLE \"_fmp_globals\"");
            try
            {
                using var create = new SqliteCommand(CreateGlobalsSql, db);
                create.ExecuteNonQuery();
            }
            catch (SqliteException e)
            {
                Console.Error.WriteLine($"Error creating SQL table: {e.Message}");
                Console.Error.WriteLine($"Statement was: {CreateGlobalsSql}");
                return 1;
            }

            using var insert = new SqliteCommand(InsertGlobalsSql, db);
            var table = insert.Parameters.Add(new SqliteParameter("@table", DBNull.Value));
            var column = insert.Parameters.Add(new SqliteParameter("@column", DBNull.Value));
            var repetition = insert.Parameters.Add(new SqliteParameter("@repetition", DBNull.Value));
            var value = insert.Parameters.Add(new SqliteParameter("@value", DBNull.Value));
            try
            {
                insert.Prepare();
            }
            catch (SqliteException e)
            {
                Console.Error.WriteLine($"Error preparing SQL statement: {e.SqliteErrorCode}");
                Console.Error.WriteLine($"Statement was: {InsertGlobalsSql}");
                return 1;
            }

            foreach (var fmpTable in tables)
            {
                // The walk's code is ignored, as the values walk's is.
                file.TryReadGlobals(fmpTable, out var globals);
                foreach (var global in globals)
                {
                    table.Value = Bindable(fmpTable.Name);
                    column.Value = Bindable(global.Column.Name.Replace(' ', '_'));
                    repetition.Value = global.Repetition;
                    value.Value = Bindable(TypedCell(global.Value)) ?? DBNull.Value;
                    try
                    {
                        insert.ExecuteNonQuery();
                    }
                    catch (SqliteException e)
                    {
                        Console.Error.WriteLine($"Error inserting data into SQLite table: {e.Message}");
                        return 1;
                    }
                }
            }
            return 0;
        }

        // True when number has no fractional part and fits long.
        private static bool IsInt64(decimal number) =>
            number >= long.MinValue && number <= long.MaxValue && decimal.Truncate(number) == number;
    }
}
