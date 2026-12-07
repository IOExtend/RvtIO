using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>The path of a sweep along a 3D path is the lines of a sketch its curves were picked from: the path the file keeps
/// is a copy of them, and the lines are what the parameters of the family move.</summary>
public class FamilyPickedPathTests
{
    private const int Sketch = 5;

    private static (int Tag, double[] Start, double[] End) Curve(int tag, double[] start, double[] end) => (tag, start, end);

    private static FamilySketchLine Line(int id, double[] start, double[] end, int sketch = Sketch, bool straight = true) =>
        new(id, sketch, straight, start, end);

    private static Dictionary<int, FamilySketchLine> Lines(params FamilySketchLine[] lines) => lines.ToDictionary(line => line.Id);

    private static FamilyPickedPath? From(IReadOnlyList<(int Tag, double[] Start, double[] End)> curves, bool closed,
        Dictionary<int, int> picks, Dictionary<int, FamilySketchLine> lines, out string? why, HashSet<int>? arcs = null) =>
        FamilyPickedPath.From(curves, closed, picks, lines, arcs ?? [], out why);

    private static FamilySketchLine ArcLine(int id, double[] start, double[] end) =>
        new(id, Sketch, false, start, end, new FamilyArc([-0.5, 0, 1.5], [1, 0, 0], [0, 0, 1], 0.5, Math.PI, Math.PI / 2));

    // The three sides of a door opening: up the left, across the top and down the right.
    private static readonly (int Tag, double[] Start, double[] End)[] Sides =
    [
        Curve(1, [-1, 0, 0], [-1, 0, 2]), Curve(2, [-1, 0, 2], [1, 0, 2]), Curve(3, [1, 0, 2], [1, 0, 0]),
    ];

    private static Dictionary<int, FamilySketchLine> SideLines() => Lines(
        Line(61, [-1, 0, 0], [-1, 0, 2]), Line(62, [-1, 0, 2], [1, 0, 2]), Line(63, [1, 0, 2], [1, 0, 0]));

    [Fact]
    public void ALineIsPickedWhereverItIsDrawn()
    {
        var path = From([Curve(1, [0, 0, 0], [0.5, 0, 0])], false, new() { [1] = 10 }, Lines(Line(10, [0, 0, 0], [0.5, 0, 0])), out var why);

        Assert.Null(why);
        Assert.Equal(new FamilyProfileCurve(10, false), Assert.Single(path!.Curves));
        Assert.False(path.Closed);
        Assert.Equal(Sketch, path.SketchId);
    }

    [Fact]
    public void ALineDrawnTheOtherWayRoundIsRunBackwards()
    {
        var path = From([Curve(1, [0, 0, 0], [0.5, 0, 0])], false, new() { [1] = 10 }, Lines(Line(10, [0.5, 0, 0], [0, 0, 0])), out var why);

        Assert.Null(why);
        Assert.Equal(new FamilyProfileCurve(10, true), Assert.Single(path!.Curves));
    }

    [Fact]
    public void TheCurvesKeepTheOrderThePathRunsAndNotTheOrderOfTheNumbersOfTheLines()
    {
        var path = From(Sides, false, new() { [1] = 63, [2] = 62, [3] = 61 },
            Lines(Line(61, [1, 0, 0], [1, 0, 2]), Line(62, [-1, 0, 2], [1, 0, 2]), Line(63, [-1, 0, 2], [-1, 0, 0])), out var why);

        Assert.Null(why);
        Assert.Equal([new(63, true), new(62, false), new(61, true)], path!.Curves);
    }

    [Fact]
    public void ARingThatClosesIsClosed()
    {
        var ring = (IReadOnlyList<(int, double[], double[])>)[.. Sides, Curve(4, [1, 0, 0], [-1, 0, 0])];
        var lines = SideLines();
        lines.Add(64, Line(64, [1, 0, 0], [-1, 0, 0]));

        var path = From(ring, true, new() { [1] = 61, [2] = 62, [3] = 63, [4] = 64 }, lines, out var why);

        Assert.Null(why);
        Assert.True(path!.Closed);
        Assert.Equal(4, path.Curves.Count);
    }

    [Fact]
    public void ARingThatDoesNotCloseIsRefused()
    {
        var lines = SideLines();

        Assert.Null(From(Sides, true, new() { [1] = 61, [2] = 62, [3] = 63 }, lines, out var why));
        Assert.Contains("close", why);
    }

    [Fact]
    public void ACurveNoLineWasPickedForIsRefused()
    {
        Assert.Null(From(Sides, false, new() { [1] = 61, [3] = 63 }, SideLines(), out var why));
        Assert.Contains("curve 2", why);
    }

