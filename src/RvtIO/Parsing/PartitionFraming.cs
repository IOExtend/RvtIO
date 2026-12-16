using System.Buffers.Binary;
using System.Runtime.InteropServices;
using ICSharpCode.SharpZipLib;
using ICSharpCode.SharpZipLib.Checksum;
using ICSharpCode.SharpZipLib.Zip.Compression;

namespace RvtIO.Parsing;

/// <summary>
/// The saved framing of one partition stream (format 9), with the marker classes looked up by NAME in the file's own
/// schema instead of fixed class numbers (they differ per release: ContentMarker 779 in 2020, 817 in 2022, 869 in 2023, 891 in
/// 2024, 913 in 2025, 931 in 2026).
///
///   stream   := u32 9, u32 0, block*, terminal
///   block    := u16 ContentMarker, u32 pointer (0 = the null-key map, 0xFFFFFFFF = a keyed block), [pointer != 0: u16 ContentKey],
///               u32 owner count, [pointer != 0: 16-byte key], segment*, empty segment, u16 SignatureMarker, u32 n, n bytes, u32 m, 2*m bytes
///   terminal := ContentMarker, pointer 0, owner count 0xFFFFFFFF
///   segment  := u16 SegmentMarker, u32 flags, u32 record count, u32 size, u32 uncompressed length, [size != 0: u32 channel 101..103,
///               u32 opaque, size - 8 bytes of one gzip member, u16 SegmentCheckback, u32 size]
/// A chain of segments (flags bit 0 = continues the previous, bit 1 = continues the next) inflates to records
/// [owner:W][channel != 101: u32 extra][u32 size][size bytes][u32 size] with W the byte width of the schema's element id.
/// The null-key map holds the project's own elements; each keyed block is the document of one loaded family, whose records
/// must not be taken for project elements (the same element id occurs in several keyed blocks).
/// Every length, count, CRC and ISIZE is checked; any violation fails the whole stream (null with a reason).
/// </summary>
internal static class PartitionFraming
{
    private static ReadOnlySpan<byte> GzipHeader => [0x1f, 0x8b, 8, 0, 0, 0, 0, 0, 0, 0x0b];

    internal readonly record struct Tags(ushort ContentMarker, ushort ContentKey, ushort SegmentMarker, ushort SegmentCheckback, ushort SignatureMarker);

    /// <summary>One record of channel 101..103. <see cref="Block"/> is the index of the content block, 0 = the null-key map.</summary>
    /// <summary><see cref="Offset"/> is the position of the whole item (owner to closing size) in the partition's inflated stream,
    /// that is the concatenation of every segment's output in file order; the item is <c>Item.Length</c> bytes there.</summary>
    internal readonly record struct Record(int Block, string Key, int Channel, ulong Owner, uint Extra, ReadOnlyMemory<byte> Body, ReadOnlyMemory<byte> Item, long Offset);

    /// <summary>Where a record of the null-key map lies: its channel, owner, and the whole item (owner to closing size) at <see cref="Offset"/>
    /// for <see cref="Length"/> bytes in the stream's inflated output.</summary>
    internal readonly record struct ProjectItem(int Channel, ulong Owner, long Offset, int Length, ushort? BodyClass = null)
    {
        internal ProjectItem(Record record) : this(record.Channel, record.Owner, record.Offset, record.Item.Length,
            record.Body.Length >= sizeof(ushort) ? BinaryPrimitives.ReadUInt16LittleEndian(record.Body.Span) : null)
        {
        }
    }

    internal readonly record struct FamilyItem(string ContentKey, ProjectItem Item);

    // A bounded read can supply just the first 16 bytes, or fewer if the segment ends inside the header.
    internal delegate byte[]? CrossingRecordBuffer(ReadOnlySpan<byte> prefix, int length);
    /// <summary>The inflated segment is borrowed for the duration of the callback.</summary>
    internal delegate void StreamSegmentSink(ReadOnlySpan<byte> segment);
    /// <summary>Both spans are borrowed for one synchronous call. Return true only after filling all of output.</summary>
    internal delegate bool InflateInto(Span<byte> packet, Span<byte> output);

    // Shared by sequential partitions of one read. Only the current batch can use
    // these bytes. The caller commits every segment before refilling the buffers.
    internal sealed class InflateBuffers(InflateInto dispatch)
    {
        private byte[] _packet = [];
        private byte[] _output = [];

        internal byte[] GetPacket(int length) => Reserve(ref _packet, length);

