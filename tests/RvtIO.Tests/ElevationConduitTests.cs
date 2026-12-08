using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

public class ElevationConduitTests
{
    private const double FeetToMillimetres = 304.8;
    private const int Conduits = (int)BuiltInCategory.OST_Conduit;
    private const int Fittings = (int)BuiltInCategory.OST_ConduitFitting;
    private const int Drops = (int)BuiltInCategory.OST_ConduitDrop;
    // A symbol 0.02 ft across on paper stands 0.5 ft in radius in the model at 1:50.
    private const double Radius = 0.5;

    [Fact]
    public void Collect_DrawsConduitsAndFittingsAsLinesInPlaceOfTheirBodies()
    {
        var conduit = Conduit(10, [8, -4, 2], [8, -1, 2]);
        var bend = Fitting(11, replaces: true, ([8, -1, 2], [8, 0, 3]));
        var box = Fitting(12, replaces: false, ([8, 1, 3], [8, 2, 3]));
        var beyondFarClip = Conduit(13, [4, -4, 3], [4, 4, 3]);
        var slanting = Conduit(14, [6, 1, 1], [4, 3, 1]);
        var hidden = Conduit(15, [8, -4, 4], [8, 4, 4]);

        var graphics = Collect(null, [hidden.Id], conduit, bend, box, beyondFarClip, slanting, hidden);

        // The slanting conduit crosses the far clip, 5 ft behind the plane at x = 10, halfway.
        Assert.Equal(new[] { Key(-4, 2, -1, 2), Key(1, 1, 2, 1) }.Order(), Lines(graphics, Conduits).Order());
        Assert.Equal(new[] { Key(-1, 2, 0, 3), Key(1, 3, 2, 3) }.Order(), Lines(graphics, Fittings).Order());
        Assert.Equal(new[] { 10, 11, 14 }, graphics.ReplacedBodies.Order());
        Assert.Empty(graphics.DropSymbols);
    }

    [Theory]
    [InlineData(ElevationPrinter.CircleDropSymbol, true, true)]
    [InlineData(ElevationPrinter.CircleDropSymbol, false, false)]
    [InlineData(ElevationPrinter.CircleDropSymbol + 1, true, false)]
    public void Collect_PutsTheDropSymbolOnAConduitRunningAwayFromABend(int type, bool bends, bool expected)
    {
        // The bend comes up from below and turns away from the viewer, into the conduit seen end-on.
        var bend = Fitting(10, bends, ([8, 1, 0], [8, 1, 2]));
        var away = Conduit(11, [8, 1, 2], [6, 1, 2]);
        var beyond = Conduit(12, [6, -4, 2], [6, 4, 2]);
        var infront = Conduit(13, [9, -4, 2.25], [9, 4, 2.25]);
        Connect(away, (0, bend.Id, 1));

        var graphics = Collect(type, [], bend, away, beyond, infront);

        Assert.Equal(expected, graphics.DropSymbols.Count == 1);
        Assert.Equal(expected, graphics.ReplacedBodies.Contains(away.Id));
        var inFront = Key(-4, 2.25, 4, 2.25);
        Assert.Contains(inFront, Lines(graphics, Conduits));
        if (!expected)
        {
            Assert.Contains(Key(1, 0, 1, 2), Lines(graphics, Fittings));
            Assert.Contains(Key(-4, 2, 4, 2), Lines(graphics, Conduits));
            Assert.DoesNotContain(graphics.Edges, edge => edge.CategoryId == Drops);
            return;
        }
        // The symbol hides the lines of the bend and of what stands behind it, and no line in front of it.
        Assert.Equal(Key(1, 0, 1, 2 - Radius), Assert.Single(Lines(graphics, Fittings)));
        Assert.Equal(new[] { inFront, Key(-4, 2, 1 - Radius, 2), Key(1 + Radius, 2, 4, 2) }.Order(),
            Lines(graphics, Conduits).Order());
        var disc = Assert.Single(graphics.DropSymbols);
        Assert.All(disc.Ring, point => Assert.Equal(Radius * FeetToMillimetres,
            double.Hypot(point.X - FeetToMillimetres, point.Y - 2 * FeetToMillimetres), 6));
        // The near end of the conduit is at x = 8, and the view depth grows toward -x.
        Assert.Equal((-8 * FeetToMillimetres, away.Id), (disc.Depth, disc.Conduit));
        Assert.Equal(48, graphics.Edges.Count(edge => edge.CategoryId == Drops));
    }

