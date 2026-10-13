using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;
using Xunit;
using G = FmpReader.Tests.FmpFileReadGlobalsTests;
using V = FmpReader.Tests.FmpFileReadValuesTests;

namespace FmpReader.Tests
{
    // Main and WriteSqlite write progress to Console.Error, so these tests run in the Console collection.
    [Collection("Console")]
    public class TypedWriterTests
    {
        // The metadata node [128 + 1][3][5][c] with an inline name and a key 2 definition of type, storage flags and repetitions.
        private static byte[] TypedColumn(int c, string name, FmpColumnType type, int flags = 0, int repetitions = 1)
        {
            var definition = new byte[26];
            definition[0] = 1;
            definition[1] = (byte)type;
            definition[9] = (byte)flags;
            definition[24] = (byte)(repetitions >> 8);
            definition[25] = (byte)repetitions;
            return V.Concat(V.PushTable(1), V.Push3, V.Push5, V.PushValue(c),
                new byte[] { 0x06, 0x10, (byte)name.Length }, Encoding.ASCII.GetBytes(name),
                new byte[] { 0x06, 0x02, 26 }, definition, V.Pop, V.Pop, V.Pop, V.Pop);
        }

        // Table 1 with one column per row of the typed mapping, and four records whose keys skip.
        internal static FmpFile MappingChain() => V.Chain((0, 0, V.Concat(
            TypedColumn(1, "Num", FmpColumnType.Number),
            TypedColumn(2, "Day", FmpColumnType.Date),
            TypedColumn(3, "Clock", FmpColumnType.Time),
            TypedColumn(4, "Stamp", FmpColumnType.Timestamp),
            TypedColumn(5, "Note text", FmpColumnType.Text),
            TypedColumn(6, "Pic", FmpColumnType.Container),
            V.Column(1, 7, "Mystery"),
            TypedColumn(8, "Reps", FmpColumnType.Number, repetitions: 3),
            TypedColumn(9, "Glob", FmpColumnType.Number, flags: 0x01),
            V.Row(1, 1, V.Value(1, "56"), V.Value(2, "1/17/2005"), V.Value(3, "25:30:00"), V.Value(4, "1/17/2005 5:11:52 PM"),
                V.Value(5, "  hello\tworld"), V.Value(6, "1A2B"), V.Value(7, "x"), V.Rep(8, 1, "1"), V.Rep(8, 3, "x"), V.Value(9, "7")),
            V.Row(1, 4, V.Value(1, "31.8750"), V.Value(2, "30/02/2005"), V.Value(3, "-1:00"), V.Value(4, "1/17/2005 17:11:52.5"), V.Value(5, " ")),
            V.Row(1, 9, V.Value(1, "12 kg"), V.Value(2, " "), V.Value(3, "5:11:52.123 PM"), V.Value(4, "noon")),
            V.Row(1, 10, V.Value(9, "8")))));

        // Runs WriteSqlite in typed mode over MappingChain into a temporary file and returns each row as typeof:value cells.
        private static (List<string> Rows, List<string> Columns, string Sql) WriteMapping(FmpNumberParsing numberParsing)
        {
            var file = MappingChain();
            file.NumberParsing = numberParsing;
            string output = ProgramTests.TempPath(".sqlite");
            try
            {
                int code = -1;
                ProgramTests.CaptureError(() => code = Program.WriteSqlite(file, new[] { ProgramTests.Table("T") }, output, true));
                Assert.Equal(0, code);
                using var db = new SqliteConnection($"Data Source={output};Pooling=False");
                db.Open();
                var names = ProgramTests.Rows(db, "SELECT name FROM pragma_table_info('T');");
                string cells = string.Join(" || '|' || ", names.Select(n => $"typeof(\"{n}\") || ':' || coalesce(\"{n}\", 'NULL')"));
                return (ProgramTests.Rows(db, $"SELECT {cells} FROM \"T\" ORDER BY rowid;"),
                    ProgramTests.Rows(db, "SELECT name || ' ' || type FROM pragma_table_info('T');"),
                    ProgramTests.Rows(db, "SELECT sql FROM sqlite_master WHERE name = 'T';").Single());
            }
            finally
            {
                File.Delete(output);
            }
        }

        [Fact]
        public void TypedTableDeclaresEachColumnByTheMappingAndIsStrict()
        {
            var written = WriteMapping(FmpNumberParsing.Strict);
            Assert.Equal(
                new[] { "Num ANY", "Day TEXT", "Clock TEXT", "Stamp TEXT", "Note_text TEXT", "Pic ANY", "Mystery TEXT", "Reps TEXT", "Glob ANY" },
                written.Columns);
            Assert.EndsWith(") STRICT", written.Sql);
        }

