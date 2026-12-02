using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;
using static RvtIO.Parsing.WideBlockWalker;

namespace RvtIO.Tests;

public class PlanWireTests
{
    [Theory]
    [InlineData(true, 0, 3, true)]
    [InlineData(false, 0, 3, false)]
    [InlineData(true, 1, 3, false)]
    [InlineData(true, 0, 2, false)]
    public void ReadCircularWireRequiresThreeCompleteVertices(bool exact, int type, int storedCount, bool accepted)
    {
        var walk = new Walk { Exact = exact };
        walk.Captures.Add(new("RbsWireCurve.m_eType", CaptureKind.Integer, type, 0, null, true, -1,
            "RbsWireCurve", "m_eType"));
        walk.Captures.Add(new("RbsWireCurve.m_bDrawCircularArc", CaptureKind.Integer, 1, 0, null, true, -1,
            "RbsWireCurve", "m_bDrawCircularArc"));
        const string key = "all:RbsFigureCurve.m_rgPoints";
        walk.Captures.Add(new(key + "#", CaptureKind.Integer, storedCount, 0, null, true, -1, "RbsFigureCurve", "m_rgPoints"));
        for (int i = 0; i < 3; i++)
            for (int axis = 0; axis < 3; axis++)
                walk.Captures.Add(new($"{key}@{i}/{axis}", CaptureKind.Real, 0, i + axis, null, true, -1,
                    "RbsFigureCurve", "m_rgPoints"));

        var wire = PlanWireReader.Read(walk);
        Assert.Equal(accepted, wire != null);
        if (wire != null)
        {
            Assert.True(wire.Circular);
            Assert.Equal(new (double, double)[] { (0, 1), (1, 2), (2, 3) }, wire.Points);
        }
    }

    [Theory]
    [InlineData(true, 1.035533905933)]
    [InlineData(false, 1.25)]
    public void IntermediateVertexControlsTheQuadraticSpline(bool circular, double middleY)
    {
        var spline = PlanPrinter.WireSpline((0, 0), (2.5, 2.5), (5, 0), circular);
        Assert.Equal((0d, 0d), spline[0]);
        Assert.Equal((5d, 0d), spline[^1]);
        Assert.Equal(2.5, spline[spline.Count / 2].X, 10);
        Assert.Equal(middleY, spline[spline.Count / 2].Y, 10);
    }

    [Theory]
    [InlineData(10, false, true)]
    [InlineData(11, false, false)]
    [InlineData(10, true, false)]
    public void PrintsWiresOnlyInTheirVisibleOwnerView(int view, bool hideCategory, bool printed)
    {
        var data = new RevitFileInfo
        {
            Elements = [new Element
            {
                Id = 1, SerializedOwnerDbViewId = 10, CategoryId = (int)BuiltInCategory.OST_Wire,
                PlanWire = new PlanWire([(0, 0), (1, 0)], false),
            }],
            ViewHiddenCategories = hideCategory ? new Dictionary<int, HashSet<int>>
            {
                [view] = [(int)BuiltInCategory.OST_Wire],
            } : null,
        };
        var page = new PdfDocument().AddPage(new(100, 100));
        PlanPrinter.DrawWires(page, RvtDocument.FromInfo(data), view,
            EmptyContent(), 100, 5, 5);
        Assert.Equal(printed, page.Content.Contains(" l S\n", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void MatchlineFollowsTheSavedAnnotationCrop(bool annotationCrop, bool hide, bool printed)
    {
        const int category = (int)BuiltInCategory.OST_Matchline;
        var view = new Element
        {
            Id = 10,
            ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], 0, -1, 20, 1, true),
            ViewAnnotationCropActive = annotationCrop,
            ViewAnnotationCrop = (0.1, 0.1, 0.1, 0.1),
        };
        var data = new RevitFileInfo
        {
            Elements = [view, new Element { Id = 1, CategoryId = category, Matchline = [new(-20, 0, 40, 0)] }],
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)> { [2] = (category, -1, 1, 1, 0, 3) },
            LinePatterns = new Dictionary<int, (string, List<(double, int)>)> { [3] = ("Dash", [(12d / 864, 0), (6d / 864, 1)]) },
            PenWidthTable = (new Dictionary<int, double[]>(), [4d / 304.8]),
            ViewHiddenCategories = hide ? new Dictionary<int, HashSet<int>> { [view.Id] = [category] } : null,
        };
        var page = new PdfDocument().AddPage(new(100, 100));
        PlanPrinter.DrawMatchlines(page, RvtDocument.FromInfo(data), view, EmptyContent(), 100, 0, 0, true);
        Assert.Equal(printed, page.Content.Contains("q 1 J 1 j", StringComparison.Ordinal));
        if (printed)
            Assert.Contains("-86.4 0 m 259.2 0 l", page.Content);
    }

    [Fact]
    public void CropDiscardsWireSegmentsOutsideAndKeepsSeparateRuns()
    {
        (double, double)[] wire = [(-1, 1), (1, 1), (3, 1), (3, 2), (1, 2), (-1, 2)];
        var runs = PlanPrinter.WirePathsInCrop(wire, (0, 0, 2, 3)).ToArray();

        Assert.Equal(2, runs.Length);
        Assert.Equal(new (double, double)[] { (0, 1), (1, 1), (2, 1) }, runs[0]);
        Assert.Equal(new (double, double)[] { (2, 2), (1, 2), (0, 2) }, runs[1]);
    }

    private static PlanPrinter.PlanContent EmptyContent() =>
        new([], [], [], [], [], [], [], [], [], [], [], 0, 0, 304.8, 304.8);
}
