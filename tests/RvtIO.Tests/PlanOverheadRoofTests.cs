using System.Text.RegularExpressions;
using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A floor plan draws the footprint of a roof that stands above its view range in the overhead line style when the roof's
/// sketch has a slope arrow and none of its lines defines the slope.</summary>
public class PlanOverheadRoofTests
{
    private const int LevelId = 10, ViewId = 30, TypeId = 40, RoofId = 50, SketchId = 51;

    private static readonly string SketchKey = TfClassNames.Key("ProfileRoof", "m_sketchId");
    private static readonly string DataKey = TfClassNames.Key("CurveElem", "m_data");
    private static readonly string DefiningKey = TfClassNames.Key("SlopeOffsetCurveData", "m_definingCurve");
    private static readonly string HeightKey = TfClassNames.Key("SlopeOffsetCurveData", "m_definesHeight");
    private static readonly int BoundaryData = TfClassNames.IdOf("ProfileRoofCurveData");
    private static readonly int ArrowData = TfClassNames.IdOf("SlopeCurveData");

    private static Element Line(int id, int data, double[] start, double[] end, params (string Key, int Value)[] flags)
    {
        var fields = new Dictionary<string, int> { [DataKey] = data };
        foreach (var (key, value) in flags) fields[key] = value;
        return new Element
        {
            Id = id, NativeRootClassName = "CurveElem",
            Location = new LocationCurve { CurveType = "Line", StartPoint = start, EndPoint = end },
            NativeListFields = new(fields),
        };
    }

