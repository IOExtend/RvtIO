using RvtIO.Families;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A path cut into segments: an arc of it that turns no more than the largest angle is two straight legs that meet at the
/// corner of the tangents at the ends of the arc.</summary>
public class FamilySegmentedPathTests
{
    // The arc starts at (0.3, -0.2, 0.1) towards +x, 0.6 from its centre, and turns one radian as saved. Its profile is a circle of
    // 0.1 in 48 facets.
    private static (FamilyModel Model, FamilySweep Sweep) Segmented(double largest)
    {
        var model = SyntheticSweep.Oriented(2, new FamilyStep(0, 1), 1);
        var sweep = Assert.Single(model.Sweeps) with { MaxSegment = largest };
        return (model with { Sweeps = [sweep] }, sweep);
    }

    private static double[] Stored(FamilyModel model) => [.. model.Variables.Select(variable => variable.Stored)];

    private static double[] Centre(GeoFace face) =>
        [.. Enumerable.Range(0, 3).Select(axis => face.OuterVertices!.Average(vertex => vertex[axis]))];

    [Fact]
    public void AnArcThatTurnsNoMoreThanTheLargestAngleIsTwoLegsMeetingAtTheCornerOfItsTangents()
    {
        var (model, sweep) = Segmented(1.2);

        var faces = FamilySweepBuilder.Faces(sweep, Stored(model));

        // Two legs as long as the tangent, 0.6 tan(0.5), cut by a mitre: 2 end faces and 48 faces for each leg.
        double area = 48 * 0.5 * 0.1 * 0.1 * Math.Sin(2 * Math.PI / 48);
        Assert.Equal(2 + 2 * 48, faces.Count);
        Assert.Equal(area * 2 * 0.6 * Math.Tan(0.5), SyntheticSweep.Volume(faces), 1e-9);
        // The arc stops where it would, across the path from the centre (0.3, 0.4, 0.1).
        double[] stop = [0.3 + 0.6 * Math.Sin(1), 0.4 - 0.6 * Math.Cos(1), 0.1];
        Assert.Contains(faces, face => face.OuterVertices!.Count == 48
            && Enumerable.Range(0, 3).All(axis => Math.Abs(Centre(face)[axis] - stop[axis]) < 1e-9));
        // The corner is on the line the path leaves along, where the tangent at the stop meets it.
        double corner = 0.3 + 0.6 * Math.Tan(0.5);
        Assert.Contains(faces, face => face.OuterVertices!.Any(vertex => Math.Abs(vertex[0] - (corner + 0.1 * Math.Tan(0.5))) < 1e-9));
    }

    [Fact]
    public void AnArcOfAPathThatIsNotCutIsOneArc()
    {
        var model = SyntheticSweep.Oriented(2, new FamilyStep(0, 1), 1);

        var faces = FamilySweepBuilder.Faces(Assert.Single(model.Sweeps), Stored(model));

        double area = 48 * 0.5 * 0.1 * 0.1 * Math.Sin(2 * Math.PI / 48);
        Assert.NotEqual(area * 2 * 0.6 * Math.Tan(0.5), SyntheticSweep.Volume(faces), 1e-3);
    }

    // The two legs are cut from the ends of the arc: a profile that stands elsewhere between them than at the middle, which a duct
    // elbow draws it at, is not carried to an end, as it is on a path that is not cut, where the solid is the same wherever it stands.
    [Theory]
    [InlineData(0.2, false)]
    [InlineData(0.9, false)]
    [InlineData(0.5, true)]
    public void AProfileBetweenTheEndsOfAnArcThatIsCutIsCarriedToAnEndOnlyFromTheMiddle(double fraction, bool built)
    {
        var held = SyntheticSweep.Turned(0.7);
        held = held with { Sweeps = [held.Sweeps![0] with { MaxSegment = 1.2 }] };
        var arc = held.Lines.Single(line => line.Id == 65).Arc!;
        double near = held.ArcEndAngles![0].End == 0 ? arc.StartAngle : arc.EndAngle, far = held.ArcEndAngles[0].End == 0 ? arc.EndAngle : arc.StartAngle;
        var slid = SyntheticSweep.Slid(held, near + fraction * (far - near));

        Assert.NotNull(FamilyModelBuilder.Build(held).Model);
        var (model, refusal) = FamilyModelBuilder.Build(slid);
        Assert.True(built == (model != null), refusal?.Code + " " + refusal?.Detail);
    }

    [Theory]
    [InlineData(1.0, true)]
    [InlineData(1.2, true)]
    [InlineData(1.3, false)]
    public void AnArcThatTurnsMoreThanTheLargestAngleIsRefused(double angle, bool holds)
    {
        var (model, sweep) = Segmented(1.2);
        var positions = Stored(model);
        positions[Assert.IsType<FamilyTurn>(sweep.Turn).Angle] = angle;

        Assert.Equal(holds, FamilySweepBuilder.Holds(sweep, positions, Stored(model)));
    }
}
