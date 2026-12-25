using RvtIO.Families;
using RvtIO.Meshes;
using Xunit;

namespace RvtIO.Tests.Families;

// An instance turned by a labelled angle (FamilyAngleTurn), computed by the page as by C#: the loaded cylinder stands at
// (1.5, 0.25, 2) and turns about the first axis by the change of the label from the angle stored. The comparisons are skipped
// without Node on the PATH.
public partial class FamilyTypeProgramTests
{
    private const long SpinLabel = 410;

    private static (long, double)[] Spinning(double? label) =>
        [.. Type(1, 2), .. label is double given ? new[] { (SpinLabel, given) } : []];

    private static (FamilyPreparation Prepared, FamilyRecords Host) Spun()
    {
        var (prepared, host) = StandIn(Revolved(), Identity, SavedRevolved,
            new Dictionary<long, double> { [SyntheticSweep.Width] = 1, [SyntheticSweep.Height] = 2 });
        var model = prepared.Model!;
        var spin = new FamilyAngleTurn(SpinLabel, Math.PI / 4, 1, 2, 1);
        return (prepared with { Model = model with { Placements = [model.Placements.Single() with { Spin = spin }] } }, host);
    }

    [SkippableFact]
    public void AnInstanceTurnedByALabelledAngleIsComputedAsInCSharp()
    {
        var (prepared, host) = Spun();

        var codes = AssertSameNested(prepared, host, Spinning(Math.PI / 4), Spinning(0.5), Spinning(1.2), Spinning(Math.PI / 4 + 1));

        Assert.Equal(["", "", "", ""], codes);
    }

    [SkippableFact]
    public void ALabelThatIsMissingOrTurnsMoreThanAQuarterIsRefusedAsInCSharp()
    {
        var (prepared, host) = Spun();

        var codes = AssertSameNested(prepared, host, Spinning(null), Spinning(Math.PI / 4 + 1.6), Spinning(0), Spinning(Math.PI));

        Assert.Equal(["underdetermined", "unsupported-construct", "unsupported-construct", "unsupported-construct"], codes);
    }

    // The form that stands for the face the family is placed on is not drawn, whether the instance is turned or not: the page
    // leaves it out of the faces it places, as C# does.
    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFormThatStandsForTheFaceIsNotDrawnInATurnedInstanceAsInCSharp(bool spun)
    {
        var loaded = LoadedWith(Revolved(), Notch, BoxBeside, voided: false);
        var (prepared, host) = StandIn(loaded, Identity, SavedRevolved, Own(true));
        var state = prepared.Nested![Standing];
        var shape = new NestedShape
        {
            Link = state.Shape.Link, Model = state.Shape.Model, Formulas = state.Shape.Formulas, TypeValues = state.Shape.TypeValues, StandIn = Beside,
        };
        var model = prepared.Model!;
        var placement = spun ? model.Placements.Single() with { Spin = new FamilyAngleTurn(SpinLabel, Math.PI / 4, 1, 2, 1) } : model.Placements.Single();
        prepared = prepared with
        {
            Model = model with { Placements = [placement] },
            Nested = new Dictionary<int, NestedPlacementState> { [Standing] = state with { Shape = shape } },
        };

        var codes = AssertSameNested(prepared, host, spun ? Spinning(Math.PI / 4) : Type(1, 2), spun ? Spinning(0.5) : Type(1.4, 2));

        Assert.Equal(["", ""], codes);
        // The box beside the cylinder (2 to 3 along the first axis from the instance) is not part of what is drawn.
        var bounds = Bounds(ElementMeshes.ComputeShape(prepared, host, (spun ? Spinning(Math.PI / 4) : Type(1, 2)).ToDictionary(item => item.Item1, item => item.Item2),
            MaterialOf, ElementMeshes.SmoothFacets));
        Assert.True(bounds[1] < 1.5 + 2, $"the box beside is drawn: {bounds[1]}");
    }
}
