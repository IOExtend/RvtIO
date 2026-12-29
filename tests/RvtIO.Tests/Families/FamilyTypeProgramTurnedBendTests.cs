using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

// A leg that a label turns (FamilyTurnedBendTests), computed by the page as by C#: the sine and the cosine of the label scale the
// end of the arc, and the cosine and the sine its length. The comparisons are skipped without Node on the PATH.
public partial class FamilyTypeProgramTests
{
    private const long TurnLabel = 132, TurnLength = 133, TurnRadius = SyntheticSweep.Bend;

    private static (long, double)[] TurnedBy(double angle, double length = 1, double radius = 0.4) =>
        [(SyntheticSweep.Width, 2), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2), (TurnRadius, radius), (TurnLabel, angle), (TurnLength, length)];

    [SkippableFact]
    public void ALegThatALabelTurnsIsComputedAsInCSharp()
    {
        var codes = AssertSame(Prepared(Model(FamilyTurnedBendTests.Records())),
            TurnedBy(0.6), TurnedBy(0.9, 1.4), TurnedBy(0.3, 0.7, 0.25), TurnedBy(89.999 * Math.PI / 180), TurnedBy(Math.PI / 2),
            TurnedBy(Math.PI / 2 + 1e-6), TurnedBy(0), TurnedBy(-0.1), TurnedBy(2));

        Assert.Equal(["", "", "", "", "", "inconsistent", "inconsistent", "inconsistent", "inconsistent"], codes);
    }

    // The same leg that a reference line holds in line (FamilyPressBendTests): the end of the arc is on the line in the types that
    // are tangent, up to a right angle, and a type whose radius leaves the line is refused by the page as by C#.
    [SkippableFact]
    public void ALegAlignedToALineThatALabelTurnsIsComputedAsInCSharp()
    {
        var codes = AssertSame(Prepared(Model(FamilyPressBendTests.Records())),
            TurnedBy(0.6, 1, FamilyPressBendTests.RadiusOf(0.6)), TurnedBy(0.9, 1.4, FamilyPressBendTests.RadiusOf(0.9)),
            TurnedBy(Math.PI / 2, 1, FamilyPressBendTests.RadiusOf(Math.PI / 2)), TurnedBy(0.6, 1, FamilyPressBendTests.RadiusOf(0.6) * 1.1),
            TurnedBy(2, 1, FamilyPressBendTests.RadiusOf(2)));

        Assert.Equal(["", "", "", "inconsistent", "inconsistent"], codes);
    }

    // At a right angle the end of the leg is placed in both coordinates and no axis holds it: the page puts it as C# does, in every
    // plane and for the path mirrored.
    [SkippableTheory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(0, -1)]
    [InlineData(2, -1)]
    public void ALegAtARightAngleIsComputedAsInCSharp(int shift, int side)
    {
        var codes = AssertSame(Prepared(Model(SyntheticSweep.Permuted(FamilyTurnedBendTests.Records(0.6, side), shift))),
            TurnedBy(Math.PI / 4), TurnedBy(Math.PI / 2, 1.3, 0.35), TurnedBy(Math.PI / 2 + 1e-6));

        Assert.Equal(["", "", "inconsistent"], codes);
    }

    [SkippableFact]
    public void ALegBetweenTwoArcsThatALabelTurnsIsComputedAsInCSharp()
    {
        var codes = AssertSame(Prepared(Model(FamilyTurnedBendTests.SBend())),
            [(SyntheticSweep.Width, 2), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2), (TurnRadius, 0.4), (134, 0.3), (TurnLabel, 0.6)],
            [(SyntheticSweep.Width, 2), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2), (TurnRadius, 0.4), (134, 0.3), (TurnLabel, 0.7)]);

        Assert.Equal(["", ""], codes);
    }
}