        internal ReadOnlyMemory<byte> Inflate(int packedBytes, int expectedBytes)
        {
            var output = Reserve(ref _output, expectedBytes).AsMemory(0, expectedBytes);
            return dispatch(_packet.AsSpan(0, packedBytes), output.Span) ? output : default;
        }

        // SegmentPrefetch bounds both lengths by BatchBytes, a power of two.
        private static byte[] Reserve(ref byte[] buffer, int length)
        {
            if (buffer.Length < length)
                buffer = GC.AllocateUninitializedArray<byte>((int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)length));
            return buffer;
        }
    }

    /// <summary>Borrowed for the current record of a synchronous scan. Only the declared
    /// record bytes may be used. The next segment can overwrite them.</summary>
    internal sealed class SegmentBuffer
    {
        private PartitionChunks.Chunk? current;
        private byte[] bytes = [];

        internal byte[] Read(PartitionChunks.Backing backing, PartitionChunks.Chunk segment)
        {
            if (ReferenceEquals(current, segment)) return bytes;
            current = null;
            if (bytes.Length < segment.Length) bytes = new byte[segment.Length];
            backing.ReadSlice(segment, 0, bytes.AsSpan(0, segment.Length));
            current = segment;
            return bytes;
        }
    }

    /// <summary>A partition stream read by its framing: the output of every segment in file order, and the records of the project's own block
    /// (the null-key map) in file order, without the chain terminators. The records of the keyed blocks (loaded family documents) are not listed.
    /// <see cref="IdWidth"/> is the byte width of the owner the walk read; <see cref="Partition"/> is the partition stream number when known.</summary>
    internal sealed record Framed(IReadOnlyList<byte[]> Segments, List<ProjectItem> Items, int IdWidth, int? Partition = null)
    {
        internal IReadOnlyList<FamilyItem> FamilyEntityCandidates { get; init; } = [];
        internal IReadOnlySet<string>? FamilyKeys { get; init; }
        internal int KeyedRecordCount { get; init; }

        private long[]? starts;
        internal List<(string Key, ProjectItem Item)>? FamilyAnnotationItems { get; init; }

        /// <summary>Where the bytes of the item are: in its segment when it lies in one, else in a copy (an item can run into the next segment
        /// of its chain); Copied tells which.</summary>
        internal (byte[] Data, int Start, bool Copied) Bytes(ProjectItem item) => Bytes(item, out _);

        internal (byte[] Data, int Start, bool Copied) Bytes(ProjectItem item, CrossingRecordBuffer? borrow) =>
            Bytes(item, out _, borrow);

        internal (byte[] Data, int Start) ReadItem(ProjectItem item)
        {
            var (data, start, _) = Bytes(item, out _, boundUncachedRead: true);
            return (data, start);
        }

        /// <summary>The first two body bytes of a complete framed item.</summary>
        internal ushort ReadBodyClass(ProjectItem item)
        {
            if (item.BodyClass is ushort tag) return tag;
            int header = IdWidth + (item.Channel == 101 ? sizeof(uint) : 2 * sizeof(uint));
            var (data, start) = ReadItem(item with { Length = header + sizeof(ushort) });
            return BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(start + header));
        }

        // A synchronous consumer can lend storage for a crossing record. Only item.Length bytes belong to it.
        internal (byte[] Data, int Start, bool Copied) Bytes(ProjectItem item, out PartitionChunks.Block? stored,
            CrossingRecordBuffer? borrow = null, bool boundUncachedRead = false, SegmentBuffer? buffer = null)
        {
            stored = null;
            if (starts == null)
            {
                var at = new long[Segments.Count];
                for (int i = 1; i < at.Length; i++) at[i] = at[i - 1] + PartitionChunks.LengthAt(Segments, i - 1);
                starts = at;
            }
            // The last start at or before the item skips any empty segments
            // sharing that offset. Use a direct long comparison in browser AOT.
            int low = 0, high = starts.Length;
            while (low < high)
            {
                int mid = low + ((high - low) >> 1);
                if (starts[mid] <= item.Offset) low = mid + 1;
                else high = mid;
            }
            int s = low - 1;
            int from = (int)(item.Offset - starts[s]);
            int segmentLength = PartitionChunks.LengthAt(Segments, s);
            if (from + (long)item.Length <= segmentLength)
            {
                stored = (Segments as PartitionChunks)?.StoredBlock(s, from, item.Length);
                if (boundUncachedRead && stored is { } slice && item.Length < segmentLength
                    && !PartitionChunks.Backing.IsCacheable(segmentLength))
                {
                    var (data, start) = slice.Read();
                    // The item still lies inside one segment even though its bytes were read separately.
                    return (data, start, false);
                }
                if (buffer != null && stored != null && PartitionChunks.Backing.IsCacheable(segmentLength)
                    && Segments is PartitionChunks { Store: { } store } chunks)
                    return (buffer.Read(store, chunks.Reference(s)), from, false);
                return (Segments[s], from, false);
            }
            // A crossing copies each part before it advances. Reuse the scan buffer here as
            // for a single segment, keeping the borrowed prefix within the actual segment.
            byte[] ReadSegment(int index)
            {
                if (buffer != null && Segments is PartitionChunks { Store: { } storage } source
                    && source.Reference(index) is { Memory: null } part && PartitionChunks.Backing.IsCacheable(part.Length))
                    return buffer.Read(storage, part);
                return Segments[index];
            }

            int done = 0;
            byte[] copy;
            if (borrow != null && boundUncachedRead && !PartitionChunks.Backing.IsCacheable(segmentLength)
                && Segments is PartitionChunks { Store: { } firstBacking } firstSegments
                && firstSegments.Reference(s) is { Memory: null } firstChunk)
            {
                // Only the header selects the buffer. Copy the rest directly into it,
                // even when most of a large record lies in the first segment.
                done = Math.Min(16, segmentLength - from);
                Span<byte> prefix = stackalloc byte[done];
                firstBacking.ReadSlice(firstChunk, from, prefix);
                copy = borrow(prefix, item.Length) ?? new byte[item.Length];
                prefix.CopyTo(copy);
                from += done;
                if (from == segmentLength) { s++; from = 0; }
            }
            else copy = borrow?.Invoke(ReadSegment(s).AsSpan(from, segmentLength - from), item.Length) ?? new byte[item.Length];

            for (; done < item.Length; s++, from = 0)
            {
                int length = PartitionChunks.LengthAt(Segments, s);
                int n = Math.Min(item.Length - done, length - from);
                if (boundUncachedRead && !PartitionChunks.Backing.IsCacheable(length)
                    && Segments is PartitionChunks { Store: { } backing } segments
                    && segments.Reference(s) is { Memory: null } chunk)
                    backing.ReadSlice(chunk, from, copy.AsSpan(done, n));
                else
                    Buffer.BlockCopy(ReadSegment(s), from, copy, done, n);
                done += n;
            }
            return (copy, 0, true);
        }
    }

    internal static Tags? TagsOf(FormatsSchema schema)
    {
        ushort? Id(string name) => schema.IdOf(name) is int id and <= ushort.MaxValue ? (ushort)id : null;
        return Id("ContentMarker") is { } cm && Id("ContentKey") is { } ck && Id("SegmentMarker") is { } sm
            && Id("SegmentCheckback") is { } sc && Id("SignatureMarker") is { } sig
            ? new Tags(cm, ck, sm, sc, sig) : null;
    }

    /// <summary>Walks the stream; <paramref name="onRecord"/> sees every record of every block in file order. Returns false
    /// with the reason in <paramref name="failure"/> when the framing does not hold. <paramref name="idWidth"/> is 4 or 8.</summary>
    internal static bool Walk(byte[] raw, Tags tags, int idWidth, Action<Record> onRecord, out string? failure, out int blocks,
        List<int>? segmentLengths = null, List<byte[]>? segmentBytes = null)
        => WalkCore(() => new Cursor(raw, paged: true), tags, idWidth, onRecord, out failure, out blocks,
            segmentLengths, segmentBytes is null ? null : segmentBytes.Add, storeSegment: null, incremental: false);

    // A streamed record borrows its bytes until onRecord returns. The next batch
    // can overwrite the output just as the next chained member can reuse the chain.
    internal static bool WalkStream(Stream raw, Tags tags, int idWidth, Action<Record> onRecord, out string? failure, out int blocks,
        List<int>? segmentLengths = null, StreamSegmentSink? onSegment = null, Func<byte[], byte[]>? inflateBatch = null,
        long? verifiedPayloadLength = null, InflateBuffers? inflateInto = null)
        => WalkCore(() => new Cursor(raw, lookahead: onSegment != null && (inflateInto != null || inflateBatch != null), verifiedPayloadLength),
            tags, idWidth,
            onRecord, out failure, out blocks, segmentLengths, retainSegment: null, storeSegment: onSegment,
            incremental: true, inflateBatch: inflateBatch, inflateInto: inflateInto);

    private static bool WalkCore(Func<Cursor> open, Tags tags, int idWidth, Action<Record> onRecord,
        out string? failure, out int blocks, List<int>? segmentLengths, Action<byte[]>? retainSegment, StreamSegmentSink? storeSegment,
        bool incremental,
        Func<byte[], byte[]>? inflateBatch = null, InflateBuffers? inflateInto = null)
    {
        failure = null;
        blocks = 0;
        try
        {
            var input = open();
            Require(input.U32() == 9 && input.U32() == 0, "format");
            var keys = new HashSet<string>();
            var scratch = new InflateScratch();
            using var prefetch = (retainSegment != null || storeSegment != null)
                && (inflateInto != null || inflateBatch != null || (!incremental && !OperatingSystem.IsBrowser()))
                ? new SegmentPrefetch(tags, inflateBatch, inflateInto) : null;
            long inflated = 0; // bytes of records already emitted
            using var chain = new MemoryStream();
            while (true)
            {
                Require(input.U16() == tags.ContentMarker, "content-marker");
                uint pointer = input.U32();
                Require(pointer is 0 or uint.MaxValue, "content-key-pointer");
                if (pointer != 0) Require(input.U16() == tags.ContentKey, "content-key-class");
                uint expectedOwners = input.U32();
                string key = pointer == 0 ? "" : Convert.ToHexString(input.Bytes(16));
                if (expectedOwners == uint.MaxValue)
                {
                    Require(pointer == 0 && blocks > 0, "terminal-marker");
                    // what follows the terminal is no part of the stream (measured: 432 of 434 partition streams of 52 files have bytes after it)
                    return true;
                }
                Require((blocks != 0 || pointer == 0) && keys.Add(key), "map-key");
                HashSet<ulong>[] owners = [new(), new(), new()];
                uint? chainIndex = null;
                long countSum = 0, sizeSum = 0, actualCount = 0, actualSize = 0;
                while (true)
                {
                    bool prefetched = prefetch?.Prepare(input) == true;
                    Require(input.U16() == tags.SegmentMarker, "segment-marker");
                    uint flags = input.U32(), count = input.U32(), size = input.U32(), unc = input.U32();
                    if (size == 0)
                    {
                        Require(flags == 0 && count == 0 && unc == 0 && chainIndex == null, "empty-segment");
                        break;
                    }
                    Require(size >= 8 && size <= int.MaxValue, "segment-length");
                    uint index = input.U32();
                    input.U32(); // the opaque value of the deposit is neither an owner nor a length
                    Require(index is >= 101 and <= 103, "segment-index");
                    int payloadLength = (int)size - 8;
                    ReadOnlyMemory<byte> payload = default;
                    if (prefetched) input.SkipPayload(payloadLength);
                    else payload = input.Take(payloadLength);
                    Require(input.U16() == tags.SegmentCheckback && input.U32() == size, "segment-checkback");
                    uint mode = flags & 3;
                    if (mode is 0 or 2) Require(chainIndex == null, "chain-start");
                    else Require(chainIndex == index, "chain-continuation");
                    chainIndex = index;
                    ReadOnlyMemory<byte> decoded = default;
                    if (!prefetched)
                    {
                        int before = (int)chain.Length;
                        Inflate(payload, chain, scratch);
                        int length = (int)chain.Length - before;
                        segmentLengths?.Add(length);
                        var inflatedSegment = chain.GetBuffer().AsSpan(before, length);
                        retainSegment?.Invoke(inflatedSegment.ToArray());
                        storeSegment?.Invoke(inflatedSegment);
                    }
                    else
                    {
                        decoded = prefetch!.Take();
                        Require(chain.Length + decoded.Length <= int.MaxValue, "gzip-length");
                        segmentLengths?.Add(decoded.Length);
                        if (retainSegment != null)
                            retainSegment(MemoryMarshal.TryGetArray(decoded, out var owned)
                                && owned.Array is { } array && array.Length == owned.Count ? array : decoded.ToArray());
                        storeSegment?.Invoke(decoded.Span);
                        if (mode != 0) chain.Write(decoded.Span);
                    }
                    countSum += count;
                    sizeSum += unc;
                    bool final = mode is 0 or 1;
                    if (!final && !incremental) continue;

                    ReadOnlyMemory<byte> memory = prefetched && mode == 0
                        ? decoded : chain.GetBuffer().AsMemory(0, checked((int)chain.Length));
                    var records = new Cursor(memory);
                    int committed = 0;
                    int headerSize = idWidth + (index == 101 ? 4 : 8);
                    while (records.Remaining > 0)
                    {
                        if (!final && records.Remaining < headerSize) break;
                        ulong owner = idWidth == 8 ? records.U64() : records.U32();
                        uint extra = index != 101 ? records.U32() : 0;
                        uint bodySize = records.U32();
                        Require(bodySize <= int.MaxValue, "record-length");
                        if (!final && records.Remaining < (long)bodySize + 4) break;
                        int bodyAt = (int)records.Position;
                        records.Bytes((int)bodySize);
                        Require(records.U32() == bodySize, "record-footer");
                        actualCount++;
                        actualSize += bodySize;
                        // the channel census only counts real owners; the id -1 record is the chain terminator of the block
                        bool terminator = owner == (idWidth == 8 ? ulong.MaxValue : uint.MaxValue);
                        if (!terminator) owners[index - 101].Add(owner);
                        int finish = (int)records.Position;
                        onRecord(new Record(blocks, key, (int)index, owner, extra, memory.Slice(bodyAt, (int)bodySize),
                            memory.Slice(committed, finish - committed), inflated + committed));
                        committed = finish;
                    }
                    inflated += committed;
                    // A record may straddle many members; retain only its unfinished suffix between members.
                    // With nothing committed, the unfinished record is already at the front of the chain.
                    int remaining = memory.Length - committed;
                    if (committed != 0 && remaining != 0)
                        memory.Span[committed..].CopyTo(chain.GetBuffer());
                    chain.SetLength(remaining);
                    chain.Position = chain.Length;
                    if (!final) continue;
                    Require(actualCount == countSum && actualSize == sizeSum, "chain-counts");
                    chainIndex = null;
                    countSum = sizeSum = actualCount = actualSize = 0;
                }
                Require(owners[0].Count == expectedOwners && owners[0].SetEquals(owners[1]) && owners[0].SetEquals(owners[2]), "owner-census");
                Require(input.U16() == tags.SignatureMarker, "signature-marker");
                input.Skip(input.U32());
                input.Skip(2L * input.U32());
                blocks++;
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or SharpZipBaseException or OverflowException)
        {
            failure = exception.Message;
            return false;
        }
    }

    /// <summary>The stream without its 353-byte page tails (<see cref="PagedGzipStream.RemoveSegments"/>). A stream that ends
    /// exactly at a tail position has a final tail that does not carry the zero tag of the others (measured: the 270th tail of
    /// a 2022 partition); it is removed only when it is the last bytes of the stream, and the block framing
    /// that follows rejects a wrong removal.</summary>
    internal static byte[]? RemoveTails(byte[] raw)
    {
        long last = PagedGzipStream.PageDataLength + (long)((raw.Length - PagedGzipStream.PageDataLength) / PagedGzipStream.PageStride) * PagedGzipStream.PageStride;
        if (raw.Length > PagedGzipStream.PageDataLength && last + PagedGzipStream.SegmentLength == raw.Length
            && PagedGzipStream.RemoveSegments(raw[..(int)last]) is { } body) return body;
        return PagedGzipStream.RemoveSegments(raw);
    }

    // A verified member is independent of its neighbours. Look ahead only for work
    // scheduling, then let the main cursor commit records and report failures in order.
    private sealed class SegmentPrefetch(Tags tags, Func<byte[], byte[]>? inflateBatch, InflateBuffers? inflateInto) : IDisposable
    {
        private const int BatchSize = 128;
        private const int BatchBytes = 32 * 1024 * 1024;
        // The compressed budget excludes the 26-byte header and 6-byte footer. Count
        // all framing, even skipped signatures, against the span the page cache can replay.
        private const int LookaheadBytes = BatchBytes + (BatchSize + 1) * 32;
        internal const int PageCacheLength =
            (LookaheadBytes + PagedGzipStream.PageDataLength - 1) / PagedGzipStream.PageDataLength + 1;
        private readonly record struct Member(long Start, long PayloadStart, int PackedLength, int DecodedLength,
            ReadOnlyMemory<byte> Payload);
        private readonly List<Member> _batch = new(BatchSize);
        private readonly ReadOnlyMemory<byte>[] _decoded = new ReadOnlyMemory<byte>[BatchSize];
        private readonly string?[] _errors = new string?[BatchSize];
        private readonly ThreadLocal<InflateScratch> _scratch = new(() => new InflateScratch());
        private int _next;

        private bool UseBrowser => inflateInto != null || inflateBatch != null;
        private bool _browserUnavailable;

        internal bool Prepare(Cursor input)
        {
            if (_browserUnavailable) return false;
            // An empty segment ends a block without consuming a member of the batch.
            if (_next < _batch.Count && input.Position <= _batch[_next].Start)
                return input.Position == _batch[_next].Start;
            Fill(input.Fork());
            return _batch.Count != 0;
        }

        internal ReadOnlyMemory<byte> Take()
        {
            int index = _next++;
            if (_errors[index] is { } error) throw new InvalidDataException(error);
            var output = _decoded[index];
            _decoded[index] = default;
            return output;
        }

        // A browser round trip can cover several small family documents. Only look
        // through a complete signature and keyed header. WalkCore still validates
        // the block, its owners and the key before taking any of the next members.
        private bool TryNextBlock(Cursor cursor, long leave)
        {
            const int keyedHeader = 2 + 4 + 2 + 4 + 16;
            if (cursor.Remaining - leave < 10 + keyedHeader || cursor.U16() != tags.SignatureMarker) return false;
            uint bytes = cursor.U32();
            if (cursor.Remaining - leave < bytes + 4L + keyedHeader) return false;
            cursor.Skip(bytes);
            long chars = 2L * cursor.U32();
            if (cursor.Remaining - leave < chars + keyedHeader) return false;
            cursor.Skip(chars);
            if (cursor.U16() != tags.ContentMarker || cursor.U32() != uint.MaxValue
                || cursor.U16() != tags.ContentKey || cursor.U32() == uint.MaxValue) return false;
            cursor.Skip(16);
            return true;
        }

        private void Fill(Cursor cursor)
        {
            _batch.Clear();
            _next = 0;
            long expectedBytes = 0, packedBytes = sizeof(int);
            long leave = UseBrowser ? Math.Max(0, cursor.Remaining - LookaheadBytes) : 0;
            while (_batch.Count < BatchSize && cursor.Remaining - leave >= 18)
            {
                long position = cursor.Position;
                if (cursor.U16() != tags.SegmentMarker) break;
                uint size;
                if (UseBrowser)
                {
                    var header = cursor.Bytes(16);
                    size = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
                    if (size == 0 && _batch.Count != 0 && header.IndexOfAnyExcept((byte)0) < 0
                        && TryNextBlock(cursor, leave)) continue;
                }
                else
                {
                    cursor.Skip(8); // The main walk validates flags and counts.
                    size = cursor.U32();
                    cursor.Skip(4);
                }
                if (size < 26 || size > int.MaxValue || cursor.Remaining - leave < size + 6L) break;
                if (cursor.U32() is not (101 or 102 or 103)) break;
                cursor.Skip(4);
                long lengthWithMember = packedBytes + sizeof(int) + size - 8;
                if (UseBrowser && lengthWithMember > BatchBytes) break;
                long payloadStart = cursor.Position;
                int length = (int)size - 8;
                ReadOnlyMemory<byte> member = default;
                bool validHeader;
                uint decoded;
                if (UseBrowser)
                {
                    // WalkStream already keeps the entire lookahead in StreamPages.
                    // Read it in order, then copy directly into the final worker packet.
                    validHeader = cursor.Bytes(10).SequenceEqual(GzipHeader);
                    cursor.SkipCached(length - 10 - sizeof(uint));
                    decoded = cursor.U32();
                }
                else
                {
                    member = cursor.Take(length);
                    validHeader = member.Span[..10].SequenceEqual(GzipHeader);
                    decoded = BinaryPrimitives.ReadUInt32LittleEndian(member.Span[^4..]);
                }
                if (cursor.U16() != tags.SegmentCheckback || cursor.U32() != size || !validHeader) break;
                long nextExpected = expectedBytes + decoded;
                if (nextExpected > BatchBytes) break;
                expectedBytes = nextExpected;
                packedBytes = lengthWithMember;
                _batch.Add(new(position, payloadStart, length, (int)decoded, member));
            }
            if (_batch.Count <= 1)
            {
                _batch.Clear();
                return;
            }

            if (UseBrowser)
            {
                if (!TryBrowserInflate(cursor, (int)packedBytes, (int)expectedBytes))
                {
                    _browserUnavailable = true;
                    _batch.Clear();
                }
                return;
            }

            Parallel.For(0, _batch.Count, index =>
            {
                var scratch = _scratch.Value!;
                scratch.Output.SetLength(0);
                _errors[index] = null;
                try
                {
                    Inflate(_batch[index].Payload, scratch.Output, scratch);
                    _decoded[index] = scratch.Output.ToArray();
                }
                catch (Exception exception) when (exception is InvalidDataException or SharpZipBaseException or OverflowException)
                {
                    _decoded[index] = default;
                    _errors[index] = exception.Message;
                }
            });
        }

        private bool TryBrowserInflate(Cursor cursor, int packedBytes, int expectedBytes)
        {
            if (expectedBytes == 0) return false;
            var packet = inflateInto?.GetPacket(packedBytes) ?? GC.AllocateUninitializedArray<byte>(packedBytes);
            BinaryPrimitives.WriteInt32LittleEndian(packet, _batch.Count);
            int position = sizeof(int) * (1 + _batch.Count);
            for (int i = 0; i < _batch.Count; i++)
            {
                var member = _batch[i];
                BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(sizeof(int) * (1 + i)), member.PackedLength);
                cursor.ReadPaged(member.PayloadStart, packet.AsSpan(position, member.PackedLength));
                position += member.PackedLength;
            }

            ReadOnlyMemory<byte> result = inflateInto != null
                ? inflateInto.Inflate(packedBytes, expectedBytes) : inflateBatch!(packet);
            if (result.Length != expectedBytes) return false;
            position = 0;
            for (int i = 0; i < _batch.Count; i++)
            {
                int length = _batch[i].DecodedLength;
                _decoded[i] = result.Slice(position, length);
                position += length;
            }
            return true;
        }

        public void Dispose() => _scratch.Dispose();
    }

    private sealed class InflateScratch
    {
        internal readonly Inflater Inflater = new(noHeader: true);
        internal readonly Crc32 Crc = new();
        internal readonly byte[] Buffer = new byte[32768];
        internal readonly MemoryStream Output = new();
    }

    private static void Inflate(ReadOnlyMemory<byte> member, MemoryStream chain, InflateScratch scratch)
    {
        var payload = member.Span;
        Require(payload.Length >= 18 && payload[..10].SequenceEqual(GzipHeader), "gzip-header");
        uint expectedCrc = BinaryPrimitives.ReadUInt32LittleEndian(payload[^8..]);
        uint expectedLength = BinaryPrimitives.ReadUInt32LittleEndian(payload[^4..]);
        // shortcut: independently compressed members only; dictionary-dependent members reject
        // admission until their shared-window contract is implemented and tested.
        var inflater = scratch.Inflater;
        inflater.Reset();
        // The deflate data is read where it lies; the inflater stays inside the range it is given.
        var deflate = member[10..^8];
        if (MemoryMarshal.TryGetArray(deflate, out var data)) inflater.SetInput(data.Array!, data.Offset, data.Count);
        else inflater.SetInput(deflate.ToArray());
        var crc = scratch.Crc;
        crc.Reset();
        byte[] buffer = scratch.Buffer;
        long length = 0;
        while (!inflater.IsFinished)
        {
            int count;
            try { count = inflater.Inflate(buffer); }
            // the inflater indexes its code tables with unchecked lengths of a corrupt dynamic header
            catch (IndexOutOfRangeException) { throw new InvalidDataException("gzip-deflate"); }
            Require(count > 0 || inflater.IsFinished, "gzip-deflate");
            length += count;
            Require(length <= expectedLength && chain.Length + count <= int.MaxValue, "gzip-length");
            crc.Update(new ArraySegment<byte>(buffer, 0, count));
            chain.Write(buffer, 0, count);
        }
        Require(inflater.RemainingInput == 0 && length == expectedLength && crc.Value == expectedCrc, "gzip-crc-length-or-extent");
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException(reason);
    }

    private sealed class Cursor
    {
        private readonly ReadOnlyMemory<byte> bytes;
        private readonly bool paged;
        private readonly long length;
        private readonly Stream? stream;
        private readonly StreamPages? pages;
        private readonly byte[] scalar = new byte[16];

        // Replay the pages that lookahead just read. Seeking back on a CFB stream
        // restarts its FAT chain, even when the bytes are cached in the browser.
        private sealed class StreamPages(int capacity)
        {
            private readonly byte[]?[] buffers = new byte[capacity][];
            private readonly long[] starts = new long[capacity];

            internal byte[] Get(Stream input, long start, long length)
            {
                int slot = (int)(start / PagedGzipStream.PageDataLength % capacity);
                var bytes = buffers[slot];
                if (bytes != null && starts[slot] == start) return bytes;
                bytes ??= new byte[PagedGzipStream.PageDataLength];
                input.Position = PhysicalOffset(start);
                input.ReadExactly(bytes.AsSpan(0, (int)Math.Min(bytes.Length, length - start)));
                starts[slot] = start;
                buffers[slot] = bytes;
                return bytes;
            }
        }

        internal Cursor Fork() => (Cursor)MemberwiseClone();

        internal void SkipPayload(int count)
        {
            Require(count >= 0 && count <= Remaining, "bounds");
            Position += count;
        }

        internal Cursor(ReadOnlyMemory<byte> bytes, bool paged = false)
        {
            this.bytes = bytes;
            this.paged = paged;
            length = paged ? PayloadLength(bytes.Span) : bytes.Length;
        }

        internal Cursor(Stream stream, bool lookahead, long? verifiedPayloadLength)
        {
            this.stream = stream;
            paged = true;
            pages = new StreamPages(lookahead ? SegmentPrefetch.PageCacheLength : 1);
            if (verifiedPayloadLength is long payloadLength)
            {
                length = payloadLength;
                return;
            }
            long rawLength = stream.Length;
            long tails = 0;
            Span<byte> tag = stackalloc byte[2];
            for (long offset = PagedGzipStream.PageDataLength; offset < rawLength;)
            {
                long remaining = rawLength - offset;
                Require(remaining >= PagedGzipStream.SegmentLength, "page-framing");
                if (remaining > PagedGzipStream.SegmentLength)
                {
                    stream.Position = offset;
                    stream.ReadExactly(tag);
                    Require(tag[0] == 0 && (tag[1] & 0x0f) == 0, "page-framing");
                }
                tails++;
                if (remaining <= PagedGzipStream.PageStride) break;
                offset += PagedGzipStream.PageStride;
            }
            length = rawLength - tails * PagedGzipStream.SegmentLength;
        }

        internal long Position { get; private set; }
        internal long Remaining => length - Position;
        internal ReadOnlySpan<byte> Bytes(int count)
        {
            if (stream == null) return Take(count).Span;
            Require(count >= 0 && count <= Remaining && count <= scalar.Length, "bounds");
            var target = scalar.AsSpan(0, count);
            ReadPaged(Position, target);
            Position += count;
            return target;
        }

        /// <summary>The next <paramref name="count"/> bytes: a view of the stream where they lie, a copy only when a page tail runs through them.</summary>
        internal ReadOnlyMemory<byte> Take(int count)
        {
            long start = Position;
            SkipPayload(count);
            if (count == 0) return default;
            if (stream != null)
            {
                var result = new byte[count];
                ReadPaged(start, result);
                return result;
            }
            if (!paged) return bytes.Slice((int)start, count);

            int inPage = (int)(start % PagedGzipStream.PageDataLength);
            int available = PagedGzipStream.PageDataLength - inPage;
            if (count <= available) return bytes.Slice((int)PhysicalOffset(start), count);

            // The inflater needs one contiguous gzip member. Only values spanning a page tail need a copy.
            var value = new byte[count];
            for (int copied = 0; copied < count;)
            {
                long offset = start + copied;
                int take = Math.Min(count - copied, PagedGzipStream.PageDataLength - (int)(offset % PagedGzipStream.PageDataLength));
                bytes.Span.Slice((int)PhysicalOffset(offset), take).CopyTo(value.AsSpan(copied));
                copied += take;
            }
            return value;
        }
        internal ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Bytes(2));
        internal uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Bytes(4));
        internal ulong U64() => BinaryPrimitives.ReadUInt64LittleEndian(Bytes(8));
        internal void Skip(long count)
        {
            Require(count >= 0 && count <= Remaining, "signature-bounds");
            Position += count;
        }

        private static long PhysicalOffset(long logicalOffset) => logicalOffset
            + logicalOffset / PagedGzipStream.PageDataLength * PagedGzipStream.SegmentLength;

        // Skipping a member by seeking to its trailer would leave holes in the cache.
        // Filling them later would restart the underlying compound file chain.
        internal void SkipCached(int count)
        {
            long start = Position;
            SkipPayload(count);
            for (long page = start - start % PagedGzipStream.PageDataLength; page < Position; page += PagedGzipStream.PageDataLength)
                pages!.Get(stream!, page, length);
        }

        internal void ReadPaged(long offset, Span<byte> target)
        {
            while (!target.IsEmpty)
            {
                int inside = (int)(offset % PagedGzipStream.PageDataLength);
                long start = offset - inside;
                byte[] bytes = pages!.Get(stream!, start, length);
                int count = Math.Min(target.Length, bytes.Length - inside);
                bytes.AsSpan(inside, count).CopyTo(target);
                target = target[count..];
                offset += count;
            }
        }

        private static int PayloadLength(ReadOnlySpan<byte> raw)
        {
            int tails = 0;
            for (long offset = PagedGzipStream.PageDataLength; offset < raw.Length; offset += PagedGzipStream.PageStride)
            {
                // A complete tail at the very end is allowed to have a different tag, as in RemoveTails.
                Require(raw.Length - offset == PagedGzipStream.SegmentLength || PagedGzipStream.HoldsSegment(raw, offset), "page-framing");
                tails++;
            }
            return raw.Length - tails * PagedGzipStream.SegmentLength;
        }
    }
}
