using System.Diagnostics;
using System.Text;
using RvtIO.Internal;
using RvtIO.Parsing;

namespace RvtIO;

public partial class RvtFileReader
{
    /// <summary>Native parameter decoding is independent across owners; replay results in stream order.</summary>
    internal sealed class TfNativeBlocks(ParsingState state, TfStreamWalker.SegmentSources sources,
        BrowserSourceGeometry.IQueue? queue = null, Func<byte[], byte[], byte[], byte[], byte[]>? decoder = null)
    {
        private const int Capacity = 32_768;
        private static readonly int BrowserBatchBytes =
            int.TryParse(Environment.GetEnvironmentVariable("IOEXTEND_PROBE_PARAM_BATCH_MIB"), out int mib)
            && mib is 2 or 8 ? mib * 1024 * 1024 : 4 * 1024 * 1024;
        private static readonly bool TraceBatches =
            Environment.GetEnvironmentVariable("IOEXTEND_PROBE_PARAM_BATCH_DIAG") == "1";
        private List<Block> _blocks = [];
        private List<Block>? _previousBlocks;
        private byte[]? _buffer;
        private byte[]? _previousBuffer;
        private HashSet<uint>? _previousOwners;
        private Action? _pending;
        private HashSet<uint>? _pendingOwners;
        private int _nextChannel;
        private static readonly bool Pipeline = Environment.GetEnvironmentVariable("IOEXTEND_PROBE_PARAMETER_PIPELINE") == "1";
        private static readonly bool SkipResolved = Environment.GetEnvironmentVariable("IOEXTEND_PROBE_SKIP_RESOLVED_PARAMETERS") == "1";
        private static readonly bool DynamicPackets = Environment.GetEnvironmentVariable("IOEXTEND_PROBE_PARAMETER_PACKETS") == "1";
        private readonly bool _defer = queue != null || (OperatingSystem.IsBrowser()
            || Environment.GetEnvironmentVariable("IOEXTEND_PROBE_PARAMETER_NATIVE_DEFER") == "1")
            && BrowserStartDeferredParams != null && BrowserCollectDecoder != null && !TfBlockDeserializer.FileViewActive;
        private readonly Func<byte[], byte[], byte[], byte[], byte[]>? _browserDecoder = decoder
            ?? (TfBlockDeserializer.FileViewActive ? null : BrowserDecodeParameterBatches); // a worker knows the shipped layout alone
        private bool BrowserBatches => queue != null || _browserDecoder != null;
        private MemoryStream[]? _packetStreams;
        private long _batchBytes;
        private readonly Dictionary<uint, int> _first = new();
        private int[]? _next;
        private Update[]? _updates;
        private int[]? _alternateNext;
        private Update[]? _alternateUpdates;
        private string[]? _fieldKeys;
        private int _batches;
        private long _flushTicks;
        private long _workerTicks;
        private long _readResultsTicks;
        private long _applyTicks;

        internal string Timing => $"{_batches} batches, flush {Milliseconds(_flushTicks)} ms (worker calls "
            + $"{Milliseconds(_workerTicks)} ms, read results {Milliseconds(_readResultsTicks)} ms, "
            + $"apply {Milliseconds(_applyTicks)} ms)";

        private static long Milliseconds(long ticks) => (long)Stopwatch.GetElapsedTime(0, ticks).TotalMilliseconds;

        private readonly record struct Block(byte[] Data, int Start, uint Size, ushort Class, uint Owner, bool Root);
        private readonly record struct Update(TfBlockDeserializer.NativeParams? Values, GridDatumData? Grid,
            bool Root, bool MergeDrive = false, Model.GridPlaneData? Level = null,
            (double[] Offsets, int[] LevelIds)? PlanRange = null, (double[] Offsets, int[] LevelIds)? ScannedPlanRange = null,
            HostData? Host = null);

        // A plan view's block: its PlanViewRange2 is read from the block when the block is decoded, or found by its shape.
        private static bool IsPlanViewBlock(ushort cls) => cls == 1005 || TfBlockDeserializer.IsSubclassOf(cls, 1005);

        internal void Add(byte[] data, int start, uint size, ushort cls, uint owner, bool root)
        {
            // Queued system records must still count duplicate roots in stream order,
            // even when parameter precedence has already selected an earlier block.
            if (cls is not (2299 or 0x083C) && !IsPlanViewBlock(cls) && state.NativeParams.ContainsKey(owner)
                && (!root || (state.NativeParamsFromRootClass.Contains(owner)
                    && !(state.R22View && TfBlockDeserializer.IsSubclassOf(cls, 1794))))
                && !(queue != null && (TfBlockDeserializer.IsSubclassOf(cls, 106) || TfBlockDeserializer.IsSubclassOf(cls, 363))))
                return;

            var block = new Block(data, start, size, cls, owner, root);
            if (TfBlockDeserializer.CaptureAllFields || TfBlockDeserializer.RequiresOrderedIdReads
                || (OperatingSystem.IsBrowser() && !BrowserBatches))
            {
                bool hasNative = state.NativeParams.ContainsKey(owner);
                bool hasRoot = state.NativeParamsFromRootClass.Contains(owner);
                Apply(owner, Decode(block, ref hasNative, ref hasRoot));
                return;
            }

            // Queued blocks outlive the walk's segment buffer, which can reach 1.4 GB; keep only the block.
            int length = checked((int)size + 16);
            if (queue != null && _batchBytes + length <= BrowserBatchBytes)
            {
                _buffer ??= new byte[BrowserBatchBytes];
                data.AsSpan(start, length).CopyTo(_buffer.AsSpan((int)_batchBytes));
                _blocks.Add(block with { Data = _buffer, Start = (int)_batchBytes });
            }
            else
            {
                // A single record can take the batch over the limit.
                var (kept, keptStart) = sources.Retain(data, start, length);
                _blocks.Add(block with { Data = kept, Start = keptStart });
            }
            _batchBytes += size + 16;
            if (_blocks.Count == Capacity || (BrowserBatches && _batchBytes >= BrowserBatchBytes))
                Flush(drain: false);
        }

        internal void Flush(bool drain = true)
        {
            long start = BrowserBatches ? Stopwatch.GetTimestamp() : 0;
            var pending = _pending;
            var pendingOwners = _pendingOwners;
            _pending = null;
            _pendingOwners = null;
            if (!Pipeline || drain || _blocks.Count == 0)
            {
                pending?.Invoke();
                pending = null;
                pendingOwners = null;
            }
            if (_blocks.Count == 0)
            {
                if (start != 0) _flushTicks += Stopwatch.GetTimestamp() - start;
                return;
            }

            int channel = _defer && Pipeline ? _nextChannel : 0;
            if (_defer && Pipeline) _nextChannel = channel == 0 ? 4 : 0;
            var blocks = _blocks;
            ref int[]? nextSlot = ref (channel == 0 ? ref _next : ref _alternateNext);
            ref Update[]? updateSlot = ref (channel == 0 ? ref _updates : ref _alternateUpdates);
            if (nextSlot == null || nextSlot.Length < blocks.Count)
            {
                nextSlot = new int[blocks.Count];
                updateSlot = new Update[blocks.Count];
            }
            var next = nextSlot;
            var updates = updateSlot!;
            for (int i = blocks.Count - 1; i >= 0; i--)
            {
                uint owner = blocks[i].Owner;
                next[i] = _first.GetValueOrDefault(owner, -1);
                _first[owner] = i;
            }

            Action? receive = null;
            Action? decodeBlocked = null;
            if (BrowserBatches)
            {
                if (TraceBatches)
                {
                    int overlaps = _previousOwners == null ? 0 : _first.Keys.Count(_previousOwners.Contains);
                    Console.WriteLine($"IOExtend parameter packet blocks {blocks.Count} owners {_first.Count} raw {_batchBytes} adjacentOwners {overlaps}");
                    _previousOwners = new HashSet<uint>(_first.Keys);
                }
                receive = StartBrowserGroups(blocks, next, updates, channel, pendingOwners, out decodeBlocked);
            }
            else
                Parallel.ForEach(_first, group => DecodeGroup(blocks, group.Value, next, updates));
            // Keep the scalar walk's visibility of parameter state unchanged between flushes.
            pending?.Invoke();
            decodeBlocked?.Invoke();
            if (_defer && Pipeline && !drain && receive != null) _pendingOwners = new(_first.Keys);
            _first.Clear();
            _batchBytes = 0;

            void ApplyBatch()
            {
                receive?.Invoke();
                long applyStart = BrowserBatches ? Stopwatch.GetTimestamp() : 0;
                for (int i = 0; i < blocks.Count; i++)
                {
                    var block = blocks[i];
                    if (queue != null)
                    {
                        // Only this block's result is valid. A skipped or undecodable block
                        // falls back to the scalar read, never to another block of the owner.
                        var (data, offset, size, cls, owner, _) = block;
                        RecordSystemTypeRoot(state, data, offset, size, cls, owner, updates[i].Values);
                        RecordSystemOccurrenceTypeId(state, data, offset, size, cls, owner, updates[i].Values);
                        if (TfBlockDeserializer.IsSubclassOf(cls, 363))
                        {
                            var host = updates[i].Host;
                            RecordWallJoinedToTop(state, data, offset, size, cls, owner, host);
                            RecordWallEndJoins(state, data, offset, size, cls, owner, host);
                            RecordHostCuts(state, data, offset, size, cls, owner, host);
                        }
                    }
                    Apply(block.Owner, updates[i]);
                }
                Array.Clear(updates, 0, blocks.Count);
                blocks.Clear();
                if (applyStart != 0) _applyTicks += Stopwatch.GetTimestamp() - applyStart;
            }

            if (_defer && !drain && receive != null)
            {
                // The preceding batch has applied, including any local replay. Keep
                // this batch's original bytes until its own ApplyBatch has run.
                (_blocks, _previousBlocks) = (_previousBlocks ?? [], blocks);
                (_buffer, _previousBuffer) = (_previousBuffer, _buffer);
                _pending = ApplyBatch;
            }
            else ApplyBatch();
            if (start != 0)
            {
                _batches++;
                _flushTicks += Stopwatch.GetTimestamp() - start;
            }
        }

        private void DecodeGroup(List<Block> blocks, int head, int[] next, Update[] updates)
        {
            uint owner = blocks[head].Owner;
            bool hasNative = state.NativeParams.ContainsKey(owner);
            bool hasRoot = state.NativeParamsFromRootClass.Contains(owner);
            for (int i = head; i >= 0; i = next[i])
                updates[i] = Decode(blocks[i], ref hasNative, ref hasRoot);
        }
        private Action? StartBrowserGroups(List<Block> blocks, int[] next, Update[] updates,
            int channel,
            HashSet<uint>? pendingOwners, out Action? decodeBlocked)
        {
            List<int>? blocked = null;
            // Submit copies synchronously. Only tickets and the original blocks survive until
            // collection, so the next batch can reuse even a packet with a reply outstanding.
            int width = queue == null ? 4 : Math.Min(8, queue.Capacity);
            if (_packetStreams?.Length != width)
                _packetStreams = Enumerable.Range(0, width).Select(_ => new MemoryStream()).ToArray();
            var inputs = _packetStreams;
            foreach (var input in inputs) input.SetLength(0);
            var writers = inputs.Select(stream => new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true)).ToArray();
            // Each input names its batch and each answer repeats it: a host can still hold the answer of a read that failed.
            int batch = Interlocked.Increment(ref _lastBrowserBatch);
            // The shard a block was sent in, and the blocks sent in each shard. A shard that got no owner stays empty.
            var sentShard = new int[blocks.Count];
            Array.Fill(sentShard, -1);
            var jobs = new int[inputs.Length];
            var heads = new List<int>();
            int skippedOwners = 0;
            long skippedBytes = 0;
            foreach (var (owner, head) in _first)
            {
                if (pendingOwners?.Contains(owner) == true)
                {
                    (blocked ??= []).Add(head);
                    continue;
                }
                bool hasNative = state.NativeParams.ContainsKey(owner);
                bool hasRoot = state.NativeParamsFromRootClass.Contains(owner);
                bool needsDecode = !SkipResolved || !hasNative;
                int count = 0;
                long bytes = 0;
                bool ordinary = true;
                for (int i = head; i >= 0; i = next[i])
                {
                    var block = blocks[i];
                    ordinary &= block.Class is not (2299 or 0x083C) && !IsPlanViewBlock(block.Class);
                    if (!needsDecode && block.Root)
                        needsDecode = !hasRoot || (state.R22View && TfBlockDeserializer.IsSubclassOf(block.Class, 1794));
                    count++;
                    bytes += block.Size + 27;
                }
                if (ordinary && !needsDecode)
                {
                    skippedOwners++;
                    skippedBytes += bytes;
                    continue;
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
                if (jobs[shard] == 0) writer.Write(batch);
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
                    sentShard[i] = shard;
                }
                jobs[shard] += count;
                heads.Add(head);
            }

            // The queue copies the packet during Submit. Keep only the tickets while the
            // next batch is collected from the reusable stream window.
            List<(int Ticket, int Shard)>? tickets = null;
            if (queue != null && heads.Count != 0)
            {
                long start = Stopwatch.GetTimestamp();
                tickets = new(inputs.Length);
                for (int shard = 0; shard < inputs.Length; shard++)
                    if (inputs[shard].Length != 0)
                        tickets.Add((queue.Submit(inputs[shard].GetBuffer().AsSpan(0, (int)inputs[shard].Length)), shard));
                _workerTicks += Stopwatch.GetTimestamp() - start;
            }
            byte[][]? packed = queue != null || heads.Count == 0 ? null : Array.ConvertAll(inputs, stream => stream.ToArray());
            foreach (var writer in writers) writer.Dispose();
            decodeBlocked = blocked == null ? null : DecodeBlocked;
            if (TraceBatches && blocked is { Count: > 0 }) Console.WriteLine($"IOExtend parameter delayed owners {blocked.Count} channel {channel}");
            if (TraceBatches && skippedOwners > 0)
                Console.WriteLine($"IOExtend parameter skipped owners {skippedOwners} bytes {skippedBytes}");
            if (tickets != null) return CollectQueued;
            if (packed == null) return null;
            if (_defer)
            {
                long start = Stopwatch.GetTimestamp();
                BrowserStartDeferredParams!(channel, packed[0], packed[1], packed[2], packed[3]);
                _workerTicks += Stopwatch.GetTimestamp() - start;
                return Collect;
            }

            long decodeStart = Stopwatch.GetTimestamp();
            byte[] decoded = _browserDecoder!(packed[0], packed[1], packed[2], packed[3]);
            _workerTicks += Stopwatch.GetTimestamp() - decodeStart;
            ReadResults(decoded);
            return null;

            void CollectQueued()
            {
                bool failed = false;
                foreach (var (ticket, shard) in tickets!)
                {
                    long start = Stopwatch.GetTimestamp();
                    var reply = ticket < 0 ? default : queue!.CollectBuffered(ticket);
                    _workerTicks += Stopwatch.GetTimestamp() - start;
                    if (reply.IsEmpty) failed = true;
                    if (failed) continue;
                    try { ReadResults(reply, shard); }
                    catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
                    {
                        DiagnosticSink.WriteLine($"Replaying parameter batch: {ex.Message}");
                        failed = true;
                    }
                }
                if (failed)
                    foreach (int head in heads) DecodeGroup(blocks, head, next, updates);
            }

            void Collect()
            {
                long start = Stopwatch.GetTimestamp();
                byte[] received = BrowserCollectDecoder!(channel);
                _workerTicks += Stopwatch.GetTimestamp() - start;
                ReadResults(received);
            }

            void DecodeBlocked()
            {
                if (blocked == null) return;
                foreach (int head in blocked) DecodeGroup(blocks, head, next, updates);
            }

            void ReadResults(ReadOnlyMemory<byte> results, int queuedShard = -1)
            {
                long start = Stopwatch.GetTimestamp();
                var source = new ParameterArchiveReader(results.Span);
                var fallback = new HashSet<int>();
                // Both transports use four length-prefixed slots. A queued reply occupies the first, for the shard of its ticket.
                for (int slot = 0; slot < 4; slot++)
                {
                    int shard = queue != null ? queuedShard : slot;
                    int length = source.ReadInt32();
                    if (length < 0)
                    {
                        if (queue != null) throw new InvalidDataException("Invalid parameter reply.");
                        foreach (int head in heads) DecodeGroup(blocks, head, next, updates);
                        break;
                    }
                    if (length == 0)
                    {
                        // A shard that was sent is answered; one that was not stays empty.
                        if (queue == null && jobs[shard] != 0 || queue != null && slot == 0)
                            throw new InvalidDataException("Incomplete parameter batch.");
                        continue;
                    }
                    if (length > source.Remaining) throw new InvalidDataException("Incomplete parameter batch.");
                    if (shard < 0 || jobs[shard] == 0 || queue != null && slot != 0)
                        throw new InvalidDataException("Unexpected parameter reply data.");
                    // Validate counts and string lengths against this packet alone.
                    var bytes = source.Take(length);
                    int read = 0;
                    bool stale = false;
                    if (queue != null || !DynamicPackets)
                        read = ReadPacket(bytes, shard, out stale);
                    else
                    {
                        var packets = new ParameterArchiveReader(bytes);
                        while (packets.HasRemaining && !stale)
                        {
                            if (packets.Remaining < sizeof(int)) throw new InvalidDataException("Incomplete parameter packet header.");
                            int packetLength = packets.ReadInt32();
                            if ((uint)packetLength > (uint)packets.Remaining)
                                throw new InvalidDataException("Invalid parameter packet length.");
                            read += ReadPacket(packets.Take(packetLength), shard, out stale);
                        }
                    }
                    if (stale)
                    {
                        // The answer of another batch: this one is decoded here.
                        if (queue != null) throw new InvalidDataException("The parameter answer belongs to another batch.");
                        foreach (int head in heads) DecodeGroup(blocks, head, next, updates);
                        fallback.Clear();
                        break;
                    }
                    if (read != jobs[shard]) throw new InvalidDataException("Incomplete parameter batch.");
                }
                if (queue != null && source.HasRemaining)
                    throw new InvalidDataException("Unexpected parameter reply data.");
                foreach (int head in fallback) DecodeGroup(blocks, head, next, updates);
                _readResultsTicks += Stopwatch.GetTimestamp() - start;

                // Returns the blocks the worker says it read, once the answer is complete and ends as it should.
                int ReadPacket(ReadOnlySpan<byte> packet, int shard, out bool stale)
                {
                    stale = false;
                    var reader = new ParameterArchiveReader(packet);
                    if (reader.Remaining < sizeof(int)) throw new InvalidDataException("Incomplete parameter batch.");
                    if (reader.ReadInt32() != batch)
                    {
                        stale = true;
                        return 0;
                    }
                    var strings = ParameterStringTable ? new List<string>() : null;
                    var sentLayouts = new List<NativeFieldLayout>();
                    while (true)
                    {
                        if (reader.Remaining < sizeof(int)) throw new InvalidDataException("Incomplete parameter batch.");
                        int index = reader.ReadInt32();
                        if (index == EndOfBrowserAnswer)
                        {
                            if (reader.Remaining != sizeof(int)) throw new InvalidDataException("Incomplete parameter batch.");
                            return reader.ReadInt32();
                        }
                        bool dimension = queue != null && index >= 0 && (index & DimensionRow) != 0;
                        bool host = queue != null && index >= 0 && (index & HostRow) != 0;
                        if (dimension || host) index &= ~(DimensionRow | HostRow);
                        int named = index < 0 ? ~index : index;
                        if ((uint)named >= (uint)blocks.Count)
                            throw new InvalidDataException("Invalid parameter block index.");
                        if (sentShard[named] != shard)
                            throw new InvalidDataException("The parameter answer names a block that was not sent in its shard.");
                        if (index < 0)
                        {
                            fallback.Add(~index);
                            continue;
                        }                        if (host)
                        {
                            ushort cls = blocks[index].Class;
                            if (dimension || !TfBlockDeserializer.IsSubclassOf(cls, 363) || updates[index].Host != null)
                                throw new InvalidDataException("Invalid host row.");
                            updates[index] = updates[index] with { Host = ReadHost(ref reader, cls, strings) };
                            continue;
                        }
                        bool root = reader.ReadBoolean();
                        bool mergeDrive = reader.ReadBoolean();
                        var block = blocks[index];
                        if (root != (block.Root && !mergeDrive)
                            || mergeDrive && (!state.R22View || !block.Root || !TfBlockDeserializer.IsSubclassOf(block.Class, 1794)))
                            throw new InvalidDataException("Invalid parameter update flags.");
                        TfBlockDeserializer.NativeParams values;
                        try
                        {
                            values = ReadBrowserParameters(ref reader, strings, mergeDrive ? null : state.NativeFieldLayouts, sentLayouts,
                                _fieldKeys ??= new string[NativeFieldLayouts.MaxKeys], dimension ? block.Class : null);
                        }
                        catch (ArgumentException error)
                        {
                            // Duplicate field names in a damaged reply can fail either
                            // dictionary insertion or construction of a shared layout.
                            throw new InvalidDataException("Invalid parameter fields.", error);
                        }
                        updates[index] = new Update(values, null, root, mergeDrive, Host: updates[index].Host);
                    }
                }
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
            else if (update.Values != null
                && (!state.ReadsOwnLayout || state.BuildsRecordsOutsideTheTable || state.ElemTable.ContainsKey(owner)))
                // a file read by its own schema has the stored values of its element table already; blocks of other owners
                // (the documents of loaded families) share ids with the project's elements and must not become theirs.
                // A family file builds the elements of the families loaded into it apart, from these values.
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
