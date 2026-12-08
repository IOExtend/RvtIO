using System.Globalization;
using System.Text.RegularExpressions;
using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Cable trays in an electrical plan.</summary>
public class PlanPrinterCableTrayTests
{
    private const int LevelId = 10, ViewId = 30, TrayId = 40;
    private const int Red = 255;

    [Theory]
    [InlineData(8, 2, false, 9.0, 4)]
    // Fine shows the rungs of a tray and Coarse its location line, so neither gets the outline.
    [InlineData(8, 3, false, 9.0, 0)]
    [InlineData(8, 1, false, 9.0, 0)]
    [InlineData(1, 2, false, 9.0, 0)]
    [InlineData(8, 2, true, 9.0, 0)]
    [InlineData(8, 2, false, 13.0, 0)]
    public void MediumElectricalPlanOutlinesTheCableTraysOfItsViewRange(int discipline, int detail, bool hidden,
        double height, int lines)
    {
        var tray = Part(BuiltInCategory.OST_CableTray, height, Face(0, 0, 10, 1, height));

        var content = Draw(discipline, detail, hidden, tray);

        Assert.Equal(lines, Lines(content));
    }

    [Fact]
    public void CableTrayFittingIsOutlinedByTheBodyItHasAtMediumDetail()
    {
        // At Fine the fitting is two rails; at Medium it is one body.
        var fitting = Part(BuiltInCategory.OST_CableTrayFitting, 9, Face(0, 0, 3, 0.1, 9), Face(0, 0.9, 3, 1, 9));
        fitting.MediumGeometry = new GeometryData { Faces = { Face(0, 0, 3, 1, 9) } };

        var content = Draw(8, 2, false, fitting);

        Assert.Equal(4, Lines(content));
    }

    [Theory]
    // Only the parts that make the Fine body must be resolved: a nested part with nothing at Medium marks that body.
    [InlineData(false, true, 4)]
    [InlineData(true, false, 0)]
    public void UnresolvedFittingIsLeftOut(bool fineUnresolved, bool mediumUnresolved, int lines)
    {
        var fitting = Part(BuiltInCategory.OST_CableTrayFitting, 9, Face(0, 0, 3, 1, 9));
        fitting.Geometry!.UnresolvedSymbol = fineUnresolved;
        fitting.MediumGeometry = new GeometryData { UnresolvedSymbol = mediumUnresolved, Faces = { Face(0, 0, 3, 1, 9) } };

        var content = Draw(8, 2, false, fitting);

        Assert.Equal(lines, Lines(content));
    }

    [Fact]
    public void CableTrayEndsWhereTheViewIsCropped()
    {
        var tray = Part(BuiltInCategory.OST_CableTray, 9, Face(0, 0, 10, 1, 9));

        var content = Draw(8, 2, false, tray, cropRight: 5);

        var ends = Regex.Matches(content, @"([\d.]+) ([\d.]+) m ([\d.]+) ([\d.]+) l S")
            .SelectMany(line => new[] { (X: Number(line, 1), Y: Number(line, 2)), (X: Number(line, 3), Y: Number(line, 4)) })
            .ToList();
        // At 1:100 from a paper origin of 20 mm: the tray starts there and the crop cuts it 5 feet on.
        Assert.Equal(20, ends.Min(end => end.X), 1);
        Assert.Equal(20 + 5 * 3.048, ends.Max(end => end.X), 1);
        Assert.Equal(20, ends.Min(end => end.Y), 1);
        Assert.Equal(20 + 3.048, ends.Max(end => end.Y), 1);

        static double Number(Match line, int group) =>
            double.Parse(line.Groups[group].Value, CultureInfo.InvariantCulture) * 25.4 / 72;
    }

    [Fact]
    public void CableTrayFittingKeepsTheBodyItHasAtMediumDetail()
    {
        var block = new GRepData { Faces = [Quad(0), Quad(1)] };
        block.Medium = new GRepData { Faces = [Quad(0)] };
        var state = new ParsingState();
        state.GrepBlocks[TrayId] = block;
        var body = ElementBuilder.BuildGeometryData(block);
        var info = new RevitFileInfo
        {
            Elements = { new Element { Id = TrayId, CategoryId = (int)BuiltInCategory.OST_CableTrayFitting, Geometry = body } },
        };

        ElementBuilder.ApplyCoarseDoorWindowSurfaces(info, state);

        var fitting = Assert.Single(info.Elements);
        Assert.Single(fitting.MediumGeometry!.Faces);
        Assert.Same(body, fitting.Geometry);
        Assert.Null(fitting.CoarseSurfaceArea);

        static GRepFace Quad(double z) => new()
        {
            Vertices = [[0, 0, z], [1, 0, z], [1, 1, z], [0, 1, z]],
            Origin = [0, 0, z], XVector = [0, 0, 1],
        };
    }

    private static int Lines(string content) => content.Split("1 0 0 RG").Length - 1;

    private static string Draw(int discipline, int detail, bool hidden, Element part, double? cropRight = null)
    {
        var view = new Element { Id = ViewId, NativeRootClassName = "DBViewPlan" };
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, discipline);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        var level = new Element { Id = LevelId, Name = "Level", CategoryId = (int)BuiltInCategory.OST_Levels };
        Add(level, BuiltInParameter.LEVEL_ELEV, StorageType.Double, 0d);
        int category = part.CategoryId!.Value;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { level, view, part },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [ViewId] = ([4, 12, 0], [LevelId, LevelId, LevelId]) },
            ViewHiddenCategories = hidden ? new Dictionary<int, HashSet<int>> { [ViewId] = [category] } : null,
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
                { [70] = (category, -1, 1, 1, Red, -1) },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.1 / 304.8] }, []),
        });
        var plan = new PlanPrinter.PlanContent([], [], [], new(), [], [], [], [], [], [], [], 0, 0, 10000, 10000);
        var page = new PdfDocument().AddPage(PdfPageSize.A3);

        PlanPrinter.DrawElectricalPlanTrays(page, document, view,
            new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, 1], -20, -20, cropRight ?? 20, 20, cropRight != null),
            LevelId, 100, 20, 20, plan);

        return page.Content;
    }

    private static Element Part(BuiltInCategory category, double height, params GeoFace[] faces) => new()
    {
        Id = TrayId, CategoryId = (int)category, NativeRootClassName = "CableTray",
        BoundingBox = [0, 0, height - 0.25, 10, 1, height],
        Geometry = new GeometryData { Faces = [.. faces] },
    };

    private static GeoFace Face(double x0, double y0, double x1, double y1, double z) => new()
    {
        PlaneSurface = true, Normal = [0, 0, 1],
        OuterVertices = [[x0, y0, z], [x1, y0, z], [x1, y1, z], [x0, y1, z]],
    };

    private static void Add(Element element, BuiltInParameter id, StorageType storage, object value) =>
        element.Parameters.Add(BipHelpers.MakeBipParam((int)id, id.ToString(), storage, value));
}
