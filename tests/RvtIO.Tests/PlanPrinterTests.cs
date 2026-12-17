using System.Globalization;
using RvtIO.BuiltIns;
using Arc = RvtIO.Internal.Arc;
using RvtIO.Geometry.Meshing;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;
using Xunit.Sdk;

namespace RvtIO.Tests;

/// <summary>The first plan renderer (src/RvtIO/Print): level selection, wall and column drawing, grid clipping, the
/// paper chosen for the drawing, and the errors of a level with nothing to draw.</summary>
public class PlanPrinterTests
{
    [SkippableTheory]
    [InlineData("en-US", "10 m²")]
    [InlineData("ru-RU", "10 м²")]
    public void DrawContent_LocalizesTheFallbackRoomAreaUnit(string cultureName, string expected)
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("No TrueType font was found on this machine.");
        var content = new PlanPrinter.PlanContent([], [], [], [], [], [], [], [],
            [([(1000, 1000), (9000, 1000), (9000, 9000), (1000, 9000)], "Office", "101", 10 / 0.092903)],
            [], [], 0, 0, 10000, 10000);
        var page = new PdfDocument { Font = font }.AddPage(PdfPageSize.A3);
        var priorCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(cultureName);
            PlanPrinter.DrawContent(page, content, 100, 20, 20);

