using System.Buffers;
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
/// The record count of a chain is the sum of its segments' record counts, and the sum of their uncompressed lengths is the
/// sum of the record sizes. Before Revit 2018 the schema has no SignatureMarker class, a block ends at its empty segment
/// without a signature, and the uncompressed lengths count 4 more bytes per record (<see cref="Tags.Unsigned"/>).
/// The null-key map holds the project's own elements; each keyed block is the document of one loaded family, whose records
/// must not be taken for project elements (the same element id occurs in several keyed blocks).
/// Every length, count, CRC and ISIZE is checked; any violation fails the whole stream (null with a reason).
/// </summary>
internal static partial class PartitionFraming
{
    private static ReadOnlySpan<byte> GzipHeader => [0x1f, 0x8b, 8, 0, 0, 0, 0, 0, 0, 0x0b];

    internal readonly record struct Tags(ushort ContentMarker, ushort ContentKey, ushort SegmentMarker, ushort SegmentCheckback, ushort SignatureMarker)
    {
        /// <summary>The framing of a schema without a SignatureMarker class (before Revit 2018): no block has a signature, and a
        /// chain's declared size is its record sizes plus 4 bytes per record. <see cref="SignatureMarker"/> is 0 then.</summary>
        internal bool Unsigned { get; init; }
    }

    /// <summary>One record of channel 101..103. <see cref="Block"/> is the index of the content block, 0 = the null-key map.</summary>
    /// <summary><see cref="Offset"/> is the position of the whole item (owner to closing size) in the partition's inflated stream,
    /// that is the concatenation of every segment's output in file order; the item is <c>Item.Length</c> bytes there.</summary>
    internal readonly record struct Record(int Block, string Key, int Channel, ulong Owner, uint Extra, ReadOnlyMemory<byte> Body, ReadOnlyMemory<byte> Item, long Offset);

    /// <summary>Where a record of the null-key map lies: its channel, owner, and the whole item (owner to closing size) at <see cref="Offset"/>
    /// for <see cref="Length"/> bytes in the stream's inflated output.</summary>
    internal readonly record struct ProjectItem(int Channel, ulong Owner, long Offset, int Length);

    internal readonly record struct FamilyItem(string ContentKey, ProjectItem Item);

    internal delegate byte[]? CrossingRecordBuffer(ReadOnlySpan<byte> prefix, int length);

    /// <summary>A partition stream read by its framing: the output of every segment in file order, and the records of the project's own block
    /// (the null-key map) in file order, without the chain terminators. The records of the keyed blocks (loaded family documents) are not listed.
    /// <see cref="IdWidth"/> is the byte width of the owner the walk read; <see cref="Partition"/> is the partition stream number when known.</summary>
    internal sealed record Framed(IReadOnlyList<byte[]> Segments, List<ProjectItem> Items, int IdWidth, int? Partition = null)
    {
        internal IReadOnlyList<FamilyItem> FamilyEntityCandidates { get; init; } = [];
        internal IReadOnlySet<string>? FamilyKeys { get; init; }
        /// <summary>Records of channel 101 in the keyed blocks (loaded family documents), chain terminators left out; counted only
        /// when the walk is asked to.</summary>
        internal int KeyedRecordCount { get; init; }

        private long[]? starts;
        internal List<(string Key, ProjectItem Item)>? FamilyAnnotationItems { get; init; }

        /// <summary>Where the bytes of the item are: in its segment when it lies in one, else in a copy (an item can run into the next segment
        /// of its chain); Copied tells which.</summary>
        internal (byte[] Data, int Start, bool Copied) Bytes(ProjectItem item) => Bytes(item, null);

