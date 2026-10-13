// Differential harness: opens FMP_TABLES_IN with FmpFile.Open and dumps ListTables (ListColumns at FMP_TABLES_LEVEL 2, ReadValues at 3) to FMP_TABLES_OUT.
using System;
using System.IO;
using System.Text;
using Xunit;

namespace FmpReader.Tests
{
    public class TablesDumpHarness
    {
        [Fact]
        public void DumpTables()
        {
            var input = Environment.GetEnvironmentVariable("FMP_TABLES_IN");
            var output = Environment.GetEnvironmentVariable("FMP_TABLES_OUT");
            if (string.IsNullOrEmpty(input) || string.IsNullOrEmpty(output))
                return;
            using var w = new StreamWriter(output, false, new UTF8Encoding(false)) { NewLine = "\n" };
            FmpFile file;
            try
            {
                file = FmpFile.Open(input);
            }
            catch (FmpException e)
            {
                w.WriteLine("E open=" + (int)e.Code);
                return;
            }
            // The C harness emits fmptools text, so the dump runs in compat mode.
            file.FmptoolsCompatibleText = true;
            file.Diagnostics = w;
            System.Collections.Generic.IReadOnlyList<FmpTable> tables;
            try
            {
                tables = file.ListTables();
            }
            catch (FmpException e)
            {
                w.WriteLine("L rc=" + (int)e.Code);
                if (Level() >= 2)
                {
                    for (int t = 1; t <= 3; t++)
                    {
                        var columns = file.ListColumns(new FmpTable { Index = t }, out var error);
                        w.WriteLine("KX t=" + t + " rc=" + (int)error + " n=" + columns.Count);
                        foreach (var column in columns)
                            w.WriteLine("KX t=" + t + " i=" + column.Index + " name=" + Hex(column.Utf8Name.Bytes!, column.Utf8Name.Length));
                        if (Level() >= 3)
                            w.WriteLine("VX t=" + t + " rc=" + (int)DumpValues(file, new FmpTable { Index = t }, w));
                    }
                }
                return;
            }
            w.WriteLine("L rc=0");
            foreach (var table in tables)
                w.WriteLine("T i=" + table.Index + " name=" + Hex(table.Utf8Name.Bytes!, table.Utf8Name.Length));
            if (Level() < 2)
                return;
            foreach (var table in tables)
            {
                var columns = file.ListColumns(table, out var error);
                w.WriteLine("K t=" + table.Index + " rc=" + (int)error);
                foreach (var column in columns)
                    w.WriteLine("K t=" + table.Index + " i=" + column.Index + " name=" + Hex(column.Utf8Name.Bytes!, column.Utf8Name.Length));
                if (Level() >= 3)
                    w.WriteLine("VR t=" + table.Index + " rc=" + (int)DumpValues(file, table, w));
            }
        }

        // Runs the ReadValues walk on table through the CLI's joiner, writing one V line per joined value, and returns the walk's code.
        private static FmpError DumpValues(FmpFile file, FmpTable table, TextWriter w)
        {
            var joiner = new Program.RepetitionJoiner((row, column, text) =>
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                w.WriteLine("V t=" + table.Index + " r=" + row + " c=" + column.Index + " v=" + Hex(bytes, bytes.Length));
                return FmpHandlerStatus.Ok;
            });
            // The assembler is built here only so the diagnostics wrapper can see which repetition the walk has buffered.
            var assembler = new ValueAssembler(table.Index, file, (row, recordId, column, repetition, value) => joiner.Add(row, column, repetition, value.Text));
            // A diagnostic line comes after every value the C has delivered by then: the pending one too, unless the buffered repetition extends it.
            var diagnostics = file.Diagnostics;
            file.Diagnostics = new BeforeWrite(diagnostics, () =>
            {
                if (!(assembler.HaveValue && joiner.Continues(assembler.CurrentRow, assembler.Columns.Items[assembler.LastColumn - 1], assembler.LastRepetition)))
                    joiner.Flush();
            });
            FmpError rc;
            try
            {
                rc = file.ReadValues(assembler);
            }
            finally
            {
                file.Diagnostics = diagnostics;
            }
            joiner.Flush();
            return rc;
        }

        // Runs an action before each write to the inner writer.
        private sealed class BeforeWrite : TextWriter
        {
            private readonly TextWriter inner;
            private readonly Action action;

            public BeforeWrite(TextWriter inner, Action action)
            {
                this.inner = inner;
                this.action = action;
                NewLine = inner.NewLine;
            }

            public override Encoding Encoding => inner.Encoding;

            public override void Write(char value)
            {
                action();
                inner.Write(value);
            }

            public override void Write(string? value)
            {
                action();
                inner.Write(value);
            }
        }

        private static int Level() => int.TryParse(Environment.GetEnvironmentVariable("FMP_TABLES_LEVEL"), out int level) ? level : 1;

        // Writes the first count bytes of buf as lowercase hex.
        private static string Hex(byte[] buf, int count)
        {
            var sb = new StringBuilder(count * 2);
            for (int i = 0; i < count; i++)
                sb.Append(buf[i].ToString("x2"));
            return sb.ToString();
        }
    }
}
