using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

/// <summary>What a structural plan shows of the storey under it.</summary>
public class PlanPrinterLowerStoreyTests
{
    private const int LevelId = 10, ViewId = 30, FoundationId = 40, ColumnId = 41, FloorId = 42, BeamStyle = 93;
    private const double Millimetres = 304.8;

    [Theory]
    [InlineData(2, true)]
    [InlineData(1, false)]
    public void StructuralPlanLooksDownToItsViewDepth(int discipline, bool expected)
    {
        // The top of the foundation is under the bottom of the view range and over its view depth.
        var document = Plan(discipline, Foundation(2, 5), Wall());

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, LevelId, ViewId));

        if (!expected)
        {
            Assert.Null(content.LowerFoundations);
            return;
        }
        var foundation = Assert.Single(content.LowerFoundations!);
        Assert.Equal(4, foundation.Seen.Count);
        Assert.Empty(foundation.Covered);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ColumnOfALowerStoreyShowsWhereNothingStandsOverIt(bool floorOverIt, bool expected)
    {
        var elements = new List<Element> { Column(top: 10), Wall() };
        if (floorOverIt) elements.Add(Floor(12));

        var content = Assert.IsType<PlanPrinter.PlanContent>(
            PlanPrinter.CollectLevel(Plan(2, [.. elements]), LevelId, ViewId));

        if (!expected)
        {
            Assert.Empty(content.Columns);
            return;
        }
        Assert.Single(content.Columns);
        var profile = content.ColumnProfiles![0];
        Assert.True(profile.Below);
        Assert.Empty(profile.Over!);
    }

    [Fact]
    public void FoundationEdgeUnderTwoCoversStaysOnePiece()
    {
        var foundation = new PlanPrinter.FoundationProjection([Square(0, 0, 1000, 1000)], Top: 0);

        var split = PlanPrinter.SplitFoundation(foundation,
        [
            new(FloorId, 1, [Square(-100, -100, 400, 1100)]),
            new(FloorId, 2, [Square(400, -100, 1100, 1100)]),
        ]);

        Assert.Empty(split.Seen);
        Assert.Equal(4, split.Covered.Count);
        Assert.All(split.Covered, edge => Assert.Equal(1000, double.Hypot(edge.X2 - edge.X1, edge.Y2 - edge.Y1), 6));
    }

    [Fact]
    public void FoundationPartlyUnderAFloorIsSplitWhereTheFloorEnds()
    {
        var foundation = new PlanPrinter.FoundationProjection([Square(0, 0, 1000, 1000)], Top: 0);

        var split = PlanPrinter.SplitFoundation(foundation, [new(FloorId, 1, [Square(-100, -100, 400, 1100)])]);

        Assert.Equal(400 + 1000 + 400, Length(split.Covered), 6);
        Assert.Equal(600 + 1000 + 600, Length(split.Seen), 6);
    }

    [Fact]
    public void WhatIsLowerThanAFoundationDoesNotCoverIt()
    {
        var foundation = new PlanPrinter.FoundationProjection([Square(0, 0, 1000, 1000)], Top: 5);

        var split = PlanPrinter.SplitFoundation(foundation, [new(FloorId, 5, [Square(-100, -100, 1100, 1100)])]);

        Assert.Empty(split.Covered);
        Assert.Equal(4, split.Seen.Count);
    }

    [Fact]
    public void OpeningInACoverLeavesTheFoundationSeen()
    {
        var foundation = new PlanPrinter.FoundationProjection([Square(0, 0, 1000, 1000)], Top: 0);

        var split = PlanPrinter.SplitFoundation(foundation,
            [new(FloorId, 1, [Square(-500, -500, 1500, 1500), Square(-100, -100, 1100, 1100)])]);

        Assert.Empty(split.Covered);
        Assert.Equal(4, split.Seen.Count);
    }

    [Theory]
    [InlineData(1500, true)]
    [InlineData(-1500, false)]
    public void RoundPileIsWhollyCoveredOrSeen(double coverRight, bool covered)
    {
        var pile = new PlanPrinter.FoundationProjection([], (0, 0, 150), Top: 0);

        var split = PlanPrinter.SplitFoundation(pile, [new(FloorId, 1, [Square(-2000, -2000, coverRight, 2000)])]);

        Assert.Equal(new PlanPrinter.LowerArc(0, 0, 150, 0, 360, covered), Assert.Single(split.Arcs!));
        Assert.Empty(split.Covered);
        Assert.Empty(split.Seen);
    }

    [Theory]
    [InlineData(0, 90, 270)] // The left half is under the cover.
    [InlineData(180, 270, 90)] // The covered half runs through the zero angle.
    public void RoundPilePartlyCoveredIsOneArcCoveredAndOneSeen(double turn, double coveredFrom, double seenFrom)
    {
        var pile = new PlanPrinter.FoundationProjection([], (0, 0, 150), Top: 0);
        var half = turn == 0 ? Square(-2000, -2000, 0, 2000) : Square(0, -2000, 2000, 2000);

        var split = PlanPrinter.SplitFoundation(pile, [new(FloorId, 1, [half])]);

        Assert.Equal(2, split.Arcs!.Count);
        var covered = Assert.Single(split.Arcs, arc => arc.Covered);
        var seen = Assert.Single(split.Arcs, arc => !arc.Covered);
        Assert.Equal(coveredFrom, covered.From, 6);
        Assert.Equal(180, covered.To - covered.From, 6);
        Assert.Equal(seenFrom, seen.From, 6);
        Assert.Equal(180, seen.To - seen.From, 6);
    }

    [Fact]
    public void WallThroughTheCutCoversTheFoundationUnderIt()
    {
        var document = Plan(2, Foundation(2, 5), Wall(), CutWall(1, 3));

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, LevelId, ViewId));

        var foundation = Assert.Single(content.LowerFoundations!);
        // The wall stands over the half of the foundation with the smaller x.
        Assert.Equal(2 * Millimetres + 2 * Millimetres, Length(foundation.Covered), 6);
        Assert.Equal(2 * Millimetres + 2 * Millimetres, Length(foundation.Seen), 6);
    }

    [Fact]
    public void WallThroughTheCutHidesItsPartOfALowerColumn()
    {
        var document = Plan(2, Column(top: 10), Wall(), CutWall(5, 6.5));

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, LevelId, ViewId));

        var profile = Assert.Single(content.ColumnProfiles!).Value;
        Assert.Single(profile.Over!);
    }

    [Fact]
    public void ContentOfALoadedFamilyCoversNothing()
    {
        var floor = Floor(12);
        floor.IsBlockOnly = true;

        var content = Assert.IsType<PlanPrinter.PlanContent>(
            PlanPrinter.CollectLevel(Plan(2, Foundation(2, 5), Wall(), floor), LevelId, ViewId));

        Assert.Empty(Assert.Single(content.LowerFoundations!).Covered);
    }

    [Fact]
    public void SlopedFaceOverAFoundationCoversIt()
    {
        var slope = new Element
        {
            Id = FloorId, CategoryId = (int)BuiltInCategory.OST_Floors,
            Geometry = new GeometryData { Faces = [new() { PlaneSurface = true, Normal = [0, -0.1, 0.995],
                OuterVertices = [[1, 1, 11], [5, 1, 11], [5, 5, 11.4], [1, 5, 11.4]] }] },
        };

        var content = Assert.IsType<PlanPrinter.PlanContent>(
            PlanPrinter.CollectLevel(Plan(2, Foundation(2, 5), Wall(), slope), LevelId, ViewId));

        Assert.Empty(Assert.Single(content.LowerFoundations!).Seen);
    }

    [Fact]
    public void RoundCapCoversThePileUnderIt()
    {
        var document = Plan(2, Pile(70, radius: 1, bottom: 4.2, top: 5), Pile(71, radius: 2, bottom: 5, top: 5.5), Wall());

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, LevelId, ViewId));

        var arcs = content.LowerFoundations!.SelectMany(foundation => foundation.Arcs!).OrderBy(arc => arc.Radius).ToList();
        Assert.Equal([true, false], arcs.Select(arc => arc.Covered));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BeamPartlyUnderAFloorHidesOnlyWhatIsOutsideIt(bool floorOverIt)
    {
        // The beam ends 10 feet past the floor.
        var beam = new Element
        {
            Id = 80, CategoryId = (int)BuiltInCategory.OST_StructuralFraming,
            BoundingBox = [0, 4, 8, 30, 5, 9], Geometry = Box(0, 4, 8, 30, 5, 9),
        };
        beam.Geometry!.Faces[0].GeometryStyle = BeamStyle;
        var elements = new List<Element> { beam, Wall() };
        if (floorOverIt) elements.Add(Floor(12));

        var content = Assert.IsType<PlanPrinter.PlanContent>(
            PlanPrinter.CollectLevel(Plan(2, [.. elements]), LevelId, ViewId));

        Assert.Single(content.FramingProfiles!);
        Assert.Equal(floorOverIt, content.FloorClippedBeamMasks is { Count: 1 });
        Assert.Equal(!floorOverIt, content.FurnitureFillRings is { Count: 1 });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyCoveredEdgesPrintDashed(bool covered)
    {
        var elements = new List<Element> { Foundation(2, 5), Wall() };
        if (covered) elements.Add(CutWall(1, 3));
        var document = Plan(2, [.. elements]);
        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, LevelId, ViewId));
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);

        PlanPrinter.DrawContent(page, content, 50, 20, 20, document: document, planViewId: ViewId,
            drawFallbackDimensions: false);

        Assert.Equal(covered, System.Text.RegularExpressions.Regex.IsMatch(page.Content, @"\[[\d. ]+\] [\d.]+ d\n"));
    }

    [Fact]
    public void TurnedViewTurnsTheArcsAndTheCoversOfAColumn()
    {
        var pile = new PlanPrinter.LowerFoundation([], [], [new(1000, 0, 150, 90, 270, true)]);
        var content = Assert.IsType<PlanPrinter.PlanContent>(
            PlanPrinter.CollectLevel(Plan(2, Column(top: 10), Wall(), CutWall(5, 6.5)), LevelId, ViewId))
            with { LowerFoundations = [pile] };

        // A quarter turn: what points along x comes to point along y.
        var turned = PlanPrinter.InViewBasis(content, [0, -1, 0], [1, 0, 0]);

        var arc = Assert.Single(Assert.Single(turned.LowerFoundations!).Arcs!);
        Assert.Equal((0, 1000), (Math.Round(arc.X, 6), Math.Round(arc.Y, 6)));
        Assert.Equal((180, 360), (Math.Round(arc.From, 6), Math.Round(arc.To, 6)));
        var before = Assert.Single(content.ColumnProfiles!).Value.Over![0][0][0];
        var after = Assert.Single(turned.ColumnProfiles!).Value.Over![0][0][0];
        Assert.Equal((-before.Y, before.X), (after.X, after.Y));
    }

    private static double Length(IEnumerable<ElevationPrinter.CollectedEdge> edges) =>
        edges.Sum(edge => double.Hypot(edge.X2 - edge.X1, edge.Y2 - edge.Y1));

    // A wall from under the plan to above its cut, between two x positions and over the whole depth of the plan.
    private static Element CutWall(double x0, double x1) => new()
    {
        Id = 60, TypeId = 61, CategoryId = (int)BuiltInCategory.OST_Walls,
        BoundingBox = [x0, 0, 0, x1, 20, 30], Geometry = Box(x0, 0, 0, x1, 20, 30),
    };

    private static List<(double X, double Y)> Square(double x0, double y0, double x1, double y1) =>
        [(x0, y0), (x1, y0), (x1, y1), (x0, y1)];

    private static RvtDocument Plan(int discipline, params Element[] elements)
    {
        var level = new Element { Id = LevelId, CategoryId = (int)BuiltInCategory.OST_Levels };
        level.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_ELEV, "Elevation", StorageType.Double, 10.0));
        var view = new Element { Id = ViewId };
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DISCIPLINE, "Discipline",
            StorageType.Integer, discipline));
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DETAIL_LEVEL, "Detail Level",
            StorageType.Integer, 3));
        return RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [level, view, .. elements],
            OpaquePlanViews = new HashSet<int> { ViewId },
            ViewHiddenLineModes = new Dictionary<int, int> { [ViewId] = 1 },
            // Cut 14, top 18, bottom 6, view depth 4.
            PlanViewRanges = new Dictionary<int, (double[], int[])>
                { [ViewId] = ([4, 8, -4, -6], [LevelId, LevelId, LevelId, LevelId]) },
            PenWidthTable = (new Dictionary<int, double[]> { [50] = [0.25 / Millimetres, 0.35 / Millimetres] }, []),
            // Foundations in pen 2, solid; their hidden lines in pen 1 with 9 point dashes and spaces.
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [90] = ((int)BuiltInCategory.OST_StructuralFoundation, -1, 1, 2, 0, 0),
                [91] = ((int)BuiltInCategory.OST_HiddenStructuralFoundationLines, -1, 1, 1, 0, 92),
                [BeamStyle] = ((int)BuiltInCategory.OST_StructuralFraming, -1, 1, 1, 0, -3000010),
            },
            LinePatterns = new Dictionary<int, (string, List<(double, int)>)>
                { [92] = ("Dash", [(9.0 / 864, 0), (9.0 / 864, 1)]) },
        });
    }

    private static Element Wall()
    {
        var wall = new Element { Id = 50, CategoryId = (int)BuiltInCategory.OST_Walls,
            Location = new LocationCurve { CurveType = "Line", StartPoint = [0, 0, 10], EndPoint = [20, 0, 10] } };
        wall.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_PARAM, "Level", StorageType.ElementId, LevelId));
        return wall;
    }

    private static Element Foundation(double bottom, double top) => new()
    {
        Id = FoundationId, CategoryId = (int)BuiltInCategory.OST_StructuralFoundation,
        BoundingBox = [2, 2, bottom, 4, 4, top], Geometry = Box(2, 2, bottom, 4, 4, top),
    };

    private static Element Column(double top) => new()
    {
        Id = ColumnId, CategoryId = (int)BuiltInCategory.OST_StructuralColumns,
        BoundingBox = [6, 2, 0, 7, 3, top], Geometry = Box(6, 2, 0, 7, 3, top),
    };

    private static Element Floor(double top) => new()
    {
        Id = FloorId, CategoryId = (int)BuiltInCategory.OST_Floors,
        BoundingBox = [0, 0, top - 1, 20, 20, top], Geometry = Box(0, 0, top - 1, 20, 20, top),
    };

    // A round foundation standing at (3, 3).
    private static Element Pile(int id, double radius, double bottom, double top)
    {
        List<double[]> Circle(double z) => Enumerable.Range(0, 16)
            .Select(i => new[] { 3 + radius * Math.Cos(i * Math.PI / 8), 3 + radius * Math.Sin(i * Math.PI / 8), z })
            .ToList();
        var faces = new List<GeoFace>
        {
            new() { PlaneSurface = true, Normal = [0, 0, 1], OuterVertices = Circle(top) },
            new() { PlaneSurface = true, Normal = [0, 0, -1], OuterVertices = Circle(bottom) },
            new() { CurvedSurface = true, Normal = [1, 0, 0], OuterVertices = [.. Circle(bottom), .. Circle(top)],
                AnalyticCylinderOrigin = [3, 3, bottom], AnalyticCylinderAxis = [0, 0, 1], AnalyticCylinderRadius = radius },
        };
        return new Element
        {
            Id = id, CategoryId = (int)BuiltInCategory.OST_StructuralFoundation,
            BoundingBox = [3 - radius, 3 - radius, bottom, 3 + radius, 3 + radius, top],
            Geometry = new GeometryData { Faces = faces, BrepSolids = [new() { IsClosed = true, FaceIndices = [0, 1, 2] }] },
        };
    }

    private static GeometryData Box(double x0, double y0, double z0, double x1, double y1, double z1)
    {
        double[][] low = [[x0, y0, z0], [x1, y0, z0], [x1, y1, z0], [x0, y1, z0]];
        double[][] high = [[x0, y0, z1], [x1, y0, z1], [x1, y1, z1], [x0, y1, z1]];
        double[][] outward = [[0, -1, 0], [1, 0, 0], [0, 1, 0], [-1, 0, 0]];
        var faces = new List<GeoFace>
        {
            new() { PlaneSurface = true, Normal = [0, 0, 1], OuterVertices = [.. high] },
            new() { PlaneSurface = true, Normal = [0, 0, -1], OuterVertices = [.. low] },
        };
        for (int i = 0; i < 4; i++)
        {
            int next = (i + 1) % 4;
            faces.Add(new GeoFace { PlaneSurface = true, Normal = outward[i],
                OuterVertices = [low[i], low[next], high[next], high[i]] });
        }
        return new GeometryData { Faces = faces, BrepSolids = [new() { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] }] };
    }
}
