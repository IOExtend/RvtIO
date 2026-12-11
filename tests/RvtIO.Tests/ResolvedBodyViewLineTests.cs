using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The family lines of an instance that keeps its own resolved body.</summary>
public class ResolvedBodyViewLineTests
{
    // A quarter turn about z, then a move.
    private static readonly double[] Placement = [0, -1, 0, 1, 0, 0, 0, 0, 1, 10, 20, 30];

    private static ViewFacingLine Line(double length) => new([0, 2, 3], [length, 2, 3], [0, 1, 0], 7);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LinesComeFromTheGraphicsOfTheInstanceElseFromTheSymbol(bool embedded)
    {
        var element = new Element { Id = 1 };

        Add(element, Placement, symbolId: 5, embedded ? [Line(6)] : null);

        var line = Assert.Single(element.Geometry!.ViewFacingLines!);
        Assert.Equal(new[] { 8d, 20, 33 }, line.Start);
        Assert.Equal(new[] { 8d, embedded ? 26 : 24, 33 }, line.End);
        Assert.Equal(new[] { -1d, 0, 0 }, line.Axis);
    }

    [Fact]
    public void DirectionsThatHideALineTurnWithThePlacement()
    {
        var element = new Element { Id = 1 };

        Add(element, Placement, symbolId: 5,
            [new([0, 2, 3], [1, 2, 3], [0, 0, 0], 7, (3, 2), [[1, 0, 0], [0, 0, 1]])]);

        Assert.Equal(new[] { new[] { 0d, 1, 0 }, [0, 0, 1] }, Assert.Single(element.Geometry!.ViewFacingLines!).HiddenAlong);
    }

    [Theory]
    [InlineData(2, 5)] // a placement that scales
    [InlineData(1, 9)] // a symbol with no graphics
    public void NoLinesWithoutARigidlyPlacedSource(double scale, int symbolId)
    {
        var element = new Element { Id = 1 };

        Add(element, [scale, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0], symbolId, embedded: null);

        Assert.Null(element.Geometry);
    }

    [Fact]
    public void UnreadableLinesOfTheInstanceAreNotReplacedByTheSymbols()
    {
        var element = new Element { Id = 1 };

        Add(element, Placement, symbolId: 5, embedded: []);

        Assert.Null(element.Geometry);
    }

    [SkippableFact]
    public void CutBackBeamOfTheStructuralSampleEndsEachSideWhereItsFaceEnds()
    {
        const string file = "rst_basic_sample_project.rvt";
        var info = new RvtFileReader().Read(TestFiles.TryFindRelative(Path.Combine("2022", file)) ?? TestFiles.Find(file));

        var lines = info.Elements.Single(e => e.Id == 1417466).Geometry!.ViewFacingLines!;

        // The side with the flange tips runs about 0.24 ft further than the web side; the symbol's own lines end between.
        var ends = lines.Where(line => Math.Abs(line.Axis[0]) > 0.5).ToLookup(line => Math.Sign(line.Axis[0]),
            line => Math.Min(line.Start[1], line.End[1]));
        Assert.All(ends[1], end => Assert.InRange(end, -59.90, -59.86));
        Assert.All(ends[-1], end => Assert.InRange(end, -59.66, -59.62));
        Assert.Equal((2, 2, 6), (ends[1].Count(), ends[-1].Count(), lines.Count));
    }

    [Fact]
    public void LinesTheElementAlreadyHasAreKept()
    {
        var own = Line(1);
        var element = new Element { Id = 1, Geometry = new GeometryData { ViewFacingLines = [own] } };

        Add(element, Placement, symbolId: 5, embedded: null);

        Assert.Same(own, Assert.Single(element.Geometry!.ViewFacingLines!));
    }

    private static void Add(Element element, double[] placement, int symbolId, List<ViewFacingLine>? embedded)
    {
        var state = new ParsingState();
        state.GrepBlocks[5] = new GRepData { ViewFacingLines = [Line(4)] };
        var grep = new GRepData
        {
            ResolvedBodySource = new() { SymbolElemId = symbolId, Transform = placement, ViewFacingLines = embedded },
        };

        ElementBuilder.AddResolvedBodyViewLines(element, grep, state);
    }
}
