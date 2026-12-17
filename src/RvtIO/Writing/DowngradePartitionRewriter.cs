using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using ICSharpCode.SharpZipLib.Checksum;
using RvtIO.Parsing;

namespace RvtIO.Writing;

/// <summary>
/// Rewrites a stored <c>Partitions/&lt;n&gt;</c> stream from a newer release into an older
/// release layout for cross-width downgrades (8-byte element ids to 4-byte, Revit 2024+
/// to 2020-2023): framing marker tags source to target, owner ids narrowed with range
/// check, record bodies transcoded by class and field name via <see cref="R22Transcoder"/>
/// (tags renumbered, fields cut/inserted, 64-bit scalars narrowed), Adler-32 recomputed,
/// block keys/pointer/owner counts and chain flags/opaque preserved, signatures emptied.
/// Owners whose data class the target table does not define are left out of their block
/// (Revit refuses an unknown class tag), and their ids are reported back so that the
/// element table can drop their rows too.
/// </summary>
internal static class DowngradePartitionRewriter
{
    internal const int MaxSegmentBodyBytes = 131_072;
    internal const int MaxGzipMemberBytes = 132 * 1024;

    internal interface IGzipQueue
    {
        int Capacity { get; }
        int Submit(ReadOnlySpan<byte> input);
        int Collect(int ticket, Span<byte> output);
    }

    internal static Func<IGzipQueue?>? CreateGzipQueue { get; set; }

    internal sealed record Addition(ulong Owner, byte[][] Payloads);
    internal sealed record ProjectEdits(
        IReadOnlyList<Addition> Additions, IReadOnlyDictionary<(ulong Owner, int Channel), byte[]> Replacements);

