using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

public class ElectricalElevationPipeTests
{
    private const double FeetToMillimetres = 304.8;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Collect_UsesSavedPipeAxesThroughArchitecturalContext(bool shaded)
    {
        var view = Elevation();
        var wall = new Element
        {
            Id = 10,
            CategoryId = (int)BuiltInCategory.OST_Walls,
            Geometry = new GeometryData
            {
                Faces =
                [
                    new GeoFace
                    {
                        Normal = [1, 0, 0],
                        PlaneSurface = true,
                        OuterVertices = [[9, -5, 0], [9, 5, 0], [9, 5, 5], [9, -5, 5]],
                    },
                ],
            },
        };
        var pipe = Pipe(20, [8, -4, 2], [8, 4, 2]);
        var behindFarClip = Pipe(21, [4, -4, 3], [4, 4, 3]);
        var beforePlane = Pipe(22, [11, -4, 4], [11, 4, 4]);
        var hidden = Pipe(23, [8, -4, 4], [8, 4, 4]);
        var document = Document(view, shaded, wall, pipe, behindFarClip, beforePlane, hidden);
        document.RawData.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view.Id] = [hidden.Id] };

        var content = ElevationPrinter.Collect(document, "east", planeView: view)!;
        var axes = content.Edges.Where(edge => edge.CategoryId == (int)BuiltInCategory.OST_PipeCurves);
        if (shaded)
            Assert.Equal(Key(-4, 2, 4, 2), Key(Assert.Single(axes)));
        else
            Assert.Empty(axes);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void Collect_UsesAnnotationSizeAtReciprocallyConnectedPipeFittings(bool transition, bool reciprocal)
    {
        var view = Elevation();
        var left = Pipe(10, [8, -4, 2], [8, transition ? -0.2 : -0.1, 2]);
        var right = Pipe(11, [8, 0.1, 2], [8, 4, 2]);
        var branch = Pipe(12, [7.9, 0, 2], [6, 0, 2]);
        var tee = Fitting(13, PipeFittingPart.Tee, [8, 0, 2]);
        var reducer = Fitting(14, PipeFittingPart.Transition, [8, -0.1, 2]);
        Connect(right, (0, tee.Id, 1));
        Connect(branch, (0, tee.Id, 3));
        if (transition)
        {
            Connect(left, (1, reducer.Id, 2));
            Connect(reducer, (1, tee.Id, 2), (2, left.Id, 1));
        }
        else
            Connect(left, (1, tee.Id, 2));
        var teePorts = new List<(int, int, int)> { (1, right.Id, 0), (3, branch.Id, 0) };
        teePorts.Add((2, transition ? reducer.Id : left.Id, reciprocal ? 1 : 42));
        Connect(tee, teePorts.ToArray());
        var document = Document(view, true, left, right, branch, tee, reducer);

        var content = ElevationPrinter.Collect(document, "east", planeView: view)!;
        var axes = content.Edges.Where(edge => edge.CategoryId == (int)BuiltInCategory.OST_PipeCurves).Select(Key).ToArray();
        Assert.Contains(Key(-4, 2, reciprocal ? transition ? -1 : -0.5 : -0.2, 2), axes);
        Assert.Contains(Key(0.5, 2, 4, 2), axes);
        var drop = content.Edges.Where(edge => edge.CategoryId == (int)BuiltInCategory.OST_PipeCurvesDrop).Select(Key).ToArray();
        Assert.Equal(reciprocal, drop.Contains(Key(-0.5, 2, 0.5, 2)));
    }

    [Fact]
    public void Collect_UsesTheSavedFacingElbowAndTheEndOnDropOpening()
    {
        var view = Elevation();
        var facing = Fitting(10, PipeFittingPart.Elbow, [8, -1, 3],
            new CoarsePipeElbow([8, -1, 3], 0.25, [8, -1.25, 3], [8, -1, 3.25],
                [new([8, -1.25, 3], [8, -1, 3.25], 77)]));
        var endOnElbow = Fitting(20, PipeFittingPart.Elbow, [8, 1, 2],
            new CoarsePipeElbow([8, 1, 2], 0.25, [8, 1, 2.25], [7.75, 1, 2],
                [new([8, 1, 2.25], [7.75, 1, 2], 77)]));
        var riser = Pipe(21, [8, 1, 2.25], [8, 1, 4]);
        var branch = Pipe(22, [7.75, 1, 2], [6, 1, 2]);
        Connect(endOnElbow, (1, riser.Id, 0), (2, branch.Id, 0));
        Connect(riser, (0, endOnElbow.Id, 1));
        Connect(branch, (0, endOnElbow.Id, 2));

        var content = ElevationPrinter.Collect(Document(view, true, facing, endOnElbow, riser, branch),
            "east", planeView: view)!;

        var elbow = Assert.Single(content.Edges, edge => edge.CategoryId == (int)BuiltInCategory.OST_PipeFitting);
        Assert.Equal(77, elbow.ViewLineStyleId);
        Assert.Equal(Key(-1.25, 3, -1, 3.25), Key(elbow));
        var axis = Assert.Single(content.Edges, edge => edge.CategoryId == (int)BuiltInCategory.OST_PipeCurves);
        Assert.Equal(Key(1, 2.5, 1, 4), Key(axis));
        Assert.Contains(content.Edges, edge => edge.CategoryId == (int)BuiltInCategory.OST_PipeCurvesDrop
            && Key(edge) == Key(1, 2, 1, 2.5));
    }

    [Theory]
    [InlineData(-1, (int)BuiltInCategory.OST_PipeCurvesDrop)]
    [InlineData(0, (int)BuiltInCategory.OST_PipeFitting)]
    [InlineData(1, (int)BuiltInCategory.OST_PipeCurvesRiseDrop)]
    public void Collect_PlanUsesTheConnectedTeeProjection(int branchHeight, int symbolCategory)
    {
        var left = Pipe(10, [-4, 0, 2], [-0.1, 0, 2]);
        var right = Pipe(11, [0.1, 0, 2], [4, 0, 2]);
        var branch = branchHeight == 0 ? Pipe(12, [0, 0.1, 2], [0, 3, 2])
            : Pipe(12, [0, 0, 2 + 0.1 * branchHeight], [0, 0, 2 + branchHeight]);
        var tee = Fitting(13, PipeFittingPart.Tee, [0, 0, 2]);
        var outside = Pipe(14, [-4, 1, 8], [4, 1, 8]);
        Connect(left, (1, tee.Id, 1));
        Connect(right, (0, tee.Id, 2));
        Connect(branch, (0, tee.Id, 3));
        Connect(tee, (1, left.Id, 1), (2, right.Id, 0), (3, branch.Id, 0));
        var document = Document(Elevation(), false, left, right, branch, tee, outside);

        var content = ElevationPrinter.CollectElectricalPipes(document, [1, 0, 0], [0, 1, 0], [0, 0, -1],
            -5 * FeetToMillimetres, 0, 50, null, null, plan: true);
        var axes = content.Edges.Where(edge => edge.CategoryId == (int)BuiltInCategory.OST_PipeCurves).Select(Key).ToArray();
        Assert.Contains(Key(-4, 0, -0.5, 0), axes);
        Assert.Contains(Key(0.5, 0, 4, 0), axes);
        Assert.Equal(branchHeight == 0 ? 3 : 2, axes.Length);
        var symbol = content.Edges.Where(edge => edge.CategoryId == symbolCategory).Select(Key).ToArray();
        Assert.NotEmpty(symbol);
        Assert.Equal(branchHeight <= 0, symbol.Contains(Key(-0.5, 0, 0.5, 0)));
        if (branchHeight == 0)
            Assert.Contains(Key(0, 0.5, 0, 3), axes);
    }

    [Fact]
    public void Collect_PlanDrawsATeeOnARiserAsACircle()
    {
        var below = Pipe(10, [0, 0, 1.9], [0, 0, 1]);
        var above = Pipe(11, [0, 0, 2.1], [0, 0, 4]);
        var branch = Pipe(12, [0.1, 0, 2], [3, 0, 2]);
        var tee = Fitting(13, PipeFittingPart.Tee, [0, 0, 2]);
        Connect(below, (0, tee.Id, 1));
        Connect(above, (0, tee.Id, 2));
        Connect(branch, (0, tee.Id, 3));
        Connect(tee, (1, below.Id, 0), (2, above.Id, 0), (3, branch.Id, 0));

        var content = ElevationPrinter.CollectElectricalPipes(Document(Elevation(), false, below, above, branch, tee),
            [1, 0, 0], [0, 1, 0], [0, 0, -1], -5 * FeetToMillimetres, 0, 50, null, null, plan: true);

        var circle = content.Edges.Where(edge => edge.CategoryId == (int)BuiltInCategory.OST_PipeCurvesRiseDrop).ToArray();
        Assert.Equal(48, circle.Length);
        Assert.All(circle, edge => Assert.Equal(0.5 * FeetToMillimetres, double.Hypot(edge.X1, edge.Y1), 6));
        Assert.Equal(Key(0.5, 0, 3, 0),
            Key(Assert.Single(content.Edges, edge => edge.CategoryId == (int)BuiltInCategory.OST_PipeCurves)));
        Assert.Equal(49, content.Edges.Count);
    }

    // The reducer stands at x 0.2 and its family draws a triangle of 0.1, at the radius of 0.5 five times larger.
    // An elbow whose symbol was not read leaves the reducer where it stands.
    [Theory]
    [InlineData(PipeFittingPart.Elbow, true, false, 1.0, 0.5, 1.0)]
    [InlineData(PipeFittingPart.Elbow, false, false, 0.2, -0.3, 0.2)]
    [InlineData(PipeFittingPart.Tee, false, true, 0.5, 1.0, 1.0)]
    [InlineData(null, false, true, 0.2, 0.7, 0.7)]
    [InlineData(null, false, false, 0.2, -0.3, 0.2)]
    internal void Collect_PlanDrawsAReducerAtTheAnnotationSize(PipeFittingPart? beside, bool elbowRead,
        bool pipeAtNarrowEnd, double wide, double narrow, double pipeStart)
    {
        double apex = pipeAtNarrowEnd ? 0.3 : 0.1;
        var pipe = Pipe(10, [pipeAtNarrowEnd ? 0.3 : 0.2, 0, 2], [4, 0, 2]);
        var reducer = Fitting(11, PipeFittingPart.Transition, [0.2, 0, 2]);
        reducer.PipeFitting = reducer.PipeFitting! with
        {
            Symbol =
            [
                new([0.2, -0.2, 2], [0.2, 0.2, 2], 77), new([apex, 0, 2], [0.2, -0.2, 2], 77),
                new([apex, 0, 2], [0.2, 0.2, 2], 77),
            ],
        };
        var elements = new List<Element> { pipe, reducer };
        Connect(pipe, (0, reducer.Id, 2));
        if (beside is { } part)
        {
            var neighbour = Fitting(12, part, [0, 0, 2], elbowRead
                ? new CoarsePipeElbow([0, 0, 2], 0.25, [0.25, 0, 2], [0, 0.25, 2], []) : null);
            Connect(neighbour, (1, reducer.Id, 1));
            Connect(reducer, (1, neighbour.Id, 1), (2, pipe.Id, 0));
            elements.Add(neighbour);
        }
        else
            Connect(reducer, (2, pipe.Id, 0));

        var content = ElevationPrinter.CollectElectricalPipes(Document(Elevation(), false, [..elements]),
            [1, 0, 0], [0, 1, 0], [0, 0, -1], -5 * FeetToMillimetres, 0, 50, null, null, plan: true);

        var symbol = content.Edges.Where(edge => edge.CategoryId == (int)BuiltInCategory.OST_PipeFitting).ToArray();
        Assert.All(symbol, edge => Assert.Equal(77, edge.ViewLineStyleId));
        Assert.Equal([Key(wide, -1, wide, 1), Key(narrow, 0, wide, -1), Key(narrow, 0, wide, 1)],
            symbol.Select(Key));
        Assert.Equal(Key(pipeStart, 0, 4, 0),
            Key(Assert.Single(content.Edges, edge => edge.CategoryId == (int)BuiltInCategory.OST_PipeCurves)));
    }

    [Fact]
    public void Collect_PlanKeepsThePipeAtAReducerWhoseLinesDoNotStartAtItsOrigin()
    {
        var pipe = Pipe(10, [0.3, 0, 2], [4, 0, 2]);
        var reducer = Fitting(11, PipeFittingPart.Transition, [0.2, 0, 2]);
        reducer.PipeFitting = reducer.PipeFitting! with { Symbol = [new([0.25, 0, 2], [0.35, 0, 2], 77)] };
        Connect(pipe, (0, reducer.Id, 2));
        Connect(reducer, (2, pipe.Id, 0));

        var content = ElevationPrinter.CollectElectricalPipes(Document(Elevation(), false, pipe, reducer),
            [1, 0, 0], [0, 1, 0], [0, 0, -1], -5 * FeetToMillimetres, 0, 50, null, null, plan: true);

        Assert.Equal(Key(0.3, 0, 4, 0), Key(Assert.Single(content.Edges)));
    }

    private static (long, long, long, long) Key(ElevationPrinter.CollectedEdge edge) =>
        ElevationPrinter.ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2);

    private static (long, long, long, long) Key(double x0, double y0, double x1, double y1) =>
        ElevationPrinter.ProjectedEdgeKey(x0 * FeetToMillimetres, y0 * FeetToMillimetres, x1 * FeetToMillimetres, y1 * FeetToMillimetres);

    private static Element Elevation()
    {
        var view = new Element
        {
            Id = 99, CategoryId = (int)BuiltInCategory.OST_Views,
            ViewOrigin = [10, 0, 0], ViewDirection = [-1, 0, 0],
            ViewHorizontalDirection = [0, 1, 0], ViewVerticalDirection = [0, 0, 1],
            ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -6, -1, 6, 6, true)
                { FarClip = 5 },
        };
        Add(view, BuiltInParameter.VIEW_SCALE, 50);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, 8);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, 1);
        return view;
    }

    private static RvtDocument Document(Element view, bool shaded, params Element[] elements) =>
        RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, ..elements],
            PipeFittingAnnotationSize = 0.02,
            ShadedVerticalViewKinds = shaded ? new Dictionary<int, int> { [view.Id] = 2 } : null,
        });

    private static void Add(Element element, BuiltInParameter parameter, int value) =>
        element.Parameters.Add(BipHelpers.MakeBipParam((int)parameter, parameter.ToString(), StorageType.Integer, value));

    private static Element Pipe(int id, double[] from, double[] to) => new()
    {
        Id = id,
        CategoryId = (int)BuiltInCategory.OST_PipeCurves,
        MechanicalPlanStrokes = [new(from, to, -1)],
    };

    private static Element Fitting(int id, PipeFittingPart part, double[] origin, CoarsePipeElbow? elbow = null) =>
        new() { Id = id, CategoryId = (int)BuiltInCategory.OST_PipeFitting, PipeFitting = new(part, origin, elbow) };

    private static void Connect(Element owner, params (int Port, int Peer, int PeerPort)[] connections) =>
        owner.SerializedConnectorGraph = connections.Select<(int Port, int Peer, int PeerPort),
            (int Index, int Direction, IReadOnlyList<(int Id, int Index, int Type)> Refs)>(p =>
                (p.Port, 0, [(p.Peer, p.PeerPort, 1)])).ToArray();
}