            string glyphs = string.Concat(expected.Select(character => font.GlyphOf(character).ToString("X4")));
            Assert.Contains($"<{glyphs}> Tj", page.Content);
        }
        finally
        {
            CultureInfo.CurrentUICulture = priorCulture;
        }
    }

    [Theory]
    [InlineData(true, "1 1 1 rg\n")]
    [InlineData(false, "0.72 0.72 0.72 rg\n")]
    public void DrawContent_UsesTheSavedUnshadedWallFill(bool unshaded, string expectedFill)
    {
        var info = new RevitFileInfo
        {
            Elements = { Level(10, "Level 1", 0), Wall(20, 10, 0, 0, 10, 0) },
            UnshadedHiddenLineViews = unshaded ? new HashSet<int> { 30 } : new HashSet<int>(),
        };
        var document = RvtDocument.FromInfo(info);
        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, 10));
        var pdf = new PdfDocument();
        PdfPage page = pdf.AddPage(PdfPageSize.A1.Landscape);
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: 30);
        Assert.Contains(expectedFill, page.Content);
    }

    [Fact]
    public void DrawContent_UsesTheSavedTopRailPen()
    {
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [80] = ((int)BuiltInCategory.OST_RailingTopRail, -1, 1, 2, 0, -3000010),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.4 / 864, 0.6 / 864] }, []),
        });
        var content = new PlanPrinter.PlanContent([], [], [], [], [], [], [], [], [], [], [], 0, 0, 2000, 1000,
            RailLines: [(0, 0, 2000, 0)]);
        var page = new PdfDocument().AddPage(PdfPageSize.A3);

        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document);

        Assert.Contains("0.6 w\n0 G\n0 0 0 RG\n", page.Content);
    }

    [Theory]
    [InlineData(4, true, true)]
    [InlineData(8, true, true)]
    [InlineData(8, false, false)]
    [InlineData(1, true, false)]
    public void DrawContent_FadesEngineeringPlanContextAndKeepsFixturesBlack(int discipline, bool hiddenLine, bool faded)
    {
        const int viewId = 30;
        const int walls = (int)BuiltInCategory.OST_Walls;
        const int mullions = (int)BuiltInCategory.OST_CurtainWallMullions;
        var view = new Element { Id = viewId };
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DISCIPLINE, "Discipline",
            StorageType.Integer, discipline));
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view],
            UnshadedHiddenLineViews = hiddenLine ? new HashSet<int> { viewId } : null,
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [80] = (walls, -1, 2, 1, 255, -3000010),
                [81] = (walls, -1, 1, 1, 0xff0000, -3000010),
                [82] = (mullions, -1, 1, 1, 0, -3000010),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [1.2 / 864] }, []),
        });
        var content = new PlanPrinter.PlanContent([(1, 0, 0, 4000, 0, 200), (2, 0, 1000, 4000, 1000, 200)],
            [], [], [], [], [], [], [], [], [], [], 0, 0, 4000, 3000)
        {
            ProjectedWallTops = new() { [2] = [(0, 900), (4000, 900), (4000, 1100), (0, 1100)] },
            CurtainProfiles = [(mullions, false, [(0, 2000), (4000, 2000), (4000, 2100), (0, 2100)])],
            FixtureLines = [(0, 3000, 4000, 3000, 0)],
        };
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: viewId,
            clipRect: (500, -200, 3500, 3050), drawFallbackDimensions: false);

        Assert.Equal(faded, page.Content.Contains("1.2 w\n0 G\n1 0.6667 0.6667 RG", StringComparison.Ordinal));
        Assert.Equal(faded, page.Content.Contains("1.2 w\n0 G\n0.6667 0.6667 1 RG", StringComparison.Ordinal));
        Assert.Equal(faded, page.Content.Contains("1.2 w\n0 G\n0.6667 0.6667 0.6667 RG", StringComparison.Ordinal));
        Assert.Contains("0 0 0 RG\n", page.Content);
    }

    [Theory]
    [InlineData(8, true, true)]
    [InlineData(8, false, false)]
    [InlineData(1, true, false)]
    public void DrawContent_DrawsTheSwingOfADoorInAnEngineeringPlanFadedWithItsProjectionPen(int discipline,
        bool hiddenLine, bool faded)
    {
        const int viewId = 30;
        const int doors = (int)BuiltInCategory.OST_Doors;
        var view = new Element { Id = viewId };
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DISCIPLINE, "Discipline",
            StorageType.Integer, discipline));
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view],
            UnshadedHiddenLineViews = hiddenLine ? new HashSet<int> { viewId } : null,
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)> { [80] = (doors, -1, 1, 1, 0, -3000010) },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.72 / 864] }, []),
        });
        var content = new PlanPrinter.PlanContent([(1, 0, 0, 4000, 0, 200)], [], [], [], [], [(1, 1000, 1900)], [], [],
            [], [], [], 0, 0, 4000, 3000);
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);

        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: viewId,
            drawFallbackDimensions: false);

        Assert.Equal(faded, page.Content.Contains("0.72 w\n0 G\n0.6667 0.6667 0.6667 RG", StringComparison.Ordinal));
        // Otherwise the generic leaf (0.18 mm) and its grey swing.
        Assert.Equal(!faded, page.Content.Contains("0.5102 w\n0 G\n", StringComparison.Ordinal));
        Assert.Equal(!faded, page.Content.Contains("0.4252 w\n0.4 G\n", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(40, false)]
    [InlineData(41, true)]
    public void DrawContent_UsesTheNativeMitreAndKeepsWallTypeBoundaries(int northWallType, bool visibleSeam)
    {
        var eastWall = Wall(20, 10, 0.5, 0.5, 10, 0.5, 1);
        var northWall = Wall(21, 10, 0.5, 0.5, 0.5, 10, 1);
        var branch = Wall(22, 10, 5, 1, 5, 4, 2);
        eastWall.TypeId = branch.TypeId = 40;
        northWall.TypeId = northWallType;
        eastWall.Geometry = ExtrudePlanRing([(0, 0), (10, 0), (10, 1), (1, 1)]);
        northWall.Geometry = ExtrudePlanRing([(0, 0), (1, 1), (1, 10), (0, 10)]);
        branch.Geometry = ExtrudePlanRing([(4, 1), (6, 1), (6, 4), (4, 4)]);
        var info = new RevitFileInfo
        {
            Elements = { Level(10, "Level 1", 0), eastWall, northWall, branch },
            UnshadedHiddenLineViews = new HashSet<int> { 30 },
            PlanViewRanges = new Dictionary<int, (double[] Offsets, int[] LevelIds)> { [30] = ([4], [10]) },
        };
        var document = RvtDocument.FromInfo(info);
        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, 10, 30));
        PdfPage page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: 30);

        string outer = Point(0, 0), inner = Point(1, 1), east = Point(10, 0);
        Assert.Contains($"{outer} m {east} l S", page.Content);
        Assert.Equal(visibleSeam, page.Content.Contains($"{outer} m {inner} l S", StringComparison.Ordinal)
            || page.Content.Contains($"{inner} m {outer} l S", StringComparison.Ordinal));
        Assert.Contains($"{Point(10, 1)} m {Point(6, 1)} l S", page.Content);
        Assert.Contains($"{Point(4, 1)} m {inner} l S", page.Content);
        Assert.DoesNotContain($"{Point(10, 1)} m {inner} l S", page.Content);

        string Point(double x, double y) => FormattableString.Invariant(
            $"{(20 + (x * 304.8 - content.MinX) / 100) * 72 / 25.4:0.####} {(20 + (y * 304.8 - content.MinY) / 100) * 72 / 25.4:0.####}");

    }

    [Theory]
    [InlineData(8, 2, true, false, true, true)]
    [InlineData(4, 2, true, false, true, true)]
    [InlineData(1, 2, true, false, true, true)]
    [InlineData(1, 3, true, false, true, true)]
    [InlineData(1, 1, true, false, true, false)]
    [InlineData(1, 2, true, true, true, false)]
    [InlineData(8, 1, true, false, true, false)]
    [InlineData(8, 2, false, false, true, false)]
    [InlineData(8, 2, true, true, true, false)]
    [InlineData(8, 2, true, false, false, false)]
    public void DrawContent_ClipsTheSavedSingleLayerWallMaterialPatternInDetailedPlans(
        int discipline, int detail, bool hiddenLine, bool hidePattern, bool oneLayer, bool drawsPattern)
    {
        const int levelId = 10, viewId = 30, typeId = 40, materialId = 50, patternId = 60;
        var wall = Wall(20, levelId, 0, 0.5, 10, 0.5, 1);
        wall.TypeId = typeId;
        wall.Geometry = ExtrudePlanRing([(0, 0), (10, 0), (10, 1), (0, 1)]);
        var layer = new RawCompoundStructureLayer(BitConverter.DoubleToInt64Bits(1), 1, 0, materialId, -1, 0, 0);
        var type = new Element { Id = typeId, SerializedHostTypeLayers = oneLayer ? [layer] : [layer, layer] };
        var view = new Element { Id = viewId };
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DISCIPLINE, "Discipline", StorageType.Integer, discipline));
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DETAIL_LEVEL, "Detail Level", StorageType.Integer, detail));
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(levelId, "Level 1", 0), wall, view, type],
            UnshadedHiddenLineViews = hiddenLine ? new HashSet<int> { viewId } : null,
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4], [levelId]) },
            ViewHiddenCategories = hidePattern
                ? new Dictionary<int, HashSet<int>> { [viewId] = [(int)BuiltInCategory.OST_WallsCutPattern] } : null,
            MaterialPatterns = new Dictionary<int, (int, int, int?)> { [materialId] = (patternId, -1, null) },
            MaterialCutPatternColors = new Dictionary<int, int> { [materialId] = 0xff0000 },
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            {
                [patternId] = ("Cut", [new(0, 0, 0, 0, 1.0 / 304.8, [], Target: 0, Orientation: 0)]),
            },
        });
        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, levelId, viewId));
        var page = new PdfDocument().AddPage(PdfPageSize.A3);
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: viewId,
            clipRect: (2 * 304.8, 0.1 * 304.8, 8 * 304.8, 0.9 * 304.8), drawFallbackDimensions: false);

        string color = discipline == 1 ? "0 0 1 RG\n" : "0.6667 0.6667 1 RG\n";
        Assert.Equal(drawsPattern ? 2 : 0, page.Content.Split(color, StringSplitOptions.None).Length - 1);
        if (drawsPattern)
        {
            double x0 = 20 + (2 * 304.8 - content.MinX) / 100;
            double x1 = 20 + (8 * 304.8 - content.MinX) / 100;
            double y0 = 20 - content.MinY / 100;
            string Stroke(double y) => FormattableString.Invariant(
                $"{x0 * 72 / 25.4:0.####} {y * 72 / 25.4:0.####} m {x1 * 72 / 25.4:0.####} {y * 72 / 25.4:0.####} l S");
            Assert.Contains(color + Stroke(y0 + 1), page.Content);
            Assert.Contains(color + Stroke(y0 + 2), page.Content);
        }
    }

    [Theory]
    [InlineData(true, false, false, 16.0, true)]
    [InlineData(true, true, false, 16.0, false)]
    [InlineData(true, false, true, 16.0, false)]
    [InlineData(true, false, false, 8.0, false)]
    [InlineData(true, false, false, 14.0, false)]
    [InlineData(false, false, false, 16.0, false)]
    [InlineData(true, false, false, 16.0, false, true)]
    public void DrawContent_SectionsOtherLevelWallsAtTheSavedCutAndPreservesTheOpening(
        bool hiddenLine, bool hideWall, bool hideCategory, double top, bool expected, bool curtain = false)
    {
        const int lower = 10, upper = 11, wallId = 20, viewId = 30, typeId = 40, materialId = 50, patternId = 60;
        var wall = Wall(wallId, lower, 0, 0.5, 8, 0.5, 1);
        wall.TypeId = typeId;
        wall.BoundingBox = [0, 0, 0, 8, 1, top];
        wall.Geometry = ExtrudePlanRing([(0, 0), (3, 0), (3, 1), (0, 1)]);
        wall.Geometry.Faces.AddRange(ExtrudePlanRing([(5, 0), (8, 0), (8, 1), (5, 1)]).Faces);
        foreach (var face in wall.Geometry.Faces)
            foreach (var point in face.OuterVertices!) point[2] *= top / 8;
        var view = new Element { Id = viewId };
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DISCIPLINE, "Discipline", StorageType.Integer, 8));
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DETAIL_LEVEL, "Detail Level", StorageType.Integer, 2));
        var type = new Element
        {
            Id = typeId,
            NativeRootClassName = curtain ? "NewCurtainWallType" : null,
            NativeRootClassChain = curtain ? ["NewCurtainWallType"] : null,
            SerializedHostTypeLayers = [new(BitConverter.DoubleToInt64Bits(1), 1, 0, materialId, -1, 0, 0)],
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(lower, "Lower", 0), Level(upper, "Upper", 10), wall, view, type],
            UnshadedHiddenLineViews = hiddenLine ? new HashSet<int> { viewId } : null,
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 8, 0], [upper, upper, upper]) },
            ViewHiddenElements = hideWall ? new Dictionary<int, HashSet<int>> { [viewId] = [wallId] } : null,
            ViewHiddenCategories = hideCategory
                ? new Dictionary<int, HashSet<int>> { [viewId] = [(int)BuiltInCategory.OST_Walls] } : null,
            MaterialPatterns = new Dictionary<int, (int, int, int?)> { [materialId] = (patternId, -1, null) },
            MaterialCutPatternColors = new Dictionary<int, int> { [materialId] = 0xff0000 },
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            {
                [patternId] = ("Cut", [new(0, 0, 0, 0, 2.0 / 304.8, [], Target: 0, Orientation: 0)]),
            },
        });

        var content = PlanPrinter.CollectLevel(document, upper, viewId);
        if (!expected)
        {
            Assert.Null(content);
            return;
        }

        Assert.NotNull(content);
        Assert.Empty(content.Walls);
        Assert.Equal(2, Assert.Single(content.OtherLevelWallCuts!).Rings.Count);
        Assert.Equal(8 * 304.8 + 1000, content.MaxX, 6);
        var page = new PdfDocument().AddPage(PdfPageSize.A3);
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: viewId,
            clipRect: (304.8, 0.1 * 304.8, 7 * 304.8, 0.9 * 304.8), drawFallbackDimensions: false);
        const string ink = "0.6667 0.6667 1 RG\n";
        Assert.Equal(2, page.Content.Split(ink, StringSplitOptions.None).Length - 1);
        double X(double feet) => (20 + (feet * 304.8 - content.MinX) / 100) * 72 / 25.4;
        double y = (22 - content.MinY / 100) * 72 / 25.4;
        Assert.Contains(FormattableString.Invariant($"{ink}{X(1):0.####} {y:0.####} m {X(3):0.####} {y:0.####} l S"), page.Content);
        Assert.Contains(FormattableString.Invariant($"{ink}{X(5):0.####} {y:0.####} m {X(7):0.####} {y:0.####} l S"), page.Content);
    }

    [Fact]
    public void DrawContent_UsesSeparateCutAndProjectionPensForASlopingWall()
    {
        const int level = 500, viewId = 700, typeId = 800, category = (int)BuiltInCategory.OST_Walls;
        var wall = Wall(801, level, 0, 0.5, 10, 0.5, 1);
        wall.TypeId = typeId;
        wall.BoundingBox = [0, 0, 0, 10, 1, 6];
        wall.Geometry = ExtrudePlanRing([(0, 0), (10, 0), (10, 1), (0, 1)]);
        var top = wall.Geometry.Faces[0];
        top.PlaneSurface = true;
        top.Normal = [-0.4, 0, 1];
        foreach (var face in wall.Geometry.Faces)
            foreach (var vertex in face.OuterVertices!.Where(point => point[2] == 8))
                vertex[2] = 2 + vertex[0] * 0.4;

        var familyWall = Wall(802, level, 0, 0.5, 10, 0.5, 1);
        familyWall.TypeId = typeId;
        familyWall.Geometry = ExtrudePlanRing([(0, 0), (10, 0), (10, 1), (0, 1)]);
        familyWall.SerializedFamilyId = 803;
        var view = new Element { Id = viewId };
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 1);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Main", 0), view, wall, familyWall },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 8, 0], [level, level, level]) },
            UnshadedHiddenLineViews = new HashSet<int> { viewId },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [70] = (category, -1, 1, 1, 0, -1),
                [71] = (category, -1, 2, 2, 0, -1),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.1 / 304.8, 0.25 / 304.8] }, []),
        });

        var content = PlanPrinter.CollectLevel(document, level, viewId)!;
        Assert.Equal(wall.Id, Assert.Single(content.Walls).Id);
        var page = new PdfDocument().AddPage(PdfPageSize.A3);
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: viewId,
            drawGrids: false, drawFallbackDimensions: false);
        string[] lines = page.Content.Split('\n');
        Assert.Equal(3, lines.Count(line => line == "0.2835 w"));
        Assert.Equal(4, lines.Count(line => line == "0.7087 w"));

        static double Point(double modelFeet, double min) => (20 + (modelFeet * 304.8 - min) / 100) * 72 / 25.4;
        string Stroke(double x, double y1, double y2)
        {
            double px = Point(x, content.MinX);
            return FormattableString.Invariant(
                $"{px:0.####} {Point(y1, content.MinY):0.####} m {px:0.####} {Point(y2, content.MinY):0.####} l S");
        }
        Assert.Contains(lines, line => line == Stroke(0, 0, 1) || line == Stroke(0, 1, 0));
        Assert.Contains(lines, line => line == Stroke(5, 0, 1) || line == Stroke(5, 1, 0));
    }

    private static GeometryData ExtrudePlanRing((double X, double Y)[] ring)
    {
        var faces = new List<GeoFace>
        {
            new() { Normal = [0, 0, 1], OuterVertices = ring.Select(p => new[] { p.X, p.Y, 8.0 }).ToList() },
            new() { Normal = [0, 0, -1], OuterVertices = Enumerable.Reverse(ring).Select(p => new[] { p.X, p.Y, 0.0 }).ToList() },
        };
        for (int i = 0; i < ring.Length; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Length];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double length = Math.Sqrt(dx * dx + dy * dy);
            faces.Add(new GeoFace
            {
                Normal = [dy / length, -dx / length, 0],
                OuterVertices = [[a.X, a.Y, 0], [b.X, b.Y, 0], [b.X, b.Y, 8], [a.X, a.Y, 8]],
            });
        }
        return new GeometryData { Faces = faces };
    }

    [Theory]
    [InlineData(true, false, 3, 4, true)]
    [InlineData(false, false, 3, 4, false)]
    [InlineData(true, true, 3, 4, false)]
    [InlineData(true, false, 2, 4, false)]
    [InlineData(true, false, 3, 1.5, false)]
    [InlineData(true, false, 3, 4, true, "solid", true)]
    [InlineData(false, false, 3, 4, true, "solid", true)]
    [InlineData(false, false, 3, 4, false, "solid", false)]
    [InlineData(false, false, 3, 4, false, "lines", true)]
    [InlineData(false, true, 3, 4, false, "solid", true)]
    [InlineData(false, false, 3, 4, true, "solid", true, 3d)]
    [InlineData(false, false, 3, 4, true, "solid", true, 1d)]
    public void DrawContent_FineFramingProjectsTheCoveringTopFaceWithItsSavedGraphics(
        bool styleKnown, bool overhang, int detail, double cut, bool expected, string? pattern = null,
        bool showPattern = false, double? floorHeight = null)
    {
        const int level = 10, view = 30, style = 70, material = 80, fill = 90;
        var plan = new Element { Id = view, NativeRootClassName = "DBViewPlan" };
        Add(plan, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        double x0 = overhang ? -1 : 0;
        var beam = new Element
        {
            Id = 40, NativeRootClassName = "FamilyInstance", CategoryId = (int)BuiltInCategory.OST_StructuralFraming,
            BoundingBox = [x0, 0, 1, 8, 1, 2],
            Geometry = new GeometryData
            {
                Faces =
                [
                    new()
                    {
                        PlaneSurface = true, Normal = [0, 0, 1], GeometryStyle = styleKnown ? style : -1,
                        NestedRenderStyleId = material,
                        OuterVertices = [[0, 0, 2], [8, 0, 2], [8, 1, 2], [0, 1, 2]],
                    },
                    new()
                    {
                        PlaneSurface = true, Normal = [0, 0, -1],
                        OuterVertices = [[x0, 0, 1], [x0, 1, 1], [8, 1, 1], [8, 0, 1]],
                    },
                ],
            },
        };
        var elements = new List<Element> { Level(level, "Upper", 0), plan, beam };
        if (floorHeight is double z)
            elements.Add(new Element
            {
                Id = 41, CategoryId = (int)BuiltInCategory.OST_Floors, NativeRootClassName = "Floor",
                Geometry = new GeometryData
                {
                    Faces =
                    [
                        new()
                        {
                            Normal = [0, 0, 1], PlaneSurface = true,
                            OuterVertices = [[0, -1, z], [4, -1, z], [4, 2, z], [0, 2, z]],
                            InnerVertices = [[[1, 0.2, z], [1, 0.8, z], [2, 0.8, z], [2, 0.2, z]]],
                        },
                    ],
                },
            });
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = elements,
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([cut, 8, 0], [level, level, level]) },
            OpaquePlanViews = new HashSet<int> { view },
            OpaqueViewsWithSurfacePatterns = showPattern ? new HashSet<int> { view } : null,
            MaterialPatterns = new Dictionary<int, (int, int, int?)> { [material] = (-1, fill, 0x404080) },
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
                { [fill] = ("Saved", pattern == "solid" ? [] : [new(0, 0, 0, 0, 0.01, [], 0)]) },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [style] = (71, -1, 1, 2, 0x008000, -3000010),
                [72] = ((int)BuiltInCategory.OST_StructuralFraming, -1, 1, 1, 0, -3000010),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.1 / 304.8, 0.25 / 304.8] }, []),
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, level, view));
        Assert.Equal(!expected, content.FurnitureLines is { Count: > 0 });
        if (!expected)
        {
            Assert.Null(content.FramingProfiles);
            return;
        }

        var profile = Assert.Single(content.FramingProfiles!);
        Assert.Equal(styleKnown ? 2 : 1, profile.PenNumber);
        Assert.Equal(pattern == "solid" && showPattern ? new PdfColor(128 / 255d, 64 / 255d, 64 / 255d) : null,
            profile.Fill);
        Assert.Equal(4, profile.Ring.Count);
        Assert.Equal(8 * 304.8, profile.Ring.Max(point => point.X), 6);
        Assert.Equal(Assert.Single(content.FurnitureFillRings!), profile.Ring);
        var rotated = PlanPrinter.InViewBasis(content, [0, 1, 0], [-1, 0, 0]);
        Assert.Equal(profile.Ring.Select(point => (point.Y, -point.X)), Assert.Single(rotated.FramingProfiles!).Ring);
        var page = new PdfDocument().AddPage(PdfPageSize.A3);
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document,
            clipRect: (-1000, -1000, 10000, 10000), planViewId: view);
        Assert.Contains(styleKnown ? "0.7087 w" : "0.2835 w", page.Content);
        if (profile.Fill.HasValue) Assert.Contains("0.502 0.251 0.251 rg", page.Content);
        Assert.Equal(floorHeight > 2, page.Content.Contains("W* n", StringComparison.Ordinal));
        if (styleKnown)
        {
            Assert.Contains("0 0.502 0 RG", page.Content);
            Assert.DoesNotContain("0 0.502 0 rg", page.Content);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void DrawContent_AWireframePlanFillsAFramingTopWithItsMaterialPatternOnlyWhenPatternsShow(
        bool showPatterns, bool floorAbove)
    {
        const int level = 10, view = 30, material = 80, fill = 90;
        var plan = new Element { Id = view, NativeRootClassName = "DBViewPlan" };
        Add(plan, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        var beam = new Element
        {
            Id = 40, NativeRootClassName = "FamilyInstance", CategoryId = (int)BuiltInCategory.OST_StructuralFraming,
            BoundingBox = [0, 0, 1, 8, 1, 2],
            Geometry = new GeometryData
            {
                Faces =
                [
                    new()
                    {
                        PlaneSurface = true, Normal = [0, 0, 1], GeometryStyle = -1, NestedRenderStyleId = material,
                        OuterVertices = [[0, 0, 2], [8, 0, 2], [8, 1, 2], [0, 1, 2]],
                    },
                    new()
                    {
                        PlaneSurface = true, Normal = [0, 0, -1],
                        OuterVertices = [[0, 0, 1], [0, 1, 1], [8, 1, 1], [8, 0, 1]],
                    },
                ],
            },
        };
        var elements = new List<Element> { Level(level, "Upper", 0), plan, beam };
        if (floorAbove)
            elements.Add(new Element
            {
                Id = 41, CategoryId = (int)BuiltInCategory.OST_Floors, NativeRootClassName = "Floor",
                Geometry = new GeometryData
                {
                    Faces =
                    [
                        new()
                        {
                            Normal = [0, 0, 1], PlaneSurface = true,
                            OuterVertices = [[0, -1, 3], [4, -1, 3], [4, 2, 3], [0, 2, 3]],
                        },
                    ],
                },
            });
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = elements,
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, level]) },
            WireframePlans = new Dictionary<int, bool> { [view] = showPatterns },
            MaterialPatterns = new Dictionary<int, (int, int, int?)> { [material] = (-1, fill, 0x404080) },
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
                { [fill] = ("Saved", []) },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [72] = ((int)BuiltInCategory.OST_StructuralFraming, -1, 1, 1, 0, -3000010),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.1 / 304.8, 0.25 / 304.8] }, []),
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, level, view));
        if (!showPatterns)
        {
            Assert.Null(content.FramingProfiles);
            Assert.True(content.FurnitureLines is { Count: > 0 });
            return;
        }

        var profile = Assert.Single(content.FramingProfiles!);
        Assert.Equal(new PdfColor(128 / 255d, 64 / 255d, 64 / 255d), profile.Fill);
        // Nothing hides behind a beam in a wireframe, and no floor above covers its fill.
        Assert.Empty(content.FurnitureFillRings ?? []);
        Assert.Null(content.FramingFloorCovers);
        var page = new PdfDocument().AddPage(PdfPageSize.A3);
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document,
            clipRect: (-1000, -1000, 10000, 10000), planViewId: view);
        Assert.Contains("0.502 0.251 0.251 rg", page.Content);
        Assert.DoesNotContain("W* n", page.Content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(3.0, 9.0, 1, 2, false, true)]
    [InlineData(3.0, 9.0, 2, 2, false, true)]
    [InlineData(null, 9.0, 1, 2, false, false)]
    [InlineData(1.5, 9.0, 1, 2, false, false)]
    [InlineData(3.0, 4.0, 1, 2, false, false)]
    [InlineData(3.0, 9.0, 0, 2, false, false)]
    [InlineData(3.0, 9.0, 1, 1, false, false)]
    [InlineData(3.0, 9.0, 1, 2, true, false)]
    [InlineData(3.0, 4.0, 1, 2, false, true, 3.0)]
    [InlineData(3.0, 4.0, 1, 2, false, false, 1.5)]
    public void DrawContent_DashesAFramingMemberUnderAFloorInAFineStructuralPlanThatShowsHiddenLines(
        double? floorHeight, double floorEnd, int hiddenLineMode, int discipline, bool hideCategory, bool dashed,
        double? wallHeight = null)
    {
        const int level = 10, view = 30, material = 80, fill = 90, hiddenStyle = 73, linePattern = 74;
        const int hiddenCategory = (int)BuiltInCategory.OST_HiddenStructuralFramingLines;
        var plan = new Element { Id = view, NativeRootClassName = "DBViewPlan" };
        Add(plan, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        Add(plan, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, discipline);
        var beam = new Element
        {
            Id = 40, NativeRootClassName = "FamilyInstance", CategoryId = (int)BuiltInCategory.OST_StructuralFraming,
            BoundingBox = [0, 0, 1, 8, 1, 2],
            Geometry = new GeometryData
            {
                Faces =
                [
                    new()
                    {
                        PlaneSurface = true, Normal = [0, 0, 1], GeometryStyle = -1, NestedRenderStyleId = material,
                        OuterVertices = [[0, 0, 2], [8, 0, 2], [8, 1, 2], [0, 1, 2]],
                    },
                    new()
                    {
                        PlaneSurface = true, Normal = [0, 0, -1],
                        OuterVertices = [[0, 0, 1], [0, 1, 1], [8, 1, 1], [8, 0, 1]],
                    },
                ],
            },
        };
        var elements = new List<Element> { Level(level, "Upper", 0), plan, beam };
        if (floorHeight is double z)
            elements.Add(new Element
            {
                Id = 41, CategoryId = (int)BuiltInCategory.OST_Floors, NativeRootClassName = "Floor",
                Geometry = new GeometryData
                {
                    Faces =
                    [
                        new()
                        {
                            Normal = [0, 0, 1], PlaneSurface = true,
                            OuterVertices = [[-1, -1, z], [floorEnd, -1, z], [floorEnd, 2, z], [-1, 2, z]],
                        },
                    ],
                },
            });
        // A wall top that takes over where the floor ends.
        if (wallHeight is double top)
            elements.Add(new Element
            {
                Id = 42, CategoryId = (int)BuiltInCategory.OST_Walls, NativeRootClassName = "Wall",
                Geometry = new GeometryData
                {
                    Faces =
                    [
                        new()
                        {
                            Normal = [0, 0, 1], PlaneSurface = true,
                            OuterVertices = [[floorEnd, -1, top], [9, -1, top], [9, 2, top], [floorEnd, 2, top]],
                        },
                    ],
                },
            });
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = elements,
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, level]) },
            OpaquePlanViews = new HashSet<int> { view },
            OpaqueViewsWithSurfacePatterns = new HashSet<int> { view },
            ViewHiddenLineModes = new Dictionary<int, int> { [view] = hiddenLineMode },
            ViewHiddenCategories = hideCategory ? new Dictionary<int, HashSet<int>> { [view] = [hiddenCategory] } : null,
            MaterialPatterns = new Dictionary<int, (int, int, int?)> { [material] = (-1, fill, 0x404080) },
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
                { [fill] = ("Saved", []) },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [72] = ((int)BuiltInCategory.OST_StructuralFraming, -1, 1, 1, 0, -3000010),
                [hiddenStyle] = (hiddenCategory, -1, 1, 1, 0x008000, linePattern),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.1 / 304.8, 0.25 / 304.8] }, []),
            LinePatterns = new Dictionary<int, (string, List<(double, int)>)>
                { [linePattern] = ("Dash", [(9d / 864, 0), (9d / 864, 1)]) },
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, level, view));
        var profile = Assert.Single(content.FramingProfiles!);
        Assert.Equal(dashed, profile.Hidden);
        // A member under a floor is neither filled nor does it hide anything behind it. Any other member hides what is
        // behind it, cut back to what a floor over it leaves open.
        Assert.Equal(dashed, profile.Fill == null);
        Assert.Equal(dashed, content.FurnitureFillRings is not { Count: > 0 }
            && content.FloorClippedBeamMasks is not { Count: > 0 });
        var page = new PdfDocument().AddPage(PdfPageSize.A3);
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document,
            clipRect: (-1000, -1000, 10000, 10000), planViewId: view);
        Assert.Equal(dashed, page.Content.Contains("] 0 d", StringComparison.Ordinal));
        // The 69.1 pt long edges carry three periods of 18 pt, the rest split between their two end dashes.
        Assert.Equal(dashed, page.Content.Contains("[12.06 9 9 9 9 9 12.06 9] 0 d", StringComparison.Ordinal));
        Assert.Equal(dashed, page.Content.Contains("0 0.502 0 RG", StringComparison.Ordinal));
        Assert.Equal(!dashed, page.Content.Contains("0.502 0.251 0.251 rg", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(3.0, 0.0, false, true)]
    [InlineData(4.0, 0.0, false, false)]
    [InlineData(3.0, 3.5, false, false)]
    [InlineData(3.0, 0.0, true, false)]
    public void DrawContent_ProjectsTheSavedWallTopBelowTheCut(double top, double bottom, bool overhang, bool projected)
    {
        const int level = 10, view = 30, category = (int)BuiltInCategory.OST_Walls;
        var wall = Wall(20, level, 0, 0.5, 10, 0.5, 1);
        double lowerLeft = overhang ? 0 : 1;
        wall.BoundingBox = [lowerLeft, 0, -1, 9, 1, top];
        wall.Geometry = new GeometryData
        {
            Faces =
            {
                new()
                {
                    PlaneSurface = true, Normal = [0, 0, 1],
                    OuterVertices = [[1, 0, top], [9, 0, top], [9, 1, top], [1, 1, top]],
                },
                new()
                {
                    PlaneSurface = true, Normal = [0, 0, -1],
                    OuterVertices = [[lowerLeft, 0, -1], [lowerLeft, 1, -1], [9, 1, -1], [9, 0, -1]],
                },
            },
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Level 1", 0), wall },
            UnshadedHiddenLineViews = new HashSet<int> { view },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, bottom], [level, level, level]) },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [70] = (category, -1, 1, 1, 0, -1),
                [71] = (category, -1, 2, 2, 0, -1),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.1 / 304.8, 0.25 / 304.8] }, []),
        });

        var content = PlanPrinter.CollectLevel(document, level, view)!;
        Assert.Equal(projected, content.ProjectedWallTops!.ContainsKey(wall.Id));
        if (projected)
        {
            var ring = content.ProjectedWallTops[wall.Id];
            var rotated = PlanPrinter.InViewBasis(content, [0, 1, 0], [-1, 0, 0]);
            Assert.Equal(ring.Select(p => (p.Y, -p.X)), rotated.ProjectedWallTops![wall.Id]);
        }

        PdfPage page = new PdfDocument().AddPage(PdfPageSize.A3);
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document,
            clipRect: (-1000, -1000, 10000, 10000), planViewId: view);
        Assert.Contains(projected ? "0.2835 w" : "0.7087 w", page.Content);
        string expectedEdge = projected ? $"{Point(1)} m {Point(9)}" : $"{Point(10)} m {Point(0)}";
        Assert.Contains(expectedEdge + " l S", page.Content);

        string Point(double x) => FormattableString.Invariant(
            $"{(20 + (x * 304.8 - content.MinX) / 100) * 72 / 25.4:0.####} {(20 - content.MinY / 100) * 72 / 25.4:0.####}");
    }


    [Theory]
    [InlineData(null, false, 0, 4)]
    [InlineData(2d, false, 0, 4)]
    [InlineData(3d, false, 0, 0)]
    [InlineData(null, true, 0, 0)]
    [InlineData(null, false, 2.5, 0)]
    public void DrawContent_ProjectsVisibleWallTopFromAnotherLevel(double? floorHeight, bool hidden,
        double bottom, int expectedEdges)
    {
        const int level = 10, lowerLevel = 11, viewId = 30, category = (int)BuiltInCategory.OST_Walls;
        var view = new Element { Id = viewId };
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DISCIPLINE,
            "VIEW_DISCIPLINE", StorageType.Integer, 1));
        var lowWall = Wall(21, lowerLevel, 2, 2.5, 8, 2.5, 1);
        lowWall.BoundingBox = [2, 2, -1, 8, 3, 2];
        lowWall.Geometry = new GeometryData
        {
            Faces =
            {
                new() { PlaneSurface = true, Normal = [0, 0, 1],
                    OuterVertices = [[2, 2, 2], [8, 2, 2], [8, 3, 2], [2, 3, 2]] },
                new() { PlaneSurface = true, Normal = [0, 0, -1],
                    OuterVertices = [[2, 2, -1], [2, 3, -1], [8, 3, -1], [8, 2, -1]] },
            },
        };
        var info = new RevitFileInfo
        {
            Elements = { Level(level, "Level 1", 0), Level(lowerLevel, "Lower", -1), view,
                Wall(20, level, 0, 0, 10, 0), lowWall },
            UnshadedHiddenLineViews = new HashSet<int> { viewId },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 8, bottom], [level, level, level]) },
            ViewHiddenElements = hidden ? new Dictionary<int, HashSet<int>> { [viewId] = [lowWall.Id] } : null,
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [70] = (category, -1, 1, 1, 0, -1),
                [71] = (category, -1, 2, 2, 0, -1),
                [72] = ((int)BuiltInCategory.OST_Floors, -1, 1, 1, 0, -1),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.1 / 304.8, 0.25 / 304.8] }, []),
        };
        if (floorHeight is double height)
        {
            double floorBottom = height == 2 ? 2.5 : 1;
            info.Elements.Add(new Element
            {
                Id = 22, CategoryId = (int)BuiltInCategory.OST_Floors,
                Geometry = new GeometryData
                {
                    Faces =
                    {
                        new() { PlaneSurface = true, Normal = [0, 0, 1],
                            OuterVertices = [[1, floorBottom, height], [9, floorBottom, height],
                                [9, 4, height], [1, 4, height]] },
                    },
                },
            });
        }

        var document = RvtDocument.FromInfo(info);
        var content = PlanPrinter.CollectLevel(document, level, viewId)!;
        Assert.Equal(expectedEdges, content.OtherLevelWalls?.WallEdges.Count ?? 0);
        int expectedJoints = floorHeight == 2 ? 1 : 0;
        Assert.Equal(expectedJoints, content.OtherLevelWalls?.FloorJoints.Count ?? 0);
        if (expectedJoints > 0)
        {
            var projection = content.OtherLevelWalls!;
            Assert.Single(Assert.Single(projection.Tops).Covers);
            var edge = Assert.Single(projection.FloorJoints);
            Assert.Equal(2.5 * 304.8, edge.Y1, 8);
            Assert.Equal(edge.Y1, edge.Y2, 8);
            Assert.Equal(6 * 304.8, Math.Abs(edge.X1 - edge.X2), 8);
        }
        Assert.DoesNotContain(content.Walls, wall => wall.Id == lowWall.Id);
        PdfPage page = new PdfDocument().AddPage(PdfPageSize.A3);
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: viewId);
        Assert.Equal(expectedEdges + expectedJoints, page.Content.Split('\n').Count(line => line == "0.2835 w"));
        Assert.Equal(floorHeight.HasValue, page.Content.Contains("W* n", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, false, false, 0, 5, 33)]
    [InlineData(true, true, false, 0, 0, 0)]
    [InlineData(false, false, false, 0, 0, 0)]
    [InlineData(true, false, true, 0, 5, 38)]
    [InlineData(true, false, false, 3, 0, 0)]
    public void DrawContent_ProjectsPadPerimeterOutsideWallsAndFloorsWhenTopographyIsHidden(bool hideTerrain,
        bool hidePad, bool hideWall, double padHeight, int expectedEdges, double expectedLength)
    {
        const int level = 10, viewId = 30, padCategory = (int)BuiltInCategory.OST_BuildingPad;
        var view = new Element { Id = viewId };
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DISCIPLINE,
            "VIEW_DISCIPLINE", StorageType.Integer, 1));
        var pad = new Element
        {
            Id = 21, NativeRootClassName = "BuildingPad", CategoryId = padCategory,
            Geometry = new GeometryData
            {
                Faces =
                {
                    new() { PlaneSurface = true, Normal = [0, 0, 1], OuterVertices =
                        [[0, 0, padHeight], [10, 0, padHeight], [10, 10, padHeight], [0, 10, padHeight]] },
                },
            },
        };
        var wall = Wall(22, level, -0.5, 0, -0.5, 10, 1);
        wall.BoundingBox = [-1, 0, 0, 0, 10, 3];
        wall.Geometry = new GeometryData
        {
            Faces =
            {
                new() { PlaneSurface = true, Normal = [0, -1 / Math.Sqrt(26), 5 / Math.Sqrt(26)],
                    OuterVertices = [[-1, 0, 1], [0, 0, 1], [0, 10, 3], [-1, 10, 3]] },
            },
        };
        var floor = new Element
        {
            Id = 23, CategoryId = (int)BuiltInCategory.OST_Floors,
            Geometry = new GeometryData
            {
                Faces =
                {
                    new() { PlaneSurface = true, Normal = [0, 0, 1],
                        OuterVertices = [[4, -1, 1], [6, -1, 1], [6, 2, 1], [4, 2, 1]] },
                },
            },
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Level 1", 0), view, pad, wall, floor, Wall(20, level, 0, 15, 10, 15) },
            UnshadedHiddenLineViews = new HashSet<int> { viewId },
            ViewHiddenCategories = hideTerrain ? new Dictionary<int, HashSet<int>>
                { [viewId] = [(int)BuiltInCategory.OST_Topography] } : null,
            ViewHiddenElements = hidePad || hideWall ? new Dictionary<int, HashSet<int>>
                { [viewId] = [hidePad ? pad.Id : wall.Id] } : null,
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([2, 8, 0], [level, level, level]) },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
                { [70] = (padCategory, -1, 1, 1, 0, -1) },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.1 / 304.8] }, []),
        });
        var plan = PlanPrinter.CollectLevel(document, level, viewId)!;
        var edges = plan.PadEdges ?? [];
        Assert.Equal(expectedEdges, edges.Count);
        Assert.Equal(expectedLength, edges.Sum(edge => Math.Sqrt(
            Math.Pow(edge.X1 - edge.X2, 2) + Math.Pow(edge.Y1 - edge.Y2, 2))) / 304.8, 8);
        PdfPage page = new PdfDocument().AddPage(PdfPageSize.A3);
        PlanPrinter.DrawContent(page, plan, 100, 20, 20, document: document, planViewId: viewId);
        Assert.Equal(expectedEdges, page.Content.Split('\n').Count(line => line == "0.2835 w"));
    }

    [Theory]
    [InlineData(10, null, false, false, true)]
    [InlineData(11, null, false, false, false)]
    [InlineData(10, 31, false, false, false)]
    [InlineData(10, null, true, false, false)]
    [InlineData(10, null, false, true, false)]
    public void DrawContent_StrokesTheVisibleRoomSeparationLineWithinTheModelCrop(int sourceLevel,
        int? owner, bool categoryHidden, bool elementHidden, bool expected)
    {
        const int level = 10, viewId = 30, category = (int)BuiltInCategory.OST_RoomSeparationLines;
        var view = new Element { Id = viewId };
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DISCIPLINE,
            "VIEW_DISCIPLINE", StorageType.Integer, 1));
        var separator = new Element
        {
            Id = 21, NativeRootClassName = "CurveElem", CategoryId = category, SerializedOwnerDbViewId = owner,
            Location = new LocationCurve { CurveType = "Line", StartPoint = [0, 2, 0], EndPoint = [10, 2, 0] },
        };
        separator.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_PARAM,
            "LEVEL_PARAM", StorageType.ElementId, sourceLevel));
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Level 1", 0), Level(11, "Level 2", 10), view, separator, Wall(20, level, 0, 8, 10, 8) },
            UnshadedHiddenLineViews = new HashSet<int> { viewId },
            ViewHiddenCategories = categoryHidden ? new Dictionary<int, HashSet<int>> { [viewId] = [category] } : null,
            ViewHiddenElements = elementHidden ? new Dictionary<int, HashSet<int>> { [viewId] = [separator.Id] } : null,
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
                { [70] = (category, -1, 1, 1, 0, -3000010) },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.1 / 304.8] }, []),
        });

        var plan = PlanPrinter.CollectLevel(document, level, viewId)!;
        var page = new PdfDocument().AddPage(PdfPageSize.A3);
        PlanPrinter.DrawContent(page, plan, 100, 20, 20, document: document,
            clipRect: (2 * 304.8, 0, 8 * 304.8, 10 * 304.8), planViewId: viewId);
        Assert.Equal(expected, plan.RoomSeparators?.Count == 1);
        Assert.Equal(expected, page.Content.Contains($"{Point(2)} m {Point(8)} l S", StringComparison.Ordinal));

        string Point(double x) => FormattableString.Invariant(
            $"{(20 + (x * 304.8 - plan.MinX) / 100) * 72 / 25.4:0.####} {(20 + (2 * 304.8 - plan.MinY) / 100) * 72 / 25.4:0.####}");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void DrawContent_OmitsTheWallBodyWhenItsCurtainPanelsSupplyThePlanCut(bool complete, bool closed)
    {
        const int level = 10, view = 30, hostId = 20, paneId = 40, typeId = 41;
        const int walls = (int)BuiltInCategory.OST_Walls;
        const int panels = (int)BuiltInCategory.OST_CurtainWallPanels;
        var host = Wall(hostId, level, 0, 0.5, 10, 0.5, 1);
        host.TypeId = typeId;
        host.SerializedCurtainPanelOrder = complete ? [paneId] : [paneId, 999];
        var type = new Element
        {
            Id = typeId, NativeRootClassName = "NewCurtainWallType",
            NativeRootClassChain = ["NewCurtainWallType"],
        };
        var geometry = ExtrudePlanRing([(0, 0.45), (10, 0.45), (10, 0.55), (0, 0.55)]);
        // An open pane lacks its top face, so the reader's flag and the edges agree.
        if (!closed) geometry.Faces.RemoveAt(0);
        geometry.BrepSolids = [new() { IsClosed = closed, FaceIndices = [.. Enumerable.Range(0, geometry.Faces.Count)] }];
        var pane = new Element
        {
            Id = paneId, CategoryId = panels, SerializedHostId = hostId,
            Geometry = geometry, BoundingBox = [0, 0.45, 0, 10, 0.55, 8],
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Level 1", 0), host, pane, type },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, level]) },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [70] = (panels, -1, 2, 1, 0, -1),
                [71] = (walls, -1, 2, 2, 0, -1),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.18 / 304.8, 0.25 / 304.8] }, []),
        });
        var content = PlanPrinter.CollectLevel(document, level, view)!;
        var rotated = PlanPrinter.InViewBasis(content, [0, 1, 0], [-1, 0, 0]);
        Assert.Equal(complete && closed, rotated.ResolvedCurtainWalls?.Contains(hostId) == true);
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        PlanPrinter.DrawContent(page, rotated, 100, 20, 20, document: document, planViewId: view);
        Assert.Equal(!complete || !closed, page.Content.Contains("0.7087 w", StringComparison.Ordinal));
        Assert.Equal(closed, page.Content.Contains("0.5102 w", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(8, true, true)]
    [InlineData(8.25, true, false)]
    [InlineData(8, false, false)]
    public void CollectLevel_UsesCurtainCutsWhenMullionsCompleteTheHostCut(
        double mullionStart, bool unbounded, bool resolved)
    {
        const int level = 10, view = 30, hostId = 20, paneId = 40, typeId = 41, unboundedId = 42;
        const int panels = (int)BuiltInCategory.OST_CurtainWallPanels;
        const int mullions = (int)BuiltInCategory.OST_CurtainWallMullions;
        var host = Wall(hostId, level, 0, 0.5, 10, 0.5, 1);
        host.TypeId = typeId;
        host.SerializedCurtainPanelOrder = [paneId, unboundedId];
        var type = new Element
        {
            Id = typeId, NativeRootClassName = "NewCurtainWallType", NativeRootClassChain = ["NewCurtainWallType"],
        };
        var pane = Part(paneId, panels, 0, 8);
        var mullion = Part(43, mullions, mullionStart, 10);
        var empty = new Element
        {
            Id = unboundedId, CategoryId = panels, SerializedHostId = hostId,
            Geometry = new GeometryData { StoredNodeSummary = (0, 0), UnresolvedSymbol = true },
            BoundingBox = unbounded ? null : [8, 0.4, 0, 10, 0.6, 8],
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Level 1", 0), host, pane, mullion, empty, type },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, level]) },
        });

        var content = PlanPrinter.CollectLevel(document, level, view)!;

        Assert.Equal(resolved, content.ResolvedCurtainWalls?.Contains(hostId) == true);
        Assert.Equal(2, content.CurtainProfiles!.Count);

        static Element Part(int id, int category, double start, double end)
        {
            var geometry = ExtrudePlanRing([(start, 0.4), (end, 0.4), (end, 0.6), (start, 0.6)]);
            geometry.BrepSolids = [new() { IsClosed = true, FaceIndices = [.. Enumerable.Range(0, geometry.Faces.Count)] }];
            return new Element
            {
                Id = id, CategoryId = category, SerializedHostId = hostId, Geometry = geometry,
                BoundingBox = [start, 0.4, 0, end, 0.6, 8],
            };
        }
    }

    // A curtain wall has no width of its own. Its grid stops short of the walls it runs into, up to a thickness of
    // theirs, and its panes may stand off its location line. The walls run into are a foot thick.
    [Theory]
    [InlineData(true, 0, 0.45, true)]
    [InlineData(true, 0.25, 0.45, true)]
    [InlineData(true, 0, 0.75, true)]
    [InlineData(true, 0, 1.2, false)]
    [InlineData(false, 0, 0.45, false)]
    public void CollectLevel_CountsAWidthlessCurtainWallsOwnPartsUpToTheWallsItRunsInto(bool joined, double offset,
        double inset, bool resolved)
    {
        const int level = 10, view = 30, hostId = 20, typeId = 41, first = 50, last = 51;
        var (host, type) = CurtainHost(hostId, typeId, "NewCurtainWallType", [40, 42]);
        host.Parameters.RemoveAll(p => p.Id == (int)BuiltInParameter.WALL_ATTR_WIDTH_PARAM);
        // The file also lists such a wall as joined to itself, so the plan does not cut its ends back.
        if (joined)
            host.SerializedWallEndJoins = [new(0, first, 3, 0), new(0, hostId, 0, 0), new(1, last, 3, 0), new(1, hostId, 1, 0)];
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements =
            {
                Level(level, "Level 1", 0), host, type,
                // The second panel of the stored order is not in the file: the cut has to cover the wall by itself.
                CurtainPart(40, (int)BuiltInCategory.OST_CurtainWallPanels, hostId, inset, 10 - inset, offset: offset),
                UnboundedPanel(42, hostId),
                Wall(first, level, 0, 0.5, 0, 9, 1), Wall(last, level, 10, 0.5, 10, 9, 1),
            },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, level]) },
        });

        var content = PlanPrinter.CollectLevel(document, level, view)!;

        Assert.Equal(resolved, content.ResolvedCurtainWalls?.Contains(hostId) == true);
    }

    private static (Element Host, Element Type) CurtainHost(int hostId, int typeId, string typeClass, int[]? order,
        double widthFeet = 1)
    {
        var host = Wall(hostId, 10, 0, 0.5, 10, 0.5, widthFeet);
        host.TypeId = typeId;
        host.SerializedCurtainPanelOrder = order;
        var type = new Element { Id = typeId, NativeRootClassName = typeClass, NativeRootClassChain = [typeClass] };
        return (host, type);
    }

    // A pane or post of the host, one foot of plan width around its line, as a prism the saved flag calls closed or not.
    private static Element CurtainPart(int id, int category, int hostId, double start, double end,
        bool closed = true, Action<GeometryData>? shape = null, double offset = 0)
    {
        double near = 0.4 + offset, far = 0.6 + offset;
        var geometry = ExtrudePlanRing([(start, near), (end, near), (end, far), (start, far)]);
        shape?.Invoke(geometry);
        geometry.BrepSolids = [new() { IsClosed = closed, FaceIndices = [.. Enumerable.Range(0, geometry.Faces.Count)] }];
        return new Element
        {
            Id = id, CategoryId = category, SerializedHostId = hostId, Geometry = geometry,
            BoundingBox = [start, near, 0, end, far, 8],
        };
    }

    private static Element UnboundedPanel(int id, int hostId) => new()
    {
        Id = id, CategoryId = (int)BuiltInCategory.OST_CurtainWallPanels, SerializedHostId = hostId,
        Geometry = new GeometryData { StoredNodeSummary = (0, 0), UnresolvedSymbol = true },
    };

    [Theory]
    [InlineData(0, false, true)]
    [InlineData(1e-9, false, true)]
    [InlineData(1e-3, false, false)]
    [InlineData(0, true, false)]
    public void CollectLevel_CutsAPaneWhoseFacesMeetEdgeToEdgeWhenTheReaderLeftTheSolidOpen(
        double nudge, bool dropTopFace, bool expected)
    {
        const int level = 10, view = 30, hostId = 20, typeId = 41;
        var (host, type) = CurtainHost(hostId, typeId, "NewCurtainWallType", [40]);
        var pane = CurtainPart(40, (int)BuiltInCategory.OST_CurtainWallPanels, hostId, 0, 10, closed: false,
            shape: geometry =>
            {
                geometry.Faces[0].OuterVertices![0][0] += nudge;
                if (dropTopFace) geometry.Faces.RemoveAt(0);
            });
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Level 1", 0), host, pane, type },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, level]) },
        });

        var content = PlanPrinter.CollectLevel(document, level, view)!;

        Assert.Equal(expected, content.CurtainProfiles?.Count == 1);
        Assert.Equal(expected, content.ResolvedCurtainWalls?.Contains(hostId) == true);
    }

    [Theory]
    [InlineData("NewCurtainWallType", true, true)]
    [InlineData("NewCurtainWallType", false, false)]
    [InlineData("WallType", true, false)]
    public void CollectLevel_ResolvesACurtainWallWithoutAStoredOrderFromTheNarrowPanelsItHosts(
        string typeClass, bool hosted, bool resolved)
    {
        const int level = 10, view = 30, hostId = 20, typeId = 41;
        var (host, type) = CurtainHost(hostId, typeId, typeClass, order: null);
        var pane = CurtainPart(40, (int)BuiltInCategory.OST_CurtainWallPanels, hosted ? hostId : 999, 0, 10);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Level 1", 0), host, pane, type },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, level]) },
        });

        var content = PlanPrinter.CollectLevel(document, level, view)!;

        Assert.Equal(resolved, content.ResolvedCurtainWalls?.Contains(hostId) == true);
    }

    [Theory]
    [InlineData(true, 2, true)]
    [InlineData(false, 2, false)]
    // The door saves its symbol for Medium detail only, so a Coarse plan has nothing to draw for it.
    [InlineData(true, 1, false)]
    public void CollectLevel_CountsADoorTheWallHostsAsCoveringItsCell(bool hosted, int viewDetail, bool resolved)
    {
        const int level = 10, view = 30, hostId = 20, typeId = 41, unboundedId = 42;
        var (host, type) = CurtainHost(hostId, typeId, "NewCurtainWallType", [40, unboundedId]);
        // The pane stops two feet short of the post: the cell between them is the door's.
        var pane = CurtainPart(40, (int)BuiltInCategory.OST_CurtainWallPanels, hostId, 0, 4);
        var post = CurtainPart(43, (int)BuiltInCategory.OST_CurtainWallMullions, hostId, 6, 10);
        var empty = UnboundedPanel(unboundedId, hostId);
        var door = new Element
        {
            Id = 44, CategoryId = (int)BuiltInCategory.OST_Doors, SerializedHostId = hosted ? hostId : 999,
            BoundingBox = [4, 0, 0, 6, 1, 7],
            OwnDoorPlanSymbols = ([new DoorPlanSymbol(null, [], DetailLevel: 2)], [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0]),
        };
        var plan = new Element { Id = view, NativeRootClassName = "DBViewPlan" };
        plan.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DETAIL_LEVEL, "Detail Level",
            StorageType.Integer, viewDetail));
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Level 1", 0), plan, host, pane, post, empty, door, type },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, level]) },
        });

        var content = PlanPrinter.CollectLevel(document, level, view)!;

        Assert.Equal(resolved, content.ResolvedCurtainWalls?.Contains(hostId) == true);
    }

    [Theory]
    [InlineData(0, 9.5, 0.5, 20, true)]
    [InlineData(0, 9.5, 2, 20, false)]
    [InlineData(0, 9, 0.5, 20, false)]
    [InlineData(0, 9.85, 2, 20, true)]
    [InlineData(0.15, 9.85, 2, 20, true)]
    [InlineData(0.5, 9.85, 2, 20, false)]
    [InlineData(0, 9.5, 0.5, 50, true)]
    public void CollectLevel_CoversAHostWithACornerPostWiderThanTheWallAndTheJoinAtItsEnds(
        double paneStart, double paneEnd, double postCentre, int postHost, bool resolved)
    {
        const int level = 10, view = 30, hostId = 20, typeId = 41, unboundedId = 42;
        // A wall of 0.2 foot: the span of one wall thickness at each end belongs to the join with the next wall.
        var (host, type) = CurtainHost(hostId, typeId, "NewCurtainWallType", [40, unboundedId], widthFeet: 0.2);
        var pane = CurtainPart(40, (int)BuiltInCategory.OST_CurtainWallPanels, hostId, paneStart, paneEnd);
        // A post of 1.6 feet across stands on the line of the wall, or away from it, and belongs to this host or the
        // next wall.
        var post = new Element { Id = 43, CategoryId = (int)BuiltInCategory.OST_CurtainWallMullions, SerializedHostId = postHost };
        var geometry = ExtrudePlanRing([(9.5, postCentre - 0.8), (10.3, postCentre - 0.8),
            (10.3, postCentre + 0.8), (9.5, postCentre + 0.8)]);
        geometry.BrepSolids = [new() { IsClosed = true, FaceIndices = [.. Enumerable.Range(0, geometry.Faces.Count)] }];
        post.Geometry = geometry;
        post.BoundingBox = [9.5, postCentre - 0.8, 0, 10.3, postCentre + 0.8, 8];
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Level 1", 0), host, pane, post, UnboundedPanel(unboundedId, hostId), type },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, level]) },
        });

        var content = PlanPrinter.CollectLevel(document, level, view)!;

        Assert.Equal(resolved, content.ResolvedCurtainWalls?.Contains(hostId) == true);
    }

    [Fact]
    public void CollectLevel_ProjectsEveryTopFaceOfAMullionBelowTheCut()
    {
        const int level = 10, view = 30;
        var host = Wall(20, level, 0, 0, 10, 0);
        // A profile with a groove for the glass: two top faces at one height and the floor of the groove below them.
        static List<double[]> Strip(double from, double to, double z) =>
            [[0, from, z], [10, from, z], [10, to, z], [0, to, z]];
        var sill = new Element
        {
            Id = 40, CategoryId = (int)BuiltInCategory.OST_CurtainWallMullions, SerializedHostId = host.Id,
            BoundingBox = [0, 0, 1.8, 10, 0.5, 2],
            Geometry = new GeometryData
            {
                Faces =
                [
                    new() { PlaneSurface = true, Normal = [0, 0, 1], OuterVertices = Strip(0, 0.1, 2) },
                    new() { PlaneSurface = true, Normal = [0, 0, 1], OuterVertices = Strip(0.1, 0.2, 1.9) },
                    new() { PlaneSurface = true, Normal = [0, 0, 1], OuterVertices = Strip(0.2, 0.5, 2) },
                ],
                BrepSolids = [new() { IsClosed = true, FaceIndices = [0, 1, 2] }],
            },
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Level 1", 0), host, sill },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, level]) },
        });

        var content = PlanPrinter.CollectLevel(document, level, view)!;

        Assert.All(content.CurtainProfiles!, profile => Assert.False(profile.IsCut));
        Assert.Equal(new[] { 0.0, 0.2 },
            content.CurtainProfiles!.Select(profile => Math.Round(profile.Ring.Min(p => p.Y) / 304.8, 6)));
    }

    [Fact]
    public void CollectLevel_DrawsVisibleCurtainProfilesAtTheSavedPlanRange()
    {
        const int level = 10, view = 30;
        const int panels = (int)BuiltInCategory.OST_CurtainWallPanels;
        const int mullions = (int)BuiltInCategory.OST_CurtainWallMullions;
        var host = Wall(20, level, 0, 0, 10, 0);
        // A wall the view keeps, so the plan still has content when it hides the host.
        var other = Wall(21, level, 0, 5, 10, 5);
        var pane = Part(40, panels, 0, 8, true);
        var post = Part(41, mullions, 0, 8, true);
        var above = Part(42, panels, 5, 8, true);
        var open = Part(43, panels, 0, 8, false);
        var sill = Part(44, mullions, 0, 2, true);
        var below = Part(45, mullions, -2, -1, true);
        var info = new RevitFileInfo
        {
            Elements = { Level(level, "Level 1", 0), host, other, pane, post, above, open, sill, below },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, level]) },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [70] = (panels, -1, 2, 1, 0, -1),
                [71] = (mullions, -1, 2, 2, 0, -1),
                [72] = (mullions, -1, 1, 3, 0, -1),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.18 / 304.8, 0.25 / 304.8, 0.1 / 304.8] }, []),
        };
        var document = RvtDocument.FromInfo(info);

        var content = PlanPrinter.CollectLevel(document, level, view)!;
        Assert.Equal(3, content.CurtainProfiles!.Count);
        var projection = Assert.Single(content.CurtainProfiles!, profile => !profile.IsCut);
        Assert.Equal(mullions, projection.CategoryId);
        Assert.Equal(44 * 304.8, projection.Ring.Min(p => p.X), 6);
        var glass = Assert.Single(content.CurtainProfiles!, cut => cut.CategoryId == panels);
        Assert.True(glass.IsCut);
        Assert.Equal(4, glass.Ring.Count);
        Assert.All(glass.Ring, p => Assert.InRange(p.X / 304.8, 40, 41));
        var turned = PlanPrinter.InViewBasis(content, [0, 1, 0], [-1, 0, 0]);
        Assert.Equal(glass.Ring.Select(p => (p.Y, -p.X)),
            Assert.Single(turned.CurtainProfiles!, cut => cut.CategoryId == panels).Ring);

        var pdf = new PdfDocument();
        var page = pdf.AddPage(PdfPageSize.A1.Landscape);
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: view);
        Assert.Contains("0.5102 w", page.Content);
        Assert.Contains("0.7087 w", page.Content);
        Assert.Contains("0.2835 w", page.Content);
        Assert.Null(PlanPrinter.CollectLevel(document, level)!.CurtainProfiles);

        document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [view] = [mullions] };
        Assert.Equal(panels, Assert.Single(PlanPrinter.CollectLevel(document, level, view)!.CurtainProfiles!).CategoryId);
        document.RawData.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = [pane.Id] };
        Assert.Empty(PlanPrinter.CollectLevel(document, level, view)!.CurtainProfiles!);
        document.RawData.ViewHiddenCategories = null;
        document.RawData.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = [host.Id] };
        Assert.Empty(PlanPrinter.CollectLevel(document, level, view)!.CurtainProfiles!);

        Element Part(int id, int category, double bottom, double top, bool closed)
        {
            List<double[]> Ring(double z) => [[id, 2, z], [id + 1, 2, z], [id + 1, 2.25, z], [id, 2.25, z]];
            var lower = Ring(bottom);
            var upper = Ring(top);
            var faces = new List<GeoFace>
            {
                new() { OuterVertices = lower },
                new() { PlaneSurface = true, Normal = [0, 0, 1], OuterVertices = upper },
            };
            for (int i = 0; i < lower.Count; i++)
            {
                int next = (i + 1) % lower.Count;
                faces.Add(new GeoFace { OuterVertices = [lower[i], lower[next], upper[next], upper[i]] });
            }
            return new Element
            {
                Id = id, CategoryId = category, SerializedHostId = host.Id,
                BoundingBox = [id, 2, bottom, id + 1, 2.25, top],
                Geometry = new GeometryData
                {
                    Faces = faces, BrepSolids = [new() { IsClosed = closed, FaceIndices = [0, 1, 2, 3, 4, 5] }],
                },
            };
        }
    }

    private static (RvtDocument Document, Element Wall, Dictionary<int, (double[] Offsets, int[] LevelIds)> Ranges)
        WallWithHostedOpening()
    {
        var wall = Wall(20, 10, 0.5, 0.5, 11.5, 0.5, 1);
        wall.TypeId = 40;
        var front = Face([[0, 0, 0], [12, 0, 0], [12, 0, 8], [0, 0, 8]]);
        front.InnerVertices = [[[4, 0, 2], [7, 0, 2], [7, 0, 6], [4, 0, 6]]];
        var back = Face([[12, 1, 0], [0, 1, 0], [0, 1, 8], [12, 1, 8]]);
        back.InnerVertices = [[[7, 1, 2], [4, 1, 2], [4, 1, 6], [7, 1, 6]]];
        wall.Geometry = new GeometryData
        {
            Faces =
            [
                front, back,
                Face([[0, 1, 0], [0, 0, 0], [0, 0, 8], [0, 1, 8]]),
                Face([[12, 0, 0], [12, 1, 0], [12, 1, 8], [12, 0, 8]]),
                Face([[0, 0, 0], [0, 1, 0], [12, 1, 0], [12, 0, 0]]),
                Face([[0, 0, 8], [12, 0, 8], [12, 1, 8], [0, 1, 8]]),
                Face([[4, 0, 2], [4, 1, 2], [4, 1, 6], [4, 0, 6]]),
                Face([[7, 1, 2], [7, 0, 2], [7, 0, 6], [7, 1, 6]]),
                Face([[4, 0, 2], [7, 0, 2], [7, 1, 2], [4, 1, 2]]),
                Face([[4, 1, 6], [7, 1, 6], [7, 0, 6], [4, 0, 6]]),
            ],
        };
        var ranges = new Dictionary<int, (double[] Offsets, int[] LevelIds)> { [30] = ([4], [10]) };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(10, "Level 1", 0), wall },
            UnshadedHiddenLineViews = new HashSet<int> { 30 },
            PlanViewRanges = ranges,
        });
        return (document, wall, ranges);
        static GeoFace Face(List<double[]> vertices) => new() { OuterVertices = vertices, PlaneSurface = true };
    }

    [Fact]
    public void DrawContent_UsesTheModelWallCutWhenThePlaneCrossesTheHostedOpening()
    {
        var (document, wall, ranges) = WallWithHostedOpening();
        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, 10, 30));
        content.Gaps[wall.Id] = [(3.5 * 304.8, 6.5 * 304.8)];
        var pdf = new PdfDocument();
        PdfPage section = pdf.AddPage(PdfPageSize.A1.Landscape);
        PlanPrinter.DrawContent(section, content, 100, 20, 20, document: document, planViewId: 30,
            clipRect: (0, -100, 4000, 400));
        Assert.Contains(Line(0, 4), section.Content);
        Assert.Contains(Line(7, 12), section.Content);
        Assert.Equal(2, section.Content.Split('\n').Count(line => line.EndsWith("h f", StringComparison.Ordinal)));

        ranges[30] = ([7], [10]);
        PdfPage above = pdf.AddPage(PdfPageSize.A1.Landscape);
        PlanPrinter.DrawContent(above, content, 100, 20, 20, document: document,
            clipRect: (-100, -100, 10000, 10000), planViewId: 30);
        Assert.Contains(Line(4, 0.5), above.Content);
        Assert.Contains(Line(11.5, 7), above.Content);
        Assert.DoesNotContain(Line(0, 12), above.Content);

        string Line(double a, double b) => $"{Point(a)} m {Point(b)} l S";
        string Point(double x) => FormattableString.Invariant(
            $"{(20 + (x * 304.8 - content.MinX) / 100) * 72 / 25.4:0.####} {(20 - content.MinY / 100) * 72 / 25.4:0.####}");
    }

    [Fact]
    public void DrawContent_ClipsTheModelWallCutToTheCropRectangle()
    {
        var (document, wall, _) = WallWithHostedOpening();
        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, 10, 30));
        content.Gaps[wall.Id] = [(3.5 * 304.8, 6.5 * 304.8)];
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        const double cropRight = 3 * 304.8;

        // The crop reaches 3 ft into the first cut piece (0..4 ft) and misses the second (7..12 ft).
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: 30,
            clipRect: (0, -100, cropRight, 400));

        var fill = Assert.Single(page.Content.Split('\n'), line => line.EndsWith("h f", StringComparison.Ordinal));
        double[] xs = [.. System.Text.RegularExpressions.Regex.Matches(fill, @"([\d.]+) [\d.]+ [ml]")
            .Select(match => double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))];
        double pageRight = (20 + (cropRight - content.MinX) / 100) * 72 / 25.4;
        Assert.True(xs.Length >= 3);
        Assert.InRange(xs.Max(), pageRight - 0.01, pageRight + 0.01);
    }

    [Theory]
    [InlineData(2, false, false, true)]
    [InlineData(3, true, false, true)]
    [InlineData(2, false, true, true)]
    [InlineData(1, false, false, false)]
    public void DrawContent_ClipsWallLayersAtTheOpeningAndUsesTheSavedExterior(
        int detail, bool flipped, bool hidePattern, bool drawsLayers)
    {
        const int viewId = 30, materialId = 50, patternId = 60;
        var (model, originalWall, _) = WallWithHostedOpening();
        var wall = model.GetElement(originalWall.Id)!;
        wall.Location!.Direction = [1, 0, 0];
        wall.SerializedWallFlipped = flipped;
        var info = model.RawData;
        var view = new Element { Id = viewId };
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 1);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        info.Elements.Add(view);
        info.Elements.Add(new Element
        {
            Id = wall.TypeId,
            SerializedHostTypeLayers =
            [
                new(BitConverter.DoubleToInt64Bits(0.25), 4, -1, materialId, -1, 0, 0),
                new(0, 100, -1, -1, -1, 1, 0),
                new(BitConverter.DoubleToInt64Bits(0.75), 1, -1, -1, -1, 2, 0),
            ],
        });
        info.ViewHiddenCategories = hidePattern
            ? new Dictionary<int, HashSet<int>> { [viewId] = [(int)BuiltInCategory.OST_WallsCutPattern] } : null;
        info.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [materialId] = (patternId, -1, null) };
        info.MaterialCutPatternColors = new Dictionary<int, int> { [materialId] = 0xff0000 };
        info.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
        {
            [patternId] = ("Cut", [new(0, 0, 0.00125, 0, 0.0075, [], Target: 0, Orientation: 0)]),
        };
        var document = RvtDocument.FromInfo(info);
        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, 10, viewId));
        content.Gaps[wall.Id] = [(3.5 * 304.8, 6.5 * 304.8)];
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: viewId,
            clipRect: (2 * 304.8, 0.05 * 304.8, 10 * 304.8, 0.95 * 304.8), drawFallbackDimensions: false);

        double boundary = flipped ? 0.25 : 0.75;
        Assert.Equal(drawsLayers, HasStroke(2, 4, boundary));
        Assert.Equal(drawsLayers, HasStroke(7, 10, boundary));
        Assert.False(HasStroke(2, 10, boundary));
        const string blue = "0 0 1 RG\n";
        Assert.Equal(drawsLayers && !hidePattern, page.Content.Contains(blue, StringComparison.Ordinal));
        if (drawsLayers && !hidePattern)
        {
            double hatch = flipped ? 0.125 : 0.875;
            Assert.Contains(blue + Stroke(2, 4, hatch), page.Content);
            Assert.Contains(blue + Stroke(7, 10, hatch), page.Content);
            Assert.DoesNotContain(blue + Stroke(2, 10, hatch), page.Content);
        }

        bool HasStroke(double a, double b, double y) => page.Content.Contains(Stroke(a, b, y), StringComparison.Ordinal)
            || page.Content.Contains(Stroke(b, a, y), StringComparison.Ordinal);
        string Stroke(double a, double b, double y) => $"{Point(a, y)} m {Point(b, y)} l S";
        string Point(double x, double y) => FormattableString.Invariant(
            $"{(20 + (x * 304.8 - content.MinX) / 100) * 72 / 25.4:0.####} {(20 + (y * 304.8 - content.MinY) / 100) * 72 / 25.4:0.####}");
    }

    [SkippableFact]
    public void SampleFile_PlanElevationMarksUseTheirSavedViewsAndCrop()
    {
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("The Revit 2022 architectural sample is not available.");
        var document = RvtDocument.Open(path);
        var marks = Assert.IsAssignableFrom<IReadOnlyList<RevitFileInfo.PlanElevationMark>>(document.RawData.PlanElevationMarks);
        // Four markers open an elevation each; another four at the same places have no views.
        Assert.Equal(8, marks.Count);
        Assert.Equal(4, marks.Count(mark => mark.Arrows.Count == 0));
        Assert.All(marks, mark => Assert.True(mark.BodyId > 0));
        Assert.All(marks.SelectMany(mark => mark.Arrows), arrow =>
        {
            Assert.True(arrow.SymbolId > 0);
            Assert.NotNull(document.GetElement(arrow.ViewId)?.ViewCrop);
        });

        var sheet = Assert.Single(document.Elements, e =>
            e.LookupParameter(BuiltInParameter.SHEET_NUMBER)?.Value as string == "A102"
            && e.CategoryId == (int)BuiltInCategory.OST_Sheets);
        var views = document.Elements.Where(e => e.OwnerViewId == sheet.Id && e.ViewportViewId.HasValue)
            .Select(e => document.GetElement(e.ViewportViewId!.Value)).OfType<Element>().ToArray();
        var pdf = new PdfDocument { Font = PdfFonts.TryFind(out _) };
        foreach (string name in new[] { "Level 1", "Level 2" })
        {
            var view = Assert.Single(views, e => e.Name == name && e.RootClassName == "DBViewPlan");
            var crop = Assert.IsType<ViewCropFrame>(view.ViewCrop);
            PdfPage page = pdf.AddPage(PdfPageSize.A1.Landscape);
            PlanElevationMarks.Draw(page, document, view, crop, 100, 200, 200);
            Assert.Equal(name == "Level 1" ? 4 : 0, page.Content.Split(" h B\n").Length - 1);
            Assert.Equal(name == "Level 1" ? 8 : 0, page.Content.Split(" h S\n").Length - 1);
            if (pdf.Font != null)
                Assert.Equal(name == "Level 1" ? 12 : 0, page.Content.Split(" Tj ET\n").Length - 1);
        }
    }

    [Fact]
    public void CollectLevel_ReadsTheRoomFootprints()
    {
        var room = new Element { Id = 700, Name = "Living", CategoryId = (int)BuiltInCategory.OST_Rooms };
        Add(room, BuiltInParameter.ROOM_LEVEL_ID, StorageType.ElementId, 500);
        Add(room, BuiltInParameter.ROOM_AREA, StorageType.Double, 200.0);
        Add(room, BuiltInParameter.ROOM_NUMBER, StorageType.String, "101");
        room.SerializedSpaceBoundary = new GeometryData
        {
            Faces =
            [
                new GeoFace
                {
                    Normal = [0, 0, 1],
                    OuterVertices = [[0, 0, 0], [5, 0, 0], [5, 4, 0], [0, 4, 0]],
                },
            ],
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(500, "Level 1", 0), Wall(600, 500, 0, 0, 10, 0), room },
        });

        var content = PlanPrinter.CollectLevel(document, 500);

        Assert.NotNull(content);
        var footprint = Assert.Single(content!.Rooms);
        Assert.Equal("Living", footprint.Name);
        Assert.Equal("101", footprint.Number);
        Assert.Equal(5 * 304.8 * 4 * 304.8, Math.Abs(Area(footprint.Polygon)), 3);
    }

    [Theory]
    [InlineData("door", 2)]
    [InlineData("door-hidden", 2)]
    [InlineData("room-hidden", 1)]
    [InlineData("wall-section", 2)]
    [InlineData("pocket-section", 2)]
    [InlineData("part-of-wall", 2)]
    [InlineData("ambiguous-section", 0)]
    [InlineData("above-cut", 0)]
    [InlineData("window", 0)]
    [InlineData("no-scheme", 0)]
    public void CollectLevel_ExtendsOnlyTheSavedRoomColorToTheDoorCentre(string situation, int expected)
    {
        const int level = 1, view = 30, host = 100, door = 200, north = 300, south = 301;
        var wall = Wall(host, level, 0, 0, 10, 0, widthFeet: 1);
        wall.TypeId = 50;
        double low = situation == "above-cut" ? 6 : 0;
        var opening = new Element
        {
            Id = door,
            CategoryId = (int)(situation == "window" ? BuiltInCategory.OST_Windows : BuiltInCategory.OST_Doors),
            SerializedHostId = host,
            OwnSingleFamilyCutout = (201, host, [1, 0, 0, 0, 1, 0, 0, 0, 1, 2, -0.5, low],
                new FamilyCutLoopData([[0, 0, 0], [2, 0, 0], [2, 0, 7], [0, 0, 7]], [0, 1, 0], 0)),
            BoundingBox = [2, -0.6, low, 4.2, 0.6, low + 7],
        };
        if (situation is "wall-section" or "pocket-section" or "ambiguous-section")
        {
            opening.OwnSingleFamilyCutout = null;
            wall.OwnWallCutoutInstanceIds = [opening.Id];
            if (situation == "pocket-section") opening.BoundingBox![0] = 1;
            wall.Geometry = situation == "pocket-section"
                ? ExtrudePlanRing([(0, -0.5), (2, -0.5), (2, -0.2), (1, -0.2),
                    (1, 0.2), (2, 0.2), (2, 0.5), (0, 0.5)])
                : ExtrudePlanRing([(0, -0.5), (2, -0.5), (2, 0.5), (0, 0.5)]);
            wall.Geometry.Faces.AddRange(ExtrudePlanRing([(4, -0.5), (10, -0.5), (10, 0.5), (4, 0.5)]).Faces);
            if (situation == "ambiguous-section")
                wall.Geometry.Faces.AddRange(ExtrudePlanRing([(2.9, -0.5), (3.1, -0.5), (3.1, 0.5), (2.9, 0.5)]).Faces);
        }

        double northStart = situation == "part-of-wall" ? 3 : 0;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(level, "Level", 0), new Element { Id = view }, wall, opening,
                Room(north, "North", [[northStart, 0.5, 0], [10, 0.5, 0], [10, 4, 0], [northStart, 4, 0]]),
                Room(south, "South", [[0, -0.5, 0], [10, -0.5, 0], [10, -4, 0], [0, -4, 0]])],
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 12, 0], [level, level, level]) },
            ViewHiddenElements = new Dictionary<int, HashSet<int>>
                { [view] = situation == "door-hidden" ? [door] : situation == "room-hidden" ? [south] : [] },
            ViewRoomColors = situation == "no-scheme" ? null : new Dictionary<int, IReadOnlyDictionary<string, uint>>
                { [view] = new Dictionary<string, uint> { ["North"] = 0xff0000, ["South"] = 0xff } },
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, level, view));
        Assert.Equal(expected, content.RoomColorOutlines?.Count ?? 0);
        Assert.All(content.Rooms, room => Assert.DoesNotContain(room.Polygon, point => point.Y == 0));
        if (expected == 0) return;
        var rotated = PlanPrinter.InViewBasis(content, [0, 1, 0], [-1, 0, 0]);
        foreach (var (index, ring) in content.RoomColorOutlines!)
        {
            double start = situation == "pocket-section" ? 1 : situation == "part-of-wall" && content.Rooms[index].Name == "North" ? 3 : 2;
            Assert.Equal([(start * 304.8, 0), (4 * 304.8, 0)], ring.Where(p => p.Y == 0).ToArray());
            Assert.Equal([(0, -start * 304.8), (0, -4 * 304.8)],
                rotated.RoomColorOutlines![index].Where(p => p.X == 0 && p.Y < 0).ToArray());
        }

        static Element Room(int id, string name, List<double[]> polygon)
        {
            var room = new Element
            {
                Id = id, Name = name, CategoryId = (int)BuiltInCategory.OST_Rooms,
                SerializedSpaceBoundary = new GeometryData { Faces = [new GeoFace { Normal = [0, 0, 1], OuterVertices = polygon }] },
            };
            Add(room, BuiltInParameter.ROOM_LEVEL_ID, StorageType.ElementId, level);
            return room;
        }
    }


    [Fact]
    public void CollectLevel_ReadsTheFurnitureOutlines()
    {
        var table = new Element { Id = 800, Name = "Table", CategoryId = (int)BuiltInCategory.OST_Furniture };
        Add(table, BuiltInParameter.LEVEL_PARAM, StorageType.ElementId, 500);
        table.Geometry = new GeometryData
        {
            Faces =
            [
                new GeoFace
                {
                    Normal = [0, 0, 1],
                    OuterVertices = [[0, 0, 2], [1, 0, 2], [1, 1, 2], [0, 1, 2]],
                },
            ],
        };
        var stair = new Element { Id = 801, Name = "Stair", CategoryId = (int)BuiltInCategory.OST_Stairs };
        Add(stair, BuiltInParameter.LEVEL_PARAM, StorageType.ElementId, 500);
        stair.Geometry = new GeometryData
        {
            Faces =
            [
                new GeoFace
                {
                    Normal = [0, 0, 1],
                    OuterVertices = [[3, 0, 1], [4, 0, 1], [4, 1, 1], [3, 1, 1]],
                },
            ],
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(500, "Level 1", 0), Wall(600, 500, 0, 0, 10, 0), table, stair },
        });

        var content = PlanPrinter.CollectLevel(document, 500);

        Assert.NotNull(content);
        // Furniture is a silhouette now (the union of its faces), the stair keeps its face outline.
        Assert.Single(content!.Furniture);
        Assert.NotNull(content.FurnitureLines);
        Assert.NotEmpty(content.FurnitureLines!);
        Assert.All(content.FurnitureLines!, line =>
        {
            Assert.InRange(Math.Min(line.X1, line.X2), 0, 310);
            Assert.InRange(Math.Max(line.X1, line.X2), 0, 310);
            Assert.InRange(Math.Min(line.Y1, line.Y2), 0, 310);
            Assert.InRange(Math.Max(line.Y1, line.Y2), 0, 310);
        });
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void CollectLevel_HiddenStairsDrawNoTreadOutline(bool hidden, bool categoryHidden, bool drawn)
    {
        const int view = 700, stairId = 801;
        var stair = new Element
        {
            Id = stairId, CategoryId = (int)BuiltInCategory.OST_Stairs,
            Geometry = new GeometryData
            {
                Faces = [new GeoFace { Normal = [0, 0, 1], OuterVertices = [[3, 0, 1], [4, 0, 1], [4, 1, 1], [3, 1, 1]] }],
            },
        };
        Add(stair, BuiltInParameter.LEVEL_PARAM, StorageType.ElementId, 500);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(500, "Level 1", 0), Wall(600, 500, 0, 0, 10, 0), stair },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = hidden ? [stairId] : [] },
            ViewHiddenCategories = new Dictionary<int, HashSet<int>>
                { [view] = categoryHidden ? [(int)BuiltInCategory.OST_Stairs] : [] },
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, 500, view));

        Assert.Equal(drawn, content.StairLines is { Count: > 0 });
    }

    [Theory]
    [InlineData(false, false, false, false, true)]
    [InlineData(true, false, false, false, false)]
    [InlineData(false, true, false, false, false)]
    [InlineData(false, false, true, false, false)]
    [InlineData(false, false, false, true, false)]
    public void CollectLevel_HiddenRailingsDrawNoTopRailOutlineOrMask(
        bool railHidden, bool railCategoryHidden, bool ownerHidden, bool ownerCategoryHidden, bool drawn)
    {
        const int view = 700, railId = 810, ownerId = 811;
        var rail = new Element
        {
            Id = railId, CategoryId = (int)BuiltInCategory.OST_RailingTopRail, SerializedOwningElementId = ownerId,
            NativeRootClassName = "TopRail",
            Geometry = new GeometryData
            {
                Faces = [new GeoFace { PlaneSurface = true, Normal = [0, 0, 1],
                    OuterVertices = [[3, 0, 3], [5, 0, 3], [5, 0.5, 3], [3, 0.5, 3]] }],
            },
        };
        Add(rail, BuiltInParameter.LEVEL_PARAM, StorageType.ElementId, 500);
        var owner = new Element { Id = ownerId, CategoryId = (int)BuiltInCategory.OST_StairsRailing };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(500, "Level 1", 0), Wall(600, 500, 0, 0, 10, 0), rail, owner },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [500, 500, 500]) },
            OpaquePlanViews = new HashSet<int> { view },
            ViewHiddenElements = new Dictionary<int, HashSet<int>>
                { [view] = [.. (railHidden ? [railId] : Array.Empty<int>()), .. (ownerHidden ? [ownerId] : Array.Empty<int>())] },
            ViewHiddenCategories = new Dictionary<int, HashSet<int>>
            {
                [view] =
                [
                    .. railCategoryHidden ? [(int)BuiltInCategory.OST_RailingTopRail] : Array.Empty<int>(),
                    .. ownerCategoryHidden ? [(int)BuiltInCategory.OST_StairsRailing] : Array.Empty<int>(),
                ],
            },
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, 500, view));

        Assert.Equal(drawn, content.RailLines is { Count: > 0 });
        Assert.Equal(drawn, content.RailFillRings is { Count: 1 });
        if (drawn)
        {
            var rotated = PlanPrinter.InViewBasis(content, [0, 1, 0], [-1, 0, 0]);
            var ring = Assert.Single(rotated.RailFillRings!);
            Assert.Equal(4, ring.Count);
            Assert.All(ring, p =>
            {
                Assert.InRange(p.X, 0, 0.5 * 304.8);
                Assert.InRange(p.Y, -5 * 304.8, -3 * 304.8);
            });
        }
    }

    // A flight that arrives on level 500 from below, with a stair path in the view and a top rail on its railing.
    [Theory]
    [InlineData(false, false, false, false, false, true)]
    [InlineData(true, false, false, false, false, false)]
    [InlineData(false, true, false, false, false, false)]
    [InlineData(false, false, true, false, false, false)]
    [InlineData(false, false, false, true, false, false)]
    [InlineData(false, false, false, false, true, false)]
    public void CollectLevel_HiddenRailingDropsItsTopRailFromAProjectedStair(
        bool railHidden, bool railCategoryHidden, bool ownerHidden, bool ownerCategoryHidden, bool stairHidden, bool drawn)
    {
        const int view = 700, stairId = 801, runId = 802, railId = 810, ownerId = 811, railStyle = 73;
        var treads = new[] { new TfBlockDeserializer.StairPlanLine(0, 0, 0, 1, -3), new(3, 0, 3, 1, 3) };
        var plan = new TfBlockDeserializer.StairPlanInput(treads, [new(0, 0, 3, 0, 0)], [new(0, 1, 3, 1, 0)], []);
        var run = new Element
        {
            Id = runId,
            SerializedStairRunInput = new TfBlockDeserializer.StairRunInput(runId, stairId,
                TfBlockDeserializer.StairRunStyle.Sketched, [], new TfBlockDeserializer.StairRunNumbers(-3, 3, 3, 0, 0, 1, 0), plan),
        };
        var stair = new Element
        {
            Id = stairId, CategoryId = (int)BuiltInCategory.OST_Stairs,
            SerializedStairCore = [new StairComponentSource.CoreComponent(runId, 3708)],
        };
        Add(stair, BuiltInParameter.STAIRS_TOP_LEVEL_PARAM, StorageType.ElementId, 500);
        Add(stair, BuiltInParameter.STAIRS_BASE_LEVEL_PARAM, StorageType.ElementId, 499);
        var rail = new Element
        {
            Id = railId, CategoryId = (int)BuiltInCategory.OST_RailingTopRail, NativeRootClassName = "TopRail",
            SerializedOwningElementId = ownerId, BoundingBox = [1, 0, 2.9, 2, 0.5, 3],
            Geometry = new GeometryData
            {
                Faces = [new GeoFace { Normal = [0, 0, 1], OuterVertices = [[1, 0, 3], [2, 0, 3], [2, 0.5, 3], [1, 0.5, 3]] }],
            },
        };
        var owner = new Element { Id = ownerId, CategoryId = (int)BuiltInCategory.OST_StairsRailing, SerializedRailingStairHostId = stairId };
        var info = new RevitFileInfo
        {
            Elements = { Level(500, "Main", 0), Level(499, "Lower", -3), Wall(600, 500, 0, 0, 10, 0), stair, run, rail, owner },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [500, 500, 500]) },
            OpaquePlanViews = new HashSet<int> { view },
            PlanStairPaths = new Dictionary<int, List<RevitFileInfo.PlanStairPath>>
                { [view] = [new(900, stairId, 0.1, 0.5, null, 0, 0, 0, false)] },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [71] = ((int)BuiltInCategory.OST_StairsOutlines, -1, 1, 1, 0, -1),
                [72] = ((int)BuiltInCategory.OST_StairsNosingLines, -1, 1, 1, 0, -1),
                [railStyle] = ((int)BuiltInCategory.OST_RailingTopRail, -1, 1, 1, 0, -1),
            },
            ViewHiddenElements = new Dictionary<int, HashSet<int>>
            {
                [view] = [.. railHidden ? [railId] : Array.Empty<int>(), .. ownerHidden ? [ownerId] : Array.Empty<int>(),
                    .. stairHidden ? [stairId] : Array.Empty<int>()],
            },
            ViewHiddenCategories = new Dictionary<int, HashSet<int>>
            {
                [view] = [.. railCategoryHidden ? [(int)BuiltInCategory.OST_RailingTopRail] : Array.Empty<int>(),
                    .. ownerCategoryHidden ? [(int)BuiltInCategory.OST_StairsRailing] : Array.Empty<int>()],
            },
        };

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(RvtDocument.FromInfo(info), 500, view));

        // Without the stair being hidden the flight draws its outlines and nosings either way; the rail of the hidden
        // railing is the part that goes.
        Assert.Equal(!stairHidden, content.FixtureLines is { Count: > 0 });
        Assert.Equal(drawn, content.FixtureLines?.Any(line => line.StyleId == railStyle) == true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CollectLevel_MasksDescendingStairWithTheVisibleArrivalFloor(bool hideFloor)
    {
        const int level = 500, view = 700, stairId = 801, runId = 802, floorId = 810;
        const int outlineStyle = 71, treadStyle = 72;
        const double mm = 304.8;
        TfBlockDeserializer.StairPlanLine[] treads =
            [new(0, 0, 0, 1, -3), new(1, 0, 1, 1, -1), new(2, 0, 2, 1, 1), new(3, 0, 3, 1, 3)];
        var run = new Element
        {
            Id = runId,
            SerializedStairRunInput = new TfBlockDeserializer.StairRunInput(runId, stairId,
                TfBlockDeserializer.StairRunStyle.Sketched, [],
                new TfBlockDeserializer.StairRunNumbers(-3, 3, 1, 0, 3, 1, 0),
                new TfBlockDeserializer.StairPlanInput(treads, [new(0, 0, 3, 0, 0)], [new(0, 1, 3, 1, 0)], [])),
        };
        var stair = new Element
        {
            Id = stairId, CategoryId = (int)BuiltInCategory.OST_Stairs,
            SerializedStairCore = [new(runId, 3708)],
        };
        Add(stair, BuiltInParameter.STAIRS_TOP_LEVEL_PARAM, StorageType.ElementId, level);
        Add(stair, BuiltInParameter.STAIRS_BASE_LEVEL_PARAM, StorageType.ElementId, 499);
        var floor = new Element
        {
            Id = floorId, CategoryId = (int)BuiltInCategory.OST_Floors,
            Geometry = new GeometryData
            {
                Faces = [new GeoFace
                {
                    PlaneSurface = true, Normal = [0, 0, 1],
                    OuterVertices = [[-1, -1, 1], [1.5, -1, 1], [1.5, 2, 1], [-1, 2, 1]],
                    InnerVertices = [[[-0.5, 0.25, 1], [-0.5, 0.75, 1], [0.5, 0.75, 1], [0.5, 0.25, 1]]],
                }],
            },
        };
        var info = new RevitFileInfo
        {
            Elements = { Level(level, "Upper", 1), Level(499, "Lower", -3), Wall(600, level, 0, -2, 10, -2),
                stair, run, floor },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, level]) },
            OpaquePlanViews = new HashSet<int> { view },
            PlanStairPaths = new Dictionary<int, List<RevitFileInfo.PlanStairPath>>
                { [view] = [new(900, stairId, 0.1, 0.5, null, 0, 0, 0, false)] },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = hideFloor ? [floorId] : [] },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [outlineStyle] = ((int)BuiltInCategory.OST_StairsOutlines, -1, 1, 1, 0, -1),
                [treadStyle] = ((int)BuiltInCategory.OST_StairsNosingLines, -1, 1, 1, 0, -1),
            },
        };

        var content = PlanPrinter.CollectLevel(RvtDocument.FromInfo(info), level, view)!;
        var strokes = content.FixtureLines!;
        var lowerNosing = Assert.Single(strokes, line => line.StyleId == treadStyle && line.X1 == 0);
        Assert.Equal((hideFloor ? 0 : 0.25) * mm, lowerNosing.Y1, 6);
        Assert.Equal((hideFloor ? 1 : 0.75) * mm, lowerNosing.Y2, 6);
        Assert.Equal(hideFloor, strokes.Any(line => line.StyleId == treadStyle && line.X1 == mm));
        Assert.Contains(strokes, line => line.StyleId == treadStyle && line.X1 == 2 * mm && line.Y2 == mm);
        Assert.All(strokes.Where(line => line.StyleId == outlineStyle),
            line => Assert.Equal((hideFloor ? 0 : 1.5) * mm, line.X1, 6));
        if (hideFloor) Assert.Null(content.FloorClippedStairFills);
        else Assert.Equal(2, Assert.Single(Assert.Single(content.FloorClippedStairFills!).Covers).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CollectLevel_UsesSavedTreadsAndLandingForAnArrivingStairWithOneRun(bool hideRail)
    {
        const int level = 500, view = 700, stairId = 801, runId = 802, landingId = 803;
        const int outlineStyle = 71, treadStyle = 72, railStyle = 73, riserStyle = 74, railId = 810, ownerId = 811;
        var stair = new Element
        {
            Id = stairId, CategoryId = (int)BuiltInCategory.OST_Stairs,
            SerializedStairCore = [new(runId, 3708), new(landingId, 3686)],
        };
        Add(stair, BuiltInParameter.STAIRS_BASE_LEVEL_PARAM, StorageType.ElementId, 499);
        Add(stair, BuiltInParameter.STAIRS_TOP_LEVEL_PARAM, StorageType.ElementId, level);
        var run = new Element
        {
            Id = runId,
            SerializedStairRunInput = new(runId, stairId, TfBlockDeserializer.StairRunStyle.Straight, [],
                new(8, 10, 4, 0, 2, 1, 0),
                new([new(0, 0, 4, 0, 9), new(0, 1, 4, 1, 10), new(0, 2, 4, 2, 11)],
                    [new(0, 0, 0, 2, 0)], [new(4, 0, 4, 2, 0)], [])),
        };
        var sketch = new Element
        {
            Id = 804, NativeRootClassName = "VarSketch", SerializedOwningElementId = landingId,
            SketchLoops = [[[0, 2, 10], [4, 2, 10], [4, 5, 10], [0, 5, 10], [0, 2, 10]]],
        };
        var owner = new Element { Id = ownerId, CategoryId = (int)BuiltInCategory.OST_StairsRailing, SerializedRailingStairHostId = stairId };
        var rail = new Element
        {
            Id = railId, CategoryId = (int)BuiltInCategory.OST_RailingTopRail, NativeRootClassName = "TopRail",
            SerializedOwningElementId = ownerId, BoundingBox = [-0.1, 0, 11, 0.25, 2, 13],
            Geometry = new GeometryData
            {
                Faces = [new GeoFace { Normal = [0, -0.7071, 0.7071],
                    OuterVertices = [[-0.1, 0, 11], [0.25, 0, 11], [0.25, 2, 13], [-0.1, 2, 13]] }],
            },
        };
        var info = new RevitFileInfo
        {
            Elements = { Level(level, "Upper", 10), Level(499, "Lower", 8), Wall(600, level, 0, 0, 10, 0), stair, run, sketch, rail, owner },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, level]) },
            OpaquePlanViews = new HashSet<int> { view },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = hideRail ? [ownerId] : [] },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [outlineStyle] = ((int)BuiltInCategory.OST_StairsOutlines, -1, 1, 1, 0, -1),
                [treadStyle] = ((int)BuiltInCategory.OST_StairsNosingLines, -1, 1, 1, 0, -1),
                [railStyle] = ((int)BuiltInCategory.OST_RailingTopRail, -1, 1, 1, 0, -1),
                [riserStyle] = ((int)BuiltInCategory.OST_StairsRiserLines, -1, 1, 1, 0, 19),
            },
        };

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(RvtDocument.FromInfo(info), level, view));
        var lines = Assert.IsType<List<(double X1, double Y1, double X2, double Y2, int StyleId)>>(content.FixtureLines);
        var tread = Assert.Single(lines, line => line.StyleId == treadStyle);
        Assert.Equal(hideRail ? 0 : 0.25 * 304.8, tread.X1, 5);
        Assert.Equal(4 * 304.8, tread.X2, 5);
        Assert.Equal(304.8, tread.Y1, 5);
        Assert.Contains(lines, line => line == (tread.X1, tread.Y1, tread.X2, tread.Y2, riserStyle));
        Assert.Single(lines, line => line.StyleId == outlineStyle && line.Y1 == 2 * 304.8 && line.Y1 == line.Y2);
        Assert.Contains(lines, line => line.StyleId == outlineStyle && line.Y1 == 5 * 304.8 && line.Y1 == line.Y2);
        Assert.Equal(hideRail ? 0 : 2, lines.Count(line => line.StyleId == railStyle));
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Furniture, -4, false, 4, true)]
    [InlineData(BuiltInCategory.OST_Furniture, 500, false, 4, false)]
    [InlineData(BuiltInCategory.OST_Furniture, -4, true, 4, false)]
    [InlineData(BuiltInCategory.OST_Furniture, -4, false, 4, false, true)]
    [InlineData(BuiltInCategory.OST_GenericModel, -4, false, 4, true)]
    [InlineData(BuiltInCategory.OST_GenericModel, -4, false, -1.5, false)]
    [InlineData(BuiltInCategory.OST_GenericModel, -4, true, 4, false)]
    public void CollectLevel_FurnitureFollowsTheSavedViewRangeAndHiddenElements(
        BuiltInCategory category, int bottom, bool hidden, double cut, bool expected, bool categoryHidden = false)
    {
        const int view = 700, fixture = 800;
        var table = new Element
        {
            Id = fixture, CategoryId = (int)category, NativeRootClassName = "FamilyInstance",
            BoundingBox = [0, 0, -2, 1, 1, -1],
            Geometry = new GeometryData
            {
                Faces =
                [
                    new GeoFace
                    {
                        Normal = [0, 0, 1],
                        OuterVertices = [[0, 0, -1], [1, 0, -1], [1, 1, -1], [0, 1, -1]],
                        InnerVertices = [[[0.25, 0.25, -1], [0.75, 0.25, -1], [0.75, 0.75, -1], [0.25, 0.75, -1]]],
                    },
                ],
            },
        };
        Add(table, BuiltInParameter.LEVEL_PARAM, StorageType.ElementId, 501);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(500, "Main", 0), Level(501, "Lower", -2), Wall(600, 500, 0, 0, 10, 0), table },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([cut, 8, 0, 0, 0], [500, 500, bottom, bottom, -1]) },
            OpaquePlanViews = new HashSet<int> { view },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = hidden ? [fixture] : [] },
            ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [view] = categoryHidden ? [(int)category] : [] },
        });

        var content = PlanPrinter.CollectLevel(document, 500, view);

        Assert.NotNull(content);
        Assert.Equal(expected, content.FurnitureLines is { Count: > 0 });
        Assert.Equal(expected ? 2 : 0, content.FurnitureFillRings!.Count);
        if (expected)
        {
            var hole = content.FurnitureFillRings[1];
            Assert.True(hole.Zip(hole.Skip(1).Append(hole[0]), (a, b) => a.X * b.Y - a.Y * b.X).Sum() < 0);
        }
    }

    [Theory]
    [InlineData(-4, true, false, true, true)]
    [InlineData(500, true, false, true, false)]
    [InlineData(-4, false, false, false, false)]
    [InlineData(-4, true, true, false, false)]
    public void CollectLevel_ClipsClosedGenericModelToTheSavedPlanRange(
        int bottom, bool closed, bool hidden, bool expectedCut, bool expectedProjection)
    {
        const int level = 500, view = 700, fixture = 800;
        var geometry = new GeometryData { BrepSolids = [] };
        AddBox(0, 4, -2, -1, true);
        AddBox(1, 3, -1.5, 8, closed);
        var instance = new Element
        {
            Id = fixture, CategoryId = (int)BuiltInCategory.OST_GenericModel, NativeRootClassName = "FamilyInstance",
            BoundingBox = [0, 0, -2, 4, 4, 8], Geometry = geometry,
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Main", 0), Wall(600, level, 0, 0, 10, 0), instance },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, bottom]) },
            OpaquePlanViews = new HashSet<int> { view },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = hidden ? [fixture] : [] },
        });

        var content = PlanPrinter.CollectLevel(document, level, view)!;
        var lines = content.GenericModelLines ?? [];
        Assert.Equal(expectedCut ? 4 : 0, lines.Count(line => line.Cut));
        Assert.Equal(expectedProjection ? 4 : 0, lines.Count(line => !line.Cut));
        Assert.Equal(expectedProjection, content.FurnitureFillRings!.Any(ring => ring.Any(point => point.X == 0)));
        Assert.Equal(expectedCut, content.FurnitureFillRings!.Count > 0);
        if (expectedCut)
        {
            Assert.All(lines.Where(line => line.Cut), line =>
            {
                Assert.InRange(line.X1, 304.8, 914.4 + 1e-8);
                Assert.InRange(line.Y1, 304.8, 914.4 + 1e-8);
            });
            var rotated = PlanPrinter.InViewBasis(content, [0, 1, 0], [-1, 0, 0]).GenericModelLines!;
            Assert.Equal(lines.Select(line => (line.Y1, -line.X1, line.Y2, -line.X2, line.Cut)), rotated);
        }

        void AddBox(double min, double max, double low, double high, bool isClosed)
        {
            List<double[]> baseRing = [[min, min, low], [max, min, low], [max, max, low], [min, max, low]];
            var topRing = baseRing.Select(point => new[] { point[0], point[1], high }).ToList();
            int first = geometry.Faces.Count;
            geometry.Faces.Add(new GeoFace { OuterVertices = baseRing.AsEnumerable().Reverse().ToList() });
            geometry.Faces.Add(new GeoFace { OuterVertices = topRing });
            for (int i = 0; i < 4; i++)
            {
                int next = (i + 1) % 4;
                geometry.Faces.Add(new GeoFace { OuterVertices = [baseRing[i], baseRing[next], topRing[next], topRing[i]] });
            }
            geometry.BrepSolids!.Add(new GeoBrepSolid { FaceIndices = Enumerable.Range(first, 6).ToList(), IsClosed = isClosed });
        }
    }

    [Theory]
    [InlineData(0, true, true, null, 0)]
    [InlineData(0.075, true, true, null, 0)]
    [InlineData(0.2, true, false, null, 0)]
    [InlineData(0, false, false, null, 0)]
    [InlineData(0, true, true, 0.75, 4)]
    [InlineData(0, true, true, 0.25, 3)]
    public void CollectLevel_CutsHollowGenericModelAndProjectsTheVisibleCavity(
        double gapMillimetres, bool closed, bool expected, double? cavityLeft, int projectedEdges)
    {
        const int level = 500, view = 700;
        const double millimetresPerFoot = 304.8;
        var outer = Ring(0, 2, -1);
        var innerTop = Ring(0.5, 1.5, 6);
        List<double[]> innerBottom = cavityLeft is double left
            ? [[left, 0.75, 1], [1.25, 0.75, 1], [1.25, 1.25, 1], [left, 1.25, 1]]
            : Ring(0.5, 1.5, -1);
        var geometry = new GeometryData { BrepSolids = [] };
        geometry.Faces.Add(new GeoFace { OuterVertices = outer, InnerVertices = cavityLeft.HasValue ? null : [innerBottom] });
        geometry.Faces.Add(new GeoFace { OuterVertices = Ring(0, 2, 6), InnerVertices = [innerTop] });
        if (cavityLeft.HasValue)
            geometry.Faces.Add(new GeoFace { PlaneSurface = true, Normal = [0, 0, 1], OuterVertices = innerBottom });
        AddSides(outer, Ring(0, 2, 6), gapMillimetres / millimetresPerFoot);
        AddSides(innerBottom, innerTop, 0);
        geometry.BrepSolids!.Add(new GeoBrepSolid
        {
            FaceIndices = Enumerable.Range(0, geometry.Faces.Count).ToList(), IsClosed = closed,
        });
        var instance = new Element
        {
            Id = 800, CategoryId = (int)BuiltInCategory.OST_GenericModel, NativeRootClassName = "FamilyInstance",
            BoundingBox = [0, 0, -1, 2, 2, 6], Geometry = geometry,
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Main", 0), Wall(600, level, 0, 0, 10, 0), instance },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, level]) },
            OpaquePlanViews = new HashSet<int> { view },
        });

        var content = PlanPrinter.CollectLevel(document, level, view)!;
        var lines = content.GenericModelLines ?? [];
        Assert.Equal(expected ? 8 : 0, lines.Count(line => line.Cut));
        var projection = lines.Where(line => !line.Cut
            && (!cavityLeft.HasValue || OnCavityFloor(line.X1, line.Y1) && OnCavityFloor(line.X2, line.Y2))).ToList();
        Assert.Equal(projectedEdges, projection.Count);
        Assert.Equal(expected, content.FurnitureFillRings!.Any(ring =>
            PlanPrinter.PointInPolygon(0.33 * millimetresPerFoot, 0.52 * millimetresPerFoot, ring)));
        if (!cavityLeft.HasValue)
            Assert.DoesNotContain(content.FurnitureFillRings!, ring =>
                PlanPrinter.PointInPolygon(1.13 * millimetresPerFoot, 1.27 * millimetresPerFoot, ring));
        if (expected && !cavityLeft.HasValue)
            Assert.Contains(lines, line => line.Cut && line.X1 == 0.5 * millimetresPerFoot
                && line.X2 == 0.5 * millimetresPerFoot);
        if (cavityLeft == 0.25)
            Assert.All(projection, line =>
            {
                Assert.True(line.X1 >= 0.4 * millimetresPerFoot - 1e-8);
                Assert.True(line.X2 >= 0.4 * millimetresPerFoot - 1e-8);
            });

        bool OnCavityFloor(double x, double y) =>
            x >= cavityLeft.GetValueOrDefault() * millimetresPerFoot - 1e-8 && x <= 1.25 * millimetresPerFoot + 1e-8
            && y >= 0.75 * millimetresPerFoot - 1e-8 && y <= 1.25 * millimetresPerFoot + 1e-8;

        static List<double[]> Ring(double min, double max, double z) =>
            [[min, min, z], [max, min, z], [max, max, z], [min, max, z]];
        void AddSides(List<double[]> low, List<double[]> high, double gap)
        {
            for (int i = 0; i < low.Count; i++)
            {
                int next = (i + 1) % low.Count;
                var b = low[next];
                var c = high[next];
                if (i == 0)
                {
                    b = [b[0] + gap, b[1], b[2]];
                    c = [c[0] + gap, c[1], c[2]];
                }
                geometry.Faces.Add(new GeoFace
                {
                    OuterVertices = [low[i], b, c, high[i]],
                });
            }
        }
    }

    [Theory]
    [InlineData(6.5, false, false, false)]
    [InlineData(7.5, false, false, true)]
    [InlineData(10.0, false, false, true)]
    [InlineData(7.5, true, false, false)]
    [InlineData(7.5, false, true, false)]
    public void CollectLevel_ProjectsTheFullGenericModelWhenTheTopPlaneAdmitsIt(double top, bool hidden,
        bool excluded, bool expected)
    {
        const int level = 500, view = 700, fixture = 800;
        var instance = new Element
        {
            Id = fixture, CategoryId = (int)BuiltInCategory.OST_GenericModel, NativeRootClassName = "FamilyInstance",
            BoundingBox = [1, 1, 7, 4, 2, 9],
            Geometry = new GeometryData
            {
                Faces =
                [
                    new GeoFace { ExcludedFromTopPlan = excluded, OuterVertices = [[1, 1, 7], [2, 1, 7], [2, 2, 7], [1, 2, 7]] },
                    new GeoFace { ExcludedFromTopPlan = excluded, OuterVertices = [[2, 1, 9], [4, 1, 9], [4, 2, 9], [2, 2, 9]] },
                ],
            },
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Main", 0), instance },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, top, 0], [level, level, level]) },
            OpaquePlanViews = new HashSet<int> { view },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = hidden ? [fixture] : [] },
        });

        var content = PlanPrinter.CollectLevel(document, level, view);
        if (!expected)
        {
            Assert.Null(content);
            return;
        }

        Assert.NotNull(content);
        var lines = Assert.IsType<List<(double X1, double Y1, double X2, double Y2, bool Cut)>>(content.GenericModelLines);
        Assert.All(lines, line => Assert.False(line.Cut));
        Assert.Contains(lines, line => Math.Max(line.X1, line.X2) > 3.5 * 304.8);
        Assert.Equal(2, content.FurnitureFillRings!.Count);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void CollectLevel_RespectsFurnitureTopVisibilityInAnOpaquePlan(bool opaque, bool allExcluded)
    {
        const int view = 700;
        var furniture = new Element
        {
            Id = 800,
            CategoryId = (int)BuiltInCategory.OST_Furniture,
            BoundingBox = [1, 1, 0, 7, 4, 3],
            Geometry = new GeometryData
            {
                Faces =
                [
                    new GeoFace
                    {
                        OuterVertices = [[1, 1, 3], [4, 1, 3], [4, 4, 3], [1, 4, 3]],
                        ExcludedFromTopPlan = allExcluded,
                    },
                    new GeoFace
                    {
                        OuterVertices = [[2, 2, 0], [7, 2, 0], [7, 3, 0], [2, 3, 0]],
                        ExcludedFromTopPlan = true,
                    },
                ],
            },
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(500, "Main", 0), Wall(600, 500, 0, 0, 10, 0), furniture },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [500, 500, 500]) },
            OpaquePlanViews = opaque ? new HashSet<int> { view } : null,
        });

        var content = PlanPrinter.CollectLevel(document, 500, view)!;
        Assert.NotEmpty(content.FurnitureLines!);
        Assert.Equal(!opaque || allExcluded, content.FurnitureLines!.Any(line => line.X1 > 1500 || line.X2 > 1500));
        Assert.Equal(opaque ? (allExcluded ? 2 : 1) : 0, content.FurnitureFillRings!.Count);
        Assert.Equal(2, furniture.Geometry!.Faces.Count);
    }

    [Fact]
    public void CollectLevel_ProjectsFloorFaceAndOpeningWhenTheSketchIsMissing()
    {
        const int level = 500, view = 700;
        var floor = Floor(800, 0);
        var outOfRange = Floor(801, -2);
        var hidden = Floor(802, 0);
        var withSketch = Floor(803, 0);
        withSketch.SketchLoops = [[[12, 0, 0], [15, 0, 0], [15, 4, 0], [12, 4, 0]]];
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Main", 0), floor, outOfRange, hidden, withSketch },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, -1], [level, level, level]) },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = [hidden.Id] },
        });

        var content = PlanPrinter.CollectLevel(document, level, view)!;

        Assert.Single(content.FloorLoops);
        const double threeFeet = 3 * 304.8;
        Assert.Collection(content.ProjectedFloorOutlines!,
            outer => Assert.Equal(new[] { (0d, 0d), (3048d, 0d), (3048d, 3048d), (0d, 3048d) }, outer),
            hole => Assert.Equal(new[] { (609.6, 609.6), (609.6, threeFeet),
                (threeFeet, threeFeet), (threeFeet, 609.6) }, hole));

        static Element Floor(int id, double z)
        {
            var floor = new Element
            {
                Id = id, CategoryId = (int)BuiltInCategory.OST_Floors,
                Geometry = new() { Faces = [new GeoFace
                    {
                        PlaneSurface = true, Normal = [0, 0, 1],
                        OuterVertices = [[0, 0, z], [10, 0, z], [10, 10, z], [0, 10, z]],
                        InnerVertices = [[[2, 2, z], [2, 3, z], [3, 3, z], [3, 2, z]]],
                    }] },
            };
            Add(floor, BuiltInParameter.LEVEL_PARAM, StorageType.ElementId, level);
            return floor;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CollectLevel_ClipsTheJointBetweenTwoLowerFloorsAgainstTheUpperFloor(bool hideSecondFloor)
    {
        const int level = 500, lower = 501, viewId = 700;
        var view = new Element { Id = viewId };
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 1);
        var first = Floor(801, lower, -2, 0, 0, 10, 4);
        var second = Floor(802, lower, -2, 2, 4, 8, 8);
        var cover = Floor(803, level, 0, 4, 3, 6, 5);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Main", 0), Level(lower, "Lower", -2), Wall(600, level, -2, -2, 12, -2),
                view, first, second, cover },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 8, 0], [level, level, lower]) },
            UnshadedHiddenLineViews = new HashSet<int> { viewId },
            ViewHiddenElements = hideSecondFloor ? new Dictionary<int, HashSet<int>> { [viewId] = [second.Id] } : null,
        });

        var joints = PlanPrinter.CollectLevel(document, level, viewId)!.OtherLevelFloorJoints!;
        if (hideSecondFloor)
        {
            Assert.Empty(joints);
            return;
        }
        Assert.Collection(joints.OrderBy(edge => edge.X1),
            edge => AssertSpan(edge, 2, 4),
            edge => AssertSpan(edge, 6, 8));

        static void AssertSpan(ElevationPrinter.CollectedEdge edge, double start, double end)
        {
            Assert.Equal(start * 304.8, edge.X1, 6);
            Assert.Equal(end * 304.8, edge.X2, 6);
            Assert.Equal(4 * 304.8, edge.Y1, 6);
            Assert.Equal(4 * 304.8, edge.Y2, 6);
        }

        static Element Floor(int id, int floorLevel, double z, double x0, double y0, double x1, double y1)
        {
            var floor = new Element
            {
                Id = id, CategoryId = (int)BuiltInCategory.OST_Floors,
                Geometry = new GeometryData { Faces = [new GeoFace
                {
                    PlaneSurface = true, Normal = [0, 0, 1],
                    OuterVertices = [[x0, y0, z], [x1, y0, z], [x1, y1, z], [x0, y1, z]],
                }] },
            };
            Add(floor, BuiltInParameter.LEVEL_PARAM, StorageType.ElementId, floorLevel);
            return floor;
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void CollectLevel_DrawsAVisibleHorizontalBarAtTheSavedWireframeDetail(int detail)
    {
        const int level = 500, wireframe = 700, hiddenLine = 701;
        var floor = new Element { Id = 800, CategoryId = (int)BuiltInCategory.OST_Floors };
        var system = new Element { Id = 801, CategoryId = (int)BuiltInCategory.OST_AreaRein, SerializedHostId = floor.Id };
        var bar = Bar(802, 0);
        var hiddenBar = Bar(803, 0);
        var lowerBar = Bar(804, -2);
        var plan = new Element { Id = wireframe };
        Add(plan, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        var otherPlan = new Element { Id = hiddenLine };
        Add(otherPlan, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Main", 0), Wall(600, level, 0, 0, 10, 0), plan, otherPlan,
                floor, system, bar, hiddenBar, lowerBar },
            PlanViewRanges = new Dictionary<int, (double[], int[])>
            {
                [wireframe] = ([4, 8, -1], [level, level, level]),
                [hiddenLine] = ([4, 8, -1], [level, level, level]),
            },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [wireframe] = [hiddenBar.Id] },
            WireframePlans = new Dictionary<int, bool> { [wireframe] = false },
        });

        var path = Assert.Single(PlanPrinter.CollectLevel(document, level, wireframe)!.RebarPaths!);
        (double X, double Y)[] expected = detail == 1 ? [(0, 0), (3048, 0)]
            : [(0, 5), (3048, 5), (3048, -5), (0, -5)];
        Assert.Equal(expected, path.Points);
        Assert.Equal(detail > 1, path.Closed);
        Assert.Null(PlanPrinter.CollectLevel(document, level, hiddenLine)!.RebarPaths);

        Element Bar(int id, double z) => new()
        {
            Id = id, CategoryId = (int)BuiltInCategory.OST_Rebar,
            RebarBars = new(810, system.Id, null,
                [[new RebarSegment(false, [0, 0, z], [1, 0, 0], [], 0, 0, 10)]], ModelDiameter: 10 / 304.8),
        };
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void CollectLevel_DrawsTheBarsOfWallPartsWhoseCategoryTheViewHides(int detail)
    {
        const int level = 500, wireframe = 700;
        var part = new Element { Id = 800, CategoryId = (int)BuiltInCategory.OST_Parts };
        var floor = new Element { Id = 801, CategoryId = (int)BuiltInCategory.OST_Floors };
        var inPart = new Element { Id = 802, CategoryId = (int)BuiltInCategory.OST_AreaRein, SerializedHostId = part.Id };
        var inFloor = new Element { Id = 803, CategoryId = (int)BuiltInCategory.OST_AreaRein, SerializedHostId = floor.Id };
        var plan = new Element { Id = wireframe };
        Add(plan, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Main", 0), Wall(600, level, 0, 0, 10, 0), plan, part, floor, inPart, inFloor,
                Bar(804, inPart, [0, 0, 0], [1, 0, 0], 10),
                // Crosses the cut plane, and stops under it.
                Bar(805, inPart, [2, 0, -1], [0, 0, 1], 10),
                Bar(806, inPart, [3, 0, -1], [0, 0, 1], 2),
                Bar(807, inFloor, [0, 1, 0], [1, 0, 0], 10) },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [wireframe] = ([4, 8, -1], [level, level, level]) },
            ViewHiddenCategories = new Dictionary<int, HashSet<int>>
            {
                [wireframe] = [(int)BuiltInCategory.OST_Parts, (int)BuiltInCategory.OST_Floors],
            },
            WireframePlans = new Dictionary<int, bool> { [wireframe] = false },
        });

        var paths = PlanPrinter.CollectLevel(document, level, wireframe)!.RebarPaths!;

        Assert.Equal(detail == 1 ? 1 : 2, paths.Count);
        Assert.All(paths[0].Points, point => Assert.Equal(detail == 1 ? 0 : 5, Math.Abs(point.Y), 6));
        if (detail == 1) return;
        Assert.True(paths[1].Closed);
        Assert.All(paths[1].Points, point => Assert.Equal(5, double.Hypot(point.X - 609.6, point.Y), 6));

        static Element Bar(int id, Element system, double[] origin, double[] axis, double length) => new()
        {
            Id = id, CategoryId = (int)BuiltInCategory.OST_Rebar,
            RebarBars = new(810, system.Id, null,
                [[new RebarSegment(false, origin, axis, [], 0, 0, length)]], ModelDiameter: 10 / 304.8),
        };
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void CollectLevel_ProjectsStandaloneBentBarsOnlyInWireframeAndInRange(int detail)
    {
        const int level = 500, wireframe = 700, hiddenLine = 701;
        var bent = Bar(800, -5, 0);
        var below = Bar(801, -7, -5);
        var hidden = Bar(802, -5, 0);
        var above = Bar(803, 5, 6);
        var plan = new Element { Id = wireframe };
        Add(plan, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Main", 0), Wall(600, level, -1, 2, 3, 2), plan, bent, below, hidden, above },
            PlanViewRanges = new Dictionary<int, (double[], int[])>
            {
                [wireframe] = ([4, 8, -4], [level, level, level]),
                [hiddenLine] = ([4, 8, -4], [level, level, level]),
            },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [wireframe] = [hidden.Id] },
            WireframePlans = new Dictionary<int, bool> { [wireframe] = true },
        });

        var paths = PlanPrinter.CollectLevel(document, level, wireframe)!.RebarPaths!;
        Assert.Null(PlanPrinter.CollectLevel(document, level, hiddenLine)!.RebarPaths);
        Assert.All(paths, path => Assert.False(path.Closed));
        Assert.Equal(detail == 1 ? 2 : 6, paths.Count);
        double offset = detail == 1 ? 0 : 5;
        Assert.Equal([(0, offset), (304.8, offset)], paths[0].Points);
        var arc = paths[detail == 1 ? 1 : 3].Points;
        Assert.Equal((304.8, offset), arc[0]);
        Assert.Equal(609.6 - offset, arc[^1].X, 6);
        Assert.Equal(304.8, arc[^1].Y, 6);

        static Element Bar(int id, double low, double high) => new()
        {
            Id = id, CategoryId = (int)BuiltInCategory.OST_Rebar,
            BoundingBox = [0, 0, low, 2, 1, high],
            RebarBars = new(810, 0, null,
                [[new RebarSegment(false, [0, 0, high], [1, 0, 0], [], 0, 0, 1),
                  new RebarSegment(true, [1, 1, high], [0, -1, 0], [1, 0, 0], 1, 0, Math.PI / 2)]],
                ModelDiameter: 10 / 304.8, ShapeId: 811),
        };
    }

    [Theory]
    [InlineData(false, false, null, false)]
    [InlineData(true, false, null, false)]
    [InlineData(false, true, null, false)]
    [InlineData(false, true, 0, false)]
    [InlineData(false, true, 1, false)]
    [InlineData(false, true, 2, false)]
    [InlineData(false, true, 1, true)]
    public void DrawContent_ProjectsFoundationsWithTheSavedDisplay(
        bool showPatterns, bool hiddenLine, int? hiddenLineMode, bool hidePiles)
    {
        const int level = 500, view = 700;
        const int hiddenCategory = (int)BuiltInCategory.OST_HiddenStructuralFoundationLines;
        (double X, double Y)[] cap = [(0, 0), (8, 0), (8, 8), (0, 8)];
        (double X, double Y)[] pile = [(5, 4), (4, 5), (3, 4), (4, 3)];
        var footing = Foundation(800, cap, -2, -1);
        Add(footing, BuiltInParameter.STRUCTURAL_MATERIAL_PARAM, StorageType.ElementId, 810);
        var belowRange = Foundation(801, cap, -6, -5);
        var hidden = Foundation(802, cap, -2, -1);
        var cylinder = Foundation(803, pile, -12, -2, round: true);
        foreach (var face in cylinder.Geometry!.Faces.Take(2))
        {
            face.FirstSourceLoop = face.OuterVertices!.Select(p => p.ToArray()).ToList();
            var vertex = face.OuterVertices[0];
            vertex[0] = 4 + 0.99 * (vertex[0] - 4);
            vertex[1] = 4 + 0.99 * (vertex[1] - 4);
        }
        var plan = new Element { Id = view };
        Add(plan, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 2);
        Add(plan, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 1);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Main", 0), plan, footing, belowRange, hidden, cylinder },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, -4], [level, level, level]) },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = [hidden.Id] },
            ViewHiddenCategories = hidePiles ? new Dictionary<int, HashSet<int>> { [view] = [hiddenCategory] } : null,
            WireframePlans = hiddenLine ? null : new Dictionary<int, bool> { [view] = showPatterns },
            UnshadedHiddenLineViews = hiddenLine ? new HashSet<int> { view } : null,
            ViewHiddenLineModes = hiddenLineMode is int mode ? new Dictionary<int, int> { [view] = mode } : null,
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)> { [830] = (hiddenCategory, -1, 1, 1, 0, 840) },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.1 / 304.8] }, []),
            LinePatterns = new Dictionary<int, (string, List<(double, int)>)> { [840] = ("Dash", [(9d / 864, 0), (9d / 864, 1)]) },
            MaterialPatterns = new Dictionary<int, (int, int, int?)> { [810] = (-1, 820, 0xc0c0c0) },
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            {
                [820] = ("Test surface", [new(0, 0, 0, 0, 0.005, [0.003, 0.005], Target: 0, Orientation: 0)]),
            },
        });

        var content = PlanPrinter.CollectLevel(document, level, view)!;
        var foundations = content.Foundations!;
        bool dashed = hiddenLine && hiddenLineMode is 1 or 2 && !hidePiles;
        Assert.Equal(!hiddenLine || dashed ? 2 : 1, foundations.Count);
        Assert.Equal(cap.Select(p => (p.X * 304.8, p.Y * 304.8)), Assert.Single(foundations[0].Rings));
        if (!hiddenLine || dashed)
            Assert.Equal((4 * 304.8, 4 * 304.8, 304.8), foundations[1].Circle);
        if (dashed)
        {
            Assert.Equal(-Math.PI / 2, foundations[1].HiddenSeam);
            var rotated = PlanPrinter.InViewBasis(content, [0, 1, 0], [-1, 0, 0]);
            Assert.Equal(-1, Math.Cos(rotated.Foundations![1].HiddenSeam!.Value), 12);
        }
        Assert.Null(PlanPrinter.CollectLevel(document, level));
        var page = new PdfDocument().AddPage(PdfPageSize.A4);
        PlanPrinter.DrawContent(page, content, 100, 10, 10, document: document, planViewId: view);
        Assert.Equal(showPatterns, page.Content.Contains("0.7529 0.7529 0.7529 RG", StringComparison.Ordinal));
        Assert.Equal(dashed ? 3 : 0, page.Content.Split("0.2835 w\n0 G\n0 0 0 RG\n", StringSplitOptions.None).Length - 1);

        static Element Foundation(int id, (double X, double Y)[] ring, double low, double top, bool round = false)
        {
            var faces = new List<GeoFace>
            {
                new() { PlaneSurface = true, Normal = [0, 0, 1], OuterVertices = ring.Select(p => new[] { p.X, p.Y, top }).ToList() },
                new() { PlaneSurface = true, Normal = [0, 0, -1], OuterVertices = Enumerable.Reverse(ring).Select(p => new[] { p.X, p.Y, low }).ToList() },
            };
            for (int i = 0; i < ring.Length; i++)
            {
                var a = ring[i];
                var b = ring[(i + 1) % ring.Length];
                faces.Add(new GeoFace
                {
                    PlaneSurface = !round, CurvedSurface = round, Normal = [b.Y - a.Y, a.X - b.X, 0],
                    AnalyticCylinderOrigin = round ? [4, 4, low] : null,
                    AnalyticCylinderAxis = round ? [0, 0, 1] : null,
                    AnalyticCylinderRadius = round ? 1 : 0,
                    OuterVertices = [[a.X, a.Y, low], [b.X, b.Y, low], [b.X, b.Y, top], [a.X, a.Y, top]],
                });
            }
            return new Element
            {
                Id = id, CategoryId = (int)BuiltInCategory.OST_StructuralFoundation,
                Geometry = new() { Faces = faces, BrepSolids = [new() { IsClosed = true, FaceIndices = [.. Enumerable.Range(0, faces.Count)] }] },
            };
        }
    }

    [Theory]
    [InlineData(0, 0, 0, true, false, false, false)]
    [InlineData(1, 0, 0, true, false, false, true)]
    [InlineData(2, 0, 0, true, false, false, false)]
    [InlineData(0, 3, 0, true, false, false, true)]
    [InlineData(0, 0, 7000, true, false, false, true)]
    [InlineData(0, 0, 0, false, false, false, true)]
    [InlineData(0, 0, 0, true, true, true, false)]
    [InlineData(1, 0, 0, true, true, true, true)]
    public void DrawContent_DraftsTheSurfacePatternOfAFloorTopOnce(int colouredRoom, double roomTop, double roomX,
        bool samePattern, bool slopedCover, bool solidLines, bool drawsRoomHatch)
    {
        IReadOnlyList<TfBlockDeserializer.PatternGrid> sand =
            [new(0, 0, 0, 0, 0.02, solidLines ? [] : [0.02, 0.02], Target: 0, Orientation: 0)];
        const int level = 10, view = 30, material = 80, fill = 81;
        var plan = new Element { Id = view, ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], -10, -10, 30, 30, false) };
        Add(plan, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 1);
        var floor = new Element
        {
            Id = 90, CategoryId = (int)BuiltInCategory.OST_Floors,
            Geometry = new() { Faces = [Top(0, 20, 0, 0), Top(5, 10, 2, slopedCover ? 1 : 0)] },
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(level, "Main", 0), plan, floor],
            UnshadedHiddenLineViews = new HashSet<int> { view },
            OpaqueViewsWithSurfacePatterns = new HashSet<int> { view },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, level]) },
            MaterialPatterns = new Dictionary<int, (int, int, int?)> { [material] = (-1, fill, 0x404080) },
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
                { [fill] = ("Sand", sand) },
        });
        List<(double X, double Y)> office = [(roomX, 0), (roomX + 1000, 0), (roomX + 1000, 1000), (roomX, 1000)];
        var colours = new Dictionary<string, uint>();
        if (colouredRoom != 0) colours[colouredRoom == 1 ? "Office" : "Corridor"] = 0x00c0c0;
        var content = new PlanPrinter.PlanContent([], [], [], [], [], [], [], [],
            [(office, "Office", "101", 10), ([(2000, 0), (3000, 0), (3000, 1000)], "Corridor", "102", 5)],
            [], [], 0, 0, 6096, 6096, RoomColors: colours);

        string without = Print(content);
        string with = Print(content with
        {
            RoomPatterns = [([.. office], samePattern ? sand : [.. sand], roomTop)],
        });

        // The whole top is drafted in the material's colour, and the lower top gives way to the higher floor.
        Assert.Contains("0.502 0.251 0.251 RG", without, StringComparison.Ordinal);
        var clips = without.Split("W* n\n", StringSplitOptions.None);
        Assert.Equal(slopedCover ? 2 : 3, clips.Length - 1);
        Assert.StartsWith(clips[0][(clips[0].LastIndexOf("q ", StringComparison.Ordinal) + 2)..], clips[1], StringComparison.Ordinal);
        Assert.Equal(2, clips[1].Split(" m ", StringSplitOptions.None).Length - 1);
        Assert.Equal(drawsRoomHatch, with != without);

        string Print(PlanPrinter.PlanContent drawn)
        {
            var page = new PdfDocument().AddPage(PdfPageSize.A3);
            PlanPrinter.DrawContent(page, drawn, 100, 20, 20, document: document, planViewId: view,
                planLevelId: level, drawFallbackDimensions: false);
            return page.Content;
        }
        static GeoFace Top(double from, double to, double height, double rise) => new()
        {
            PlaneSurface = true, Normal = rise == 0 ? [0, 0, 1] : [0, -0.196, 0.981], RenderStyleId = material,
            OuterVertices = [[from, from, height], [to, from, height], [to, to, height + rise], [from, to, height + rise]],
        };
    }

    [Fact]
    public void DrawContent_UsesCutAndProjectionPensForWallsFromAnotherLevelInWireframe()
    {
        const int level = 500, lower = 501, view = 700, hiddenLine = 701, type = 810, material = 811, pattern = 812;
        var cut = RetainingWall(800, 0, -5, 6);
        var projected = RetainingWall(801, 10, -5, 0);
        var outside = RetainingWall(802, 24, -7, -5);
        var hidden = RetainingWall(803, 36, -5, 6);
        var wallType = new Element
        {
            Id = type,
            SerializedHostTypeLayers = [new(BitConverter.DoubleToInt64Bits(1), 1, -1, material, -1, 0, 1)],
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Main", 0), Level(lower, "Lower", -5), wallType, cut, projected, outside, hidden },
            PlanViewRanges = new Dictionary<int, (double[], int[])>
            {
                [view] = ([4, 8, -4], [level, level, level]),
                [hiddenLine] = ([4, 8, -4], [level, level, level]),
            },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = [hidden.Id] },
            WireframePlans = new Dictionary<int, bool> { [view] = false },
            MaterialPatterns = new Dictionary<int, (int, int, int?)> { [material] = (pattern, -1, null) },
            MaterialCutPatternColors = new Dictionary<int, int> { [material] = 0x787878 },
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            {
                [pattern] = ("Test cut", [new(0, 0, 0, 0, 0.005, [], Target: 0, Orientation: 0)]),
            },
        });

        var content = PlanPrinter.CollectLevel(document, level, view)!;
        Assert.Collection(content.WireframeWalls!,
            wall => { Assert.True(wall.IsCut); Assert.Equal(material, wall.CutMaterialId); },
            wall => { Assert.False(wall.IsCut); Assert.Null(wall.CutMaterialId); });
        Assert.Null(PlanPrinter.CollectLevel(document, level, hiddenLine));
        var page = new PdfDocument().AddPage(PdfPageSize.A4);
        PlanPrinter.DrawContent(page, content, 100, 10, 10, document: document, planViewId: view);
        Assert.Contains("0.9921 w", page.Content);
        Assert.Equal(4, page.Content.Split("0.5102 w", StringSplitOptions.None).Length - 1);
        Assert.Contains("0.4706 0.4706 0.4706 RG", page.Content);

        static Element RetainingWall(int id, double x, double low, double top)
        {
            (double X, double Y)[] ring = [(x, 0), (x + 10, 0), (x + 10, 1), (x, 1)];
            var faces = new List<GeoFace>
            {
                new() { PlaneSurface = true, Normal = [0, 0, 1], OuterVertices = ring.Select(p => new[] { p.X, p.Y, top }).ToList() },
                new() { PlaneSurface = true, Normal = [0, 0, -1], OuterVertices = Enumerable.Reverse(ring).Select(p => new[] { p.X, p.Y, low }).ToList() },
            };
            for (int i = 0; i < ring.Length; i++)
            {
                var a = ring[i];
                var b = ring[(i + 1) % ring.Length];
                faces.Add(new GeoFace
                {
                    PlaneSurface = true, Normal = [b.Y - a.Y, a.X - b.X, 0],
                    OuterVertices = [[a.X, a.Y, low], [b.X, b.Y, low], [b.X, b.Y, top], [a.X, a.Y, top]],
                });
            }
            var element = Wall(id, lower, x, 0.5, x + 10, 0.5, 1);
            element.TypeId = type;
            element.Geometry = new() { Faces = faces, BrepSolids = [new() { IsClosed = true, FaceIndices = [.. Enumerable.Range(0, faces.Count)] }] };
            return element;
        }
    }

    [Fact]
    public void CollectLevel_DrawsAFramingMemberWithinThePlanRange()
    {
        // A beam has no level parameter, so only the view range says whether a plan shows it.
        const int level = 500, view = 700;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements =
            {
                Level(level, "Main", 0), Wall(600, level, 0, 0, 10, 0),
                Beam(800, 2, 3, 1), Beam(801, 5, 6, 3), Beam(802, -3, -2, 6),
            },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, level]) },
        });

        var lines = PlanPrinter.CollectLevel(document, level, view)!.FurnitureLines!;

        Assert.NotEmpty(lines);
        Assert.All(lines, line => Assert.InRange(Math.Min(line.Y1, line.Y2) / 304.8, 0.99, 1.51));
        Assert.Empty(PlanPrinter.CollectLevel(document, level)!.FurnitureLines!);

        static Element Beam(int id, double low, double high, double y) => new()
        {
            Id = id, CategoryId = (int)BuiltInCategory.OST_StructuralFraming,
            BoundingBox = [1, y, low, 7, y + 0.5, high],
            Geometry = new GeometryData
            {
                Faces =
                [
                    new GeoFace { OuterVertices = [[1, y, high], [7, y, high], [7, y + 0.5, high], [1, y + 0.5, high]] },
                    new GeoFace { OuterVertices = [[1, y, low], [7, y, low], [7, y + 0.5, low], [1, y + 0.5, low]] },
                ],
            },
        };
    }

    [Fact]
    public void CollectLevel_GrowsTheExtentAndTheGridsToTheFramingItDraws()
    {
        // A framing plan is mostly beams: its page and the grid lines it keeps follow them, not the few columns.
        const int level = 500, view = 700;
        var beam = new Element
        {
            Id = 800, CategoryId = (int)BuiltInCategory.OST_StructuralFraming,
            BoundingBox = [20, -1, 2, 30, 1, 3],
            Geometry = new GeometryData
            {
                Faces = [new GeoFace { OuterVertices = [[20, -1, 3], [30, -1, 3], [30, 1, 3], [20, 1, 3]] }],
            },
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Main", 0), Wall(600, level, 0, 0, 10, 0), beam, Grid(900, 29, -5, 29, 5) },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, level]) },
        });

        var withView = PlanPrinter.CollectLevel(document, level, view)!;
        var without = PlanPrinter.CollectLevel(document, level)!;

        Assert.True(withView.MaxX >= 30 * 304.8, $"extent ends at {withView.MaxX}");
        Assert.Single(withView.Grids);
        Assert.Empty(without.Grids);
        Assert.True(without.MaxX < 30 * 304.8);
    }

    [Fact]
    public void CollectLevel_DrawsBothMembersOfAnXBrace()
    {
        // Mirrored diagonals share one bounding box; only their outlines tell them apart.
        const int level = 500, view = 700;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements =
            {
                Level(level, "Main", 0), Wall(600, level, 0, 0, 10, 0),
                Member(800, 2, 3, [0, 0], [0.5, 0], [10.5, 10], [10, 10]),
                Member(801, 2, 3, [10.5, 0], [10, 0], [0, 10], [0.5, 10]),
            },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, level]) },
        });

        var lines = PlanPrinter.CollectLevel(document, level, view)!.FurnitureLines!;

        Assert.Contains(lines, line => Math.Max(line.Y1, line.Y2) < 300 && Math.Min(line.X1, line.X2) < 400);
        Assert.Contains(lines, line => Math.Max(line.Y1, line.Y2) < 300 && Math.Min(line.X1, line.X2) > 2900);
    }

    [Fact]
    public void CollectLevel_DrawsALongDiagonalMember()
    {
        // A 6 m diagonal has a bounding box of 36 m2, far past the area the 5 mm silhouette grid covers.
        const int level = 500, view = 700;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements =
            {
                Level(level, "Main", 0), Wall(600, level, 0, 0, 10, 0),
                Member(800, 2, 3, [0, 0], [0.5, 0], [20.5, 20], [20, 20]),
            },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, level]) },
        });

        var content = PlanPrinter.CollectLevel(document, level, view)!;

        Assert.NotEmpty(content.FurnitureLines!);
        Assert.True(content.MaxX >= 20 * 304.8, $"extent ends at {content.MaxX}");
    }

    [Fact]
    public void CollectLevel_DrawsAFramingPlanWithNoWallOrColumn()
    {
        const int level = 500, view = 700;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Roof", 0), Member(800, 2, 3, [1, 1], [7, 1], [7, 1.5], [1, 1.5]) },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, level]) },
        });

        var content = PlanPrinter.CollectLevel(document, level, view);

        Assert.NotNull(content);
        Assert.NotEmpty(content!.FurnitureLines!);
        Assert.InRange(content.MinX, double.MinValue, 1 * 304.8);
        Assert.InRange(content.MaxX, 7 * 304.8, double.MaxValue);
        Assert.Null(PlanPrinter.CollectLevel(document, level));
    }

    [Fact]
    public void CollectLevel_DrawsNoFramingWithoutAViewRange()
    {
        // Only the view range is checked against the beam's height; a level on the beam alone is not.
        const int level = 500;
        var beam = Member(800, 2, 3, [1, 1], [7, 1], [7, 1.5], [1, 1.5]);
        Add(beam, BuiltInParameter.LEVEL_PARAM, StorageType.ElementId, level);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Main", 0), Wall(600, level, 0, 0, 10, 0), beam },
        });

        Assert.Empty(PlanPrinter.CollectLevel(document, level)!.FurnitureLines!);
    }

    [Fact]
    public void CollectLevel_MeasuresEachPlaneOfTheViewRangeFromItsOwnLevel()
    {
        // Level 500 is at 10 ft, level 400 at 0: the bottom clip is 3.937 ft below level 400 (-3.937), not below 500.
        const int upper = 500, lower = 400, view = 700;
        var rail = new Element
        {
            Id = 810, CategoryId = (int)BuiltInCategory.OST_RailingTopRail,
            Geometry = new GeometryData
            {
                Faces = [new GeoFace { Normal = [0, 0, 1], OuterVertices = [[3, 0, 3], [5, 0, 3], [5, 0.5, 3], [3, 0.5, 3]] }],
            },
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(lower, "Level 1", 0), Level(upper, "Level 2", 10), Wall(600, upper, 0, 0, 10, 0), rail },
            PlanViewRanges = new Dictionary<int, (double[], int[])>
                { [view] = ([0.984, 1.969, -3.937, -5.906, 0], [upper, upper, lower, lower, -1]) },
        });

        Assert.NotEmpty(PlanPrinter.CollectLevel(document, upper, view)!.RailLines!);
    }

    private static Element Member(int id, double low, double high, params double[][] ring)
    {
        var top = ring.Select(point => new[] { point[0], point[1], high }).ToList();
        var bottom = ring.Select(point => new[] { point[0], point[1], low }).ToList();
        return new Element
        {
            Id = id, CategoryId = (int)BuiltInCategory.OST_StructuralFraming,
            BoundingBox = [ring.Min(p => p[0]), ring.Min(p => p[1]), low, ring.Max(p => p[0]), ring.Max(p => p[1]), high],
            Geometry = new GeometryData
            {
                Faces = [new GeoFace { OuterVertices = top }, new GeoFace { OuterVertices = bottom }],
            },
        };
    }

    [Fact]
    public void CollectLevel_SamplesTheSavedFixtureArcAndClipsItsCoveredLength()
    {
        const int level = 500, view = 700;
        var arc = new Arc([0, 0, 1], [1, 0, 0], [0, 1, 0], 2, 0, Math.PI / 2);
        var adjacentArc = arc with { Centre = [8, 8, 1] };
        var geometry = new GeometryData { BrepSolids = [] };
        AddSolid([[0, 0, 1], arc.At(0), arc.At(Math.PI / 4), arc.At(Math.PI / 2)], 0, [arc, adjacentArc]);
        AddSolid([[1.5, -1, 3], [3, -1, 3], [3, 1.5, 3], [1.5, 1.5, 3]], 2, null);
        var fixture = new Element
        {
            Id = 800, CategoryId = (int)BuiltInCategory.OST_GenericModel, NativeRootClassName = "FamilyInstance",
            BoundingBox = [0, -1, 0, 3, 2, 3], Geometry = geometry,
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Main", 0), Wall(600, level, 0, 0, 10, 0), fixture },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0], [level, level, level]) },
            OpaquePlanViews = new HashSet<int> { view },
        });

        var lines = PlanPrinter.CollectLevel(document, level, view)!.FurnitureLines!;
        double[] visible = arc.At(3 * Math.PI / 8), covered = arc.At(Math.PI / 8);
        Assert.Contains(lines, line => HasEndpoint(line, visible));
        Assert.DoesNotContain(lines, line => HasEndpoint(line, covered));

        static bool HasEndpoint((double X1, double Y1, double X2, double Y2) line, double[] p) =>
            Math.Abs(line.X1 - p[0] * 304.8) + Math.Abs(line.Y1 - p[1] * 304.8) < 1e-5
            || Math.Abs(line.X2 - p[0] * 304.8) + Math.Abs(line.Y2 - p[1] * 304.8) < 1e-5;

        void AddSolid(List<double[]> top, double low, IReadOnlyList<Arc>? curves)
        {
            int first = geometry.Faces.Count;
            var lower = top.Select(p => new[] { p[0], p[1], low }).ToList();
            geometry.Faces.Add(new GeoFace
            {
                OuterVertices = top, Normal = [0, 0, 1], PlaneSurface = true, MeshArcs = curves,
            });
            geometry.Faces.Add(new GeoFace { OuterVertices = [.. lower.AsEnumerable().Reverse()], Normal = [0, 0, -1], PlaneSurface = true });
            for (int i = 0; i < top.Count; i++)
            {
                int j = (i + 1) % top.Count;
                geometry.Faces.Add(new GeoFace
                {
                    OuterVertices = [lower[i], lower[j], top[j], top[i]],
                    Normal = [top[j][1] - top[i][1], top[i][0] - top[j][0], 0], PlaneSurface = true,
                });
            }
            geometry.BrepSolids!.Add(new GeoBrepSolid
            {
                IsClosed = true, FaceIndices = Enumerable.Range(first, geometry.Faces.Count - first).ToList(),
            });
        }
    }

    [Fact]
    public void OutlineJoinedRings_PreservesTheBoundaryOfAThinProjectedFacet()
    {
        var edges = ElevationPrinter.OutlineJoinedRings(
            [[(0, 0), (10, 0), (10, 10), (0, 10)], [(10, 0), (10.04, 0), (10.04, 10), (10, 10)]],
            (int)BuiltInCategory.OST_GenericModel, coverOppositeEdges: true, snapEndpoints: false).ToArray();

        Assert.Single(edges, edge => edge.X1 == 10.04 && edge.X2 == 10.04);
        Assert.DoesNotContain(edges, edge => edge.X1 == 10 && edge.X2 == 10);
    }

    [Theory]
    [InlineData(700, false, false, true)]
    [InlineData(701, false, false, false)]
    [InlineData(700, true, false, false)]
    [InlineData(700, false, true, false)]
    public void CollectLevel_DetailCircleFollowsItsOwningViewAndVisibility(
        int owner, bool hiddenElement, bool hiddenCategory, bool visible)
    {
        const int level = 500, view = 700, id = 800;
        var circle = new Element
        {
            Id = id, CategoryId = (int)BuiltInCategory.OST_Lines, NativeRootClassName = "CurveElem",
            SerializedOwnerDbViewId = owner, DetailCircle = (2, 3, 0.5),
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Main", 0), Wall(600, level, 0, 0, 10, 0), circle },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = hiddenElement ? [id] : [] },
            ViewHiddenCategories = new Dictionary<int, HashSet<int>>
                { [view] = hiddenCategory ? [(int)BuiltInCategory.OST_Lines] : [] },
        });

        var content = PlanPrinter.CollectLevel(document, level, view)!;
        if (!visible)
        {
            Assert.Null(content.DetailCircles);
            return;
        }

        var rotated = PlanPrinter.InViewBasis(content, [0, 1, 0], [-1, 0, 0]);
        Assert.Equal((3 * 304.8, -2 * 304.8, 0.5 * 304.8), Assert.Single(rotated.DetailCircles!));
    }

    // A line drawn in a plan view prints over the model in its line style. Another view's line, a hidden one, one whose
    // line style the view hides, one drawn as an invisible line and one without a decoded style stay out.
    [Theory]
    [InlineData(700, false, false, true, true)]
    [InlineData(701, false, false, true, false)]
    [InlineData(700, true, false, true, false)]
    [InlineData(700, false, true, true, false)]
    [InlineData(700, false, false, false, false)]
    [InlineData(700, false, false, true, false, (int)BuiltInCategory.OST_InvisibleLines)]
    public void CollectLevel_CollectsTheLinesDrawnInTheViewItself(
        int owner, bool hiddenElement, bool hiddenStyle, bool styled, bool visible, int styleCategory = 71)
    {
        const int level = 500, view = 700, id = 800, style = 70;
        var line = new Element
        {
            Id = id, CategoryId = (int)BuiltInCategory.OST_Lines, NativeRootClassName = "CurveElem",
            SerializedOwnerDbViewId = owner,
            Location = new() { CurveType = "Line", StartPoint = [2, 3, 0], EndPoint = [6, 3, 0] },
        };
        if (styled) Add(line, BuiltInParameter.BUILDING_CURVE_GSTYLE, StorageType.ElementId, style);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Main", 0), Wall(600, level, 0, 0, 10, 0), line },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = hiddenElement ? [id] : [] },
            ViewHiddenCategories = new Dictionary<int, HashSet<int>>
                { [view] = hiddenStyle ? [styleCategory] : [] },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
                { [style] = (styleCategory, -1, 1, 1, 0, -3000010) },
        });

        var content = PlanPrinter.CollectLevel(document, level, view)!;

        if (!visible)
        {
            Assert.Null(content.DetailLines);
            return;
        }
        var drawn = Assert.Single(PlanPrinter.InViewBasis(content, [0, 1, 0], [-1, 0, 0]).DetailLines!);
        Assert.Equal(3 * 304.8, drawn.X1, 6);
        Assert.Equal(-2 * 304.8, drawn.Y1, 6);
        Assert.Equal(3 * 304.8, drawn.X2, 6);
        Assert.Equal(-6 * 304.8, drawn.Y2, 6);
        Assert.Equal(style, drawn.StyleId);

        var with = Lines(content);
        Assert.Equal(1, with - Lines(PlanPrinter.CollectLevel(document, level)!));

        int Lines(PlanPrinter.PlanContent plan)
        {
            var pdf = new PdfDocument();
            PlanPrinter.DrawContent(pdf.AddPage(PdfPageSize.A3), plan, 100, 20, 20, 0.9, null, document,
                planViewId: view);
            return Count(Content(pdf), " l S");
        }
    }

    [Theory]
    [InlineData(false, false, BuiltInCategory.OST_PlumbingFixtures, 4, 8)]
    [InlineData(true, false, BuiltInCategory.OST_PlumbingFixtures, 4, 8)]
    [InlineData(false, true, BuiltInCategory.OST_PlumbingFixtures, 4, 8)]
    [InlineData(false, false, BuiltInCategory.OST_Casework, 4, 8)]
    [InlineData(false, false, BuiltInCategory.OST_Furniture, 4, 8)]
    [InlineData(false, false, BuiltInCategory.OST_SpecialityEquipment, 2, 8)]
    [InlineData(false, false, BuiltInCategory.OST_SpecialityEquipment, 2, 2.5)]
    public void CollectLevel_KeepsVisibleFixtureComponentsAndClipsTheirHiddenSpans(
        bool foldedSide, bool sharedFace, BuiltInCategory category, double cut, double top)
    {
        const int view = 700;
        var geometry = new GeometryData { BrepSolids = [] };
        AddSolid(0, 1, [(1, 1), (7, 1), (7, 7), (1, 7)]);
        AddSolid(1, 2, [(2, 2), (6, 2), (6, 6), (2, 6)], [(3, 3), (3, 5), (5, 5), (5, 3)]);
        AddSolid(2, 3, [(4, 1.75), (5, 1.75), (5, 2.25), (4, 2.25)], folded: foldedSide);
        AddSolid(0.25, 0.75, [(2, 0.75), (3, 0.75), (3, 1.25), (2, 1.25)]);
        bool furniture = category == BuiltInCategory.OST_Furniture;
        if (furniture)
        {
            foreach (int index in geometry.BrepSolids[0].FaceIndices)
                geometry.Faces[index].GeometryStyle = 55;
            int first = geometry.Faces.Count;
            AddSolid(2, 3, [(7, 2), (8, 2), (8, 4), (7, 4)]);
            foreach (var face in geometry.Faces.Skip(first)) face.ExcludedFromTopPlan = true;
            // A visible vertical side contributes no area to the plan.
            geometry.Faces[first + 2].ExcludedFromTopPlan = false;
        }
        if (sharedFace)
        {
            AddSolid(0, 0.5, [(1, 1), (7, 1), (7, 7), (1, 7)]);
            ElementBuilder.DeduplicateExactFaces(geometry);
            Assert.Contains(geometry.BrepSolids![^1].FaceIndices, geometry.BrepSolids[0].FaceIndices.Contains);
        }
        var fixture = new Element
        {
            Id = 800, CategoryId = (int)category,
            NativeRootClassName = "FamilyInstance", BoundingBox = [1, 0.75, 0, furniture ? 8 : 7, 7, 3],
            Geometry = geometry,
        };
        var viewElement = new Element { Id = view };
        viewElement.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DISCIPLINE,
            "VIEW_DISCIPLINE", StorageType.Integer, 1));
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(500, "Main", 0), Wall(600, 500, 0, 0, 10, 0), viewElement, fixture },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([cut, top, 0], [500, 500, 500]) },
            OpaquePlanViews = new HashSet<int> { view },
            UnshadedHiddenLineViews = new HashSet<int> { view },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
                { [54] = ((int)category, -1, 1, 1, 0, -1), [55] = (56, -1, 1, 2, 0, -1) },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.1 / 304.8, 0.18 / 304.8] }, []),
        });

        var content = PlanPrinter.CollectLevel(document, 500, view)!;
        var lines = content.FurnitureLines!;
        if (top < fixture.BoundingBox![5])
        {
            Assert.NotEmpty(lines);
            Assert.DoesNotContain(lines, line => Horizontal(line, 2, 4, 2));
            return;
        }
        Assert.Contains(lines, line => Horizontal(line, 2, 4, 2));
        Assert.Contains(lines, line => Horizontal(line, 5, 6, 2));
        Assert.DoesNotContain(lines, line => Horizontal(line, 2, 6, 2));
        Assert.Contains(lines, line => Horizontal(line, 3, 5, 3));
        Assert.Contains(lines, line => Horizontal(line, 1, 7, 1));
        Assert.Contains(lines, line => Horizontal(line, 2, 3, 0.75));
        Assert.DoesNotContain(lines, line => Horizontal(line, 2, 3, 1.25));
        if (furniture)
        {
            Assert.DoesNotContain(lines, line => Math.Max(line.X1, line.X2) > 7 * 304.8 + 1e-5);
            var styles = content.FurnitureLineStyles!;
            Assert.Equal(55, styles[lines.FindIndex(line => Horizontal(line, 1, 7, 1))]);
            Assert.DoesNotContain(lines.FindIndex(line => Horizontal(line, 3, 5, 3)), styles.Keys);
            Assert.Same(styles, PlanPrinter.InViewBasis(content, [0, 1, 0], [-1, 0, 0]).FurnitureLineStyles);

            var page = new PdfDocument().AddPage(PdfPageSize.A3);
            PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: view,
                drawGrids: false, drawFallbackDimensions: false);
            Assert.Equal(styles.Count, page.Content.Split('\n').Count(line => line == "0.5102 w"));
        }

        static bool Horizontal((double X1, double Y1, double X2, double Y2) line, double first, double last, double y)
            => Near(line.X1, first) && Near(line.X2, last) && Near(line.Y1, y) && Near(line.Y2, y);
        static bool Near(double millimetres, double feet) => Math.Abs(millimetres - 304.8 * feet) < 1e-5;

        void AddSolid(double low, double high, (double X, double Y)[] outer,
            (double X, double Y)[]? hole = null, bool folded = false)
        {
            int start = geometry.Faces.Count;
            List<double[]> At((double X, double Y)[] ring, double z) =>
                ring.Select(p => new[] { p.X, p.Y, z }).ToList();
            var top = At(outer, high);
            var bottom = At(outer, low);
            if (folded)
            {
                bottom[0][1] -= 0.125;
                bottom[1][1] += 0.125;
            }
            geometry.Faces.Add(new GeoFace
            {
                PlaneSurface = true, Normal = [0, 0, -1], OuterVertices = bottom,
                InnerVertices = hole == null ? null : [At(hole, low)],
            });
            geometry.Faces.Add(new GeoFace
            {
                PlaneSurface = true, Normal = [0, 0, 1], OuterVertices = top,
                InnerVertices = hole == null ? null : [At(hole, high)],
            });
            AddSides(bottom, top, folded);
            if (hole != null) AddSides(At(hole, low), At(hole, high), false);
            geometry.BrepSolids!.Add(new GeoBrepSolid
            {
                IsClosed = true, FaceIndices = Enumerable.Range(start, geometry.Faces.Count - start).ToList(),
            });

            void AddSides(List<double[]> lower, List<double[]> upper, bool withFold)
            {
                for (int i = 0; i < lower.Count; i++)
                {
                    int next = (i + 1) % lower.Count;
                    geometry.Faces.Add(new GeoFace
                    {
                        PlaneSurface = !(withFold && i == 0), Normal = [0, -1, 0],
                        OuterVertices = [lower[i], lower[next], upper[next], upper[i]],
                    });
                }
            }
        }
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public void CollectLevel_ProjectsCompleteTransparentRevolvedTangencies(
        bool transparent, bool completeSweep, bool mirrored)
    {
        const int levelId = 500, viewId = 700, nodeId = 4, materialId = 801;
        var geometry = new GeometryData();
        var native = new List<BrFace>();
        double[] placement = [mirrored ? -1 : 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        geometry.MeshNodes = [new GeometryNode(nodeId, 0, native, 9, placement)];
        AddRim(3, 1, 2);
        AddRim(1.5, 0.5, 1);

        var view = new Element { Id = viewId };
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DISCIPLINE,
            "VIEW_DISCIPLINE", StorageType.Integer, 1));
        var fixture = new Element
        {
            Id = 800, CategoryId = (int)BuiltInCategory.OST_GenericModel, NativeRootClassName = "FamilyInstance",
            BoundingBox = [-4, -4, 0, 4, 4, 3], Geometry = geometry,
        };
        var material = new Element { Id = materialId, SerializedMaterialTransparency = transparent ? 0.85 : 0 };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(levelId, "Main", 0), Wall(600, levelId, 0, -6, 10, -6), view, fixture, material },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 8, 0], [levelId, levelId, levelId]) },
            OpaquePlanViews = new HashSet<int> { viewId },
            UnshadedHiddenLineViews = new HashSet<int> { viewId },
        });

        var outline = PlanPrinter.CollectLevel(document, levelId, viewId)!.FurnitureLines!;
        Assert.Equal(transparent && completeSweep, HasCircle(2));
        Assert.Equal(transparent && completeSweep, HasCircle(4));

        bool HasCircle(double radius) => outline.Any(edge =>
            Math.Abs(double.Hypot(edge.X1, edge.Y1) / 304.8 - radius) < 1e-8
            && Math.Abs(double.Hypot(edge.X2, edge.Y2) / 304.8 - radius) < 1e-8);

        void AddRim(double offset, double radius, double height)
        {
            double u0 = -Math.PI / 6, u1 = Math.PI / 6;
            for (int half = 0; half < (completeSweep ? 2 : 1); half++)
            {
                double v0 = half * Math.PI, v1 = v0 + Math.PI;
                var surface = new RevolvedSurface
                {
                    Origin = [0, 0, 0], Axis = [0, 0, 1], U0 = 0, V0 = 0,
                    ArcCenter = [offset, 0, height], ArcE1 = [1, 0, 0], ArcE2 = [0, 0, 1],
                    ArcRadius = radius, GeEnvelope = [u0, u1, v0, v1],
                };
                var eval = new RevolvedEval(surface);
                double[][] corners = [eval.Pt(u0, v0), eval.Pt(u0, v1), eval.Pt(u1, v1), eval.Pt(u1, v0)];
                int marker = native.Count + 1;
                native.Add(new BrFace
                {
                    Marker = marker, SurfaceKind = SurfaceKind.Revolved, Revolved = surface,
                    Loops = [new Loop { Coedges = Enumerable.Range(0, 4).Select(Edge).ToArray() }],
                });
                geometry.Faces.Add(new GeoFace
                {
                    GeometryNode = nodeId, MeshMarker = (uint)marker, RenderStyleId = materialId,
                    OuterVertices = new[] { corners[0], corners[1], eval.Pt(0, (v0 + v1) / 2) }
                        .Select(point => ElementBuilder.TransformGeometryPoint(point, placement)).ToList(),
                });

                MeshCoedge Edge(int i)
                {
                    var a = corners[i];
                    bool aroundAxis = i % 2 == 0;
                    double angle = i == 1 ? v1 : v0;
                    double sweep = aroundAxis ? Math.PI : u1 - u0;
                    double[] centre = aroundAxis ? [0, 0, a[2]] : [offset * Math.Cos(angle), offset * Math.Sin(angle), height];
                    return new MeshCoedge
                    {
                        V1 = a, V2 = corners[(i + 1) % corners.Length], ParamV2 = sweep,
                        Curve = new MeshCurve
                        {
                            Kind = CurveKind.Arc, Lo = 0, Hi = sweep,
                            Arc = new RvtIO.Geometry.Meshing.Arc
                            {
                                Center = centre, Radius = aroundAxis ? double.Hypot(a[0], a[1]) : radius,
                                Normal = aroundAxis ? [0, 0, 1] : [-Math.Sin(angle), Math.Cos(angle), 0],
                                Ref = [1, 0, 0], Start = 0, End = sweep,
                            },
                        },
                    };
                }
            }
        }
    }

    [Fact]
    public void CollectLevel_ProjectsPlacedFacesOfATrimmedRevolvedFixture()
    {
        const int levelId = 500, viewId = 700;
        var geometry = new GeometryData
        {
            PlacedSymbolClipped = true,
            MeshNodes = [new GeometryNode(4, 0,
                [new RvtIO.Geometry.Meshing.BrFace
                    { Marker = 1, SurfaceKind = RvtIO.Geometry.Meshing.SurfaceKind.Revolved, Loops = [] }], 3)],
            Faces =
            {
                new GeoFace { GeometryNode = 4, MeshMarker = 1, OuterVertices = [[1, 1, 1], [2, 1, 1], [1, 2, 1]] },
                new GeoFace { GeometryNode = 4, MeshMarker = 1, OuterVertices = [[1, 2, 1], [2, 1, 1], [2, 1.75, 1]] },
                // This strip's long edges project within one tenth of a millimetre of each other.
                new GeoFace
                {
                    GeometryNode = 4, MeshMarker = 1,
                    OuterVertices = [[1, 0.9999, 1], [2, 0.9999, 1], [2, 1, 1], [1, 1, 1]],
                },
            },
        };
        var fixture = new Element
        {
            Id = 800, CategoryId = (int)BuiltInCategory.OST_GenericModel, NativeRootClassName = "FamilyInstance",
            BoundingBox = [1, 0.9999, 0, 2, 2, 1], Geometry = geometry,
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(levelId, "Main", 0), Wall(600, levelId, 0, 0, 5, 0), fixture },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([3, 8, 0], [levelId, levelId, levelId]) },
            OpaquePlanViews = new HashSet<int> { viewId },
        });

        var outline = PlanPrinter.CollectLevel(document, levelId, viewId)!.FurnitureLines!;
        Assert.Equal(4, outline.Count);
        Assert.Contains((609.6, 1.75 * 304.8, 304.8, 609.6), outline);
        Assert.DoesNotContain((304.8, 609.6, 609.6, 304.8), outline);
        Assert.Contains((304.8, 0.9999 * 304.8, 609.6, 0.9999 * 304.8), outline);
    }

    [Fact]
    public void CollectLevel_KeepsTheFurnitureOutlineBesideAnEdgeOnFace()
    {
        const int levelId = 500, viewId = 700;
        var geometry = new GeometryData { BrepSolids = [] };
        AddBox(35, 41, -44, 1e-10);
        AddBox(44, 45, -40, 0);
        var furniture = new Element
        {
            Id = 800, CategoryId = (int)BuiltInCategory.OST_Furniture, NativeRootClassName = "FamilyInstance",
            BoundingBox = [35, -44, 0, 45, -38, 1], Geometry = geometry,
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(levelId, "Main", 0), Wall(600, levelId, 30, -45, 50, -45), furniture },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([3, 8, 0], [levelId, levelId, levelId]) },
            OpaquePlanViews = new HashSet<int> { viewId },
        });

        var lines = PlanPrinter.CollectLevel(document, levelId, viewId)!.FurnitureLines!;
        var front = Assert.Single(lines, line => Near(line.Y1, -44) && Near(line.Y2, -44));
        Assert.True(Near(front.X1, 35));
        Assert.True(Near(front.X2, 41));

        static bool Near(double millimetres, double feet) => Math.Abs(millimetres - feet * 304.8) < 1e-5;

        void AddBox(double left, double right, double front, double error)
        {
            int start = geometry.Faces.Count;
            List<double[]> At(double height, double near) =>
                [[left, near, height], [right, near, height], [right, front + 2, height], [left, front + 2, height]];
            var lower = At(0, front + error);
            var upper = At(1, front);
            geometry.Faces.Add(new GeoFace { PlaneSurface = true, Normal = [0, 0, -1], OuterVertices = lower });
            geometry.Faces.Add(new GeoFace { PlaneSurface = true, Normal = [0, 0, 1], OuterVertices = upper });
            double[][] normals = [[0, -1, 0], [1, 0, 0], [0, 1, 0], [-1, 0, 0]];
            for (int i = 0; i < lower.Count; i++)
            {
                int next = (i + 1) % lower.Count;
                geometry.Faces.Add(new GeoFace
                {
                    PlaneSurface = true, Normal = normals[i],
                    OuterVertices = [lower[i], lower[next], upper[next], upper[i]],
                });
            }
            geometry.BrepSolids!.Add(new GeoBrepSolid
            {
                FaceIndices = Enumerable.Range(start, geometry.Faces.Count - start).ToList(), IsClosed = true,
            });
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void CollectLevel_PrintsOnlyExposedSpansOfAnEquipmentStep(bool overhang, bool separateCover)
    {
        const int viewId = 700, levelId = 500;
        var geometry = new GeometryData { BrepSolids = [] };
        if (overhang)
            AddPrism([(0, 0), (7, 0), (7, 6), (1, 6), (1, 5), (6, 5), (6, 2), (3, 2), (3, 1), (0, 1)], 1, 6);
        else
            AddPrism([(0, 0), (6, 0), (6, 4), (3, 4), (3, 2), (0, 2)], 1, 6);
        if (separateCover)
            AddPrism([(2, 5), (4, 5), (4, 6), (2, 6)], 3, 4);

        var view = new Element { Id = viewId };
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DISCIPLINE,
            "VIEW_DISCIPLINE", StorageType.Integer, 1));
        var equipment = new Element
        {
            Id = 800, CategoryId = (int)BuiltInCategory.OST_SpecialityEquipment,
            NativeRootClassName = "FamilyInstance", BoundingBox = [0, 1, 0, overhang ? 7 : 6, 6, 6],
            Geometry = geometry,
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(levelId, "Main", 0), Wall(600, levelId, 0, -1, 10, -1), view, equipment },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([3, 8, 0], [levelId, levelId, levelId]) },
            OpaquePlanViews = new HashSet<int> { viewId },
            UnshadedHiddenLineViews = new HashSet<int> { viewId },
        });

        var lines = PlanPrinter.CollectLevel(document, levelId, viewId)!.FurnitureLines!;
        var step = lines.Where(line => Near(line.X1, 3) && Near(line.X2, 3)).OrderBy(line => line.Y1).ToArray();
        if (overhang)
            Assert.Empty(step);
        else if (separateCover)
            Assert.Collection(step, line => AssertSpan((line.Y1, line.Y2), 1, 3),
                line => AssertSpan((line.Y1, line.Y2), 4, 6));
        else
        {
            var span = Assert.Single(step);
            AssertSpan((span.Y1, span.Y2), 1, 6);
        }

        static bool Near(double millimetres, double feet) => Math.Abs(millimetres - 304.8 * feet) < 1e-5;

        static void AssertSpan((double Start, double End) span, double start, double end)
        {
            Assert.True(Near(span.Start, start));
            Assert.True(Near(span.End, end));
        }

        void AddPrism((double X, double Z)[] profile, double near, double far)
        {
            int start = geometry.Faces.Count;
            var front = profile.Select(p => new[] { p.X, near, p.Z }).ToList();
            var back = profile.Select(p => new[] { p.X, far, p.Z }).ToList();
            geometry.Faces.Add(new GeoFace { PlaneSurface = true, Normal = [0, -1, 0], OuterVertices = front });
            geometry.Faces.Add(new GeoFace { PlaneSurface = true, Normal = [0, 1, 0], OuterVertices = back });
            for (int i = 0; i < profile.Length; i++)
            {
                int j = (i + 1) % profile.Length;
                geometry.Faces.Add(new GeoFace
                {
                    PlaneSurface = true, Normal = [Math.Sign(profile[j].Z - profile[i].Z), 0,
                        Math.Sign(profile[i].X - profile[j].X)], OuterVertices = [front[i], front[j], back[j], back[i]],
                });
            }
            geometry.BrepSolids!.Add(new GeoBrepSolid
            {
                FaceIndices = Enumerable.Range(start, geometry.Faces.Count - start).ToList(), IsClosed = true,
            });
        }
    }

    [Theory]
    [InlineData(2, false, true)]
    [InlineData(1, false, false)]
    [InlineData(3, false, false)]
    [InlineData(2, true, false)]
    public void CollectLevel_UsesMediumFixtureOutlineWhenTheModelBodyIsExcluded(
        int detail, bool hasVisibleBody, bool drawsRegion)
    {
        const int viewId = 700;
        var view = new Element { Id = viewId };
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        var fixture = new Element
        {
            Id = 800,
            CategoryId = (int)BuiltInCategory.OST_PlumbingFixtures,
            BoundingBox = [1, 1, 0, 3, 2, 1],
            Geometry = new GeometryData
            {
                Faces =
                [
                    new GeoFace
                    {
                        GeometryNode = 1,
                        ExcludedFromTopPlan = !hasVisibleBody,
                        OuterVertices = [[1, 1, 1], [3, 1, 1], [3, 2, 1], [1, 2, 1]],
                    },
                ],
            },
            PlacedPlanFixtureGraphics = new PlanFixtureGraphics([], [], new PlanFixtureProjection(
                [new StyledModelLine([1, 1, 1], [3, 1, 1], 55)],
                [[[1, 1, 1], [3, 1, 1], [3, 2, 1], [1, 2, 1]]])),
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(500, "Main", 0), Wall(600, 500, 0, 0, 10, 0), view, fixture },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 8, 0], [500, 500, 500]) },
            OpaquePlanViews = new HashSet<int> { viewId },
        });

        var plan = PlanPrinter.CollectLevel(document, 500, viewId)!;
        Assert.Equal(drawsRegion, plan.FixtureLines is { Count: 1 });
        Assert.Equal(!drawsRegion, plan.FurnitureLines is { Count: > 0 });
        Assert.Single(plan.FurnitureFillRings!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CollectLevel_CombinesLineOnlyFixtureSymbolsWithVisibleModelFaces(bool visibleCap)
    {
        const int viewId = 700;
        var view = new Element { Id = viewId };
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 2);
        var body = new GeoFace
        {
            GeometryNode = 1, ExcludedFromTopPlan = true,
            OuterVertices = [[1, 1, 1], [6, 1, 1], [6, 3, 1], [1, 3, 1]],
        };
        var inactiveCap = new GeoFace
        {
            GeometryNode = -2, OuterVertices = [[4, 1, 2], [5, 1, 2], [5, 2, 2], [4, 2, 2]],
        };
        var cap = new GeoFace
        {
            GeometryNode = 3, OuterVertices = [[1, 1, 2], [2, 1, 2], [2, 2, 2], [1, 2, 2]],
        };
        var fixture = new Element
        {
            Id = 800, CategoryId = (int)BuiltInCategory.OST_PlumbingFixtures, BoundingBox = [1, 1, 0, 6, 3, 2],
            Geometry = new GeometryData { Faces = visibleCap ? [body, inactiveCap, cap] : [body, inactiveCap] },
            PlacedPlanFixtureGraphics = new PlanFixtureGraphics([], [], new PlanFixtureProjection(
                [new StyledModelLine([1, 3, 1], [6, 3, 1], 55)], [])),
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(500, "Main", 0), Wall(600, 500, 0, 0, 10, 0), view, fixture],
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 8, 0], [500, 500, 500]) },
            OpaquePlanViews = new HashSet<int> { viewId },
        });

        var plan = PlanPrinter.CollectLevel(document, 500, viewId)!;

        Assert.Equal(55, Assert.Single(plan.FixtureLines!).StyleId);
        Assert.Equal(visibleCap, plan.FurnitureLines is { Count: > 0 });
        Assert.Equal(visibleCap, plan.FurnitureFillRings is { Count: 1 });
        Assert.All(plan.FurnitureLines ?? [], line => Assert.True(Math.Max(line.X1, line.X2) < 3 * 304.8));
    }

    [SkippableTheory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void DrawPlanLightingTags_UsesTheVisibleFixturesTypeMark(bool hidden, bool printed)
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("No TrueType font was found on this machine.");
        const int view = 10, fixtureId = 20, fixtureType = 30, symbol = 40;
        var fixture = new Element { Id = fixtureId, CategoryId = (int)BuiltInCategory.OST_LightingFixtures, TypeId = fixtureType };
        var type = new Element { Id = fixtureType };
        Add(fixture, BuiltInParameter.ALL_MODEL_TYPE_MARK, StorageType.String, "X");
        Add(type, BuiltInParameter.ALL_MODEL_TYPE_MARK, StorageType.String, "Q");
        var label = new TfBlockDeserializer.TitleBlockLabel(0, 0, 0, 0, 1, 1, 0, 0.01, 0.08, 1, 0,
            (int)BuiltInParameter.ALL_MODEL_TYPE_MARK, "", "");
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [fixture, type],
            PlanLightingTags = new Dictionary<int, List<RevitFileInfo.PlanLightingTag>> { [view] = [new(fixtureId, symbol, 1, 1)] },
            PlanOpeningTagStyles = new Dictionary<int, RevitFileInfo.PlanOpeningTagStyle> { [symbol] = new(label, 10, [], []) },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = hidden ? [fixtureId] : [] },
        });
        var page = new PdfDocument { Font = font }.AddPage(PdfPageSize.A3);
        PlanPrinter.DrawPlanLightingTags(page, document, view, x => x / 100, y => y / 100);

        Assert.Equal(printed, page.Content.Contains($"<{font.GlyphOf('Q'):X4}> Tj", StringComparison.Ordinal));
        Assert.DoesNotContain($"<{font.GlyphOf('X'):X4}> Tj", page.Content);
    }

    [Theory]
    [InlineData(8, 2, 500, false, true)]
    [InlineData(1, 2, 500, false, false)]
    [InlineData(8, 3, 500, false, false)]
    [InlineData(8, 2, 501, false, false)]
    [InlineData(8, 2, 500, true, false)]
    public void CollectLevel_PrintsTheSavedLightingSymbolInItsElectricalPlan(
        int discipline, int detail, int familyLevel, bool hidden, bool printed)
    {
        const int viewId = 700, fixtureId = 800, levelId = 500;
        var view = new Element { Id = viewId };
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, discipline);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        var fixture = new Element
        {
            Id = fixtureId,
            NativeRootClassName = "FamilyInstance",
            CategoryId = (int)BuiltInCategory.OST_LightingFixtures,
            PlacedPlanFixtureGraphics = new PlanFixtureGraphics([], [],
                new PlanFixtureProjection([new StyledModelLine([1, 1, 9], [2, 2, 9], 55)], [])),
        };
        Add(fixture, BuiltInParameter.FAMILY_LEVEL_PARAM, StorageType.ElementId, familyLevel);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(levelId, "Main", 0), Wall(600, levelId, 0, 0, 10, 0), view, fixture },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [viewId] = hidden ? [fixtureId] : [] },
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, levelId, viewId));
        if (printed)
            Assert.Equal((304.8, 304.8, 609.6, 609.6, 55), Assert.Single(content.FixtureLines!));
        else
            Assert.Null(content.FixtureLines);
    }

    [Theory]
    [InlineData(7, 9, true)]
    [InlineData(11, 13, true)]
    [InlineData(13, 15, false)]
    [InlineData(2, 4, false)]
    public void CollectLevel_UsesTheElectricalPlanRangeForPlacedLighting(double bottom, double top, bool visible)
    {
        const int levelId = 500, viewId = 700;
        var view = new Element { Id = viewId };
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 8);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 2);
        var fixture = new Element
        {
            Id = 800, NativeRootClassName = "FamilyInstance", CategoryId = (int)BuiltInCategory.OST_LightingFixtures,
            PlacedPlanFixtureGraphics = new PlanFixtureGraphics([], [],
                new PlanFixtureProjection([new StyledModelLine([1, 1, 9], [2, 2, 9], 55)], [])
                { CircularRims = [([1, 1, 9], 0.5)] })
                { PlacedHeightRange = (bottom, top) },
        };
        // The family is referenced to another level. The drawing follows the saved plan range.
        Add(fixture, BuiltInParameter.FAMILY_LEVEL_PARAM, StorageType.ElementId, 501);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(levelId, "Main", 0), Wall(600, levelId, 0, 0, 10, 0), view, fixture },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([7, 12, 5], [levelId, levelId, levelId]) },
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, levelId, viewId));

        Assert.Equal(visible, content.FixtureLines is { Count: 1 });
        Assert.Equal(visible, content.FixtureCircles is { Count: 1 });
    }

    [Theory]
    [InlineData(2, 2.0, 1.5, false, true, false, true)]
    [InlineData(2, 3.5, 1.5, false, true, false, false)]
    [InlineData(2, 2.0, 2.5, false, true, false, false)]
    [InlineData(2, 2.0, 1.5, true, true, false, false)]
    [InlineData(3, 2.0, 1.5, false, true, false, false)]
    [InlineData(2, 2.0, 1.5, false, false, true, true)]
    [InlineData(2, 2.0, 1.5, false, true, true, false)]
    public void CollectLevel_UsesMediumFurnitureSymbolWhenTheMaskCoversTheSurvivingBody(
        int detail, double right, double height, bool hidden, bool bodyVisible, bool concave, bool drawsSymbol)
    {
        const int viewId = 700, furnitureId = 800;
        var view = new Element { Id = viewId };
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        List<double[]> mask = concave
            ? [[1, 1, 2], [3, 1, 2], [2, 1.8, 2], [3, 3, 2], [1, 3, 2]]
            : [[1, 1, 2], [3, 1, 2], [3, 3, 2], [1, 3, 2]];
        var furniture = new Element
        {
            Id = furnitureId, CategoryId = (int)BuiltInCategory.OST_Furniture,
            BoundingBox = [1, 1, 0, Math.Max(right, 3), 3, Math.Max(height, 2)],
            Geometry = new GeometryData
            {
                Faces =
                [
                    new GeoFace
                    {
                        ExcludedFromTopPlan = true,
                        OuterVertices = [[1, 1, 2], [3, 1, 2], [3, 3, 2], [1, 3, 2]],
                    },
                    new GeoFace
                    {
                        ExcludedFromTopPlan = !bodyVisible,
                        OuterVertices = [[1.5, 1.5, height], [right, 1.5, height], [right, 2, height], [1.5, 2, height]],
                    },
                ],
            },
            PlacedPlanFixtureGraphics = new PlanFixtureGraphics([], [], new PlanFixtureProjection(
                [new StyledModelLine([1, 1, 2], [3, 1, 2], 55)],
                [mask])),
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(500, "Main", 0), Wall(600, 500, 0, 0, 10, 0), view, furniture },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 8, 0], [500, 500, 500]) },
            OpaquePlanViews = new HashSet<int> { viewId },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [viewId] = hidden ? [furnitureId] : [] },
        });

        var plan = PlanPrinter.CollectLevel(document, 500, viewId)!;
        Assert.Equal(drawsSymbol, plan.FixtureLines is { Count: 1 });
        Assert.Equal(!drawsSymbol && !hidden, plan.FurnitureLines is { Count: > 0 });
        if (hidden) Assert.Empty(plan.FurnitureFillRings!);
        else Assert.Single(plan.FurnitureFillRings!);
    }

    [Theory]
    [InlineData(2, 3, 1, false, 2)]
    [InlineData(2, 3, 2, false, 3)]
    [InlineData(2, 3, 3, false, 3)]
    [InlineData(2, 3, 1, true, 3)]
    [InlineData(0, 5, 1, false, 0)]
    public void CollectLevel_ClipsFurnitureBehindAnOpaqueSymbolAtItsSavedHeight(
        double left, double right, double bodyHeight, bool hideMask, double visibleLength)
    {
        const int level = 500, viewId = 700, coverId = 801;
        var view = new Element { Id = viewId };
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 2);
        List<double[]> mask = [[left, 0, 2], [right, 0, 2], [right, 3, 2], [left, 3, 2]];
        var cover = new Element
        {
            Id = coverId, CategoryId = (int)BuiltInCategory.OST_Furniture,
            NativeRootClassName = "FamilyInstance", BoundingBox = [left, 0, 0, right, 3, 2],
            Geometry = new GeometryData
            {
                Faces = [new GeoFace { OuterVertices = mask, ExcludedFromTopPlan = true }],
            },
            PlacedPlanFixtureGraphics = new PlanFixtureGraphics([], [], new PlanFixtureProjection([], [mask])),
        };

        List<double[]> bottom = [[1, 1, 0], [4, 1, 0], [4, 2, 0], [1, 2, 0]];
        var top = bottom.Select(point => new[] { point[0], point[1], bodyHeight }).ToList();
        List<GeoFace> faces =
            [new() { PlaneSurface = true, Normal = [0, 0, -1], OuterVertices = bottom },
             new() { PlaneSurface = true, Normal = [0, 0, 1], OuterVertices = top }];
        for (int i = 0; i < top.Count; i++)
        {
            int next = (i + 1) % top.Count;
            faces.Add(new GeoFace
            {
                PlaneSurface = true, Normal = [top[next][1] - top[i][1], top[i][0] - top[next][0], 0],
                OuterVertices = [bottom[i], bottom[next], top[next], top[i]],
            });
        }
        var body = new Element
        {
            Id = 800, CategoryId = (int)BuiltInCategory.OST_Furniture,
            NativeRootClassName = "FamilyInstance", BoundingBox = [1, 1, 0, 4, 2, bodyHeight],
            Geometry = new GeometryData
            {
                Faces = faces,
                BrepSolids = [new() { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] }],
            },
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(level, "Main", 0), Wall(600, level, 0, 0, 10, 0), view, body, cover },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 8, 0], [level, level, level]) },
            OpaquePlanViews = new HashSet<int> { viewId },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [viewId] = hideMask ? [coverId] : [] },
        });

        var lines = PlanPrinter.CollectLevel(document, level, viewId)!.FurnitureLines!;
        double length = lines.Where(line => Math.Abs(line.Y1 - 304.8) < 1e-5 && Math.Abs(line.Y2 - 304.8) < 1e-5)
            .Sum(line => Math.Abs(line.X2 - line.X1));
        Assert.InRange(length, visibleLength * 304.8 - 5, visibleLength * 304.8 + 5);
        if (visibleLength == 0) Assert.Empty(lines);
    }

    [Theory]
    [InlineData(3, 2, false, 1)]
    [InlineData(5, 2, false, 0)]
    [InlineData(3, 3, false, 3)]
    [InlineData(3, 2, true, 3)]
    public void CollectLevel_ClipsGenericModelAtTheHeightOfOpaqueCasework(
        double right, double fixtureTop, bool hidden, double visibleLength)
    {
        const int levelId = 500, viewId = 700, caseworkId = 801;
        var view = new Element { Id = viewId };
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 1);
        var cover = new Element
        {
            Id = caseworkId, CategoryId = (int)BuiltInCategory.OST_Casework, NativeRootClassName = "FamilyInstance",
            BoundingBox = [0, 0, 0, right, 3, 2.5],
            Geometry = Box([(0, 0), (right, 0), (right, 3), (0, 3)], 2.5),
        };
        var appliance = new Element
        {
            Id = 800, CategoryId = (int)BuiltInCategory.OST_GenericModel, NativeRootClassName = "FamilyInstance",
            BoundingBox = [1, 1, 0, 4, 2, fixtureTop],
            Geometry = Box([(1, 1), (4, 1), (4, 2), (1, 2)], fixtureTop),
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(levelId, "Main", 0), Wall(600, levelId, 0, 0, 10, 0), view, appliance, cover },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 8, 0], [levelId, levelId, levelId]) },
            OpaquePlanViews = new HashSet<int> { viewId },
            UnshadedHiddenLineViews = new HashSet<int> { viewId },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [viewId] = hidden ? [caseworkId] : [] },
        });

        var lines = PlanPrinter.CollectLevel(document, levelId, viewId)!.FurnitureLines!;
        double length = lines.Where(line => Math.Abs(line.Y1 - 304.8) < 1e-5 && Math.Abs(line.Y2 - 304.8) < 1e-5)
            .Sum(line => Math.Abs(line.X2 - line.X1));
        Assert.InRange(length, visibleLength * 304.8 - 5, visibleLength * 304.8 + 5);

        static GeometryData Box((double X, double Y)[] ring, double height)
        {
            var geometry = ExtrudePlanRing(ring);
            foreach (var face in geometry.Faces)
            {
                face.PlaneSurface = true;
                face.OuterVertices = face.OuterVertices!.Select(p => new[] { p[0], p[1], p[2] * height / 8 }).ToList();
            }
            geometry.BrepSolids = [new() { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] }];
            return geometry;
        }
    }

    [Theory]
    [InlineData(-4, false, true, true)]
    [InlineData(-4, false, false, true)]
    [InlineData(500, false, true, false)]
    [InlineData(-4, true, true, false)]
    public void CollectLevel_PrintsSavedFixtureLinesAndMasksWithinTheViewRange(int bottom, bool hidden, bool opaque, bool visible)
    {
        const int view = 700, fixtureId = 800, styleId = 55;
        var fixture = new Element
        {
            Id = fixtureId, CategoryId = (int)BuiltInCategory.OST_PlumbingFixtures,
            BoundingBox = [1, 1, -1, 2, 2, -1],
            PlacedPlanFixtureGraphics = new PlanFixtureGraphics(
                [new StyledModelLine([1, 1, -1], [2, 2, -1], styleId)],
                [[[1, 1, -1], [1, 2, -1], [2, 2, -1], [2, 1, -1]]]),
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(500, "Main", 0), Wall(600, 500, 0, 0, 10, 0), fixture },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([4, 8, 0, 0, 0], [500, 500, bottom, bottom, -1]) },
            OpaquePlanViews = opaque ? new HashSet<int> { view } : new HashSet<int>(),
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = hidden ? [fixtureId] : [] },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
                { [styleId] = ((int)BuiltInCategory.OST_PlumbingFixtures, -1, 1, 1, 255, -1) },
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, 500, view));
        Assert.Equal(visible, content.FixtureLines is { Count: 1 });
        Assert.Equal(visible && opaque ? 1 : 0, content.FurnitureFillRings!.Count);
        var page = new PdfDocument().AddPage(PdfPageSize.A4.Landscape);
        PlanPrinter.DrawContent(page, content, 100, 10, 10, document: document, planViewId: view);
        Assert.Equal(visible, page.Content.Contains("1 0 0 RG", StringComparison.Ordinal));
    }

    [SkippableFact]
    public void SampleFile_Level1FurnitureIsASilhouette()
    {
        // The plan silhouettes each piece of furniture: the boundary of the union of its faces on a 5 mm grid, so a
        // chair keeps its non-convex plan shape (the back, the gap between legs) that a single top face loses.
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);

        var content = PlanPrinter.CollectLevel(document, 311);

        Assert.NotNull(content);
        Assert.NotNull(content!.FurnitureLines);
        Assert.True(content.FurnitureLines!.Count > 100,
            $"Level 1 furniture silhouette drew {content.FurnitureLines.Count} segments");
        // The silhouette itself is traced on the 5 mm grid; the longer runs are the inner loops of a top face
        // (the bathtub basin), which the reference also inks.
        int grid = content.FurnitureLines!.Count(line =>
            Math.Abs(line.X2 - line.X1) + Math.Abs(line.Y2 - line.Y1) <= 5.01);
        Assert.True(grid > content.FurnitureLines.Count * 0.9,
            $"{grid} of {content.FurnitureLines.Count} furniture lines are grid edges");
        Assert.Contains(content.FurnitureLines, line =>
            Math.Abs(line.X2 - line.X1) + Math.Abs(line.Y2 - line.Y1) > 5.01);
    }

    [SkippableFact]
    public void SampleFile_Level1PlanDrawsTheRecessedPlateRims()
    {
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("The 2022 architectural sample is unavailable.");
        var document = RvtDocument.Open(path);
        var lines = PlanPrinter.CollectLevel(document, 311, 312)!.FurnitureLines!;

        // The native Level 1 DXF has two semicircles of radius 98.057 mm per plate.
        const double radius = 98.057;
        foreach (int id in new[] { 994782, 997032, 997050, 997068, 997114, 997116, 997118, 997120 })
        {
            var box = Assert.IsType<double[]>(document.GetElement(id)?.BoundingBox);
            double cx = (box[0] + box[3]) * 304.8 / 2;
            double cy = (box[1] + box[4]) * 304.8 / 2;
            double length = lines.Where(line => OnRim(line.X1, line.Y1) && OnRim(line.X2, line.Y2))
                .Sum(line => Math.Sqrt(Math.Pow(line.X2 - line.X1, 2) + Math.Pow(line.Y2 - line.Y1, 2)));
            Assert.InRange(length, 0.98 * 2 * Math.PI * radius, 1.02 * 2 * Math.PI * radius);

            bool OnRim(double x, double y) =>
                Math.Abs(Math.Sqrt(Math.Pow(x - cx, 2) + Math.Pow(y - cy, 2)) - radius) <= 0.1;
        }
    }

    [Fact]
    public void CollectLevel_ReadsAStairByItsBaseLevel()
    {
        // A stair names its base level (STAIRS_BASE_LEVEL_PARAM), not a level: the plan of that level
        // draws its treads, the way the reference draws every stair of the level.
        var stair = new Element { Id = 801, Name = "Stair", CategoryId = (int)BuiltInCategory.OST_Stairs };
        Add(stair, BuiltInParameter.STAIRS_BASE_LEVEL_PARAM, StorageType.ElementId, 500);
        stair.Geometry = new GeometryData
        {
            Faces =
            [
                new GeoFace
                {
                    Normal = [0, 0, 1],
                    OuterVertices = [[3, 0, 1], [4, 0, 1], [4, 1, 1], [3, 1, 1]],
                },
            ],
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(500, "Level 1", 0), Wall(600, 500, 0, 0, 10, 0), stair },
        });

        var content = PlanPrinter.CollectLevel(document, 500);

        Assert.NotNull(content);
        Assert.Single(content!.Furniture);
    }

    [SkippableFact]
    public void SampleFile_Level1PlanDrawsTheStairTreads()
    {
        // The file's main stair (665557) names Level 1 (311) as its base level: the Level 1 plan collects
        // its tread outlines (x 11602..13062 mm), which the reference draws.
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);

        var content = PlanPrinter.CollectLevel(document, 311);

        Assert.NotNull(content);
        Assert.Contains(content!.Furniture, outline => outline.All(point => point.X > 9000));
    }

    [SkippableFact]
    public void SampleFile_Level1ViewportUsesSavedStairGraphics()
    {
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);
        var content = PlanPrinter.CollectLevel(document, 311, 312)!;
        var run = document.GetElement(665560)!.SerializedStairRunInput!.Plan!;
        Assert.Equal(17, run.Treads.Length);
        Assert.Equal(2.69936, run.Treads[5].Y1, 5);

        var styles = document.RawData.GraphicsStylePens!;
        var lines = content.FixtureLines!;
        var mark = lines.Where(line => styles[line.StyleId].CategoryId == (int)BuiltInCategory.OST_StairsCutMarks).ToArray();
        Assert.Equal(5, mark.Length);
        Assert.Equal(3.92255 * 304.8, Math.Abs(mark[0].X1 - mark[^1].X2), 2);
        Assert.Equal(Math.Abs(mark[0].X1 - mark[^1].X2), Math.Abs(mark[0].Y1 - mark[^1].Y2), 5);
        // Above the cut the sides follow the slope, so their dashes are fitted along the sloped length.
        var aboveCut = Assert.IsType<List<PlanPrinter.ProjectedStairStroke>>(content.StairOutlineStrokes);
        Assert.All(aboveCut, stroke =>
        {
            Assert.Equal((int)BuiltInCategory.OST_StairsOutlinesAboveCut, styles[stroke.StyleId].CategoryId);
            Assert.InRange(stroke.Projection, 0.5, 0.999);
        });
        var railBounds = document.GetElement(665842)!.BoundingBox!;
        double outerRailX = railBounds[3] * 304.8;
        Assert.Contains(lines, line => styles[line.StyleId].CategoryId == (int)BuiltInCategory.OST_RailingTopRail
            && Math.Abs(line.X1 - outerRailX) < 0.001 && Math.Abs(line.X2 - outerRailX) < 0.001);
        var railStrokes = Assert.IsType<List<PlanPrinter.ProjectedStairStroke>>(content.StairRailStrokes);
        var topRail = railStrokes.Where(stroke => styles[stroke.StyleId].CategoryId == (int)BuiltInCategory.OST_RailingTopRailAboveCut).ToArray();
        Assert.Equal(2, topRail.Length);
        var outer = Assert.Single(topRail, stroke =>
            Math.Abs(stroke.Start.X - outerRailX) < 0.001 && Math.Abs(stroke.End.X - outerRailX) < 0.001);
        Assert.Equal(railBounds[1] * 304.8, Math.Min(outer.Start.Y, outer.End.Y), 5);
        Assert.Equal(0.877418, outer.Projection, 6);
        var wireStrokes = railStrokes.Where(stroke => styles[stroke.StyleId].CategoryId == (int)BuiltInCategory.OST_StairsRailingAboveCut).ToList();
        Assert.Equal(16, wireStrokes.Count);
        Assert.All(wireStrokes, stroke =>
        {
            Assert.Equal(0.877418, stroke.Projection, 6);
            Assert.Equal(stroke.Start.X, stroke.End.X, 7);
        });
        Assert.Equal(2, wireStrokes.Select(stroke => Math.Round(stroke.Start.X, 5)).Distinct().Count());
        document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>>
            { [312] = [(int)BuiltInCategory.OST_StairsRailingAboveCut] };
        var withoutWires = PlanPrinter.CollectLevel(document, 311, 312)!;
        Assert.Equal(topRail, withoutWires.StairRailStrokes);
        document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>>
            { [312] = [(int)BuiltInCategory.OST_RailingTopRailAboveCut] };
        var withoutTopRailAbove = PlanPrinter.CollectLevel(document, 311, 312)!;
        Assert.Equal(wireStrokes, withoutTopRailAbove.StairRailStrokes);
        Assert.DoesNotContain(withoutTopRailAbove.FixtureLines!,
            line => styles[line.StyleId].CategoryId == (int)BuiltInCategory.OST_RailingTopRailAboveCut);
        Assert.DoesNotContain(content.Furniture, ring => ring.All(point => point.X > 11600 && point.X < 13100));
        var exterior = document.GetElement(513309)!.SerializedStairRunInput!.Plan!.Treads;
        Assert.Equal(4, exterior.Length);
        Assert.Contains(content.FurnitureFillRings!, ring => ring.Count == 4
            && ring.Contains((exterior[0].X1 * 304.8, exterior[0].Y1 * 304.8))
            && ring.Contains((exterior[^1].X2 * 304.8, exterior[^1].Y2 * 304.8)));
        Assert.Contains(lines, line => styles[line.StyleId].CategoryId == (int)BuiltInCategory.OST_StairsNosingLines
            && line.X1 == exterior[1].X1 * 304.8 && line.Y1 == exterior[1].Y1 * 304.8);
    }

    [SkippableFact]
    public void SampleFile_Level2ViewportUsesSavedDescendingStairGraphics()
    {
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);
        const int level = 245423;
        const int view = 245424;
        var plan = document.GetElement(665560)!.SerializedStairRunInput!.Plan!;
        Assert.True(plan.Treads[0].Elevation < PlanPrinter.GetPlanRange(document, level, view)!.Value.Bottom);
        var pathAnnotation = Assert.Single(document.RawData.PlanStairPaths![view], annotation => annotation.HostId == 665557);
        Assert.Equal(3, plan.Center.Length);
        // The fixture is the same model with different element ids: the saved run centre can differ from the
        // sample project's by a few millimetres, so the literals are checked with a 0.01 ft (3 mm) tolerance.
        Assert.True(Math.Abs(plan.Center[2].X1 - 40.89279) < 0.01,
            $"run centre X {plan.Center[2].X1:F5} ft, expected 40.89279");
        Assert.True(Math.Abs(plan.Center[2].Y1 + 8.54264) < 0.01,
            $"run centre Y {plan.Center[2].Y1:F5} ft, expected -8.54264");

        var content = PlanPrinter.CollectLevel(document, level, view)!;
        var styles = document.RawData.GraphicsStylePens!;
        var lines = content.FixtureLines!;
        var rail = Assert.Single(document.Elements, element => element is
            { RootClassName: "TopRail", SerializedOwningElementId: int ownerId }
            && document.GetElement(ownerId)?.SerializedRailingStairHostId == pathAnnotation.HostId);
        double innerRailX = rail.BoundingBox![3] * 304.8;
        var tread = plan.Treads[6];
        double treadY = tread.Y1 * 304.8;
        double outerNosingX = tread.X1 * 304.8;
        var nosing = Assert.Single(lines, line => styles[line.StyleId].CategoryId == (int)BuiltInCategory.OST_StairsNosingLines
            && Math.Abs(line.Y1 - treadY) < 1e-6 && Math.Abs(line.Y2 - treadY) < 1e-6
            && Math.Abs(Math.Max(line.X1, line.X2) - outerNosingX) < 1e-6);
        Assert.Equal(innerRailX, Math.Min(nosing.X1, nosing.X2), 6);
        Assert.Contains(lines, line => styles[line.StyleId].CategoryId == (int)BuiltInCategory.OST_RailingTopRail
            && Math.Abs(line.X1 - innerRailX) < 1e-6 && Math.Abs(line.X2 - innerRailX) < 1e-6
            && Math.Min(line.Y1, line.Y2) < treadY && treadY < Math.Max(line.Y1, line.Y2));
        // The arrival floor hides the inner side and the start of the outer one.
        var sides = lines.Where(line => styles[line.StyleId].CategoryId == (int)BuiltInCategory.OST_StairsOutlines).ToList();
        static bool Same(double actual, double feet) => Math.Abs(actual - feet * 304.8) < 1e-6;
        foreach (var edge in plan.Left.Skip(1))
            Assert.Contains(sides, line => Same(line.X1, edge.X1) && Same(line.Y1, edge.Y1)
                && Same(line.X2, edge.X2) && Same(line.Y2, edge.Y2));
        var first = plan.Left[0];
        var uncovered = Assert.Single(sides, line => Same(line.Y1, first.Y1) && Same(line.Y2, first.Y2) && Same(line.X2, first.X2));
        Assert.InRange(uncovered.X1, first.X1 * 304.8 + 1, first.X2 * 304.8 - 1);
        foreach (var edge in plan.Right)
            Assert.DoesNotContain(sides, line => Same(line.Y1, edge.Y1) && Same(line.Y2, edge.Y2));
        var mask = Assert.Single(content.FloorClippedStairFills!.Select(fill => fill.Ring), ring =>
            ring.Contains((plan.Treads[0].X1 * 304.8, plan.Treads[0].Y1 * 304.8))
            && ring.Contains((plan.Treads[^1].X2 * 304.8, plan.Treads[^1].Y2 * 304.8)));
        Assert.Equal(plan.Left.Length + plan.Right.Length + 2, mask.Count);
        Assert.True(PlanPrinter.SignedArea(mask) > 0);

        var pdf = new PdfDocument();
        var page = pdf.AddPage(PdfPageSize.A1.Landscape);
        PlanPrinter.DrawStairPaths(page, document, view, level, content, 100, 0, 0);
        Assert.Equal(4, page.Content.Split(" l S\n", StringSplitOptions.None).Length - 1);

        document.RawData.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = [rail.Id] };
        var withoutRail = PlanPrinter.CollectLevel(document, level, view)!;
        // Without the rail the nosing runs on to the edge of the arrival floor, where the outer side starts too.
        var open = Assert.Single(withoutRail.FixtureLines!, line =>
            styles[line.StyleId].CategoryId == (int)BuiltInCategory.OST_StairsNosingLines
            && Math.Abs(line.Y1 - treadY) < 1e-6 && Math.Abs(line.Y2 - treadY) < 1e-6);
        Assert.Equal(outerNosingX, Math.Max(open.X1, open.X2), 6);
        Assert.Equal(uncovered.X1, Math.Min(open.X1, open.X2), 0);
        Assert.True(Math.Min(open.X1, open.X2) < innerRailX);

        document.RawData.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = [pathAnnotation.Id] };
        var hidden = pdf.AddPage(PdfPageSize.A1.Landscape);
        PlanPrinter.DrawStairPaths(hidden, document, view, level, content, 100, 0, 0);
        Assert.Empty(hidden.Content);
    }

    [SkippableFact]
    public void SampleFile_Level1ViewportDrawsItsOwnDescendingStairPath()
    {
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);
        var content = PlanPrinter.CollectLevel(document, 311, 312)!;
        var annotation = Assert.Single(document.RawData.PlanStairPaths![312]);
        Assert.Equal(513460, annotation.Id);
        Assert.Equal(513254, annotation.HostId);
        Assert.Equal("DN", annotation.DownText);
        Assert.True(annotation.OpaqueText);
        Assert.Equal(1.25, annotation.ArrowSize * 304.8, 8);
        var pdf = new PdfDocument { Font = PdfFonts.TryFind(out _) };
        var page = pdf.AddPage(PdfPageSize.A1.Landscape);
        PlanPrinter.DrawStairPaths(page, document, 312, 311, content, 100, 0, 0);
        Assert.Equal(4, page.Content.Split(" l S\n", StringSplitOptions.None).Length - 1);
        if (pdf.Font != null)
        {
            int mask = page.Content.IndexOf(" re f\n", StringComparison.Ordinal);
            int text = page.Content.IndexOf(" Tj", StringComparison.Ordinal);
            Assert.Contains("1 g\n", page.Content);
            Assert.True(mask >= 0 && mask < text);

            document.RawData.PlanStairPaths![312][0] = annotation with { OpaqueText = false };
            var transparent = pdf.AddPage(PdfPageSize.A1.Landscape);
            PlanPrinter.DrawStairPaths(transparent, document, 312, 311, content, 100, 0, 0);
            Assert.Contains(" Tj", transparent.Content);
            Assert.DoesNotContain(" re f\n", transparent.Content);
        }

        var hidden = pdf.AddPage(PdfPageSize.A1.Landscape);
        document.RawData.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [312] = [annotation.Id] };
        PlanPrinter.DrawStairPaths(hidden, document, 312, 311, content, 100, 0, 0);
        Assert.Empty(hidden.Content);
    }

    [Fact]
    public void WrapPlanNoteText_CountsTrailingSpaceBeforeLineBreak()
    {
        var page = new PdfDocument().AddPage(PdfPageSize.A4);
        const double size = 3;
        double width = page.MeasureText("Walking bridge", size) + page.MeasureText(" ", size) / 2;

        Assert.Equal(["Walking", "bridge to", "carport"],
            PlanPrinter.WrapPlanNoteText(page, "Walking bridge to carport", size, width, wrap: true));
        Assert.Equal(["Walking bridge to carport"],
            PlanPrinter.WrapPlanNoteText(page, "Walking bridge to carport", size, width, wrap: false));
    }

    [Fact]
    public void WrapPlanNoteText_CountsTheSpacesAParagraphStartsWith()
    {
        var page = new PdfDocument().AddPage(PdfPageSize.A4);
        const double size = 3;
        double width = page.MeasureText("Spread footing (F)", size) + page.MeasureText(" ", size) / 2;

        Assert.Equal(["Spread footing (F)"],
            PlanPrinter.WrapPlanNoteText(page, "Spread footing (F)", size, width, wrap: true));
        Assert.Equal([" Spread footing", "(F)"],
            PlanPrinter.WrapPlanNoteText(page, " Spread footing (F)", size, width, wrap: true));
        // A first word too wide for the line stays on it rather than leaving an empty line before it.
        Assert.Equal(["  Spread", "footing"],
            PlanPrinter.WrapPlanNoteText(page, "  Spread footing", size, page.MeasureText("footing", size), wrap: true));
        // A caller that splits long words never cuts a word that fits because of the indent.
        Assert.Equal(["footing"], PlanPrinter.WrapPlanNoteText(page, "  footing", size,
            page.MeasureText("footing", size), wrap: true, breakLongWords: true));
    }

    [Fact]
    public void WrapDraftingNoteText_PreservesSpacesWithinAnAuthoredLine()
    {
        Assert.Equal(["aa  bb", "cc", "", "next"],
            PlanPrinter.WrapDraftingNoteText("aa  bb cc\n\nnext", 6, text => text.Length));
    }

    [Fact]
    public void DrawContent_ClipsWallsToTheCropRect()
    {
        // A wall outside the crop rectangle draws nothing (the scorer counts vectors, not the
        // page clip); a wall inside keeps its filled poche and four inked edges.
        var document = Document(Level(500, "Level 1", 0),
            Wall(600, 500, 0, 0, 10, 0), Wall(601, 500, 20, 0, 30, 0));
        var content = PlanPrinter.CollectLevel(document, 500)!;
        var pdf = new PdfDocument();
        var page = pdf.AddPage(new PdfPageSize(1000, 1000));
        PlanPrinter.DrawContent(page, content, 100, 10, 10, 0.9, null, document, null, (0, -10000, 4000, 10000));

        string text = Content(pdf);
        Assert.Equal(0, Count(text, " h B"));
        Assert.Equal(1, Count(text, " f\n"));
        Assert.Equal(4, Count(text, " l S\n"));
    }

    [Fact]
    public void DrawContent_KeepsGridsPastTheCropRect()
    {
        // Grids run past the crop to their bubbles (the reference draws them to the bubble row), so the
        // crop clip spares them while walls clip: the wall ends at the crop edge, the grid runs on.
        var document = Document(Level(500, "Level 1", 0),
            Wall(600, 500, 0, 0, 40, 0), Grid(700, 0, 0, 30, 0));
        var content = PlanPrinter.CollectLevel(document, 500)!;
        var pdf = new PdfDocument();
        var page = pdf.AddPage(new PdfPageSize(1000, 1000));
        PlanPrinter.DrawContent(page, content, 100, 10, 10, 0.9, null, document, null, (0, -1000, 3048, 1000));

        string text = Content(pdf);
        double maxX = 0;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
            text, @"([\d.]+) ([\d.]+) m ([\d.]+) ([\d.]+) l S"))
            maxX = Math.Max(maxX, double.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture));
        // The clipped wall ends at content x 3048 mm (~143 pt); the spared grid still runs to 9144 mm (~316 pt).
        Assert.True(maxX > 300, $"Grid line clipped (ends at {maxX} pt).");
    }

    [Fact]
    public void DrawContent_DashesGridsWithTheCenterSegmentPattern()
    {
        // Plan grids dash with the center-segment pattern like elevation grids do (the reference draws
        // dashed centerlines, not solids; a solid fills the dash gaps with unscored extras).
        var document = Document(Level(500, "Level 1", 0),
            Wall(600, 500, 0, 0, 40, 0), Grid(700, 0, 0, 30, 0));
        var content = PlanPrinter.CollectLevel(document, 500)!;
        var pdf = new PdfDocument();
        var page = pdf.AddPage(new PdfPageSize(1000, 1000));
        PlanPrinter.DrawContent(page, content, 100, 10, 10, 0.9, null, document, null, (0, -1000, 3048, 1000));

        string text = Content(pdf);
        Assert.Contains("[36", text);
        Assert.Contains("[] 0 d", text);
    }

    [SkippableFact]
    public void DrawContent_DrawsOneDimensionChainAboveTheWallFace()
    {
        // The reference plan draws a single dimension chain, 780 mm (22.1 pt at 1:100) above the outer
        // wall face; its Level 1 has no bottom, left or right chain. The old rule put the chain 550 mm
        // from the wall's location line and invented three more chains, so every reference segment
        // missed ours by more than the scorer's tolerance.
        var document = Document(Level(500, "Level 1", 0),
            Wall(600, 500, 0, 0, 40, 0),
            Grid(700, 0, -5, 0, 5), Grid(701, 10, -5, 10, 5), Grid(702, 20, -5, 20, 5));
        var content = PlanPrinter.CollectLevel(document, 500)!;
        // A dimension chain is measured with its label, so a plan printed without a font has none.
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("No TrueType font was found on this machine.");
        var pdf = new PdfDocument { Font = font };
        var page = pdf.AddPage(new PdfPageSize(1000, 1000));
        PlanPrinter.DrawContent(page, content, 100, 10, 10, 0.9, null, document);
        string text = Content(pdf);

        var longHorizontals = new List<double>();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
            text, @"([\d.]+) ([\d.]+) m ([\d.]+) ([\d.]+) l"))
        {
            double x0 = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            double y0 = double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            double x1 = double.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
            double y1 = double.Parse(m.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture);
            if (Math.Abs(y1 - y0) < 0.01 && Math.Abs(x1 - x0) > 100) longHorizontals.Add(y0);
        }
        longHorizontals.Sort();

        // Two long horizontals: the wall's outer face and, above it, the one top chain. Its offset beyond
        // the face is 780 mm — the reference's measured 22.1 pt at 1:100 — mapped by the same
        // (content - Min) / scale + origin the renderer uses. Before the fix the list held four chains at
        // the location line + 550 mm instead.
        Assert.Equal(2, longHorizontals.Count);
        double expected = ((100.0 + 780.0 - content.MinY) / 100.0 + 10.0) * 72 / 25.4;
        Assert.Equal(expected, longHorizontals[^1], 1);
    }

    private static double Area(List<(double X, double Y)> points)
    {
        double sum = 0;
        for (int i = 0; i < points.Count; i++)
        {
            var (x1, y1) = points[i];
            var (x2, y2) = points[(i + 1) % points.Count];
            sum += x1 * y2 - x2 * y1;
        }
        return sum / 2;
    }

    private static void Add(Element element, BuiltInParameter id, StorageType storage, object value) =>
        element.Parameters.Add(BipHelpers.MakeBipParam((int)id, id.ToString(), storage, value));

    [Theory]
    [InlineData("Level 1 - Plan", 10, 10)]
    // The view's own level holds nothing to print: no other level stands for it, even at the same height.
    [InlineData("Level 1 - Plan", 11, null)]
    // A name that does not say it is a level plan, and a view without a view range.
    [InlineData("Site", 10, null)]
    [InlineData("Level 1 - Plan", 0, null)]
    public void Views_FindTheLevelOfARenamedLevelPlanFromItsViewRange(string name, int cutLevelId, int? expected)
    {
        var view = new Element { Id = 30, NativeRecordClass = 1005 };
        Add(view, BuiltInParameter.VIEW_NAME, StorageType.String, name);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements =
            {
                Level(10, "Level 1", 0), Level(11, "Level 2", 0), Wall(20, 10, 0, 0, 10, 0), view,
            },
            PlanViewRanges = cutLevelId == 0
                ? null : new Dictionary<int, (double[], int[])> { [30] = ([4], [cutLevelId]) },
        });

        Assert.Equal(expected, PlanPrinter.Views(document).SingleOrDefault()?.LevelId);
    }

    private static Element Level(int id, string name, double elevationFeet)
    {
        var level = new Element { Id = id, Name = name, CategoryId = (int)BuiltInCategory.OST_Levels };
        Add(level, BuiltInParameter.LEVEL_ELEV, StorageType.Double, elevationFeet);
        return level;
    }

    private static Element Wall(int id, int levelId, double x1, double y1, double x2, double y2, double widthFeet = 0.656168)
    {
        var wall = new Element
        {
            Id = id,
            CategoryId = (int)BuiltInCategory.OST_Walls,
            Location = new LocationCurve
            {
                CurveType = "Line",
                StartPoint = [x1, y1, 0],
                EndPoint = [x2, y2, 0],
            },
        };
        Add(wall, BuiltInParameter.LEVEL_PARAM, StorageType.ElementId, levelId);
        Add(wall, BuiltInParameter.WALL_ATTR_WIDTH_PARAM, StorageType.Double, widthFeet);
        return wall;
    }

    private static Element Column(int id, int levelId, double minX, double minY, double maxX, double maxY)
    {
        var column = new Element
        {
            Id = id,
            CategoryId = (int)BuiltInCategory.OST_Columns,
            BoundingBox = [minX, minY, 0, maxX, maxY, 10],
        };
        Add(column, BuiltInParameter.LEVEL_PARAM, StorageType.ElementId, levelId);
        return column;
    }

    [Theory]
    [InlineData(false, false, true)]
    // The rail of a stair railing and a railing with a top rail of its own are drawn elsewhere.
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    // One rail alone is a single solid.
    [InlineData(false, false, true, false)]
    public void CollectLevel_DrawsAFreeStandingRailingAsSeenFromAbove(bool onStair, bool topped, bool seen,
        bool twoRails = true)
    {
        const int levelId = 10, viewId = 30;
        // A rail 1 foot wide over a narrower one, which it hides.
        var geometry = ExtrudePlanRing([(0, 0), (8, 0), (8, 1), (0, 1)]);
        var lower = ExtrudePlanRing([(0, 0.25), (8, 0.25), (8, 0.75), (0, 0.75)]);
        foreach (var vertex in geometry.Faces.SelectMany(face => face.OuterVertices!)) vertex[2] = vertex[2] > 0 ? 3 : 2.5;
        foreach (var vertex in lower.Faces.SelectMany(face => face.OuterVertices!)) vertex[2] = vertex[2] > 0 ? 1 : 0.5;
        geometry.BrepSolids = [new() { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] }];
        if (twoRails)
        {
            geometry.Faces.AddRange(lower.Faces);
            geometry.BrepSolids.Add(new() { IsClosed = true, FaceIndices = [6, 7, 8, 9, 10, 11] });
        }
        var railing = new Element
        {
            Id = 20, CategoryId = (int)BuiltInCategory.OST_StairsRailing, BoundingBox = [0, 0, 0.5, 8, 1, 3],
            Geometry = geometry, SerializedRailingStairHostId = onStair ? 40 : null,
        };
        Add(railing, BuiltInParameter.LEVEL_PARAM, StorageType.ElementId, levelId);
        var elements = new List<Element> { Level(levelId, "First", 0), Wall(21, levelId, 0, 5, 8, 5), railing };
        if (topped)
            elements.Add(new Element
            {
                Id = 22, CategoryId = (int)BuiltInCategory.OST_RailingTopRail, SerializedOwningElementId = 20,
            });
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = elements,
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 8, 0], [levelId, levelId, levelId]) },
            OpaquePlanViews = new HashSet<int> { viewId },
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, levelId, viewId));

        var lines = content.TopViewLines ?? [];
        Assert.Equal(seen, lines.Count > 0);
        Assert.All(lines, line => Assert.Equal((int)BuiltInCategory.OST_StairsRailing, line.CategoryId));
        // Seen whole, the railing leaves no filled faces of its own and masks what is under it.
        Assert.Equal(seen, content.Furniture.Count == 0);
        Assert.Equal(seen, content.FurnitureFillRings is { Count: > 0 });
        // Only the outline of the upper rail shows: no line of the hidden one, 76 and 229 mm from the edge.
        Assert.All(lines.Where(line => line.Y1 == line.Y2), line => Assert.True(
            Math.Abs(line.Y1) < 0.01 || Math.Abs(line.Y1 - 304.8) < 0.01, $"line at {line.Y1}"));
    }

    [Theory]
    // Equipment shows where it starts under the cut (4 feet), in a plan of any discipline.
    [InlineData(BuiltInCategory.OST_ElectricalEquipment, 2.0, 5.0, true, true)]
    [InlineData(BuiltInCategory.OST_ElectricalEquipment, 2.0, 5.0, false, true)]
    [InlineData(BuiltInCategory.OST_ElectricalEquipment, 5.0, 6.0, true, false)]
    [InlineData(BuiltInCategory.OST_ElectricalEquipment, -3.0, -1.0, true, false)]
    // A light with no symbol of its own shows up to the top of the range (8 feet), in an electrical plan only.
    [InlineData(BuiltInCategory.OST_LightingFixtures, 5.0, 6.0, true, true)]
    [InlineData(BuiltInCategory.OST_LightingFixtures, 9.0, 10.0, true, false)]
    [InlineData(BuiltInCategory.OST_LightingFixtures, 5.0, 6.0, false, false)]
    // A symbol cut to the bounds of its instance can leave a solid open: its outline remains.
    [InlineData(BuiltInCategory.OST_LightingFixtures, 5.0, 6.0, true, true, true)]
    // A light with a plan symbol draws that instead, and only a Medium plan draws the body of one without.
    [InlineData(BuiltInCategory.OST_LightingFixtures, 5.0, 6.0, true, false, false, true)]
    [InlineData(BuiltInCategory.OST_LightingFixtures, 5.0, 6.0, true, false, false, false, 3)]
    [InlineData(BuiltInCategory.OST_ElectricalEquipment, 2.0, 5.0, true, true, false, false, 3)]
    // The body decides, not the outline of the header, which here reaches down into the range.
    [InlineData(BuiltInCategory.OST_LightingFixtures, 9.0, 10.0, true, false, false, false, 2, true)]
    public void CollectLevel_DrawsElectricalEquipmentAndPlainLightsAsSeenFromAbove(BuiltInCategory category, double low,
        double high, bool electrical, bool seen, bool open = false, bool symbol = false, int detail = 2, bool header = false)
    {
        const int levelId = 10, viewId = 30;
        var geometry = ExtrudePlanRing([(0, 0), (2, 0), (2, 1), (0, 1)]);
        foreach (var vertex in geometry.Faces.SelectMany(face => face.OuterVertices!)) vertex[2] = vertex[2] > 0 ? high : low;
        geometry.BrepSolids = [new() { IsClosed = !open, FaceIndices = [0, 1, 2, 3, 4, 5] }];
        geometry.PlacedSymbolClipped = open;
        geometry.BoundingBox = [0, 0, low, 2, 1, high];
        var family = new Element
        {
            Id = 20, CategoryId = (int)category, NativeRootClassName = "FamilyInstance",
            BoundingBox = [0, 0, header ? 3 : low, 2, 1, high], BoundingBoxIsHeaderOutline = header,
            Geometry = geometry,
            PlacedPlanFixtureGraphics = symbol ? new PlanFixtureGraphics([], []) : null,
        };
        var view = new Element { Id = viewId };
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, electrical ? 8 : 1);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(levelId, "First", 0), Wall(21, levelId, 0, 5, 8, 5), family, view],
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 8, 0], [levelId, levelId, levelId]) },
            OpaquePlanViews = new HashSet<int> { viewId },
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, levelId, viewId));

        var lines = content.TopViewLines ?? [];
        Assert.Equal(seen, lines.Count > 0);
        // Equipment masks what it stands over; a light, which may hang over the room, does not.
        Assert.Equal(seen && category == BuiltInCategory.OST_ElectricalEquipment,
            content.FurnitureFillRings is { Count: > 0 });
        if (!seen) return;
        // The 2 by 1 foot outline, all four sides, in the pen of the category of the family.
        Assert.All(lines, line => Assert.Equal((int)category, line.CategoryId));
        Assert.Equal(["x 0", "x 610", "y 0", "y 305"], lines
            .Select(line => line.X1 == line.X2 ? $"x {Math.Round(line.X1):0}" : line.Y1 == line.Y2 ? $"y {Math.Round(line.Y1):0}" : "slant")
            .Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void DrawContent_KeepsServicesFullInAnEngineeringPlanThatFadesTheBuilding()
    {
        const int viewId = 30;
        const int equipment = (int)BuiltInCategory.OST_ElectricalEquipment, railings = (int)BuiltInCategory.OST_StairsRailing;
        var view = new Element { Id = viewId };
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 8);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view],
            UnshadedHiddenLineViews = new HashSet<int> { viewId },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [80] = (equipment, -1, 1, 1, 0, -3000010),
                [81] = (railings, -1, 1, 1, 0, -3000010),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.72 / 864] }, []),
        });
        var content = new PlanPrinter.PlanContent([], [], [], [], [], [], [], [], [], [], [], 0, 0, 4000, 3000)
        {
            TopViewLines = [(0, 1000, 4000, 1000, equipment), (0, 2000, 4000, 2000, railings)],
        };
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);

        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: viewId,
            drawFallbackDimensions: false);

        Assert.Contains("0.72 w\n0 G\n0 0 0 RG\n", page.Content);
        Assert.Contains("0.72 w\n0 G\n0.6667 0.6667 0.6667 RG", page.Content);
    }

    [Theory]
    [InlineData(false, 9.0)]
    [InlineData(true, 9.0)]
    [InlineData(false, 4.0)]
    public void DrawContent_OutlinesAColumnThatEndsUnderTheCutInItsProjectionPen(bool round, double cut)
    {
        const int levelId = 10, viewId = 30;
        var column = Column(20, levelId, 0, 0, 4, 4);
        column.CategoryId = (int)BuiltInCategory.OST_StructuralColumns;
        column.BoundingBox = [0, 0, 0, 4, 4, 8];
        var geometry = ExtrudePlanRing([(0, 2), (2, 0), (4, 2), (2, 4)]);
        if (round)
        {
            geometry.Faces[0].PlaneSurface = geometry.Faces[1].PlaneSurface = true;
            foreach (var side in geometry.Faces.Skip(2))
            {
                side.CurvedSurface = true;
                side.AnalyticCylinderAxis = [0, 0, 1];
                side.AnalyticCylinderOrigin = [2, 2, 0];
                side.AnalyticCylinderRadius = 2;
            }
            geometry.BrepSolids = [new() { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] }];
        }
        column.Geometry = geometry;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(levelId, "Level 1", 0), column],
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([cut], [levelId]) },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [70] = ((int)BuiltInCategory.OST_StructuralColumns, -1, 1, 1, 0, -1),
                [71] = ((int)BuiltInCategory.OST_StructuralColumns, -1, 2, 2, 0, -1),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.1 / 304.8, 0.35 / 304.8] }, []),
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, levelId, viewId));
        var page = new PdfDocument().AddPage(PdfPageSize.A3);
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, drawFallbackDimensions: false);

        bool below = cut > 8;
        Assert.Equal(below, Assert.Single(content.ColumnProfiles!).Value.Below);
        Assert.Equal(below, page.Content.Contains("0.2835 w", StringComparison.Ordinal));
        Assert.Equal(!below, page.Content.Contains("0.9921 w", StringComparison.Ordinal));
        Assert.Equal(round, page.Content.Contains(" c ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(4.0, true)]
    // A base plate or a sloped top makes the column wider than it is just under its top.
    [InlineData(5.0, false)]
    public void CollectLevel_OutlinesAColumnUnderTheCutOnlyWhereItsTopIsAsWideAsItsBox(double boxWidth, bool outlined)
    {
        var column = Column(20, 10, 0, 0, 4, 4);
        column.CategoryId = (int)BuiltInCategory.OST_StructuralColumns;
        column.BoundingBox = [0, 0, 0, boxWidth, 4, 8];
        column.Geometry = ExtrudePlanRing([(0, 0), (4, 0), (4, 4), (0, 4)]);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(10, "First", 0), column],
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [30] = ([9], [10]) },
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, 10, 30));

        Assert.Equal(outlined, content.ColumnProfiles?.Values.Single().Below == true);
    }

    // A column outside the crop of a viewport, such as one of a lower level, does not move the dimension chain.
    [Fact]
    public void DrawContent_KeepsTheDimensionChainByTheColumnsTheCropShows()
    {
        static List<string> Chain(params (double X, double Y, double Width, double Height)[] columns)
        {
            var content = new PlanPrinter.PlanContent([(1, 0, 0, 4000, 0, 200)], [.. columns],
                [(0, -500, 0, 500, "A"), (4000, -500, 4000, 500, "B")], [], [], [], [], [], [], [], [], 0, 0, 4000, 9300);
            using var output = new MemoryStream();
            using (var canvas = new SvgPlanCanvas(output, PdfPageSize.A1, 10, null, 100, 100, 10, 20, 20, 0, 0, 4000, 9300))
                PlanPrinter.DrawContent(canvas, content, 100, 20, 20, clipRect: (-500, -500, 4500, 2000), drawGrids: false);
            return System.Text.Encoding.UTF8.GetString(output.ToArray()).Split('\n')
                .Where(line => line.Contains("<line") && line.Contains("stroke-width=\"0.15\"")).ToList();
        }

        var chain = Chain();

        Assert.NotEmpty(chain);
        Assert.Equal(chain, Chain((0, 9000, 300, 300)));
    }

    // A column that the cut plane of a plan passes through is cut there, whatever level it stands on. One that ends under
    // the cut, one whose cut outline cannot be read, a family type and the content of a loaded family stay out.
    [Theory]
    [InlineData(2, true, false, false, true)]
    [InlineData(5, true, false, false, false)]
    [InlineData(2, false, false, false, false)]
    [InlineData(2, true, true, false, false)]
    [InlineData(2, true, false, true, false)]
    public void CollectLevel_CutsAColumnOfAnotherLevelThatCrossesTheCutPlane(
        double cutOffset, bool readable, bool familyType, bool familyContent, bool cut)
    {
        const int lower = 10, upper = 11, view = 30;
        var column = Column(20, lower, 0, 0, 4, 4);
        column.CategoryId = (int)BuiltInCategory.OST_StructuralColumns;
        column.BoundingBox = [0, 0, 0, 4, 4, 8];
        var geometry = ExtrudePlanRing([(0, 0), (4, 0), (4, 4), (0, 4)]);
        if (!readable) geometry.Faces[2].CurvedSurface = true;
        column.Geometry = geometry;
        if (familyType)
        {
            column.NativeRootClassName = "FamilySymbol";
            column.NativeRootClassChain = ["FamilySymbol"];
        }
        if (familyContent) column.SerializedFamilyId = 40;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(lower, "First", 0), Level(upper, "Second", 4), column],
            PlanViewRanges = new Dictionary<int, (double[], int[])>
                { [view] = ([cutOffset, 8, -4], [upper, upper, upper]) },
        });

        var content = PlanPrinter.CollectLevel(document, upper, view);

        // The level holds nothing else, so without the column it has no plan at all.
        if (!cut)
        {
            Assert.Null(content);
            return;
        }
        Assert.Single(Assert.IsType<PlanPrinter.PlanContent>(content).Columns);
        Assert.False(Assert.Single(content!.ColumnProfiles!.Values).Below);
    }

    [Theory]
    [InlineData(1.0, true)]
    // A curved side that is not a vertical cylinder leaves the column without a cut outline.
    [InlineData(0.0, false)]
    public void CollectLevel_CutsAColumnAcrossTheVerticalCylindersOfItsFillets(double axisZ, bool cuts)
    {
        var column = Column(20, 10, 0, 0, 4, 4);
        column.CategoryId = (int)BuiltInCategory.OST_StructuralColumns;
        var geometry = ExtrudePlanRing([(0, 0), (4, 0), (4, 3), (3, 4), (0, 4)]);
        var fillet = geometry.Faces[4];
        fillet.CurvedSurface = true;
        fillet.AnalyticCylinderAxis = [1 - axisZ, 0, axisZ];
        fillet.AnalyticCylinderOrigin = [3, 3, 0];
        fillet.AnalyticCylinderRadius = 1;
        column.Geometry = geometry;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(10, "First", 0), column],
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [30] = ([4], [10]) },
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, 10, 30));

        Assert.Equal(cuts ? 5 : null, content.ColumnProfiles?.Values.Single().Ring.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(true, true)]
    public void CollectLevel_CutsTheColumnAtThePlanHeightAndUsesOnlySavedCylinders(bool analytic, bool rotate = false)
    {
        var column = Column(20, 10, 8, 18, 12, 22);
        column.CategoryId = (int)BuiltInCategory.OST_StructuralColumns;
        double[][] corners = [[-1, -1], [1, -1], [1, 1], [-1, 1]];
        column.Geometry = new GeometryData();
        for (int i = 0; i < corners.Length; i++)
        {
            var a = corners[i];
            var b = corners[(i + 1) % corners.Length];
            column.Geometry.Faces.Add(new GeoFace
            {
                OuterVertices = [[10 + a[0], 20 + a[1], 0], [10 + b[0], 20 + b[1], 0],
                    [10 + b[0], 20 + b[1], 8], [10 + a[0], 20 + a[1], 8]],
            });
        }
        var symbol = new Element { Id = 21, Geometry = new GeometryData() };
        if (analytic)
        {
            column.Geometry.Instances = [new GeoInstance
            {
                SymbolId = symbol.Id,
                Transform = rotate ? [0, -1, 0, 1, 0, 0, 0, 0, 1, 10, 18, 0] : [1, 0, 0, 0, 1, 0, 0, 0, 1, 10, 20, 0],
            }];
            symbol.Geometry.Faces.Add(new GeoFace
            {
                AnalyticCylinderOrigin = [rotate ? 2 : 0, 0, 0],
                AnalyticCylinderAxis = [0, 0, 1],
                AnalyticCylinderRadius = Math.Sqrt(2),
                OuterVertices = [[-1, -1, 0], [1, -1, 0], [1, -1, 8], [-1, -1, 8]],
            });
        }
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(10, "First", 0), column, symbol },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [30] = ([4], [10]) },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [40] = ((int)BuiltInCategory.OST_StructuralColumns, -1, 2, 1, 0, -1),
                [41] = ((int)BuiltInCategory.OST_Columns, -1, 2, 2, 0, -1),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.1 / 304.8, 0.25 / 304.8] }, []),
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, 10, 30));
        var profile = Assert.Single(content.ColumnProfiles!).Value;
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        PlanPrinter.DrawContent(page, content, 100, 10, 10, document: document, drawFallbackDimensions: false);

        Assert.Equal(9 * 304.8, profile.Ring.Min(p => p.X), 6);
        Assert.Equal(11 * 304.8, profile.Ring.Max(p => p.X), 6);
        Assert.Equal(analytic, profile.Circle.HasValue);
        Assert.Equal(analytic ? 4 : 0, System.Text.RegularExpressions.Regex.Matches(page.Content, " c ").Count);
        Assert.Contains("0.2835 w", page.Content);
        Assert.Null(PlanPrinter.CollectLevel(document, 10)!.ColumnProfiles);
    }

    [Theory]
    [InlineData(true, 4.0, false, true)]
    [InlineData(false, 4.0, false, false)]
    [InlineData(true, 9.0, false, false)]
    [InlineData(true, 4.0, true, false)]
    public void DrawContent_HatchesOnlyACoherentOwnedColumnCylinderAtThePlanCut(
        bool closed, double cut, bool mismatchedRadius, bool drawsCircle)
    {
        const int levelId = 10, viewId = 30, materialId = 50, patternId = 60;
        var column = Column(20, levelId, 0, 0, 4, 4);
        column.CategoryId = (int)BuiltInCategory.OST_StructuralColumns;
        column.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.STRUCTURAL_MATERIAL_PARAM,
            "Structural Material", StorageType.ElementId, materialId));
        var geometry = ExtrudePlanRing([(0, 2), (2, 0), (4, 2), (2, 4)]);
        geometry.Faces[0].PlaneSurface = geometry.Faces[1].PlaneSurface = true;
        foreach (var side in geometry.Faces.Skip(2))
        {
            side.CurvedSurface = true;
            side.AnalyticCylinderAxis = [0, 0, 1];
            side.AnalyticCylinderOrigin = [2, 2, 0];
            side.AnalyticCylinderRadius = 2;
            side.GeometryStyle = 70;
        }
        if (mismatchedRadius) geometry.Faces[2].AnalyticCylinderRadius = 3;
        geometry.BrepSolids = [new() { IsClosed = closed, FaceIndices = [0, 1, 2, 3, 4, 5] }];
        column.Geometry = geometry;

        var view = new Element { Id = viewId };
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DISCIPLINE, "Discipline", StorageType.Integer, 8));
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DETAIL_LEVEL, "Detail Level", StorageType.Integer, 2));
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(levelId, "Level 1", 0), column, view],
            UnshadedHiddenLineViews = new HashSet<int> { viewId },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([cut], [levelId]) },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [70] = (80, -1, 1, 1, 0, -1),
                [71] = (80, -1, 2, 2, 0, -1),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.1 / 304.8, 0.35 / 304.8] }, []),
            MaterialPatterns = new Dictionary<int, (int, int, int?)> { [materialId] = (patternId, -1, null) },
            MaterialCutPatternColors = new Dictionary<int, int> { [materialId] = 0xff0000 },
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            {
                [patternId] = ("Cut", [new(0, 0, 0, 0, 4.0 / 304.8, [], Target: 0, Orientation: 0)]),
            },
        });
        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, levelId, viewId));
        var page = new PdfDocument().AddPage(PdfPageSize.A3);
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: viewId,
            clipRect: (0.5 * 304.8, 0.1 * 304.8, 4 * 304.8, 3.9 * 304.8), drawFallbackDimensions: false);

        const string color = "0.6667 0.6667 1 RG\n";
        Assert.Equal(drawsCircle, content.ColumnProfiles?.GetValueOrDefault(0)?.Circle.HasValue == true);
        Assert.Equal(drawsCircle ? 2 : 0, page.Content.Split(color, StringSplitOptions.None).Length - 1);
        if (!drawsCircle) return;
        Assert.Contains("0.9921 w\n0 G\n0.6667 0.6667 0.6667 RG", page.Content);

        double cx = 20 + (2 * 304.8 - content.MinX) / 100;
        double radius = 2 * 304.8 / 100;
        double x1 = 20 + (0.5 * 304.8 - content.MinX) / 100;
        double x2 = cx + Math.Sqrt(radius * radius - (radius - 4) * (radius - 4));
        double y = 20 - content.MinY / 100 + 4;
        Assert.Contains(FormattableString.Invariant(
            $"{color}{x1 * 72 / 25.4:0.####} {y * 72 / 25.4:0.####} m {x2 * 72 / 25.4:0.####} {y * 72 / 25.4:0.####} l S"), page.Content);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DrawContent_CoversWithACutColumnOnlyOutsideAWireframeView(bool round, bool wireframe)
    {
        const int levelId = 10, viewId = 30;
        var column = Column(20, levelId, 0, 0, 4, 4);
        column.CategoryId = (int)BuiltInCategory.OST_StructuralColumns;
        var geometry = ExtrudePlanRing([(0, 2), (2, 0), (4, 2), (2, 4)]);
        if (round)
        {
            geometry.Faces[0].PlaneSurface = geometry.Faces[1].PlaneSurface = true;
            foreach (var side in geometry.Faces.Skip(2))
            {
                side.CurvedSurface = true;
                side.AnalyticCylinderAxis = [0, 0, 1];
                side.AnalyticCylinderOrigin = [2, 2, 0];
                side.AnalyticCylinderRadius = 2;
            }
            geometry.BrepSolids = [new() { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] }];
        }
        column.Geometry = geometry;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(levelId, "Level 1", 0), column, new Element { Id = viewId }],
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4], [levelId]) },
            WireframePlans = wireframe ? new Dictionary<int, bool> { [viewId] = false } : null,
        });
        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, levelId, viewId));
        var page = new PdfDocument().AddPage(PdfPageSize.A3);

        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: viewId,
            drawFallbackDimensions: false);

        Assert.Equal(round, Assert.Single(content.ColumnProfiles!.Values).Circle.HasValue);
        Assert.Equal(!wireframe, page.Content.Contains("1 1 1 rg", StringComparison.Ordinal));
        Assert.Equal(round ? 4 : 0, System.Text.RegularExpressions.Regex.Matches(page.Content, " c ").Count);
    }

    private static Element Grid(int id, double x1, double y1, double x2, double y2) => new()
    {
        Id = id,
        CategoryId = (int)BuiltInCategory.OST_Grids,
        Location = new LocationCurve { CurveType = "Line", StartPoint = [x1, y1, 0], EndPoint = [x2, y2, 0] },
    };

    private static RvtDocument Document(params Element[] elements) =>
        RvtDocument.FromInfo(new RevitFileInfo { Elements = elements.ToList() });

    [Fact]
    public void Levels_ListsOnlyLevelsWithADrawableWallOrColumn()
    {
        var document = Document(
            Level(1, "First", 0), Level(2, "Second", 10), Level(3, "Empty", 20),
            Wall(100, 1, 0, 0, 10, 0), Wall(101, 1, 10, 0, 10, 5), Wall(102, 2, 0, 0, 3, 0),
            new Element { Id = 200, CategoryId = (int)BuiltInCategory.OST_Walls });

        var levels = PlanPrinter.Levels(document);

        Assert.Equal(new[] { 1, 2 }, levels.Select(level => level.LevelId));
        Assert.Equal("First", levels[0].Name);
        Assert.Equal(0d, levels[0].ElevationFeet);
    }

    [Fact]
    public void Render_DrawsTheLevelWithTheMostWallsByDefault()
    {
        var document = Document(
            Level(1, "First", 0), Level(2, "Second", 10),
            Wall(100, 1, 0, 0, 10, 0),
            Wall(101, 2, 0, 0, 10, 0), Wall(102, 2, 10, 0, 10, 5));

        PdfDocument pdf = PlanPrinter.Render(document);

        Assert.Single(pdf.Pages);
        // 10 m at 1:100 is 100 mm, which fits A4 landscape with a 10 mm margin.
        Assert.Equal(PdfPageSize.A4.Landscape, pdf.Pages[0].Size);
    }

    [Fact]
    public void Render_DrawsTwoSidesOfAWallAndItsEndCaps()
    {
        var document = Document(Level(1, "First", 0), Wall(100, 1, 0, 0, 10, 0, widthFeet: 1));

        PdfDocument pdf = PlanPrinter.Render(document, levelId: 1);
        string content = Content(pdf);

        // 10 m long, 1 ft = 304.8 mm wide: the stretch between the two sides is poche, filled and inked as one
        // polygon.
        Assert.Equal(1, Count(content, " h B"));
        Assert.Contains("0.72 0.72 0.72 rg", content);
    }

    // A door in a wall with a plan symbol of its own. Directional: the symbol has no height range, and the door has no
    // saved cutout and is placed by its bounds.
    private static (Element Wall, Element Door) DoorWithPlanSymbol(bool directional)
    {
        var wall = Wall(100, 1, 0, 0, 10, 0, widthFeet: 1);
        var door = new Element
        {
            Id = 200,
            CategoryId = (int)BuiltInCategory.OST_Doors,
            HostId = 100,
            SerializedHostId = 100,
            OwnSingleFamilyCutout = (300, 100, new double[]
                {
                    1, 0, 0,
                    0, 1, 0,
                    0, 0, 1,
                    4.5, 0, 0,
                },
                new FamilyCutLoopData(
                    new[] { new[] { -0.5, 0.0, 0.0 }, new[] { 0.5, 0.0, 0.0 },
                            new[] { 0.5, 0.0, 3.0 }, new[] { -0.5, 0.0, 3.0 } },
                    new[] { 0.0, 1.0, 0.0 }, 0)),
        };
        door.OwnSingleFamilyCutout!.Value.Transform[4] = -1;
        door.OwnDoorPlanSymbols =
        ([
            new DoorPlanSymbol(directional ? null : (0, 3),
            [
                new GRepParserV2.ArcRec { C = [0, 0, 0], X = [0, 1, 0], T0 = 0, T1 = 1 },
                new GRepParserV2.ArcRec { C = [0, 1, 0], X = [1, 0, 0], T0 = 0, T1 = 1 },
                new GRepParserV2.ArcRec { C = [0, 0, 0], X = [1, 0, 0], Y = [0, 1, 0], R = 1, T0 = 0, T1 = Math.PI / 2 },
            ]),
        ], door.OwnSingleFamilyCutout.Value.Transform);
        if (directional)
        {
            door.OwnSingleFamilyCutout = null;
            door.BoundingBox = [4, -1, 0, 5, 1, 3];
        }
        return (wall, door);
    }

    [Theory]
    [InlineData(1.0, false, true)]
    [InlineData(5.0, false, false)]
    [InlineData(1.0, true, true)]
    [InlineData(5.0, true, false)]
    public void Render_UsesTheDoorSymbolAtThePlanCut(double cut, bool directional, bool savedSymbol)
    {
        var (wall, door) = DoorWithPlanSymbol(directional);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(1, "First", 0), wall, door },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [30] = ([cut, 0, 0, 0, 0], [1, 1, 1, 1, 1]) },
        });
        var plan = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, 1, 30));
        var page = new PdfDocument().AddPage(PdfPageSize.A4.Landscape);
        PlanPrinter.DrawContent(page, plan, 100, plan.MinX / 100, plan.MinY / 100);

        Assert.Equal(directional ? 1 : 2, Count(page.Content, " h B"));
        Assert.Equal(savedSymbol ? 2 : directional ? 0 : 1, Count(page.Content, " l S"));
        Assert.Equal(savedSymbol || !directional, page.Content.Contains(" c ", StringComparison.Ordinal));
        Assert.Equal(!savedSymbol && !directional, page.Content.Contains("0.4 G", StringComparison.Ordinal));
    }

    [Fact]
    public void DrawDoorPlanSymbol_InksEachCurveInItsOwnSavedLineStyle()
    {
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [47] = ((int)BuiltInCategory.OST_DoorsPanelProjection, -1, 2, 2, 0, -3000010),
                [70] = (71, -1, 1, 1, 0x0000ff, 840),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.1 / 304.8, 0.35 / 304.8] }, []),
            LinePatterns = new Dictionary<int, (string, List<(double, int)>)> { [840] = ("Dash", [(9d / 864, 0), (9d / 864, 1)]) },
        });
        var symbol = new DoorPlanSymbol(null,
        [
            new GRepParserV2.ArcRec { C = [0, 0, 0], X = [1, 0, 0], T1 = 3 },
            new GRepParserV2.ArcRec { C = [0, 0, 0], X = [1, 0, 0], Y = [0, 1, 0], R = 3, T1 = Math.PI / 2 },
        ], [47, 70]);
        var page = new PdfDocument().AddPage(PdfPageSize.A4);

        PlanPrinter.DrawDoorPlanSymbol(page, symbol, [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0], 100,
            x => x / 100, y => y / 100, null, 0.18, document);

        // The leaf takes the wide solid pen, the swing the thin dashed one in the colour of its style.
        Assert.Matches(@"0\.9921 w[^S]* l S", page.Content);
        Assert.Matches(@"\[[\d. ]+\] [\d.]+ d\n0\.2835 w[^S]*1 0 0 RG[^S]* c [^S]*S\n\[\] 0 d", page.Content);
        Assert.Equal(1, Count(page.Content, "[] 0 d"));
    }

    [Theory]
    [InlineData(1, null)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    public void CollectLevel_DrawsTheDoorSymbolOfTheViewDetailLevel(int viewDetail, int? expected)
    {
        const int view = 30, level = 1;
        var (wall, door) = DoorWithPlanSymbol(directional: false);
        var saved = door.OwnDoorPlanSymbols!.Value;
        door.OwnDoorPlanSymbols = ([saved.Symbols[0] with { DetailLevel = 2 }, saved.Symbols[0] with { DetailLevel = 3 }],
            saved.Transform);
        var plan = new Element { Id = view, NativeRootClassName = "DBViewPlan" };
        plan.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DETAIL_LEVEL, "Detail Level",
            StorageType.Integer, viewDetail));
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(level, "First", 0), plan, wall, door],
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([1], [level]) },
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, level, view));

        Assert.Equal(expected, content.DoorSymbols?.Single().Symbol.DetailLevel);
        // Without a symbol for the level, the swing of the wall opening is approximated.
        Assert.Equal(expected == null ? 1 : 0, content.DoorGaps.Count);
        Assert.Null(PlanPrinter.SelectDoorPlanSymbol(door.OwnDoorPlanSymbols.Value.Symbols, saved.Transform, 1,
            door.BoundingBox));
    }

    [Theory]
    [InlineData(false, @"0 0 0 RG")]
    [InlineData(true, @"0\.6667 0\.6667 0\.6667 RG")]
    public void DrawDoorPlanSymbol_FadesAsTheContextOfAnotherDiscipline(bool halftone, string ink)
    {
        var symbol = new DoorPlanSymbol(null, [new GRepParserV2.ArcRec { C = [0, 0, 0], X = [1, 0, 0], T1 = 3 }]);
        var page = new PdfDocument().AddPage(PdfPageSize.A4);

        PlanPrinter.DrawDoorPlanSymbol(page, symbol, [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0], 100,
            x => x / 100, y => y / 100, null, halftone: halftone);

        Assert.Matches(ink, page.Content);
    }

    [Theory]
    [InlineData(false, false, true, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, true, false)]
    public void CollectLevel_CutsVisibleFramesForAPlacedLinearDoorSymbol(bool hideDoor, bool hideFrame,
        bool drawsDoor, bool drawsFrame)
    {
        const int view = 30, level = 1, frameStyle = 70;
        const int frameCategory = (int)BuiltInCategory.OST_DoorsFrameMullionProjection;
        var (wall, door) = DoorWithPlanSymbol(directional: true);
        var transform = door.OwnDoorPlanSymbols!.Value.Transform;
        door.OwnDoorPlanSymbols = ([
            new DoorPlanSymbol(null, [
                new GRepParserV2.ArcRec { C = [0, 0, 0], X = [1, 0, 0], T1 = 1 },
                new GRepParserV2.ArcRec { C = [1, 0, 0], X = [0, 1, 0], T1 = 0.1 },
                new GRepParserV2.ArcRec { C = [1, 0.1, 0], X = [-1, 0, 0], T1 = 1 },
                new GRepParserV2.ArcRec { C = [0, 0.1, 0], X = [0, -1, 0], T1 = 0.1 },
            ])
        ], transform);
        Assert.Null(PlanPrinter.SelectDoorPlanSymbol(door.OwnDoorPlanSymbols.Value.Symbols, transform, 5,
            door.BoundingBox, allowProjection: true));
        var geometry = ExtrudePlanRing([(4, -0.5), (4.2, -0.5), (4.2, 0.5), (4, 0.5)]);
        foreach (var face in geometry.Faces)
        {
            face.PlaneSurface = true;
            face.GeometryStyle = frameStyle;
        }
        geometry.BrepSolids = [new() { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] }];
        door.Geometry = geometry;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(level, "First", 0), wall, door],
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([1], [level]) },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = hideDoor ? [door.Id] : [] },
            ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [view] = hideFrame ? [frameCategory] : [] },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
                { [frameStyle] = (frameCategory, -1, 2, 1, 0, 0) },
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, level, view));
        var rotated = PlanPrinter.InViewBasis(content, [0, 1, 0], [-1, 0, 0]);
        Assert.Equal(drawsDoor, content.DoorSymbols is { Count: > 0 });
        Assert.Equal(drawsFrame, content.DoorFrameCuts is { Count: > 0 });
        if (drawsDoor)
        {
            var saved = Assert.Single(rotated.DoorSymbols!);
            Assert.Equal(transform[10], saved.Transform[9]);
            Assert.Equal(-transform[9], saved.Transform[10]);
        }
        if (drawsFrame)
        {
            var ring = Assert.Single(content.DoorFrameCuts!);
            Assert.Equal(ring.Select(p => (p.Y, -p.X)), Assert.Single(rotated.DoorFrameCuts!));
        }
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void CollectLevel_HiddenDoorDropsItsSavedPlanSymbolAndKeepsItsWallGap(bool hidden, bool categoryHidden, bool drawn)
    {
        const int view = 30;
        var (wall, door) = DoorWithPlanSymbol(directional: false);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(1, "First", 0), wall, door },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([1, 0, 0, 0, 0], [1, 1, 1, 1, 1]) },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = hidden ? [door.Id] : [] },
            ViewHiddenCategories = new Dictionary<int, HashSet<int>>
                { [view] = categoryHidden ? [(int)BuiltInCategory.OST_Doors] : [] },
        });

        var plan = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, 1, view));

        Assert.Equal(drawn, plan.DoorSymbols is { Count: > 0 });
        Assert.Single(Assert.Contains(wall.Id, plan.Gaps));
    }

    [Theory]
    [InlineData(0, false, false, false, true)]
    [InlineData(4, false, false, false, false)]
    [InlineData(0, true, false, false, false)]
    [InlineData(0, false, true, false, false)]
    [InlineData(0, false, false, true, true)]
    public void SiteGraphics_UsesProjectedDoorSymbolsFromTheVisibleRange(double bottom,
        bool elementHidden, bool doorCategoryHidden, bool roofCategoryHidden, bool drawn)
    {
        const int view = 30;
        var (wall, door) = DoorWithPlanSymbol(directional: true);
        var roof = new Element
        {
            Id = 400, CategoryId = (int)BuiltInCategory.OST_Roofs,
            Geometry = new GeometryData
            {
                Faces =
                [
                    new() { PlaneSurface = true, Normal = [0, 0, 1],
                        OuterVertices = [[0, 0, 10], [8, 0, 10], [8, 2, 10], [0, 2, 10]] },
                ],
            },
        };
        var hiddenCategories = new HashSet<int>();
        if (doorCategoryHidden) hiddenCategories.Add((int)BuiltInCategory.OST_Doors);
        if (roofCategoryHidden) hiddenCategories.Add((int)BuiltInCategory.OST_Roofs);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(1, "First", 0), wall, door, roof },
            PlanViewRanges = new Dictionary<int, (double[], int[])>
                { [view] = ([20, 20, bottom], [1, 1, 1]) },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = elementHidden ? [door.Id] : [] },
            ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [view] = hiddenCategories },
        });
        var basis = new ViewCropFrame(0, 0, 0, [0, 1, 0], [-1, 0, 0], [0, 0, 1], -10, -10, 10, 10, true);

        var graphics = Assert.IsType<SitePrinter.SiteGraphics>(SitePrinter.CollectOpaqueGraphics(document, view, basis));

        Assert.Equal(!roofCategoryHidden, graphics.Surfaces.Count > 0);
        if (!drawn)
        {
            Assert.Empty(graphics.DoorSymbols);
            return;
        }
        var (symbol, transform) = Assert.Single(graphics.DoorSymbols);
        Assert.Same(Assert.Single(door.OwnDoorPlanSymbols!.Value.Symbols), symbol);
        Assert.Equal([0d, -1, 0, -1, 0, 0, 0, 0, 1, 0, -4.5, 0], transform);
    }

    [Theory]
    [InlineData(8.0, 2.0, false, false, true, true)]
    [InlineData(8.0, 6.0, false, false, true, false)]
    [InlineData(3.0, 2.0, false, false, false, false)]
    [InlineData(8.0, 2.0, true, false, false, false)]
    [InlineData(8.0, 2.0, false, true, false, false)]
    public void SiteGraphics_DrawsTheVisibleCircularTopOfAPlacedGenericModel(double cut, double roofHeight,
        bool hidden, bool invalidBoundary, bool hasCap, bool drawsCircle)
    {
        const int viewId = 30;
        var first = new Arc([2, 3, 4], [1, 0, 0], [0, 1, 0], 1, 0, Math.PI);
        var second = first with { First = Math.PI, Last = Math.Tau };
        var firstHalf = HalfDisk(first);
        if (invalidBoundary) firstHalf.OuterVertices!.Insert(2, [2, 5, 4]);
        var model = new Element
        {
            Id = 800, CategoryId = (int)BuiltInCategory.OST_GenericModel, NativeRootClassName = "FamilyInstance",
            NativeRootClassChain = ["FamilyInstance"],
            BoundingBox = [1, 2, 0, 3, 4, 4],
            Geometry = new GeometryData { Faces = [firstHalf, HalfDisk(second)] },
        };
        var roof = new Element
        {
            Id = 400, CategoryId = (int)BuiltInCategory.OST_Roofs,
            Geometry = new GeometryData
            {
                Faces =
                [
                    new() { Normal = [0, 0, 1], PlaneSurface = true,
                        OuterVertices = [[0, 0, roofHeight], [6, 0, roofHeight], [6, 6, roofHeight], [0, 6, roofHeight]] },
                ],
            },
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(1, "First", 0), model, roof },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([cut, 10, 0], [1, 1, 1]) },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [viewId] = hidden ? [model.Id] : [] },
        });
        var basis = new ViewCropFrame(0, 0, 0, [0, 1, 0], [-1, 0, 0], [0, 0, 1], -10, -10, 10, 10, true);

        var graphics = Assert.IsType<SitePrinter.SiteGraphics>(SitePrinter.CollectOpaqueGraphics(document, viewId, basis));
        var caps = graphics.Surfaces.Where(surface => surface.Category == BuiltInCategory.OST_GenericModel).ToArray();
        if (hasCap)
        {
            var circle = Assert.Single(caps).Circle!.Value;
            Assert.Equal((3 * 304.8, -2 * 304.8, 304.8), circle);
        }
        else Assert.Empty(caps);

        var page = new PdfDocument().AddPage(PdfPageSize.A4.Landscape);
        var site = new SitePrinter.SiteContent([], [], [], [], 0, 0, 100, 100);
        SitePrinter.DrawSurfaces(page, document, graphics, site, 200, 40, 40);
        Assert.Equal(drawsCircle, page.Content.Contains(" c ", StringComparison.Ordinal));

        static GeoFace HalfDisk(Arc half) => new()
        {
            PlaneSurface = true, Normal = [0, 0, 1], MeshArcs = [half],
            OuterVertices = [half.At(half.First), half.At((half.First + half.Last) / 2), half.At(half.Last), half.Centre],
        };
    }

    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(true, true, false, false)]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, true, false)]
    public void SiteGraphics_DrawsWallDraftingHatchAtPaperScaleAndClipsItUnderARoof(
        bool showPattern, bool roofCoversWall, bool wallHidden, bool expected)
    {
        const int view = 30, material = 41, fill = 42;
        var wall = new Element
        {
            Id = 300, CategoryId = (int)BuiltInCategory.OST_Walls,
            Geometry = new GeometryData
            {
                Faces =
                [
                    new() { Normal = [0, 0, 1], PlaneSurface = true, RenderStyleId = material,
                        OuterVertices = [[0, 0, 4], [8, 0, 4], [8, 2, 4], [0, 2, 4]] },
                ],
            },
        };
        double roofHeight = roofCoversWall ? 6 : 2;
        var roof = new Element
        {
            Id = 301, CategoryId = (int)BuiltInCategory.OST_Roofs,
            Geometry = new GeometryData
            {
                Faces =
                [
                    new() { Normal = [0, 0, 1], PlaneSurface = true,
                        OuterVertices = [[-1, -1, roofHeight], [9, -1, roofHeight],
                            [9, 3, roofHeight], [-1, 3, roofHeight]] },
                ],
            },
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(1, "First", 0), wall, roof },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view] = ([8, 10, 0], [1, 1, 1]) },
            OpaqueViewsWithSurfacePatterns = showPattern ? new HashSet<int> { view } : null,
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = wallHidden ? [wall.Id] : [] },
            MaterialPatterns = new Dictionary<int, (int, int, int?)> { [material] = (-1, fill, 0) },
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
                { [fill] = ("Saved", [new(Math.PI / 2, 1 / 304.8, 0, 0, 3 / 304.8, [], Target: 0, Orientation: 0)]) },
        });
        var basis = new ViewCropFrame(2, 3, 0, [0, 1, 0], [-1, 0, 0], [0, 0, 1], -10, -10, 10, 10, true);
        var graphics = Assert.IsType<SitePrinter.SiteGraphics>(SitePrinter.CollectOpaqueGraphics(document, view, basis));
        var site = new SitePrinter.SiteContent([], [], [], [], 0, 0, 100, 100);

        foreach (double scale in new[] { 100d, 200d })
        {
            var pdf = new PdfDocument();
            var page = pdf.AddPage(PdfPageSize.A4.Landscape);
            SitePrinter.DrawSurfaces(page, document, graphics, site, scale, 40, 40);
            if (!expected)
            {
                Assert.Empty(pdf.LinePatterns);
                continue;
            }

            var hatch = Assert.Single(pdf.LinePatterns);
            Assert.Equal(3, hatch.Spacing, 8);
            Assert.Equal(Math.PI / 2, hatch.Angle, 8);
            Assert.Equal(40 + 3 * 304.8 / scale + 1, hatch.X, 8);
            Assert.Equal(40 - 2 * 304.8 / scale, hatch.Y, 8);
        }
    }

    [Theory]
    [InlineData(2, false, true, true)]
    [InlineData(2, true, true, false)]
    [InlineData(7, false, true, false)]
    [InlineData(-2, false, true, false)]
    [InlineData(7, false, false, true)]
    public void CollectLevel_UsesTheSavedViewRangeAndVisibilityForRoofOpeningLoops(double height, bool hidden,
        bool savedView, bool expected)
    {
        const int viewId = 30, openingId = 200, roofId = 400;
        var opening = new Element
        {
            Id = openingId,
            CategoryId = (int)BuiltInCategory.OST_Windows,
            OwnSingleFamilyCutout = (300, roofId, [1, 0, 0, 0, 1, 0, 0, 0, 1, 2, 1, height],
                new FamilyCutLoopData([[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]], [0, 0, 1], 0)),
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { Level(1, "First", 0), Wall(100, 1, 0, 0, 10, 0), opening,
                new Element { Id = roofId, CategoryId = (int)BuiltInCategory.OST_Roofs } },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 6, 0], [1, 1, 1]) },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [viewId] = hidden ? [openingId] : [] },
        });
        var content = Assert.IsType<PlanPrinter.PlanContent>(
            PlanPrinter.CollectLevel(document, 1, savedView ? viewId : null));

        Assert.Equal(expected, content.OpeningLoops.Count > 0);
    }

    [Fact]
    public void DrawContent_SkipsEdgeOnFamilyCutLoopsAndKeepsRoofOpenings()
    {
        const int wallId = 100, roofId = 400;
        var door = new Element
        {
            Id = 200,
            CategoryId = (int)BuiltInCategory.OST_Doors,
            OwnSingleFamilyCutout = (300, wallId, [0.6, -0.8, 0, 0.8, 0.6, 0, 0, 0, 1, 4000002, 4000000, 0],
                new FamilyCutLoopData([[0, 0, 0], [1, 0, 0], [1, 0, 2], [0, 0, 2]], [0, -1, 0], 0)),
        };
        var skylight = new Element
        {
            Id = 201,
            CategoryId = (int)BuiltInCategory.OST_Windows,
            OwnSingleFamilyCutout = (301, roofId, [1, 0, 0, 0, 1, 0, 0, 0, 1, 4000005, 4000001, 8],
                new FamilyCutLoopData([[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]], [0, 0, 1], 0)),
        };
        var document = Document(Level(1, "First", 0), Wall(wallId, 1, 4000000, 4000000, 4000006, 4000008),
            door, skylight, new Element { Id = roofId, CategoryId = (int)BuiltInCategory.OST_Roofs });
        var content = PlanPrinter.CollectLevel(document, 1)!;
        Assert.Equal(2, content.OpeningLoops.Count);
        string noOpenings = Draw(content with { OpeningLoops = [] });
        string roofOnly = Draw(content with { OpeningLoops = [content.OpeningLoops[1]] });

        Assert.Equal(4, Count(roofOnly, " l S\n") - Count(noOpenings, " l S\n"));
        Assert.Equal(roofOnly, Draw(content));

        string Draw(PlanPrinter.PlanContent plan)
        {
            var pdf = new PdfDocument();
            PlanPrinter.DrawContent(pdf.AddPage(PdfPageSize.A3), plan, 100, plan.MinX / 100, plan.MinY / 100,
                clipRect: (plan.MinX - 100, plan.MinY - 100, plan.MaxX + 100, plan.MaxY + 100));
            return Content(pdf);
        }
    }

    private static RvtDocument HostedOpening(BuiltInCategory category, bool hidden, bool categoryHidden,
        out int viewId, out int hostId)
    {
        viewId = 30;
        hostId = 100;
        const int openingId = 200;
        var opening = new Element
        {
            Id = openingId, CategoryId = (int)category,
            OwnSingleFamilyCutout = (300, hostId, [1, 0, 0, 0, 1, 0, 0, 0, 1, 2, 0, 0],
                new FamilyCutLoopData([[0, 0, 0], [2, 0, 0], [2, 0, 4], [0, 0, 4]], [0, 1, 0], 0)),
        };
        Add(opening, BuiltInParameter.ALL_MODEL_MARK, StorageType.String, "1");
        return RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(1, "First", 0), Wall(hostId, 1, 0, 0, 10, 0), opening],
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [viewId] = hidden ? [openingId] : [] },
            ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [viewId] = categoryHidden ? [(int)category] : [] },
        });
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Doors, false, false, true)]
    [InlineData(BuiltInCategory.OST_Doors, true, false, false)]
    [InlineData(BuiltInCategory.OST_Doors, false, true, false)]
    [InlineData(BuiltInCategory.OST_Windows, false, false, true)]
    [InlineData(BuiltInCategory.OST_Windows, true, false, false)]
    [InlineData(BuiltInCategory.OST_Windows, false, true, false)]
    public void CollectLevel_HiddenOpeningKeepsItsWallGapAndDropsItsOwnGraphics(
        BuiltInCategory category, bool hidden, bool categoryHidden, bool visible)
    {
        var document = HostedOpening(category, hidden, categoryHidden, out int viewId, out int hostId);

        var plan = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, 1, viewId));

        // The opening belongs to the wall, so it stays when its door or window is hidden; the frame, leaf, glass and
        // tag of the insert itself go.
        var gap = Assert.Single(Assert.Contains(hostId, plan.Gaps));
        Assert.Equal(2 * 304.8, gap.From, 3);
        Assert.Equal(4 * 304.8, gap.To, 3);
        Assert.Equal(visible, plan.OpeningLoops.Count > 0);
        Assert.Equal(visible, plan.Tags.Count > 0);
        Assert.Equal(visible && category == BuiltInCategory.OST_Doors, plan.DoorGaps.Count > 0);
        Assert.Equal(visible && category == BuiltInCategory.OST_Windows, plan.WindowGaps.Count > 0);
    }

    private static Element MarkedOpening(int id, BuiltInCategory category, double from, double to, string mark)
    {
        var opening = new Element
        {
            Id = id, CategoryId = (int)category,
            OwnSingleFamilyCutout = (300 + id, 100, [1, 0, 0, 0, 1, 0, 0, 0, 1, from, 0, 0],
                new FamilyCutLoopData([[0, 0, 0], [to - from, 0, 0], [to - from, 0, 4], [0, 0, 4]], [0, 1, 0], 0)),
        };
        Add(opening, BuiltInParameter.ALL_MODEL_MARK, StorageType.String, mark);
        return opening;
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(6, true)]
    [InlineData(7, false)]
    public void CollectLevel_UsesTheSavedTopPlaneForHostedWallOpenings(double sill, bool visible)
    {
        const int viewId = 30;
        var window = MarkedOpening(200, BuiltInCategory.OST_Windows, 2, 4, "W1");
        window.OwnSingleFamilyCutout!.Value.Transform[11] = sill;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(1, "First", 0), Level(2, "Second", 10), Wall(100, 1, 0, 0, 10, 0), window],
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, -4, 0], [1, 2, 1]) },
        });

        var plan = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, 1, viewId));

        Assert.Equal(visible, plan.Gaps.ContainsKey(100));
        Assert.Equal(visible, plan.WindowGaps.Count > 0);
        Assert.Equal(visible, plan.OpeningLoops.Count > 0);
        Assert.Equal(visible, plan.Tags.Count > 0);
    }

    [Theory]
    [InlineData(-5, false)]
    [InlineData(-4, true)]
    [InlineData(-3, true)]
    public void CollectLevel_ClipsWallOpeningOutlinesAtTheSavedBottomPlane(double sill, bool visible)
    {
        const int viewId = 30;
        var window = MarkedOpening(200, BuiltInCategory.OST_Windows, 2, 4, "W1");
        window.OwnSingleFamilyCutout!.Value.Transform[11] = sill;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(1, "First", 0), Wall(100, 1, 0, 0, 10, 0), window],
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 6, 0], [1, 1, 1]) },
        });

        var plan = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, 1, viewId));

        Assert.Equal(visible, plan.OpeningLoops.Count > 0);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void CollectLevel_PrintsClosedStyledWindowProfilesAndKeepsTheHostOpening(
        bool closed, bool hideWindow, bool hideFrameStyle)
    {
        const int viewId = 30, frameStyle = 70, frameCategory = (int)BuiltInCategory.OST_WindowsFrameMullionProjection;
        var window = MarkedOpening(200, BuiltInCategory.OST_Windows, 2, 4, "W1");
        window.SerializedHostId = 100;
        var geometry = ExtrudePlanRing([(2, 0.1), (4, 0.1), (4, 0.4), (2, 0.4)]);
        foreach (var face in geometry.Faces)
        {
            face.PlaneSurface = true;
            face.GeometryStyle = frameStyle;
            foreach (var point in face.OuterVertices!.Where(point => point[2] == 8))
                point[1] = point[1] < 0.25 ? 0.2 : 0.3;
        }
        geometry.BrepSolids = [new() { IsClosed = closed, FaceIndices = [.. Enumerable.Range(0, geometry.Faces.Count)] }];
        window.Geometry = geometry;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(1, "First", 0), Wall(100, 1, 0, 0.25, 10, 0.25, 1), window],
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 8, 0], [1, 1, 1]) },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [viewId] = hideWindow ? [window.Id] : [] },
            ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [viewId] = hideFrameStyle ? [frameCategory] : [] },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [frameStyle] = (frameCategory, -1, 1, 1, 0, -1),
                [71] = (frameCategory, -1, 2, 2, 0, -1),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.1 / 304.8, 0.18 / 304.8] }, []),
        });

        var plan = PlanPrinter.CollectLevel(document, 1, viewId)!;
        Assert.Single(plan.Gaps[100]);
        Assert.Equal(!closed && !hideWindow, plan.WindowGaps.Count > 0);
        var edges = plan.WindowPlanEdges ?? [];
        if (!closed || hideWindow || hideFrameStyle)
        {
            Assert.Empty(edges);
            return;
        }
        Assert.Equal(4, edges.Count(edge => edge.IsCut));
        Assert.Contains(edges, edge => !edge.IsCut && edge.Y1 == edge.Y2 && Math.Abs(edge.Y1 - 30.48) < 1e-6);
        Assert.All(edges, edge => Assert.Equal(frameCategory, edge.CategoryId));
        var rotated = PlanPrinter.InViewBasis(plan, [0, 1, 0], [-1, 0, 0]);
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        PlanPrinter.DrawContent(page, rotated, 100, 20, 20, document: document, planViewId: viewId);
        Assert.Contains("0.2835 w", page.Content);
        Assert.Contains("0.5102 w", page.Content);
    }

    [Theory]
    [InlineData(2, false, false)]
    [InlineData(2, false, true)]
    [InlineData(2, true, false)]
    [InlineData(3, false, false)]
    public void CollectLevel_ProjectsTheVisibleJointBetweenAWindowSillAndFloor(double height, bool hideFloor, bool cover)
    {
        const int viewId = 30, wallId = 100, floorId = 400;
        const double mm = 304.8;
        var view = new Element { Id = viewId };
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 1);
        var wall = Wall(wallId, 1, 0, 0.25, 10, 0.25, 0.5);
        wall.Geometry = new GeometryData
        {
            Faces = [Top([[1, 0, 2], [8, 0, 2], [8, 0.5, 2], [1, 0.5, 2]])],
        };
        var floor = new Element
        {
            Id = floorId, CategoryId = (int)BuiltInCategory.OST_Floors,
            Geometry = new GeometryData { Faces = [Top([[1, -4, height], [8, -4, height], [8, 0, height], [1, 0, height]])] },
        };
        var upperFloor = new Element
        {
            Id = 401, CategoryId = (int)BuiltInCategory.OST_Floors,
            Geometry = new GeometryData { Faces = [Top([[3, -1, 3], [5, -1, 3], [5, 1, 3], [3, 1, 3]])] },
        };
        var info = new RevitFileInfo
        {
            Elements = [Level(1, "First", 0), view, wall, Window(200, 2), Window(201, 4), floor, upperFloor],
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 8, 0], [1, 1, 1]) },
            UnshadedHiddenLineViews = new HashSet<int> { viewId },
            ViewHiddenElements = new Dictionary<int, HashSet<int>>
                { [viewId] = [.. hideFloor ? [floorId] : Array.Empty<int>(), .. cover ? Array.Empty<int>() : [upperFloor.Id]] },
        };
        var plan = PlanPrinter.CollectLevel(RvtDocument.FromInfo(info), 1, viewId)!;
        var edges = plan.WindowSillJoints!;
        if (hideFloor || height != 2)
        {
            Assert.Empty(edges);
            return;
        }

        Assert.All(edges, edge => Assert.True(edge.Y1 == 0 && edge.Y2 == 0));
        Assert.Equal(cover ? [(2 * mm, 3 * mm), (5 * mm, 6 * mm)] : [(2 * mm, 6 * mm)],
            edges.Select(edge => (Math.Min(edge.X1, edge.X2), Math.Max(edge.X1, edge.X2))).OrderBy(span => span.Item1));

        static GeoFace Top(List<double[]> vertices) => new()
            { PlaneSurface = true, Normal = [0, 0, 1], OuterVertices = vertices };

        static Element Window(int id, double x) => new()
        {
            Id = id, CategoryId = (int)BuiltInCategory.OST_Windows,
            OwnSingleFamilyCutout = (300 + id, wallId, [1, 0, 0, 0, 1, 0, 0, 0, 1, x, 0, 2],
                new FamilyCutLoopData([[0, 0, 0], [2, 0, 0], [2, 0, 4], [0, 0, 4]], [0, -1, 0], 0)),
        };
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void CollectLevel_DrawsAWindowThatKeepsItsModelOutOfPlanByItsOwnLines(bool modelLeftOut, bool hideGlass)
    {
        const int viewId = 30, wallId = 100, glassStyle = 70, frameStyle = 71;
        const int glass = -2000016, frame = -2000018;
        const double mm = 304.8;
        var view = new Element { Id = viewId };
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 1);
        var wall = Wall(wallId, 1, 0, 0.25, 10, 0.25, 0.5);
        wall.Geometry = new GeometryData
        {
            Faces = [new() { PlaneSurface = true, Normal = [0, 0, 1],
                OuterVertices = [[2, 0, 3], [4, 0, 3], [4, 0.5, 3], [2, 0.5, 3]] }],
        };
        double[] placement = [1, 0, 0, 0, 1, 0, 0, 0, 1, 2, 0, 3];
        var window = new Element
        {
            Id = 200, CategoryId = (int)BuiltInCategory.OST_Windows,
            OwnSingleFamilyCutout = (300, wallId, placement,
                new FamilyCutLoopData([[0, 0, 0], [2, 0, 0], [2, 0, 4], [0, 0, 4]], [0, -1, 0], 0)),
            OwnWindowPlanSymbols = ([new DoorPlanSymbol((0, 2), [
                new GRepParserV2.ArcRec { C = [0, 0.25, 0], X = [1, 0, 0], T1 = 2 },
                new GRepParserV2.ArcRec { C = [0, 0, 0], X = [0, 1, 0], T1 = 0.5 },
            ], [glassStyle, frameStyle])], placement),
            Geometry = new GeometryData { Faces = [new() { ExcludedFromTopPlan = modelLeftOut,
                OuterVertices = [[2, 0, 5], [4, 0, 5], [4, 0.5, 5]] }] },
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(1, "First", 0), view, wall, window],
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 8, 0], [1, 1, 1]) },
            UnshadedHiddenLineViews = new HashSet<int> { viewId },
            ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [viewId] = hideGlass ? [glass] : [] },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
                { [glassStyle] = (glass, -1, 1, 1, 0, -1), [frameStyle] = (frame, -1, 2, 2, 0, -1) },
        });

        var plan = PlanPrinter.CollectLevel(document, 1, viewId)!;
        if (!modelLeftOut)
        {
            Assert.Null(plan.DoorSymbols);
            Assert.Empty(plan.BareWindowSills!);
            Assert.Single(plan.WindowGaps);
            return;
        }

        Assert.Empty(plan.WindowGaps);
        Assert.Equal(hideGlass ? [frameStyle] : [glassStyle, frameStyle],
            Assert.Single(plan.DoorSymbols!).Symbol.StyleIds!);
        // The wall top under the opening shows both wall faces and covers what lies below it.
        Assert.Equal(4, Assert.Single(plan.BareWindowSills!).Count);
        foreach (double face in new[] { 0, 0.5 * mm })
            Assert.Contains(plan.WindowSillJoints!, edge => Math.Abs(edge.Y1 - face) < 1e-6
                && Math.Abs(edge.Y2 - face) < 1e-6 && Math.Abs(Math.Abs(edge.X2 - edge.X1) - 2 * mm) < 1e-6);
        Assert.Equal(WhiteFills(plan with { BareWindowSills = null }) + 1, WhiteFills(plan));

        int WhiteFills(PlanPrinter.PlanContent content)
        {
            var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
            PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: viewId);
            return page.Content.Split("1 1 1 rg").Length - 1;
        }
    }

    // A wall tag shows the type mark of its wall; a straight leader runs from the symbol back to the wall line. A saved
    // distance that disagrees with the wall leaves the tag out.
    [SkippableTheory]
    [InlineData(null, 1, 4)]
    [InlineData(3d, 1, 5)]
    [InlineData(-3d, 0, 0)]
    [InlineData(3d, 0, 0, true)]
    public void DrawContent_PrintsASavedWallTagWithItsLeader(double? offset, int texts, int lines,
        bool tagsHidden = false)
    {
        const int viewId = 30, symbol = 900;
        var wall = Wall(100, 1, 0, 0, 0, 10);
        wall.TypeId = 500;
        var type = new Element { Id = 500, CategoryId = (int)BuiltInCategory.OST_Walls };
        Add(type, BuiltInParameter.ALL_MODEL_TYPE_MARK, StorageType.String, "A1");
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("No TrueType font was found on this machine.");

        var (textsWithout, linesWithout) = Drawn(null);
        var (textsWith, linesWith) = Drawn([new(100, symbol, -3, 4, offset)]);

        Assert.Equal(texts, textsWith - textsWithout);
        Assert.Equal(lines, linesWith - linesWithout);

        (int Texts, int Lines) Drawn(List<RevitFileInfo.PlanOpeningTag>? tags)
        {
            var document = RvtDocument.FromInfo(new RevitFileInfo
            {
                Elements = [Level(1, "First", 0), wall, type],
                ViewHiddenCategories = new Dictionary<int, HashSet<int>>
                    { [viewId] = tagsHidden ? [(int)BuiltInCategory.OST_WallTags] : [] },
                PlanOpeningTags = tags == null ? null
                    : new Dictionary<int, List<RevitFileInfo.PlanOpeningTag>> { [viewId] = tags },
                PlanOpeningTagStyles = new Dictionary<int, RevitFileInfo.PlanOpeningTagStyle>
                {
                    [symbol] = new(new TfBlockDeserializer.TitleBlockLabel(0, 0, 0, 0, 1, 1, 0, 0.01, 0.08, 1, 0,
                        (int)BuiltInParameter.ALL_MODEL_TYPE_MARK, "", ""), 10,
                        [new(0.02, 0, 0, 0.02, 0), new(0, 0.02, -0.02, 0, 0), new(-0.02, 0, 0, -0.02, 0),
                            new(0, -0.02, 0.02, 0, 0)], []),
                },
            });
            var pdf = new PdfDocument { Font = font };
            PlanPrinter.DrawContent(pdf.AddPage(PdfPageSize.A3), PlanPrinter.CollectLevel(document, 1, viewId)!, 100,
                20, 20, 0.9, null, document, planViewId: viewId);
            return (Count(Content(pdf), " Tj ET"), Count(Content(pdf), " l S"));
        }
    }

    [Theory]
    [InlineData(0, 10, -3, 4, 3, 0, 4)]
    [InlineData(10, 0, 4, 3, 3, 4, 0)]
    [InlineData(10, 10, 4, 3, 3, null, null)]
    public void WallLeaderEnd_DropsTheTagHeadOnAnAxisAlignedWallLine(double toX, double toY, double x, double y,
        double offset, int? endX, int? endY)
    {
        var end = PlanPrinter.WallLeaderEnd(Wall(100, 1, 0, 0, toX, toY), x, y, offset);

        Assert.Equal(endX == null ? null : (endX.Value, endY!.Value), end);
    }

    // A saved tag of the view's own, or none, over a wall with a door D1 and a window W1; counts the texts drawn. The door
    // is hidden through its category or through its own id.
    private static int OpeningTagTexts(bool savedDoorTag, bool doorsHidden, bool windowTagged = false,
        bool doorHiddenById = false, bool withView = true)
    {
        const int viewId = 30;
        var tags = new List<RevitFileInfo.PlanOpeningTag>();
        if (savedDoorTag) tags.Add(new(200, 900, 2, 3));
        if (windowTagged) tags.Add(new(201, 900, 6, 3));
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(1, "First", 0), Wall(100, 1, 0, 0, 10, 0),
                MarkedOpening(200, BuiltInCategory.OST_Doors, 1, 3, "D1"),
                MarkedOpening(201, BuiltInCategory.OST_Windows, 5, 7, "W1")],
            ViewHiddenCategories = new Dictionary<int, HashSet<int>>
                { [viewId] = doorsHidden ? [(int)BuiltInCategory.OST_Doors] : [] },
            ViewHiddenElements = doorHiddenById ? new Dictionary<int, HashSet<int>> { [viewId] = [200] } : null,
            PlanOpeningTags = tags.Count == 0 ? null : new Dictionary<int, List<RevitFileInfo.PlanOpeningTag>> { [viewId] = tags },
            PlanOpeningTagStyles = new Dictionary<int, RevitFileInfo.PlanOpeningTagStyle>
            {
                [900] = new(new TfBlockDeserializer.TitleBlockLabel(0, 0, 0, 0, 1, 1, 0, 0.01, 0.08, 1, 0,
                    (int)BuiltInParameter.ALL_MODEL_MARK, "", ""), 10, [], []),
            },
        });
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("No TrueType font was found on this machine.");
        var pdf = new PdfDocument { Font = font };
        PlanPrinter.DrawContent(pdf.AddPage(PdfPageSize.A3), PlanPrinter.CollectLevel(document, 1, viewId)!, 100, 20, 20,
            0.9, null, document, planViewId: withView ? viewId : null);
        return Count(Content(pdf), " Tj ET");
    }

    // The view shows phase 20 and has one saved room tag; a second room of its phase has none. The saved tag's number is
    // the only text; once its room belongs to another phase the tag goes, and no generated tags take its place.
    [SkippableTheory]
    [InlineData(20, 1)]
    [InlineData(10, 0)]
    public void DrawContent_ARoomTagGoesWithARoomThePhaseLeavesOut(int taggedRoomPhase, int texts)
    {
        const int viewId = 30, symbol = 900;
        var view = new Element
        {
            Id = viewId, CategoryId = (int)BuiltInCategory.OST_Views,
            NativeStoredParameterIds = [(int)BuiltInParameter.VIEW_PHASE],
        };
        Add(view, BuiltInParameter.VIEW_PHASE, StorageType.ElementId, 20);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(1, "First", 0), Wall(100, 1, 0, 0, 10, 0), view,
                PhasedRoom(700, taggedRoomPhase, "101"), PhasedRoom(701, 20, "102")],
            SerializedProjectPhaseIds = [10, 20],
            PlanRoomTags = new Dictionary<int, List<RevitFileInfo.PlanRoomTag>>
                { [viewId] = [new(700, symbol, 2, 2, null, null)] },
            PlanRoomTagStyles = new Dictionary<int, RevitFileInfo.PlanRoomTagStyle>
            {
                [symbol] = new([(new TfBlockDeserializer.TitleBlockLabel(0, 0, 0, 0, 1, 1, 0, 0.01, 0.08, 1, 0,
                    (int)BuiltInParameter.ROOM_NUMBER, "", ""), 10)], []),
            },
        });
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("No TrueType font was found on this machine.");
        var pdf = new PdfDocument { Font = font };

        PlanPrinter.DrawContent(pdf.AddPage(PdfPageSize.A3), PlanPrinter.CollectLevel(document, 1, viewId)!, 100, 20, 20,
            0.9, null, document, planViewId: viewId);

        Assert.Equal(texts, Count(Content(pdf), " Tj ET"));

        static Element PhasedRoom(int id, int phase, string number)
        {
            var room = new Element
            {
                Id = id, Name = "Room", CategoryId = (int)BuiltInCategory.OST_Rooms, SerializedRoomPhaseId = phase,
                SerializedSpaceBoundary = new GeometryData
                {
                    Faces = [new GeoFace { Normal = [0, 0, 1], OuterVertices = [[0, 0, 0], [5, 0, 0], [5, 4, 0], [0, 4, 0]] }],
                },
            };
            Add(room, BuiltInParameter.ROOM_LEVEL_ID, StorageType.ElementId, 1);
            Add(room, BuiltInParameter.ROOM_NUMBER, StorageType.String, number);
            return room;
        }
    }

    // Revit sets a tag label of regular Arial by its widths in the system layout, as it does a title block label: centred,
    // it sits half a pixel left of its centre. A label of another style keeps the glyph advances.
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void DrawTagSymbol_CentresALabelOfRegularArialByItsSystemLayoutWidth(bool regularArial)
    {
        const int attribute = 7;
        const double centreX = 50, centreY = 40, size = 12 * 25.4 / 72;
        const string text = "101A";
        var font = PdfFonts.TryFind(out _);
        if (!string.Equals(font?.Name, "Arial", StringComparison.OrdinalIgnoreCase) || font == null
            || !WindowsArialLayout.TryMeasureAtSize(text, size, out double layoutWidth, out _))
            throw new SkipException("Windows Arial layout and the embedded Arial font are required.");

        var document = RvtDocument.FromInfo(new RevitFileInfo
            { RegularArialSymbolLabelStyles = regularArial ? new HashSet<int> { attribute } : null });
        var label = new TfBlockDeserializer.TitleBlockLabel(0, 0, 0, 0, 1, 1, 0, 0.01, 0.08, attribute, 0x80,
            (int)BuiltInParameter.ALL_MODEL_MARK, "", "");
        var page = new PdfDocument { Font = font }.AddPage(PdfPageSize.A3);

        PlanPrinter.DrawTagSymbol(page, document, new RevitFileInfo.PlanOpeningTagStyle(label, 12, [], []), text,
            centreX, centreY, 0.1);

        double glyphWidth = text.Sum(c => font.AdvanceOf(font.GlyphOf(c))) * size / font.UnitsPerEm;
        double left = regularArial
            ? centreX - layoutWidth / 2 - WindowsArialLayout.HalfPixelMillimetres : centreX - glyphWidth / 2;
        var match = System.Text.RegularExpressions.Regex.Match(page.Content,
            @"BT /F\d+ 12 Tf (?<x>-?[\d.]+) (?<y>-?[\d.]+) Td");
        Assert.True(match.Success, page.Content);
        Assert.Equal(left * 72 / 25.4, double.Parse(match.Groups["x"].Value, CultureInfo.InvariantCulture), 3);
    }

    [SkippableFact]
    public void DrawContent_OpeningMarksUseTheViewsSavedTagsAndGenerateOnesOnlyForALevelWithoutAView()
    {
        // A view that saves no tag shows none: the reference prints no mark where the view has no tag.
        Assert.Equal(0, OpeningTagTexts(savedDoorTag: false, doorsHidden: false));
        // A level printed without a view gets the generated marks of both openings.
        Assert.Equal(2, OpeningTagTexts(savedDoorTag: false, doorsHidden: false, withView: false));
        // A saved tag of the door stands for the view's own tags, so the untagged window gets no generated mark.
        Assert.Equal(1, OpeningTagTexts(savedDoorTag: true, doorsHidden: false));
        Assert.Equal(2, OpeningTagTexts(savedDoorTag: true, doorsHidden: false, windowTagged: true));
    }

    [SkippableFact]
    public void DrawContent_HidingTheTaggedHostsDropsTheirTagsWithoutGeneratingMarksForTheRest()
    {
        // The door tag is not printed with its hidden category, and the visible window does not take a generated mark
        // in its place: the view still has tags of its own.
        Assert.Equal(0, OpeningTagTexts(savedDoorTag: true, doorsHidden: true));
        // Only the window's saved tag remains.
        Assert.Equal(1, OpeningTagTexts(savedDoorTag: true, doorsHidden: true, windowTagged: true));
    }

    [SkippableFact]
    public void DrawContent_HidingTheTaggedDoorByItsIdDropsItsTagLikeHidingItsCategory()
    {
        Assert.Equal(0, OpeningTagTexts(savedDoorTag: true, doorsHidden: false, doorHiddenById: true));
        Assert.Equal(1, OpeningTagTexts(savedDoorTag: true, doorsHidden: false, windowTagged: true, doorHiddenById: true));
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Doors, true, false)]
    [InlineData(BuiltInCategory.OST_Doors, false, true)]
    [InlineData(BuiltInCategory.OST_Windows, true, false)]
    [InlineData(BuiltInCategory.OST_Windows, false, true)]
    public void DrawContent_HiddenOpeningStillBreaksTheWall(BuiltInCategory category, bool hidden, bool categoryHidden)
    {
        string Draw(bool hide, bool hideCategory)
        {
            var document = HostedOpening(category, hide, hideCategory, out int viewId, out _);
            var content = PlanPrinter.CollectLevel(document, 1, viewId)!;
            var pdf = new PdfDocument();
            PlanPrinter.DrawContent(pdf.AddPage(PdfPageSize.A3), content, 100, 20, 20, 0.9, null, document, planViewId: viewId);
            return Content(pdf);
        }

        string shown = Draw(false, false), hiddenContent = Draw(hidden, categoryHidden);

        // The wall is drawn in two pieces either way, but only the visible insert adds its jambs, leaf or glass.
        Assert.Equal(2, Count(shown, " h B"));
        Assert.Equal(2, Count(hiddenContent, " h B"));
        Assert.True(hiddenContent.Length < shown.Length);
    }

    [Theory]
    [InlineData("A", true)]
    [InlineData("Ж", false)]
    public void DrawPlanGrids_WithoutAFontWritesOnlyANameTheStandardFontHolds(string name, bool drawn)
    {
        var document = Document(Level(1, "First", 0), Wall(100, 1, 0, 0, 10, 0));
        var content = PlanPrinter.CollectLevel(document, 1)!;
        var page = new PdfDocument().AddPage(PdfPageSize.A3);
        var grid = new PlanPrinter.PlanGrid(0, name, 5, (0, 0), (0, 3000), true, false, null, null);

        // The standard PDF font holds printable ASCII only; a grid named outside it keeps its bubble and line.
        PlanPrinter.DrawPlanGrids(page, document, [grid], content, 100, 20, 20);

        Assert.Equal(drawn, page.Content.Contains($"({name}) Tj", StringComparison.Ordinal));
        Assert.Contains(" l S", page.Content);
    }

    [Fact]
    public void GapBetweenEndSegments_StopsEachEndSegmentAtItsLengthFromItsOwnEnd()
    {
        // A 10 m grid with 3 m end segments at its start and 2 m at its end.
        var gap = PlanPrinter.GapBetweenEndSegments((0, 0), (0, 10000), 3000, 2000);

        Assert.NotNull(gap);
        Assert.Equal((0d, 3000d), gap.StartPieceEnd);
        Assert.Equal((0d, 8000d), gap.EndPieceStart);

        var slanted = PlanPrinter.GapBetweenEndSegments((0, 0), (6000, 8000), 3000, 2000);

        Assert.NotNull(slanted);
        Assert.Equal(1800, slanted.StartPieceEnd.X, 8);
        Assert.Equal(2400, slanted.StartPieceEnd.Y, 8);
        Assert.Equal(4800, slanted.EndPieceStart.X, 8);
        Assert.Equal(6400, slanted.EndPieceStart.Y, 8);
    }

    [Theory]
    // The end segments meet or overlap.
    [InlineData(6000, 4000)]
    [InlineData(6000, 5000)]
    // A length that is missing, zero or not a number says nothing about where the segment stops.
    [InlineData(0, 2000)]
    [InlineData(3000, 0)]
    [InlineData(0, 0)]
    [InlineData(-1, 2000)]
    [InlineData(double.NaN, 2000)]
    [InlineData(3000, double.NaN)]
    public void GapBetweenEndSegments_LeavesTheWholeLineWhenTheLengthsDoNotFit(double fromStart, double fromEnd)
    {
        Assert.Null(PlanPrinter.GapBetweenEndSegments((0, 0), (0, 10000), fromStart, fromEnd));
    }

    [Fact]
    public void GapBetweenEndSegments_LeavesTheWholeLineOfAGridWithoutLength()
    {
        Assert.Null(PlanPrinter.GapBetweenEndSegments((0, 0), (0, 0), 1, 1));
    }

    [Fact]
    public void DrawPlanGrids_DrawsOnlyTheEndSegmentsOfAGridWithoutACenterSegment()
    {
        var document = Document(Level(1, "First", 0), Wall(100, 1, 0, 0, 10, 0));
        var content = PlanPrinter.CollectLevel(document, 1)!;
        var whole = new PlanPrinter.PlanGrid(0, "A", 5, (0, 0), (0, 10000), false, false, null, null);
        var gapped = whole with { Gap = PlanPrinter.GapBetweenEndSegments((0, 0), (0, 10000), 3000, 2000) };

        string Draw(PlanPrinter.PlanGrid grid)
        {
            var page = new PdfDocument().AddPage(PdfPageSize.A3);
            PlanPrinter.DrawPlanGrids(page, document, [grid], content, 100, 20, 20);
            return page.Content;
        }

        // With no dash pattern each piece is one stroke: the whole grid takes one, the gapped grid two.
        Assert.Equal(1, Count(Draw(whole), " l S"));
        Assert.Equal(2, Count(Draw(gapped), " l S"));
    }

    [Fact]
    public void DrawContent_WhiteWallFootprintsPreserveTheWallOutline()
    {
        var document = Document(Level(1, "First", 0), Wall(100, 1, 0, 0, 10, 0));
        var content = PlanPrinter.CollectLevel(document, 1)!;

        string gray = Draw(false);
        Assert.Contains("0.72 0.72 0.72 rg", gray, StringComparison.Ordinal);
        Assert.Equal(gray.Replace("0.72 0.72 0.72 rg", "1 1 1 rg", StringComparison.Ordinal), Draw(true));

        string Draw(bool white)
        {
            var page = new PdfDocument().AddPage(PdfPageSize.A3);
            PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, opaqueSiteViewId: white ? 30 : null);
            return page.Content;
        }
    }

    [Theory]
    [InlineData(3, "0.2835 w", "0.5102 w")]
    [InlineData(5, "0.5102 w", "0.2835 w")]
    public void DrawContent_UsesTheProjectionPenForSiteWallsBelowTheCut(
        double wallTop, string expectedPen, string otherPen)
    {
        const int viewId = 30, wallCategory = (int)BuiltInCategory.OST_Walls;
        var wall = Wall(100, 1, 0, 0, 10, 0);
        wall.BoundingBox = [0, -0.4, 0, 10, 0.4, wallTop];
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(1, "First", 0), wall],
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 8, 0], [1, 1, 1]) },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [10] = (wallCategory, -1, 1, 1, 0, -1),
                [11] = (wallCategory, -1, 2, 2, 0, -1),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.1 / 304.8, 0.18 / 304.8] }, []),
        });
        var content = PlanPrinter.CollectLevel(document, 1)!;
        var page = new PdfDocument().AddPage(PdfPageSize.A3);

        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, opaqueSiteViewId: viewId);

        Assert.Contains(expectedPen, page.Content, StringComparison.Ordinal);
        Assert.DoesNotContain(otherPen, page.Content, StringComparison.Ordinal);
        Assert.Contains("1 1 1 rg", page.Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_DrawsAColumnAsAFilledRectangle()
    {
        var document = Document(Level(1, "First", 0), Wall(100, 1, 0, 0, 10, 0), Column(200, 1, 2, 2, 2.5, 2.5));

        PdfDocument pdf = PlanPrinter.Render(document, levelId: 1);
        string content = Content(pdf);

        Assert.Contains(" re B", content);
        Assert.True(Assert.Single(pdf.Pages).RoundLineCaps);
    }

    [Fact]
    public void Render_ClipsAGridThatRunsFarBeyondTheLevel()
    {
        var document = Document(
            Level(1, "First", 0), Wall(100, 1, 0, 0, 10, 0),
            Grid(300, -1000, 0, 1000, 0));

        PdfDocument pdf = PlanPrinter.Render(document, levelId: 1);
        string content = Content(pdf);

        // The grid is drawn (one line), clipped to the level's extent; the page stays the one the wall alone would
        // choose and does not grow to the kilometres the raw grid line spans.
        Assert.Equal(1, Count(content, " l S"));
        Assert.Equal(1, Count(content, " h B"));
        Assert.Equal(PdfPageSize.A4.Landscape, pdf.Pages[0].Size);
    }

    [Fact]
    public void Render_UsesTheGivenPaperAndScale()
    {
        var document = Document(Level(1, "First", 0), Wall(100, 1, 0, 0, 10, 0));

        PdfDocument pdf = PlanPrinter.Render(document, 1, scale: 200, new PlanPrintOptions { PaperSize = PdfPageSize.A3 });
        string content = Content(pdf);

        Assert.Equal(PdfPageSize.A3, pdf.Pages[0].Size);
        Assert.Contains("/MediaBox [0 0 841.8898 1190.5512]", content);
    }

    [Fact]
    public void Render_ThrowsWhenTheLevelHasNoDrawableElement()
    {
        var document = Document(Level(1, "First", 0), new Element { Id = 5, CategoryId = (int)BuiltInCategory.OST_Walls });

        var error = Assert.Throws<InvalidOperationException>(() => PlanPrinter.Render(document));

        Assert.Contains("no level", error.Message);
    }

    [Fact]
    public void Render_RejectsANegativeScale()
    {
        var document = Document(Level(1, "First", 0), Wall(100, 1, 0, 0, 10, 0));

        Assert.Throws<ArgumentOutOfRangeException>(() => PlanPrinter.Render(document, 1, scale: 0));
    }

    // A view printed on its own, not placed on a sheet, is drawn in its own phase: what comes later is not in it.
    [Theory]
    [InlineData(10, 20, 2)]
    [InlineData(10, 30, 1)]
    // Nothing of the level exists yet: the view still prints its page, so a set of views is not cut short.
    [InlineData(30, 30, 0)]
    public void RenderView_DrawsTheViewsOwnPhase(int firstWallPhase, int secondWallPhase, int walls)
    {
        var view = new Element
        {
            Id = 30, CategoryId = (int)BuiltInCategory.OST_Views, NativeRootClassName = "DBViewPlan",
            NativeStoredParameterIds = [(int)BuiltInParameter.VIEW_PHASE, (int)BuiltInParameter.VIEW_PHASE_FILTER],
        };
        Add(view, BuiltInParameter.VIEW_NAME, StorageType.String, "First");
        Add(view, BuiltInParameter.VIEW_PHASE, StorageType.ElementId, 20);
        Add(view, BuiltInParameter.VIEW_PHASE_FILTER, StorageType.ElementId, 800);
        var filter = new Element { Id = 800, SerializedPhaseStatusPresentation = [0, 0, 2, 2, 1, 2, 0] };
        var first = Wall(100, 1, 0, 0, 10, 0);
        first.SerializedCreatedPhaseId = firstWallPhase;
        var second = Wall(101, 1, 0, 5, 10, 5);
        second.SerializedCreatedPhaseId = secondWallPhase;
        var document = Document(Level(1, "First", 0), view, filter, first, second);
        document.RawData.SerializedProjectPhaseIds = [10, 20, 30];

        PdfDocument pdf = PlanPrinter.RenderView(document, 30);

        Assert.Single(pdf.Pages);
        Assert.Equal(walls, Count(Content(pdf), " h B"));
    }

    // What the view hides itself, by element or by category, is not in its plan: no wall, column, floor or room.
    [Theory]
    [InlineData("wall", "shown")]
    [InlineData("wall", "element")]
    [InlineData("wall", "category")]
    [InlineData("column", "shown")]
    [InlineData("column", "element")]
    [InlineData("column", "category")]
    [InlineData("floor", "shown")]
    [InlineData("floor", "element")]
    [InlineData("floor", "category")]
    [InlineData("room", "shown")]
    [InlineData("room", "element")]
    [InlineData("room", "category")]
    public void CollectLevel_LeavesOutWhatTheViewHidesItself(string kind, string hiding)
    {
        const int view = 30;
        var target = kind switch
        {
            "wall" => Wall(101, 1, 0, 5, 10, 5),
            "column" => Column(101, 1, 2, 2, 2.5, 2.5),
            "floor" => new Element
            {
                Id = 101, CategoryId = (int)BuiltInCategory.OST_Floors,
                SketchLoops = [[[0, 0, 0], [10, 0, 0], [10, 5, 0], [0, 5, 0]]],
            },
            _ => new Element
            {
                Id = 101, Name = "Living", CategoryId = (int)BuiltInCategory.OST_Rooms,
                SerializedSpaceBoundary = new GeometryData
                {
                    Faces = [new GeoFace { Normal = [0, 0, 1], OuterVertices = [[0, 0, 0], [5, 0, 0], [5, 4, 0], [0, 4, 0]] }],
                },
            },
        };
        Add(target, kind == "room" ? BuiltInParameter.ROOM_LEVEL_ID : BuiltInParameter.LEVEL_PARAM, StorageType.ElementId, 1);
        // Something else stays, so the plan has content when the whole category goes.
        var kept = kind == "wall" ? Column(200, 1, 8, 8, 8.5, 8.5) : Wall(100, 1, 0, 0, 10, 0);
        var document = Document(Level(1, "First", 0), kept, target);
        document.RawData.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = hiding == "element" ? [101] : [] };
        document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>>
            { [view] = hiding == "category" ? [target.CategoryId!.Value] : [] };

        var content = PlanPrinter.CollectLevel(document, 1, view)!;

        int drawn = kind switch
        {
            "wall" => content.Walls.Count,
            "column" => content.Columns.Count,
            "floor" => content.FloorLoops.Count,
            _ => content.Rooms.Count,
        };
        Assert.Equal(hiding == "shown" ? 1 : 0, drawn);
    }

    // A plan printed without its sheet viewport takes only the phase and options of the view, not what the view hides.
    [Fact]
    public void CollectLevel_WithAPhaseViewOnlyKeepsWhatTheViewHides()
    {
        const int view = 30;
        var hidden = Wall(101, 1, 0, 5, 10, 5);
        var column = Column(102, 1, 2, 2, 2.5, 2.5);
        var document = Document(Level(1, "First", 0), Wall(100, 1, 0, 0, 10, 0), hidden, column);
        document.RawData.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view] = [101] };
        document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [view] = [column.CategoryId!.Value] };

        var content = PlanPrinter.CollectLevel(document, 1, phaseViewId: view)!;

        Assert.Equal(2, content.Walls.Count);
        Assert.Single(content.Columns);
    }

    [Fact]
    public void Render_PicksTheLevelByTheWallsItWillDraw()
    {
        var gone = new[] { Wall(100, 1, 0, 0, 10, 0), Wall(101, 1, 0, 5, 10, 5) };
        foreach (var wall in gone)
        {
            wall.SerializedCreatedPhaseId = 10;
            wall.SerializedDemolishedPhaseId = 20;
        }
        var kept = Wall(102, 2, 0, 0, 10, 0);
        kept.SerializedCreatedPhaseId = 10;
        var document = Document(Level(1, "First", 0), Level(2, "Second", 10), gone[0], gone[1], kept,
            new Element { Id = 10, NativeRootClassName = "ProjectPhase" },
            new Element { Id = 20, NativeRootClassName = "ProjectPhase" });
        document.RawData.SerializedProjectPhaseIds = [10, 20];

        PdfDocument pdf = PlanPrinter.Render(document);

        Assert.Equal("Second", Assert.Single(pdf.Pages).OutlineTitle);
    }

    private static string Content(PdfDocument pdf)
    {
        using var stream = new MemoryStream();
        pdf.Save(stream);
        return PdfTestContent.Read(stream.ToArray());
    }

    private static int Count(string text, string value)
    {
        int count = 0, at = 0;
        while ((at = text.IndexOf(value, at, StringComparison.Ordinal)) >= 0) { count++; at += value.Length; }
        return count;
    }

    [Theory]
    [InlineData(1000, 0, 500)]
    [InlineData(1000, 0, -500)]
    [InlineData(-1000, 0, 500)]
    [InlineData(-1000, 0, -500)]
    [InlineData(0, 1000, 500)]
    [InlineData(0, 1000, -500)]
    [InlineData(0, -1000, 500)]
    [InlineData(0, -1000, -500)]
    public void DrawContent_SwingsADoorThroughAQuarterTurnWhateverTheWallDirection(double x, double y, double side)
    {
        // The middle of the plan, which picks the side the door opens to, lies on one side of the wall or the other.
        double middleX = x == 0 ? side : x / 2, middleY = y == 0 ? side : y / 2;
        var content = new PlanPrinter.PlanContent(
            Walls: [(1, 0, 0, x, y, 200)], Columns: [], Grids: [],
            Gaps: new Dictionary<int, List<(double From, double To)>> { [1] = [(100, 900)] },
            WindowGaps: [], DoorGaps: [(1, 100, 900)], FloorLoops: [], OpeningLoops: [], Rooms: [], Furniture: [],
            Tags: [], MinX: middleX - 1500, MinY: middleY - 1500, MaxX: middleX + 1500, MaxY: middleY + 1500);
        var page = new PdfDocument().AddPage(PdfPageSize.A3);

        PlanPrinter.DrawContent(page, content, 100, 20, 20, drawFallbackDimensions: false);

        // A quarter turn is one Bezier segment; three quarters would be three.
        Assert.Equal(2, page.Content.Split(" c ").Length);
    }

    [Fact]
    public void InViewBasis_RotatesWallsRoomsAndBounds()
    {
        // The building overlay of a turned site plan uses the same view axes as the site: a quarter turn maps
        // (x, y) to (y, -x), so the wall and the room move with the plan and the bounds swap.
        var plan = new PlanPrinter.PlanContent(
            Walls: [(1, 0, 0, 1000, 0, 200)],
            Columns: [(500, 250, 100, 100)],
            Grids: [],
            Gaps: new Dictionary<int, List<(double From, double To)>> { [1] = [(100, 200)] },
            WindowGaps: [],
            DoorGaps: [],
            FloorLoops: [[(0, 0), (1000, 0), (1000, 500), (0, 500)]],
            OpeningLoops: [],
            Rooms: [([(0, 0), (1000, 0), (1000, 500), (0, 500)], "Living", "101", 500)],
            Furniture: [],
            Tags: [(500, 250, 1, 0, "Tag", false)],
            MinX: 0, MinY: 0, MaxX: 1000, MaxY: 500);

        var turned = PlanPrinter.InViewBasis(plan, [0, 1, 0], [-1, 0, 0]);

        var wall = Assert.Single(turned.Walls);
        Assert.Equal(0, wall.X1, 6);
        Assert.Equal(0, wall.Y1, 6);
        Assert.Equal(0, wall.X2, 6);
        Assert.Equal(-1000, wall.Y2, 6);
        var room = Assert.Single(turned.Rooms);
        Assert.Contains(room.Polygon, point => Math.Abs(point.X - 500) < 1e-6 && Math.Abs(point.Y + 1000) < 1e-6);
        Assert.Equal(-1000, turned.MinY, 6);
        Assert.Equal(500, turned.MaxX, 6);
        // The gaps stay attached to their wall and keep their span along it.
        Assert.Equal([(100.0, 200.0)], turned.Gaps[1]);
    }
}
