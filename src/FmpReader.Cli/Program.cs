using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;

namespace FmpReader
{
    internal static class Program
    {
        // State shared by one table's ReadValues walk: the pending INSERT and the row it holds.
        internal sealed class SqliteContext
        {
            public readonly SqliteConnection Db;
            public readonly SqliteCommand InsertStmt;
            public readonly string TableName;
            public int LastRow;

            public SqliteContext(SqliteConnection db, SqliteCommand insertStmt, string tableName)
            {
                Db = db;
                InsertStmt = insertStmt;
                TableName = tableName;
            }
        }

        // Drops writes until Open is called, then forwards them to target; the library writes diagnostics only through WriteLine(string).
        internal sealed class GatedWriter : TextWriter
        {
            private readonly TextWriter _target;
            private bool _open;

            public GatedWriter(TextWriter target) => _target = target;

            public override Encoding Encoding => _target.Encoding;

            public void Open() => _open = true;

            public override void Write(char value)
            {
                if (_open)
                    _target.Write(value);
            }

            public override void Write(string? value)
            {
                if (_open)
                    _target.Write(value);
            }

            public override void WriteLine(string? value)
            {
                if (_open)
                    _target.WriteLine(value);
            }

            public override void Flush() => _target.Flush();
        }

        // Rebuilds fmptools' 0x1D-joined value from consecutive per-repetition callbacks of the same row and column.
        internal sealed class RepetitionJoiner
        {
            private const char RepetitionSeparator = '\u001D';

            private readonly Func<int, FmpColumn, string, bool> bind;
            private readonly StringBuilder pending = new StringBuilder();
            // The column of the pending value; null when nothing is pending.
            private FmpColumn? column;
            private int row;
            private int lastRepetition;

            public RepetitionJoiner(Func<int, FmpColumn, string, bool> bind)
            {
                this.bind = bind;
            }

            // True when a callback for this row, column and repetition would extend the pending value.
            public bool Continues(int row, FmpColumn column, int repetition) =>
                this.column != null && row == this.row && column.Index == this.column.Index && repetition != lastRepetition;

            // Appends a repetition to the pending value, or binds the pending value and starts a new one with this repetition.
            public bool Add(int row, FmpColumn column, int repetition, string text)
            {
                if (Continues(row, column, repetition))
                {
                    pending.Append(RepetitionSeparator, repetition > lastRepetition ? repetition - lastRepetition : 1);
                }
                else
                {
                    if (!Flush())
                        return false;
                    pending.Append(RepetitionSeparator, repetition - 1);
                    this.row = row;
                    this.column = column;
                }
                pending.Append(text);
                lastRepetition = repetition;
                return true;
            }

            // Binds the pending value, if any, and clears it before binding so an abort leaves nothing pending.
            public bool Flush()
            {
                if (column == null)
                    return true;
                var pendingColumn = column;
                column = null;
                string joined = pending.ToString();
                pending.Clear();
                return bind(row, pendingColumn, joined);
            }
        }

        // Walks table through a joiner into bind, then binds the last joined value, ignoring its code as the library's final flush does; returns the walk's code.
        internal static FmpError ReadJoinedValues(FmpFile file, FmpTable table, Func<int, FmpColumn, string, bool> bind)
        {
            var joiner = new RepetitionJoiner(bind);
            FmpError error = file.ReadValues(table, cell => joiner.Add(cell.Row, cell.Column, cell.Repetition, cell.Value.Text));
            joiner.Flush();
            return error;
        }

        // Inserts the pending row when a new row starts, then binds the value to the column's parameter.
        internal static bool HandleValue(int row, FmpColumn column, string value, SqliteContext ctx) =>
            HandleCell(row, column, value, ctx);

        // Inserts the pending row when a new row starts, then binds the cell, or NULL for a null cell, to the column's parameter.
        internal static bool HandleCell(int row, FmpColumn column, object? cell, SqliteContext ctx)
        {
            if (ctx.LastRow != row && ctx.LastRow > 0)
            {
                try
                {
                    // ExecuteNonQuery resets the statement after stepping it.
                    ctx.InsertStmt.ExecuteNonQuery();
                }
                catch (SqliteException e)
                {
                    Console.Error.WriteLine($"Error inserting data into SQLite table: {e.Message}");
                    return false;
                }
                foreach (SqliteParameter parameter in ctx.InsertStmt.Parameters)
                    parameter.Value = DBNull.Value;
            }
            // Slot i - 1 is @p{i}, so this is C's bind to ?N by column index; every delivered index is a listed column.
            ctx.InsertStmt.Parameters[column.Index - 1].Value = cell ?? DBNull.Value;
            ctx.LastRow = row;
            return true;
        }