    internal static ContainerEntry Rewrite(
        Stream stored, Stream destination, MemoryStream chainBuffer,
        PartitionFraming.Tags sourceTags, int sourceWidth,
        PartitionFraming.Tags targetTags, int targetWidth,
        R22Transcoder transcoder,
        IReadOnlySet<ulong> knownDropped,
        IReadOnlyDictionary<int, uint> keptCounts,
        Func<ReadOnlyMemory<byte>, byte[], byte[]?>? tagFixer,
        ProjectEdits? projectEdits, bool releaseSourceBuffer,
        DowngradePayloadCache? cache = null, List<DowngradePayloadCache.Entry>? reusable = null,
        DowngradeRecordBatch.IQueue? recordQueue = null, bool verifyOutputOnWrite = true)
    {
        if (sourceWidth is not (4 or 8) || targetWidth is not (4 or 8))
            throw new ArgumentOutOfRangeException(nameof(targetWidth), "Element identifier byte width must be 4 or 8.");

        ulong sourceTerminator = sourceWidth == 8 ? ulong.MaxValue : uint.MaxValue;
        ulong targetTerminator = targetWidth == 8 ? ulong.MaxValue : uint.MaxValue;
        using var output = new PageCodec.PagedOutput(destination);
        using var segments = new SegmentOutput(output, targetTags, CreateGzipQueue?.Invoke());
        output.Write([9, 0, 0, 0, 0, 0, 0, 0]);
        using var writer = new RecordWriter(segments, targetWidth, transcoder, sourceTerminator, targetTerminator,
            knownDropped, tagFixer, projectEdits, cache, reusable);
        var pending = recordQueue is null ? null
            : new PendingRecords(recordQueue, DowngradeRecordBatch.Operation.Rewrite, writer.WriteConverted, (channel, flags, opaque) =>
            {
                writer.FlushBatch();
                writer.BeginChain(channel, flags, opaque);
            });

        Action<int, string, uint> beginBlock = (index, key, expectedOwners) =>
        {
            writer.InProjectBlock = key.Length == 0;
            uint count = knownDropped.Count == 0 ? expectedOwners : keptCounts.GetValueOrDefault(index);
            if (writer.InProjectBlock && projectEdits is not null)
                count = checked(count + (uint)projectEdits.Additions.Count);
            WriteHeader(key, count);
        };
        Action endBlock = () =>
        {
            segments.Flush();
            Span<byte> empty = stackalloc byte[18];
            empty.Clear();
            BinaryPrimitives.WriteUInt16LittleEndian(empty, targetTags.SegmentMarker);
            output.Write(empty);
            Span<byte> signature = stackalloc byte[10];
            signature.Clear();
            BinaryPrimitives.WriteUInt16LittleEndian(signature, targetTags.SignatureMarker);
            output.Write(signature);
        };
        // With record workers the block boundaries travel in the same order as the records, so the workers keep
        // converting the next block while the writer is still emitting the previous one.
        var blocks = new PartitionFraming.BlockCallbacks(
            pending is null ? beginBlock : (index, key, expectedOwners) => pending.Event(() => beginBlock(index, key, expectedOwners)),
            pending is null ? writer.BeginChain : pending.BeginChain,
            pending is null ? writer.FlushBatch : static () => { },
            pending is null ? endBlock : () => pending.Event(() =>
            {
                writer.FlushBatch();
                endBlock();
            }));
        Action<PartitionFraming.Record> write = pending is null ? writer.Write : pending.Write;
        if (!PartitionFraming.WalkStream(stored, sourceTags, sourceWidth, write, out var sourceFailure, out _,
            blocks, chainBuffer, omitBodiesForOwners: knownDropped, validatePage: static (bytes, page) =>
            {
                var status = PageCodec.Verify(bytes.Span).Status;
                if (status is PageCheckStatus.BadPage or PageCheckStatus.BadTail)
                    throw new InvalidDataException($"Partition stream fails page parity at page {page} ({status}).");
            }))
            throw new InvalidDataException($"Partition stream framing is invalid: {sourceFailure}.");
        pending?.Drain();
        pending?.ReleaseBuffers();
        if (releaseSourceBuffer) chainBuffer.Capacity = 0;

        WriteHeader("", uint.MaxValue);
        if (!writer.EditsComplete)
            throw new InvalidDataException("The partition is missing a channel or record required by the project edits.");
        var entry = output.Finish();
        if (verifyOutputOnWrite) VerifyOutput(destination, targetTags, targetWidth, VerifyOutputPage);
        return entry;

        void WriteHeader(string key, uint owners)
        {
            bool keyed = key.Length != 0;
            Span<byte> header = stackalloc byte[12];
            BinaryPrimitives.WriteUInt16LittleEndian(header, targetTags.ContentMarker);
            BinaryPrimitives.WriteUInt32LittleEndian(header[2..], keyed ? uint.MaxValue : 0);
            int countOffset = 6;
            if (keyed)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(header[6..], targetTags.ContentKey);
                countOffset += 2;
            }
            BinaryPrimitives.WriteUInt32LittleEndian(header[countOffset..], owners);
            output.Write(header[..(countOffset + 4)]);
            if (keyed) output.Write(Convert.FromHexString(key));
        }
    }

    internal static string VerifyOutputAndHash(Stream stored, PartitionFraming.Tags tags, int width)
    {
        using var hash = new ContainerStreamHash();
        long length = 0;
        // The page walk visits the physical bytes in order, including those after the logical terminator.
        VerifyOutput(stored, tags, width, (bytes, page) =>
        {
            VerifyOutputPage(bytes, page);
            hash.Append(bytes.Span);
            length += bytes.Length;
        });
        if (length != stored.Length) throw new InvalidDataException("Rewritten partition verification did not read the whole stream.");
        return hash.Finish();
    }

    private static void VerifyOutput(Stream stored, PartitionFraming.Tags tags, int width,
        Action<ReadOnlyMemory<byte>, int> verifyPage)
    {
        if (!PartitionFraming.VerifyStreamRecords(stored, tags, width, out string? failure, verifyPage))
            throw new InvalidDataException($"Rewritten partition stream failed record verification: {failure}.");
    }

    private static void VerifyOutputPage(ReadOnlyMemory<byte> bytes, int page)
    {
        var status = PageCodec.Verify(bytes.Span).Status;
        if (status != PageCheckStatus.Valid)
            throw new InvalidDataException($"Rewritten partition stream failed page parity ({status} at page {page}).");
    }

    internal sealed class InspectionResults(R22Transcoder.DropReferenceLog references, int limit, DowngradePayloadCache? cache = null)
    {
        private readonly record struct VerifiedRecord(long Offset, R22Transcoder.DropReferenceLog.Range References);
        private readonly List<VerifiedRecord> _verified = [];
        private readonly List<(int VerifiedIndex, DowngradePayloadCache.Slice Payload)>? _cached = cache is null ? null : [];
        internal int Count => _verified.Count;

        internal bool CanRewriteRecord(PartitionFraming.Record record, R22Transcoder transcoder)
        {
            if (Count == limit) return transcoder.CanRewritePayload(record.Body);
            var payload = transcoder.PayloadWithDropReferences(record.Body, references, out var range, materialize: cache != null);
            if (range is { } complete)
            {
                if (cache?.Append(payload!) is { } slice) _cached!.Add((_verified.Count, slice));
                _verified.Add(new(record.Offset, complete));
            }
            return payload != null;
        }

        internal bool RemainsWritable(long offset, IReadOnlySet<ulong> dropped, ref int next)
        {
            while (next < _verified.Count && _verified[next].Offset < offset) next++;
            return next < _verified.Count && _verified[next].Offset == offset
                && references.UnaffectedBy(_verified[next].References, dropped);
        }

        internal void Remember(long offset, ReadOnlySpan<ulong> ids)
        {
            if (Count < limit && references.Append(ids) is { } complete)
                _verified.Add(new(offset, complete));
        }

        internal List<DowngradePayloadCache.Entry>? KeepUnaffectedPayloads(IReadOnlySet<ulong> dropped)
        {
            if (_cached is not { Count: > 0 }) return null;
            var results = new List<DowngradePayloadCache.Entry>(_cached.Count);
            foreach (var (index, payload) in _cached)
            {
                var record = _verified[index];
                if (references.UnaffectedBy(record.References, dropped))
                    results.Add(new(record.Offset, payload));
            }
            return results.Count == 0 ? null : results;
        }
    }

    /// <summary>Finds additional owners whose records a rewrite would leave out.</summary>
    internal static HashSet<ulong> Inspect(
        Stream stored, PartitionFraming.Tags tags, int width, R22Transcoder transcoder, MemoryStream chainBuffer,
        IReadOnlySet<ulong>? knownDropped = null, Dictionary<int, uint>? keptCounts = null,
        Action<PartitionFraming.Record>? observe = null, string? censusPartition = null,
        InspectionResults? previousInspection = null, DowngradeRecordBatch.IQueue? recordQueue = null)
    {
        ulong terminator = width == 8 ? ulong.MaxValue : uint.MaxValue;
        var dropped = new HashSet<ulong>();
        var blockDropped = new HashSet<ulong>();
        var kept = new HashSet<ulong>();
        int block = -1, payloadBlock = -1, nextPrev = 0;
        bool countKept = keptCounts != null && knownDropped is { Count: > 0 };
        var operation = knownDropped is null && previousInspection != null
            ? DowngradeRecordBatch.Operation.InspectWithReferences : DowngradeRecordBatch.Operation.Inspect;
        var pending = recordQueue is null ? null : new PendingRecords(recordQueue, operation, ApplyInspection);
        if (!PartitionFraming.WalkStream(stored, tags, width, record =>
        {
            if (record.Block != block)
            {
                if (countKept && block >= 0) keptCounts![block] = (uint)kept.Count;
                block = record.Block;
                kept.Clear();
            }
            if (record.Owner == terminator || knownDropped?.Contains(record.Owner) == true) return;
            observe?.Invoke(record);
            if (record.Channel == 101)
            {
                if (countKept) kept.Add(record.Owner);
                return;
            }
            if (record.Body.Length < 2) return;
            if (knownDropped != null && previousInspection?.RemainsWritable(record.Offset, knownDropped, ref nextPrev) == true)
                return;
            if (pending is null) ApplyInspection(record, default);
            else pending.Write(record);
        }, out var failure, out _, chainBuffer: chainBuffer, omitBodiesForOwners: knownDropped))
        {
            if (censusPartition is not null)
                throw new RvtInputException("truncated-or-damaged", $"Partition stream {censusPartition} is damaged: its framing does not hold ({failure}).");
            throw new InvalidDataException($"Partition stream framing is invalid: {failure}.");
        }
        pending?.Drain();
        pending?.ReleaseBuffers();
        if (countKept && block >= 0) keptCounts![block] = (uint)kept.Count;
        return dropped;

        void ApplyInspection(PartitionFraming.Record record, ReadOnlyMemory<byte> reply)
        {
            if (record.Block != payloadBlock)
            {
                payloadBlock = record.Block;
                blockDropped.Clear();
            }
            if (blockDropped.Contains(record.Owner)) return;
            int tag = BinaryPrimitives.ReadUInt16LittleEndian(record.Body.Span);
            bool isElement = record.Channel == 102;
            bool shouldDrop = isElement;
            if (transcoder.HasSourceClass(tag))
            {
                shouldDrop = !transcoder.CanWriteRecord(tag, isElement);
                if (!shouldDrop)
                {
                    if (!reply.IsEmpty)
                    {
                        shouldDrop = reply.Span[0] == 0;
                        if (knownDropped is null && reply.Span[0] == 2)
                            previousInspection?.Remember(record.Offset, MemoryMarshal.Cast<byte, ulong>(reply.Span[1..]));
                    }
                    else if (previousInspection != null && knownDropped == null)
                        shouldDrop = !previousInspection.CanRewriteRecord(record, transcoder);
                    else
                        shouldDrop = !transcoder.CanRewritePayload(record.Body);
                }
            }
            if (shouldDrop)
            {
                blockDropped.Add(record.Owner);
                dropped.Add(record.Owner);
            }
        }
    }

    private sealed class PendingRecords(DowngradeRecordBatch.IQueue queue, DowngradeRecordBatch.Operation operation,
        Action<PartitionFraming.Record, ReadOnlyMemory<byte>> consume, Action<int, uint, uint>? beginChain = null)
    {
        private const int EventLength = -2;

        private readonly record struct Work(PartitionFraming.Record Record, int Offset, int Length, int Channel, uint Flags, uint Opaque);

        private sealed class Batch
        {
            internal readonly byte[] Input = new byte[DowngradeRecordBatch.InputLimit];
            internal readonly List<Work> Work = [];
            internal int Length;
            internal int Ticket;
        }

        private readonly Queue<Batch> _submitted = new();
        private readonly Queue<Action> _events = new();
        private readonly Stack<Batch> _free = new();
        private byte[] _output = new byte[DowngradeRecordBatch.OutputLimit];
        private Batch? _building;
        private bool _failed;

        private Batch Current => _building ??= _free.TryPop(out var batch) ? batch : new Batch();

        internal void BeginChain(int channel, uint flags, uint opaque)
        {
            if (_failed)
            {
                Drain();
                beginChain!(channel, flags, opaque);
                return;
            }
            if (Current.Work.Count == DowngradeRecordBatch.EventLimit) Dispatch();
            Current.Work.Add(new(default, 0, -1, channel, flags, opaque));
        }

        internal void Event(Action action)
        {
            if (_failed)
            {
                Drain();
                action();
                return;
            }
            if (Current.Work.Count == DowngradeRecordBatch.EventLimit) Dispatch();
            _events.Enqueue(action);
            Current.Work.Add(new(default, 0, EventLength, 0, 0, 0));
        }

        internal void Write(PartitionFraming.Record record)
        {
            int length = record.Body.Length;
            if (_failed || length > DowngradeRecordBatch.InputLimit - sizeof(int))
            {
                Drain();
                consume(record, default);
                return;
            }
            if (Current.Work.Count == DowngradeRecordBatch.EventLimit ||
                Current.Length + sizeof(int) + length > DowngradeRecordBatch.InputLimit)
                Dispatch();
            var batch = Current;
            BinaryPrimitives.WriteInt32LittleEndian(batch.Input.AsSpan(batch.Length), length);
            int offset = batch.Length + sizeof(int);
            record.Body.Span.CopyTo(batch.Input.AsSpan(offset));
            batch.Length = offset + length;
            batch.Work.Add(new(record with { Body = default, Item = default }, offset, length, 0, 0, 0));
        }

        internal void Drain()
        {
            Dispatch();
            while (_submitted.Count > 0) Emit();
        }

        internal void ReleaseBuffers()
        {
            _free.Clear();
            _output = [];
        }

        private void Dispatch()
        {
            if (_building is not { Work.Count: > 0 } batch) return;
            // Chain markers travel with the records so small chains can fill the same batch.
            if (_submitted.Count == queue.Capacity) Emit();
            batch.Ticket = batch.Length == 0 || _failed ? -1 : queue.Submit(batch.Input.AsSpan(0, batch.Length), operation);
            if (batch.Ticket < 0 && batch.Length != 0) _failed = true;
            _submitted.Enqueue(batch);
            _building = null;
        }

        private void Emit()
        {
            var batch = _submitted.Dequeue();
            int bytes = batch.Ticket >= 0 ? queue.Collect(batch.Ticket, _output) : -1;
            ReadOnlyMemory<byte> output = bytes > 0 && bytes <= _output.Length ? _output.AsMemory(0, bytes) : default;
            // Validate the full reply before writing anything from the batch. Its source is still available.
            if (batch.Length != 0 && !ValidOutput(batch.Work, output.Span))
            {
                output = default;
                _failed = true;
            }
            int position = 0;
            foreach (var work in batch.Work)
            {
                if (work.Length == EventLength)
                {
                    _events.Dequeue()();
                    continue;
                }
                if (work.Length < 0)
                {
                    beginChain!(work.Channel, work.Flags, work.Opaque);
                    continue;
                }
                var source = work.Record with { Body = batch.Input.AsMemory(work.Offset, work.Length) };
                if (output.IsEmpty) consume(source, default);
                else
                {
                    DowngradeRecordBatch.ReadLength(output.Span, ref position, out int length);
                    consume(source, output.Slice(position, length));
                    position += length;
                }
            }
            batch.Work.Clear();
            batch.Length = 0;
            _free.Push(batch);
        }

        private bool ValidOutput(List<Work> work, ReadOnlySpan<byte> bytes)
        {
            int position = 0;
            foreach (var item in work)
            {
                if (item.Length < 0) continue;
                if (!DowngradeRecordBatch.ReadLength(bytes, ref position, out int length) || length == 0)
                    return false;
                if (operation == DowngradeRecordBatch.Operation.Rewrite)
                {
                    if (length < sizeof(ushort)) return false;
                }
                else if (bytes[position] switch
                {
                    0 or 1 => length != 1,
                    2 when operation == DowngradeRecordBatch.Operation.InspectWithReferences => (length - 1) % sizeof(ulong) != 0,
                    _ => true,
                }) return false;
                position += length;
            }
            return position == bytes.Length;
        }
    }

    private sealed class RecordWriter(
        SegmentOutput output,
        int targetWidth,
        R22Transcoder transcoder,
        ulong sourceTerminator,
        ulong targetTerminator,
        IReadOnlySet<ulong> dropOwners,
        Func<ReadOnlyMemory<byte>, byte[], byte[]?>? tagFixer,
        ProjectEdits? projectEdits,
        DowngradePayloadCache? cache,
        List<DowngradePayloadCache.Entry>? reusable) : IDisposable
    {
        private readonly Adler32 _adler = new();
        private readonly MemoryStream _batch = new();
        private readonly HashSet<int> _addedChannels = [];
        private readonly HashSet<(ulong, int)> _replacedRecords = [];
        private uint _batchCount, _channel, _flags, _opaque;
        private long _batchBodyBytes;
        private int _nextCached;

        internal bool InProjectBlock { get; set; }
        internal bool EditsComplete => projectEdits is null ||
            (_addedChannels.Count == 3 && _replacedRecords.Count == projectEdits.Replacements.Count);

        internal void BeginChain(int channel, uint flags, uint opaque)
        {
            _channel = (uint)channel;
            _flags = flags;
            _opaque = opaque;
        }

        internal void FlushBatch()
        {
            if (_batchCount == 0) return;
            output.WriteSegment(_flags, _batchCount, checked((uint)_batchBodyBytes), _channel, _opaque,
                _batch.GetBuffer().AsSpan(0, (int)_batch.Length));
            _batch.SetLength(0);
            _batch.Position = 0;
            _batchCount = 0;
            _batchBodyBytes = 0;
        }

        internal void Write(PartitionFraming.Record record) => WriteConverted(record, default);

        internal void WriteConverted(PartitionFraming.Record record, ReadOnlyMemory<byte> converted)
        {
            ulong owner = record.Owner;
            if (owner == sourceTerminator && record.Body.IsEmpty)
            {
                if (InProjectBlock && projectEdits is not null && _addedChannels.Add(record.Channel))
                {
                    foreach (var addition in projectEdits.Additions)
                        WriteRecord(addition.Owner, addition.Payloads[record.Channel - 101]);
                }
                WriteRecord(targetTerminator, default, checksum: 0);
                return;
            }
            if (dropOwners.Contains(owner)) return;
            if (targetWidth == 4 && owner > uint.MaxValue)
                throw new DowngradeRefusedException("id-beyond-32-bits",
                    $"Element id {owner} does not fit in 32 bits and cannot be downgraded to a 4-byte release.");

            var rawBody = record.Body;
            if (InProjectBlock && projectEdits?.Replacements.TryGetValue((owner, record.Channel), out var edit) == true)
            {
                WriteRecord(owner, edit);
                _replacedRecords.Add((owner, record.Channel));
            }
            else
            {
                bool mustConvert = MustConvert(record);
                // A worker reply is the payload or the unknown-tag copy; the copy of a record that must convert is decided here.
                if (!converted.IsEmpty && !(mustConvert
                    && BinaryPrimitives.ReadUInt16LittleEndian(converted.Span) == R22Transcoder.UnknownTag))
                {
                    WriteRecord(owner, converted);
                    return;
                }
                byte[]? cached = null;
                if (reusable != null && cache is { Failed: false })
                {
                    while (_nextCached < reusable.Count && reusable[_nextCached].SourceOffset < record.Offset) _nextCached++;
                    if (_nextCached < reusable.Count && reusable[_nextCached].SourceOffset == record.Offset)
                        cached = cache.Read(reusable[_nextCached++].Payload);
                }
                var payload = cached ?? DowngradeRecordBatch.ConvertPayload(rawBody, transcoder);
                if (payload is null && mustConvert) throw NotLeftOut(record);
                WriteRecord(owner, DowngradeRecordBatch.FinishPayload(rawBody, payload, tagFixer));
            }
        }

        /// <summary>
        /// Whether the record falls under the rule that leaves its owner out when it cannot be rewritten: a data or
        /// geometry record of a declared class. Header records and geometry of an undeclared class keep the unknown-tag copy.
        /// </summary>
        private bool MustConvert(PartitionFraming.Record record)
        {
            if (record.Channel is not (102 or 103) || record.Owner == sourceTerminator || record.Body.Length < 2) return false;
            int tag = BinaryPrimitives.ReadUInt16LittleEndian(record.Body.Span);
            bool isElement = record.Channel == 102;
            if (!transcoder.HasSourceClass(tag))
            {
                if (isElement) throw NotLeftOut(record);
                return false;
            }
            if (!transcoder.CanWriteRecord(tag, isElement)) throw NotLeftOut(record);
            return true;
        }

        // Planning should have left the owner out; its other records may already be written, so the block cannot be fixed here.
        private static DowngradeRefusedException NotLeftOut(PartitionFraming.Record record) =>
            new("partition-transcode-failed",
                $"The record of element {record.Owner} on channel {record.Channel} cannot be written to the target release, " +
                "but the element was not planned to be left out.");

        private void WriteRecord(ulong owner, ReadOnlyMemory<byte> body, uint? checksum = null)
        {
            bool hasExtra = _channel != 101;
            Span<byte> header = stackalloc byte[targetWidth + (hasExtra ? 4 : 0) + 4];
            if (targetWidth == 8) BinaryPrimitives.WriteUInt64LittleEndian(header, owner);
            else BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)owner);
            if (hasExtra)
            {
                _adler.Reset();
                if (checksum is null)
                {
                    if (MemoryMarshal.TryGetArray(body, out var slice)) _adler.Update(slice);
                    else _adler.Update(body.ToArray());
                }
                BinaryPrimitives.WriteUInt32LittleEndian(header[targetWidth..], checksum ?? (uint)_adler.Value);
            }
            BinaryPrimitives.WriteUInt32LittleEndian(header[^4..], (uint)body.Length);

            if (body.Length > MaxSegmentBodyBytes)
            {
                FlushBatch();
                WriteSplitRecord(output, _channel, _flags, _opaque, header, body.Span);
                return;
            }
            int itemLength = header.Length + body.Length + 4;
            if (_batchCount > 0 && _batch.Length + itemLength > MaxSegmentBodyBytes) FlushBatch();
            Span<byte> footer = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(footer, (uint)body.Length);
            _batch.Write(header);
            _batch.Write(body.Span);
            _batch.Write(footer);
            _batchCount++;
            _batchBodyBytes += body.Length;
        }

        public void Dispose() => _batch.Dispose();
    }

    private static void WriteSplitRecord(
        SegmentOutput output,
        uint channel, uint flags, uint opaque,
        ReadOnlySpan<byte> recordHeader,
        ReadOnlySpan<byte> recordBody)
    {
        byte[] firstSlice = new byte[recordHeader.Length + MaxSegmentBodyBytes];
        recordHeader.CopyTo(firstSlice);
        recordBody[..MaxSegmentBodyBytes].CopyTo(firstSlice.AsSpan(recordHeader.Length));
        output.WriteSegment(flags | 2u, 1u, MaxSegmentBodyBytes, channel, opaque, firstSlice);

        int offset = MaxSegmentBodyBytes;
        while (recordBody.Length - offset > MaxSegmentBodyBytes)
        {
            ReadOnlySpan<byte> middleSlice = recordBody.Slice(offset, MaxSegmentBodyBytes);
            output.WriteSegment(flags | 3u, 0u, MaxSegmentBodyBytes, channel, opaque, middleSlice);
            offset += MaxSegmentBodyBytes;
        }

        int remaining = recordBody.Length - offset;
        byte[] lastSlice = new byte[remaining + 4];
        recordBody[offset..].CopyTo(lastSlice);
        BinaryPrimitives.WriteUInt32LittleEndian(lastSlice.AsSpan(remaining, 4), (uint)recordBody.Length);
        output.WriteSegment(flags | 1u, 0u, (uint)remaining, channel, opaque, lastSlice);
    }

    private readonly record struct SegmentInfo(uint Flags, uint RecordCount, uint BodyLength, uint Channel, uint Opaque);
    private readonly record struct PendingSegment(SegmentInfo Info, int Ticket, byte[] Input, int Length);

    private sealed class SegmentOutput(PageCodec.PagedOutput output, PartitionFraming.Tags tags, IGzipQueue? gzip) : IDisposable
    {
        private readonly Queue<PendingSegment> pending = new();
        private IGzipQueue? queue = gzip;
        private byte[]? compressed;

        internal void WriteSegment(uint flags, uint count, uint bodyLength, uint channel, uint opaque, ReadOnlySpan<byte> input)
        {
            var info = new SegmentInfo(flags, count, bodyLength, channel, opaque);
            if (queue != null)
            {
                if (pending.Count == queue.Capacity) CollectFirst();
                int ticket = queue?.Submit(input) ?? -1;
                if (ticket >= 0)
                {
                    byte[] copy = ArrayPool<byte>.Shared.Rent(input.Length);
                    input.CopyTo(copy);
                    pending.Enqueue(new(info, ticket, copy, input.Length));
                    return;
                }
                queue = null;
                Flush();
            }
            WriteMember(info, GzipMember.Write(input, CompressionLevel.Optimal));
        }

        internal void Flush()
        {
            while (pending.Count > 0) CollectFirst();
        }

        private void CollectFirst()
        {
            var item = pending.Dequeue();
            try
            {
                if (queue != null)
                {
                    compressed ??= ArrayPool<byte>.Shared.Rent(MaxGzipMemberBytes);
                    var buffer = compressed.AsSpan(0, MaxGzipMemberBytes);
                    int bytes = queue.Collect(item.Ticket, buffer);
                    if (bytes is >= 18 and <= MaxGzipMemberBytes)
                    {
                        WriteMember(item.Info, buffer[..bytes]);
                        return;
                    }
                    queue = null;
                }
                // The pending inputs remain available if a browser worker stops.
                WriteMember(item.Info, GzipMember.Write(item.Input.AsSpan(0, item.Length), CompressionLevel.Optimal));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(item.Input);
            }
        }

        private void WriteMember(SegmentInfo info, ReadOnlySpan<byte> payload)
        {
            uint segmentSize = checked((uint)(payload.Length + 8));
            Span<byte> header = stackalloc byte[26];
            BinaryPrimitives.WriteUInt16LittleEndian(header[0..], tags.SegmentMarker);
            BinaryPrimitives.WriteUInt32LittleEndian(header[2..], info.Flags);
            BinaryPrimitives.WriteUInt32LittleEndian(header[6..], info.RecordCount);
            BinaryPrimitives.WriteUInt32LittleEndian(header[10..], segmentSize);
            BinaryPrimitives.WriteUInt32LittleEndian(header[14..], info.BodyLength);
            BinaryPrimitives.WriteUInt32LittleEndian(header[18..], info.Channel);
            BinaryPrimitives.WriteUInt32LittleEndian(header[22..], info.Opaque);
            output.Write(header);
            output.Write(payload);

            Span<byte> footer = stackalloc byte[6];
            BinaryPrimitives.WriteUInt16LittleEndian(footer[0..], tags.SegmentCheckback);
            BinaryPrimitives.WriteUInt32LittleEndian(footer[2..], segmentSize);
            output.Write(footer);
        }

        public void Dispose()
        {
            while (pending.TryDequeue(out var item)) ArrayPool<byte>.Shared.Return(item.Input);
            if (compressed != null) ArrayPool<byte>.Shared.Return(compressed);
        }
    }
}
