using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

// An instance of a loaded family whose forms hold a combination, computed by the page as by C#: the loaded family is built from
// forms of every kind (a revolution or a sweep, cut by a void or joined to a solid) with a form beside the combination, and its
// instance stands in the host as the symbol of the host places it. The comparisons are skipped without Node on the PATH.
public partial class FamilyTypeProgramTests
{
    private const int Standing = 80, NestedSymbol = 61, Solid = 50, Cutter = 51, Beside = 52, Union = 60;
    private const long HostRadius = 300, HostHeight = 301, HostShown = 302, HostFinish = 303, OfTheInstanceRadius = 555, OfTheInstanceHeight = 556,
        OfTheInstanceShown = 557, OfTheInstanceFinish = 558, LoadedShown = 201, LoadedFinish = 202;

    private static readonly double[][] Identity = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];

    /// <summary>A form of the loaded family with a box through it and a box beside it. The box through it is a void
    /// (<paramref name="voided"/>) or a solid of the same combination, and the combination holds the form and that box only.</summary>
    private static FamilyModel LoadedWith(FamilyModel form, double[] through, double[] beside, bool voided)
    {
        int first = form.Variables.Count;
        double[] numbers = [.. through, .. beside];
        return form with
        {
            Variables = [.. form.Variables, .. numbers.Select(number => new FamilyVariable(number, true))],
            Extrusions = [Box(Cutter, first, first + 1, first + 2, first + 3, first + 4, first + 5),
                Box(Beside, first + 6, first + 7, first + 8, first + 9, first + 10, first + 11)],
            Combinations = [new(Union, [form.Revolutions.Select(turned => turned.ElementId).Concat(form.Sweeps.Select(swept => swept.ElementId)).Single(), Cutter])
                { Voids = voided ? [Cutter] : [] }],
        };
    }

    private static FamilyModel Revolved(bool shows = false, bool finished = false)
    {
        var cylinder = Model(SyntheticRevolution.Cylinder());
        return cylinder with
        {
            Revolutions = [.. cylinder.Revolutions.Select(turned => turned with
            {
                VisibilityParameterId = shows ? LoadedShown : null, MaterialParameterId = finished ? LoadedFinish : null,
            })],
        };
    }

    private static FamilyModel Swept(bool shows = false, bool finished = false)
    {
        var pi = Model(SyntheticSweep.Pi());
        return pi with
        {
            Sweeps = [.. pi.Sweeps.Select(swept => swept with
            {
                VisibilityParameterId = shows ? LoadedShown : null, MaterialParameterId = finished ? LoadedFinish : null,
            })],
        };
    }

    // The host with one instance of the loaded family. The host's types give the loaded family its numbers through the associations
    // of the instance; what the file stores for the saved type is the built faces of the loaded family, each in material 7.
    private static (FamilyPreparation Prepared, FamilyRecords Host) StandIn(FamilyModel loaded, double[][] basis,
        (long, double)[] stored, IReadOnlyDictionary<long, double> own, double? stretch = null)
    {
        var rows = own.ToDictionary(pair => pair.Key, pair => new FamilyFormulas.Row(pair.Key, StorageType.Double, null, false, new(pair.Value)));
        var host = SyntheticFamily.Leaf() with
        {
            Associations =
            [
                new(Standing, OfTheInstanceRadius, HostRadius), new(Standing, OfTheInstanceShown, HostShown),
                new(Standing, OfTheInstanceFinish, HostFinish),
                // A height the host gives is no stretch: the host's planes stretch only a height nothing gives.
                .. stretch == null ? [new FamilyAssociation(Standing, OfTheInstanceHeight, HostHeight)] : Array.Empty<FamilyAssociation>(),
            ],
            Symbols = [new FamilySymbolRecord(NestedSymbol, 999, [], new Dictionary<int, FamilyLocalPlane>())],
        };
        var shape = new NestedShape
        {
            Link = new(999, 1, 5, new Dictionary<long, long>
            {
                [OfTheInstanceRadius] = SyntheticSweep.Width, [OfTheInstanceHeight] = SyntheticSweep.Height,
                [OfTheInstanceShown] = LoadedShown, [OfTheInstanceFinish] = LoadedFinish,
            }),
            Model = loaded, Formulas = new FamilyFormulas(null!, null!, rows, []), TypeValues = own,
        };
        var placement = new FamilyPlacement(Standing, NestedSymbol, NestedSymbol, [0, 1, 2], basis, null)
        {
            Flex = stretch == null ? null : new(SyntheticSweep.Height, 3),
        };
        // The stretch is the fourth number of the host, which its relations set to the length asked.
        double[] positions = stretch is double length ? [1.5, 0.25, 2, length] : [1.5, 0.25, 2];
        var model = new FamilyModel([.. positions.Select(position => new FamilyVariable(position, true))],
            stretch is double asked ? [new([new(3, 1)], null, 1, asked, Standing, false)] : [], []) { Placements = [placement] };
        var (solution, refusal) = FamilyNested.Solve(shape, placement, host, stored.ToDictionary(pair => pair.Item1, pair => pair.Item2),
            positions);
        Assert.True(solution != null, refusal?.ToString());
        var voids = solution.Shown.Combinations.SelectMany(combination => combination.Voids).ToHashSet();
        var held = FamilyNested.Faces(solution, placement).Where(face => !voids.Contains(face.ElementId))
            .DistinctBy(face => (face.ElementId, face.Key)).ToDictionary(face => (face.ElementId, face.Key), face => new GeoFace([0, 0, 0], [0, 0, 1]) { RenderStyleId = 7 });
        var state = new NestedPlacementState(shape, held) { Given = FamilyNested.GivenByHost(shape, placement, host) };
        return (new FamilyPreparation(model, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [Standing], null)
        {
            Nested = new Dictionary<int, NestedPlacementState> { [Standing] = state },
        }, host);
    }

    // C# and the page compute the same refusals and the same triangles for the types of the host; the codes are those of C#.
    private static string[] AssertSameNested(FamilyPreparation prepared, FamilyRecords host, params (long Id, double Value)[][] types)
    {
        var values = types.Select(type => type.ToDictionary(item => item.Id, item => item.Value)).ToList();
        var expected = values.Select(type =>
            ElementMeshes.ComputeShape(prepared, host, type, MaterialOf, ElementMeshes.SmoothFacets)).ToList();
        var (data, _) = FamilyTypeProgram.Describe(prepared, host, values, MaterialOf, IsMaterial, Scale, ElementMeshes.SmoothFacets);
        Compare(expected, Run(data), "synthetic", prepared);
        return expected.Select(type => type.Refusal?.Code ?? "").ToArray();
    }

    private static Dictionary<long, double> Own(bool revolved) => revolved
        ? new() { [SyntheticSweep.Width] = 1, [SyntheticSweep.Height] = 2 }
        : new() { [SyntheticSweep.Width] = 2, [SyntheticSweep.Height] = 2, [SyntheticSweep.Depth] = 0.2 };

    private static double[] Bounds(RvtFamilyTypeMeshes computed)
    {
        var corners = computed.Elements!.SelectMany(element => element.Meshes).SelectMany(mesh => mesh.Positions.Chunk(3)).ToList();
        return [.. Enumerable.Range(0, 3).SelectMany(axis => new[] { corners.Min(corner => corner[axis]), corners.Max(corner => corner[axis]) })];
    }

    private static readonly (long, double)[] SavedRevolved = [(HostRadius, 1), (HostHeight, 2), (HostShown, 1), (HostFinish, 7)];

    private static (long, double)[] Type(double radius, double height, double shown = 1, double finish = 7) =>
        [(HostRadius, radius), (HostHeight, height), (HostShown, shown), (HostFinish, finish)];

    // The cylinder (a revolution about z, 1 across and 2 high) with a notch cut from its right side, and a box beside it.
    private static readonly double[] Notch = [0.5, 1.5, -0.3, 0.3, 0.5, 1.5], BoxBeside = [2, 3, -0.5, 0.5, 0, 1];

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARevolutionCutByAVoidWithAFormBesideItIsComputedAsInCSharp(bool mirrored)
    {
        var loaded = LoadedWith(Revolved(), Notch, BoxBeside, voided: true);
        Assert.Null(FamilyNested.JoinedOnly(loaded, SyntheticRevolution.Cylinder()));
        var (prepared, host) = StandIn(loaded, mirrored ? [[-1, 0, 0], [0, 1, 0], [0, 0, 1]] : Identity, SavedRevolved,
            new Dictionary<long, double> { [SyntheticSweep.Width] = 1, [SyntheticSweep.Height] = 2 });

        var codes = AssertSameNested(prepared, host, Type(1, 2), Type(1.4, 2), Type(0.8, 3), Type(1, 1));

        Assert.Equal(["", "", "", ""], codes);
        // The box beside it is drawn whole at its place, and the cut stays inside the cylinder.
        var bounds = Bounds(ElementMeshes.ComputeShape(prepared, host,
            Type(1, 2).ToDictionary(item => item.Item1, item => item.Item2), MaterialOf, ElementMeshes.SmoothFacets));
        Assert.Equal(mirrored ? 1.5 - 3 : 1.5 - 1, bounds[0], 9);
        Assert.Equal(mirrored ? 1.5 + 1 : 1.5 + 3, bounds[1], 9);
    }

    // A height that nothing gives is stretched by the host: the number of the loaded family is its own plus the stretch, which the
    // page adds as C# does. Without it the instance would be drawn at its own height.
    [SkippableFact]
    public void AnInstanceWhoseHeightNothingGivesIsStretchedAsInCSharp()
    {
        var (prepared, host) = StandIn(Revolved(), Identity, SavedRevolved,
            new Dictionary<long, double> { [SyntheticSweep.Width] = 1, [SyntheticSweep.Height] = 2 }, stretch: 0.5);

        var codes = AssertSameNested(prepared, host, Type(1, 2), Type(1.4, 2));

        Assert.Equal(["", ""], codes);
        var bounds = Bounds(ElementMeshes.ComputeShape(prepared, host,
            Type(1, 2).ToDictionary(item => item.Item1, item => item.Item2), MaterialOf, ElementMeshes.SmoothFacets));
        // The cylinder stands 2 high on its own and 2.5 with the stretch.
        Assert.Equal(2.5, bounds[5] - bounds[4], 9);
    }

    // A solid joined to a revolution, not cut by it: the combination without voids is one shape.
    [SkippableFact]
    public void ARevolutionJoinedToASolidWithAFormBesideItIsComputedAsInCSharp()
    {
        var loaded = LoadedWith(Revolved(), [0.5, 1.5, -0.3, 0.3, 0.5, 1.5], BoxBeside, voided: false);
        Assert.Null(FamilyNested.JoinedOnly(loaded, SyntheticRevolution.Cylinder()));
        var (prepared, host) = StandIn(loaded, Identity, SavedRevolved,
            new Dictionary<long, double> { [SyntheticSweep.Width] = 1, [SyntheticSweep.Height] = 2 });

        var codes = AssertSameNested(prepared, host, Type(1, 2), Type(1.4, 2), Type(0.4, 3));

        Assert.Equal(["", "", ""], codes);
    }

    // The sweep cut at the top of its bar, the same.
    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASweepCutByAVoidWithAFormBesideItIsComputedAsInCSharp(bool mirrored)
    {
        var loaded = LoadedWith(Swept(), [-0.1, 0.1, -1, 1, 1.7, 2.3], [3, 4, -0.5, 0.5, 0, 1], voided: true);
        Assert.Null(FamilyNested.JoinedOnly(loaded, SyntheticSweep.Pi()));
        var own = new Dictionary<long, double> { [SyntheticSweep.Width] = 2, [SyntheticSweep.Height] = 2, [SyntheticSweep.Depth] = 0.2 };
        var (prepared, host) = StandIn(loaded, mirrored ? [[-1, 0, 0], [0, 1, 0], [0, 0, 1]] : Identity,
            [(HostRadius, 2), (HostHeight, 2), (HostShown, 1), (HostFinish, 7)], own);

        var codes = AssertSameNested(prepared, host, Type(2, 2), Type(2.5, 2), Type(2, 2.5));

        Assert.Equal(["", "", ""], codes);
    }

    // A type that hides the solid of the combination hides the combination and its void, and the form beside it stays.
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ATypeThatHidesTheSolidsOfACombinationKeepsTheFormBesideItAsInCSharp(bool revolved)
    {
        var loaded = revolved ? LoadedWith(Revolved(shows: true), Notch, BoxBeside, voided: true)
            : LoadedWith(Swept(shows: true), [-0.1, 0.1, -1, 1, 1.7, 2.3], [3, 4, -0.5, 0.5, 0, 1], voided: true);
        var own = Own(revolved);
        own[LoadedShown] = 1;
        var (prepared, host) = StandIn(loaded, Identity, Type(revolved ? 1 : 2, 2), own);

        var codes = AssertSameNested(prepared, host, Type(revolved ? 1 : 2, 2), Type(revolved ? 1 : 2, 2, shown: 0));

        Assert.Equal(["", ""], codes);
        var hidden = ElementMeshes.ComputeShape(prepared, host,
            Type(revolved ? 1 : 2, 2, shown: 0).ToDictionary(item => item.Item1, item => item.Item2), MaterialOf, ElementMeshes.SmoothFacets);
        // Only the box of the form beside remains, and the void is not drawn.
        var bounds = Bounds(hidden);
        Assert.Equal(1.5 + (revolved ? 2 : 3), bounds[0], 9);
        Assert.Equal(1.5 + (revolved ? 3 : 4), bounds[1], 9);
    }

    // A material given to the solids of the combination by a parameter is the material of every face the cut leaves of them.
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMaterialThatAParameterGivesTheSolidsOfACombinationIsComputedAsInCSharp(bool revolved)
    {
        var loaded = revolved ? LoadedWith(Revolved(finished: true), Notch, BoxBeside, voided: true)
            : LoadedWith(Swept(finished: true), [-0.1, 0.1, -1, 1, 1.7, 2.3], [3, 4, -0.5, 0.5, 0, 1], voided: true);
        var own = Own(revolved);
        own[LoadedFinish] = 7;
        var (prepared, host) = StandIn(loaded, Identity, Type(revolved ? 1 : 2, 2), own);

        var codes = AssertSameNested(prepared, host, Type(revolved ? 1 : 2, 2), Type(revolved ? 1 : 2, 2, finish: 8), Type(revolved ? 1 : 2, 2, finish: 9));

        Assert.Equal(["", "", ""], codes);
        var made = ElementMeshes.ComputeShape(prepared, host,
            Type(revolved ? 1 : 2, 2, finish: 8).ToDictionary(item => item.Item1, item => item.Item2), MaterialOf, ElementMeshes.SmoothFacets);
        // Materials 7 (the form beside it) and 8 (the combination).
        Assert.Equal([7, 8], made.Elements!.SelectMany(element => element.Meshes).Select(mesh => mesh.MaterialId).Distinct().Order());
    }
}