    [Fact]
    public void ALineTheSketchesDoNotHoldIsRefused()
    {
        Assert.Null(From(Sides, false, new() { [1] = 61, [2] = 99, [3] = 63 }, SideLines(), out var why));
        Assert.Contains("line 99", why);
    }

    [Fact]
    public void ALineOfNoSketchIsRefused()
    {
        var lines = SideLines();
        lines[62] = Line(62, [-1, 0, 2], [1, 0, 2], sketch: 0);

        Assert.Null(From(Sides, false, new() { [1] = 61, [2] = 62, [3] = 63 }, lines, out var why));
        Assert.Contains("line 62", why);
    }

    [Fact]
    public void ALineThatIsNoStraightLineIsRefused()
    {
        var lines = SideLines();
        lines[62] = Line(62, [-1, 0, 2], [1, 0, 2], straight: false);

        Assert.Null(From(Sides, false, new() { [1] = 61, [2] = 62, [3] = 63 }, lines, out var why));
        Assert.Contains("line 62", why);
    }

    // A curve of the path that is an arc is picked from an arc of the sketch, as one that is a line is from a line.
    [Fact]
    public void AnArcOfThePathIsPickedFromAnArcAndALineFromALine()
    {
        var curves = new[] { Curve(1, [-1, 0, 0], [-1, 0, 1.5]), Curve(2, [-1, 0, 1.5], [-0.5, 0, 2]), Curve(3, [-0.5, 0, 2], [1, 0, 2]) };
        var lines = Lines(Line(61, [-1, 0, 0], [-1, 0, 1.5]), ArcLine(65, [-1, 0, 1.5], [-0.5, 0, 2]), Line(62, [-0.5, 0, 2], [1, 0, 2]));
        var picks = new Dictionary<int, int> { [1] = 61, [2] = 65, [3] = 62 };

        var path = From(curves, false, picks, lines, out var why, arcs: [2]);

        Assert.Null(why);
        Assert.Equal([new(61, false), new(65, false), new(62, false)], path!.Curves);
        // An arc curve picked from a line, and a line curve picked from an arc.
        Assert.Null(From(curves, false, picks, lines, out why));
        Assert.Contains("line 65", why);
        Assert.Null(From(curves, false, picks, lines, out why, arcs: [1, 2]));
        Assert.Contains("line 61", why);
    }

    [Fact]
    public void AnArcRunBackwardsIsReversed()
    {
        var path = From([Curve(1, [-0.5, 0, 2], [-1, 0, 1.5])], false, new() { [1] = 65 },
            Lines(ArcLine(65, [-1, 0, 1.5], [-0.5, 0, 2])), out var why, arcs: [1]);

        Assert.Null(why);
        Assert.Equal(new FamilyProfileCurve(65, true), Assert.Single(path!.Curves));
    }

    [Fact]
    public void LinesOfTwoSketchesAreRefused()
    {
        var lines = SideLines();
        lines[63] = Line(63, [1, 0, 2], [1, 0, 0], sketch: 6);

        Assert.Null(From(Sides, false, new() { [1] = 61, [2] = 62, [3] = 63 }, lines, out var why));
        Assert.Contains("sketch", why);
    }

    [Fact]
    public void ALineThatIsNotWhereItsCurveIsIsRefused()
    {
        var lines = SideLines();
        lines[62] = Line(62, [-1, 0, 2], [1.001, 0, 2]);

        Assert.Null(From(Sides, false, new() { [1] = 61, [2] = 62, [3] = 63 }, lines, out var why));
        Assert.Contains("line 62", why);
    }

    [Fact]
    public void CurvesThatDoNotMeetAreRefused()
    {
        var curves = new[] { Sides[0], Curve(2, [-1, 0, 3], [1, 0, 3]), Sides[2] };
        var lines = SideLines();
        lines[62] = Line(62, [-1, 0, 3], [1, 0, 3]);

        Assert.Null(From(curves, false, new() { [1] = 61, [2] = 62, [3] = 63 }, lines, out var why));
        Assert.Contains("curves 1 and 2", why);
    }

    [Fact]
    public void ALinePickedForTwoCurvesIsRefused()
    {
        Assert.Null(From([Sides[0], Curve(2, [-1, 0, 2], [-1, 0, 0])], false, new() { [1] = 61, [2] = 61 }, SideLines(), out var why));
        Assert.Contains("line 61", why);
    }

    [Fact]
    public void ANoPathIsNoPath()
    {
        Assert.Null(From([], false, [], [], out var why));
        Assert.Contains("no curve", why);
    }
}