        [Fact]
        public void TypedRowsStoreEachRowOfTheMappingWithItsStorageClass()
        {
            var written = WriteMapping(FmpNumberParsing.Strict);
            Assert.Equal(new[]
            {
                "integer:56|text:2005-01-17|text:25:30:00|text:2005-01-17 17:11:52|text:  hello\tworld|text:1A2B|text:x|text:1\u001D\u001Dx|null:NULL",
                "text:31.8750|text:30/02/2005|text:-1:00:00|text:2005-01-17 17:11:52.5000000|text: |null:NULL|null:NULL|null:NULL|null:NULL",
                "text:12 kg|null:NULL|text:17:11:52.1230000|text:noon|null:NULL|null:NULL|null:NULL|null:NULL|null:NULL",
                "null:NULL|null:NULL|null:NULL|null:NULL|null:NULL|null:NULL|null:NULL|null:NULL|null:NULL",
            }, written.Rows);
        }

        [Fact]
        public void FileMakerDigitsChangesOnlyTheStrictUnconvertedNumber()
        {
            var strict = WriteMapping(FmpNumberParsing.Strict).Rows;
            var digits = WriteMapping(FmpNumberParsing.FileMakerDigits).Rows;
            Assert.Equal(strict.Count, digits.Count);
            var changed = new List<string>();
            for (int r = 0; r < strict.Count; r++)
            {
                string[] a = strict[r].Split('|'), b = digits[r].Split('|');
                for (int c = 0; c < a.Length; c++)
                {
                    if (a[c] != b[c])
                        changed.Add($"{r + 1}.{c + 1} {a[c]} -> {b[c]}");
                }
            }
            Assert.Equal(new[] { "3.1 text:12 kg -> integer:12" }, changed);
        }

        [Theory]
        [InlineData("56", "integer", "56")]
        [InlineData("007", "integer", "7")]
        [InlineData("5.0", "integer", "5")]
        [InlineData("-0", "integer", "0")]
        [InlineData("1.5E3", "integer", "1500")]
        [InlineData("9223372036854775807", "integer", "9223372036854775807")]
        [InlineData("-9223372036854775808", "integer", "-9223372036854775808")]
        [InlineData("9223372036854775808", "text", "9223372036854775808")]
        [InlineData("-9223372036854775809", "text", "-9223372036854775809")]
        [InlineData("31.8750", "text", "31.8750")]
        [InlineData(".57999999999999996", "text", "0.57999999999999996")]
        [InlineData("202.3618870571564257", "text", "202.3618870571564257")]
        [InlineData("1E-05", "text", "0.00001")]
        [InlineData("-.5", "text", "-0.5")]
        [InlineData("$1,234.50", "text", "1234.50")]
        [InlineData("12 kg", "text", "12 kg")]
        [InlineData("1,5", "text", "1,5")]
        [InlineData("123456789012345678901234567890", "text", "123456789012345678901234567890")]
        [InlineData(" ", "null", "")]
        [InlineData("\t\r\n", "null", "")]
        public void NumberCellIsAnIntegerWithinLongOtherwiseTextAndNeverReal(string text, string storage, string stored)
        {
            object? cell = TypedWriter.TypedCell(FmpValueParser.Parse(FmpColumnType.Number, text, FmpLocale.Default, FmpNumberParsing.Strict));
            Assert.Equal(storage, StorageClass(cell));
            Assert.Equal(stored, cell?.ToString() ?? "");
        }

        // The SQLite storage class an ANY column gives the cell, read back from a STRICT table.
        private static string StorageClass(object? cell)
        {
            using var db = new SqliteConnection("Data Source=:memory:");
            db.Open();
            using (var create = new SqliteCommand("CREATE TABLE t (v ANY) STRICT;", db))
                create.ExecuteNonQuery();
            using (var insert = new SqliteCommand("INSERT INTO t VALUES (@v);", db))
            {
                insert.Parameters.AddWithValue("@v", cell ?? DBNull.Value);
                insert.ExecuteNonQuery();
            }
            return ProgramTests.Rows(db, "SELECT typeof(v) FROM t;").Single();
        }