    [Fact]
    public void Collect_GivesALineRunningIntoTheViewItsDepthAtEachPoint()
    {
        var level = Conduit(10, [8, -4, 2], [8, 4, 2]);
        var slanting = Conduit(11, [8, -4, 3], [6, 4, 3]);

        var edges = Collect(null, [], level, slanting).Edges;

        Assert.Null(edges.Single(edge => edge.Y1 == 2 * FeetToMillimetres).EdgeDepth);
        var depth = edges.Single(edge => edge.Y1 == 3 * FeetToMillimetres).EdgeDepth!;
        Assert.Equal(-8 * FeetToMillimetres, depth.At(-4 * FeetToMillimetres, 3 * FeetToMillimetres), 6);
        Assert.Equal(-7 * FeetToMillimetres, depth.At(0, 3 * FeetToMillimetres), 6);
        Assert.Equal(-6 * FeetToMillimetres, depth.At(4 * FeetToMillimetres, 3 * FeetToMillimetres), 6);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Collect_LeavesOutTheLinesOfASubcategoryTheViewHides(bool hide, bool drawn)
    {
        const int subcategory = -2000999;
        var bend = Fitting(10, replaces: true, ([8, -1, 2], [8, 1, 2]));

        var graphics = Collect(null, [], hide ? [subcategory] : [],
            new() { [7] = (subcategory, -1, 1, 1, 0, -1) }, bend);

        Assert.Equal(drawn, graphics.Edges.Count == 1);
        // The body gives way to the lines either way.
        Assert.Equal(bend.Id, Assert.Single(graphics.ReplacedBodies));
    }

    [Theory]
    [InlineData(0x007F00, true, 0, 197, 0)]
    [InlineData(0x7F00FF, true, 255, 0, 197)]
    [InlineData(0x7F00FF, false, 255, 0, 127)]
    public void DropSymbolFill_LightensTheSavedColourUnderAmbientLight(int rgb, bool ambientLit, int red, int green,
        int blue)
    {
        var fill = ElevationPrinter.DropSymbolFill(rgb, ambientLit);

        Assert.Equal(red / 255d, fill.R, 9);
        Assert.Equal(green / 255d, fill.G, 9);
        Assert.Equal(blue / 255d, fill.B, 9);
    }

    private static ElevationPrinter.ConduitGraphics Collect(int? dropType, int[] hidden, params Element[] elements) =>
        Collect(dropType, hidden, [], [], elements);

    private static ElevationPrinter.ConduitGraphics Collect(int? dropType, int[] hidden, int[] hiddenCategories,
        Dictionary<int, (int, int, int, int, int, int)> styles, params Element[] elements) =>
        ElevationPrinter.CollectConduits(RvtDocument.FromInfo(new RevitFileInfo
            {
                Elements = [..elements],
                ConduitDropSymbol = dropType is int type ? (0.02, type) : null,
                GraphicsStylePens = styles,
            }),
            // The view looks along -x from the plane at x = 10 as far as 5 ft.
            [0, 1, 0], [0, 0, 1], [-1, 0, 0], -10 * FeetToMillimetres, -5 * FeetToMillimetres, 50,
            hidden.ToHashSet(), hiddenCategories.ToHashSet());

    private static IEnumerable<(long, long, long, long)> Lines(ElevationPrinter.ConduitGraphics graphics, int category) =>
        graphics.Edges.Where(edge => edge.CategoryId == category)
            .Select(edge => ElevationPrinter.ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2));

    private static (long, long, long, long) Key(double x0, double y0, double x1, double y1) =>
        ElevationPrinter.ProjectedEdgeKey(x0 * FeetToMillimetres, y0 * FeetToMillimetres,
            x1 * FeetToMillimetres, y1 * FeetToMillimetres);

    private static Element Conduit(int id, double[] from, double[] to) => new()
    {
        Id = id, CategoryId = Conduits, ConduitStrokes = [new(from, to, -1)], ConduitLinesReplaceBody = true,
    };

    private static Element Fitting(int id, bool replaces, (double[] From, double[] To) line) => new()
    {
        Id = id, CategoryId = Fittings, ConduitStrokes = [new StyledModelLine(line.From, line.To, 7)],
        ConduitLinesReplaceBody = replaces,
    };

    private static void Connect(Element owner, params (int Port, int Peer, int PeerPort)[] connections) =>
        owner.SerializedConnectorGraph = connections.Select<(int Port, int Peer, int PeerPort),
            (int Index, int Direction, IReadOnlyList<(int Id, int Index, int Type)> Refs)>(p =>
                (p.Port, 0, [(p.Peer, p.PeerPort, 1)])).ToArray();
}
