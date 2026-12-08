using RvtIO.Parsing;
using RvtIO.Writing;
using Xunit;
using static RvtIO.Tests.CoverageCensusTests;

namespace RvtIO.Tests;

/// <summary>How the reader cuts a partition stream into chunks (<see cref="RvtFileReader.CutPartition"/>): by its segments when the framing
/// holds, else by a search for gzip members.</summary>
public class PartitionCutTests
{
    private static (PartitionFraming.Tags Tags, int IdWidth) Framing => (PartitionFraming.TagsOf(new FormatsSchema(Schema))!.Value, 4);

    private static byte[] TwoBlocks() => Partition(Block(false, R(1, Body("Plain", 5, 0, 0, 0))), Block(true, R(2, Body("Plain", 5, 0, 0, 0))));

    [Fact]
    public void AStreamWhoseFramingHolds_IsCutIntoItsSegments()
    {
        byte[] raw = TwoBlocks();

        var chunks = RvtFileReader.CutPartition(raw, Framing, new ChunkDecompressor(), out var stats, out string? failure, out var framed);

        Assert.Null(failure);
        Assert.Equal((6, 6, 0, 0, 0), stats);
        Assert.Equal(new ChunkDecompressor().DecompressAll(raw), chunks);
        // the records of the project's block, one per channel, each item at its place in the inflated stream; the family's block is not listed
        Assert.NotNull(framed);
        Assert.Same(chunks, framed!.Segments);
        Assert.Equal([101, 102, 103], framed.Items.Select(i => i.Channel));
        Assert.All(framed.Items, i => Assert.Equal(1ul, i.Owner));
        byte[] inflated = [.. chunks.SelectMany(c => c)];
        Assert.All(framed.Items, i => Assert.Equal(1u, BitConverter.ToUInt32(inflated, (int)i.Offset)));
        // the item ends with the size of its body: owner, the checksum on channels 102 and 103, size and closing size around it
        Assert.All(framed.Items, i => Assert.Equal((uint)(i.Length - (i.Channel == 101 ? 12 : 16)), BitConverter.ToUInt32(inflated, (int)i.Offset + i.Length - 4)));
        Assert.All(framed.Items, item =>
        {
            int header = item.Channel == 101 ? 8 : 12;
            ushort? expected = item.Length >= header + 6
                ? BitConverter.ToUInt16(inflated, (int)item.Offset + header)
                : null;
            Assert.Equal(expected, item.BodyClass);
        });
    }

    [Fact]
    public void AStreamWhoseFramingDoesNotHold_IsSearchedForGzipMembers()
    {
        byte[] raw = TwoBlocks();
        raw[^10] ^= 0xFF;   // the class tag of the terminal marker: the framing does not end, the members are intact

        var search = new ChunkDecompressor();
        var chunks = RvtFileReader.CutPartition(raw, Framing, search, out var stats, out string? failure, out var framed);

        Assert.NotNull(failure);
        Assert.Null(framed);
        Assert.Equal(search.LastStats, stats);
        Assert.Equal(new ChunkDecompressor().DecompressAll(raw), chunks);
        // without the framing classes the stream is searched as well, and the reason says so
        RvtFileReader.CutPartition(TwoBlocks(), null, new ChunkDecompressor(), out _, out failure, out _);
        Assert.Equal("the class table names no framing classes or the id width is not known", failure);
    }

    [Fact]
    public void FamilyStorageCandidatesKeepTheirContentKeyAndStayOutOfProjectRecords()
    {
        byte[] raw = TwoBlocks();
        RvtFileReader.CutPartition(raw, Framing, new ChunkDecompressor(), out _, out _, out var framed, Id("Plain"));
        var candidate = Assert.Single(framed!.FamilyEntityCandidates);
        Assert.Equal(Assert.Single(framed.FamilyKeys!), candidate.ContentKey);
        Assert.Equal((102, 2ul), (candidate.Item.Channel, candidate.Item.Owner));
        Assert.All(framed.Items, item => Assert.Equal(1ul, item.Owner));
        var (bytes, start, _) = framed.Bytes(candidate.Item);
        Assert.Equal(Id("Plain"), BitConverter.ToUInt16(bytes, start + 12));

        raw[^10] ^= 0xFF;
        RvtFileReader.CutPartition(raw, Framing, new ChunkDecompressor(), out _, out _, out var rejected, Id("Plain"));
        Assert.Null(rejected);
    }