        [Theory]
        [InlineData(FmpColumnType.Date, "1/2/0001", "0001-01-02")]
        [InlineData(FmpColumnType.Date, "01/17/2005", "2005-01-17")]
        [InlineData(FmpColumnType.Date, "12/31/4000", "4000-12-31")]
        [InlineData(FmpColumnType.Timestamp, "1/17/2005", "2005-01-17 00:00:00")]
        [InlineData(FmpColumnType.Timestamp, "1/17/2005 12:00 AM", "2005-01-17 00:00:00")]
        [InlineData(FmpColumnType.Timestamp, "1/17/2005 23:59:59.999999", "2005-01-17 23:59:59.9999990")]
        [InlineData(FmpColumnType.Timestamp, "1/17/2005 0:00:00.000001", "2005-01-17 00:00:00.0000010")]
        [InlineData(FmpColumnType.Time, "0:05", "0:05:00")]
        [InlineData(FmpColumnType.Time, "12:00 AM", "0:00:00")]
        [InlineData(FmpColumnType.Time, "5:11 PM", "17:11:00")]
        [InlineData(FmpColumnType.Time, "100:00:01.5", "100:00:01.5000000")]
        [InlineData(FmpColumnType.Time, "-0:00:00.000001", "-0:00:00.0000010")]
        [InlineData(FmpColumnType.Time, "-1:02:03", "-1:02:03")]
        [InlineData(FmpColumnType.Time, "256204778:48:05.477580", "256204778:48:05.4775800")]
        [InlineData(FmpColumnType.Time, "-256204778:48:05.477580", "-256204778:48:05.4775800")]
        public void DateTimeAndTimestampCellsUseTheInvariantForms(FmpColumnType type, string text, string expected)
        {
            var value = FmpValueParser.Parse(type, text, FmpLocale.Default, FmpNumberParsing.Strict);
            Assert.Equal(FmpValueStatus.Converted, value.Status);
            Assert.Equal(expected, TypedWriter.TypedCell(value));
            Assert.Equal(expected, TypedWriter.InvariantForm(value));
        }

        [Theory]
        [InlineData(FmpColumnType.Text, "  a\tb")]
        [InlineData(FmpColumnType.Text, " ")]
        [InlineData(FmpColumnType.Container, "1A2B")]
        [InlineData(FmpColumnType.Unknown, "5")]
        [InlineData(FmpColumnType.Date, "17/01/05")]
        [InlineData(FmpColumnType.Time, "5")]
        [InlineData(FmpColumnType.Timestamp, "noon")]
        public void TextContainerUnknownAndUnconvertedCellsKeepTheirTextAndHaveNoInvariantForm(FmpColumnType type, string text)
        {
            var value = FmpValueParser.Parse(type, text, FmpLocale.Default, FmpNumberParsing.Strict);
            Assert.Equal(text, TypedWriter.TypedCell(value));
            Assert.Null(TypedWriter.InvariantForm(value));
        }

        [Fact]
        public void ExtractedNumberIsStoredExactlyAsAConvertedOne()
        {
            var extracted = FmpValueParser.Parse(FmpColumnType.Number, "abc12", FmpLocale.Default, FmpNumberParsing.FileMakerDigits);
            Assert.Equal(FmpValueStatus.Extracted, extracted.Status);
            Assert.Equal(12L, TypedWriter.TypedCell(extracted));
            var fraction = FmpValueParser.Parse(FmpColumnType.Number, "1.2.3", FmpLocale.Default, FmpNumberParsing.FileMakerDigits);
            Assert.Equal("1.23", TypedWriter.TypedCell(fraction));
            Assert.Equal("1.23", TypedWriter.InvariantForm(fraction));
        }

        [Theory]
        [InlineData(FmpColumnType.Number, 1, "ANY")]
        [InlineData(FmpColumnType.Container, 1, "ANY")]
        [InlineData(FmpColumnType.Text, 1, "TEXT")]
        [InlineData(FmpColumnType.Date, 1, "TEXT")]
        [InlineData(FmpColumnType.Time, 1, "TEXT")]
        [InlineData(FmpColumnType.Timestamp, 1, "TEXT")]
        [InlineData(FmpColumnType.Unknown, 1, "TEXT")]
        [InlineData(FmpColumnType.Number, 2, "TEXT")]
        [InlineData(FmpColumnType.Container, 500, "TEXT")]
        public void DeclaredTypeFollowsTheColumnTypeAndRepetitions(FmpColumnType type, int repetitions, string declared)
        {
            var column = ProgramTests.Column(1, "A");
            if (type != FmpColumnType.Unknown)
            {
                var record = new byte[26];
                record[0] = 1;
                record[1] = (byte)type;
                record[24] = (byte)(repetitions >> 8);
                record[25] = (byte)repetitions;
                column.Definition = FieldDefinition.From(new ByteSlice(record, 0, record.Length));
            }
            Assert.Equal(declared, TypedWriter.DeclaredType(column));
        }

