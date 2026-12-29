using RvtIO.Families;
using RvtIO.Meshes;
using Xunit;

namespace RvtIO.Tests.Families;

// An instance that stands along the leg of a bend (FamilyLegTurn), computed by the page as by C#: the loaded cylinder turns about
// the second axis by the change of the label from the stored quarter turn, as it does on the cap of a revolution. The
// comparisons are skipped without Node on the PATH.
public partial class FamilyTypeProgramTests
{
    private const long LegAngle = 410, LegLengthLabel = 411, LegRun = 412, LegOff = 413;

    private static (long, double)[] Legged(double? angle, double length = 2) =>
        [.. Type(1, 2), .. angle is double given ? new[] { (LegAngle, given) } : [], (LegLengthLabel, length)];

    private static (FamilyPreparation Prepared, FamilyRecords Host) OnLeg(long? run = null, long? off = null)
    {
        var (prepared, host) = StandIn(Revolved(), Identity, SavedRevolved,
            new Dictionary<long, double> { [SyntheticSweep.Width] = 1, [SyntheticSweep.Height] = 2 });
        var leg = new FamilyLegTurn(LegAngle, Math.PI / 2, 0, 2, 1, LegLengthLabel, 0.5, 0, 0, 1, []) { RunParameterId = run, OffLegParameterId = off };
        var model = prepared.Model!;
        return (prepared with { Model = model with { Placements = [model.Placements.Single() with { Leg = leg }] } }, host);
    }

    [SkippableFact]
    public void AnInstanceOnALegTurnsWithItsAngleAsInCSharp()
    {
        var (prepared, host) = OnLeg();

        var codes = AssertSameNested(prepared, host, Legged(Math.PI / 2), Legged(1), Legged(2.5), Legged(0.2, 3));

        Assert.Equal(["", "", "", ""], codes);
    }

    [SkippableFact]
    public void ATypeThatLeavesNoLegOrNoRoomForTheInstanceOrAPlaneOffTheLegIsRefusedAsInCSharp()
    {
        var (prepared, host) = OnLeg();
        Assert.Equal(["underdetermined", "inconsistent", "inconsistent", "inconsistent", "inconsistent"],
            AssertSameNested(prepared, host, Legged(null), Legged(0), Legged(Math.PI), Legged(1, 0.5), Legged(1, 0.2)));

        // Where the loaded family calculates the length along the leg and the plane on it, a type gives them.
        var (calculated, calculatedHost) = OnLeg(LegRun, LegOff);
        Assert.Equal(["", "inconsistent", "inconsistent", "underdetermined"], AssertSameNested(calculated, calculatedHost,
            [.. Legged(1), (LegRun, 0.4), (LegOff, 0)], [.. Legged(1), (LegRun, 0), (LegOff, 0)], [.. Legged(1), (LegRun, 0.4), (LegOff, 0.001)],
            [.. Legged(1), (LegRun, 0.4)]));
    }
}
