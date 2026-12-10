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
}
