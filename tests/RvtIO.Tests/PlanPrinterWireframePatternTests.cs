using System.Globalization;
using System.Text.RegularExpressions;
using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Floor surface patterns in a wireframe plan.</summary>
public class PlanPrinterWireframePatternTests
{
    private const int LevelId = 10, ViewId = 30, MaterialId = 50, PatternId = 60;

    [Theory]
    // The floor under the other one keeps its pattern: wireframe hides nothing.
    [InlineData(true, true, true)]
    // A wireframe view that does not show surface patterns draws none, and no other view style is known here.
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    public void WireframePlanThatShowsSurfacePatternsDrawsThemUnderWhatCoversThem(bool wireframe, bool showPatterns,
        bool drawn)
    {
        var view = new Element
        {
            Id = ViewId, NativeRootClassName = "DBViewPlan",
            ViewCrop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, 1], -20, -20, 20, 20, false),
        };
        var level = new Element { Id = LevelId, Name = "Level", CategoryId = (int)BuiltInCategory.OST_Levels };
        level.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_ELEV, "Elevation", StorageType.Double, 0d));
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { level, view, Floor(70, 0), Floor(71, 1) },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [ViewId] = ([4, 12, -1], [LevelId, LevelId, LevelId]) },
            WireframePlans = wireframe ? new Dictionary<int, bool> { [ViewId] = showPatterns } : null,
            MaterialPatterns = new Dictionary<int, (int, int, int?)> { [MaterialId] = (-1, PatternId, null) },
            // A line every 3 mm of paper across a floor that is 30.48 mm deep at 1:100.
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
                { [PatternId] = ("Surface", [new(0, 0, 0, 0, 3 / 304.8, [], Target: 0, Orientation: 0)]) },
        });
        var plan = new PlanPrinter.PlanContent([], [], [], new(), [], [], [], [], [], [], [], 0, 0, 3048, 3048);
        var page = new PdfDocument().AddPage(PdfPageSize.A3);

        PlanPrinter.DrawContent(page, plan, 100, 20, 20, document: document, planViewId: ViewId, planLevelId: LevelId,
            drawFallbackDimensions: false);

        var heights = Regex.Matches(page.Content, @"[\d.]+ ([\d.]+) m [\d.]+ \1 l S")
            .Select(line => double.Parse(line.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
        // Both floors cover the same square, so each line of the pattern is drawn twice.
        Assert.Equal(drawn, heights.Count >= 18 && heights.GroupBy(height => height).All(group => group.Count() == 2));
        Assert.Equal(drawn, heights.Count > 0);
        // One clip for each floor's own outline and none for the floor over the lower one.
        Assert.Equal(drawn ? 2 : 0, page.Content.Split("W* n").Length - 1);
    }

    private static Element Floor(int id, double height) => new()
    {
        Id = id, CategoryId = (int)BuiltInCategory.OST_Floors,
        Geometry = new GeometryData
        {
            Faces =
            {
                new GeoFace
                {
                    PlaneSurface = true, Normal = [0, 0, 1], RenderStyleId = MaterialId,
                    OuterVertices = [[0, 0, height], [10, 0, height], [10, 10, height], [0, 10, height]],
                },
            },
        },
    };
}
