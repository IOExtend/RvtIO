using RvtIO.Families;
using Xunit;
using static RvtIO.Tests.Families.SyntheticSweep;

namespace RvtIO.Tests.Families;

/// <summary>A sweep whose profile is a whole ellipse of two halves, along the path of <see cref="Pi"/>. The shape is checked against
/// a closed form that does not read the sweep: the ellipse is cut at equal steps of its angle (12 facets), so its area is
/// 6 a b sin(30 degrees), times the length of the path of its centre.</summary>
public class FamilySweepEllipseTests
{
    private const double Centre = -1;

    /// <summary>The circle of <see cref="Round(int?)"/> as an ellipse about the same centre with its first semi-axis along the plane
    /// of the path (the parameter <see cref="Depth"/> labels it) and its second one across it (<see cref="Offset"/>).</summary>
    private static FamilyRecords Ellipsed(double across = 0.15, double along = 0.1, bool turned = false, bool second = true)
    {
        var records = Round();
        FamilyEllipse Of(double start, double end) => new([Centre, 0, 0], turned ? [0, 1, 0] : [1, 0, 0], turned ? [-1, 0, 0] : [0, 1, 0],
            turned ? along : across, turned ? across : along, start, end);
        double[] East = [Centre + (turned ? 0 : across), turned ? along : 0, 0], West = [Centre - (turned ? 0 : across), turned ? -along : 0, 0];
        return records with
        {
            Lines = [.. records.Lines.Where(line => line.Id is > 0 and < 70),
                new(77, 70, false, East, East, Ellipse: Of(0, 2 * Math.PI)),
                new(-1, 70, false, East, West, Ellipse: Of(0, Math.PI), CircleId: 77),
                new(-2, 70, false, West, East, Ellipse: Of(Math.PI, 2 * Math.PI), CircleId: 77)],
            Constraints = [.. records.Constraints, new(70, "VarSketchAngleConstrObj")],
            EllipseAngles = [new FamilyEllipseAngle(70, 77, 2, 0)],
            RadialDimensions = [],
            Referrers = [.. records.Referrers.Where(referrer => referrer.RecordId != 91)],
            Dimensions =
            [
                .. records.Dimensions,
                // The first semi-axis of the curve lies along its own X, which is the Y of the plane when it is turned.
                SyntheticFamily.Linear(36, turned ? 1 : 0, 8, [(77, 6, -1), (77, 5, -1)], [0], [Depth], [turned ? along : across]),
                .. second ? [SyntheticFamily.Linear(38, turned ? 0 : 1, 8, [(77, 7, -1), (77, 1, -1)], [0], [Offset], [turned ? across : along])]
                    : Array.Empty<FamilyDimensionRecord>(),
            ],
        };
    }

    private static double Expected(double across, double along, double legs = 2 * 4 + 3) => 6 * across * along * Math.Sin(Math.PI / 6) * legs;

    [Theory]
    [InlineData(0.15, 0.1)]
    [InlineData(0.1, 0.15)]
    [InlineData(0.2, 0.05)]
    public void AnEllipseSweptAlongThePathFollowsItsSemiAxes(double across, double along)
    {
        var faces = Faces(Ellipsed(), (Width, 3), (Height, 4), (Depth, across), (Offset, along));

        Assert.Equal(Expected(across, along), Volume(faces), 1e-9);
        // The start cap lies in the plane across the first leg: its width along x is twice the first semi-axis.
        var cap = faces.First(face => face.OuterVertices!.All(corner => Math.Abs(corner[2]) < 1e-9));
        Assert.Equal(2 * across, cap.OuterVertices!.Max(corner => corner[0]) - cap.OuterVertices.Min(corner => corner[0]), 1e-9);
        Assert.Equal(2 * along, cap.OuterVertices.Max(corner => corner[1]) - cap.OuterVertices.Min(corner => corner[1]), 1e-9);
    }

    // An ellipse whose own X lies along the Y of the plane is the same shape, its semi-axes labelled by the parameters of their own.
    [Fact]
    public void AnEllipseTurnedAQuarterInItsPlaneIsTheSameShape()
    {
        var records = Ellipsed(0.15, 0.1, true);
        // Depth labels the semi-axis along the X of the curve (0.1, along y of the plane), Offset the other (0.15, along x).
        var faces = Faces(records, (Width, 3), (Height, 4), (Depth, 0.1), (Offset, 0.15));
        Assert.Equal(Expected(0.15, 0.1), Volume(faces), 1e-9);
        var cap = faces.First(face => face.OuterVertices!.All(corner => Math.Abs(corner[2]) < 1e-9));
        Assert.Equal(0.3, cap.OuterVertices!.Max(corner => corner[0]) - cap.OuterVertices.Min(corner => corner[0]), 1e-9);
    }

    // A semi-axis that nothing holds is not known to stay when the other changes: the ellipse is kept as saved, and a type that
    // gives it another size is refused, in the page as in C#.
    [SkippableFact]
    public void AnEllipseWithASemiAxisNothingHoldsIsKeptAsSaved()
    {
        (long, double)[] Type(double across) => [(Width, 2), (Height, 2), (Depth, across), (Offset, 0.1)];
        var loose = Built(Ellipsed(second: false));

        Assert.Null(FamilySolver.Solve(loose, Type(0.15).ToDictionary(item => item.Item1, item => item.Item2)).Refusal);
        Assert.Equal("inconsistent", FamilySolver.Solve(loose, Type(0.3).ToDictionary(item => item.Item1, item => item.Item2)).Refusal?.Code);
        // The size of the ellipse is among what the sweep asks of the relations.
        var arc = loose.Sweeps[0].Arcs![0][0]!.Value;
        var free = loose with { Variables = [.. loose.Variables.Select((variable, i) => i == arc.RadiusV ? variable with { Anchored = false } : variable)] };
        Assert.Equal("underdetermined", FamilySolver.Solve(free, Type(0.15).ToDictionary(item => item.Item1, item => item.Item2)).Refusal?.Code);

        Assert.Equal(["", "inconsistent"], FamilyTypeProgramTests.AssertSame(FamilyTypeProgramTests.Prepared(loose), Type(0.15), Type(0.3)));
        Assert.Equal(["underdetermined"], FamilyTypeProgramTests.AssertSame(FamilyTypeProgramTests.Prepared(free), Type(0.15)));
        Assert.Equal(["", ""], FamilyTypeProgramTests.AssertSame(FamilyTypeProgramTests.Prepared(Built(Ellipsed())), Type(0.15), Type(0.3)));
    }
}
