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
            TurnedBy(0.6), TurnedBy(0.9, 1.4), TurnedBy(0.3, 0.7, 0.25), TurnedBy(Math.PI / 2), TurnedBy(0), TurnedBy(-0.1), TurnedBy(2));

        Assert.Equal(["", "", "", "inconsistent", "inconsistent", "inconsistent", "inconsistent"], codes);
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