    [Fact]
    public void TheSegmentsOfAChain_AreTheOutputOfEachOfItsMembers()
    {
        // one block whose channel 101 is a chain of two segments (the first continues into the second), channels 102 and 103 one segment each
        // each channel closes with the chain terminator, owner all ones and no body, which the framing does not list as a record of the block
        byte[] first = Records(101, R(1, Body("Plain", 5, 0, 0, 0))), second = Records(101, R(2, Body("Plain", 5, 0, 0, 0)), R(uint.MaxValue, []));
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(9ul);
            w.Write(Id("ContentMarker")); w.Write(0u); w.Write(2u);
            Segment(w, 101, 2u, first, 1);
            Segment(w, 101, 1u, second, 2);
            Segment(w, 102, 0u, Records(102, R(1, Body("Plain", 5, 0, 0, 0)), R(2, Body("Plain", 5, 0, 0, 0)), R(uint.MaxValue, [])), 3);
            Segment(w, 103, 0u, Records(103, R(1, Body("Plain", 5, 0, 0, 0)), R(2, Body("Plain", 5, 0, 0, 0)), R(uint.MaxValue, [])), 3);
            w.Write(Id("SegmentMarker")); w.Write(new byte[16]);
            w.Write(Id("SignatureMarker")); w.Write(0u); w.Write(0u);
            w.Write(Id("ContentMarker")); w.Write(0u); w.Write(uint.MaxValue);
        }
        byte[] raw = stream.ToArray();

        var chunks = RvtFileReader.CutPartition(raw, Framing, new ChunkDecompressor(), out _, out string? failure, out var framed);

