using System.Buffers.Binary;
using System.Runtime.InteropServices;
using OpenMcdf;
using RvtIO.Parsing;
using RvtIO.Writing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Truncated and mutated partition streams are rejected with a reason: no exception escapes, no run takes long.</summary>
public class PartitionFramingFuzzTests
{
    private static PartitionFraming.Tags FramingTags()
    {
        var id = CoverageCensusTests.Id;
        return new PartitionFraming.Tags(id("ContentMarker"), id("ContentKey"), id("SegmentMarker"),
            id("SegmentCheckback"), id("SignatureMarker"));
    }

    // A tail as saved: the zero tag, then bytes of no meaning. The filler makes a walk that reads tail bytes as data fail.
    private static byte[] Tail()
    {
        var tail = new byte[PagedGzipStream.SegmentLength];
        tail.AsSpan(2).Fill(0xA5);
        return tail;
    }

    /// <summary>The stream as a saved partition holds it: a tail after every full page of data (<paramref name="finalTail"/>
    /// follows the last page too when it is given).</summary>
    private static byte[] WithTails(byte[] payload, byte[]? finalTail = null)
    {
        using var paged = new MemoryStream();
        for (int offset = 0; offset < payload.Length;)
        {
            int count = Math.Min(PagedGzipStream.PageDataLength, payload.Length - offset);
            paged.Write(payload, offset, count);
            offset += count;
            if (offset < payload.Length) paged.Write(Tail());
        }
        if (finalTail != null) paged.Write(finalTail);
        return paged.ToArray();
    }

    // What follows the terminal marker is no part of the stream, so padding moves the tails without changing the records.
    private static byte[] Padded(byte[] payload, int length)
    {
        Array.Resize(ref payload, length);
        return payload;
    }

    private static byte[] RandomBytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    // Three gzip members of two pages each, one per channel, so that the tails cut through members.
    private static byte[] LargePayload() => CoverageCensusTests.Partition(
        CoverageCensusTests.Block(false, CoverageCensusTests.R(1001, RandomBytes(2 * PagedGzipStream.PageDataLength, 42))));

    // Seven tails; the last one lies behind the records and is checked all the same.
    private static byte[] PaddedLargeStream() => WithTails(Padded(LargePayload(), 7 * PagedGzipStream.PageDataLength + 700));

