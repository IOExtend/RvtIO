using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;
using static RvtIO.Parsing.WideBlockWalker;

namespace RvtIO.Tests;

public class GraphicalColumnScheduleTests
{
    [Theory]
    [InlineData(2, 4, 0, true)]
    [InlineData(4, 2, 0, false)]
    [InlineData(2, 4, 1, false)]
    public void PlacementReadsOnlyOrderedUnrotatedRows(int first, int last, int orientation, bool supported)
    {
        var walk = new Walk { Exact = true };
        walk.Captures.AddRange([
            Integer("Viewport.m_dbViewId", 50),
            Integer("Viewport.m_viewportOrientation", orientation),
            Integer("GCSViewport.m_rowsFrom", first),
            Integer("GCSViewport.m_rowsThru", last),
            new("all:Viewport.m_offset@0", CaptureKind.Real, 0, 1, null, true, -1, "Viewport", "m_offset"),
            new("all:Viewport.m_offset@1", CaptureKind.Real, 0, 2, null, true, -1, "Viewport", "m_offset"),
            new("all:Viewport.m_offset@2", CaptureKind.Real, 0, 0, null, true, -1, "Viewport", "m_offset"),
        ]);
        var placement = GraphicalColumnScheduleReader.ReadPlacement(walk);
        Assert.Equal(supported, placement != null);
        if (placement != null)
        {
            Assert.Equal(50, placement.ViewId);
            Assert.Equal(first, placement.FirstRow);
            Assert.Equal(last, placement.LastRow);
            Assert.Equal(new double[] { 1, 2, 0 }, placement.Offset);
        }

        static Capture Integer(string key, int value) =>
            new("all:" + key, CaptureKind.Integer, value, 0, null, true, -1, key[..key.IndexOf('.')], key[(key.IndexOf('.') + 1)..]);
    }

    [Fact]
    public void SegmentKeepsBothGridRowsAndPlacesColumnsOnlyInSelectedRow()
    {
        var data = new RevitFileInfo
        {
            Elements = [Level(10, "Lower", 0), Level(11, "Upper", 1), Column(20, "A-1"), Column(21, "B-1")],
        };
        var doc = RvtDocument.FromInfo(data);
        var text = new GraphicalColumnSchedule.TextStyle(0.006, false);
        var schedule = new GraphicalColumnSchedule([10, 11], new HashSet<int> { 11 },
            [new(-1, -1, 0, 0, [20]), new(-1, -1, 0, 0, [21])], 1, 0.01, 0.1, 0.1, 0.05, 0.1, 0.05,
            0, 0, false, "", text, text, text);
        var page = new PdfDocument().AddPage(new(220, 270));
        var placement = new GraphicalColumnPlacement(30, [0, 0, 0], 2, 2, null, null);
        var bounds = SheetComposer.DrawGraphicalColumnSchedule(page, doc, schedule, placement, 10, 170);

        Assert.NotNull(bounds);
        Assert.Equal(75.512, bounds.Value.Y, 3);
        Assert.Equal(48.768, bounds.Value.Height, 3);
        Assert.Equal(3, page.Content.Split(" re S\n", StringSplitOptions.None).Length - 1);
        Assert.Contains("(A-1)", page.Content);
        Assert.Contains("(B-1)", page.Content);
        Assert.Contains("(Lower)", page.Content);
        Assert.DoesNotContain("(Upper)", page.Content);

        static Element Level(int id, string name, double elevation) => new()
        {
            Id = id, Name = name,
            Parameters = [new(new Parameter.DefinitionData((int)BuiltInParameter.LEVEL_ELEV, "Elevation"))
                { StorageType = StorageType.Double, Value = elevation }],
        };

        static Element Column(int id, string location) => new()
        {
            Id = id, BoundingBox = [0, 0, 0, 0.5, 0.5, 1],
            Parameters = [new(new Parameter.DefinitionData((int)BuiltInParameter.COLUMN_LOCATION_MARK, "Column Location Mark"))
                { StorageType = StorageType.String, Value = location }],
        };
    }
}
