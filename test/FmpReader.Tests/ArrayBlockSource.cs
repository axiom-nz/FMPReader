namespace FmpReader.Tests
{
    // A test block source over Block[]: each read returns a fresh unparsed copy and is counted per id; a null entry cannot be read.
    internal sealed class ArrayBlockSource : IBlockSource
    {
        private readonly Block?[] _blocks;
        private readonly int[] _reads;

        public ArrayBlockSource(Block?[] blocks)
        {
            _blocks = blocks;
            _reads = new int[blocks.Length];
        }

        public int Count => _blocks.Length;

        public bool Disposed { get; private set; }

        // The number of ReadBlock calls for 1-based id.
        public int Reads(int id) => _reads[id - 1];

        public int TotalReads
        {
            get
            {
                int total = 0;
                foreach (int n in _reads)
                    total += n;
                return total;
            }
        }

        public Block? ReadBlock(int id)
        {
            if (id < 1 || id > _blocks.Length)
                return null;
            _reads[id - 1]++;
            var b = _blocks[id - 1];
            if (b == null)
                return null;
            return new Block { Deleted = b.Deleted, Level = b.Level, Id = b.Id, NextId = b.NextId, PrevId = b.PrevId, Payload = b.Payload };
        }

        public void Dispose() => Disposed = true;
    }
}
