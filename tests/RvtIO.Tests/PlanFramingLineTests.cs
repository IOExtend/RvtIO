using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The lines inside the outline of a beam on a Fine plan.</summary>
public class PlanFramingLineTests
{
    private const int Level = 10, View = 30, Material = 80, Fill = 90, WebStyle = 70, WebSubcategory = 802;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWireframePlanShowsTheUprightFacesUnderTheTop(bool wireframe)
    {
        var document = Document(Beam(), wireframe);

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, Level, View));

        var under = Assert.Single(content.FramingProfiles!).Under;
        if (!wireframe)
        {
            Assert.Null(under);
            return;
        }

        // The web, not the flange tip that stands on the outline.
        var (from, to) = Assert.Single(under!);
        Assert.Equal((8 * 304.8, 0.4 * 304.8), (from.X, from.Y));
        Assert.Equal((0, 0.4 * 304.8), (to.X, to.Y));
        var turned = Assert.Single(Assert.Single(PlanPrinter.InViewBasis(content, [0, 1, 0], [-1, 0, 0]).FramingProfiles!).Under!);
        Assert.Equal((from.Y, -from.X), turned.From);
        var page = new PdfDocument().AddPage(PdfPageSize.A3);
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document,
            clipRect: (-1000, -1000, 10000, 10000), planViewId: View);
        var plain = new PdfDocument().AddPage(PdfPageSize.A3);
        PlanPrinter.DrawContent(plain, content with
            {
                FramingProfiles = content.FramingProfiles!.Select(profile => profile with { Under = null }).ToList(),
            }, 100, 20, 20, document: document, clipRect: (-1000, -1000, 10000, 10000), planViewId: View);
        Assert.True(page.Content.Length > plain.Content.Length);
    }

    [Theory]
    [InlineData(true, null, true)]
    [InlineData(false, null, true)]
    [InlineData(false, WebSubcategory, false)]
    public void TheFamilyLinesSeenFromAboveShowUnlessTheirSubcategoryIsHidden(bool wireframe, int? hidden, bool expected)
    {
        var beam = Beam();
        beam.Geometry!.ViewFacingLines =
        [
            new([0, 0.4, 2], [8, 0.4, 2], [0, 0, -1], WebStyle, (0, 1)), // seen from above, unless Coarse
            new([0, 0.5, 2], [8, 0.5, 2], [0, 0, -1], WebStyle, (3, 1)), // of the Coarse level only
            new([0, 0.6, 1], [8, 0.6, 1], [0, 0, 1], WebStyle), // seen from below
            new([0, 0.7, 2], [8, 0.7, 2], [0, 1, 0], WebStyle), // seen from the side
        ];

        var content = Assert.IsType<PlanPrinter.PlanContent>(
            PlanPrinter.CollectLevel(Document(beam, wireframe, hidden), Level, View));

        if (!expected)
        {
            Assert.Null(content.FixtureLines);
            return;
        }

        Assert.Equal((0, 0.4 * 304.8, 8 * 304.8, 0.4 * 304.8, WebStyle), Assert.Single(content.FixtureLines!));
    }

    private static void Add(Element element, BuiltInParameter id, StorageType storage, object value) =>
        element.Parameters.Add(BipHelpers.MakeBipParam((int)id, id.ToString(), storage, value));

    // A channel with its top flange: the top face, the web's inner face and one flange tip.
    private static Element Beam() => new()
    {
        Id = 40, NativeRootClassName = "FamilyInstance", CategoryId = (int)BuiltInCategory.OST_StructuralFraming,
        BoundingBox = [0, 0, 1, 8, 1, 2],
        Geometry = new GeometryData
        {
            Faces =
            [
                new()
                {
                    PlaneSurface = true, Normal = [0, 0, 1], GeometryStyle = -1, NestedRenderStyleId = Material,
                    OuterVertices = [[0, 0, 2], [8, 0, 2], [8, 1, 2], [0, 1, 2]],
                },
                new()
                {
                    PlaneSurface = true, Normal = [0, 1, 0],
                    OuterVertices = [[8, 0.4, 1], [0, 0.4, 1], [0, 0.4, 1.9], [8, 0.4, 1.9]],
                },
                new()
                {
                    PlaneSurface = true, Normal = [0, 1, 0],
                    OuterVertices = [[8, 1, 1.9], [0, 1, 1.9], [0, 1, 2], [8, 1, 2]],
                },
            ],
        },
    };

    private static RvtDocument Document(Element beam, bool wireframe, int? hiddenCategory = null)
    {
        var plan = new Element { Id = View, NativeRootClassName = "DBViewPlan" };
        Add(plan, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        var level = new Element { Id = Level, Name = "Upper", CategoryId = (int)BuiltInCategory.OST_Levels };
        Add(level, BuiltInParameter.LEVEL_ELEV, StorageType.Double, 0d);
        return RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [level, plan, beam],
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [View] = ([4, 8, 0], [Level, Level, Level]) },
            WireframePlans = wireframe ? new Dictionary<int, bool> { [View] = true } : null,
            OpaquePlanViews = wireframe ? null : new HashSet<int> { View },
            OpaqueViewsWithSurfacePatterns = wireframe ? null : new HashSet<int> { View },
            ViewHiddenCategories = hiddenCategory is { } hidden
                ? new Dictionary<int, HashSet<int>> { [View] = [hidden] } : null,
            MaterialPatterns = new Dictionary<int, (int, int, int?)> { [Material] = (-1, Fill, 0x404080) },
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
                { [Fill] = ("Saved", []) },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [WebStyle] = (WebSubcategory, -1, 1, 1, 0, 20),
                [72] = ((int)BuiltInCategory.OST_StructuralFraming, -1, 1, 1, 0, -3000010),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.1 / 304.8, 0.25 / 304.8] }, []),
        });
    }
}