        [Fact]
        public void CreateTableSqlIsStrictWithUnderscoredNames()
        {
            var columns = new[] { ProgramTests.Column(1, "A"), ProgramTests.Column(2, "B C") };
            Assert.Equal("CREATE TABLE \"T\" (\"A\" TEXT, \"B_C\" TEXT) STRICT;", TypedWriter.CreateTableSql(ProgramTests.Table("T"), columns));
        }

        [Fact]
        public void B5TypedCreateTableSqlWithNoColumnsIsRejectedBySqlite()
        {
            string sql = TypedWriter.CreateTableSql(ProgramTests.Table("T"), Array.Empty<FmpColumn>());
            Assert.Equal("CREATE TABLE \"T\" () STRICT;", sql);
            using var db = new SqliteConnection("Data Source=:memory:");
            db.Open();
            using var command = new SqliteCommand(sql, db);
            Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
        }

        [Fact]
        public void ReadTypedValuesBindsAPendingRepetitionJoinBeforeTheNextNonRepeatingCell()
        {
            var file = V.Chain((0, 0, V.Concat(
                TypedColumn(1, "N", FmpColumnType.Number),
                TypedColumn(2, "R", FmpColumnType.Text, repetitions: 2),
                V.Row(1, 1, V.Value(1, "1"), V.Rep(2, 2, "b"), V.Value(1, "2"), V.Rep(2, 1, "a")))));
            var bound = new List<(int, int, object?)>();
            FmpError error = TypedWriter.ReadTypedValues(file, V.Table(1), (row, column, cell) =>
            {
                bound.Add((row, column.Index, cell));
                return FmpHandlerStatus.Ok;
            });
            Assert.Equal(FmpError.Ok, error);
            // The second complete value of field 1 starts row 2, as phase 1 counts rows.
            Assert.Equal(new (int, int, object?)[] { (1, 1, 1L), (1, 2, "\u001Db"), (2, 1, 2L), (2, 2, "a") }, bound.ToArray());
        }

        [Fact]
        public void HandleCellKeepsTheLastBindOfAColumnInARowAndBindsNullAsNull()
        {
            var table = ProgramTests.Table("T");
            var columns = new[] { ProgramTests.Column(1, "A"), ProgramTests.Column(2, "B") };
            using var db = new SqliteConnection("Data Source=:memory:");
            db.Open();
            using (var create = new SqliteCommand(TypedWriter.CreateTableSql(table, columns), db))
                create.ExecuteNonQuery();
            using var insert = new SqliteCommand(Program.InsertSql(table, columns), db);
            Program.AddParameterSlots(insert, columns);
            insert.Prepare();
            var ctx = new Program.SqliteContext(db, insert, table.Name);

            Assert.Equal(FmpHandlerStatus.Ok, Program.HandleCell(1, columns[0], "first", ctx));
            Assert.Equal(FmpHandlerStatus.Ok, Program.HandleCell(1, columns[0], "second", ctx));
            Assert.Equal(FmpHandlerStatus.Ok, Program.HandleCell(1, columns[1], null, ctx));
            insert.ExecuteNonQuery();
            Assert.Equal(new[] { "text|second|null" }, ProgramTests.Rows(db, "SELECT typeof(\"A\"), \"A\", typeof(\"B\") FROM \"T\";"));
        }

        // A column with no key 2 and a one-repetition number, each given repetitions, beside a repeating column without record values.
        private static FmpFile StrayRepetitionChain() => V.Chain((0, 0, V.Concat(
            V.Column(1, 1, "U"),
            TypedColumn(2, "N", FmpColumnType.Number),
            TypedColumn(3, "RG", FmpColumnType.Number, flags: 0x01, repetitions: 3),
            V.Row(1, 1, V.Rep(1, 1, "a"), V.Rep(1, 2, "b"), V.Rep(2, 2, "5"), V.Rep(3, 1, "1"), V.Rep(3, 2, "2")),
            V.Row(1, 2, V.Rep(1, 3, "c"), V.Value(2, "7")))));

        [Fact]
        public void ARepetitionAboveOneInAOneRepetitionColumnIsStoredAsTheTextModeJoin()
        {
            var bound = new List<(int, int, object?)>();
            Assert.Equal(FmpError.Ok, TypedWriter.ReadTypedValues(StrayRepetitionChain(), V.Table(1), (row, column, cell) =>
            {
                bound.Add((row, column.Index, cell));
                return FmpHandlerStatus.Ok;
            }));
            Assert.Equal(new (int, int, object?)[]
            {
                (1, 1, "a\u001Db"), (1, 2, "\u001D5"), (1, 3, null), (1, 3, null), (2, 1, "\u001D\u001Dc"), (2, 2, 7L),
            }, bound.ToArray());

            var joined = new List<(int, int, string)>();
            Program.ReadJoinedValues(StrayRepetitionChain(), V.Table(1), (row, column, text) =>
            {
                joined.Add((row, column.Index, text));
                return FmpHandlerStatus.Ok;
            });
            Assert.Equal((1, 1, "a\u001Db"), joined[0]);
            Assert.Equal((1, 2, "\u001D5"), joined[1]);
            Assert.Equal((2, 1, "\u001D\u001Dc"), joined[3]);
        }

