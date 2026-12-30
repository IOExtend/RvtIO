using RvtIO.Families;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>The host stores no faces for the form that stands for the face a loaded family is placed on: the ways of finding the
/// faces of an instance in the stored ones do not ask for it.</summary>
public class FamilyStandInFacesTests
{
    private const int StandIn = 90, Plate = 91, Turn = 92;

    private static FamilyExtrusion Form(int id) =>
        new(id, [], 2, 0, 1, new Dictionary<FamilyFaceKey, int>(), null, null);

    private static GeoFace Square() => new([0, 0, 0], [0, 0, 1])
    {
        OuterVertices = [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]],
    };

    private static readonly double[][] Identity = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];

    private static NestedSolution Solution(FamilyModel model, IReadOnlyDictionary<int, IReadOnlyList<GeoFace>>? stored = null,
        IReadOnlyList<(int, FamilyFaceKey, GeoFace)>? matched = null) => new(new NestedShape
    {
        Link = new(1, 1, 5, new Dictionary<long, long>()), Model = model, StandIn = StandIn,
        Stored = stored ?? new Dictionary<int, IReadOnlyList<GeoFace>>(), Matched = matched ?? [],
        Formulas = new FamilyFormulas(null!, new RvtIO.Parsing.WideBlockWalker.Walk(), [], []),
        TypeValues = new Dictionary<long, double>(),
    }, [], [0, 0, 0]);

    private static FamilyPlacement Placement() => new(1, 2, 2, [0, 0, 0], Identity, null);

    [Fact]
    public void TheStandInFormIsNotAmongTheFormsWhoseStoredFacesAreLookedFor()
    {
        var model = new FamilyModel([], [], [Form(StandIn), Form(Plate)]);
        var key = new FamilyFaceKey(FamilyFaceKind.StartCap);
        var face = Square();
        var solution = Solution(model, new Dictionary<int, IReadOnlyList<GeoFace>> { [Plate] = [face] }, [(Plate, key, face)]);

        var found = FamilyNested.SavedFaces(solution, Placement(), [Square()], (_, _, _, _) => true, (_, _, _) => true);

        Assert.Equal([(Plate, key)], found!.Keys);
    }

    // A revolution beside the stand-in form is the one revolution the faces are looked for on: the form that is not shown has none.
    [Fact]
    public void ARevolutionBesideTheStandInFormIsStillTheOneRevolutionOfTheInstance()
    {
        FamilyVariable[] variables = [new(0, true), new(1, true), new(-1, true), new(0, true)];
        var cylinder = new FamilyRevolution(Turn, [[new(0, 0, 2), new(1, 0, 2), new(1, 0, 3), new(0, 0, 3)]], 2, 1, 0, 0,
            new Dictionary<FamilyFaceKey, int>(), null, null);
        var model = new FamilyModel(variables, [], [Form(StandIn)]) { Revolutions = [cylinder] };
        double[] positions = [.. variables.Select(variable => variable.Stored)];
        var held = FamilyRevolutionBuilder.Faces(cylinder, positions, _ => 0);
        // The file gives the round faces their exact surface.
        foreach (var face in held.Where(face => Math.Abs(face.Normal[2]) < 0.5))
            face.Surface = RvtIO.Internal.ExactSurface.Cylinder([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], 1);
        var solution = Solution(model) with { Positions = positions };

        var found = FamilyNested.RevolvedFaces(solution, Placement(), held, (_, _, _, _) => true, (_, _, _) => true);

        Assert.NotNull(found);
        Assert.All(found!.Keys, key => Assert.Equal(Turn, key.ElementId));
        // Another form that is drawn is still no revolution alone.
        var both = Solution(new FamilyModel(variables, [], [Form(StandIn), Form(Plate)]) { Revolutions = [cylinder] }) with { Positions = positions };
        Assert.Null(FamilyNested.RevolvedFaces(both, Placement(), held, (_, _, _, _) => true, (_, _, _) => true));
    }

    // Revit closes a tiny round shape with patches that repeat a corner, which opens no edge between them.
    [Fact]
    public void AHeldFaceThatRepeatsACornerIsStillClosed()
    {
        FamilyVariable[] variables = [new(0, true), new(1, true), new(-1, true), new(0, true)];
        var cylinder = new FamilyRevolution(Turn, [[new(0, 0, 2), new(1, 0, 2), new(1, 0, 3), new(0, 0, 3)]], 2, 1, 0, 0,
            new Dictionary<FamilyFaceKey, int>(), null, null);
        double[] positions = [.. variables.Select(variable => variable.Stored)];
        var held = FamilyRevolutionBuilder.Faces(cylinder, positions, _ => 0);
        foreach (var face in held.Where(face => Math.Abs(face.Normal[2]) < 0.5))
            face.Surface = RvtIO.Internal.ExactSurface.Cylinder([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], 1);
        held[0].OuterVertices!.Insert(1, held[0].OuterVertices![0]);
        var solution = Solution(new FamilyModel(variables, [], []) { Revolutions = [cylinder] }) with { Positions = positions };

        Assert.NotNull(FamilyNested.RevolvedFaces(solution, Placement(), held, (_, _, _, _) => true, (_, _, _) => true));
    }

    // A split edge whose two ends the shell checker keys apart is no repeat, however short it is. The rim lies just above a lattice
    // midpoint (30480 bins to the foot), so the point 5e-7 ft below it is in the bin under: both adjoining patches take the split.
    [Fact]
    public void AShortSplitEdgeWithDistinctLatticeKeysIsStillClosed()
    {
        double top = 3 + 0.5 / 30480 + 1e-7;
        FamilyVariable[] variables = [new(0, true), new(1, true), new(-1, true), new(top, true)];
        var cylinder = new FamilyRevolution(Turn, [[new(0, 0, 2), new(1, 0, 2), new(1, 0, 3), new(0, 0, 3)]], 2, 1, 0, 0,
            new Dictionary<FamilyFaceKey, int>(), null, null);
        double[] positions = [.. variables.Select(variable => variable.Stored)];
        var held = FamilyRevolutionBuilder.Faces(cylinder, positions, _ => 0);
        foreach (var face in held.Where(face => Math.Abs(face.Normal[2]) < 0.5))
            face.Surface = RvtIO.Internal.ExactSurface.Cylinder([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], 1);
        var solution = Solution(new FamilyModel(variables, [], []) { Revolutions = [cylinder] }) with { Positions = positions };
        Assert.NotNull(FamilyNested.RevolvedFaces(solution, Placement(), held, (_, _, _, _) => true, (_, _, _) => true));

        // The vertical edge at the top rim, in every patch that has it, is split 5e-7 ft below the rim.
        int split = 0;
        foreach (var face in held)
        {
            var ring = face.OuterVertices!;
            for (int i = 0; i < ring.Count; i++)
            {
                var (a, b) = (ring[i], ring[(i + 1) % ring.Count]);
                bool vertical = a[0] == b[0] && a[1] == b[1] && Math.Abs(a[2] - b[2]) > 0.5;
                if (!vertical || Math.Max(a[2], b[2]) != top) continue;
                ring.Insert(i + 1, [a[0], a[1], top - 5e-7]);
                split++;
                break;
            }
        }
        Assert.Equal(held.Count(face => face.Normal[2] == 0), split);
        Assert.NotNull(FamilyNested.RevolvedFaces(solution, Placement(), held, (_, _, _, _) => true, (_, _, _) => true));
    }

    // Several revolutions are told apart by the surfaces the held faces are on: a face on the surfaces of two of them is the face of
    // each, as two forms may share a surface, and a face on those of none is no face of the instance.
    [Fact]
    public void SeveralRevolutionsShareTheHeldFacesTheirSurfacesBothHold()
    {
        FamilyVariable[] variables = [new(0, true), new(1, true), new(-1, true), new(0, true)];
        FamilyRevolution Cylinder(int id) => new(id, [[new(0, 0, 2), new(1, 0, 2), new(1, 0, 3), new(0, 0, 3)]], 2, 1, 0, 0,
            new Dictionary<FamilyFaceKey, int>(), null, null);
        var (first, second) = (Cylinder(Turn), Cylinder(Turn + 1));
        double[] positions = [.. variables.Select(variable => variable.Stored)];
        var held = FamilyRevolutionBuilder.Faces(first, positions, _ => 0);
        foreach (var face in held.Where(face => Math.Abs(face.Normal[2]) < 0.5))
            face.Surface = RvtIO.Internal.ExactSurface.Cylinder([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], 1);
        var solution = Solution(new FamilyModel(variables, [], [Form(StandIn)]) { Revolutions = [first, second] }) with { Positions = positions };

        var found = FamilyNested.RevolvedFaces(solution, Placement(), held, (_, _, _, _) => true, (_, _, _) => true);

        Assert.Equal([Turn, Turn + 1], found!.Keys.Select(key => key.ElementId).Distinct().Order());
        // A face of a wider cylinder is on the surface of neither.
        var wider = new GeoFace([0, 0, 0], [1, 0, 0]) { OuterVertices = [[3, 0, -1], [0, 3, -1], [0, 3, 0], [3, 0, 0]] };
        Assert.Null(FamilyNested.RevolvedFaces(solution, Placement(), [.. held, wider], (_, _, _, _) => true, (_, _, _) => true));
    }
}
