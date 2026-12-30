using System.Buffers.Binary;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Without a layout of the file the scans work with the class numbers of the Revit 2022 layout, as they always have.</summary>
public class NativeLayoutScanTests
{
    [Fact]
    public void WithoutAViewTheFileTagOfAClassIsTheClassItself()
    {
        Assert.Equal(1340, TfBlockDeserializer.FileTagOf(1340));
        Assert.Equal(2007, TfBlockDeserializer.FileTagOf(2007));
        var markers = TfStreamWalker.BlockMarkers.OfFile();
        Assert.Equal(0x07D7, markers.Current);
        Assert.Equal(0x07D6, markers.Earlier);
        Assert.Equal(0x0346, markers.Curve);
    }

    [Theory]
    [InlineData((ushort)0x053C, true)]
    [InlineData((ushort)0x04F8, true)]
    [InlineData((ushort)0x0513, false)]
    [InlineData((ushort)0, false)]
    public void ARecordStartsWithTheClassTagOfTheElementHeader(ushort magic, bool record) =>
        Assert.Equal(record, TfBlockDeserializer.IsRecordMagic(magic));

    [Fact]
    public void TheMarkersOfBlocksAreTheTagsOfTheGeometryAndCurveClasses()
    {
        var markers = TfStreamWalker.BlockMarkers.OfFile();
        Assert.True(markers.IsMarker(0xD7, 0x07));
        Assert.True(markers.IsMarker(0xD6, 0x07));
        Assert.True(markers.IsMarker(0x46, 0x03));
        Assert.False(markers.IsMarker(0xD8, 0x07));
        Assert.False(markers.IsMarker(0, 0));
    }

    [Fact]
    public void TheClassWordKeepsItsHighHalfAndCanonicalisesTheTag()
    {
        var block = new byte[24];
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(12), 0xFFFF0702);
        Assert.Equal(0xFFFF0702u, BlockHeader.Narrow.ClassWord(block, 0));
        Assert.Equal((ushort)0x0702, BlockHeader.Narrow.ClassTag(block, 0));
    }
}
