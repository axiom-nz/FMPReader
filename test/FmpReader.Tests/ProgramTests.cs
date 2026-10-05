using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;
using Xunit;

namespace FmpReader.Tests
{
    [CollectionDefinition("Console", DisableParallelization = true)]
    public class ConsoleCollection
    {
    }

    // Console.SetError is process-wide, so these tests never run beside another class.
    [Collection("Console")]
    public class ProgramTests
    {
        private static FmpTable Table(string name)
        {
            var table = new FmpTable { Index = 1 };
            Encoding.UTF8.GetBytes(name).CopyTo(table.Utf8Name, 0);
            return table;
        }

        private static FmpColumn Column(int index, string name)
        {
            var column = new FmpColumn { Index = index };
            Encoding.UTF8.GetBytes(name).CopyTo(column.Utf8Name, 0);
            return column;
        }

        // An in-memory database holding createSql, with the INSERT for columns prepared the way Main prepares it.
        private static Program.SqliteContext Prepared(string createSql, FmpTable table, IReadOnlyList<FmpColumn> columns)
        {
            var db = new SqliteConnection("Data Source=:memory:");
            db.Open();
            using (var create = new SqliteCommand(createSql, db))
                create.ExecuteNonQuery();
            var insert = new SqliteCommand(Program.InsertSql(table, columns), db);
            Program.AddParameterSlots(insert, columns);
            insert.Prepare();
            return new Program.SqliteContext(db, insert, table.Name);
        }

