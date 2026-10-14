using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;
using V = FmpReader.Tests.FmpFileReadValuesTests;

namespace FmpReader.Tests
{
    // Main writes diagnostics to Console.Error, so these tests run in the Console collection.
    [Collection("Console")]
    public class AuditWriterTests
    {
        private static string Escaped(string text)
        {
            var line = new StringBuilder();
            AuditWriter.AppendEscaped(line, text);
            return line.ToString();
        }

        // Reverses the audit escapes, independently of AuditWriter.
        internal static string Unescape(string field)
        {
            var text = new StringBuilder();
            for (int i = 0; i < field.Length; i++)
            {
                if (field[i] != '\\')
                {
                    text.Append(field[i]);
                    continue;
                }
                char next = field[++i];
                switch (next)
                {
                    case '\\': text.Append('\\'); break;
                    case 't': text.Append('\t'); break;
                    case 'n': text.Append('\n'); break;
                    case 'r': text.Append('\r'); break;
                    case '0': text.Append('\0'); break;
                    case 'x':
                        text.Append((char)int.Parse(field.Substring(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        i += 2;
                        break;
                    default: throw new FormatException(field);
                }
            }
            return text.ToString();
        }

        // Writes the audit of table 1 of file and returns its lines.
        private static string[] Audit(FmpFile file, bool compat = false)
        {
            var writer = new StringWriter();
            AuditWriter.Write(file, compat, new[] { ProgramTests.Table("T") }, writer);
            string written = writer.ToString();
            Assert.EndsWith("\n", written);
            return written.Substring(0, written.Length - 1).Split('\n');
        }

        [Theory]
        [InlineData("\\", "\\\\")]
        [InlineData("\t", "\\t")]
        [InlineData("\n", "\\n")]
        [InlineData("\r", "\\r")]
        [InlineData("\r\n", "\\r\\n")]
        [InlineData("\0", "\\0")]
        [InlineData("\u0001", "\\x01")]
        [InlineData("\u000b", "\\x0b")]
        [InlineData("\u000c", "\\x0c")]
        [InlineData("\u001d", "\\x1d")]
        [InlineData("\u001f", "\\x1f")]
        [InlineData("\u007f", "\\x7f")]
        [InlineData(" a b ", " a b ")]
        [InlineData("\\t", "\\\\t")]
        [InlineData("\u0080\u00a0\u2028\ufffd", "\u0080\u00a0\u2028\ufffd")]
        [InlineData("\U0001F600", "\U0001F600")]
        public void AppendEscapedWritesEachEscapeOfTheTable(string text, string escaped)
        {
            Assert.Equal(escaped, Escaped(text));
        }

        [Fact]
        public void EscapingRoundTripsEveryAsciiCodePointUFffdAndASupplementaryCharacter()
        {
            var samples = Enumerable.Range(0, 0x80).Select(c => ((char)c).ToString()).Concat(new[] { "\ufffd", "\U0001F600" }).ToList();
            samples.Add(string.Concat(samples));
            foreach (string sample in samples)
            {
                string escaped = Escaped(sample);
                Assert.Equal(sample, Unescape(escaped));
                Assert.DoesNotContain(escaped, c => c < 0x20 || c == 0x7F);
                Assert.Equal(sample, Unescape(Encoding.UTF8.GetString(new UTF8Encoding(false).GetBytes(escaped))));
            }
        }

        [Fact]
        public void HeaderRecordsTheTextModeNumberModeLocaleTableAndColumns()
        {
            var lines = Audit(TypedWriterTests.MappingChain());
            Assert.Equal("T\tfaithful", lines[0]);
            Assert.Equal("N\tStrict", lines[1]);
            Assert.Equal("K\tDefault\tMonthDayYear\t.\t,\t/\t:\tAM\tPM\t$\t0", lines[2]);
            Assert.Equal("D\t1\tT", lines[3]);
            Assert.Equal("L\t1\t1\tNum\tNumber\tNormal\t0\t1\t1\t0\t0\t1", lines[4]);
            Assert.Equal("L\t1\t5\tNote text\tText\tNormal\t0\t1\t1\t0\t0\t1", lines[8]);
            Assert.Equal("L\t1\t7\tMystery\tUnknown\tUnknown\t0\t1\t1\t0\t0\t1", lines[10]);
            Assert.Equal("L\t1\t8\tReps\tNumber\tNormal\t0\t1\t1\t0\t0\t3", lines[11]);
            Assert.Equal("L\t1\t9\tGlob\tNumber\tNormal\t1\t1\t0\t0\t0\t1", lines[12]);
            Assert.StartsWith("V\t", lines[13]);
        }

        [Fact]
        public void HeaderRecordsCompatTextAndFileMakerDigits()
        {
            var file = TypedWriterTests.MappingChain();
            file.FmptoolsCompatibleText = true;
            file.NumberParsing = FmpNumberParsing.FileMakerDigits;
            var lines = Audit(file, compat: true);
            Assert.Equal("T\tcompat", lines[0]);
            Assert.Equal("N\tFileMakerDigits", lines[1]);
        }

        [Fact]
        public void ValueLinesCarryRowRecordIdRepetitionTypeStatusTypedAndEscapedText()
        {
            var values = Audit(TypedWriterTests.MappingChain()).Where(l => l.StartsWith("V\t")).ToArray();
            Assert.Equal(new[]
            {
                "V\t1\t1\t1\t1\t1\tNumber\tC\t56\t56",
                "V\t1\t1\t1\t2\t1\tDate\tC\t2005-01-17\t1/17/2005",
                "V\t1\t1\t1\t3\t1\tTime\tC\t25:30:00\t25:30:00",
                "V\t1\t1\t1\t4\t1\tTimestamp\tC\t2005-01-17 17:11:52\t1/17/2005 5:11:52 PM",
                "V\t1\t1\t1\t5\t1\tText\tC\t\t  hello\\tworld",
                "V\t1\t1\t1\t6\t1\tContainer\tU\t\t1A2B",
                "V\t1\t1\t1\t7\t1\tUnknown\tU\t\tx",
                "V\t1\t1\t1\t8\t1\tNumber\tC\t1\t1",
                "V\t1\t1\t1\t8\t3\tNumber\tU\t\tx",
                "V\t1\t1\t1\t9\t1\tNumber\tC\t7\t7",
                "V\t1\t2\t4\t1\t1\tNumber\tC\t31.8750\t31.8750",
                "V\t1\t2\t4\t2\t1\tDate\tU\t\t30/02/2005",
                "V\t1\t2\t4\t3\t1\tTime\tC\t-1:00:00\t-1:00",
                "V\t1\t2\t4\t4\t1\tTimestamp\tC\t2005-01-17 17:11:52.5000000\t1/17/2005 17:11:52.5",
                "V\t1\t2\t4\t5\t1\tText\tC\t\t ",
                "V\t1\t3\t9\t1\t1\tNumber\tU\t\t12 kg",
                "V\t1\t3\t9\t2\t1\tDate\tB\t\t ",
                "V\t1\t3\t9\t3\t1\tTime\tC\t17:11:52.1230000\t5:11:52.123 PM",
                "V\t1\t3\t9\t4\t1\tTimestamp\tU\t\tnoon",
                "V\t1\t4\t10\t9\t1\tNumber\tC\t8\t8",
            }, values);
        }

        [Fact]
        public void GlobalLinesFollowTheTablesValueLinesWithRowAndRecordIdEmpty()
        {
            var lines = Audit(TypedWriterTests.GlobalsChain());
            Assert.Equal(new[]
            {
                "V\t1\t1\t1\t8\t1\tUnknown\tU\t\trecord",
                "G\t1\t\t\t1\t1\tNumber\tC\t5\t5",
                "G\t1\t\t\t1\t3\tNumber\tC\t1.50\t1.50",
                "G\t1\t\t\t2\t1\tDate\tC\t2005-01-17\t1/17/2005",
                "G\t1\t\t\t3\t1\tTime\tC\t25:30:00\t25:30:00",
                "G\t1\t\t\t4\t1\tNumber\tB\t\t ",
                "G\t1\t\t\t5\t1\tNumber\tU\t\t12 kg",
                "G\t1\t\t\t6\t1\tText\tC\t\ta\\tb",
                "G\t1\t\t\t7\t1\tContainer\tU\t\t1A2B",
            }, lines.SkipWhile(l => !l.StartsWith("V\t")).ToArray());
        }

        // Runs Main with the audit flags on a fixture and returns its G lines.
        private static List<string> AuditGlobals(string fixture, params string[] flags)
        {
            string output = ProgramTests.TempPath(".tsv");
            try
            {
                Assert.Equal(0, ProgramTests.RunMain(flags.Concat(new[] { ProgramTests.FixturePath(fixture), output }).ToArray()).Code);
                var lines = File.ReadAllText(output, Encoding.UTF8).Split('\n');
                // Every G line follows every V line, and the G lines run table by table.
                int firstGlobal = Array.FindIndex(lines, l => l.StartsWith("G\t"));
                if (firstGlobal >= 0)
                    Assert.DoesNotContain(lines.Skip(firstGlobal), l => !l.StartsWith("G\t") && l != "");
                var globals = lines.Where(l => l.StartsWith("G\t")).ToList();
                var tables = globals.Select(l => int.Parse(l.Split('\t')[1], CultureInfo.InvariantCulture)).ToList();
                Assert.Equal(tables.OrderBy(t => t), tables);
                return globals;
            }
            finally
            {
                File.Delete(output);
            }
        }

        [Fact]
        public void DynamicFieldsAuditHasOneGlobalLinePerGlobalInBothTextModes()
        {
            var expected = new[] { "G\t3\t\t\t3\t1\tNumber\tC\t1\t1", "G\t5\t\t\t4\t1\tNumber\tC\t0.47767319297417998314\t.47767319297417998314" };
            Assert.Equal(expected, AuditGlobals("fp7/Dynamic_Fields.fp7", "--audit").ToArray());
            Assert.Equal(expected, AuditGlobals("fp7/Dynamic_Fields.fp7", "--audit", "--compat").ToArray());
        }

        [Theory]
        [MemberData(nameof(ProgramTests.Fixtures), MemberType = typeof(ProgramTests))]
        public void EveryFixtureAuditHasAGlobalLinePerReadGlobalsValueAndBothModesDeliverTheSame(string fixture, int exitCode)
        {
            _ = exitCode;
            var faithful = AuditGlobals(fixture, "--audit");
            var compat = AuditGlobals(fixture, "--compat", "--audit");
            Assert.Equal(faithful.Select(l => string.Join("\t", l.Split('\t').Take(7))), compat.Select(l => string.Join("\t", l.Split('\t').Take(7))));
            using var file = FmpFile.Open(ProgramTests.FixturePath(fixture));
            Assert.Equal(file.ListTables().Sum(t => file.ReadGlobals(t).Count), faithful.Count);
            Assert.All(faithful, l => Assert.Equal(10, l.Split('\t').Length));
        }

        [Fact]
        public void FileMakerDigitsGivesXOnlyForTheStrictUnconvertedNumber()
        {
            var strict = Audit(TypedWriterTests.MappingChain());
            var file = TypedWriterTests.MappingChain();
            file.NumberParsing = FmpNumberParsing.FileMakerDigits;
            var digits = Audit(file);
            Assert.Equal(strict.Length, digits.Length);
            var changed = Enumerable.Range(0, strict.Length).Where(i => strict[i] != digits[i]).Select(i => strict[i] + " -> " + digits[i]).ToArray();
            Assert.Equal(new[] { "N\tStrict -> N\tFileMakerDigits", "V\t1\t3\t9\t1\t1\tNumber\tU\t\t12 kg -> V\t1\t3\t9\t1\t1\tNumber\tX\t12\t12 kg" }, changed);
        }

        [Fact]
        public void TypedFieldOfANumberKeepsItsScale()
        {
            var values = Audit(V.Chain((0, 0, V.Concat(
                V.PushTable(1), V.Push3, V.Push5, V.PushValue(1), new byte[] { 0x06, 0x10, 1, (byte)'N' },
                new byte[] { 0x06, 0x02, 26 }, new byte[] { 1, (byte)FmpColumnType.Number, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1 },
                V.Pop, V.Pop, V.Pop, V.Pop,
                V.Row(1, 1, V.Value(1, "12.00")), V.Row(1, 2, V.Value(1, "5")), V.Row(1, 3, V.Value(1, "1E-05"))))))
                .Where(l => l.StartsWith("V\t")).Select(l => l.Split('\t')[8]).ToArray();
            Assert.Equal(new[] { "12.00", "5", "0.00001" }, values);
        }

        // A writer whose every write fails as a full disk does.
        private sealed class FailingWriter : StringWriter
        {
            public override void Write(char value) => throw new IOException("full");
            public override void Write(string? value) => throw new IOException("full");
            public override void Write(StringBuilder? value) => throw new IOException("full");
        }

        [Fact]
        public void AWriteFailurePrintsTheErrorAndReturns1()
        {
            int code = -1;
            string stderr = ProgramTests.CaptureError(() => code = AuditWriter.WriteTo(TypedWriterTests.MappingChain(), false, new[] { ProgramTests.Table("T") }, new FailingWriter()));
            Assert.Equal(1, code);
            Assert.Equal("Error writing audit file" + Environment.NewLine, stderr);
        }

        [Fact]
        public void AnOutputThatCannotBeOpenedPrintsTheErrorAndExits1()
        {
            string dir = ProgramTests.TempPath("");
            Directory.CreateDirectory(dir);
            try
            {
                foreach (string output in new[] { "", dir, Path.Combine(dir, "missing", "a.tsv"), "bad\0name" })
                {
                    var run = ProgramTests.RunMain("--audit", ProgramTests.FixturePath("fp7/data.fp7"), output);
                    Assert.Equal(1, run.Code);
                    Assert.Equal("Error opening audit file" + Environment.NewLine, run.Error);
                }
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void ATableWithNoColumnsGetsADLineAndNoLines()
        {
            var writer = new StringWriter();
            AuditWriter.Write(V.Chain((0, 0, Array.Empty<byte>())), false, new[] { ProgramTests.Table("Empty") }, writer);
            Assert.EndsWith("D\t1\tEmpty\n", writer.ToString());
        }

        [Fact]
        public void TableAndColumnNamesAreEscaped()
        {
            var lines = Audit(V.Chain((0, 0, V.Column(1, 1, "a\tb\\c"))));
            Assert.Equal("L\t1\t1\ta\\tb\\\\c\tUnknown\tUnknown\t0\t1\t1\t0\t0\t1", lines[4]);
            var writer = new StringWriter();
            AuditWriter.Write(V.Chain((0, 0, Array.Empty<byte>())), false, new[] { ProgramTests.Table("x\ry") }, writer);
            Assert.Contains("\nD\t1\tx\\ry\n", writer.ToString());
        }

        [Theory]
        [InlineData(FmpValueStatus.Converted, 'C')]
        [InlineData(FmpValueStatus.Extracted, 'X')]
        [InlineData(FmpValueStatus.Blank, 'B')]
        [InlineData(FmpValueStatus.Unconverted, 'U')]
        public void StatusCodeMapsEachStatusToItsLetter(FmpValueStatus status, char code)
        {
            Assert.Equal(code, AuditWriter.StatusCode(status));
        }

        // Runs Main with the audit flags on a fixture and returns its V lines split into fields.
        private static List<string[]> AuditFixture(string fixture, params string[] flags)
        {
            string output = ProgramTests.TempPath(".tsv");
            try
            {
                var run = ProgramTests.RunMain(flags.Concat(new[] { ProgramTests.FixturePath(fixture), output }).ToArray());
                Assert.Equal(0, run.Code);
                var lines = File.ReadAllText(output, Encoding.UTF8).Split('\n');
                Assert.Equal("", lines[^1]);
                Assert.Equal(flags.Contains("--compat") ? "T\tcompat" : "T\tfaithful", lines[0]);
                Assert.Equal(flags.Contains("--filemaker-digits") ? "N\tFileMakerDigits" : "N\tStrict", lines[1]);
                Assert.StartsWith("K\t", lines[2]);
                var values = lines.Where(l => l.StartsWith("V\t")).Select(l => l.Split('\t')).ToList();
                Assert.All(values, v => Assert.Equal(10, v.Length));
                return values;
            }
            finally
            {
                File.Delete(output);
            }
        }

        [Theory]
        [MemberData(nameof(ProgramTests.Fixtures), MemberType = typeof(ProgramTests))]
        public void CompatAuditTextJoinsToTheTextModeBindsOfEveryValue(string fixture, int exitCode)
        {
            _ = exitCode;
            var values = AuditFixture(fixture, "--audit", "--compat");

            var expected = new List<(int, int, int, string)>();
            using (var file = FmpFile.Open(ProgramTests.FixturePath(fixture)))
            {
                file.FmptoolsCompatibleText = true;
                foreach (var table in file.ListTables())
                    Program.ReadJoinedValues(file, table, (row, column, text) =>
                    {
                        expected.Add((table.Index, row, column.Index, text));
                        return true;
                    });
            }

            var actual = new List<(int, int, int, string)>();
            int tableIndex = 0;
            var joiner = new Program.RepetitionJoiner((row, column, text) =>
            {
                actual.Add((tableIndex, row, column.Index, text));
                return true;
            });
            foreach (var v in values)
            {
                int t = int.Parse(v[1], CultureInfo.InvariantCulture);
                if (t != tableIndex)
                {
                    joiner.Flush();
                    tableIndex = t;
                }
                joiner.Add(int.Parse(v[2], CultureInfo.InvariantCulture), ProgramTests.Column(int.Parse(v[4], CultureInfo.InvariantCulture), ""),
                    int.Parse(v[5], CultureInfo.InvariantCulture), Unescape(v[9]));
            }
            joiner.Flush();
            Assert.Equal(expected, actual);
        }

        [Theory]
        [MemberData(nameof(ProgramTests.Fixtures), MemberType = typeof(ProgramTests))]
        public void FaithfulAndCompatAuditsDeliverTheSameValuesAndDigitsChangesOnlyUnconvertedNumbers(string fixture, int exitCode)
        {
            _ = exitCode;
            var faithful = AuditFixture(fixture, "--audit");
            var compat = AuditFixture(fixture, "--compat", "--audit");
            var digits = AuditFixture(fixture, "--audit", "--filemaker-digits");
            Assert.Equal(faithful.Select(v => string.Join("\t", v.Take(7))), compat.Select(v => string.Join("\t", v.Take(7))));
            Assert.Equal(faithful.Count, digits.Count);
            for (int i = 0; i < faithful.Count; i++)
            {
                if (string.Join("\t", faithful[i]) == string.Join("\t", digits[i]))
                    continue;
                Assert.Equal(faithful[i].Take(7).Concat(new[] { faithful[i][9] }), digits[i].Take(7).Concat(new[] { digits[i][9] }));
                Assert.Equal(("Number", "U", ""), (faithful[i][6], faithful[i][7], faithful[i][8]));
                Assert.Equal("X", digits[i][7]);
                Assert.NotEqual("", digits[i][8]);
            }
            Assert.All(faithful, v => Assert.NotEqual("X", v[7]));
            // Record ids are the same within a row.
            foreach (var group in faithful.GroupBy(v => (v[1], v[2])))
                Assert.Single(group.Select(v => v[3]).Distinct());
        }
    }
}
