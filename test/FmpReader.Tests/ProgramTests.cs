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
        internal static FmpTable Table(string name)
        {
            var table = new FmpTable { Index = 1 };
            var bytes = Encoding.UTF8.GetBytes(name);
            table.AppendNameBytes(new ByteSlice(bytes, 0, bytes.Length));
            return table;
        }

        internal static FmpColumn Column(int index, string name)
        {
            var column = new FmpColumn { Index = index };
            var bytes = Encoding.UTF8.GetBytes(name);
            column.AppendNameBytes(new ByteSlice(bytes, 0, bytes.Length));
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

        internal static List<string> Rows(SqliteConnection db, string sql)
        {
            var rows = new List<string>();
            using var command = new SqliteCommand(sql, db);
            using var reader = command.ExecuteReader();
            while (reader.Read())
                rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "NULL" : reader.GetString(i))));
            return rows;
        }

        // Runs action with Console.Error captured and returns what it wrote.
        internal static string CaptureError(Action action)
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

        // Walks up from the test binaries to the repository root, which holds FmpReader.sln.
        internal static string RepoPath(string relative)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "FmpReader.sln")))
                dir = dir.Parent;
            Assert.NotNull(dir);
            return Path.Combine(dir!.FullName, relative);
        }

        // Every user table in creation order: its name, its columns and declared types, then each row's cells as type and hex.
        internal static List<string> Dump(string path)
        {
            var lines = new List<string>();
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            db.Open();
            foreach (var name in Rows(db, "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY rowid;"))
            {
                string literal = "'" + name.Replace("'", "''") + "'";
                lines.Add("T " + Encoding.UTF8.GetByteCount(name) + " " + name);
                lines.AddRange(Rows(db, $"SELECT hex(name) || ' ' || type FROM pragma_table_info({literal});").Select(c => "C " + c));
                var cells = Rows(db, $"SELECT name FROM pragma_table_info({literal});")
                    .Select(c => "\"" + c.Replace("\"", "\"\"") + "\"")
                    .Select(c => $"typeof({c}) || ':' || hex({c})");
                string quoted = "\"" + name.Replace("\"", "\"\"") + "\"";
                lines.AddRange(Rows(db, $"SELECT {string.Join(" || ',' || ", cells)} FROM {quoted} ORDER BY rowid;").Select(r => "R " + r));
            }
            return lines;
        }

        // Every fixture as (relative path, exit code the CLI gives it); the CLI exits 0 on every fixture because it skips the fieldless tables that make the reference exit 1 on the last four.
        // The two Standards.fmp12 goldens were regenerated after the skip began (the reference's empty outputs no longer match); the other nine are the reference's own.
        public static readonly TheoryData<string, int> Fixtures = new TheoryData<string, int>
        {
            { "fmp12/Charts.fmp12", 0 },
            { "fmp12/FMburgh_2012_11_07_Database.fmp12", 0 },
            { "fmp12/PortableCode39-2.fmp12", 0 },
            { "fmp12/Standards-unshuffled.fmp12", 0 },
            { "fmp12/Standards.fmp12", 0 },
            { "fp7/data-unshuffled.fp7", 0 },
            { "fp7/data.fp7", 0 },
            { "fp7/Dynamic_Fields.fp7", 0 },
            { "fp7/interface.fp7", 0 },
            { "fp7/OpenWaiverDayForm.fp7", 0 },
            { "fp7/Standards.fp7", 0 },
        };

        internal static string FixturePath(string fixture) => Path.Combine(AppContext.BaseDirectory, "fixtures", fixture);

        // The reference golden for a fixture, test/golden/corpus-<dir>-<stem>.sqlite.
        private static string GoldenPath(string fixture) =>
            RepoPath($"test/golden/corpus-{Path.GetDirectoryName(fixture)}-{Path.GetFileNameWithoutExtension(fixture)}.sqlite");

        internal static string TempPath(string extension) => Path.Combine(Path.GetTempPath(), "fmp-reader-" + Guid.NewGuid().ToString("N") + extension);

        // Runs Main with stdout and stderr captured; returns the exit code, stdout and stderr.
        internal static (int Code, string Out, string Error) RunMain(params string[] args)
        {
            var originalOut = Console.Out;
            var captured = new StringWriter();
            Console.SetOut(captured);
            int code = -1;
            string stderr;
            try
            {
                stderr = CaptureError(() => code = Program.Main(args));
            }
            finally
            {
                Console.SetOut(originalOut);
                SqliteConnection.ClearAllPools();
            }
            return (code, captured.ToString(), stderr);
        }

        [Theory]
        [MemberData(nameof(Fixtures))]
        public void TextModeEqualsThePhase1GoldenWithAndWithoutFileMakerDigits(string fixture, int exitCode)
        {
            string plain = TempPath(".sqlite");
            string digits = TempPath(".sqlite");
            try
            {
                var run = RunMain("--text", FixturePath(fixture), plain);
                Assert.Equal(exitCode, run.Code);
                Assert.Equal(Dump(GoldenPath(fixture)), Dump(plain));
                Assert.Equal("", run.Out);

                var withDigits = RunMain("--filemaker-digits", "--text", FixturePath(fixture), digits);
                Assert.Equal(exitCode, withDigits.Code);
                Assert.Equal(Dump(plain), Dump(digits));
                Assert.Equal(run.Error, withDigits.Error);
            }
            finally
            {
                File.Delete(plain);
                File.Delete(digits);
            }
        }

        [Theory]
        [InlineData("fmp12/Standards.fmp12", "Startup")]
        [InlineData("fmp12/Standards-unshuffled.fmp12", "Startup")]
        [InlineData("fp7/Standards.fp7", "Startup")]
        [InlineData("fp7/OpenWaiverDayForm.fp7", "OpenWaiverDayForm")]
        public void FieldlessTablesAreSkippedWithANoteAndTheRunStillSucceeds(string fixture, string fieldlessTable)
        {
            string output = TempPath(".sqlite");
            try
            {
                var run = RunMain("--text", FixturePath(fixture), output);
                Assert.Equal(0, run.Code);
                Assert.Contains($"Skipping table \"{fieldlessTable}\" (no columns)", run.Error);
                Assert.Equal(Dump(GoldenPath(fixture)), Dump(output));
            }
            finally
            {
                File.Delete(output);
            }
        }

        [Fact]
        public void UnreadableSchemaFailsTheRunInsteadOfSkippingTheTable()
        {
            // Main's ListTables reads every block, so it throws on a file with a corrupted leaf before WriteSqlite runs;
            // drive WriteSqlite directly with the tables the original file lists, which is how a consumer that listed
            // the tables before the read failed reaches the schema loop.
            string corrupted = TempPath(".fmp12");
            string output = TempPath(".sqlite");
            File.Copy(FixturePath("fmp12/Charts.fmp12"), corrupted, true);
            try
            {
                IReadOnlyList<FmpTable> tables;
                int leaf;
                int sectorSize;
                int sectorHeadLen;
                using (var original = FmpFile.Open(FixturePath("fmp12/Charts.fmp12")))
                {
                    tables = original.ListTables();
                    leaf = original.FirstLeaf()!.Value;
                    sectorSize = original.Header.SectorSize;
                    sectorHeadLen = original.Header.SectorHeadLen;
                }

                // Fail the first leaf's decode at its first payload byte, so every schema walk ends there with no columns.
                byte[] bytes = File.ReadAllBytes(corrupted);
                bytes[(long)leaf * sectorSize + sectorHeadLen] = 0x41;
                File.WriteAllBytes(corrupted, bytes);

                using var file = FmpFile.Open(corrupted);
                int code = -1;
                string stderr = CaptureError(() => code = Program.WriteSqlite(file, tables, output, false));

                Assert.Equal(1, code);
                Assert.Contains($"Error reading columns of table \"{tables[0].Name}\": error code {(int)FmpError.UnrecognizedCode}", stderr);
                Assert.DoesNotContain("Skipping table", stderr);
                Assert.Empty(Dump(output));
            }
            finally
            {
                File.Delete(corrupted);
                File.Delete(output);
            }
        }

        [Fact]
        public void TextModeOfChartsDiffersFromItsFaithfulText()
        {
            using var file = FmpFile.Open(FixturePath("fmp12/Charts.fmp12"));
            bool faithfulDiffers = false;
            foreach (var table in file.ListTables())
            {
                file.ReadValues(table, cell =>
                {
                    faithfulDiffers |= cell.Value.Text.Contains('\r') || cell.Value.Text.StartsWith(" ");
                    return true;
                });
            }
            Assert.True(faithfulDiffers);
        }

        // Splits a space-separated argument list; "" is no arguments.
        private static string[] Args(string args) => args.Length == 0 ? Array.Empty<string>() : args.Split(' ');

        [Theory]
        [InlineData("")]
        [InlineData("in")]
        [InlineData("in out extra")]
        [InlineData("--compat in out")]
        [InlineData("--text --compat in out")]
        [InlineData("--text --audit in out")]
        [InlineData("--audit --text --compat in out")]
        [InlineData("--bogus in out")]
        [InlineData("-- in out")]
        [InlineData("--text --text in out")]
        [InlineData("--audit --compat --compat in out")]
        [InlineData("--filemaker-digits --filemaker-digits in out")]
        [InlineData("--filemaker-digits")]
        [InlineData("--TEXT in out")]
        public void EveryUsageErrorPrintsTheUsageLineAndExits1WithoutOpeningAFile(string args)
        {
            string dir = TempPath("");
            Directory.CreateDirectory(dir);
            try
            {
                string[] rooted = Args(args).Select(a => a.StartsWith("--") ? a : Path.Combine(dir, a)).ToArray();
                var run = RunMain(rooted);
                Assert.Equal(1, run.Code);
                Assert.Equal(Program.Usage + Environment.NewLine, run.Out);
                Assert.Equal("", run.Error);
                Assert.Empty(Directory.GetFileSystemEntries(dir));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void UsageLineNamesEveryFlag()
        {
            Assert.Equal("Usage: FmpReader.Cli [--text | --audit [--compat]] [--filemaker-digits] [input file] [output file]", Program.Usage);
        }

        [Theory]
        [InlineData("in out", "Typed", false, false)]
        [InlineData("--text in out", "Text", false, false)]
        [InlineData("in out --text", "Text", false, false)]
        [InlineData("--text --filemaker-digits in out", "Text", false, true)]
        [InlineData("--audit in out", "Audit", false, false)]
        [InlineData("--compat --audit in out", "Audit", true, false)]
        [InlineData("--audit --compat --filemaker-digits in out", "Audit", true, true)]
        [InlineData("--filemaker-digits in out", "Typed", false, true)]
        public void ParseArgumentsReadsTheModeTheFlagsAndBothPaths(string args, string mode, bool compat, bool digits)
        {
            var parsed = Program.ParseArguments(Args(args));
            Assert.NotNull(parsed);
            Assert.Equal(mode, parsed!.Mode.ToString());
            Assert.Equal(compat, parsed.Compat);
            Assert.Equal(digits, parsed.FileMakerDigits);
            Assert.Equal("in", parsed.Input);
            Assert.Equal("out", parsed.Output);
        }

        [Fact]
        public void ASingleDashArgumentIsAPath()
        {
            var parsed = Program.ParseArguments(new[] { "-", "-x" });
            Assert.Equal("-", parsed!.Input);
            Assert.Equal("-x", parsed.Output);
        }

        [Theory]
        [InlineData("--text")]
        [InlineData("--audit")]
        [InlineData(null)]
        public void AMissingInputPrintsTheOpenErrorCodeAndExits1InEveryMode(string? flag)
        {
            string output = TempPath(".out");
            string input = TempPath(".fmp12");
            var args = flag == null ? new[] { input, output } : new[] { flag, input, output };
            var run = RunMain(args);
            Assert.Equal(1, run.Code);
            Assert.StartsWith("Error code: ", run.Error);
            Assert.Equal("", run.Out);
            Assert.False(File.Exists(output));
        }

        [Theory]
        [InlineData("--text", false)]
        [InlineData("--audit", true)]
        [InlineData(null, true)]
        public void OnlyTheModesThatOpenWithDiagnosticsWriteTheLocaleLine(string? flag, bool written)
        {
            string output = TempPath(".out");
            string input = FixturePath("fmp12/Standards.fmp12");
            var args = flag == null ? new[] { input, output } : new[] { flag, input, output };
            try
            {
                var run = RunMain(args);
                Assert.Equal(written, run.Error.Contains("No locale block in file; using default locale"));
            }
            finally
            {
                File.Delete(output);
            }
        }

        [Fact]
        public void TextModeWritesTheWalkDiagnosticsToStderr()
        {
            string input = TempPath(".fmp12");
            string output = TempPath(".sqlite");
            File.WriteAllBytes(input, FmpFileTests.LeafImage((0, 0, new byte[] { 0x41 })));
            try
            {
                var run = RunMain("--text", input, output);
                Assert.Contains(" **** UNRECOGNIZED CODE 0x41 @ [0] *****", run.Error);
                Assert.Contains("ERROR processing block, reporting partial results...", run.Error);
            }
            finally
            {
                File.Delete(input);
                File.Delete(output);
            }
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

            Assert.True(Program.HandleValue(1, columns[0], "a", ctx));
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

            Assert.True(Program.HandleValue(1, columns[0], "a", ctx));
            Assert.True(Program.HandleValue(1, columns[1], "b", ctx));
            Assert.Equal(new[] { "0" }, Rows(db, "SELECT count(*) FROM \"T\";"));
            Assert.True(Program.HandleValue(2, columns[0], "c", ctx));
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

            Assert.True(Program.HandleValue(1, columns[0], "", ctx));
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

            bool status = true;
            Assert.True(Program.HandleValue(1, columns[0], "bad", ctx));
            string stderr = CaptureError(() => status = Program.HandleValue(2, columns[0], "good", ctx));

            Assert.False(status);
            Assert.Contains("Error inserting data into SQLite table: ", stderr);
            Assert.Equal(1, ctx.LastRow);
            Assert.Equal(new[] { "0" }, Rows(db, "SELECT count(*) FROM \"T\";"));
            // No reset or clear ran, so Main's final step re-steps the same pending row (B6).
            Assert.Equal("bad", ctx.InsertStmt.Parameters[0].Value);
        }

        // A joiner that records every bound (row, column index, joined text) and answers each bind with status.
        private static RepetitionJoiner Joiner(List<(int, int, string)> bound, bool status = true) =>
            new RepetitionJoiner((row, column, text) =>
            {
                bound.Add((row, column.Index, text));
                return status;
            });

        // Reads table 1 of a one-leaf chain through the joiner, as Main does, and returns what it binds.
        private static List<(int, int, string)> Joined(params byte[][] payload)
        {
            var bound = new List<(int, int, string)>();
            var joiner = Joiner(bound);
            var file = FmpFileReadValuesTests.Chain((0, 0, FmpFileReadValuesTests.Concat(payload)));
            file.ReadValues(FmpFileReadValuesTests.Table(1), cell => joiner.Add(cell.Row, cell.Column, cell.Repetition, cell.Value.Text));
            Assert.True(joiner.Flush());
            return bound;
        }

        // Rows with gaps, a backwards repetition, a long value and two values of one repetition, in table 1 with columns A and B.
        private static FmpFile RepeatingChain(params (int Index, string Name)[] columns)
        {
            var parts = new List<byte[]>();
            foreach (var (index, name) in columns)
                parts.Add(FmpFileReadValuesTests.Column(1, index, name));
            parts.Add(FmpFileReadValuesTests.Row(1, 1, FmpFileReadValuesTests.Value(1, "a"), FmpFileReadValuesTests.Rep(1, 3, "c"), FmpFileReadValuesTests.Value(2, "b")));
            parts.Add(FmpFileReadValuesTests.Row(1, 2, FmpFileReadValuesTests.Rep(1, 3, "c"), FmpFileReadValuesTests.Rep(1, 2, "b")));
            parts.Add(FmpFileReadValuesTests.LongValue(1, 2, 2, FmpFileReadValuesTests.Segment(1, "Lo"), FmpFileReadValuesTests.Segment(2, "ng")));
            parts.Add(FmpFileReadValuesTests.Row(1, 3, FmpFileReadValuesTests.Value(1, "one"), FmpFileReadValuesTests.Value(1, "two")));
            return FmpFileReadValuesTests.Chain((0, 0, FmpFileReadValuesTests.Concat(parts.ToArray())));
        }

        // The (row, column index, text) calls phase 1 made to HandleValue for RepeatingChain, in order.
        private static readonly (int, int, string)[] Phase1Calls =
        {
            (1, 1, "a\u001D\u001Dc"), (1, 2, "b"), (2, 1, "\u001D\u001Dc\u001Db"), (2, 2, "Long"), (3, 1, "one"), (3, 1, "two"),
        };

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(3)]
        [InlineData(4)]
        [InlineData(6)]
        public void HandleValueCallsEqualPhase1sUpToAndIncludingAnAbort(int abortAt)
        {
            var calls = new List<(int, int, string)>();
            var error = Program.ReadJoinedValues(RepeatingChain((1, "A"), (2, "B")), FmpFileReadValuesTests.Table(1), (row, column, text) =>
            {
                calls.Add((row, column.Index, text));
                return calls.Count != abortAt;
            });
            // An abort on the last call comes from the joiner's final bind, after the walk has ended, and surfaces as UserAborted.
            int expected = abortAt == 0 ? Phase1Calls.Length : abortAt;
            Assert.Equal(abortAt == 0 ? FmpError.Ok : FmpError.UserAborted, error);
            Assert.Equal(Phase1Calls[..expected], calls.ToArray());
        }

        [Fact]
        public void B6InsertFailureOnARepeatingFieldAbortsTheWalkAndLeavesThePendingRowBound()
        {
            var table = Table("T");
            var columns = new[] { Column(1, "A"), Column(2, "B") };
            var ctx = Prepared("CREATE TABLE \"T\" (\"A\" TEXT CHECK (\"A\" NOT LIKE 'a%'), \"B\" TEXT);", table, columns);
            using var db = ctx.Db;
            var calls = new List<(int, int, string)>();
            FmpError error = FmpError.Ok;

            string stderr = CaptureError(() => error = Program.ReadJoinedValues(RepeatingChain((1, "A"), (2, "B")), FmpFileReadValuesTests.Table(1), (row, column, text) =>
            {
                calls.Add((row, column.Index, text));
                return Program.HandleValue(row, column, text, ctx);
            }));

            // Row 1's joined A fails the CHECK when row 2 starts, so the third call aborts and row 2's A is never bound.
            Assert.Equal(FmpError.UserAborted, error);
            Assert.Equal(Phase1Calls[..3], calls.ToArray());
            Assert.Contains("Error inserting data into SQLite table: ", stderr);
            Assert.Equal(new[] { "0" }, Rows(db, "SELECT count(*) FROM \"T\";"));
            Assert.Equal(1, ctx.LastRow);
            // Main's final step re-steps the same row 1 bindings (B6).
            Assert.Equal("a\u001D\u001Dc", ctx.InsertStmt.Parameters[0].Value);
            Assert.Equal("b", ctx.InsertStmt.Parameters[1].Value);
        }

        [Fact]
        public void JoinerFillsGapsWithEmptyRepetitions()
        {
            var bound = Joined(FmpFileReadValuesTests.Column(1, 1, "A"),
                FmpFileReadValuesTests.Row(1, 1, FmpFileReadValuesTests.Value(1, "a"), FmpFileReadValuesTests.Rep(1, 3, "c")));
            Assert.Equal(new[] { (1, 1, "a\u001D\u001Dc") }, bound.ToArray());
        }

        [Fact]
        public void JoinerStartsWithOneSeparatorPerLeadingEmptyRepetition()
        {
            Assert.Equal(new[] { (1, 1, "\u001Db") },
                Joined(FmpFileReadValuesTests.Column(1, 1, "A"), FmpFileReadValuesTests.Row(1, 1, FmpFileReadValuesTests.Rep(1, 2, "b"))).ToArray());
            Assert.Equal(new[] { (1, 1, "\u001Db") },
                Joined(FmpFileReadValuesTests.Column(1, 1, "A"), FmpFileReadValuesTests.Row(1, 1, FmpFileReadValuesTests.Segment2(1, 2, "b"))).ToArray());
        }

        [Fact]
        public void JoinerAddsOneSeparatorWhenTheRepetitionGoesBackwards()
        {
            var bound = Joined(FmpFileReadValuesTests.Column(1, 1, "A"),
                FmpFileReadValuesTests.Row(1, 1, FmpFileReadValuesTests.Rep(1, 3, "c"), FmpFileReadValuesTests.Rep(1, 2, "b")));
            Assert.Equal(new[] { (1, 1, "\u001D\u001Dc\u001Db") }, bound.ToArray());
        }

        [Fact]
        public void JoinerJoinsALongValueRepetitionToTheShortValueBeforeIt()
        {
            var bound = Joined(
                FmpFileReadValuesTests.Column(1, 1, "A"),
                FmpFileReadValuesTests.Row(1, 1, FmpFileReadValuesTests.Value(1, "a")),
                FmpFileReadValuesTests.PushTable(1), FmpFileReadValuesTests.Push5, FmpFileReadValuesTests.PushValue(1), FmpFileReadValuesTests.PushRepetition(1, 2),
                FmpFileReadValuesTests.Segment(1, "b"), FmpFileReadValuesTests.Pop, FmpFileReadValuesTests.Pop, FmpFileReadValuesTests.Pop, FmpFileReadValuesTests.Pop);
            Assert.Equal(new[] { (1, 1, "a\u001Db") }, bound.ToArray());
        }

        [Fact]
        public void JoinerBindsCompatTextOfEachRepetitionB8()
        {
            var bound = new List<(int, int, string)>();
            var joiner = Joiner(bound);
            var file = FmpFileReadValuesTests.Chain((0, 0, FmpFileReadValuesTests.Concat(
                FmpFileReadValuesTests.Column(1, 1, "A"),
                FmpFileReadValuesTests.Row(1, 1, FmpFileReadValuesTests.Rep(1, 1, " a"), FmpFileReadValuesTests.Rep(1, 3, "  c")))));
            file.FmptoolsCompatibleText = true;
            file.ReadValues(FmpFileReadValuesTests.Table(1), cell => joiner.Add(cell.Row, cell.Column, cell.Repetition, cell.Value.Text));
            joiner.Flush();
            Assert.Equal(new[] { (1, 1, "a\u001D\u001Dc") }, bound.ToArray());
        }

        [Fact]
        public void JoinerBindsASecondValueOfTheSameRepetitionSeparately()
        {
            var bound = Joined(FmpFileReadValuesTests.Column(1, 1, "A"),
                FmpFileReadValuesTests.Row(1, 1, FmpFileReadValuesTests.Value(1, "one"), FmpFileReadValuesTests.Value(1, "two"), FmpFileReadValuesTests.Rep(1, 2, "x")));
            Assert.Equal(new[] { (1, 1, "one"), (1, 1, "two\u001Dx") }, bound.ToArray());
        }

        [Fact]
        public void JoinerBindsOnANewRowOrColumnAndOnlyAtTheEndForTheLast()
        {
            var a = Column(1, "A");
            var b = Column(2, "B");
            var bound = new List<(int, int, string)>();
            var joiner = Joiner(bound);
            Assert.True(joiner.Add(1, a, 1, "x"));
            Assert.True(joiner.Add(1, a, 2, "y"));
            Assert.Empty(bound);
            Assert.True(joiner.Add(1, b, 2, "z"));
            Assert.True(joiner.Add(2, b, 1, "w"));
            Assert.Equal(new[] { (1, 1, "x\u001Dy"), (1, 2, "\u001Dz") }, bound.ToArray());
            Assert.True(joiner.Flush());
            Assert.True(joiner.Flush());
            Assert.Equal(new[] { (1, 1, "x\u001Dy"), (1, 2, "\u001Dz"), (2, 2, "w") }, bound.ToArray());
        }

        [Fact]
        public void JoinerAbortFromTheBindDropsTheNewValueAndLeavesNothingPending()
        {
            var a = Column(1, "A");
            var bound = new List<(int, int, string)>();
            var joiner = Joiner(bound, false);
            Assert.True(joiner.Add(1, a, 1, "x"));
            Assert.False(joiner.Add(2, a, 1, "y"));
            Assert.True(joiner.Flush());
            Assert.Equal(new[] { (1, 1, "x") }, bound.ToArray());
        }

        [Fact]
        public void JoinerIgnoresTypingAndBindsTheTextOfAnUnconvertedOrBlankValue()
        {
            var bound = new List<(int, int, string)>();
            var joiner = Joiner(bound);
            var value = FmpValueParser.Parse(FmpColumnType.Date, " ", FmpLocale.Default, FmpNumberParsing.Strict);
            Assert.Equal(FmpValueStatus.Blank, value.Status);
            joiner.Add(1, Column(1, "A"), 1, value.Text);
            joiner.Flush();
            Assert.Equal(new[] { (1, 1, " ") }, bound.ToArray());
        }
    }
}