        Assert.Null(failure);
        Assert.Equal([(101, 1ul), (101, 2ul), (102, 1ul), (102, 2ul), (103, 1ul), (103, 2ul)], framed!.Items.Select(i => (i.Channel, i.Owner)));
        Assert.Equal(4, chunks.Count);
        Assert.Equal(first, chunks[0]);
        Assert.Equal(second, chunks[1]);
        Assert.Equal(new ChunkDecompressor().DecompressAll(raw), chunks);
    }

    // the items of records as a segment holds them inflated: owner, the checksum on channels 102 and 103, size, body, size
    private static byte[] Records(uint channel, params ElementCensusTests.Rec[] records)
    {
        using var items = new MemoryStream();
        using var item = new BinaryWriter(items);
        foreach (var record in records)
        {
            item.Write(checked((uint)record.Owner));
            if (channel != 101) item.Write(record.Extra);
            item.Write((uint)record.Body.Length);
            item.Write(record.Body);
            item.Write((uint)record.Body.Length);
        }
        item.Flush();
        return items.ToArray();
    }

    private static void Segment(BinaryWriter w, uint channel, uint flags, byte[] records, uint count, uint? bodyBytes = null)
    {
        byte[] payload = GzipMember.Write(records);
        uint size = (uint)payload.Length + 8;
        w.Write(Id("SegmentMarker"));
        w.Write(flags);
        w.Write(count);
        w.Write(size);
        w.Write(bodyBytes ?? (uint)(records.Length - count * (channel == 101 ? 12u : 16u)));
        w.Write(channel);
        w.Write(19u);
        w.Write(payload);
        w.Write(Id("SegmentCheckback"));
        w.Write(size);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StreamedRecordsPreserveOffsetsAndBoundKnownOmissions(bool omitBody)
    {
        byte[] raw = SplitRecords();
        var (tags, width) = Framing;
        var reference = new List<(int Channel, ulong Owner, long Offset, byte[] Body, byte[] Item)>();
        Assert.True(PartitionFraming.Walk(raw, tags, width, record =>
            reference.Add((record.Channel, record.Owner, record.Offset, record.Body.ToArray(), record.Item.ToArray())),
            out var failure, out _), failure);

        using var input = new MemoryStream(raw);
        using var member = new MemoryStream();
        int index = 0;
        Assert.True(PartitionFraming.WalkStream(input, tags, width, record =>
        {
            var expected = reference[index++];
            Assert.Equal((expected.Channel, expected.Owner, expected.Offset), (record.Channel, record.Owner, record.Offset));
            bool omitted = omitBody && record.Channel == 102 && record.Owner == 1;
            Assert.True((omitted ? ReadOnlySpan<byte>.Empty : expected.Body).SequenceEqual(record.Body.Span));
            Assert.True((omitted ? ReadOnlySpan<byte>.Empty : expected.Item).SequenceEqual(record.Item.Span));
        }, out failure, out int blocks, chainBuffer: member, omitBodiesForOwners: omitBody ? new HashSet<ulong> { 1 } : null,
            streamRecords: true), failure);
        Assert.Equal(1, blocks);
        Assert.Equal(reference.Count, index);
        Assert.InRange(member.Capacity, 1, 64 * 1024);
    }

    [Fact]
    public void StreamedRecordsCheckTheFooterOfAnOmittedBody()
    {
        byte[] raw = SplitRecords(badFooter: true);
        var (tags, width) = Framing;
        using var input = new MemoryStream(raw);
        Assert.False(PartitionFraming.WalkStream(input, tags, width, _ => { }, out var failure, out _,
            omitBodiesForOwners: new HashSet<ulong> { 1 }, streamRecords: true));
        Assert.Equal("record-footer", failure);
    }

    private static byte[] SplitRecords(bool badFooter = false)
    {
        byte[] large = new byte[(1 << 20) + 41];
        large[0] = 12;
        large[^1] = 45;
        byte[] first = Records(102, R(1, large));
        if (badFooter) first[^1] ^= 1;
        byte[] rest = Records(102, R(2, [1, 2, 3]), R(uint.MaxValue, []));
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write(9ul);
        w.Write(Id("ContentMarker")); w.Write(0u); w.Write(2u);
        Segment(w, 101, 0, Records(101, R(1, [7]), R(2, [8]), R(uint.MaxValue, [])), 3);
        Segment(w, 102, 2, first[..3], 0, 0);
        for (int offset = 3; offset < first.Length - 2;)
        {
            int end = Math.Min(offset + 32 * 1024, first.Length - 2);
            Segment(w, 102, 3, first[offset..end], 0, 0);
            offset = end;
        }
        Segment(w, 102, 1, [.. first[^2..], .. rest], 3, (uint)large.Length + 3);
        Segment(w, 103, 0, Records(103, R(1, [7]), R(2, [8]), R(uint.MaxValue, [])), 3);
        w.Write(Id("SegmentMarker")); w.Write(new byte[16]);
        w.Write(Id("SignatureMarker")); w.Write(0u); w.Write(0u);
        w.Write(Id("ContentMarker")); w.Write(0u); w.Write(uint.MaxValue);
        w.Flush();
        return stream.ToArray();
    }

    [Theory]
    [InlineData(0, "gzip-crc-length-or-extent")]
    [InlineData(-1, "gzip-length")]
    [InlineData(1, "gzip-crc-length-or-extent")]
    public void PrefetchReportsCorruptMembersAtTheSamePointAsTheSerialWalk(int sizeDelta, string expectedFailure)
    {
        byte[] raw = TwoBlocks();
        ReadOnlySpan<byte> marker = [0x1f, 0x8b, 8, 0, 0, 0, 0, 0, 0, 0x0b];
        int first = raw.AsSpan().IndexOf(marker);
        int second = first + marker.Length + raw.AsSpan(first + marker.Length).IndexOf(marker);
        int payloadBytes = (int)BitConverter.ToUInt32(raw, second - 16) - 8;
        int trailer = second + payloadBytes - 8;
        if (sizeDelta == 0) raw[trailer] ^= 1;
        else
        {
            var size = raw.AsSpan(trailer + 4, 4);
            uint length = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(size);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)(length + sizeDelta));
        }
        var (tags, idWidth) = Framing;
        var serial = new List<(int Channel, ulong Owner, long Offset)>();
        var parallel = new List<(int Channel, ulong Owner, long Offset)>();

        Assert.False(PartitionFraming.Walk(raw, tags, idWidth,
            record => serial.Add((record.Channel, record.Owner, record.Offset)), out var serialFailure, out _));
        Assert.False(PartitionFraming.Walk(raw, tags, idWidth,
            record => parallel.Add((record.Channel, record.Owner, record.Offset)), out var parallelFailure, out _, segmentBytes: []));

        Assert.Equal(expectedFailure, serialFailure);
        Assert.Equal(serialFailure, parallelFailure);
        Assert.NotEmpty(serial);
        Assert.Equal(serial, parallel);
    }
}