        // A synchronous consumer can lend storage for a crossing record. Only item.Length bytes belong to it.
        internal (byte[] Data, int Start, bool Copied) Bytes(ProjectItem item, CrossingRecordBuffer? borrow)
        {
            if (starts == null)
            {
                var at = new long[Segments.Count];
                for (int i = 1; i < at.Length; i++) at[i] = at[i - 1] + Segments[i - 1].Length;
                starts = at;
            }
            int s = Array.BinarySearch(starts, item.Offset);
            if (s < 0) s = ~s - 1;
            while (s < starts.Length - 1 && starts[s + 1] <= item.Offset && Segments[s].Length == 0) s++;
            int from = (int)(item.Offset - starts[s]);
            if (from + (long)item.Length <= Segments[s].Length) return (Segments[s], from, false);
            var copy = borrow?.Invoke(Segments[s].AsSpan(from), item.Length) ?? new byte[item.Length];
            for (int done = 0; done < item.Length; s++, from = 0)
            {
                int n = Math.Min(item.Length - done, Segments[s].Length - from);
                Buffer.BlockCopy(Segments[s], from, copy, done, n);
                done += n;
            }
            return (copy, 0, true);
        }
    }

    /// <summary>The marker classes of the schema, or null when one is missing. A schema without SignatureMarker gives the
    /// <see cref="Tags.Unsigned"/> framing only when <paramref name="allowUnsigned"/> is set: the editors and writers of partition
    /// streams expect a signature in every block.</summary>
    internal static Tags? TagsOf(FormatsSchema schema, bool allowUnsigned = false)
    {
        ushort? Id(string name) => schema.IdOf(name) is int id and <= ushort.MaxValue ? (ushort)id : null;
        if (Id("ContentMarker") is not { } cm || Id("ContentKey") is not { } ck || Id("SegmentMarker") is not { } sm
            || Id("SegmentCheckback") is not { } sc) return null;
        if (Id("SignatureMarker") is { } sig) return new Tags(cm, ck, sm, sc, sig);
        return allowUnsigned && schema.IdOf("SignatureMarker") == null ? new Tags(cm, ck, sm, sc, 0) { Unsigned = true } : null;
    }

    /// <summary>Walks the stream; <paramref name="onRecord"/> sees every record of every block in file order. Returns false
    /// with the reason in <paramref name="failure"/> when the framing does not hold. <paramref name="idWidth"/> is 4 or 8.</summary>
    internal static bool Walk(byte[] raw, Tags tags, int idWidth, Action<Record> onRecord, out string? failure, out int blocks,
        List<int>? segmentLengths = null, List<byte[]>? segmentBytes = null) =>
        WalkCore(raw, null, tags, idWidth, onRecord, out failure, out blocks, segmentLengths, segmentBytes);

    internal sealed record BlockCallbacks(Action<int, string, uint> Begin,
        Action<int, uint, uint> BeginChain, Action EndChain, Action End);

    private static readonly bool UseStreamedRecords = Environment.GetEnvironmentVariable("RVTIO_STREAM_PARTITION_RECORDS") switch
    {
        "1" => true,
        "0" => false,
        _ => OperatingSystem.IsBrowser(),
    };

    private static readonly bool UseBufferedPages = Environment.GetEnvironmentVariable("RVTIO_PARTITION_PAGE_WINDOW") switch
    {
        "1" => true,
        "0" => false,
        _ => OperatingSystem.IsBrowser(),
    };

    // Record bytes are borrowed for the callback. An admitted omission still visits the owner
    // and checks the complete framing, but the callback receives empty Body and Item.
    internal static bool WalkStream(Stream stored, Tags tags, int idWidth, Action<Record> onRecord,
        out string? failure, out int blocks, BlockCallbacks? onBlock = null, MemoryStream? chainBuffer = null,
        IReadOnlySet<ulong>? omitBodiesForOwners = null, bool? streamRecords = null,
        Action<ReadOnlyMemory<byte>, int>? validatePage = null, bool? bufferPages = null) =>
        WalkCore(default, stored, tags, idWidth, onRecord, out failure, out blocks, null, null, onBlock, chainBuffer,
            streamRecords ?? UseStreamedRecords, omitBodiesForOwners, validatePage: validatePage, bufferPages: bufferPages);