    /// <summary>A roof of 10 by 10 feet whose west side is an arc through (-5, 5): three lines, an arc and a slope arrow.</summary>
    private static RvtDocument Build(string variant)
    {
        var clear = new (string, int)[] { (DefiningKey, 0), (HeightKey, 0) };
        var level = new Element { Id = LevelId, CategoryId = (int)BuiltInCategory.OST_Levels };
        level.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_ELEV, "Elevation", StorageType.Double, 0.0));
        var view = new Element { Id = ViewId };
        view.NativeListFields = new(new Dictionary<string, int> { [TfClassNames.Key("DBViewPlan", "m_planViewType")] = variant == "ceilingPlan" ? 2 : 1 });
        var type = new Element { Id = TypeId, NativeRootClassName = variant == "curtain" ? "CurtainRoofAttributes" : "RoofAttributes" };
        var roof = new Element
        {
            Id = RoofId, CategoryId = (int)BuiltInCategory.OST_Roofs, NativeRootClassName = "ProfileRoof", TypeId = TypeId,
            BoundingBox = [-5, 0, variant == "inRange" ? 11.9 : 20, 10, 10, 21],
            NativeListFields = new(new Dictionary<string, int> { [SketchKey] = SketchId }),
        };
        var south = Line(60, BoundaryData, [0, 0, 20], [10, 0, 20], variant switch
        {
            "defining" => [(DefiningKey, 1), (HeightKey, 1)],
            "definingFlagOnly" => [(DefiningKey, 1), (HeightKey, 0)],
            "heightFlagOnly" => [(DefiningKey, 0), (HeightKey, 1)],
            "missingFlag" => [(DefiningKey, 0)],
            _ => clear,
        });
        var east = Line(61, BoundaryData, [10, 0, 20], [10, 10, 20], clear);
        var north = Line(62, BoundaryData, [10, 10, 20], [0, 10, 20], clear);
        // The arc runs from (0, 10) through (-5, 5) to (0, 0): counterclockwise from 90 to 270 degrees about (0, 5).
        var arc = new Element
        {
            Id = 63, NativeRootClassName = "CurveElem",
            NativeModelArc = new LocationCurve
            {
                CurveType = "Arc", StartPoint = [0, 10, 20], EndPoint = [0, 0, 20], ArcCenter = [0, 5, 20], ArcRadius = 5,
                ArcXDirection = [1, 0, 0], ArcYDirection = [0, 1, 0], ArcStartParameter = Math.PI / 2, ArcEndParameter = 3 * Math.PI / 2,
            },
            NativeListFields = new(new Dictionary<string, int> { [DataKey] = BoundaryData, [DefiningKey] = 0, [HeightKey] = 0 }),
        };
        var arrow = Line(64, ArrowData, [2, 5, 20], [8, 5, 20]);
        // A sketch scan can give a line an arc without its axes beside the whole model arc.
        if (variant == "sketchArc")
            arc.Location = new LocationCurve { CurveType = "Arc", StartPoint = [0, 10, 20], EndPoint = [0, 0, 20], ArcCenter = [0, 5, 20], ArcRadius = 5 };
        // The straight side that closes the arc alone, and the arc turned into a whole circle.
        var chord = Line(65, BoundaryData, [0, 0, 20], [0, 10, 20], clear);
        if (variant == "disc")
        {
            arc.NativeModelArc!.ArcEndParameter = arc.NativeModelArc.ArcStartParameter + 2 * Math.PI;
            arc.NativeModelArc.EndPoint = [0, 10, 20];
        }
        // A line of the sketch whose data is not read, or is of another kind, beside loops that close without it.
        var stray = Line(66, variant == "otherData" ? TfClassNames.IdOf("CurveElem") : ArrowData, [2, 2, 20], [8, 2, 20]);
        if (variant == "unreadLine") stray.NativeListFields = new(new Dictionary<string, int>());
        var lineIds = variant switch
        {
            "noArrow" => new[] { 60, 61, 62, 63 },
            "open" => [60, 62, 63, 64],
            "halfDisc" => [63, 64, 65],
            "disc" => [63, 64],
            "unreadLine" or "otherData" => [60, 61, 62, 63, 64, 66],
            _ => [60, 61, 62, 63, 64],
        };
        var sketch = new Element { Id = SketchId, References = [.. lineIds, 99] };
        // A wall south of the roof: a level with nothing of its own to draw has no plan.
        var wall = new Element
        {
            Id = 70, CategoryId = (int)BuiltInCategory.OST_Walls,
            Location = new LocationCurve { CurveType = "Line", StartPoint = [0, -4, 0], EndPoint = [10, -4, 0] },
        };
        wall.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_PARAM, "Base Constraint", StorageType.ElementId, LevelId));
        wall.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.WALL_ATTR_WIDTH_PARAM, "Width", StorageType.Double, 0.5));
        var elements = new List<Element> { level, view, type, roof, sketch, south, east, north, arc, chord, stray };
        if (variant != "noWall") elements.Add(wall);
        if (variant != "noArrow") elements.Add(arrow);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = elements,
            // Cut plane, top and bottom of the view range.
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [ViewId] = ([4, 12, 0], [LevelId, LevelId, LevelId]) },
            ViewHiddenCategories = variant == "categoryHidden"
                ? new Dictionary<int, HashSet<int>> { [ViewId] = [(int)BuiltInCategory.OST_Roofs] } : null,
            ViewHiddenElements = variant == "elementHidden" ? new Dictionary<int, HashSet<int>> { [ViewId] = [RoofId] } : null,
            // The overhead line style: pen 1, black, a dash of 0.01 feet and a gap of 0.005 feet.
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
                { [70] = ((int)BuiltInCategory.OST_OverheadLines, -1, 1, 1, 0, 900) },
            LinePatterns = new Dictionary<int, (string, List<(double, int)>)> { [900] = ("Overhead", [(0.01, 0), (0.005, 1)]) },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.1 / 304.8] }, []),
        });
        return document;
    }

    [Fact]
    public void CollectsTheLinesAndTheArcOfTheRoofAboveTheViewRange()
    {
        var document = Build("clear");

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, LevelId, ViewId));

        var outline = Assert.Single(content.OverheadRoofOutlines!);
        Assert.Equal(
        [
            (0d, 0d, 3048d, 0d), (3048d, 0d, 3048d, 3048d), (3048d, 3048d, 0d, 3048d),
        ], outline.Lines.Select(line => (Math.Round(line.X1, 6), Math.Round(line.Y1, 6), Math.Round(line.X2, 6), Math.Round(line.Y2, 6))));
        var arc = Assert.Single(outline.Arcs);
        Assert.Equal((0d, 1524d, 1524d, 90d, 270d),
            (Math.Round(arc.X, 6), Math.Round(arc.Y, 6), Math.Round(arc.Radius, 6), Math.Round(arc.From, 6), Math.Round(arc.To, 6)));
    }

    [Theory]
    // A roof of one straight side and one arc, and a round one of a single arc: both close.
    [InlineData("halfDisc", 1, 180)]
    [InlineData("disc", 0, 360)]
    // The arc is read from the whole model arc, not from the one without axes that a sketch scan gives.
    [InlineData("sketchArc", 3, 180)]
    public void CollectsTheRoofOfAnyClosedSketch(string variant, int lines, double sweep)
    {
        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(Build(variant), LevelId, ViewId));

        var outline = Assert.Single(content.OverheadRoofOutlines!);
        Assert.Equal(lines, outline.Lines.Count);
        var arc = Assert.Single(outline.Arcs);
        Assert.Equal(sweep, arc.To - arc.From, 6);
    }

    [Fact]
    public void CollectsTheRoofOfAPlanThatHoldsNothingElse()
    {
        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(Build("noWall"), LevelId, ViewId));

        Assert.Single(content.OverheadRoofOutlines!);
        Assert.Equal(-5 * 304.8 - 1000, content.MinX, 3);
        Assert.Equal(10 * 304.8 + 1000, content.MaxX, 3);
    }

    [Fact]
    public void ExtendsThePlanToTheOutline()
    {
        var with = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(Build("clear"), LevelId, ViewId));
        var without = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(Build("noArrow"), LevelId, ViewId));

        // The arc reaches 5 feet west of the wall's end, and the plan keeps a margin of a metre around what it holds.
        Assert.Equal(-5 * 304.8 - 1000, with.MinX, 3);
        Assert.True(without.MinX > -2000);
        Assert.Equal(without.MaxX, with.MaxX, 3);
    }

    [Theory]
    // A line that defines the slope, by either flag, takes the roof out of the rule.
    [InlineData("defining")]
    [InlineData("definingFlagOnly")]
    [InlineData("heightFlagOnly")]
    // A flag that was not read is not a flag that is clear, and a line whose data is not read, or is of another kind,
    // could define the slope. A sketch with a side that is not there does not close.
    [InlineData("missingFlag")]
    [InlineData("unreadLine")]
    [InlineData("otherData")]
    [InlineData("open")]
    // Without a slope arrow, the sloped glazing type, a roof that reaches into the view range, a ceiling plan, a hidden
    // category or a hidden roof, the plan keeps to what it drew before.
    [InlineData("noArrow")]
    [InlineData("curtain")]
    [InlineData("inRange")]
    [InlineData("ceilingPlan")]
    [InlineData("categoryHidden")]
    [InlineData("elementHidden")]
    public void LeavesOutTheRoofThatDoesNotQualify(string variant)
    {
        var document = Build(variant);

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, LevelId, ViewId));

        Assert.Null(content.OverheadRoofOutlines);
    }

    [Fact]
    public void DrawsTheOutlineWithTheOverheadPenAndPattern()
    {
        string with = Draw("clear"), without = Draw("noArrow");

        // Three lines and the arc, each with the pattern fitted to its own length, and nothing else changes.
        Assert.Equal(3, Count(with, @"-?[\d.]+ -?[\d.]+ m -?[\d.]+ -?[\d.]+ l S") - Count(without, @"-?[\d.]+ -?[\d.]+ m -?[\d.]+ -?[\d.]+ l S"));
        Assert.Equal(4, Count(with, @"\[[\d. ]+\] 0 d") - Count(without, @"\[[\d. ]+\] 0 d"));
        Assert.Equal(1, Count(with, @" c S\n") - Count(without, @" c S\n"));
        // The pen of the overhead style: 0.1 mm at a scale of 100, set right after each pattern.
        Assert.Equal(4, Count(with, @"\] 0 d\n0\.2835 w\n"));

        static int Count(string content, string pattern) => Regex.Matches(content, pattern).Count;

        static string Draw(string variant)
        {
            var document = Build(variant);
            var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, LevelId, ViewId));
            var page = new PdfDocument().AddPage(PdfPageSize.A3);
            PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: ViewId, drawFallbackDimensions: false);
            return page.Content;
        }
    }

    [Fact]
    public void TurnsTheOutlineWithTheViewBasis()
    {
        var document = Build("clear");
        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, LevelId, ViewId));

        // The view looks along its own axes: x is the model's y and y is the model's -x.
        var turned = PlanPrinter.InViewBasis(content, [0, 1, 0], [-1, 0, 0]);

        var outline = Assert.Single(turned.OverheadRoofOutlines!);
        var first = outline.Lines[0];
        Assert.Equal((0d, 0d, 0d, -3048d), (Math.Round(first.X1, 6), Math.Round(first.Y1, 6), Math.Round(first.X2, 6), Math.Round(first.Y2, 6)));
        var arc = Assert.Single(outline.Arcs);
        Assert.Equal((1524d, 0d, 1524d, 0d, 180d),
            (Math.Round(arc.X, 6), Math.Round(arc.Y, 6), Math.Round(arc.Radius, 6), Math.Round(arc.From, 6), Math.Round(arc.To, 6)));
    }

    [Fact]
    public void ReadsTheSketchAndTheSlopeFlagsOfARoof()
    {
        // The fields the rule reads are kept by a production parse, under the numbering of the 2022 table.
        Assert.Equal("3054:m_sketchId", SketchKey);
        Assert.Equal("1918:m_definingCurve", DefiningKey);
        Assert.Equal("1918:m_definesHeight", HeightKey);
        Assert.Contains(SketchKey, TfBlockDeserializer.ListFactFieldKeys);
        Assert.Contains(DefiningKey, TfBlockDeserializer.ListFactFieldKeys);
        Assert.Contains(HeightKey, TfBlockDeserializer.ListFactFieldKeys);
        Assert.Contains(DataKey, TfBlockDeserializer.ListFactFieldKeys);
    }
}
