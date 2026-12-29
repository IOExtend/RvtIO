using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>The branch that <see cref="FamilyTurnedFrame"/> turns to the axes: the sweeps and swept blends along lines a locked angle
/// holds at a slant. Any other form drawn from such lines is built where the file draws it.</summary>
public class FamilyTurnedFrameTests
{
    private const int Extrusion = SyntheticFamily.Extrusion, Path = 45, PathSketch = 80, AcrossX = 11, AcrossY = 12;
    private const long Depth = 102, Length = 110;
    private const double Lean = Math.PI / 6;
    private static readonly double Cos = Math.Cos(Lean), Sin = Math.Sin(Lean);

    /// <summary>A length between the ends of a line, along it.</summary>
    private static FamilyDimensionRecord LengthOf(int id, FamilySketchLine line, long segmentFlag, long parameter, double length) =>
        SyntheticFamily.Linear(id, 0, 12, [(line.Id, 0, 0), (line.Id, 0, 1)], [segmentFlag], [parameter], [length]) with
        {
            Axis = [.. line.End.Zip(line.Start, (end, start) => (end - start) / length)],
        };

    private static FamilyAngularDimension HeldToTheLevel(int id, int line, double angle) =>
        new(id, [new(line, 0, -1), new(7, 0, -1)], -1, angle, 12, FamilyRules.LockedSegmentFlag, false);

    private static FamilyReferrer Named(int dimension, string className, int line) =>
        new(dimension, className, "GeomSegInPlaneRef.GeomRef.m_elemId", line);

