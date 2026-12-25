using RvtIO.Families;
using RvtIO.Meshes;
using Xunit;

namespace RvtIO.Tests.Families;

// An instance that turns with the angle of a revolution (FamilyStandTurn), computed by the page as by C#: the loaded cylinder
// stands at (1.5, 0.25, 2) and turns about the second axis by the change of the angle a parameter gives from the stored quarter
// turn. The comparisons are skipped without Node on the PATH.
public partial class FamilyTypeProgramTests
{
    private const long TurnAngle = 400;

    private static (long, double)[] Turning(double? angle) =>
        [.. Type(1, 2), .. angle is double given ? new[] { (TurnAngle, given) } : []];

    private static (FamilyPreparation Prepared, FamilyRecords Host) Turned(long? start = null, long? end = TurnAngle, bool atEnd = true,
        IReadOnlyList<int>? fixedBy = null)
    {
        var (prepared, host) = StandIn(Revolved(), Identity, SavedRevolved,
            new Dictionary<long, double> { [SyntheticSweep.Width] = 1, [SyntheticSweep.Height] = 2 });
        var turn = new FamilyStandTurn(50, start, 0, end, Math.PI / 2, atEnd, 0, 2, 1) { Fixed = fixedBy ?? [] };
        var model = prepared.Model!;
        return (prepared with { Model = model with { Placements = [model.Placements.Single() with { Turn = turn }] } }, host);
    }

    [SkippableFact]
    public void AnInstanceThatTurnsWithTheAngleOfARevolutionIsComputedAsInCSharp()
    {
        var (prepared, host) = Turned();

        var codes = AssertSameNested(prepared, host, Turning(Math.PI / 2), Turning(Math.PI), Turning(1), Turning(0.2));

        Assert.Equal(["", "", "", ""], codes);
        var bounds = Bounds(ElementMeshes.ComputeShape(prepared, host, Turning(Math.PI).ToDictionary(item => item.Item1, item => item.Item2),
            MaterialOf, ElementMeshes.SmoothFacets));
        // The axis of the cylinder, which stood along the third axis, lies along the first after a quarter turn more.
        Assert.Equal(1.5 - 2, bounds[0], 9);
        Assert.Equal(1.5, bounds[1], 9);
        Assert.Equal(2 - 1, bounds[4], 9);
        Assert.Equal(2 + 1, bounds[5], 9);
    }

    [SkippableFact]
    public void AStartAngleThatTurnsNothingTheInstanceStandsOnIsNotTheTurnAsInCSharp()
    {
        var (prepared, host) = Turned(start: TurnAngle + 1, end: null, atEnd: false);

        // The stored start angle is 0: the parameter of the start gives it, and the end is held at the stored one.
        var codes = AssertSameNested(prepared, host, [.. Type(1, 2), (TurnAngle + 1, 0)], [.. Type(1, 2), (TurnAngle + 1, -0.5)],
            [.. Type(1, 2), (TurnAngle + 1, 1.2)]);

        Assert.Equal(["", "", ""], codes);
    }

    [SkippableFact]
    public void ATypeThatGivesNoAngleOrNoTurnOrAWholeTurnOrMovesTheRevolutionIsRefusedAsInCSharp()
    {
        var (prepared, host) = Turned();
        var codes = AssertSameNested(prepared, host, Turning(null), Turning(0), Turning(3 * Math.PI), Turning(2 * Math.PI), Turning(-2 * Math.PI),
            Turning(-Math.PI / 4));

        Assert.Equal(["underdetermined", "unsupported-construct", "unsupported-construct", "unsupported-construct", "unsupported-construct", "unsupported-construct"], codes);

        // A type that moves where the revolution stands (its origin here is the radius) cannot carry the instance as saved.
        var (carried, carriedHost) = Turned(fixedBy: [0]);
        var model = carried.Model!;
        carried = carried with
        {
            Model = model with
            {
                Variables = [new(1, false), .. model.Variables.Skip(1)], Equations = [new([new(0, 1)], HostRadius, 1, 0, 999)],
            },
        };
        Assert.Equal(["", "unsupported-construct"], AssertSameNested(carried, carriedHost, Turning(1), [.. Turning(1).Select(item => item.Item1 == HostRadius ? (item.Item1, 1.4) : item)]));
    }
}