    internal static bool VerifyStreamRecords(Stream stored, Tags tags, int idWidth, out string? failure,
        Action<ReadOnlyMemory<byte>, int>? validatePage = null, bool? bufferPages = null) =>
        WalkCore(default, stored, tags, idWidth, static _ => { }, out failure, out _, null, null,
            streamRecords: true, verifyChecksums: true, validatePage: validatePage, bufferPages: bufferPages);

    private static bool WalkCore(ReadOnlyMemory<byte> raw, Stream? stored, Tags tags, int idWidth, Action<Record> onRecord,
        out string? failure, out int blocks, List<int>? segmentLengths, List<byte[]>? segmentBytes,
        BlockCallbacks? onBlock = null, MemoryStream? chainBuffer = null, bool streamRecords = false,
        IReadOnlySet<ulong>? omitBodiesForOwners = null, bool verifyChecksums = false,
        Action<ReadOnlyMemory<byte>, int>? validatePage = null, bool? bufferPages = null)
    {
        failure = null;
        blocks = 0;
        try
        {
            using var pages = stored is null ? null : new PartitionPages(stored, validatePage,
                bufferPages ?? UseBufferedPages);
            var input = new Cursor(raw, paged: true, pages);
            Require(input.U32() == 9 && input.U32() == 0, "format");
            var keys = new HashSet<string>();
            var scratch = new InflateScratch();
#if RVTIO_EXACT_ZLIB
            if (stored is not null && ExactBrowserGzip.Enabled)
                scratch.ExactBuffer = new byte[ExactBrowserGzip.BufferSize];
#endif
            using var prefetch = segmentBytes == null || OperatingSystem.IsBrowser() ? null : new SegmentPrefetch(tags);
            var recordSequence = streamRecords ? new RecordSequence(idWidth, onRecord, omitBodiesForOwners, verifyChecksums) : null;
            long inflated = 0; // output of all finished chains
            // One buffer for every chain of the stream: a chain is read by onRecord while it lies there and is gone with the next.
            using var ownedBuffer = chainBuffer is null ? new MemoryStream() : null;
            var chain = chainBuffer ?? ownedBuffer!;
            chain.SetLength(0);
            chain.Position = 0;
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
                    pages?.CheckRemainingTails();
                    // what follows the terminal is no part of the stream (measured: 432 of 434 partition streams of 52 files have bytes after it)
                    return true;
                }
                Require((blocks != 0 || pointer == 0) && keys.Add(key), "map-key");
                onBlock?.Begin(blocks, key, expectedOwners);
                HashSet<ulong>[] owners = [new(), new(), new()];
                uint? chainIndex = null;
                long countSum = 0, sizeSum = 0;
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
                    uint opaque = input.U32(); // neither an owner nor a length
                    Require(index is >= 101 and <= 103, "segment-index");
                    int payloadLength = (int)size - 8;
                    ReadOnlyMemory<byte> payload = default;
                    if (prefetched) input.SkipPayload(payloadLength);
                    else payload = input.TakePayload(payloadLength);
                    Require(input.U16() == tags.SegmentCheckback && input.U32() == size, "segment-checkback");
                    uint mode = flags & 3;
                    if (mode is 0 or 2)
                    {
                        Require(chainIndex == null, "chain-start");
                        onBlock?.BeginChain((int)index, flags & ~3u, opaque);
                        recordSequence?.Begin(blocks, key, (int)index, owners[index - 101], inflated);
                    }
                    else Require(chainIndex == index, "chain-continuation");
                    chainIndex = index;
                    countSum += count;
                    sizeSum += unc;
                    if (recordSequence != null)
                    {
                        recordSequence.Read(Inflate(payload, chain, scratch, streamRecords: true));
                        chain.SetLength(0);
                        chain.Position = 0;
                        if (mode is not (0 or 1)) continue;
                        inflated += recordSequence.End(countSum, DeclaredBodies(tags, countSum, sizeSum));
                        onBlock?.EndChain();
                        chainIndex = null;
                        countSum = sizeSum = 0;
                        continue;
                    }
                    byte[]? decoded = prefetched ? prefetch!.Take() : null;
                    if (decoded == null)
                    {
                        int before = (int)chain.Length;
                        Inflate(payload, chain, scratch);
                        int length = (int)chain.Length - before;
                        segmentLengths?.Add(length);
                        segmentBytes?.Add(chain.GetBuffer().AsSpan(before, length).ToArray());
                    }
                    else
                    {
                        Require(chain.Length + decoded.Length <= int.MaxValue, "gzip-length");
                        segmentLengths?.Add(decoded.Length);
                        segmentBytes!.Add(decoded);
                        if (mode != 0) chain.Write(decoded);
                    }
                    if (mode is not (0 or 1)) continue;

                    var memory = decoded != null && mode == 0
                        ? decoded.AsMemory() : chain.GetBuffer().AsMemory(0, checked((int)chain.Length));
                    var records = new Cursor(memory);
                    long actualCount = 0, actualSize = 0;
                    while (records.Remaining > 0)
                    {
                        int begin = records.Position;
                        ulong owner = idWidth == 8 ? records.U64() : records.U32();
                        uint extra = index != 101 ? records.U32() : 0;
                        uint bodySize = records.U32();
                        Require(bodySize <= int.MaxValue, "record-length");
                        int bodyAt = records.Position;
                        records.Bytes((int)bodySize);
                        Require(records.U32() == bodySize, "record-footer");
                        actualCount++;
                        actualSize += bodySize;
                        // the channel census only counts real owners; the id -1 record is the chain terminator of the block
                        bool terminator = owner == (idWidth == 8 ? ulong.MaxValue : uint.MaxValue);
                        if (!terminator) owners[index - 101].Add(owner);
                        onRecord(new Record(blocks, key, (int)index, owner, extra, memory.Slice(bodyAt, (int)bodySize), memory.Slice(begin, records.Position - begin), inflated + begin));
                    }
                    Require(actualCount == countSum && actualSize == DeclaredBodies(tags, countSum, sizeSum), "chain-counts");
                    onBlock?.EndChain();
                    inflated += memory.Length;
                    chain.SetLength(0);
                    chain.Position = 0;
                    chainIndex = null;
                    countSum = sizeSum = 0;
                }
                Require(owners[0].Count == expectedOwners && owners[0].SetEquals(owners[1]) && owners[0].SetEquals(owners[2]), "owner-census");
                if (!tags.Unsigned)
                {
                    Require(input.U16() == tags.SignatureMarker, "signature-marker");
                    input.Skip(input.U32());
                    input.Skip(2L * input.U32());
                }
                onBlock?.End();
                blocks++;
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException or SharpZipBaseException or OverflowException)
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
    private sealed class SegmentPrefetch(Tags tags) : IDisposable
    {
        private const int BatchSize = 128;
        private const int BatchBytes = 32 * 1024 * 1024;
        private readonly List<(int Start, ReadOnlyMemory<byte> Payload)> _batch = new(BatchSize);
        private readonly byte[]?[] _decoded = new byte[BatchSize][];
        private readonly string?[] _errors = new string?[BatchSize];
        private readonly ThreadLocal<InflateScratch> _scratch = new(() => new InflateScratch());
        private int _next;

        internal bool Prepare(Cursor input)
        {
            if (_next < _batch.Count && _batch[_next].Start == input.Position) return true;
            Fill(input.Fork());
            return _batch.Count != 0;
        }

        internal byte[] Take()
        {
            int index = _next++;
            if (_errors[index] is { } error) throw new InvalidDataException(error);
            var output = _decoded[index]!;
            _decoded[index] = null;
            return output;
        }

        private void Fill(Cursor cursor)
        {
            _batch.Clear();
            _next = 0;
            long expectedBytes = 0;
            while (_batch.Count < BatchSize && cursor.Remaining >= 18)
            {
                int position = cursor.Position;
                if (cursor.U16() != tags.SegmentMarker) break;
                cursor.Skip(8); // The main walk validates flags and counts.
                uint size = cursor.U32();
                cursor.Skip(4);
                if (size < 26 || size > int.MaxValue || cursor.Remaining < size + 6L) break;
                if (cursor.U32() is not (101 or 102 or 103)) break;
                cursor.Skip(4);
                var member = cursor.Take((int)size - 8);
                if (cursor.U16() != tags.SegmentCheckback || cursor.U32() != size
                    || !member.Span[..10].SequenceEqual(GzipHeader)) break;
                expectedBytes += BinaryPrimitives.ReadUInt32LittleEndian(member.Span[^4..]);
                if (expectedBytes > BatchBytes) break;
                _batch.Add((position, member));
            }
            if (_batch.Count <= 1)
            {
                _batch.Clear();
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
                    _decoded[index] = null;
                    _errors[index] = exception.Message;
                }
            });
        }

        public void Dispose() => _scratch.Dispose();
    }

    private sealed class InflateScratch
    {
#if RVTIO_EXACT_ZLIB
        internal byte[]? ExactBuffer;
#endif
        internal readonly Inflater Inflater = new(noHeader: true);
        internal readonly Crc32 Crc = new();
        internal readonly byte[] Buffer = new byte[32768];
        internal readonly MemoryStream Output = new();
    }

    private static ReadOnlyMemory<byte> Inflate(
        ReadOnlyMemory<byte> member, MemoryStream chain, InflateScratch scratch, bool streamRecords = false)
    {
        var payload = member.Span;
        Require(payload.Length >= 18 && payload[..10].SequenceEqual(GzipHeader), "gzip-header");
        uint expectedCrc = BinaryPrimitives.ReadUInt32LittleEndian(payload[^8..]);
        uint expectedLength = BinaryPrimitives.ReadUInt32LittleEndian(payload[^4..]);
#if RVTIO_EXACT_ZLIB
        if (scratch.ExactBuffer is { } exact && ExactBrowserGzip.TryInflate(payload, exact, expectedLength))
        {
            // The streamed reader consumes this member before the next inflate reuses its buffer.
            if (streamRecords) return exact.AsMemory(0, (int)expectedLength);
            Require(chain.Length + expectedLength <= int.MaxValue, "gzip-length");
            // Preserve the managed decoder's chain growth. A member's trailer does not size the chain.
            for (int offset = 0; offset < (int)expectedLength; offset += scratch.Buffer.Length)
                chain.Write(exact, offset, Math.Min(scratch.Buffer.Length, (int)expectedLength - offset));
            return default;
        }
#endif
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
        return streamRecords ? chain.GetBuffer().AsMemory(0, (int)chain.Length) : default;
    }

    /// <summary>The record sizes a chain declares: the sum of its segments' uncompressed lengths, less the closing length word
    /// of every record in the framing of <see cref="Tags.Unsigned"/>.</summary>
    private static long DeclaredBodies(Tags tags, long count, long size) => tags.Unsigned ? size - 4 * count : size;

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException(reason);
    }

    private sealed class PartitionPages : IDisposable
    {
        private const int DataLength = PagedGzipStream.PageDataLength;
        private const int Stride = PagedGzipStream.PageStride;
        private const int WindowSize = 16 * Stride;
        private readonly Stream stored;
        private readonly long storedLength;
        private readonly long tailTagLimit;
        private readonly Action<ReadOnlyMemory<byte>, int>? validatePage;
        private readonly byte[] window;
        private int windowSize;
        private byte[] member = [];
        private ReadOnlyMemory<byte> page;
        private long windowStart = -1;
        private int windowLength;
        private long pageStart = -1;
        private long nextTail = DataLength;
        private long nextUnverifiedPage;

        internal PartitionPages(Stream stored, Action<ReadOnlyMemory<byte>, int>? validatePage, bool bufferPages)
        {
            this.stored = stored;
            this.validatePage = validatePage;
            storedLength = stored.Length;
            Require(storedLength % Stride <= DataLength, "page-framing");
            Length = checked((int)(storedLength - storedLength / Stride * PagedGzipStream.SegmentLength));
            // The last complete tail may have a different tag when the stream ends there.
            tailTagLimit = storedLength - PagedGzipStream.SegmentLength;
            windowSize = bufferPages && storedLength >= 4 * Stride ? WindowSize : Stride;
            window = ArrayPool<byte>.Shared.Rent(windowSize);
        }

        internal int Length { get; }

        internal ReadOnlyMemory<byte> ReadMember(int position, int length)
        {
            if (member.Length < length) member = new byte[length];
            Read(position, member.AsSpan(0, length));
            return member.AsMemory(0, length);
        }

        internal void CheckRemainingTails()
        {
            // The physical parity check covers bytes after the logical partition terminator as well.
            CheckPagesBefore(storedLength);
            CheckTailsBefore(tailTagLimit);
        }

        private void CheckPagesBefore(long limit)
        {
            if (validatePage is null) return;
            bool tailsValid = true;
            while (nextUnverifiedPage < limit)
            {
                long tail = nextUnverifiedPage + DataLength;
                int length = (int)Math.Min(Stride, storedLength - nextUnverifiedPage);
                var physical = ReadPage(nextUnverifiedPage, length);
                CheckPage(physical);
                if (nextTail == tail && tail < tailTagLimit)
                {
                    tailsValid &= IsTailTag(physical.Span.Slice(DataLength, 2));
                    nextTail += Stride;
                }
            }
            Require(tailsValid, "page-framing");
        }

        private void CheckPage(ReadOnlyMemory<byte> physical)
        {
            validatePage!(physical, (int)(nextUnverifiedPage / Stride));
            nextUnverifiedPage += physical.Length;
        }

        private void CheckTailsBefore(long offset)
        {
            Span<byte> tag = stackalloc byte[2];
            long limit = Math.Min(offset, tailTagLimit);
            while (nextTail < limit)
            {
                if (Contains(nextTail, tag.Length))
                    CheckTail(window.AsSpan((int)(nextTail - windowStart), tag.Length));
                else
                {
                    stored.Position = nextTail;
                    stored.ReadExactly(tag);
                    CheckTail(tag);
                }
                nextTail += Stride;
            }
        }

        private bool Contains(long offset, int length) =>
            offset >= windowStart && offset - windowStart <= windowLength - length;

        private ReadOnlyMemory<byte> ReadPage(long offset, int length)
        {
            if (!Contains(offset, length))
            {
                int count = windowSize == Stride ? length : (int)Math.Min(windowSize, storedLength - offset);
                stored.Position = offset;
                try
                {
                    stored.ReadExactly(window.AsSpan(0, count));
                }
                catch (IOException) when (count > length)
                {
                    // An unreadable range beyond the requested page must not affect its validation.
                    stored.Position = offset;
                    stored.ReadExactly(window.AsSpan(0, length));
                    count = length;
                    windowSize = Stride;
                }
                windowStart = offset;
                windowLength = count;
            }
            return window.AsMemory((int)(offset - windowStart), length);
        }

        internal void Read(int position, Span<byte> value)
        {
            while (!value.IsEmpty)
            {
                int within = position % DataLength;
                long start = position - within;
                if (pageStart != start)
                {
                    long physical = start / DataLength * Stride;
                    CheckPagesBefore(physical);
                    CheckTailsBefore(physical);
                    bool hasTailTag = nextTail == physical + DataLength && nextTail < tailTagLimit;
                    int length = validatePage != null ? (int)Math.Min(Stride, storedLength - physical)
                        : hasTailTag ? Stride : (int)Math.Min(DataLength, Length - start);
                    page = ReadPage(physical, length);
                    if (validatePage != null && nextUnverifiedPage == physical) CheckPage(page);
                    if (hasTailTag)
                    {
                        CheckTail(page.Span.Slice(DataLength, 2));
                        nextTail += Stride;
                    }
                    pageStart = start;
                }
                int count = Math.Min(DataLength - within, value.Length);
                page.Span.Slice(within, count).CopyTo(value);
                value = value[count..];
                position += count;
            }
        }

        private static void CheckTail(ReadOnlySpan<byte> tag) =>
            Require(IsTailTag(tag), "page-framing");

        private static bool IsTailTag(ReadOnlySpan<byte> tag) => tag[0] == 0 && (tag[1] & 0x0f) == 0;

        public void Dispose() => ArrayPool<byte>.Shared.Return(window);
    }

    private sealed class Cursor(ReadOnlyMemory<byte> bytes, bool paged = false, PartitionPages? pages = null)
    {
        private readonly int length = pages?.Length ?? (paged ? PayloadLength(bytes.Span) : bytes.Length);

        internal int Position { get; private set; }
        internal int Remaining => length - Position;
        internal ReadOnlySpan<byte> Bytes(int count) => Take(count).Span;
        internal Cursor Fork() => (Cursor)MemberwiseClone();

        internal void SkipPayload(int count)
        {
            Require(count >= 0 && count <= Remaining, "bounds");
            Position += count;
        }

        internal ReadOnlyMemory<byte> TakePayload(int count)
        {
            if (pages is null) return Take(count);
            int start = Position;
            SkipPayload(count);
            return pages.ReadMember(start, count);
        }

        /// <summary>The next <paramref name="count"/> bytes: a view of the stream where they lie, a copy only when a page tail runs through them.</summary>
        internal ReadOnlyMemory<byte> Take(int count)
        {
            int start = Position;
            SkipPayload(count);
            if (count == 0) return default;
            if (pages is not null)
            {
                var data = new byte[count];
                pages.Read(start, data);
                return data;
            }
            if (!paged) return bytes.Slice(start, count);

            int inPage = start % PagedGzipStream.PageDataLength;
            int available = PagedGzipStream.PageDataLength - inPage;
            if (count <= available) return bytes.Slice(PhysicalOffset(start), count);

            // The inflater needs one contiguous gzip member. Only values spanning a page tail need a copy.
            var value = new byte[count];
            for (int copied = 0; copied < count;)
            {
                int offset = start + copied;
                int take = Math.Min(count - copied, PagedGzipStream.PageDataLength - offset % PagedGzipStream.PageDataLength);
                bytes.Span.Slice(PhysicalOffset(offset), take).CopyTo(value.AsSpan(copied));
                copied += take;
            }
            return value;
        }
        internal ushort U16()
        {
            if (pages is null) return BinaryPrimitives.ReadUInt16LittleEndian(Bytes(2));
            Span<byte> value = stackalloc byte[2];
            int start = Position;
            SkipPayload(value.Length);
            pages.Read(start, value);
            return BinaryPrimitives.ReadUInt16LittleEndian(value);
        }
        internal uint U32()
        {
            if (pages is null) return BinaryPrimitives.ReadUInt32LittleEndian(Bytes(4));
            Span<byte> value = stackalloc byte[4];
            int start = Position;
            SkipPayload(value.Length);
            pages.Read(start, value);
            return BinaryPrimitives.ReadUInt32LittleEndian(value);
        }
        internal ulong U64() => BinaryPrimitives.ReadUInt64LittleEndian(Bytes(8));
        internal void Skip(long count)
        {
            Require(count >= 0 && count <= Remaining, "signature-bounds");
            Position += (int)count;
        }

        private static int PhysicalOffset(int logicalOffset) => logicalOffset
            + logicalOffset / PagedGzipStream.PageDataLength * PagedGzipStream.SegmentLength;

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
