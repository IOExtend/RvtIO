using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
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
        DowngradePayloadCache? cache = null, List<DowngradePayloadCache.Entry>? reusable = null)
    {
        if (sourceWidth is not (4 or 8) || targetWidth is not (4 or 8))
            throw new ArgumentOutOfRangeException(nameof(targetWidth), "Element identifier byte width must be 4 or 8.");

        var pageCheck = PageCodec.VerifyStream(stored);
        if (pageCheck.Status is PageCheckStatus.BadPage or PageCheckStatus.BadTail)
            throw new InvalidDataException($"Partition stream fails page parity at page {pageCheck.Page} ({pageCheck.Status}).");

        ulong sourceTerminator = sourceWidth == 8 ? ulong.MaxValue : uint.MaxValue;
        ulong targetTerminator = targetWidth == 8 ? ulong.MaxValue : uint.MaxValue;
        using var output = new PageCodec.PagedOutput(destination);
        using var segments = new SegmentOutput(output, targetTags, CreateGzipQueue?.Invoke());
        output.Write([9, 0, 0, 0, 0, 0, 0, 0]);
        using var writer = new RecordWriter(segments, targetWidth, transcoder, sourceTerminator, targetTerminator,
            knownDropped, tagFixer, projectEdits, cache, reusable);

        var blocks = new PartitionFraming.BlockCallbacks(
            (index, key, expectedOwners) =>
            {
                writer.InProjectBlock = key.Length == 0;
                uint count = knownDropped.Count == 0 ? expectedOwners : keptCounts.GetValueOrDefault(index);
                if (writer.InProjectBlock && projectEdits is not null)
                    count = checked(count + (uint)projectEdits.Additions.Count);
                WriteHeader(key, count);
            },
            writer.BeginChain,
            writer.FlushBatch,
            () =>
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
            });
        if (!PartitionFraming.WalkStream(stored, sourceTags, sourceWidth, writer.Write, out var sourceFailure, out _,
            blocks, chainBuffer, omitBodiesForOwners: knownDropped))
            throw new InvalidDataException($"Partition stream framing is invalid: {sourceFailure}.");
        if (releaseSourceBuffer) chainBuffer.Capacity = 0;

        WriteHeader("", uint.MaxValue);
        if (!writer.EditsComplete)
            throw new InvalidDataException("The partition is missing a channel or record required by the project edits.");
        var entry = output.Finish();

        var pageVerify = PageCodec.VerifyStream(destination);
        if (pageVerify.Status != PageCheckStatus.Valid)
            throw new InvalidDataException($"Rewritten partition stream failed page parity ({pageVerify.Status} at page {pageVerify.Page}).");
        var adler = new Adler32();
        bool ok = PartitionFraming.WalkStream(destination, targetTags, targetWidth, record =>
        {
            if (record.Channel == 101 || record.Owner == targetTerminator && record.Body.IsEmpty) return;
            adler.Reset();
            if (System.Runtime.InteropServices.MemoryMarshal.TryGetArray(record.Body, out var bytes))
                adler.Update(bytes);
            else adler.Update(record.Body.ToArray());
            if ((uint)adler.Value != record.Extra)
                throw new InvalidDataException($"Rewritten record (block {record.Block}, channel {record.Channel}, owner {record.Owner}) has a mismatched Adler-32 checksum.");
        }, out string? failure, out _, chainBuffer: chainBuffer);
        if (!ok) throw new InvalidDataException($"Rewritten partition stream failed framing verification: {failure}.");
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
        InspectionResults? previousInspection = null)
    {
        ulong terminator = width == 8 ? ulong.MaxValue : uint.MaxValue;
        var dropped = new HashSet<ulong>();
        var blockDropped = new HashSet<ulong>();
        var kept = new HashSet<ulong>();
        int block = -1, nextPrev = 0;
        bool countKept = keptCounts != null && knownDropped is { Count: > 0 };
        if (!PartitionFraming.WalkStream(stored, tags, width, record =>
        {
            if (record.Block != block)
            {
                if (countKept && block >= 0) keptCounts![block] = (uint)kept.Count;
                block = record.Block;
                blockDropped.Clear();
                kept.Clear();
            }
            if (record.Owner == terminator || knownDropped?.Contains(record.Owner) == true) return;
            observe?.Invoke(record);
            if (record.Channel == 101)
            {
                if (countKept) kept.Add(record.Owner);
                return;
            }
            if (record.Body.Length < 2 || blockDropped.Contains(record.Owner)) return;
            int tag = BinaryPrimitives.ReadUInt16LittleEndian(record.Body.Span);
            bool isElement = record.Channel == 102;
            bool shouldDrop = isElement;
            if (transcoder.HasSourceClass(tag))
            {
                shouldDrop = !transcoder.CanWriteRecord(tag, isElement);
                if (!shouldDrop)
                {
                    if (previousInspection == null)
                        shouldDrop = !transcoder.CanRewritePayload(record.Body);
                    else if (knownDropped == null)
                        shouldDrop = !previousInspection.CanRewriteRecord(record, transcoder);
                    else if (!previousInspection.RemainsWritable(record.Offset, knownDropped, ref nextPrev))
                        shouldDrop = !transcoder.CanRewritePayload(record.Body);
                }
            }
            if (shouldDrop)
            {
                blockDropped.Add(record.Owner);
                dropped.Add(record.Owner);
            }
        }, out var failure, out _, chainBuffer: chainBuffer, omitBodiesForOwners: knownDropped))
        {
            if (censusPartition is not null)
                throw new RvtInputException("truncated-or-damaged", $"Partition stream {censusPartition} is damaged: its framing does not hold ({failure}).");
            throw new InvalidDataException($"Partition stream framing is invalid: {failure}.");
        }
        if (countKept && block >= 0) keptCounts![block] = (uint)kept.Count;
        return dropped;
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

        internal void Write(PartitionFraming.Record record)
        {
            ulong owner = record.Owner;
            if (owner == sourceTerminator && record.Body.IsEmpty)
            {
                if (InProjectBlock && projectEdits is not null && _addedChannels.Add(record.Channel))
                {
                    foreach (var addition in projectEdits.Additions)
                        WriteRecord(addition.Owner, addition.Payloads[record.Channel - 101]);
                }
                WriteRecord(targetTerminator, [], checksum: 0);
                return;
            }
            if (dropOwners.Contains(owner)) return;
            if (targetWidth == 4 && owner > uint.MaxValue)
                throw new DowngradeRefusedException("id-beyond-32-bits",
                    $"Element id {owner} does not fit in 32 bits and cannot be downgraded to a 4-byte release.");

            var rawBody = record.Body;
            byte[]? converted;
            if (InProjectBlock && projectEdits?.Replacements.TryGetValue((owner, record.Channel), out var edit) == true)
            {
                converted = edit;
                _replacedRecords.Add((owner, record.Channel));
            }
            else
            {
                converted = null;
                if (reusable != null && cache is { Failed: false })
                {
                    while (_nextCached < reusable.Count && reusable[_nextCached].SourceOffset < record.Offset) _nextCached++;
                    if (_nextCached < reusable.Count && reusable[_nextCached].SourceOffset == record.Offset)
                        converted = cache.Read(reusable[_nextCached++].Payload);
                }
                if (converted is null && rawBody.Length >= 2) converted = transcoder.Payload(rawBody);
                if (converted is not null && tagFixer is not null && tagFixer(rawBody, converted) is { } fixedBody)
                    converted = fixedBody;
            }
            if (converted == null)
            {
                // Keep opaque bytes behind the unknown class tag when the object cannot be translated.
                converted = new byte[Math.Max(2, rawBody.Length)];
                if (rawBody.Length >= 2) rawBody.Span[2..].CopyTo(converted.AsSpan(2));
                BinaryPrimitives.WriteUInt16LittleEndian(converted, R22Transcoder.UnknownTag);
            }
            WriteRecord(owner, converted);
        }

        private void WriteRecord(ulong owner, byte[] body, uint? checksum = null)
        {
            bool hasExtra = _channel != 101;
            Span<byte> header = stackalloc byte[targetWidth + (hasExtra ? 4 : 0) + 4];
            if (targetWidth == 8) BinaryPrimitives.WriteUInt64LittleEndian(header, owner);
            else BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)owner);
            if (hasExtra)
            {
                _adler.Reset();
                if (checksum is null) _adler.Update(body);
                BinaryPrimitives.WriteUInt32LittleEndian(header[targetWidth..], checksum ?? (uint)_adler.Value);
            }
            BinaryPrimitives.WriteUInt32LittleEndian(header[^4..], (uint)body.Length);

            if (body.Length > MaxSegmentBodyBytes)
            {
                FlushBatch();
                WriteSplitRecord(output, _channel, _flags, _opaque, header, body);
                return;
            }
            int itemLength = header.Length + body.Length + 4;
            if (_batchCount > 0 && _batch.Length + itemLength > MaxSegmentBodyBytes) FlushBatch();
            Span<byte> footer = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(footer, (uint)body.Length);
            _batch.Write(header);
            _batch.Write(body);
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