    private static int[] TailOffsets(int length)
    {
        var offsets = new List<int>();
        for (long offset = PagedGzipStream.PageDataLength; offset < length; offset += PagedGzipStream.PageStride) offsets.Add((int)offset);
        return [.. offsets];
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, true)]
    public void ContainerVerificationRecordsOnlyCompletePageLayouts(int change, bool expected)
    {
        byte[] raw = PaddedLargeStream();
        int last = TailOffsets(raw.Length)[^1];
        switch (change)
        {
            case 1: raw[last] = 1; break;
            case 2: raw[last + 1] = 0x11; break;
            case 3: Array.Resize(ref raw, last + PagedGzipStream.SegmentLength - 1); break;
            case 4:
                Array.Resize(ref raw, last + PagedGzipStream.SegmentLength);
                raw[last] = 5;
                raw[last + 1] = 9;
                break;
        }
        using var file = new MemoryStream();
        using (var writable = RootStorage.Create(file, OpenMcdf.Version.V4, StorageModeFlags.LeaveOpen))
        {
            using var partition = writable.CreateStorage("Partitions").CreateStream("0");
            partition.Write(raw);
            using var other = writable.CreateStorage("Other").CreateStorage("Partitions").CreateStream("0");
            other.Write(raw);
        }

        var lengths = new Dictionary<string, (long Raw, long Payload)>(StringComparer.Ordinal);
        using var root = RvtContainerCheck.OpenVerified(file, "synthetic", out _, streamPartitions: true,
            partitionPageLengths: lengths);
        Assert.Equal(expected, lengths.TryGetValue("0", out var verified));
        using var stream = root.OpenStorage("Partitions").OpenStream("0");
        var original = ReadRecords(stream, null);
        if (!expected)
        {
            Assert.False(original.Success);
            Assert.Equal("page-framing", original.Failure);
            return;
        }
        Assert.True(original.Success, original.Failure);
        Assert.Equal((raw.LongLength, raw.LongLength - 7 * PagedGzipStream.SegmentLength), verified);
        var replayed = ReadRecords(stream, verified.Payload);
        Assert.True(replayed.Success, replayed.Failure);
        Assert.Equal(original.Records, replayed.Records);
        Assert.Equal(original.Lengths, replayed.Lengths);

        static (bool Success, string? Failure, List<(ulong Owner, int Channel, string Body)> Records, List<int> Lengths)
            ReadRecords(Stream input, long? payloadLength)
        {
            var records = new List<(ulong Owner, int Channel, string Body)>();
            var lengths = new List<int>();
            bool success = PartitionFraming.WalkStream(input, FramingTags(), 4, record =>
                records.Add((record.Owner, record.Channel, Convert.ToBase64String(record.Body.Span))),
                out string? failure, out _, segmentLengths: lengths, verifiedPayloadLength: payloadLength);
            return (success, failure, records, lengths);
        }
    }

    private static (bool Ok, string? Failure, int Records) Frame(byte[] raw)
    {
        int records = 0;
        bool ok = PartitionFraming.Walk(raw, FramingTags(), 4, _ => records++, out var failure, out _);
        return (ok, failure, records);
    }

    private static void AssertRejectedByTheTails(byte[] raw, string what)
    {
        var (ok, failure, records) = Frame(raw);
        Assert.False(ok, what);
        Assert.True(failure == "page-framing", $"{what}: {failure}");
        Assert.True(records == 0, $"{what}: {records} records before the rejection");
    }

    [Fact]
    public void Walk_ReadsGzipMembersAcrossPageTailsAndRejectsCorruptTails()
    {
        var body = RandomBytes(2 * PagedGzipStream.PageDataLength, 42);
        byte[] raw = WithTails(LargePayload());
        var channels = new List<int>();
        Assert.True(PartitionFraming.Walk(raw, FramingTags(), 4, record =>
        {
            Assert.True(body.AsSpan().SequenceEqual(record.Body.Span));
            channels.Add(record.Channel);
        }, out var failure, out _), failure);
        Assert.Equal(new[] { 101, 102, 103 }, channels);

        raw[PagedGzipStream.PageDataLength] = 1;
        AssertRejectedByTheTails(raw, "tag of the first tail");
    }

    [Fact]
    public void Walk_StreamReadsPageSizedRangesAndChecksTailsAfterTheTerminal()
    {
        byte[] raw = PaddedLargeStream();
        byte[] body = RandomBytes(2 * PagedGzipStream.PageDataLength, 42);
        using var stored = new PageSizedReads(raw);
        var channels = new List<int>();
        Assert.True(PartitionFraming.WalkStream(stored, FramingTags(), 4, record =>
        {
            Assert.Equal(1001ul, record.Owner);
            Assert.True(body.AsSpan().SequenceEqual(record.Body.Span));
            channels.Add(record.Channel);
        }, out var failure, out _), failure);
        Assert.Equal(new[] { 101, 102, 103 }, channels);

        raw[TailOffsets(raw.Length)[^1] + 1] = 1;
        Assert.False(PartitionFraming.WalkStream(stored, FramingTags(), 4, _ => { }, out failure, out _));
        Assert.Equal("page-framing", failure);
    }

    [Fact]
    public void WalkStream_ReusesTheBorrowedChainBuffer()
    {
        using var input = new PageSizedReads(WithTails(LargePayload()));
        using var chain = new MemoryStream();
        chain.WriteByte(42);
        Assert.True(PartitionFraming.WalkStream(input, FramingTags(), 4, _ => { }, out var failure, out _,
            chainBuffer: chain), failure);
        byte[] first = chain.GetBuffer();
        Assert.NotEmpty(first);

        int records = 0;
        Assert.True(PartitionFraming.WalkStream(input, FramingTags(), 4, _ => records++, out failure, out _,
            chainBuffer: chain), failure);
        Assert.Equal(3, records);
        Assert.Same(first, chain.GetBuffer());
    }

    [Fact]
    public void VerifyStreamRecords_BuffersPhysicalPagesWithoutChangingTheirOrderOrBytes()
    {
        byte[] raw = WithTails(Padded(LargePayload(), 33 * PagedGzipStream.PageDataLength + 700));
        using var control = new MeasuredReads(raw);
        using var buffered = new MeasuredReads(raw);

        Verify(control, bufferPages: false);
        Verify(buffered, bufferPages: true);
        Assert.Equal(34, control.ReadCalls);
        Assert.Equal(3, buffered.ReadCalls);

        void Verify(MeasuredReads input, bool bufferPages)
        {
            int next = 0;
            Assert.True(PartitionFraming.VerifyStreamRecords(input, FramingTags(), 4, out var failure,
                (page, index) =>
                {
                    Assert.Equal(next / PagedGzipStream.PageStride, index);
                    Assert.True(raw.AsSpan(next, Math.Min(PagedGzipStream.PageStride, raw.Length - next))
                        .SequenceEqual(page.Span));
                    next += page.Length;
                }, bufferPages: bufferPages), failure);
            Assert.Equal(raw.Length, next);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WalkStream_BufferedReadsStillCheckTailsAfterTheTerminal(bool rejectReadAhead)
    {
        byte[] raw = PaddedLargeStream();
        using var input = new MeasuredReads(raw, rejectReadAhead);
        int records = 0;
        Assert.True(PartitionFraming.WalkStream(input, FramingTags(), 4, _ => records++, out var failure, out _,
            bufferPages: true), failure);
        Assert.Equal(3, records);
        Assert.Equal(rejectReadAhead, input.RejectedReads > 0);

        raw[TailOffsets(raw.Length)[^1] + 1] = 1;
        Assert.False(PartitionFraming.WalkStream(input, FramingTags(), 4, _ => { }, out failure, out _,
            bufferPages: true));
        Assert.Equal("page-framing", failure);
    }

    private sealed class MeasuredReads(byte[] bytes, bool rejectReadAhead = false) : MemoryStream(bytes, writable: false)
    {
        internal int ReadCalls { get; private set; }
        internal int RejectedReads { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            if (rejectReadAhead && buffer.Length > PagedGzipStream.PageStride)
            {
                RejectedReads++;
                throw new IOException("This stream rejects reads larger than a physical page.");
            }
            ReadCalls++;
            return base.Read(buffer);
        }
    }

    private sealed class PageSizedReads(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public override int Read(Span<byte> buffer)
        {
            Assert.InRange(buffer.Length, 1, PagedGzipStream.PageStride);
            return base.Read(buffer);
        }
    }

    [Fact]
    public void Walk_ChecksTheTagOfEveryPageTailBeforeItReadsARecord()
    {
        byte[] clean = PaddedLargeStream();
        int[] tails = TailOffsets(clean.Length);
        Assert.Equal(7, tails.Length);
        Assert.Equal((true, null, 3), Frame(clean));
        foreach (int tail in tails)
        {
            // the first tag byte must be zero and the low nibble of the second too
            foreach (var (at, value) in new[] { (0, (byte)0x01), (0, (byte)0xFF), (1, (byte)0x01), (1, (byte)0x0F) })
            {
                byte[] raw = (byte[])clean.Clone();
                raw[tail + at] = value;
                AssertRejectedByTheTails(raw, $"tail at {tail}, byte {at} = {value:X2}");
            }
            // the high nibble of the second byte and the rest of the tail are free
            foreach (var (at, value) in new[] { (1, (byte)0x10), (1, (byte)0xF0), (2, (byte)0x00), (PagedGzipStream.SegmentLength - 1, (byte)0xFF) })
            {
                byte[] raw = (byte[])clean.Clone();
                raw[tail + at] = value;
                Assert.True(Frame(raw) == (true, null, 3), $"tail at {tail}, byte {at} = {value:X2}");
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StreamWalkMatchesInflatedSegmentsAndChecksTrailingPageTails(bool batchInflation)
    {
        byte[] raw = PaddedLargeStream();
        var reference = new List<byte[]>();
        Assert.True(PartitionFraming.Walk(raw, FramingTags(), 4, _ => { }, out var failure, out _, segmentBytes: reference), failure);
        using var input = new MemoryStream(raw, writable: false);
        input.Position = input.Length;
        using var scratch = new MemoryStream();
        var streamed = new PartitionChunks(new PartitionChunks.Backing(scratch));
        int calls = 0;
        Assert.True(PartitionFraming.WalkStream(input, FramingTags(), 4, _ => { }, out failure, out _, onSegment: streamed.AddBorrowed,
            inflateBatch: batchInflation ? packet =>
            {
                calls++;
                return DecodeBatch(packet);
            } : null), failure);
        Assert.Equal(batchInflation ? 1 : 0, calls);
        Assert.Equal(reference.Count, streamed.Count);
        for (int i = 0; i < reference.Count; i++) Assert.Equal(reference[i], streamed[i]);

        raw[TailOffsets(raw.Length)[^1]] = 1;
        Assert.False(PartitionFraming.WalkStream(input, FramingTags(), 4, _ => Assert.Fail("Unexpected record"),
            out failure, out _, onSegment: _ => Assert.Fail("Unexpected segment")));
        Assert.Equal("page-framing", failure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StreamedPrefetchReplaysThePagesItJustRead(bool verified)
    {
        byte[] raw = PaddedLargeStream();
        using var input = new SeekCountingMemoryStream(raw);
        var records = new List<(ulong Owner, int Channel, long Offset)>();
        Assert.True(PartitionFraming.WalkStream(input, FramingTags(), 4,
            record => records.Add((record.Owner, record.Channel, record.Offset)), out var failure, out _,
            onSegment: _ => { }, inflateBatch: DecodeBatch,
            verifiedPayloadLength: verified ? raw.LongLength - 7 * PagedGzipStream.SegmentLength : null), failure);

        // The initial tag scan is the only reason to return to the first payload.
        Assert.Equal(verified ? 0 : 1, input.BackwardSeeks);
        var expected = new List<(ulong Owner, int Channel, long Offset)>();
        Assert.True(PartitionFraming.Walk(raw, FramingTags(), 4,
            record => expected.Add((record.Owner, record.Channel, record.Offset)), out failure, out _), failure);
        Assert.Equal(expected, records);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StreamedBatchCopiesOnlyMemberBytesAndCanReplayAfterPacketReuse(bool reject)
    {
        var tags = FramingTags();
        byte[] payload = CoverageCensusTests.Partition(CoverageCensusTests.Block(false,
            CoverageCensusTests.R(17, RandomBytes(5 * PagedGzipStream.PageDataLength + 1, 31))));
        var reference = new List<byte[]>();
        byte[] raw = WithTails(payload);
        Assert.True(PartitionFraming.Walk(raw, tags, 4, _ => { }, out var failure, out _, segmentBytes: reference), failure);
        using var input = new SeekCountingMemoryStream(raw);
        int calls = 0;
        var restored = new List<byte[]>();
        Assert.True(PartitionFraming.WalkStream(input, tags, 4, _ => { }, out failure, out _,
            onSegment: segment => restored.Add(segment.ToArray()), verifiedPayloadLength: payload.Length,
            inflateBatch: packet =>
            {
                calls++;
                int count = BinaryPrimitives.ReadInt32LittleEndian(packet);
                Assert.Equal(3, count);
                int at = (count + 1) * sizeof(int);
                using var source = new BinaryReader(new MemoryStream(payload, writable: false));
                source.BaseStream.Position = sizeof(ulong) + sizeof(ushort) + 2 * sizeof(uint);
                for (int i = 0; i < count; i++)
                {
                    Assert.Equal(tags.SegmentMarker, source.ReadUInt16());
                    source.BaseStream.Position += 2 * sizeof(uint);
                    int size = source.ReadInt32();
                    source.BaseStream.Position += 3 * sizeof(uint);
                    int length = BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan((i + 1) * sizeof(int)));
                    Assert.Equal(size - 8, length);
                    Assert.True(source.ReadBytes(length).AsSpan().SequenceEqual(packet.AsSpan(at, length)));
                    at += length;
                    Assert.Equal(tags.SegmentCheckback, source.ReadUInt16());
                    Assert.Equal(size, source.ReadInt32());
                }
                Assert.Equal(packet.Length, at);
                byte[] result = reject ? [1] : DecodeBatch(packet);
                Array.Clear(packet);
                return result;
            }), failure);

        Assert.Equal(1, calls);
        Assert.Equal(0, input.BackwardSeeks);
        Assert.Equal(reference.Count, restored.Count);
        for (int i = 0; i < reference.Count; i++)
            Assert.True(reference[i].AsSpan().SequenceEqual(restored[i]));
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(4, true)]
    [InlineData(8, false)]
    [InlineData(8, true)]
    public void StreamedInflationBorrowsExactRangesAcrossPartitionsAndDiscardsRejectedOutput(int idWidth, bool reject)
    {
        int calls = 0;
        byte[]? largeBuffer = null;
        var buffers = new PartitionFraming.InflateBuffers((packet, output) =>
        {
            calls++;
            int expectedCount = calls == 3 ? 128 : calls == 4 && !reject ? 4 : 3;
            Assert.Equal(expectedCount, BinaryPrimitives.ReadInt32LittleEndian(packet));
            byte[] result = DecodeBatch(packet.ToArray());
            Assert.Equal(result.Length, output.Length);
            packet.Clear();
            if (reject && calls == 3)
            {
                output.Fill(0xA5);
                return false;
            }
            result.AsSpan().CopyTo(output);
            return true;
        });

        // Grow both buffers, then cross the packet limit inside a keyed block.
        // A rejected packet must disable batching only for that partition.
        ReadPartition([RandomBytes(17, 1)]);
        ReadPartition([RandomBytes(PagedGzipStream.PageDataLength + 7, 2)]);
        ReadPartition([.. Enumerable.Range(0, 44).Select(i => new byte[] { (byte)i, 5 })]);
        Assert.Equal(reject ? 3 : 4, calls);
        ReadPartition([[6, 7, 8]]);
        Assert.Equal(reject ? 4 : 5, calls);

        void ReadPartition(byte[][] bodies)
        {
            byte[] payload = ElementCensusTests.Partition(CoverageCensusTests.Id, idWidth,
                [.. bodies.Select((body, i) => CoverageCensusTests.Block(i != 0, CoverageCensusTests.R((uint)i + 1, body)))]);
            byte[] raw = WithTails(payload);
            var expected = new List<byte[]>();
            Assert.True(PartitionFraming.Walk(raw, FramingTags(), idWidth, _ => { }, out var failure, out _,
                segmentBytes: expected), failure);

            using var input = new SeekCountingMemoryStream(raw);
            using var scratch = new MemoryStream();
            var streamed = new PartitionChunks(new PartitionChunks.Backing(scratch));
            int seen = 0;
            Assert.True(PartitionFraming.WalkStream(input, FramingTags(), idWidth, record =>
            {
                Assert.Equal(seen / 3, record.Block);
                Assert.Equal(101 + seen % 3, record.Channel);
                Assert.True(record.Body.Span.SequenceEqual(bodies[record.Block]));
                if (calls >= 2 && !(reject && calls == 3))
                {
                    // Compare storage identity only. Its contents belong to this callback.
                    Assert.True(MemoryMarshal.TryGetArray(record.Item, out var item));
                    largeBuffer ??= item.Array;
                    Assert.Same(largeBuffer, item.Array);
                }
                seen++;
            }, out failure, out _, onSegment: streamed.AddBorrowed, verifiedPayloadLength: payload.Length,
                inflateInto: buffers), failure);

            Assert.Equal(3 * bodies.Length, seen);
            Assert.Equal(0, input.BackwardSeeks);
            Assert.Equal(expected.Count, streamed.Count);
            for (int i = 0; i < expected.Count; i++) Assert.Equal(expected[i], streamed[i]);
        }
    }

    [Theory]
    [InlineData(0U, 0U, 1)]
    [InlineData(65_000U, 40_000U, 1)]
    [InlineData(20U * 1024 * 1024, 10U * 1024 * 1024, 2)]
    [InlineData(uint.MaxValue, uint.MaxValue, 2)]
    public void BrowserInflationCountsSignaturesAndEmptyBlocksAgainstTheReplayWindow(uint bytes, uint chars, int batches)
    {
        var project = CoverageCensusTests.Block(false, CoverageCensusTests.R(1, [7]));
        var family = CoverageCensusTests.Block(true, CoverageCensusTests.R(2, [8]));
        byte[] payload = CoverageCensusTests.Partition(project, family, family);
        // Replace the first signature and keep only the keyed header and empty segment of the middle block.
        int second = CoverageCensusTests.Partition(project).Length - 10;
        int third = CoverageCensusTests.Partition(project, family).Length - 10;
        long middle = second + (long)bytes + 2L * chars;
        byte[] tail = payload[(third - 28)..];
        long length = middle + 28 + tail.Length;
        using var input = new SparsePartitionStream(Physical(length - 1) + 1);
        input.Set(0, payload[..(second - 8)]);
        input.Set(second - 8, BitConverter.GetBytes(bytes));
        input.Set(second - 4L + bytes, BitConverter.GetBytes(chars));
        input.Set(middle, payload[second..(second + 28)]);
        input.Set(middle + 8, new byte[4]); // No owners in the empty block.
        input.Set(middle + 28, tail);

        int calls = 0;
        var seen = new List<(int Block, int Channel, ulong Owner)>();
        Assert.True(PartitionFraming.WalkStream(input, FramingTags(), 4,
            record => seen.Add((record.Block, record.Channel, record.Owner)), out var failure, out int blocks,
            onSegment: _ => { }, verifiedPayloadLength: length, inflateBatch: packet =>
            {
                calls++;
                return DecodeBatch(packet);
            }), failure);
        Assert.Equal(3, blocks);
        Assert.Equal(new[] { (0, 101, 1UL), (0, 102, 1UL), (0, 103, 1UL), (2, 101, 2UL), (2, 102, 2UL), (2, 103, 2UL) }, seen);
        Assert.Equal(batches, calls);
        Assert.Equal(0, input.BackwardSeeks);
    }

    [Fact]
    public void BrowserInflationKeepsTheOrderOfCallbacksAndErrorsAtBlockBoundaries()
    {
        var project = CoverageCensusTests.Block(false, CoverageCensusTests.R(1, [7]));
        var family = CoverageCensusTests.Block(true, CoverageCensusTests.R(2, [8]));
        byte[] payload = CoverageCensusTests.Partition(project, family, family);
        int second = CoverageCensusTests.Partition(project).Length - 10;
        // Cut or damage every field from the empty segment through the next segment header.
        for (int i = second - 28; i < second + 28 + 26; i++)
        {
            Check(payload[..i]);
            payload[i] ^= 0x80;
            Check(payload);
            payload[i] ^= 0x80;
        }
        // A repeated key must still stop the walk before the duplicate block's callbacks.
        int third = CoverageCensusTests.Partition(project, family).Length - 10;
        payload[third + 12] = payload[second + 12];
        Check(payload);

        static void Check(byte[] raw)
        {
            Assert.Equal(Trace(raw, null), Trace(raw, DecodeBatch));
        }

        static List<string> Trace(byte[] raw, Func<byte[], byte[]>? inflate)
        {
            using var input = new MemoryStream(raw, writable: false);
            var events = new List<string>();
            bool ok = PartitionFraming.WalkStream(input, FramingTags(), 4,
                record => events.Add($"{record.Block} {record.Key} {record.Channel} {record.Owner} {record.Offset}"),
                out var failure, out int blocks, onSegment: segment => events.Add(Convert.ToHexString(segment)),
                verifiedPayloadLength: raw.Length, inflateBatch: inflate);
            events.Add($"{ok} {failure} {blocks}");
            return events;
        }
    }

    private sealed class SeekCountingMemoryStream(byte[] content) : MemoryStream(content, writable: false)
    {
        internal int BackwardSeeks { get; private set; }
        public override long Position
        {
            get => base.Position;
            set
            {
                if (value < base.Position) BackwardSeeks++;
                base.Position = value;
            }
        }
    }

    private static byte[] DecodeBatch(byte[] packet)
    {
        int count = BinaryPrimitives.ReadInt32LittleEndian(packet);
        int start = sizeof(int) * (count + 1);
        using var decoded = new MemoryStream();
        for (int i = 0; i < count; i++)
        {
            int length = BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(sizeof(int) * (i + 1)));
            using var input = new MemoryStream(packet, start, length, writable: false);
            using var gzip = new System.IO.Compression.GZipStream(input, System.IO.Compression.CompressionMode.Decompress);
            gzip.CopyTo(decoded);
            start += length;
        }
        Assert.Equal(packet.Length, start);
        return decoded.ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StreamWalkSpansMemberBoundariesInsideTheRecordHeaderAndFooter(bool fallback)
    {
        var tags = FramingTags();
        using var raw = new MemoryStream();
        using var writer = new BinaryWriter(raw);
        writer.Write(9UL);
        writer.Write(tags.ContentMarker);
        writer.Write(0U);
        writer.Write(1U);
        byte[] body = [12, 34, 56, 78, 90];
        for (uint channel = 101; channel <= 103; channel++)
        {
            using var item = new MemoryStream();
            using var itemWriter = new BinaryWriter(item);
            itemWriter.Write(123U);
            if (channel != 101) itemWriter.Write(456U);
            itemWriter.Write(body.Length);
            itemWriter.Write(body);
            itemWriter.Write(body.Length);
            byte[] bytes = item.ToArray();
            Member(bytes[..3], 2, false);
            Member(bytes[3..^3], 3, false);
            Member(bytes[^3..], 1, true);

            void Member(byte[] fragment, uint flags, bool last)
            {
                byte[] gzip = GzipMember.Write(fragment);
                int size = gzip.Length + 8;
                writer.Write(tags.SegmentMarker);
                writer.Write(flags);
                writer.Write(last ? 1 : 0);
                writer.Write(size);
                writer.Write(last ? body.Length : 0);
                writer.Write(channel);
                writer.Write(0U);
                writer.Write(gzip);
                writer.Write(tags.SegmentCheckback);
                writer.Write(size);
            }
        }
        writer.Write(tags.SegmentMarker);
        writer.Write(new byte[16]);
        writer.Write(tags.SignatureMarker);
        writer.Write(0UL);
        writer.Write(tags.ContentMarker);
        writer.Write(0U);
        writer.Write(uint.MaxValue);

        var reference = new List<(int Channel, long Offset, ulong Owner, byte[] Body)>();
        var streamed = new List<(int Channel, long Offset, ulong Owner, byte[] Body)>();
        Assert.True(PartitionFraming.Walk(raw.ToArray(), tags, 4, r => reference.Add((r.Channel, r.Offset, r.Owner, r.Body.ToArray())),
            out var failure, out _), failure);
        int calls = 0;
        Assert.True(PartitionFraming.WalkStream(raw, tags, 4, r => streamed.Add((r.Channel, r.Offset, r.Owner, r.Body.ToArray())),
            out failure, out _, onSegment: _ => { }, inflateBatch: packet =>
            {
                calls++;
                return fallback ? [] : DecodeBatch(packet);
            }), failure);
        Assert.Equal(1, calls);
        Assert.Equal(3, streamed.Count);
        for (int i = 0; i < streamed.Count; i++)
        {
            Assert.Equal((reference[i].Channel, reference[i].Offset, reference[i].Owner),
                (streamed[i].Channel, streamed[i].Offset, streamed[i].Owner));
            Assert.Equal(reference[i].Body, streamed[i].Body);
        }
    }

    [Fact]
    public void StreamWalkCanSeekToAPartitionBlockBeyondTenGiB()
    {
        var tags = FramingTags();
        const uint signatureBytes = 3_000_000_000;
        const uint secondaryCount = 3_900_000_000;
        using var head = new MemoryStream();
        using var writer = new BinaryWriter(head);
        writer.Write(9UL);
        writer.Write(tags.ContentMarker);
        writer.Write(0UL);
        writer.Write(tags.SegmentMarker);
        writer.Write(new byte[16]);
        writer.Write(tags.SignatureMarker);
        writer.Write(signatureBytes);
        long secondaryAt = head.Length + signatureBytes;
        long nextBlock = secondaryAt + sizeof(uint) + 2L * secondaryCount;
        Assert.True(nextBlock > 10L * 1024 * 1024 * 1024);

        using var trailer = new MemoryStream();
        using var tail = new BinaryWriter(trailer);
        tail.Write(tags.ContentMarker);
        tail.Write(uint.MaxValue);
        tail.Write(tags.ContentKey);
        tail.Write(0U);
        tail.Write(new byte[16]);
        tail.Write(tags.SegmentMarker);
        tail.Write(new byte[16]);
        tail.Write(tags.SignatureMarker);
        tail.Write(0UL);
        tail.Write(tags.ContentMarker);
        tail.Write(0U);
        tail.Write(uint.MaxValue);

        long end = nextBlock + trailer.Length;
        using var input = new SparsePartitionStream(Physical(end - 1) + 1);
        input.Set(0, head.ToArray());
        input.Set(secondaryAt, BitConverter.GetBytes(secondaryCount));
        input.Set(nextBlock, trailer.ToArray());
        // Only the walk that reads through cached pages (the one for partition scratch) keeps its positions as longs.
        Assert.True(PartitionFraming.WalkStream(input, tags, 4, _ => Assert.Fail("Unexpected record"), out var failure, out int blocks,
            segmentLengths: []), failure);
        Assert.Equal(2, blocks);
        Assert.InRange(input.LargestRead, 1, PagedGzipStream.PageDataLength);
    }

    private static long Physical(long logical)
        => logical + logical / PagedGzipStream.PageDataLength * PagedGzipStream.SegmentLength;

    private sealed class SparsePartitionStream(long length) : Stream
    {
        private readonly Dictionary<long, byte> contents = [];
        public override long Length => length;
        private long position;
        internal int BackwardSeeks { get; private set; }
        public override long Position
        {
            get => position;
            set
            {
                if (value < position) BackwardSeeks++;
                position = value;
            }
        }
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        internal int LargestRead { get; private set; }

        internal void Set(long offset, byte[] bytes)
        {
            for (int i = 0; i < bytes.Length; i++) contents[Physical(offset + i)] = bytes[i];
        }

        public override int Read(Span<byte> buffer)
        {
            int count = (int)Math.Min(buffer.Length, Length - Position);
            LargestRead = Math.Max(LargestRead, count);
            for (int i = 0; i < count; i++) buffer[i] = contents.GetValueOrDefault(Position + i);
            Position += count;
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    [Fact]
    public void Walk_RejectsAStreamThatEndsInsideAPageTail()
    {
        byte[] clean = PaddedLargeStream();
        foreach (int tail in TailOffsets(clean.Length))
        {
            foreach (int inside in new[] { 1, 100, PagedGzipStream.SegmentLength - 1 })
                AssertRejectedByTheTails(clean[..(tail + inside)], $"stream cut {inside} bytes into the tail at {tail}");
            // the complete tail is framed; what the cut took away is found missing by the records, not by the tails
            var (ok, failure, _) = Frame(clean[..(tail + PagedGzipStream.SegmentLength)]);
            Assert.True(ok || failure == "bounds", $"stream cut behind the tail at {tail}: {failure}");
        }
    }

    [Fact]
    public void Walk_AcceptsAnyTagOnACompleteFinalTailButDemandsTheTagOfTheOthers()
    {
        // measured on a saved partition: the stream ends at a tail position and the last tail does not start with the zero tag
        byte[] finalTail = Tail();
        finalTail[0] = 0x60;
        finalTail[1] = 0xA5;
        byte[] raw = WithTails(Padded(LargePayload(), 7 * PagedGzipStream.PageDataLength), finalTail);
        Assert.Equal(7 * PagedGzipStream.PageStride, raw.Length);
        Assert.Equal((true, null, 3), Frame(raw));

        // one byte more and it is an ordinary tail again; one byte less and it is no tail
        AssertRejectedByTheTails([.. raw, 0], "final tail followed by a byte");
        AssertRejectedByTheTails(raw[..^1], "final tail cut by a byte");
        // the exemption is the last tail's alone
        foreach (int tail in TailOffsets(raw.Length)[..^1])
        {
            byte[] corrupt = (byte[])raw.Clone();
            corrupt[tail + 1] = 0x01;
            AssertRejectedByTheTails(corrupt, $"tail at {tail} before an exempt final tail");
        }
    }

    [Fact]
    public void Walk_AndRemoveTailsAcceptTheSameTails()
    {
        // The tag rule is PagedGzipStream.HoldsSegment (also behind RemoveSegments); the exemption of a complete final tail is
        // written twice, in Cursor and in RemoveTails, which the stream editor uses: they must not drift apart.
        byte[] exemptTail = Tail();
        exemptTail[0] = 0x60;
        exemptTail[1] = 0xA5;
        var streams = new[]
        {
            PaddedLargeStream(),
            WithTails(Padded(LargePayload(), 7 * PagedGzipStream.PageDataLength), exemptTail),
        };
        int cases = 0, rejected = 0;
        foreach (byte[] stream in streams)
        {
            var candidates = new List<byte[]> { stream };
            foreach (int tail in TailOffsets(stream.Length))
            {
                foreach (var (at, value) in new[] { (0, (byte)0x01), (1, (byte)0x01), (1, (byte)0x10) })
                {
                    byte[] raw = (byte[])stream.Clone();
                    raw[tail + at] = value;
                    candidates.Add(raw);
                }
                foreach (int cut in new[] { -1, 0, 1, 100, PagedGzipStream.SegmentLength - 1, PagedGzipStream.SegmentLength, PagedGzipStream.SegmentLength + 1 })
                    if (tail + cut <= stream.Length) candidates.Add(stream[..(tail + cut)]);
                candidates.Add([.. stream[..(tail + PagedGzipStream.SegmentLength)], 0]);
            }
            foreach (byte[] raw in candidates)
            {
                bool walked = Frame(raw).Failure != "page-framing";
                bool removed = PartitionFraming.RemoveTails(raw) != null;
                Assert.True(walked == removed, $"stream of {raw.Length} bytes: Walk framed it = {walked}, RemoveTails = {removed}");
                if (PagedGzipStream.RemoveSegments(raw) != null) Assert.True(walked, $"stream of {raw.Length} bytes");
                cases++;
                if (!walked) rejected++;
            }
        }
        Assert.True(rejected > 40 && cases - rejected > 40, $"{rejected} of {cases} rejected");
    }

    [Fact]
    public void Walk_ReadsEveryRecordWhateverFieldAPageTailSplits()
    {
        var split = new HashSet<int>();
        // One record whose body size moves the fixed fields behind a segment across the first two boundaries, and a keyed second
        // block (with its 16-byte key) behind a first block of such a size that the key meets one of them.
        foreach (int size in Enumerable.Range(64_730, 120).Concat(Enumerable.Range(129_605, 120)))
            AssertWalkReads(split, (false, size));
        foreach (int size in Enumerable.Range(21_485, 100).Concat(Enumerable.Range(43_112, 100)))
            AssertWalkReads(split, (false, size), (true, 40));
        // the sizes must have put a 2-byte, a 4-byte and the 16-byte field across a tail (the deflate encoder is free to move them)
        Assert.Contains(2, split);
        Assert.Contains(4, split);
        Assert.Contains(16, split);
    }

    private static void AssertWalkReads(HashSet<int> split, params (bool Keyed, int Size)[] blocks)
    {
        string what = string.Join("+", blocks.Select(b => (b.Keyed ? "keyed " : "") + b.Size));
        var bodies = blocks.Select((b, i) => RandomBytes(b.Size, 1000 * i + b.Size)).ToArray();
        byte[] payload = CoverageCensusTests.Partition([.. blocks.Select((b, i) =>
            CoverageCensusTests.Block(b.Keyed, CoverageCensusTests.R((uint)(1001 + i), bodies[i])))]);
        split.UnionWith(FieldsAcrossAPageBoundary(payload));
        byte[] raw = WithTails(payload);
        Assert.True(payload.AsSpan().SequenceEqual(PartitionFraming.RemoveTails(raw)), $"{what}: the stream was not built as expected");

        // the reference is what was written: per block its channels in order, each holding the one record
        var expected = blocks.SelectMany((b, i) => Enumerable.Range(101, 3).Select(channel =>
            (Block: i, Key: b.Keyed ? Convert.ToHexString(new[] { (byte)i }.Concat(new byte[15]).ToArray()) : "", Channel: channel, Owner: (ulong)(1001 + i), Body: bodies[i]))).ToList();
        int seen = 0;
        bool ok = PartitionFraming.Walk(raw, FramingTags(), 4, record =>
        {
            var (block, key, channel, owner, body) = expected[seen++];
            Assert.True(record.Block == block && record.Key == key && record.Channel == channel && record.Owner == owner
                && body.AsSpan().SequenceEqual(record.Body.Span), $"{what}: record {seen}");
        }, out var failure, out int blocksRead);
        Assert.True(ok, $"{what}: {failure}");
        Assert.Equal(expected.Count, seen);
        Assert.Equal(blocks.Length, blocksRead);
    }

    // The widths of the fixed-size fields of the stream (markers, counts, sizes, the key) that lie across a page boundary of the data.
    private static HashSet<int> FieldsAcrossAPageBoundary(byte[] payload)
    {
        var split = new HashSet<int>();
        int at = 0;
        uint Field(int width)
        {
            if (at / PagedGzipStream.PageDataLength != (at + width - 1) / PagedGzipStream.PageDataLength) split.Add(width);
            uint value = width switch
            {
                2 => BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(at)),
                4 => BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(at)),
                _ => 0,
            };
            at += width;
            return value;
        }

        Field(4); // format 9
        Field(4);
        while (true)
        {
            Field(2); // content marker
            uint pointer = Field(4);
            if (pointer != 0) Field(2);
            uint owners = Field(4);
            if (pointer != 0) Field(16);
            if (owners == uint.MaxValue) return split;
            while (true)
            {
                Field(2); // segment marker, flags, record count
                Field(4);
                Field(4);
                uint size = Field(4);
                Field(4);
                if (size == 0) break;
                Field(4); // channel, opaque
                Field(4);
                at += (int)size - 8;
                Field(2); // checkback marker and size
                Field(4);
            }
            Field(2); // signature marker and the two empty lists
            Field(4);
            Field(4);
        }
    }

    [Fact]
    public void Walk_RejectsEveryCutOfAMultiPageStreamWithoutAnException()
    {
        byte[] clean = WithTails(LargePayload());
        var lengths = Enumerable.Range(0, 300).ToList();
        foreach (int tail in TailOffsets(clean.Length)[..3]) lengths.AddRange(Enumerable.Range(tail - 3, 360));
        foreach (int length in lengths)
        {
            byte[] raw = clean[..length];
            (bool Ok, string? Failure, int Records) framed = default;
            var thrown = Record.Exception(() => framed = Frame(raw));
            Assert.True(thrown == null, $"cut at {length}: {thrown}");
            Assert.False(framed.Ok, $"cut at {length}");
            // a cut inside a tail is a tail fault; every other cut leaves the walk short of bytes
            string expected = PartitionFraming.RemoveTails(raw) == null ? "page-framing" : "bounds";
            Assert.True(framed.Failure == expected, $"cut at {length}: {framed.Failure}, expected {expected}");
            if (expected == "page-framing") Assert.Equal(0, framed.Records);
        }
    }

    [Fact]
    public void Walk_DoesNotCopyTheStreamBeforeItReadsIt()
    {
        // 200 pages with valid tails, rejected at the first marker: only a copy of the stream without its tails could allocate much
        var raw = new byte[200 * PagedGzipStream.PageStride];
        raw[0] = 9;
        Frame(raw); // type loading allocates on first use
        long before = GC.GetAllocatedBytesForCurrentThread();
        var (ok, failure, _) = Frame(raw);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.False(ok);
        Assert.Equal("content-marker", failure);
        Assert.True(allocated < 256 * 1024, $"Walk allocated {allocated} bytes for a stream of {raw.Length}.");
    }

    private static long WalkAllocation(byte[] raw)
    {
        Assert.Equal((true, null, 3), Frame(raw)); // the first walk also loads types
        long before = GC.GetAllocatedBytesForCurrentThread();
        Frame(raw);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Fact]
    public void Walk_CopiesAGzipMemberOnlyWhenAPageTailRunsThroughIt()
    {
        // Three members of 20 KB, all inside the first page: nothing is copied but the inflated bytes (measured: 258 KB; a copy of
        // each member before it is inflated adds 60 KB).
        byte[] inPage = WithTails(CoverageCensusTests.Partition(
            CoverageCensusTests.Block(false, CoverageCensusTests.R(1001, RandomBytes(20_000, 42)))));
        Assert.True(inPage.Length < PagedGzipStream.PageDataLength);
        long allocated = WalkAllocation(inPage);
        Assert.True(allocated < 290_000, $"Walk allocated {allocated} bytes for members that lie inside a page.");

        // Three members of two pages: each is joined once, from the two sides of the tails (measured: 818 KB; a second copy of
        // each member adds 390 KB).
        allocated = WalkAllocation(WithTails(LargePayload()));
        Assert.True(allocated < 1_000_000, $"Walk allocated {allocated} bytes for members that a page tail runs through.");
    }

    [SkippableFact]
    public void MutatedAndTruncatedStreamsAreRejectedWithoutAnException()
    {
        string path = TestFiles.Find("TESTFILE.rvt");
        using var root = RootStorage.OpenRead(path);
        var schema = FormatsSchema.TryRead(root)!;
        var storage = root.OpenStorage("Partitions");
        var random = new Random(12345);
        foreach (string name in new[] { "1", "3" })
        {
            using var stream = storage.OpenStream(name);
            var raw = new byte[stream.Length];
            stream.ReadExactly(raw);
            for (int i = 0; i < 400; i++)
            {
                var data = (byte[])raw.Clone();
                switch (i % 4)
                {
                    case 0: data = data[..random.Next(0, data.Length)]; break;
                    case 1: for (int k = 0; k <= random.Next(4); k++) data[random.Next(data.Length)] ^= (byte)(1 + random.Next(255)); break;
                    case 2: BitConverter.GetBytes(random.Next()).CopyTo(data, random.Next(0, Math.Min(data.Length - 4, 2000))); break;
                    default: BitConverter.GetBytes(uint.MaxValue).CopyTo(data, random.Next(0, data.Length - 4)); break;
                }
                var census = RecordRouting.Begin(schema, out _)!;
                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                var watch = System.Diagnostics.Stopwatch.StartNew();
                bool accepted = RecordRouting.Collect(census, 1, data, out string? failure);
                long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
                Assert.True(watch.ElapsedMilliseconds < 5000);
                Assert.True(allocDelta < 64L * 1024 * 1024, $"Iteration {i} allocated {allocDelta} bytes.");
                Assert.True(accepted || failure != null);
            }
        }
    }

    [Fact]
    public void SyntheticPartitionStreams_MutatedAndTruncatedAreRejectedWithinTimeAndMemoryBounds()
    {
        var writer = new SchemaStreamEditorTests.Writer();
        writer.Top(new SchemaStreamEditorTests.Cls("Identifier", new SchemaStreamEditorTests.NoRef(), 1, [new SchemaStreamEditorTests.Fld("m_id", 4)], []));
        for (int id = 13; id < 816; id++) writer.Top(new SchemaStreamEditorTests.Cls("Filler" + id, new SchemaStreamEditorTests.NoRef(), 1, [], []));
        foreach (string name in new[] { "ContentKey", "ContentMarker", "SegmentMarker", "SegmentCheckback", "SignatureMarker" })
            writer.Top(new SchemaStreamEditorTests.Cls(name, new SchemaStreamEditorTests.NoRef(), 1, [], []));
        var schema = FormatsSchema.TryParse(writer.Build())!;
        Assert.NotNull(RecordRouting.Begin(schema, out _));

        byte[] raw = CoverageCensusTests.Partition(
            CoverageCensusTests.Block(false,
                CoverageCensusTests.R(1001, CoverageCensusTests.Body("Plain", 5, 0, 0, 0)),
                CoverageCensusTests.R(1002, CoverageCensusTests.Body("Listed", 3, 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0, 3, 0, 0, 0))),
            CoverageCensusTests.Block(true,
                CoverageCensusTests.R(2001, CoverageCensusTests.Body("Store", 9, 0, 0, 0)),
                CoverageCensusTests.R(2002, CoverageCensusTests.Body("Empty"))));

        var random = new Random(20260115);
        var totalWatch = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 600; i++)
        {
            byte[] data = (byte[])raw.Clone();
            switch (i % 5)
            {
                case 0:
                    data = data[..random.Next(0, data.Length + 1)];
                    break;
                case 1:
                    for (int k = 0; k <= random.Next(6); k++)
                        data[random.Next(data.Length)] ^= (byte)(1 + random.Next(255));
                    break;
                case 2:
                    if (data.Length >= 4)
                        BitConverter.GetBytes(random.Next()).CopyTo(data, random.Next(0, data.Length - 3));
                    break;
                case 3:
                    if (data.Length >= 4)
                        BitConverter.GetBytes(uint.MaxValue).CopyTo(data, random.Next(0, data.Length - 3));
                    break;
                default:
                    int zeroStart = random.Next(0, data.Length);
                    int zeroLen = random.Next(0, data.Length - zeroStart + 1);
                    Array.Clear(data, zeroStart, zeroLen);
                    break;
            }

            var census = RecordRouting.Begin(schema, out _)!;
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            bool accepted = RecordRouting.Collect(census, 1, data, out string? failure);
            long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            Assert.True(watch.ElapsedMilliseconds < 2000, $"Iteration {i} took {watch.ElapsedMilliseconds} ms.");
            Assert.True(allocDelta < 32L * 1024 * 1024, $"Iteration {i} allocated {allocDelta} bytes.");
            Assert.True(accepted || failure != null);
        }
        Assert.True(totalWatch.ElapsedMilliseconds < 15_000, $"Total fuzz run took {totalWatch.ElapsedMilliseconds} ms.");
    }
}
