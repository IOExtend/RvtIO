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
    [InlineData(1, 0, 0.984, 0, 0.984, true, 0.984)]
    [InlineData(1, 1, -0.45, 0.984, 0.984, true, 0.984)]
    [InlineData(0, 1, 0.984, 0.984, 0.984, true, 0)]
    [InlineData(1, 1, 0.1617, 0, 0.375, true, 0)]
    [InlineData(1, 1, 0, 0, 0, false, 0)]
    public void ReadWireEndsStopAtTheDeviceSymbolOnlyWhenTheyFollowTheDevice(int startFlag, int endFlag, double startX,
        double startY, double endExtent, bool offsets, double expectedStart)
    {
        var walk = new Walk { Exact = true };
        void Add(string field, CaptureKind kind, long integer, double real) => walk.Captures.Add(new(
            $"RbsWireCurve.{field}", kind, integer, real, null, true, -1, "RbsWireCurve", field));
        Add("m_eType", CaptureKind.Integer, 0, 0);
        Add("m_bDrawCircularArc", CaptureKind.Integer, 1, 0);
        Add("m_bDynamicUpdateEnds@0", CaptureKind.Integer, startFlag, 0);
        Add("m_bDynamicUpdateEnds@1", CaptureKind.Integer, endFlag, 0);
        if (offsets)
        {
            Add("m_startOffsetVector@0", CaptureKind.Real, 0, startX);
            Add("m_startOffsetVector@1", CaptureKind.Real, 0, startY);
            Add("m_startOffsetVector@2", CaptureKind.Real, 0, 21.005);
            Add("m_endOffsetVector@0", CaptureKind.Real, 0, 0.1);
            Add("m_endOffsetVector@1", CaptureKind.Real, 0, -endExtent);
            Add("m_endOffsetVector@2", CaptureKind.Real, 0, 21.005);
        }
        const string key = "all:RbsFigureCurve.m_rgPoints";
        walk.Captures.Add(new(key + "#", CaptureKind.Integer, 3, 0, null, true, -1, "RbsFigureCurve", "m_rgPoints"));
        for (int i = 0; i < 3; i++)
            for (int axis = 0; axis < 3; axis++)
                walk.Captures.Add(new($"{key}@{i}/{axis}", CaptureKind.Real, 0, i + axis, null, true, -1,
                    "RbsFigureCurve", "m_rgPoints"));

        var wire = PlanWireReader.Read(walk)!;

        Assert.Equal(expectedStart, wire.StartClearance);
        Assert.Equal(endFlag == 1 && offsets && endExtent >= 0.25 ? endExtent : 0, wire.EndClearance);
        // The x and z components are kept for a device that prints an annotation symbol, however short they are.
        Assert.Equal(startFlag == 1 && offsets ? (startX, 21.005) : null, wire.StartOffset);
        Assert.Equal(endFlag == 1 && offsets ? (0.1, 21.005) : null, wire.EndOffset);
    }

    [Theory]
    [InlineData(3, 0, "", true)]
    [InlineData(2, 0, "", true)]
    [InlineData(3, 1, "", true)]
    [InlineData(2, 1, "", true)]
    [InlineData(3, 0, "other connector", false)]
    [InlineData(3, 0, "no symbol", false)]
    [InlineData(3, 0, "fine detail", false)]
    [InlineData(3, 0, "ceiling plan", false)]
    [InlineData(3, 0, "hidden device", false)]
    [InlineData(3, 0, "tilted device", false)]
    [InlineData(3, 0, "huge offset", false)]
    public void WireAtADeviceSymbolStartsFromTheSavedPointOnThatSymbol(int vertices, int end, string reason, bool moved)
    {
        // The device looks north, so its x axis points west. The offset is saved on the paper, and the symbol shows at any
        // detail level but fine.
        var symbol = new Internal.PretaggedSymbol([0, 0, 0], [], [], (0, 3));
        var device = new Element
        {
            Id = 2,
            DeviceSymbol = reason == "no symbol" ? null
                : new([0, 0, 0], reason == "tilted device" ? [0, 0, 1] : [-1, 0, 0], [0, 0, 1], [0, 1, 0], [symbol]),
        };
        var view = new Element { Id = 10 };
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DETAIL_LEVEL, "Detail", StorageType.Integer,
            reason == "fine detail" ? 3 : 2));
        if (reason == "ceiling plan")
            view.NativeListFields = new() { [TfClassNames.Key("DBViewPlan", "m_planViewType")] = 2 };
        (double, double) offset = (reason == "huge offset" ? 1e307 : 0.002, 0.008);
        int connector = reason == "other connector" ? 1 - end : end;
        var wire = new Element
        {
            Id = 1, SerializedOwnerDbViewId = view.Id, CategoryId = (int)BuiltInCategory.OST_Wire,
            PlanWire = new PlanWire(vertices == 3 ? [(0, 0), (5, 5), (10, 0)] : [(0, 0), (10, 0)], false,
                StartOffset: end == 0 ? offset : null, EndOffset: end == 1 ? offset : null),
            SerializedConnectorGraph = [(connector, 0, [(1, 1 - connector, 1), (2, 1, 1)])],
        };
        var data = new RevitFileInfo { Elements = [view, wire, device] };
        if (reason == "hidden device")
            data.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view.Id] = [device.Id] };
        var page = new PdfDocument().AddPage(new(100, 100));

        PlanPrinter.DrawWires(page, RvtDocument.FromInfo(data), view.Id, EmptyContent(), 100, 5, 5);

        var points = System.Text.RegularExpressions.Regex.Matches(page.Content, @"(-?[\d.]+) (-?[\d.]+) [ml]\b");
        var point = end == 0 ? points[0] : points[^1];
        double Value(int group) => double.Parse(point.Groups[group].Value, System.Globalization.CultureInfo.InvariantCulture);
        const double pointsPerMillimetre = 72 / 25.4;
        double saved = end == 0 ? 5 : 5 + 10 * 3.048;
        Assert.Equal((moved ? saved - 0.6096 : saved) * pointsPerMillimetre, Value(1), 3);
        Assert.Equal((moved ? 5 + 2.4384 : 5) * pointsPerMillimetre, Value(2), 3);
    }

    [Fact]
    public void WireStopsWhereTheSavedParabolaLeavesTheSymbolAndBulgesBetweenTheCutPoints()
    {
        var plain = PlanPrinter.WireSpline((0, 0), (2.5, 2.5), (5, 0), false);
        var cut = PlanPrinter.WireSpline((0, 0), (2.5, 2.5), (5, 0), false, startClearance: 1);

        // x(t) = 5t and y(t) = 5t(1 - t): the curve leaves the unit square on its right side at t = 0.2.
        Assert.Equal(1, cut[0].X, 9);
        Assert.Equal(0.8, cut[0].Y, 9);
        Assert.Equal((5d, 0d), cut[^1]);
        // The arc between (1, 0.8) and (5, 0) keeps the control vertex, so it rises above the saved curve.
        Assert.InRange(cut.Max(p => p.Y), 1.47, 1.4882);
        Assert.InRange(plain.Max(p => p.Y), 1.24, 1.2501);
    }

    [Fact]
    public void CircularWireIsCutOnTheSavedArcAtTheSymbolBoundary()
    {
        var cut = PlanPrinter.WireSpline((0, 0), (2.5, 2.5), (5, 0), true, 1, 1);

        // The saved arc is the circle of radius 5 / sqrt(2) around (2.5, -2.5).
        double radius = 5 / Math.Sqrt(2);
        foreach (var end in new[] { cut[0], cut[^1] })
        {
            Assert.Equal(1, Math.Max(Math.Abs(end.X - (end.X < 2.5 ? 0 : 5)), Math.Abs(end.Y)), 6);
            Assert.Equal(radius, Math.Sqrt((end.X - 2.5) * (end.X - 2.5) + (end.Y + 2.5) * (end.Y + 2.5)), 6);
        }
        Assert.Equal(cut[0].Y, cut[^1].Y, 9);
        Assert.Equal(5 - cut[^1].X, cut[0].X, 9);
    }

    [Fact]
    public void RedrawnArcTakesItsWeightFromTheNewChord()
    {
        var cut = PlanPrinter.WireSpline((0, 0), (2.5, 2.5), (5, 0), true, 1, 1);

        // The cut points are (1, 0.70156) and (4, 0.70156). The control vertex (2.5, 2.5) sees that chord at the angle whose
        // cosine, 0.64051, weights the arc; its apex is then 1.40373. The saved weight, cos 45 degrees, would give 1.44650.
        Assert.InRange(cut.Max(p => p.Y), 1.4035, 1.4040);
    }

    [Fact]
    public void WireWhoseSymbolsCoverMoreThanHalfOfItIsLeftWhole()
    {
        var plain = PlanPrinter.WireSpline((0, 0), (2.5, 2.5), (5, 0), false);

        // The saved parabola leaves a square of half size 3 only after its middle, so the two cuts would cross.
        Assert.Equal(plain, PlanPrinter.WireSpline((0, 0), (2.5, 2.5), (5, 0), false, 3, 3));
        Assert.Equal(plain, PlanPrinter.WireSpline((0, 0), (2.5, 2.5), (5, 0), false, 3, 0));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    [InlineData(0, 0)]
    public void DrawnWireStartsAtTheSymbolEdgeInPaperUnits(double startFeet, double endFeet)
    {
        string StartOf(double start, double end)
        {
            var data = new RevitFileInfo
            {
                Elements = [new Element
                {
                    Id = 1, SerializedOwnerDbViewId = 10, CategoryId = (int)BuiltInCategory.OST_Wire,
                    PlanWire = new PlanWire([(0, 0), (5, 5), (10, 0)], false, start, end),
                }],
            };
            var page = new PdfDocument().AddPage(new(100, 100));
            PlanPrinter.DrawWires(page, RvtDocument.FromInfo(data), 10, EmptyContent(), 100, 5, 5);
            return page.Content;
        }

        (double X, double Y) FirstPoint(string content, bool last)
        {
            var matches = System.Text.RegularExpressions.Regex.Matches(content, @"(-?\d+(?:\.\d+)?) (-?\d+(?:\.\d+)?) [ml]\b");
            var match = last ? matches[^1] : matches[0];
            return (double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture),
                double.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture));
        }

        string whole = StartOf(0, 0);
        string trimmed = StartOf(startFeet, endFeet);
        var wholeStart = FirstPoint(whole, false);
        var trimmedStart = FirstPoint(trimmed, false);
        var wholeEnd = FirstPoint(whole, true);
        var trimmedEnd = FirstPoint(trimmed, true);

        // One foot at 1:100 is 3.048 mm on paper. The saved parabola leaves that square on its side after a tenth of the
        // curve: 3.048 mm across and 3.048 * 0.9 mm along the vertical.
        const double pointsPerMillimetre = 72 / 25.4;
        if (startFeet > 0)
        {
            Assert.Equal(3.048 * pointsPerMillimetre, Math.Abs(trimmedStart.X - wholeStart.X), 2);
            Assert.Equal(3.048 * 0.9 * pointsPerMillimetre, Math.Abs(trimmedStart.Y - wholeStart.Y), 2);
        }
        else
            Assert.Equal(wholeStart, trimmedStart);
        if (endFeet > 0)
            Assert.Equal(3.048 * pointsPerMillimetre, Math.Abs(trimmedEnd.X - wholeEnd.X), 2);
        else
            Assert.Equal(wholeEnd, trimmedEnd);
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
