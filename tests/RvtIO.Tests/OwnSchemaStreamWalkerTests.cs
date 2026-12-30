using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The walks over a partition stream of a file read by its own schema look for the class tags the file gives the records and
/// the geometry blocks, and report the class of a block by its Revit 2022 number.</summary>
public class OwnSchemaStreamWalkerTests
{
    private const ushort OwnHeader = 0x0A40, OwnCurrent = 0x0A01, OwnEarlier = 0x0A02, OwnCurve = 0x0A03;

    private static FileLayout OwnLayout() => OwnLayoutScaffold.Layout(8, (OwnLayoutScaffold.ElementHeader, OwnHeader),
        (OwnLayoutScaffold.CurrentGeometry, OwnCurrent), (OwnLayoutScaffold.EarlierGeometry, OwnEarlier), (OwnLayoutScaffold.SketchCurve, OwnCurve));

    /// <summary>[id:4][hash:4][size:4][tag:2][size - 2 bytes][size echo:4].</summary>
    private static byte[] Block(ushort tag, uint id, int size = 24)
    {
        var bytes = new byte[16 + size];
        BitConverter.TryWriteBytes(bytes.AsSpan(0), id);
        BitConverter.TryWriteBytes(bytes.AsSpan(8), (uint)size);
        BitConverter.TryWriteBytes(bytes.AsSpan(12), tag);
        BitConverter.TryWriteBytes(bytes.AsSpan(12 + size), (uint)size);
        return bytes;
    }

    private static byte[] Join(params byte[][] parts) => [.. parts.SelectMany(part => part)];

    /// <summary>The scan that skips to the next possible item must stop at a record whose tag is the file's own, in a stream long enough
    /// for it to skip by vectors.</summary>
    [Theory]
    [InlineData(true, OwnHeader)]
    [InlineData(false, (ushort)0x053C)]
    public void TheWalkFindsARecordOfTheTagTheFileGivesTheHeader(bool ownLayout, ushort tag)
    {
        byte[] stream = Join(Enumerable.Repeat((byte)0xAA, 100).ToArray(),
            OwnSchemaRecordHeaderTests.Record(tag, 77, 24, true), OwnSchemaRecordHeaderTests.Record(tag, 78, 24, true));
        var seen = new List<uint>();
        using var scope = ownLayout ? TfBlockDeserializer.UseFile(OwnLayout(), null) : null;
        TfStreamWalker.Walk([stream], new HashSet<uint> { 77, 78 }, (_, _, _, _, _) => Assert.Fail("A record is no block."),
            (_, _, id) => seen.Add(id));
        Assert.Equal([77u, 78u], seen);
    }

    [Theory]
    [InlineData(true, OwnCurrent, OwnLayoutScaffold.CurrentGeometry)]
    [InlineData(false, (ushort)0x07D7, OwnLayoutScaffold.CurrentGeometry)]
    public void TheWalkReportsABlockByTheClassOfRevit2022(bool ownLayout, ushort tag, int expected)
    {
        var seen = new List<(uint Id, ushort Class)>();
        using var scope = ownLayout ? TfBlockDeserializer.UseFile(OwnLayout(), null) : null;
        TfStreamWalker.Walk([Block(tag, 5)], [], (_, _, _, cls, id) => seen.Add((id, cls)));
        Assert.Equal([(5u, (ushort)expected)], seen);
    }

    // the three kinds of geometry block in the reverse of the order the scans report them, a block of an element nobody asked for,
    // and a block that has the tag Revit 2022 numbers the current geometry with
    private static byte[] ScanStream(bool ownLayout) => Join(
        Block(ownLayout ? OwnCurve : (ushort)0x0346, 1),
        Block(ownLayout ? OwnEarlier : (ushort)0x07D6, 2),
        Block(ownLayout ? OwnCurrent : (ushort)0x07D7, 3),
        Block(ownLayout ? OwnCurrent : (ushort)0x07D7, 4),
        ownLayout ? Block(0x07D7, 5) : []);

    private static readonly (uint Id, ushort Class)[] ExpectedScan =
        [(3, OwnLayoutScaffold.CurrentGeometry), (2, OwnLayoutScaffold.EarlierGeometry), (1, OwnLayoutScaffold.SketchCurve)];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheTargetedScanFindsTheGeometryBlocksByTheTagsOfTheFile(bool ownLayout)
    {
        var seen = new List<(uint Id, ushort Class)>();
        using var scope = ownLayout ? TfBlockDeserializer.UseFile(OwnLayout(), null) : null;
        TfStreamWalker.ScanBlocks([ScanStream(ownLayout)], new HashSet<uint> { 1, 2, 3, 5 }, (_, _, _, cls, id) => seen.Add((id, cls)));
        Assert.Equal(ExpectedScan, seen);
    }

    /// <summary>The scan over slices finds a tag that lies across two chunks as well.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void TheSliceScanFindsTheGeometryBlocksByTheTagsOfTheFile(bool ownLayout, bool splitInsideATag)
    {
        byte[] stream = ScanStream(ownLayout);
        // the tag of the first block is at 12 and 13
        byte[][] chunks = splitInsideATag ? [stream[..13], stream[13..]] : [stream];
        var seen = new List<(uint Id, ushort Class)>();
        using var scope = ownLayout ? TfBlockDeserializer.UseFile(OwnLayout(), null) : null;
        TfStreamWalker.ScanBlockSlices(chunks, new HashSet<uint> { 1, 2, 3, 5 }, (_, _, _, cls, id) => seen.Add((id, cls)));
        Assert.Equal(ExpectedScan, seen);
    }
}