    /// <summary>A rectangle 2 by 1 in a front view, turned 30 degrees about its corner at the origin: locked angles to the level hold
    /// two opposite sides, locked lengths the size of all four, and a label the depth it is extruded to.</summary>
    private static FamilyRecords FrontRectangle()
    {
        var leaf = SyntheticFamily.Leaf();
        double[][] corners = [[0, 0, 0], [2 * Cos, 0, 2 * Sin], [2 * Cos - Sin, 0, 2 * Sin + Cos], [-Sin, 0, Cos]];
        FamilySketchLine[] lines = [.. Enumerable.Range(0, 4).Select(i => new FamilySketchLine(41 + i, 40, true, corners[i], corners[(i + 1) % 4]))];
        return leaf with
        {
            Lines = lines,
            Planes = [.. leaf.Planes.Where(plane => plane.ElementId is 1 or 4 or 6 or 7)],
            Dimensions =
            [
                SyntheticFamily.Linear(22, 1, 8, [(4, 0, -1), (6, 0, -1)], [0], [Depth], [0.5]),
                SyntheticFamily.Alignment(30, 0, (1, 0, -1), (41, 0, 0)), SyntheticFamily.Alignment(31, 2, (7, 0, -1), (41, 0, 0)),
                SyntheticFamily.Alignment(34, 1, (6, 0, -1), (Extrusion, 0, -1)),
                .. lines.Select((line, i) => LengthOf(35 + i, line, FamilyRules.LockedSegmentFlag, -1, i % 2 == 0 ? 2 : 1)),
            ],
            Constraints = [new(40, "VarSketchPPConstrObj")],
            AngularDimensions = [HeldToTheLevel(90, 41, Lean), HeldToTheLevel(92, 43, Lean)],
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [40] = new([0, 1, 0], new(4, -1, -1)) },
            Extrusions = [leaf.Extrusions[0] with { End = 0.5, PlaneNormal = [0, 1, 0], PlaneHost = new(4, 0, -1) }],
            Referrers =
            [
                .. leaf.Referrers.Where(referrer => referrer.RecordId is Extrusion or 40 or 41),
                new(51, "SketchPlane", "OnDatumPlaneRef.OneElementMovablePlaneRef.m_datumPlaneId", 4),
                Named(30, "Alignment", 41), Named(31, "Alignment", 41), Named(90, "AngularDim", 41), Named(92, "AngularDim", 43),
                .. lines.Select((line, i) => Named(35 + i, "LinearDimString", line.Id)),
            ],
        };
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(2)]
    public void AnExtrusionOfALeaningRectangleIsBuiltWhereItIsDrawn(double depth)
    {
        var records = FrontRectangle();
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        var solution = FamilySolver.Solve(model!, new Dictionary<long, double> { [Depth] = depth });
        Assert.True(solution.Refusal is null, $"{solution.Refusal?.Code}: {solution.Refusal?.Detail}");
        var extrusion = Assert.Single(model!.Extrusions);

        Assert.Equal(0, extrusion.Lean);
        var corners = extrusion.Loops[0].Select(corner => (X: solution.Positions![corner.X], Z: solution.Positions[corner.Z])).ToList();
        // Two of the sides keep their slope by the lengths alone, which are solved to within a millionth of a foot.
        foreach (var line in records.Lines)
            Assert.Contains(corners, corner => Math.Abs(corner.X - line.Start[0]) < 1e-5 && Math.Abs(corner.Z - line.Start[2]) < 1e-5);
        Assert.Equal(depth, solution.Positions![extrusion.End], 1e-9);
    }

    [Fact]
    public void ABranchWithNoSweepAlongItIsNotTurned()
    {
        var records = FrontRectangle();

        Assert.Same(records, FamilyTurnedFrame.Apply(records));
    }

    // Drawn upright, then leaned from the vertical towards X.
    private static double[] Leaned(double[] p) => [Cos * p[0] + Sin * p[2], p[1], -Sin * p[0] + Cos * p[2]];

    /// <summary>A locked length from a plane through the path of <see cref="LeaningBlend"/> to a side of a profile.</summary>
    private static FamilyDimensionRecord Held(int id, int axis, int plane, int line, double distance)
    {
        var held = SyntheticFamily.Linear(id, axis, 12, [(plane, 0, -1), (line, 0, -1)], [FamilyRules.LockedSegmentFlag], [-1], [distance]);
        return held with { Axis = Leaned(held.Axis) };
    }

    /// <summary>A blend swept along a line that starts at the origin, 30 degrees from the vertical, which a locked angle to the level
    /// holds and a label gives its length: the profiles are held from the two planes through the line.</summary>
    private static FamilyRecords LeaningBlend()
    {
        var blend = SyntheticFamily.Blend();
        FamilyPlaneRecord[] planes =
            [new(AcrossX, "ProfileRefPlane", 12, [0, 0, 0], Leaned([1, 0, 0])), new(AcrossY, "ProfileRefPlane", 12, [0, 0, 0], [0, 1, 0])];
        var path = new FamilySketchLine(Path, PathSketch, true, [0, 0, 0], Leaned([0, 0, 2]));
        return blend with
        {
            Planes = [.. blend.Planes.Where(plane => plane.ElementId is 1 or 4 or 7)],
            Lines = [.. blend.Lines.Select(line => line with { Start = Leaned(line.Start), End = Leaned(line.End) }), path],
            Dimensions =
            [
                SyntheticFamily.Alignment(30, 0, (1, 0, -1), (Path, 0, 0)), SyntheticFamily.Alignment(31, 2, (7, 0, -1), (Path, 0, 0)),
                LengthOf(24, path, FamilyRules.UnlockedSegmentFlag, Length, 2),
                Held(70, 1, AcrossY, 41, 0.5), Held(71, 0, AcrossX, 42, 1.5), Held(72, 1, AcrossY, 43, 0.5), Held(73, 0, AcrossX, 44, 1.5),
                Held(74, 1, AcrossY, 61, 0.5), Held(75, 0, AcrossX, 62, 1), Held(76, 1, AcrossY, 63, 0.5), Held(77, 0, AcrossX, 64, 1),
            ],
            AngularDimensions = [HeldToTheLevel(90, Path, Math.PI / 2 - Lean)],
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [PathSketch] = new([0, 1, 0], new(4, -1, -1)) },
            Extrusions = [blend.Extrusions[0] with
            {
                PlaneNormal = Leaned([0, 0, 1]), PlaneHost = null,
                Blend = blend.Extrusions[0].Blend! with { Swept = new FamilySweptPath(Path, 0, planes, []) },
            }],
            Referrers =
            [
                .. blend.Referrers.Where(referrer => referrer.RecordId is Extrusion or 40 or 41 or SyntheticFamily.TopSketch or 61),
                Named(30, "Alignment", Path), Named(31, "Alignment", Path), Named(24, "LinearDimString", Path), Named(90, "AngularDim", Path),
            ],
        };
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void ABlendSweptAlongALeaningLineIsTurnedBack(double length)
    {
        var (model, refusal) = FamilyModelBuilder.Build(LeaningBlend());
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        var solution = FamilySolver.Solve(model!, new Dictionary<long, double> { [Length] = length });
        Assert.True(solution.Refusal is null, $"{solution.Refusal?.Code}: {solution.Refusal?.Detail}");
        var extrusion = Assert.Single(model!.Extrusions);

        Assert.NotEqual(0, extrusion.Lean);
        var corners = FamilyExtrusionBuilder.Faces(extrusion, solution.Positions!, _ => 0).SelectMany(face => face.OuterVertices!).ToList();
        foreach (var drawn in new double[][] { [1.5, 0.5, 0], [-1.5, -0.5, 0], [1, 0.5, length], [-1, -0.5, length] })
        {
            var expected = Leaned(drawn);
            Assert.Contains(corners, corner => corner.Zip(expected, (built, at) => Math.Abs(built - at)).Max() < 1e-7);
        }
    }

    // The faces of the extrusion would not be turned back, so nothing it is drawn from may be turned.
    [Fact]
    public void ABranchThatAnExtrusionIsDrawnFromTooIsNotTurned()
    {
        var records = LeaningBlend();
        Assert.NotSame(records, FamilyTurnedFrame.Apply(records));
        var shared = records with
        {
            Extrusions = [.. records.Extrusions, SyntheticFamily.Leaf().Extrusions[0] with { Id = 55, SketchId = PathSketch }],
        };

        Assert.Same(shared, FamilyTurnedFrame.Apply(shared));
    }
}