        // Builds `CREATE TABLE "t" ("c" TEXT, ...);` with spaces in column names replaced by underscores.
        internal static string CreateTableSql(FmpTable table, IReadOnlyList<FmpColumn> columns) =>
            $"CREATE TABLE \"{table.Name}\" ({string.Join(", ", columns.Select(c => $"\"{c.Name.Replace(' ', '_')}\" TEXT"))});";

        // Builds `INSERT INTO "t" ("c", ...) VALUES (@pN, ...);` where N is each column's index.
        internal static string InsertSql(FmpTable table, IReadOnlyList<FmpColumn> columns) =>
            $"INSERT INTO \"{table.Name}\" ({string.Join(", ", columns.Select(c => $"\"{c.Name.Replace(' ', '_')}\""))}) " +
            $"VALUES ({string.Join(", ", columns.Select(c => $"@p{c.Index}"))});";

        // Adds slots @p1..@p{max Index}, mirroring C's ?N slots 1..N; every slot starts NULL and gaps are never named by the SQL.
        internal static void AddParameterSlots(SqliteCommand insert, IReadOnlyList<FmpColumn> columns)
        {
            int slots = columns.Select(c => c.Index).DefaultIfEmpty().Max();
            for (int i = 1; i <= slots; i++)
                insert.Parameters.Add(new SqliteParameter("@p" + i, DBNull.Value));
        }

        // The line printed to stdout for any argument error.
        internal const string Usage = "Usage: FmpReader.Cli [--text | --audit [--compat]] [--filemaker-digits] [input file] [output file]";

        // What the CLI writes: typed STRICT SQLite, fmptools' TEXT SQLite, or the audit TSV.
        internal enum CliMode
        {
            Typed,
            Text,
            Audit,
        }

        // The parsed command line.
        internal sealed class CliArguments
        {
            public CliMode Mode = CliMode.Typed;
            public bool Compat;
            public bool FileMakerDigits;
            public string Input = "";
            public string Output = "";
        }

        // TODO(port): flags may stand anywhere, each at most once, and any other argument starting with "--" is a usage error, so a path cannot start with "--"; DESIGN is silent on all three.
        // Parses the flags and the two paths; null for any usage error.
        internal static CliArguments? ParseArguments(string[] args)
        {
            var parsed = new CliArguments();
            bool text = false, audit = false;
            var paths = new List<string>(2);
            foreach (string arg in args)
            {
                switch (arg)
                {
                    case "--text":
                        if (text)
                            return null;
                        text = true;
                        break;
                    case "--audit":
                        if (audit)
                            return null;
                        audit = true;
                        break;
                    case "--compat":
                        if (parsed.Compat)
                            return null;
                        parsed.Compat = true;
                        break;
                    case "--filemaker-digits":
                        if (parsed.FileMakerDigits)
                            return null;
                        parsed.FileMakerDigits = true;
                        break;
                    default:
                        if (arg.StartsWith("--", StringComparison.Ordinal))
                            return null;
                        paths.Add(arg);
                        break;
                }
            }
            if (paths.Count != 2 || (text && audit) || (parsed.Compat && !audit))
                return null;
            parsed.Mode = text ? CliMode.Text : audit ? CliMode.Audit : CliMode.Typed;
            parsed.Input = paths[0];
            parsed.Output = paths[1];
            return parsed;
        }

        // Converts the FileMaker input file into typed SQLite, fmptools' TEXT SQLite with --text, or the audit TSV with --audit.
        internal static int Main(string[] args)
        {
            var arguments = ParseArguments(args);
            if (arguments == null)
            {
                Console.WriteLine(Usage);
                return 1;
            }

            // Names and values carry the C library's text under --text and --audit --compat, and faithful text otherwise.
            // --text opens the file exactly as phase 1 did, so --filemaker-digits has no effect there, and drops what Open writes to stderr.
            var textDiagnostics = new GatedWriter(Console.Error);
            FmpOpenOptions options = arguments.Mode == CliMode.Text ? new FmpOpenOptions { Diagnostics = textDiagnostics, FmptoolsCompatibleText = true } : new FmpOpenOptions
            {
                Diagnostics = Console.Error,
                NumberParsing = arguments.FileMakerDigits ? FmpNumberParsing.FileMakerDigits : FmpNumberParsing.Strict,
                FmptoolsCompatibleText = arguments.Compat,
            };
            FmpFile file;
            try
            {
                file = FmpFile.Open(arguments.Input, options);
            }
            catch (FmpException e)
            {
                Console.Error.WriteLine($"Error code: {(int)e.Code}");
                return 1;
            }

            using (file)
            {
                textDiagnostics.Open();

                IReadOnlyList<FmpTable> tables;
                try
                {
                    tables = file.ListTables();
                }
                catch (FmpException e)
                {
                    Console.Error.WriteLine($"Error code: {(int)e.Code}");
                    return 1;
                }

                if (arguments.Mode == CliMode.Audit)
                    return AuditWriter.WriteFile(file, arguments.Compat, tables, arguments.Output);
                return WriteSqlite(file, tables, arguments.Output, arguments.Mode == CliMode.Typed);
            }
        }

        // Writes one SQLite table per FileMaker table into output: STRICT typed tables followed by _fmp_globals when typed, fmptools' TEXT tables otherwise.
        internal static int WriteSqlite(FmpFile file, IReadOnlyList<FmpTable> tables, string output, bool typed)
        {
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = output,
                Mode = SqliteOpenMode.ReadWriteCreate,
            }.ToString();
            using var db = new SqliteConnection(connectionString);
            try
            {
                db.Open();
            }
            catch (SqliteException)
            {
                Console.Error.WriteLine("Error opening SQLite file");
                return 1;
            }

            try
            {
                using var pragma = new SqliteCommand("PRAGMA journal_mode = OFF;", db);
                pragma.ExecuteNonQuery();
            }
            catch (SqliteException)
            {
                Console.Error.WriteLine("Error setting journal_mode = OFF");
                return 1;
            }

            try
            {
                using var pragma = new SqliteCommand("PRAGMA synchronous = 0;", db);
                pragma.ExecuteNonQuery();
            }
            catch (SqliteException)
            {
                Console.Error.WriteLine("Error setting synchronous = 0");
                return 1;
            }

            // PERF(port): one transaction per table would be faster, but the reference autocommits every INSERT and the partial outputs depend on it.
            foreach (var table in tables)
            {
                file.TryListColumns(table, out var columns);
                string createQuery = typed ? TypedWriter.CreateTableSql(table, columns) : CreateTableSql(table, columns);
                string insertQuery = typed ? TypedWriter.InsertSql(table, columns) : InsertSql(table, columns);

                Console.Error.WriteLine($"CREATE TABLE \"{table.Name}\"");
                // BUG(port) B5: a table with no columns gives `CREATE TABLE "x" ();`, which SQLite rejects, so the CLI exits 1 with the earlier tables written.
                try
                {
                    using var create = new SqliteCommand(createQuery, db);
                    create.ExecuteNonQuery();
                }
                catch (SqliteException e)
                {
                    Console.Error.WriteLine($"Error creating SQL table: {e.Message}");
                    Console.Error.WriteLine($"Statement was: {createQuery}");
                    return 1;
                }

                using var insert = new SqliteCommand(insertQuery, db);
                AddParameterSlots(insert, columns);
                try
                {
                    insert.Prepare();
                }
                catch (SqliteException e)
                {
                    Console.Error.WriteLine($"Error preparing SQL statement: {e.SqliteErrorCode}");
                    Console.Error.WriteLine($"Statement was: {insertQuery}");
                    return 1;
                }

                var ctx = new SqliteContext(db, insert, table.Name);
                // BUG(port) B6: the walk's code is ignored, and the pending row is inserted whenever LastRow != 0, even after an abort.
                if (typed)
                    TypedWriter.ReadTypedValues(file, table, (row, column, cell) => HandleCell(row, column, TypedWriter.Bindable(cell), ctx));
                else
                    ReadJoinedValues(file, table, (row, column, value) => HandleValue(row, column, value, ctx));
                if (ctx.LastRow != 0)
                {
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

            return typed ? TypedWriter.WriteGlobals(file, tables, db) : 0;
        }
    }
}