        private static List<string> Rows(SqliteConnection db, string sql)
        {
            var rows = new List<string>();
            using var command = new SqliteCommand(sql, db);
            using var reader = command.ExecuteReader();
            while (reader.Read())
                rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "NULL" : reader.GetString(i))));
            return rows;
        }

        // Runs action with Console.Error captured and returns what it wrote.
        private static string CaptureError(Action action)
        {
            var original = Console.Error;
            var captured = new StringWriter();
            Console.SetError(captured);
            try
            {
                action();
            }
            finally
            {
                Console.SetError(original);
            }
            return captured.ToString();
        }

        [Fact]
        public void CreateTableSqlReplacesSpacesInColumnNames()
        {
            var columns = new[] { Column(1, "A"), Column(2, "B C") };
            Assert.Equal("CREATE TABLE \"T\" (\"A\" TEXT, \"B_C\" TEXT);", Program.CreateTableSql(Table("T"), columns));
        }

        [Fact]
        public void B5CreateTableSqlWithNoColumnsIsRejectedBySqlite()
        {
            string sql = Program.CreateTableSql(Table("T"), Array.Empty<FmpColumn>());
            Assert.Equal("CREATE TABLE \"T\" ();", sql);
            using var db = new SqliteConnection("Data Source=:memory:");
            db.Open();
            using var command = new SqliteCommand(sql, db);
            Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
        }

        [Fact]
        public void CreateTableSqlPassesAQuoteInTheTableNameThrough()
        {
            var columns = new[] { Column(1, "A") };
            Assert.Equal("CREATE TABLE \"a\"b\" (\"A\" TEXT);", Program.CreateTableSql(Table("a\"b"), columns));
        }

        [Fact]
        public void InsertSqlNamesParametersByColumnIndex()
        {
            var columns = new[] { Column(1, "A"), Column(3, "C") };
            Assert.Equal("INSERT INTO \"T\" (\"A\", \"C\") VALUES (@p1, @p3);", Program.InsertSql(Table("T"), columns));
        }

        [Fact]
        public void InsertSqlReplacesSpacesInColumnNames()
        {
            var columns = new[] { Column(2, "B C") };
            Assert.Equal("INSERT INTO \"T\" (\"B_C\") VALUES (@p2);", Program.InsertSql(Table("T"), columns));
        }

        [Fact]
        public void SqliteContextStartsWithLastRowZero()
        {
            using var db = new SqliteConnection("Data Source=:memory:");
            using var command = new SqliteCommand("SELECT 1;", db);
            var ctx = new Program.SqliteContext(db, command, "T");
            Assert.Same(db, ctx.Db);
            Assert.Same(command, ctx.InsertStmt);
            Assert.Equal("T", ctx.TableName);
            Assert.Equal(0, ctx.LastRow);
        }

        [Fact]
        public void FirstValueBindsWithoutInserting()
        {
            var table = Table("T");
            var columns = new[] { Column(1, "A"), Column(2, "B") };
            var ctx = Prepared(Program.CreateTableSql(table, columns), table, columns);
            using var db = ctx.Db;

            Assert.Equal(FmpHandlerStatus.Ok, Program.HandleValue(1, columns[0], "a", ctx));
            Assert.Equal(1, ctx.LastRow);
            Assert.Equal(new[] { "0" }, Rows(db, "SELECT count(*) FROM \"T\";"));
        }

        [Fact]
        public void NewRowInsertsThePendingRowAndClearsBindings()
        {
            var table = Table("T");
            var columns = new[] { Column(1, "A"), Column(2, "B") };
            var ctx = Prepared(Program.CreateTableSql(table, columns), table, columns);
            using var db = ctx.Db;

            Assert.Equal(FmpHandlerStatus.Ok, Program.HandleValue(1, columns[0], "a", ctx));
            Assert.Equal(FmpHandlerStatus.Ok, Program.HandleValue(1, columns[1], "b", ctx));
            Assert.Equal(new[] { "0" }, Rows(db, "SELECT count(*) FROM \"T\";"));
            Assert.Equal(FmpHandlerStatus.Ok, Program.HandleValue(2, columns[0], "c", ctx));
            Assert.Equal(2, ctx.LastRow);
            Assert.Equal(new[] { "text|a|text|b" }, Rows(db, "SELECT typeof(\"A\"), \"A\", typeof(\"B\"), \"B\" FROM \"T\" ORDER BY rowid;"));

            // Main's final step after the walk.
            ctx.InsertStmt.ExecuteNonQuery();
            Assert.Equal(
                new[] { "text|a|text|b", "text|c|null|NULL" },
                Rows(db, "SELECT typeof(\"A\"), \"A\", typeof(\"B\"), \"B\" FROM \"T\" ORDER BY rowid;"));
        }

        [Fact]
        public void EmptyStringIsStoredAsTextNotNull()
        {
            var table = Table("T");
            var columns = new[] { Column(1, "A"), Column(2, "B") };
            var ctx = Prepared(Program.CreateTableSql(table, columns), table, columns);
            using var db = ctx.Db;

            Assert.Equal(FmpHandlerStatus.Ok, Program.HandleValue(1, columns[0], "", ctx));
            ctx.InsertStmt.ExecuteNonQuery();
            Assert.Equal(new[] { "text||null|NULL" }, Rows(db, "SELECT typeof(\"A\"), \"A\", typeof(\"B\"), \"B\" FROM \"T\";"));
        }

        [Fact]
        public void B6StepFailurePrintsErrorAbortsAndKeepsTheBindings()
        {
            var table = Table("T");
            var columns = new[] { Column(1, "A") };
            var ctx = Prepared("CREATE TABLE \"T\" (\"A\" TEXT CHECK (\"A\" <> 'bad'));", table, columns);
            using var db = ctx.Db;

            FmpHandlerStatus status = FmpHandlerStatus.Ok;
            Assert.Equal(FmpHandlerStatus.Ok, Program.HandleValue(1, columns[0], "bad", ctx));
            string stderr = CaptureError(() => status = Program.HandleValue(2, columns[0], "good", ctx));

            Assert.Equal(FmpHandlerStatus.Abort, status);
            Assert.Contains("Error inserting data into SQLite table: ", stderr);
            Assert.Equal(1, ctx.LastRow);
            Assert.Equal(new[] { "0" }, Rows(db, "SELECT count(*) FROM \"T\";"));
            // No reset or clear ran, so Main's final step re-steps the same pending row (B6).
            Assert.Equal("bad", ctx.InsertStmt.Parameters[0].Value);
        }

    }
}
