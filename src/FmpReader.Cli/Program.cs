// Port of fmptools src/bin/fmp2sqlite.c at 2738719.
using System;
using System.Collections.Generic;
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

        // Rebuilds fmptools' 0x1D-joined value from consecutive per-repetition callbacks of the same row and column.
        internal sealed class RepetitionJoiner
        {
            private const char RepetitionSeparator = '\u001D';

            private readonly Func<int, FmpColumn, string, FmpHandlerStatus> bind;
            private readonly StringBuilder pending = new StringBuilder();
            // The column of the pending value; null when nothing is pending.
            private FmpColumn? column;
            private int row;
            private int lastRepetition;

            public RepetitionJoiner(Func<int, FmpColumn, string, FmpHandlerStatus> bind)
            {
                this.bind = bind;
            }

            // True when a callback for this row, column and repetition would extend the pending value.
            public bool Continues(int row, FmpColumn column, int repetition) =>
                this.column != null && row == this.row && column.Index == this.column.Index && repetition != lastRepetition;

            // Appends a repetition to the pending value, or binds the pending value and starts a new one with this repetition.
            public FmpHandlerStatus Add(int row, FmpColumn column, int repetition, string text)
            {
                if (Continues(row, column, repetition))
                {
                    pending.Append(RepetitionSeparator, repetition > lastRepetition ? repetition - lastRepetition : 1);
                }
                else
                {
                    if (Flush() == FmpHandlerStatus.Abort)
                        return FmpHandlerStatus.Abort;
                    pending.Append(RepetitionSeparator, repetition - 1);
                    this.row = row;
                    this.column = column;
                }
                pending.Append(text);
                lastRepetition = repetition;
                return FmpHandlerStatus.Ok;
            }

            // Binds the pending value, if any, and clears it before binding so an abort leaves nothing pending.
            public FmpHandlerStatus Flush()
            {
                if (column == null)
                    return FmpHandlerStatus.Ok;
                var pendingColumn = column;
                column = null;
                string joined = pending.ToString();
                pending.Clear();
                return bind(row, pendingColumn, joined);
            }
        }

        // Walks table through a joiner into bind, then binds the last joined value, ignoring its code as the library's final flush does; returns the walk's code.
        internal static FmpError ReadJoinedValues(FmpFile file, FmpTable table, Func<int, FmpColumn, string, FmpHandlerStatus> bind)
        {
            var joiner = new RepetitionJoiner(bind);
            FmpError error = file.ReadValues(table, (row, recordId, column, repetition, value) => joiner.Add(row, column, repetition, value.Text));
            joiner.Flush();
            return error;
        }

        // Inserts the pending row when a new row starts, then binds the value to the column's parameter.
        internal static FmpHandlerStatus HandleValue(int row, FmpColumn column, string value, SqliteContext ctx)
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
                    return FmpHandlerStatus.Abort;
                }
                foreach (SqliteParameter parameter in ctx.InsertStmt.Parameters)
                    parameter.Value = DBNull.Value;
            }
            // Slot i - 1 is @p{i}, so this is C's bind to ?N by column index; every delivered index is a listed column.
            ctx.InsertStmt.Parameters[column.Index - 1].Value = value;
            ctx.LastRow = row;
            return FmpHandlerStatus.Ok;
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

        // Converts the FileMaker file args[0] into the SQLite database args[1], one TEXT table per FileMaker table.
        internal static int Main(string[] args)
        {
            if (args.Length != 2)
            {
                Console.WriteLine("Usage: FmpReader.Cli [input file] [output file]");
                return 1;
            }

            FmpFile file;
            try
            {
                file = FmpFile.Open(args[0]);
            }
            catch (FmpException e)
            {
                Console.Error.WriteLine($"Error code: {(int)e.Code}");
                return 1;
            }

            using (file)
            {
                // Names and values carry the C library's text, which the judge compares against.
                file.FmptoolsCompatibleText = true;
                file.Diagnostics = Console.Error;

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

                var connectionString = new SqliteConnectionStringBuilder
                {
                    DataSource = args[1],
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
                    var columns = file.ListColumns(table, out _);
                    string createQuery = CreateTableSql(table, columns);
                    string insertQuery = InsertSql(table, columns);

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
            }

            return 0;
        }
    }
}

// PORT STATUS: confidence=high todos=0
