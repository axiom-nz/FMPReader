// Differential harness: opens FMP_WALK_IN with FmpFile.Open and dumps the ProcessBlocks walk to FMP_WALK_OUT.
using System;
using System.IO;
using System.Text;
using Xunit;

namespace FmpReader.Tests
{
    public class WalkDumpHarness
    {
        [Fact]
        public void DumpWalk()
        {
            var input = Environment.GetEnvironmentVariable("FMP_WALK_IN");
            var output = Environment.GetEnvironmentVariable("FMP_WALK_OUT");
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
            using var owned = file;
            file.Diagnostics = w;
            w.WriteLine("H version=" + file.VersionNum + " sector=" + file.SectorSize + " head=" + file.SectorHeadLen + " size=" + file.FileSize + " blocks=" + file.BlockCount + " xor=" + file.XorMask.ToString("x2") + " vstr=[" + file.VersionString + "] vdate=[" + file.VersionDateString + "] name=[" + file.FileName + "]");
            var rc = file.ProcessBlocks(
                b => { w.WriteLine("B id=" + b.ThisId + " level=" + b.Level + " prev=" + b.PrevId + " next=" + b.NextId); return true; },
                c =>
                {
                    var sb = new StringBuilder();
                    sb.Append("C t=").Append((int)c.Chunk.Type).Append(" code=").Append(c.Chunk.Code.ToString("x2")).Append(" lvl=").Append(c.PathLevel).Append(" path=");
                    for (int i = 0; i < c.PathLevel; i++)
                    {
                        if (i > 0) sb.Append('.');
                        sb.Append(c.PathValue(i));
                    }
                    sb.Append(" rs=").Append(c.Chunk.RefSimple).Append(" si=").Append(c.Chunk.SegmentIndex).Append(" dlen=").Append(c.Chunk.Data.Length).Append(" rlen=").Append(c.Chunk.RefLong.Length);
                    w.WriteLine(sb.ToString());
                    return ChunkStatus.Next;
                });
            w.WriteLine("R rc=" + (int)rc);
        }
    }
}