        [Fact]
        public void StrayRepetitionsAreTextInTheirTableAndARepeatingColumnWithoutRecordValuesIsNullAndText()
        {
            string output = ProgramTests.TempPath(".sqlite");
            try
            {
                int code = -1;
                ProgramTests.CaptureError(() => code = Program.WriteSqlite(StrayRepetitionChain(), new[] { ProgramTests.Table("T") }, output, true));
                Assert.Equal(0, code);
                using var db = new SqliteConnection($"Data Source={output};Pooling=False");
                db.Open();
                Assert.Equal(new[] { "U TEXT", "N ANY", "RG TEXT" }, ProgramTests.Rows(db, "SELECT name || ' ' || type FROM pragma_table_info('T');"));
                Assert.Equal(new[] { "text|a\u001Db|text|\u001D5|null", "text|\u001D\u001Dc|integer|7|null" },
                    ProgramTests.Rows(db, "SELECT typeof(U), U, typeof(N), N, typeof(RG) FROM T ORDER BY rowid;"));
            }
            finally
            {
                File.Delete(output);
            }
        }

        [Theory]
        [InlineData(600, "a", 10, "b")]
        [InlineData(300, "\u00E9", 300, "\u00E9")]
        [InlineData(513, "\u20AC", 1, "\U0001F600")]
        [InlineData(1, "a", 0, "")]
        public void TextHoldingNulIsStoredWholeAsTextInTextAndAnyColumns(int before, string head, int after, string tail)
        {
            string text = string.Concat(Enumerable.Repeat(head, before)) + "\0" + string.Concat(Enumerable.Repeat(tail, after));
            var table = ProgramTests.Table("T \"q\"");
            var columns = new[] { ProgramTests.Column(1, "A"), ProgramTests.Column(2, "B") };
            var record = new byte[26];
            record[0] = 1;
            record[1] = (byte)FmpColumnType.Number;
            record[25] = 1;
            columns[1].Definition = FieldDefinition.From(new ByteSlice(record, 0, record.Length));
            using var db = new SqliteConnection("Data Source=:memory:");
            db.Open();
            using (var create = new SqliteCommand(TypedWriter.CreateTableSql(table, columns), db))
                create.ExecuteNonQuery();
            using var insert = new SqliteCommand(TypedWriter.InsertSql(table, columns), db);
            Program.AddParameterSlots(insert, columns);
            insert.Prepare();
            var ctx = new Program.SqliteContext(db, insert, table.Name);
            Program.HandleCell(1, columns[0], TypedWriter.Bindable(text), ctx);
            Program.HandleCell(1, columns[1], TypedWriter.Bindable(text), ctx);
            insert.ExecuteNonQuery();

            int bytes = Encoding.UTF8.GetByteCount(text);
            string hex = Convert.ToHexString(Encoding.UTF8.GetBytes(text));
            Assert.Equal(new[] { $"text|{bytes}|{hex}|text|{bytes}|{hex}" },
                ProgramTests.Rows(db, "SELECT typeof(A), length(CAST(A AS BLOB)), hex(A), typeof(B), length(CAST(B AS BLOB)), hex(B) FROM \"T \"\"q\"\"\";"));
            using var read = new SqliteCommand("SELECT A, B FROM \"T \"\"q\"\"\";", db);
            using var reader = read.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal(text, reader.GetString(0));
            Assert.Equal(text, reader.GetString(1));
        }

        [Fact]
        public void TypedInsertKeepsIntegersTextAndNullAsBound()
        {
            var table = ProgramTests.Table("T");
            var columns = new[] { ProgramTests.Column(1, "A") };
            var record = new byte[26];
            record[0] = 1;
            record[1] = (byte)FmpColumnType.Number;
            record[25] = 1;
            columns[0].Definition = FieldDefinition.From(new ByteSlice(record, 0, record.Length));
            using var db = new SqliteConnection("Data Source=:memory:");
            db.Open();
            using (var create = new SqliteCommand(TypedWriter.CreateTableSql(table, columns), db))
                create.ExecuteNonQuery();
            using var insert = new SqliteCommand(TypedWriter.InsertSql(table, columns), db);
            Program.AddParameterSlots(insert, columns);
            insert.Prepare();
            var ctx = new Program.SqliteContext(db, insert, table.Name);
            Program.HandleCell(1, columns[0], TypedWriter.Bindable(12L), ctx);
            Program.HandleCell(2, columns[0], TypedWriter.Bindable("0012"), ctx);
            Program.HandleCell(3, columns[0], TypedWriter.Bindable(null), ctx);
            insert.ExecuteNonQuery();
            Assert.Equal(new[] { "integer|12", "text|0012", "null|" }, ProgramTests.Rows(db, "SELECT typeof(A), coalesce(A, '') FROM T ORDER BY rowid;"));
        }

