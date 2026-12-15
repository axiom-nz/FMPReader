using System;
using System.Collections;
using System.Collections.Generic;

namespace FmpReader
{
    public sealed partial class FmpFile
    {
        // A walk of the leaf chain, or with a map and a range narrower than 0..MaxValue of the mapped leaves whose key range meets keyLo..keyHi; a ranged walk with no map records one.
        internal Walk Walk(long keyLo = 0, long keyHi = long.MaxValue)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(FmpFile));
            return new Walk(this, keyLo, keyHi);
        }

        // The first leaf's id, scanning for it on the first call that can read every sector up to it; null when a sector cannot be read.
        internal int? FirstLeaf() => _firstLeafBlock ??= FirstLeafBlock();
    }

    // One pass over the leaves of a file, yielding each delivered leaf's chunks with the path stepped; read Error after the loop.
    internal sealed class Walk : IEnumerable<ChunkContext>
    {
        private const string PartialResultsLine = "ERROR processing block, reporting partial results...";

        private readonly FmpFile? _file;
        private readonly long _keyLo;
        private readonly long _keyHi;

        // The live path; entries at or above PathLevel are null or stale.
        private readonly List<ByteSlice?> _path;

        // The chunks of the leaf being delivered and the index of the next one to step.
        private Chunk[] _chunks = Array.Empty<Chunk>();
        private int _next;

        // Whether this walk builds the map, and the current leaf's range while it does.
        private bool _recording;
        private LeafRange _leaf;

        // The file's version, which every context carries.
        private byte _versionNum;

        // Decodes this walk's blocks with its own scratch list, so concurrent walks share no decoder state.
        private readonly BlockDecoder _decoder = new BlockDecoder();

        internal Walk(FmpFile file, long keyLo, long keyHi)
        {
            _file = file;
            _keyLo = keyLo;
            _keyHi = keyHi;
            _path = new List<ByteSlice?>();
        }

        private Walk(List<ByteSlice?> path)
        {
            _path = path;
        }

        // A walk over no file that yields nothing, whose live path is path; contexts made on it stay valid.
        internal static Walk OverPath(List<ByteSlice?> path) => new Walk(path);

        // Called for every block the walk reads, after it is decoded and before its chunks; false declines the leaf.
        public Func<Block, bool>? LeafFilter { get; set; }

        // The block the walk read last, set before LeafFilter runs; null before the first block.
        public Block? CurrentBlock { get; private set; }

        // Ok, or the code the walk ended with: the failed block's parse code, BadSectorCount or BadSector.
        public FmpError Error { get; private set; }

        internal List<ByteSlice?> Path => _path;

        internal int PathLevel { get; private set; }

        // Advances whenever the path may change; a context made at an earlier step throws when read.
        internal int Step { get; private set; }

        // Steps the path over the rest of the current leaf's chunks without yielding them, recording their keys when building the map.
        public void SkipLeaf()
        {
            while (_next < _chunks.Length)
                StepPath(_chunks[_next++]);
        }

        public IEnumerator<ChunkContext> GetEnumerator() => Run();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private IEnumerator<ChunkContext> Run()
        {
            var file = _file;
            if (file == null)
                yield break;
            Error = FmpError.Ok;
            _versionNum = (byte)file.VersionNum;
            int? firstLeaf = file.FirstLeaf();
            if (firstLeaf == null)
            {
                Error = FmpError.BadSectorCount;
                yield break;
            }
            int blockCount = file.BlockCount;
            int id = firstLeaf.Value;
            // A one-block file puts the first leaf id past the last block, which C reads out of bounds.
            if (id - 1 >= blockCount)
            {
                Error = FmpError.BadSector;
                yield break;
            }
            var source = file.BlockSource!;
            var map = file.Map;
            bool ranged = _keyLo > 0 || _keyHi < long.MaxValue;
            bool fromMap = map != null && ranged;
            var built = map == null && ranged ? new LeafRange[blockCount] : null;
            int builtCount = 0;
            var blocksVisited = fromMap ? null : new bool[blockCount];
            int mapIndex = 0;
            _recording = built != null;
            while (true)
            {
                if (fromMap)
                {
                    // The next mapped leaf whose range meets the walk's, or whose partial parse is kept.
                    while (mapIndex < map!.Count && !file.IsPartialParseKept(map[mapIndex].Id) && !map[mapIndex].Meets(_keyLo, _keyHi))
                        mapIndex++;
                    if (mapIndex == map.Count)
                        break;
                    id = map[mapIndex++].Id;
                }

                var block = source.ReadBlock(id);
                if (block == null)
                {
                    Error = FmpError.BadSectorCount;
                    break;
                }
                block.ThisId = id;
                FmpError parsed = _decoder.ProcessBlock(file, block, out string? diagnostic);
                if (blocksVisited != null)
                    blocksVisited[id - 1] = true;
                if (parsed != FmpError.Ok)
                {
                    // The first walk over a failed partial parse claims the report; a walk that lost the claim stays silent in compat mode, and faithful mode ends it at the kept parse code, as a later walk does.
                    bool partial = block.Chunks != null && block.Chunks.Length > 0;
                    if (!partial || file.ClaimPartialParseKept(id, parsed))
                    {
                        if (diagnostic != null)
                            file.Diagnostics.WriteLine(diagnostic);
                        file.Diagnostics.WriteLine(PartialResultsLine);
                        Error = parsed;
                    }
                    else if (!file.FmptoolsCompatibleText)
                    {
                        Error = file.KeptParseCode(id);
                    }
                }
                else if (!file.FmptoolsCompatibleText && file.IsPartialParseKept(id))
                {
                    // Faithful mode ends the walk at a kept block with its saved parse code, as the walk that kept it did; compat mode keeps B1.
                    Error = file.KeptParseCode(id);
                }

                CurrentBlock = block;
                if (LeafFilter == null || LeafFilter(block))
                {
                    ResetPath(block.Chunks ?? Array.Empty<Chunk>());
                    _leaf = LeafRange.Empty(id);
                    while (_next < _chunks.Length)
                    {
                        yield return StepPath(_chunks[_next++]);
                        Step++;
                    }
                }
                else if (Error == FmpError.Ok)
                {
                    // TODO(port): a walk whose block handler declines a leaf keeps no map; DESIGN is silent (A100).
                    built = null;
                    _recording = false;
                }

                if (Error != FmpError.Ok)
                    break;
                if (built != null)
                    built[builtCount++] = _leaf;
                if (fromMap)
                    continue;
                id = block.NextId;
                // Equals C's unsigned `next_block - 1 < num_blocks`, where a negative id ends the walk.
                if (!(id > 0 && id - 1 < blockCount && !blocksVisited![id - 1]))
                    break;
            }

            Step++;
            _chunks = Array.Empty<Chunk>();
            _next = 0;
            if (built != null && Error == FmpError.Ok)
                file.Map = new LeafMap(built, builtCount);
        }

        // Clears the path and makes chunks the leaf being delivered.
        private void ResetPath(Chunk[] chunks)
        {
            Step++;
            PathLevel = 0;
            for (int i = 0; i < _path.Count; i++)
                _path[i] = null;
            _chunks = chunks;
            _next = 0;
        }

        // Pairs the chunk with the current path and level, applies its push or pop, then records its key when building, so a pop keys on the path after the pop.
        private ChunkContext StepPath(Chunk chunk)
        {
            Step++;
            var context = new ChunkContext(chunk, this, PathLevel, _versionNum);
            if (chunk.Type == ChunkType.PathPop)
            {
                // Clears the popped entry so handlers that look past the current depth see nothing.
                if (PathLevel != 0)
                    _path[--PathLevel] = null;
            }
            else if (chunk.Type == ChunkType.PathPush)
            {
                if (PathLevel < _path.Count)
                    _path[PathLevel] = chunk.Data;
                else
                    _path.Add(chunk.Data);
                PathLevel++;
            }
            if (_recording && LeafKey.From(context) is LeafKey key)
                _leaf = _leaf.Union(key);
            return context;
        }
    }
}
