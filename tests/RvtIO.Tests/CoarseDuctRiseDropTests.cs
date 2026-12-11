using System.Globalization;
using System.Text.RegularExpressions;
using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

public class CoarseDuctRiseDropTests
{
    [Theory]
    // Wholly under or over the cut plane: the drop symbol, dashed in the line pattern of its style.
    [InlineData(9, 10, null, true, true)]
    [InlineData(1, 3, null, true, true)]
    // Through the cut plane: the rise and drop symbol, solid.
    [InlineData(2, 6, null, true, false)]
    // A symbol whose subcategory the view hides is left out; the duct still has no line of its own.
    [InlineData(9, 10, BuiltInCategory.OST_DuctCurvesDrop, false, false)]
    // Above the view range the duct is not in the plan.
    [InlineData(13, 14, null, false, false)]
    public void CoarseMechanicalPlanDrawsTheSymbolOfADuctSeenEndOn(double low, double high, BuiltInCategory? hidden,
        bool drawn, bool dashed)
    {
        const int levelId = 11, viewId = 30, systemTypeId = 700;
        var level = new Element { Id = levelId, CategoryId = (int)BuiltInCategory.OST_Levels };
        level.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_ELEV, "Elevation", StorageType.Double, 0.0));
        var view = new Element { Id = viewId };
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DISCIPLINE, "Discipline",
            StorageType.Integer, 4));
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DETAIL_LEVEL, "Detail Level",
            StorageType.Integer, 1));
        // The system type names the slash.
        var systemType = new Element { Id = systemTypeId };
        systemType.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.RBS_SYSTEM_RISEDROP_PARAM, "Rise / Drop",
            StorageType.Integer, 4));
        // An upright duct, 2 ft by 1 ft, whose single line has no length in plan.
        List<double[]> top = [[0, 0, high], [2, 0, high], [2, 1, high], [0, 1, high]];
        var duct = new Element
        {
            Id = 601, CategoryId = (int)BuiltInCategory.OST_DuctCurves,
            MechanicalPlanStrokes = [new([1, 0.5, low], [1, 0.5, high], -1)],
            BoundingBox = [0, 0, low, 2, 1, high],
            SerializedCurveSystemTypeId = systemTypeId,
            Geometry = new GeometryData
            {
                Faces = [new GeoFace(top[0], [0, 0, 1]) { PlaneSurface = true, OuterVertices = top }],
            },
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [level, view, systemType, duct],
            // Cut plane, top and bottom of the view range.
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 12, 0], [levelId, levelId, levelId]) },
            ViewHiddenCategories = hidden is { } category
                ? new Dictionary<int, HashSet<int>> { [viewId] = [(int)category] } : null,
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [70] = ((int)BuiltInCategory.OST_DuctCurvesDrop, -1, 1, 1, 0, 900),
                [71] = ((int)BuiltInCategory.OST_DuctCurvesRiseDrop, -1, 1, 1, 0, -3000010),
            },
            LinePatterns = new Dictionary<int, (string, List<(double, int)>)> { [900] = ("Hidden", [(0.01, 0), (0.005, 1)]) },
        });
        var crop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], -10, -10, 10, 10, true);
        var content = new PlanPrinter.PlanContent([], [], [], new(), [], [], [], [], [], [], [], -3048, -3048, 3048, 3048);
        var page = new PdfDocument().AddPage(PdfPageSize.A3);

        PlanPrinter.DrawMechanicalPlan(page, document, view, crop, levelId, 50, 0, 0, content);

        var lines = Regex.Matches(page.Content, @"(-?[\d.]+) (-?[\d.]+) m (-?[\d.]+) (-?[\d.]+) l S")
            .Select(match => (Dx: Number(match, 3) - Number(match, 1), Dy: Number(match, 4) - Number(match, 2)))
            .ToArray();
        if (!drawn)
        {
            Assert.Empty(lines);
            return;
        }
        // The outline of the top and the slash, which climbs from the lower left corner to the upper right one.
        Assert.Equal(5, lines.Length);
        var diagonal = Assert.Single(lines, line => Math.Abs(line.Dx) > 1e-3 && Math.Abs(line.Dy) > 1e-3);
        Assert.True(diagonal.Dx * diagonal.Dy > 0);
        Assert.Equal(2 * 304.8 / 50 * 72 / 25.4, lines.Max(line => Math.Abs(line.Dx)), 2);
        Assert.Equal(dashed, Regex.IsMatch(page.Content, @"\[[\d. ]+\] 0 d"));

        static double Number(Match match, int group) => double.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
    }

    [Theory]
    // Hidden lines by discipline: the part of the lower duct under the top is a hidden line.
    [InlineData(true, 1, -1, true, true)]
    // No hidden lines: that part is left out.
    [InlineData(true, 0, -1, true, false)]
    // A material on the duct category leaves the top unfilled; it still hides the lower duct.
    [InlineData(true, 1, 77, false, true)]
    // A plan with another style keeps every line whole and the top unfilled.
    [InlineData(false, 1, -1, false, false)]
    public void AmbientShadedCoarsePlanFillsTheTopOfADuctSeenEndOnAndHidesTheLinesBeneathIt(bool shaded,
        int showHiddenLines, int ductMaterial, bool filled, bool hiddenDrawn)
    {
        const int levelId = 11, viewId = 30, hiddenLineCategory = 500;
        var level = new Element { Id = levelId, CategoryId = (int)BuiltInCategory.OST_Levels };
        level.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_ELEV, "Elevation", StorageType.Double, 0.0));
        var view = new Element { Id = viewId };
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DISCIPLINE, "Discipline",
            StorageType.Integer, 4));
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DETAIL_LEVEL, "Detail Level",
            StorageType.Integer, 1));
        // An upright duct 2 ft by 1 ft from 9 to 10 ft, a duct under it at 8 ft, one over it at 11 ft and one that climbs
        // from 9 to 11 ft, passing the height of the top 1 ft across it.
        List<double[]> top = [[0, 0, 10], [2, 0, 10], [2, 1, 10], [0, 1, 10]];
        var riser = new Element
        {
            Id = 601, CategoryId = (int)BuiltInCategory.OST_DuctCurves,
            MechanicalPlanStrokes = [new([1, 0.5, 9], [1, 0.5, 10], -1)],
            BoundingBox = [0, 0, 9, 2, 1, 10],
            Geometry = new GeometryData
            {
                Faces = [new GeoFace(top[0], [0, 0, 1]) { PlaneSurface = true, OuterVertices = top }],
            },
        };
        var under = new Element
        {
            Id = 602, CategoryId = (int)BuiltInCategory.OST_DuctCurves,
            MechanicalPlanStrokes = [new([-2, 0.5, 8], [4, 0.5, 8], -1)],
            BoundingBox = [-2, 0.4, 7.9, 4, 0.6, 8.1],
        };
        var over = new Element
        {
            Id = 603, CategoryId = (int)BuiltInCategory.OST_DuctCurves,
            MechanicalPlanStrokes = [new([1.5, -2, 11], [1.5, 3, 11], -1)],
            BoundingBox = [1.4, -2, 10.9, 1.6, 3, 11.1],
        };
        var sloped = new Element
        {
            Id = 604, CategoryId = (int)BuiltInCategory.OST_DuctCurves,
            MechanicalPlanStrokes = [new([-2, 0.25, 9], [4, 0.25, 11], -1)],
            BoundingBox = [-2, 0.15, 8.9, 4, 0.35, 11.1],
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [level, view, riser, under, over, sloped],
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 12, 0], [levelId, levelId, levelId]) },
            AmbientShadedPlans = shaded ? new Dictionary<int, int> { [viewId] = showHiddenLines } : null,
            MepHiddenLines = new(true, hiddenLineCategory, 0.005, 0.005, 0.005),
            GraphicsStyles = new Dictionary<int, (int, int)> { [72] = (ductMaterial, (int)BuiltInCategory.OST_DuctCurves) },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [70] = ((int)BuiltInCategory.OST_DuctCurvesDrop, -1, 1, 1, 0, 900),
                [72] = ((int)BuiltInCategory.OST_DuctCurves, -1, 1, 1, 0, -3000010),
                [80] = (hiddenLineCategory, -1, 1, 1, 0, 901),
            },
            LinePatterns = new Dictionary<int, (string, List<(double, int)>)>
            {
                [900] = ("Drop", [(0.01, 0), (0.005, 1)]),
                [901] = ("Hidden", [(0.004, 0), (0.002, 1)]),
            },
        });
        var crop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], -10, -10, 10, 10, true);
        var content = new PlanPrinter.PlanContent([], [], [], new(), [], [], [], [], [], [], [], -3048, -3048, 3048, 3048);
        var page = new PdfDocument().AddPage(PdfPageSize.A3);

        PlanPrinter.DrawMechanicalPlan(page, document, view, crop, levelId, 50, 0, 0, content);

        // Each line with the dash pattern in force where it is stroked and where it is in the content.
        var lines = new List<(double X0, double Y0, double X1, double Y1, string Dashes, int At)>();
        string dashes = "";
        foreach (Match match in Regex.Matches(page.Content,
                     @"\[([\d. ]*)\] -?[\d.]+ d|(-?[\d.]+) (-?[\d.]+) m (-?[\d.]+) (-?[\d.]+) l S"))
        {
            if (match.Groups[1].Success) dashes = match.Groups[1].Value;
            else lines.Add((Number(match, 2), Number(match, 3), Number(match, 4), Number(match, 5), dashes, match.Index));
        }
        string fill = $"{ElevationPrinter.UnpaintedAmbientGrey.ToString(CultureInfo.InvariantCulture)} g";
        Assert.Equal(filled, page.Content.Contains(fill));
        Assert.True(LinePatterns.TryGetPatternDashes(document, 901, out var hiddenPattern));
        // Solid up to the top and after it; the hidden part dashed in the pattern of the hidden-line style.
        Expect(0.5, [(-2, 0, false), (0, 2, true), (2, 4, false)]);
        // The climbing duct is hidden only where it is below the top.
        Expect(0.25, [(-2, 0, false), (0, 1, true), (1, 4, false)]);
        // The duct over the top stays one solid line.
        var overLine = Assert.Single(lines, line => Near(line.X0, Paper(1.5)) && Near(line.X1, Paper(1.5)));
        Assert.Equal("", overLine.Dashes);
        Assert.True(Near(Math.Abs(overLine.Y1 - overLine.Y0), Paper(3) - Paper(-2)));

        // The lines along a duct at y feet: solid pieces and, where hidden lines are drawn, the hidden ones, which come
        // after the fill of the top that hides them.
        void Expect(double y, (double From, double To, bool Hidden)[] pieces)
        {
            var expected = shaded
                ? pieces.Where(piece => hiddenDrawn || !piece.Hidden).ToArray()
                : [(pieces[0].From, pieces[^1].To, false)];
            var actual = lines.Where(line => Near(line.Y0, Paper(y)) && Near(line.Y1, Paper(y)))
                .Select(line => (From: Math.Min(line.X0, line.X1), To: Math.Max(line.X0, line.X1), line.Dashes, line.At))
                .OrderBy(line => line.From).ToArray();
            Assert.Equal(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.True(Near(actual[i].From, Paper(expected[i].From)) && Near(actual[i].To, Paper(expected[i].To)));
                Assert.True(expected[i].Hidden == (actual[i].Dashes != ""),
                    $"piece {i} along {y} ft is stroked with dashes [{actual[i].Dashes}]: "
                    + string.Join("; ", actual.Select(line => $"{line.From}..{line.To} [{line.Dashes}]")));
                if (!expected[i].Hidden) continue;
                // Between the two end dashes fitted to the length, the pattern of the hidden-line style.
                var values = actual[i].Dashes.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(value => double.Parse(value, CultureInfo.InvariantCulture)).ToArray();
                Assert.True(values.Length >= 4);
                for (int k = 1; k < values.Length - 2; k++)
                    Assert.True(Math.Abs(values[k] - hiddenPattern[k % hiddenPattern.Length]) < 1e-3);
                if (filled) Assert.True(actual[i].At > page.Content.IndexOf(fill, StringComparison.Ordinal));
            }
        }
        // A length in feet as points on the page, the plan's minimum being 3048 mm left and down of the origin.
        static double Paper(double feet) => (feet * 304.8 + 3048) / 50 * 72 / 25.4;
        static bool Near(double a, double b) => Math.Abs(a - b) < 1e-3;
        static double Number(Match match, int group) => double.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
    }
}
