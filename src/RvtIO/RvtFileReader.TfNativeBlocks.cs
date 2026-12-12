using System.Text;
using RvtIO.Internal;
using RvtIO.Parsing;

namespace RvtIO;

public partial class RvtFileReader
{
    /// <summary>Native parameter decoding is independent across owners; replay results in stream order.</summary>
    internal sealed class TfNativeBlocks(ParsingState state, TfStreamWalker.SegmentSources sources,
        Func<byte[], byte[], byte[], byte[], byte[]>? decoder = null)
    {
        private const int Capacity = 32_768;
        private const int BrowserBatchBytes = 4 * 1024 * 1024;
        private List<Block> _blocks = [];
        private Action? _pending;
        private readonly bool _defer = OperatingSystem.IsBrowser()
            && BrowserStartDeferredParams != null && BrowserCollectDecoder != null;
        private readonly Func<byte[], byte[], byte[], byte[], byte[]>? _browserDecoder = decoder ?? BrowserDecodeParameterBatches;
        private long _batchBytes;
        private readonly Dictionary<uint, int> _first = new();
        private int[]? _next;
        private Update[]? _updates;
        private readonly record struct Block(byte[] Data, int Start, uint Size, ushort Class, uint Owner, bool Root);
        private readonly record struct Update(TfBlockDeserializer.NativeParams? Values, GridDatumData? Grid,
            bool Root, bool MergeDrive = false, Model.GridPlaneData? Level = null,
            (double[] Offsets, int[] LevelIds)? PlanRange = null, (double[] Offsets, int[] LevelIds)? ScannedPlanRange = null);

        // A plan view's block: its PlanViewRange2 is read from the block when the block is decoded, or found by its shape.
        internal static bool IsPlanViewBlock(ushort cls) => cls == 1005 || TfBlockDeserializer.IsSubclassOf(cls, 1005);

        internal void Add(byte[] data, int start, uint size, ushort cls, uint owner, bool root)
        {
            if (cls is not (2299 or 0x083C) && !IsPlanViewBlock(cls) && state.NativeParams.ContainsKey(owner)
                && (!root || (state.NativeParamsFromRootClass.Contains(owner)
                    && !(state.R22View && TfBlockDeserializer.IsSubclassOf(cls, 1794)))))
                return;

            var block = new Block(data, start, size, cls, owner, root);
            if (TfBlockDeserializer.CaptureAllFields || (OperatingSystem.IsBrowser() && _browserDecoder == null))
            {
                bool hasNative = state.NativeParams.ContainsKey(owner);
                bool hasRoot = state.NativeParamsFromRootClass.Contains(owner);
                Apply(owner, Decode(block, ref hasNative, ref hasRoot));
                return;
            }

            // Queued blocks outlive the walk's segment buffer, which can reach 1.4 GB; keep only the block.
            var (kept, keptStart) = sources.Retain(data, start, (int)size + 16);
            _blocks.Add(block with { Data = kept, Start = keptStart });
            _batchBytes += size + 16;
            if (_blocks.Count == Capacity || (_browserDecoder != null && _batchBytes >= BrowserBatchBytes))
                Flush(drain: false);
        }

        internal void Flush(bool drain = true)
        {
            // A deferred batch is applied before the next one is packed: the two share their arrays.
            var pending = _pending;
            _pending = null;
            pending?.Invoke();
            if (_blocks.Count == 0) return;

            var blocks = _blocks;
            if (_next == null || _next.Length < blocks.Count)
            {
                _next = new int[blocks.Count];
                _updates = new Update[blocks.Count];
            }
            var next = _next;
            var updates = _updates!;
            for (int i = blocks.Count - 1; i >= 0; i--)
            {
                uint owner = blocks[i].Owner;
                next[i] = _first.GetValueOrDefault(owner, -1);
                _first[owner] = i;
            }

            Action? receive = null;
            if (_browserDecoder != null)
                receive = StartBrowserGroups(blocks, next, updates, _browserDecoder);
            else
                Parallel.ForEach(_first, group => DecodeGroup(blocks, group.Value, next, updates));
            _first.Clear();
            _batchBytes = 0;

            void ApplyBatch()
            {
                receive?.Invoke();
                for (int i = 0; i < blocks.Count; i++)
                    Apply(blocks[i].Owner, updates[i]);
                Array.Clear(updates, 0, blocks.Count);
                blocks.Clear();
            }

            if (!drain && receive != null)
            {
                _blocks = [];
                _pending = ApplyBatch;
            }
            else ApplyBatch();
        }

        private void DecodeGroup(List<Block> blocks, int head, int[] next, Update[] updates)
        {
            uint owner = blocks[head].Owner;
            bool hasNative = state.NativeParams.ContainsKey(owner);
            bool hasRoot = state.NativeParamsFromRootClass.Contains(owner);
            for (int i = head; i >= 0; i = next[i])
                updates[i] = Decode(blocks[i], ref hasNative, ref hasRoot);
        }

        /// <summary>Hands the batch to the host's decoder. Returns the step that reads a deferred answer, else null.</summary>
        private Action? StartBrowserGroups(List<Block> blocks, int[] next, Update[] updates,
            Func<byte[], byte[], byte[], byte[], byte[]> decode)
        {
            // The hooks take a channel; one batch is in flight at a time.
            const int channel = 0;
            var inputs = Enumerable.Range(0, 4).Select(_ => new MemoryStream()).ToArray();
            var writers = inputs.Select(stream => new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true)).ToArray();
            // Each input names its batch and each answer repeats it: a host can still hold the answer of a read that failed.
            int batch = Interlocked.Increment(ref _lastBrowserBatch);
            foreach (var writer in writers) writer.Write(batch);
            var sent = new bool[blocks.Count];
            var jobs = new int[inputs.Length];
            var heads = new List<int>();
            foreach (var (owner, head) in _first)
            {
                bool hasNative = state.NativeParams.ContainsKey(owner);
                bool hasRoot = state.NativeParamsFromRootClass.Contains(owner);
                int count = 0;
                long bytes = 0;
                bool ordinary = true;
                for (int i = head; i >= 0; i = next[i])
                {
                    var block = blocks[i];
                    ordinary &= block.Class is not (2299 or 0x083C);
                    count++;
                    bytes += block.Size + 27;
                }
                if (!ordinary || bytes > 1024 * 1024)
                {
                    DecodeGroup(blocks, head, next, updates);
                    continue;
                }

                int shard = 0;
                for (int i = 1; i < inputs.Length; i++)
                    if (inputs[i].Length < inputs[shard].Length) shard = i;
                var writer = writers[shard];
                writer.Write(head);
                writer.Write(hasNative);
                writer.Write(hasRoot);
                writer.Write(state.R22View);
                writer.Write(count);
                for (int i = head; i >= 0; i = next[i])
                {
                    var block = blocks[i];
                    writer.Write(i);
                    writer.Write(block.Size);
                    writer.Write(block.Class);
                    writer.Write(block.Root);
                    writer.Write(block.Data.AsSpan(block.Start, checked((int)block.Size + 16)));
                    sent[i] = true;
                }
                jobs[shard] += count;
                heads.Add(head);
            }

            byte[][]? packed = heads.Count == 0 ? null : Array.ConvertAll(inputs, stream => stream.ToArray());
            foreach (var writer in writers) writer.Dispose();
            foreach (var input in inputs) input.Dispose();
            if (packed == null) return null;
            if (_defer)
            {
                BrowserStartDeferredParams!(channel, packed[0], packed[1], packed[2], packed[3]);
                return () => ReadResults(BrowserCollectDecoder!(channel));
            }

            ReadResults(decode(packed[0], packed[1], packed[2], packed[3]));
            return null;

            void ReadResults(byte[] results)
            {
                using var source = new MemoryStream(results, writable: false);
                using var reader = new BinaryReader(source);
                var fallback = new HashSet<int>();
                for (int shard = 0; shard < inputs.Length; shard++)
                {
                    int length = reader.ReadInt32();
                    long end = source.Position + length;
                    if (length >= 0 && (end > source.Length || length < sizeof(int)))
                        throw new InvalidDataException("Incomplete parameter batch.");
                    // The host's refusal, or an answer to another batch: decode this one here.
                    if (length < 0 || reader.ReadInt32() != batch)
                    {
                        fallback.UnionWith(heads);
                        break;
                    }
                    var strings = new List<string>();
                    bool complete = false;
                    while (end - source.Position >= sizeof(int))
                    {
                        int index = reader.ReadInt32();
                        if (index == EndOfBrowserAnswer)
                        {
                            complete = end - source.Position == sizeof(int) && reader.ReadInt32() == jobs[shard];
                            break;
                        }
                        int named = index < 0 ? ~index : index;
                        if (named >= sent.Length || !sent[named])
                            throw new InvalidDataException("The parameter answer names a block that was not sent.");
                        if (index < 0)
                        {
                            fallback.Add(named);
                            continue;
                        }
                        bool root = reader.ReadBoolean();
                        bool mergeDrive = reader.ReadBoolean();
                        updates[index] = new Update(ReadBrowserParameters(reader, strings), null, root, mergeDrive);
                    }
                    if (!complete) throw new InvalidDataException("Incomplete parameter batch.");
                }
                foreach (int head in fallback) DecodeGroup(blocks, head, next, updates);
            }
        }
        private Update Decode(Block block, ref bool hasNative, ref bool hasRoot)
        {
            var (data, start, size, cls, _, root) = block;
            // shortcut: the record is found by its shape, not by decoding the display settings in front of it.
            (double[] Offsets, int[] LevelIds)? scanned = IsPlanViewBlock(cls)
                && TfBlockDeserializer.TryScanPlanViewRange(data, start, size, out var scannedOffsets, out var scannedLevels)
                ? (scannedOffsets, scannedLevels) : null;
            // Datum subclasses provide their exact names and geometry even when an earlier block supplied parameters.
            if (!hasNative || cls is 2299 or 0x083C || (root && !hasRoot))
            {
                var values = TfBlockDeserializer.ExtractParams(data, start, size, cls);
                bool decodedRoot = root && values is { Count: > 0 };
                hasRoot |= decodedRoot;
                Model.GridPlaneData? level = null;
                if (cls == 2299)
                {
                    values ??= new TfBlockDeserializer.NativeParams();
                    values.Fields["__isLevel"] = 1;
                    var name = TfBlockDeserializer.ExtractLevelName(data, start, size, cls);
                    if (!string.IsNullOrWhiteSpace(name)) values.StringFields["m_text"] = name;
                    level = TfBlockDeserializer.ExtractLevelPlane(data, start, size, cls);
                    if (level is { } plane && double.IsFinite(plane.Origin[2]))
                        values.DoubleFields["__levelElevation"] = plane.Origin[2];
                }
                GridDatumData? grid = null;
                if (cls == 0x083C && TfBlockDeserializer.ExtractGridDatum(data, start, size, cls) is { } datum)
                    grid = new GridDatumData(datum.Name, datum.StartPoint, datum.EndPoint, datum.CutVector, datum.LevelInterval,
                        datum.XVector, datum.Envelope, datum.Origin, datum.YVector);
                (double[] Offsets, int[] LevelIds)? range = values is { PlanViewRangeOffsets: { Length: 5 } offsets, PlanViewRangeLevelIds: { Length: 5 } levelIds }
                    ? (offsets, levelIds) : null;
                if (values is not { Count: > 0 }) values = null;
                hasNative |= values != null;
                return new Update(values?.Stored(state.NativeFieldLayouts), grid, decodedRoot, Level: level,
                    PlanRange: range, ScannedPlanRange: scanned);
            }

            if (state.R22View && root && TfBlockDeserializer.IsSubclassOf(cls, 1794))
                return new Update(TfBlockDeserializer.ExtractParams(data, start, size, cls), null, false, MergeDrive: true,
                    ScannedPlanRange: scanned);
            return scanned == null ? default : new Update(null, null, false, ScannedPlanRange: scanned);
        }

        private void Apply(uint owner, Update update)
        {
            if (update.Root) state.NativeParamsFromRootClass.Add(owner);
            if (update.MergeDrive)
                AddDriveCurveFromRewrittenBlock(state.NativeParams, owner, update.Values);
            else if (update.Values != null)
                state.NativeParams[owner] = update.Values;
            if (update.Grid is { } grid) state.GridDatums[owner] = grid;
            if (update.Level is { } level) state.LevelPlanes[owner] = level;
            if (update.PlanRange is { } range)
                state.PlanViewRanges[owner] = state.PlanViewRanges.TryGetValue(owner, out var old)
                    ? (old.BlockCount + 1, old.Offsets ?? range.Offsets, old.LevelIds ?? range.LevelIds)
                    : (1, range.Offsets, range.LevelIds);
            if (update.ScannedPlanRange is { } scanned && !state.PlanViewRanges.ContainsKey(owner))
                state.PlanViewRanges[owner] = (1, scanned.Offsets, scanned.LevelIds);
        }
    }
}
