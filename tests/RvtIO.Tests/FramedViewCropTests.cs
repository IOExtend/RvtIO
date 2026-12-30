using System.Buffers.Binary;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The crop box of a viewer record the record walk of a file with its own schema framed (BlockParser.CollectViewCrop), kept
/// beside the boxes of the chunk scan (ParsingState.FramedViewCrops) and joined to its view like them.</summary>
public class FramedViewCropTests
{
    private static readonly double[] Offsets = [45.0, -20.0, 15.0, -50.0, 100, -100];
    private static readonly byte[] Flags = [1, 1, 1, 1, 0, 0, 1];

    /// <summary>A block (id, hash, size, class word) holding the bounded space and, 62 bytes after it, the viewed element id.</summary>
    private static byte[] Block(uint eid, int viewId, out uint size, int padBefore = 0)
    {
        var payload = new List<byte>();
        payload.AddRange(new byte[64]);
        foreach (double v in new double[] { 0, 0, 10 }) payload.AddRange(BitConverter.GetBytes(v));
        foreach (double v in new double[] { 1, 0, 0, 0, 1, 0, 0, 0, -1 }) payload.AddRange(BitConverter.GetBytes(v));
        foreach (double v in Offsets) payload.AddRange(BitConverter.GetBytes(v));
        payload.AddRange(Flags);
        payload.AddRange(new byte[62]);
        payload.AddRange(BitConverter.GetBytes(viewId));
        payload.AddRange(new byte[64]);
        var data = new byte[padBefore + 16 + payload.Count];
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(padBefore), eid);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(padBefore + 8), payload.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(padBefore + 12), 0xFFFF0001);
        payload.CopyTo(data, padBefore + 16);
        size = (uint)payload.Count;
        return data;
    }

    private static Dictionary<uint, (double[] Origin, double[][] Basis, double[] Offsets, bool[] BoundActive, int RawViewId)> Crops() => new();

    [Fact]
    public void CollectViewCrop_ReadsTheBoxOfTheRecordAtItsOwnStart()
    {
        byte[] data = Block(313, 312, out uint size, padBefore: 40);
        var crops = Crops();

        BlockParser.CollectViewCrop(data, 40, size, 313, crops);

        var crop = Assert.Contains(313u, crops);
        Assert.Equal(312, crop.RawViewId);
        Assert.Equal(10, crop.Origin[2]);
        Assert.Equal(Offsets, crop.Offsets);
        Assert.Equal([true, true, true, true, false, false], crop.BoundActive);
    }

    [Fact]
    public void CollectViewCrop_KeepsTheFirstBoxOfAnId()
    {
        byte[] first = Block(313, 312, out uint size);
        byte[] second = Block(313, 999, out uint secondSize);
        var crops = Crops();

        BlockParser.CollectViewCrop(first, 0, size, 313, crops);
        BlockParser.CollectViewCrop(second, 0, secondSize, 313, crops);

        Assert.Equal(312, crops[313].RawViewId);
    }

    [Fact]
    public void CollectViewCrop_StopsAtTheEndOfTheDataWhenTheSizeReachesPastIt()
    {
        byte[] data = Block(313, 312, out _);
        var crops = Crops();

        BlockParser.CollectViewCrop(data, 0, 1_000_000, 313, crops);

        Assert.Equal(312, Assert.Contains(313u, crops).RawViewId);
    }

    [Fact]
    public void CollectViewCrop_FindsNothingInARecordWithoutABox()
    {
        var data = new byte[16 + 300];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 313);
        for (int i = 16; i < data.Length; i++) data[i] = (byte)(i * 7);
        var crops = Crops();

        BlockParser.CollectViewCrop(data, 0, 300, 313, crops);

        Assert.Empty(crops);
    }

    private static Element ViewWith(ParsingState state, Action<ParsingState> arrange)
    {
        arrange(state);
        var view = new Element { Id = 312 };
        ElementBuilder.ApplyViewCrops(new RevitFileInfo { Elements = [view] }, state);
        return view;
    }

    private static (double[], double[][], double[], bool[], int) Box(double[] offsets, int viewId = 312) =>
        ([0, 0, 10], [[1, 0, 0], [0, 1, 0], [0, 0, -1]], offsets, [true, true, true, true, false, false], viewId);

    [Fact]
    public void ApplyViewCrops_JoinsAFramedBoxToItsView()
    {
        var view = ViewWith(new ParsingState(), state => state.FramedViewCrops[313] = Box(Offsets));

        Assert.NotNull(view.ViewCrop);
        Assert.Equal((-20.0, -50.0, 45.0, 15.0), (view.ViewCrop!.X0, view.ViewCrop.Y0, view.ViewCrop.X1, view.ViewCrop.Y1));
        Assert.True(view.ViewCrop.Active);
    }

    [Fact]
    public void ApplyViewCrops_PrefersTheBoxOfTheChunkScanOverAFramedOne()
    {
        var view = ViewWith(new ParsingState(), state =>
        {
            state.FramedViewCrops[313] = Box([60.0, -30.0, 25.0, -40.0, 100, -100]);
            state.ViewCropBlocks[314] = Box(Offsets);
        });

        Assert.Equal(-20.0, view.ViewCrop!.X0);
    }

    [Fact]
    public void ApplyViewCrops_IgnoresAFramedBoxThatNamesNoView()
    {
        var view = ViewWith(new ParsingState(), state => state.FramedViewCrops[313] = Box(Offsets, viewId: 999));

        Assert.Null(view.ViewCrop);
    }
}