        [Fact]
        public void TypedSqlDoublesQuotesInNames()
        {
            var columns = new[] { ProgramTests.Column(1, "a\"b c") };
            var table = ProgramTests.Table("t\"x");
            Assert.Equal("CREATE TABLE \"t\"\"x\" (\"a\"\"b_c\" TEXT) STRICT;", TypedWriter.CreateTableSql(table, columns));
            Assert.Equal("INSERT INTO \"t\"\"x\" (\"a\"\"b_c\") VALUES (CASE WHEN typeof(@p1) = 'blob' THEN CAST(@p1 AS TEXT) ELSE @p1 END);",
                TypedWriter.InsertSql(table, columns));
            using var db = new SqliteConnection("Data Source=:memory:");
            db.Open();
            using var create = new SqliteCommand(TypedWriter.CreateTableSql(table, columns), db);
            create.ExecuteNonQuery();
            Assert.Equal(new[] { "a\"b_c" }, ProgramTests.Rows(db, "SELECT name FROM pragma_table_info('t\"x');"));
        }

        [Theory]
        [InlineData("12.00", "12.00", 12L)]
        [InlineData("5.0", "5.0", 5L)]
        [InlineData("1.5E3", "1500", 1500L)]
        public void InvariantFormKeepsTheScaleWhileTheCellIsAnInteger(string text, string form, long cell)
        {
            var value = FmpValueParser.Parse(FmpColumnType.Number, text, FmpLocale.Default, FmpNumberParsing.Strict);
            Assert.Equal(form, TypedWriter.InvariantForm(value));
            Assert.Equal(cell, TypedWriter.TypedCell(value));
        }

        [Theory]
        [InlineData("0")]
        [InlineData("0.000")]
        [InlineData("-0.5")]
        [InlineData("-12.3400")]
        [InlineData(".57999999999999996")]
        [InlineData(".47767319297417998314")]
        [InlineData("18446744073709551615")]
        [InlineData("18446744073709551616")]
        [InlineData("1.8446744073709551615")]
        [InlineData("-1.8446744073709551616")]
        [InlineData("79228162514264337593543950335")]
        [InlineData("0.0000000000000000000000000001")]
        [InlineData("1E-28")]
        public void InvariantFormOfANumberEqualsDecimalToStringInvariant(string text)
        {
            var value = FmpValueParser.Parse(FmpColumnType.Number, text, FmpLocale.Default, FmpNumberParsing.Strict);
            Assert.Equal(FmpValueStatus.Converted, value.Status);
            Assert.Equal(value.Number!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), TypedWriter.InvariantForm(value));
        }

        [Fact]
        public void ReadTypedValuesStopsOnAnAbortFromTheBind()
        {
            var bound = new List<int>();
            FmpError error = TypedWriter.ReadTypedValues(MappingChain(), V.Table(1), (row, column, cell) =>
            {
                bound.Add(column.Index);
                return bound.Count == 3 ? FmpHandlerStatus.Abort : FmpHandlerStatus.Ok;
            });
            Assert.Equal(FmpError.UserAborted, error);
            Assert.Equal(new[] { 1, 2, 3 }, bound.ToArray());
        }

        // Every _fmp_globals row of the SQLite file at path as table|column|repetition|typeof:value, in rowid order.
        private static List<string> GlobalsRows(string path)
        {
            using var db = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
            db.Open();
            return ProgramTests.Rows(db,
                "SELECT \"table\" || '|' || \"column\" || '|' || typeof(\"repetition\") || ':' || \"repetition\" || '|' || typeof(\"value\") || ':' || coalesce(\"value\", 'NULL') " +
                "FROM \"_fmp_globals\" ORDER BY rowid;");
        }

