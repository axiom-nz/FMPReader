// Differential harness: dumps every block through BlockParser when FMP_DUMP_IN and FMP_DUMP_OUT are set.
using System;
using System.IO;
using System.Text;
using Xunit;

namespace FmpReader.Tests
{
    public class BlockDumpHarness
    {
        [Fact]
        public void DumpBlocks()
        {
            var input = Environment.GetEnvironmentVariable("FMP_DUMP_IN");
            var output = Environment.GetEnvironmentVariable("FMP_DUMP_OUT");
            if (string.IsNullOrEmpty(input) || string.IsNullOrEmpty(output))
                return;
            using var stream = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var header = new byte[1024];
            FmpFile.ReadFully(stream, header);
            var file = new FmpFile { SectorSize = 4096, SectorHeadLen = 20, PrevSectorOffset = 4, NextSectorOffset = 8, VersionNum = header[521] == 0x1E ? 12 : 7 };
            var diag = new StringWriter();
            file.Diagnostics = diag;
            using var w = new StreamWriter(output, false, new UTF8Encoding(false));
            long idx = 0;
            var sector = new byte[4096];
            long length = stream.Length;
            stream.Seek(4096, SeekOrigin.Begin);
            for (long off = 4096; off + 4096 <= length; off += 4096, idx++)
            {
                FmpFile.ReadFully(stream, sector);
                var err = FmpError.Ok;
                var b = BlockParser.NewBlockFromSector(file, sector, ref err)!;
                w.Write("B " + idx + " deleted=" + b.Deleted + " level=" + b.Level + " prev=" + b.PrevId + " next=" + b.NextId);
                var rc = BlockParser.ProcessBlockV7(b, diag);
                var sb = diag.GetStringBuilder();
                if (sb.Length > 0) { w.Write("D " + sb.ToString()); sb.Clear(); }
                w.Write(" rc=" + (int)rc + " chunks=" + b.Chunks!.Count + "\n");
                foreach (var c in b.Chunks)
                {
                    int doff = c.Data.Array == null ? -1 : c.Data.Offset;
                    int roff = c.RefLong.Array == null ? -1 : c.RefLong.Offset;
                    w.Write("C t=" + (int)c.Type + " code=" + c.Code.ToString("x2") + " rs=" + c.RefSimple + " si=" + c.SegmentIndex + " d=" + doff + "/" + c.Data.Length + " r=" + roff + "/" + c.RefLong.Length + "\n");
                }
            }
        }
    }
}
