using RvtIO.Families;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>An arc of a segmented path in every position it can lie: its two legs are always the tangents at its ends, and the page
/// cuts it as C# does.</summary>
public class FamilySegmentedBreakTests
{
    public static IEnumerable<object[]> Positions()
    {
        foreach (int normal in new[] { 0, 1, 2 })
            foreach (int along in new[] { 0, 1, 2 }.Where(axis => axis != normal))
                foreach (int way in new[] { 1, -1 })
                    foreach (int centre in new[] { 1, -1 })
                        foreach (double angle in new[] { 0.2, 0.7853981633974483, 1.0, Math.PI / 3 })
                            yield return [normal, along, way, centre, angle];
    }

    private static double[] Centre(GeoFace face) =>
        [.. Enumerable.Range(0, 3).Select(axis => face.OuterVertices!.Average(vertex => vertex[axis]))];

    [Theory]
    [MemberData(nameof(Positions))]
    public void TheLegsAreTheTangentsAtTheEndsOfTheArcWhicheverWayItLies(int normal, int along, int way, int centre, double angle)
    {
        var model = SyntheticSweep.Oriented(normal, new FamilyStep(along, way), centre);
        var sweep = Assert.Single(model.Sweeps) with { MaxSegment = 1.2 };
        var positions = new List<double>(model.Variables.Select(variable => variable.Stored));
        var turn = Assert.IsType<FamilyTurn>(sweep.Turn);
        positions[turn.Angle] = angle;

        var faces = FamilySweepBuilder.Faces(sweep, positions);

        double radius = 0.6;
        double area = 48 * 0.5 * 0.1 * 0.1 * Math.Sin(2 * Math.PI / 48);
        Assert.Equal(area * 2 * radius * Math.Tan(angle / 2), SyntheticSweep.Volume(faces), 1e-9);
        // The end of the arc is where the circle of the arc puts it.
        int across = turn.Centre.Axis;
        double[] start = [.. SyntheticSweep.Start], centrePoint = [.. start];
        centrePoint[across] += turn.Centre.Way * radius;
        double[] toStart = new double[3], leaves = new double[3];
        toStart[across] = -turn.Centre.Way;
        leaves[along] = way;
        double[] stop = [.. Enumerable.Range(0, 3).Select(axis => centrePoint[axis] + radius * (Math.Cos(angle) * toStart[axis] + Math.Sin(angle) * leaves[axis]))];
        Assert.Contains(faces, face => face.OuterVertices!.Count == 48 && Enumerable.Range(0, 3).All(axis => Math.Abs(Centre(face)[axis] - stop[axis]) < 1e-9));
    }
}

public class FamilySegmentedPageTests
{
    public static IEnumerable<object[]> Lies()
    {
        foreach (int normal in new[] { 0, 1, 2 })
            foreach (int along in new[] { 0, 1, 2 }.Where(axis => axis != normal))
                foreach (int way in new[] { 1, -1 })
                    foreach (int centre in new[] { 1, -1 })
                        yield return [normal, along, way, centre];
    }

    [SkippableTheory]
    [MemberData(nameof(Lies))]
    public void ThePageCutsAnArcAsCSharpDoes(int normal, int along, int way, int centre)
    {
        var model = SyntheticSweep.Oriented(normal, new FamilyStep(along, way), centre);
        model = model with { Sweeps = [model.Sweeps[0] with { MaxSegment = 1.2 }] };
        var codes = FamilyTypeProgramTests.AssertSame(FamilyTypeProgramTests.Prepared(model),
            [(SyntheticSweep.Bend, 0.6), (SyntheticSweep.SweepAngle, 1)],
            [(SyntheticSweep.Bend, 0.6), (SyntheticSweep.SweepAngle, 0.7853981633974483)],
            [(SyntheticSweep.Bend, 0.6), (SyntheticSweep.SweepAngle, 1.2)],
            [(SyntheticSweep.Bend, 0.6), (SyntheticSweep.SweepAngle, 1.2 + 1e-12)],
            [(SyntheticSweep.Bend, 0.6), (SyntheticSweep.SweepAngle, 1.2000001)],
            [(SyntheticSweep.Bend, 0.6), (SyntheticSweep.SweepAngle, 0)],
            [(SyntheticSweep.Bend, 0.6), (SyntheticSweep.SweepAngle, -0.5)],
            [(SyntheticSweep.Bend, 0.6), (SyntheticSweep.SweepAngle, 1e-5)],
            [(SyntheticSweep.Bend, 0), (SyntheticSweep.SweepAngle, 1)],
            [(SyntheticSweep.Bend, -0.6), (SyntheticSweep.SweepAngle, 1)],
            [(SyntheticSweep.Bend, 3), (SyntheticSweep.SweepAngle, 0.3)],
            [(SyntheticSweep.Bend, 0.05), (SyntheticSweep.SweepAngle, 0.7)],
            [(SyntheticSweep.Bend, 0.1), (SyntheticSweep.SweepAngle, 0.7)],
            [(SyntheticSweep.Bend, 0.1000001), (SyntheticSweep.SweepAngle, 0.7)],
            [(SyntheticSweep.Bend, 0.12), (SyntheticSweep.SweepAngle, 0.7)]);
        // Computed (ok) up to the largest angle and while the profile (0.1) stays inside the radius; refused at no angle, a negative
        // one, no radius, a negative one and a radius the profile reaches.
        Assert.Equal(["", "", "", "", "", "degenerate-geometry", "degenerate-geometry", "", "degenerate-geometry", "degenerate-geometry", "",
            "degenerate-geometry", "degenerate-geometry", "degenerate-geometry", ""], codes);
    }
}