        [Fact]
        public void TypedModeOfDynamicFieldsWritesOneGlobalsRowPerGlobalAfterTheTables()
        {
            string output = ProgramTests.TempPath(".sqlite");
            try
            {
                var run = ProgramTests.RunMain(ProgramTests.FixturePath("fp7/Dynamic_Fields.fp7"), output);
                Assert.Equal(0, run.Code);
                Assert.EndsWith("CREATE TABLE \"Field_Values\"" + Environment.NewLine + "CREATE TABLE \"_fmp_globals\"" + Environment.NewLine, run.Error);
                Assert.Equal(new[] { "Field_Cluster_Join|gRefreshBit|integer:1|integer:1", "Field_Values|gTrigger|integer:1|text:0.47767319297417998314" },
                    GlobalsRows(output).ToArray());
                using var db = new SqliteConnection($"Data Source={output};Mode=ReadOnly;Pooling=False");
                db.Open();
                Assert.Equal(new[] { "table TEXT", "column TEXT", "repetition INTEGER", "value ANY" },
                    ProgramTests.Rows(db, "SELECT name || ' ' || type FROM pragma_table_info('_fmp_globals');").ToArray());
                Assert.Equal("_fmp_globals", ProgramTests.Rows(db, "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY rowid;").Last());
            }
            finally
            {
                File.Delete(output);
            }
        }

        // Table 1 with a global of each typed mapping row, a repeating one, a container in the long form and a column name with a space.
        internal static FmpFile GlobalsChain() => V.Chain((0, 0, V.Concat(
            G.GlobalColumn(1, 1, "Num", FmpColumnType.Number, repetitions: 3),
            G.GlobalColumn(1, 2, "Day", FmpColumnType.Date),
            G.GlobalColumn(1, 3, "Clock", FmpColumnType.Time),
            G.GlobalColumn(1, 4, "Blank", FmpColumnType.Number),
            G.GlobalColumn(1, 5, "Odd", FmpColumnType.Number),
            G.GlobalColumn(1, 6, "Note text"),
            G.GlobalColumn(1, 7, "Pic", FmpColumnType.Container),
            V.Column(1, 8, "Plain"),
            V.Row(1, 1, V.Value(8, "record")),
            G.Globals(1, V.Value(1, "5"), V.Rep(1, 3, "1.50"), V.Value(2, "1/17/2005"), V.Value(3, "25:30:00"), V.Value(4, " "), V.Value(5, "12 kg"), V.Value(6, "a\tb")),
            G.LongGlobal(1, V.PushValue(7), G.Key0(0, 0, 0, 4, 0, 0, 0, 3), V.Value(1, "1A2B")))));

        [Theory]
        [InlineData(FmpNumberParsing.Strict, "T|Odd|integer:1|text:12 kg")]
        [InlineData(FmpNumberParsing.FileMakerDigits, "T|Odd|integer:1|integer:12")]
        public void GlobalsRowsUseTheTypedMappingWithOneRowPerRepetition(FmpNumberParsing numberParsing, string odd)
        {
            var file = GlobalsChain();
            file.NumberParsing = numberParsing;
            string output = ProgramTests.TempPath(".sqlite");
            try
            {
                int code = -1;
                ProgramTests.CaptureError(() => code = Program.WriteSqlite(file, new[] { ProgramTests.Table("T") }, output, true));
                Assert.Equal(0, code);
                Assert.Equal(new[]
                {
                    "T|Num|integer:1|integer:5", "T|Num|integer:3|text:1.50", "T|Day|integer:1|text:2005-01-17", "T|Clock|integer:1|text:25:30:00",
                    "T|Blank|integer:1|null:NULL", odd, "T|Note_text|integer:1|text:a\tb", "T|Pic|integer:1|text:1A2B",
                }, GlobalsRows(output).ToArray());
            }
            finally
            {
                File.Delete(output);
            }
        }

        [Fact]
        public void TextModeWritesNoGlobalsTable()
        {
            string output = ProgramTests.TempPath(".sqlite");
            try
            {
                int code = -1;
                ProgramTests.CaptureError(() => code = Program.WriteSqlite(GlobalsChain(), new[] { ProgramTests.Table("T") }, output, false));
                Assert.Equal(0, code);
                using var db = new SqliteConnection($"Data Source={output};Mode=ReadOnly;Pooling=False");
                db.Open();
                Assert.Equal(new[] { "T" }, ProgramTests.Rows(db, "SELECT name FROM sqlite_master WHERE type = 'table';").ToArray());
            }
            finally
            {
                File.Delete(output);
            }
        }

