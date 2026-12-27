using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

// Labels of a leg that a label turns, round a right angle and the family saved at one: the page and C# give the same shapes and
// the same refusals (FamilyTurnedBendTests).
public partial class FamilyTypeProgramTests
{
    private static readonly double[] AroundARightAngle =
        [0.6, Math.PI / 4, 1.5, Math.PI / 2 - 1e-7, Math.PI / 2 - 1e-9, Math.PI / 2 - 1e-10, Math.PI / 2, Math.PI / 2 + 5e-10, Math.PI / 2 + 2e-9,
            Math.PI / 2 + 1e-7, Math.PI, 0, 1e-9];

    [SkippableTheory]
    [InlineData(0.6, 0, 1)]
    [InlineData(0.6, 1, -1)]
    [InlineData(0.6, 2, 1)]
    [InlineData(Math.PI / 2, 0, 1)]
    [InlineData(Math.PI / 2 - 1e-7, 1, 1)]
    public void ALegSavedAtOrNearARightAngleIsComputedAsInCSharp(double saved, int shift, int side)
    {
        var records = SyntheticSweep.Permuted(FamilyTurnedBendTests.Records(saved, side, 0.35), shift);
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(model != null, $"not built: {refusal?.Detail}");

        AssertSame(Prepared(model!), [.. AroundARightAngle.Select(angle => TurnedBy(angle, 1.3, 0.35))]);
    }

    [SkippableTheory]
    [InlineData(0.6, 0)]
    [InlineData(1.3, 1)]
    [InlineData(0.6, 2)]
    public void ALegBetweenTwoArcsRoundARightAngleIsComputedAsInCSharp(double saved, int shift)
    {
        var model = Prepared(Model(SyntheticSweep.Permuted(FamilyTurnedBendTests.SBend(saved), shift)));

        AssertSame(model, [.. AroundARightAngle.Select(angle =>
            new (long, double)[] { (SyntheticSweep.Width, 2), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2), (TurnRadius, 0.4), (134, 0.3), (TurnLabel, angle) })]);
    }

    // The leg a reference line holds in line, in every plane: the radius of a type is the one that makes the arc tangent, or the
    // type is refused by the page as by C#.
    [SkippableTheory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ALegAlignedToALineRoundARightAngleIsComputedAsInCSharp(int shift)
    {
        var model = Prepared(Model(FamilyRightAngleTests.Pressed(shift)));

        AssertSame(model, [.. new[] { 0.6, Math.PI / 4, 1.5, Math.PI / 2 - 1e-7, Math.PI / 2 - 1e-10, Math.PI / 2, Math.PI / 2 + 5e-10, Math.PI / 2 + 1e-7, 2 }
            .Select(angle => TurnedBy(angle, 1.3, FamilyPressBendTests.RadiusOf(angle)))]);
    }
}
