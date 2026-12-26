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
}
