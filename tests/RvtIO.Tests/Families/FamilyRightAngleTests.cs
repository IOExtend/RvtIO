using RvtIO.Families;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>Made-up families for the leg a label turns, round a right angle (<see cref="FamilyTurnedBendTests"/>): labels a hair
/// either side of it, in every plane, mirrored and with the path run from its end; a family saved at a right angle, whose leg has no
/// run along one axis to take the way of; a leg between two arcs, whose slope has no tangent at a right angle.</summary>
public class FamilyRightAngleTests
{
    private const long AngleLabel = 132, LengthLabel = 133, Bend2 = 134, Bend = SyntheticSweep.Bend;
    private const double Rho = 0.1;

    private static double Section => 720 * 0.5 * Rho * Rho * Math.Sin(2 * Math.PI / 720);

    private static double Expected(double angle, double length, double radius)
    {
        int divisions = FamilySweepBuilder.Divisions(angle);
        return Section * (1 + length + divisions * Math.Sin(angle / divisions) * radius);
    }

    private static FamilyRecords Backwards(FamilyRecords records)
    {
        var sweep = records.Sweeps![0];
        return records with { Sweeps = [sweep with { Path = [.. sweep.Path.Reverse().Select(curve => curve with { Reversed = !curve.Reversed })] }] };
    }

    private static Dictionary<long, double> Values(double angle, double length, double radius) => new()
    {
        [SyntheticSweep.Width] = 2, [SyntheticSweep.Height] = 2, [SyntheticSweep.Depth] = 0.2, [Bend] = radius, [AngleLabel] = angle, [LengthLabel] = length,
    };

    [Theory]
    [InlineData(89.9999)]
    [InlineData(89.9999999)]
    [InlineData(90)]
    public void TheLegTurnsInEveryPlaneMirroredAndRunFromItsEndAtALabelNearARightAngle(double degrees)
    {
        double angle = degrees * Math.PI / 180;
        foreach (int shift in new[] { 0, 1, 2 })
            foreach (int side in new[] { 1, -1 })
                foreach (bool back in new[] { false, true })
                {
                    var records = SyntheticSweep.Permuted(FamilyTurnedBendTests.Records(0.6, side, 0.35), shift);
                    var faces = SyntheticSweep.Faces(back ? Backwards(records) : records, 720, (SyntheticSweep.Width, 2), (SyntheticSweep.Height, 2),
                        (SyntheticSweep.Depth, 0.2), (Bend, 0.35), (AngleLabel, angle), (LengthLabel, 1.3));
                    Assert.Equal(Expected(angle, 1.3, 0.35), SyntheticSweep.Volume(faces), 1e-9);
                }
    }

    // The leg of a family saved at a right angle runs along one axis only: its run along the other is nothing to take the way of.
    // Where a type turns it, it is not drawn with the leg kept along that axis.
    [Theory]
    [InlineData(0.6)]
    [InlineData(Math.PI / 4)]
    [InlineData(1.5)]
    public void ATypeOfAFamilySavedAtARightAngleIsNotDrawnWithTheLegAlongOneAxis(double angle)
    {
        foreach (int side in new[] { 1, -1 })
        {
            var (model, _) = FamilyModelBuilder.Build(FamilyTurnedBendTests.Records(Math.PI / 2, side, 0.35));
            if (model == null) continue;
            var solution = FamilySolver.Solve(model, Values(angle, 1.3, 0.35));
            if (solution.Refusal != null) continue;
            Assert.Equal(Expected(angle, 1.3, 0.35), SyntheticSweep.Volume(FamilySweepBuilder.Faces(Assert.Single(model.Sweeps), solution.Positions!, 720)), 1e-9);
        }
    }

    // A leg between two arcs has the tangent of the label for its slope: close to a right angle it is long and still right, and
    // within the band a right angle has, the type is refused.
    [Theory]
    [InlineData(0.6, 0)]
    [InlineData(1.3, 1)]
    public void ALegBetweenTwoArcsNearARightAngleIsDrawnOrRefused(double saved, int shift)
    {
        var model = FamilyModelBuilder.Build(SyntheticSweep.Permuted(FamilyTurnedBendTests.SBend(saved), shift)).Model!;
        Dictionary<long, double> Of(double angle) => new()
        {
            [SyntheticSweep.Width] = 2, [SyntheticSweep.Height] = 2, [SyntheticSweep.Depth] = 0.2, [Bend] = 0.4, [Bend2] = 0.3, [AngleLabel] = angle,
        };
        foreach (double angle in new[] { 1.2, Math.PI / 2 - 1e-3, Math.PI / 2 - 1e-6, Math.PI / 2 - 1e-8 })
            Assert.Null(FamilySolver.Solve(model, Of(angle)).Refusal);
        foreach (double angle in new[] { Math.PI / 2 - 1e-10, Math.PI / 2, Math.PI / 2 + 1e-10 })
            Assert.Equal("inconsistent", FamilySolver.Solve(model, Of(angle)).Refusal?.Code);
    }

    // A leg with no length of its own and no other relation of its end places nothing: the type is refused, not kept as saved.
    [Fact]
    public void ALegWhoseEndNothingHoldsIsRefused()
    {
        var records = FamilyTurnedBendTests.Records(0.6, 1, 0.35);
        var (model, _) = FamilyModelBuilder.Build(records with { Dimensions = [.. records.Dimensions.Where(d => d.Id != 55)] });
        Assert.NotNull(model);

        Assert.Equal("underdetermined", FamilySolver.Solve(model!, Values(0.9, 1.3, 0.35)).Refusal?.Code);
    }

    // The sketch of the reference line lies in the plane across Y: carried with the rest.
    internal static FamilyRecords Pressed(int shift)
    {
        var records = SyntheticSweep.Permuted(FamilyPressBendTests.Records(), shift);
        double[] normal = [.. Enumerable.Range(0, 3).Select(i => new double[] { 0, 1, 0 }[(i + shift) % 3])];
        return records with { SketchPlanes = records.SketchPlanes.ToDictionary(pair => pair.Key, pair => pair.Key == 161 ? pair.Value with { Normal = normal } : pair.Value) };
    }

    // The leg a reference line holds in line (FamilyPressBendTests), in every plane and run from its end: the end of the arc is on
    // the line where the arc is tangent, up to a right angle.
    [Theory]
    [InlineData(0.6)]
    [InlineData(89.9999)]
    [InlineData(90)]
    public void TheLegAlignedToALineTurnsInEveryPlaneAndRunFromItsEnd(double degrees)
    {
        double angle = degrees > 10 ? degrees * Math.PI / 180 : degrees, radius = FamilyPressBendTests.RadiusOf(angle);
        foreach (int shift in new[] { 0, 1, 2 })
            foreach (bool back in new[] { false, true })
            {
                var records = Pressed(shift);
                var faces = SyntheticSweep.Faces(back ? Backwards(records) : records, 720, (SyntheticSweep.Width, 2), (SyntheticSweep.Height, 2),
                    (SyntheticSweep.Depth, 0.2), (Bend, radius), (AngleLabel, angle), (LengthLabel, 1.3));
                Assert.Equal(Expected(angle, 1.3, radius), SyntheticSweep.Volume(faces), 1e-9);
            }
    }
}
