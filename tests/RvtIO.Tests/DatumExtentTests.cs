using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public sealed class DatumExtentTests
{
    [Fact]
    public void CircularDatumRadius_UsesTheSavedOutlineAndLevelQuarters()
    {
        const double radius = 0.025;
        double[] gridBox = [-radius, -radius, 0, radius, radius, 0];
        var gridArc = new TfBlockDeserializer.FamilyAnnotationArc(0, 0, radius, 10, 369.82, -1);
        Assert.Equal(radius, RvtFileReader.CircularDatumRadius(true, gridBox, [gridArc], 0, false));
        Assert.Null(RvtFileReader.CircularDatumRadius(true, gridBox, [gridArc with { End = 320 }], 0, false));
        Assert.Null(RvtFileReader.CircularDatumRadius(true, gridBox, [], 4, false));

        double[] levelBox = [0, -radius, 0, 2 * radius, radius, 0];
        var levelArc = gridArc with { X = radius };
        var upperLeft = levelArc with { Start = 90, End = 180 };
        var lowerRight = levelArc with { Start = -90, End = 0 };
        Assert.Equal(radius, RvtFileReader.CircularDatumRadius(false, levelBox, [levelArc, upperLeft, lowerRight], 4, true));
        Assert.Null(RvtFileReader.CircularDatumRadius(false, levelBox, [levelArc, upperLeft, upperLeft], 4, true));
    }

    [Fact]
    public void ExtractDatumHead_ReadsLevelLineCategoryFromInlineAttributes()
    {
        const int type = 100, category = 101, symbol = 102;
        const ushort levelAttributes = 2301;
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        buffer.Position = 0x2e;
        writer.Write(1);
        writer.Write(type);
        foreach (int id in new[] { -1, -1, -1, -1, -1, -1, -1 }) writer.Write(id);
        writer.Write(new byte[3]);
        writer.Write(0); // symbol info pointer
        writer.Write(-1);
        writer.Write(-1);
        writer.Write(103); // font
        writer.Write(category);
        writer.Write(0); // background
        writer.Write(new byte[3]);
        writer.Write(0.0);
        writer.Write(104); // leader category
        writer.Write(0);
        writer.Write(symbol);
        writer.Write(false);
        uint size = (uint)buffer.Position - 12;
        writer.Write(size);
        buffer.Position = 0;
        writer.Write(type);
        writer.Write(0);
        writer.Write(size);
        writer.Write(levelAttributes);

        var head = TfBlockDeserializer.ExtractDatumHead(buffer.ToArray(), 0, size, levelAttributes);
        Assert.NotNull(head);
        Assert.Equal(symbol, head.SymbolId);
        Assert.Equal(category, head.LevelLineCategory);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ExtractDatumHead_ReadsTheCenterSegmentStyleAndEndSegmentLengthOfAGridType(int centerStyle)
    {
        const int type = 100, symbol = 102, bubblePosition = 3;
        const ushort gridClass = 2109;
        const double endSegmentLength = 0.08;
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        buffer.Position = 0x2e;
        writer.Write(1);
        writer.Write(type);
        foreach (int id in new[] { -1, -1, -1, -1, -1, -1, -1 }) writer.Write(id);
        writer.Write(new byte[3]);
        writer.Write(0); // symbol info pointer
        writer.Write(-1);
        writer.Write(-1);
        writer.Write(103); // font
        writer.Write(101); // line category
        writer.Write(0); // background
        writer.Write(new byte[3]);
        writer.Write(endSegmentLength);
        writer.Write(104); // leader category
        writer.Write(symbol);
        writer.Write(105); // category for the center segment
        writer.Write(centerStyle);
        writer.Write(bubblePosition);
        writer.Write(false); // bubble at end 1
        writer.Write(true); // bubble at end 2
        uint size = (uint)buffer.Position - 12;
        writer.Write(size);
        buffer.Position = 0;
        writer.Write(type);
        writer.Write(0);
        writer.Write(size);
        writer.Write(gridClass);

        var head = TfBlockDeserializer.ExtractDatumHead(buffer.ToArray(), 0, size, gridClass);

        Assert.NotNull(head);
        Assert.Equal(symbol, head.SymbolId);
        Assert.Equal(centerStyle, head.CenterSegmentStyle);
        Assert.Equal(endSegmentLength, head.EndSegmentLength);
        Assert.Equal(bubblePosition, head.GridBubblePosition);
        Assert.False(head.BubbleAtEnd1);
        Assert.True(head.BubbleAtEnd2);
    }

    [Fact]
    public void ExtractDatumHead_LeavesTheCenterSegmentStyleOfALevelHeadUnread()
    {
        const int type = 100, symbol = 102;
        const ushort levelAttributes = 2301;
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        buffer.Position = 0x2e;
        writer.Write(1);
        writer.Write(type);
        foreach (int id in new[] { -1, -1, -1, -1, -1, -1, -1 }) writer.Write(id);
        writer.Write(new byte[3]);
        writer.Write(0); // symbol info pointer
        writer.Write(-1);
        writer.Write(-1);
        writer.Write(103); // font
        writer.Write(101); // line category
        writer.Write(0); // background
        writer.Write(new byte[3]);
        writer.Write(0.0);
        writer.Write(104); // leader category
        writer.Write(0);
        writer.Write(symbol);
        writer.Write(false);
        uint size = (uint)buffer.Position - 12;
        writer.Write(size);
        buffer.Position = 0;
        writer.Write(type);
        writer.Write(0);
        writer.Write(size);
        writer.Write(levelAttributes);

        var head = TfBlockDeserializer.ExtractDatumHead(buffer.ToArray(), 0, size, levelAttributes);

        Assert.NotNull(head);
        Assert.Null(head.CenterSegmentStyle);
        Assert.Null(head.EndSegmentLength);
    }

    [Theory]
    [InlineData(-1, 0, true)]
    [InlineData(-1, 1, false)]
    [InlineData(0, 0, false)]
    public void ExtractViewDatumExtents_KeepsOnlyAConfirmedEmptyPlanMap(double normalZ, int entryCount, bool emptyPlan)
    {
        const int owner = 100, view = 200;
        const ushort extentClass = 1471;
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        buffer.Position = 0x2e;
        writer.Write(1);
        writer.Write(owner);
        foreach (int id in new[] { -1, -1, -1, view, -1, -1, -1 }) writer.Write(id);
        writer.Write(new byte[3]);
        writer.Write(normalZ == -1 ? 0.0 : 1.0);
        writer.Write(0.0);
        writer.Write(normalZ);
        writer.Write(view);
        writer.Write(entryCount);
        if (entryCount == 1)
        {
            writer.Write(300);
            writer.Write(0); // Absent deferred record, in a nonempty list.
        }
        uint size = (uint)buffer.Position - 12;
        writer.Write(size);
        buffer.Position = 0;
        writer.Write(owner);
        writer.Write(0);
        writer.Write(size);
        writer.Write(extentClass);

        var result = TfBlockDeserializer.ExtractViewDatumExtents(buffer.ToArray(), 0, size, extentClass);

        if (emptyPlan)
        {
            Assert.NotNull(result);
            Assert.True(result.EmptyPlanMap);
            Assert.Equal(view, result.ViewId);
            Assert.Empty(result.Datums);
        }
        else Assert.Null(result);
    }

    [Theory]
    [InlineData(3, false, -1, true)]
    [InlineData(3, true, -1, false)]
    [InlineData(3, false, 3, false)]
    [InlineData(1, false, -1, true)]
    public void ExtractViewDatumExtents_ReadsContinuousSectionTrace(
        int segmentCount, bool hideLine, double visibleLength, bool supported)
    {
        const int owner = 100, view = 200, section = 300;
        const ushort extentClass = 1471, sectionClass = 886;
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        buffer.Position = 0x2e;
        writer.Write(1);
        writer.Write(owner);
        foreach (int id in new[] { -1, -1, -1, view, -1, -1, -1 }) writer.Write(id);
        writer.Write(new byte[3]);
        foreach (double value in new double[] { 0, 0, -1 }) writer.Write(value);
        writer.Write(view);
        writer.Write(1);
        writer.Write(section);
        writer.Write(uint.MaxValue);
        writer.Write(sectionClass);
        writer.Write(segmentCount);
        writer.Write(visibleLength);
        writer.Write(-1.0);
        for (int i = 1; i < segmentCount; i++)
        {
            writer.Write(-1.0);
            writer.Write(-1.0);
        }
        double[] bounds = segmentCount == 1 ? [2, 42, 0, 10, 2, 0] : [-8, 42, 0, 10, -2, 32];
        foreach (double value in bounds) writer.Write(value);
        writer.Write(1);
        writer.Write(2);
        writer.Write(hideLine);
        uint size = (uint)buffer.Position - 12;
        writer.Write(size);
        buffer.Position = 0;
        writer.Write(owner);
        writer.Write(0);
        writer.Write(size);
        writer.Write(extentClass);

        var extent = TfBlockDeserializer.ExtractViewDatumExtents(buffer.ToArray(), 0, size, extentClass);
        if (supported)
        {
            Assert.NotNull(extent);
            Assert.Empty(extent.Datums);
            var expected = segmentCount == 1
                ? new TfBlockDeserializer.SectionTraceExtent(2, 42, 1)
                : new TfBlockDeserializer.SectionTraceExtent(-2, 32, 3);
            Assert.Equal(expected, extent.Sections![section]);
        }
        else Assert.Null(extent);
    }

    // An upright view moved the tail of a section line only; a plan keeps no such ends.
    [Theory]
    [InlineData(0, 1, 0, true)]
    [InlineData(0, 0, -1, false)]
    public void ExtractViewDatumExtents_KeepsTheSectionLineEndsAnUprightViewMoved(
        double normalX, double normalY, double normalZ, bool kept)
    {
        const int owner = 100, view = 200, section = 300;
        const ushort extentClass = 1471, sectionClass = 886;
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        buffer.Position = 0x2e;
        writer.Write(1);
        writer.Write(owner);
        foreach (int id in new[] { -1, -1, -1, view, -1, -1, -1 }) writer.Write(id);
        writer.Write(new byte[3]);
        foreach (double value in new[] { normalX, normalY, normalZ }) writer.Write(value);
        writer.Write(view);
        writer.Write(1);
        writer.Write(section);
        writer.Write(uint.MaxValue);
        writer.Write(sectionClass);
        writer.Write(1);
        writer.Write(-1.0);
        writer.Write(-1.0);
        foreach (double value in new double[] { -11, -9, 0, 10, 0, -9 }) writer.Write(value);
        writer.Write(1);
        writer.Write(2);
        writer.Write(false);
        uint size = (uint)buffer.Position - 12;
        writer.Write(size);
        buffer.Position = 0;
        writer.Write(owner);
        writer.Write(0);
        writer.Write(size);
        writer.Write(extentClass);

        var extent = TfBlockDeserializer.ExtractViewDatumExtents(buffer.ToArray(), 0, size, extentClass);
        if (kept)
        {
            Assert.NotNull(extent);
            Assert.Empty(extent.Sections!);
            Assert.Equal((0d, -9d), extent.SectionEnds![section]);
        }
        else Assert.Null(extent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExtractViewDatumExtents_BindsDeferredLeaderToItsDatum(bool freeEnd)
    {
        const int owner = 100, view = 200, datum = 300;
        const ushort extentClass = 1471, datumClass = 1054, leaderClass = 622;
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.BaseStream.Position = 0x2e;
        writer.Write(1); // project document handle
        writer.Write(owner);
        foreach (int id in new[] { -1, -1, -1, view, -1, -1, -1 }) writer.Write(id);
        writer.Write(new byte[3]); // element flags
        WriteDoubles(1, 0, 0);
        writer.Write(view);
        writer.Write(1); // extent map count
        writer.Write(datum);
        writer.Write(uint.MaxValue);
        writer.Write(datumClass);
        WriteDoubles(-10, 20, -12, 15, -1, -1);
        writer.Write(-1); // the extent-map owner supplies the view
        writer.Write((byte)0x30);
        if (freeEnd) writer.Write(0);
        writer.Write(uint.MaxValue);
        writer.Write(leaderClass);
        if (!freeEnd) writer.Write(0);
        WriteDoubles(3, -14, 5, 3, -17, 4, 3, -20, 4, 0.09, -0.01, 0.7);
        writer.Write(2);
        writer.Write(1);
        writer.Write(false);
        uint size = (uint)buffer.Position - 12;
        writer.Write(size);
        writer.BaseStream.Position = 0;
        writer.Write(owner);
        writer.Write(0);
        writer.Write(size);
        writer.Write(extentClass);
        byte[] block = buffer.ToArray();

        var result = TfBlockDeserializer.ExtractViewDatumExtents(block, 0, size, extentClass);

        Assert.NotNull(result);
        Assert.Equal(view, result.ViewId);
        var extent = Assert.Single(result.Datums);
        Assert.Equal(datum, extent.Key);
        Assert.Equal(-10, extent.Value.FreeEnd);
        Assert.Equal(20, extent.Value.BubbleEnd);
        var leader = freeEnd ? extent.Value.FreeEndLeader : extent.Value.BubbleLeader;
        Assert.Equal(new double[] { 3, -17, 4 }, leader?.Elbow);
        Assert.Null(freeEnd ? extent.Value.BubbleLeader : extent.Value.FreeEndLeader);
        block[^1] ^= 1;
        Assert.Null(TfBlockDeserializer.ExtractViewDatumExtents(block, 0, size, extentClass));

        void WriteDoubles(params double[] values)
        {
            foreach (double value in values) writer.Write(value);
        }
    }

    [Fact]
    public void ExtractViewDatumExtents_ReadsTheEndSegmentLengthsOfTheView()
    {
        const int owner = 100, view = 200, datum = 300;
        const ushort extentClass = 1471, datumClass = 1054;
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.BaseStream.Position = 0x2e;
        writer.Write(1); // project document handle
        writer.Write(owner);
        foreach (int id in new[] { -1, -1, -1, view, -1, -1, -1 }) writer.Write(id);
        writer.Write(new byte[3]); // element flags
        foreach (double value in new double[] { 0, 0, -1 }) writer.Write(value);
        writer.Write(view);
        writer.Write(1); // extent map count
        writer.Write(datum);
        writer.Write(uint.MaxValue);
        writer.Write(datumClass);
        // Free and bubble ends, their 3D copies, then the two end segment lengths that the view keeps.
        foreach (double value in new double[] { 0, 0, 0, 0, 54.5, 65 }) writer.Write(value);
        writer.Write(view);
        writer.Write((byte)1);
        writer.Write(0); // no bubble leader
        writer.Write(0); // no free end leader
        uint size = (uint)buffer.Position - 12;
        writer.Write(size);
        writer.BaseStream.Position = 0;
        writer.Write(owner);
        writer.Write(0);
        writer.Write(size);
        writer.Write(extentClass);

        var result = TfBlockDeserializer.ExtractViewDatumExtents(buffer.ToArray(), 0, size, extentClass);

        Assert.NotNull(result);
        var extent = Assert.Single(result.Datums).Value;
        Assert.Equal((54.5, 65d), extent.EndSegmentLengths);
        Assert.Equal(1, extent.Overrides);
    }
}