        [Fact]
        public void AGlobalHoldingNulIsStoredWholeAsText()
        {
            string tail = "\0" + new string('c', 100);
            var file = V.Chain((0, 0, V.Concat(
                G.GlobalColumn(1, 1, "Long"),
                G.LongGlobal(1, V.PushValue(1), V.Segment(1, new string('a', 250)), V.Segment(2, new string('b', 250)), V.Segment(3, tail)))));
            string text = new string('a', 250) + new string('b', 250) + tail;
            string output = ProgramTests.TempPath(".sqlite");
            try
            {
                int code = -1;
                ProgramTests.CaptureError(() => code = Program.WriteSqlite(file, new[] { ProgramTests.Table("T") }, output, true));
                Assert.Equal(0, code);
                using var db = new SqliteConnection($"Data Source={output};Mode=ReadOnly;Pooling=False");
                db.Open();
                Assert.Equal(new[] { $"text|{text.Length}" },
                    ProgramTests.Rows(db, "SELECT typeof(\"value\"), length(CAST(\"value\" AS BLOB)) FROM \"_fmp_globals\";").ToArray());
                using var read = new SqliteCommand("SELECT \"value\" FROM \"_fmp_globals\";", db);
                Assert.Equal(text, (string?)read.ExecuteScalar());
            }
            finally
            {
                File.Delete(output);
            }
        }

        [Fact]
        public void AFileMakerTableNamedFmpGlobalsMakesTheGlobalsCreateFailWithExit1AfterItsRows()
        {
            string output = ProgramTests.TempPath(".sqlite");
            try
            {
                int code = -1;
                string error = ProgramTests.CaptureError(() => code = Program.WriteSqlite(GlobalsChain(), new[] { ProgramTests.Table("_FMP_Globals") }, output, true));
                Assert.Equal(1, code);
                Assert.Contains("CREATE TABLE \"_fmp_globals\"" + Environment.NewLine + "Error creating SQL table: ", error);
                Assert.EndsWith("Statement was: " + TypedWriter.CreateGlobalsSql + Environment.NewLine, error);
                using var db = new SqliteConnection($"Data Source={output};Mode=ReadOnly;Pooling=False");
                db.Open();
                Assert.Equal(new[] { "record" }, ProgramTests.Rows(db, "SELECT \"Plain\" FROM \"_FMP_Globals\";").ToArray());
            }
            finally
            {
                File.Delete(output);
            }
        }

        [Theory]
        [MemberData(nameof(ProgramTests.Fixtures), MemberType = typeof(ProgramTests))]
        public void TypedModeIsStrictOnEveryFixtureNameAndNoCellIsRealOrBlob(string fixture, int exitCode)
        {
            string output = ProgramTests.TempPath(".sqlite");
            try
            {
                var run = ProgramTests.RunMain(ProgramTests.FixturePath(fixture), output);
                Assert.Equal(exitCode, run.Code);
                // A ref-fails fixture fails only at its table with no columns (B5).
                if (exitCode != 0)
                    Assert.EndsWith("() STRICT;" + Environment.NewLine, run.Error);

                using var file = FmpFile.Open(ProgramTests.FixturePath(fixture));
                var tables = file.ListTables();
                using var db = new SqliteConnection($"Data Source={output};Mode=ReadOnly;Pooling=False");
                db.Open();
                var created = ProgramTests.Rows(db, "SELECT name || '|' || sql FROM sqlite_master WHERE type = 'table' ORDER BY rowid;");
                // A completed run ends with _fmp_globals; a B5 stop never reaches it.
                if (exitCode == 0)
                {
                    Assert.Equal("_fmp_globals|" + TypedWriter.CreateGlobalsSql.TrimEnd(';'), created[^1]);
                    created.RemoveAt(created.Count - 1);
                }
                int expected = exitCode == 0 ? tables.Count : tables.TakeWhile(t => file.ListColumns(t, out _).Count > 0).Count();
                Assert.Equal(expected, created.Count);
                for (int t = 0; t < created.Count; t++)
                {
                    var table = tables[t];
                    Assert.Equal(table.Name + "|" + TypedWriter.CreateTableSql(table, file.ListColumns(table, out _)).TrimEnd(';'), created[t]);
                    var columns = file.ListColumns(table, out _);
                    string quoted = "\"" + table.Name.Replace("\"", "\"\"") + "\"";
                    foreach (var column in columns)
                    {
                        string name = "\"" + column.Name.Replace(' ', '_').Replace("\"", "\"\"") + "\"";
                        var classes = ProgramTests.Rows(db, $"SELECT DISTINCT typeof({name}) FROM {quoted};");
                        string[] allowed = !column.HasRecordValues ? new[] { "null" }
                            : TypedWriter.DeclaredType(column) == "ANY" ? new[] { "integer", "text", "null" }
                            : new[] { "text", "null" };
                        Assert.All(classes, c => Assert.Contains(c, allowed));
                    }
                }
            }
            finally
            {
                File.Delete(output);
            }
        }
    }
}
