using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests.Families;

// What stands on a face of an instance that turns about an axis it stands off (FamilyHeldPlaces): the face the loaded family has
// there once turned, or no such type.
public partial class FamilyTypeProgramTests
{
    private const int BoxInstance = 70, BoxSymbol = 71, HeldFace = 17;
    private const long BoxFamily = 999, BoxTurn = 440;

    // A box of the loaded family, as wide as given, 1 deep and 2 high about its own origin, stands at (2, 0, 0); the axis it is
    // turned about, along z, stands at (axisX, axisY). A plane of the host is held on the face of the box with the given normal.
    // The type gives the end angle of the turn, none as saved. Returns the place of that plane in the type, or why it has none.
    private static (double? Place, RvtFamilyRefusal? Refusal) OnFaceOfBox(double angle, double width = 1, double axisX = 1, double axisY = 1,
        int axis = 0, int? tag = null)
    {
        double[] at = [2, 0, 0], normal = [.. Enumerable.Range(0, 3).Select(i => i == axis ? 1.0 : 0)];
        double offset = axis == 0 ? width / 2 : 2;
        var loaded = SyntheticFamily.Leaf();
        var host = SyntheticFamily.Leaf() with
        {
            Symbols = [new FamilySymbolRecord(BoxSymbol, BoxFamily, [], new Dictionary<int, FamilyLocalPlane>())
            {
                Faces = new Dictionary<int, FamilyLocalPlane> { [HeldFace] = new([.. normal.Select(c => c * offset)], normal) },
            }],
            Instances = [new(BoxInstance, BoxSymbol, BoxSymbol, at, Identity, -1, Shown: true)],
        };
        var shape = new NestedShape
        {
            Link = new(BoxFamily, 1, 5, new Dictionary<long, long>()),
            Model = Assert.IsType<FamilyModel>(FamilyModelBuilder.Build(loaded).Model),
            Formulas = new FamilyFormulas(FormulaWalker, new WideBlockWalker.Walk(), new Dictionary<long, FamilyFormulas.Row>
            {
                [SyntheticFamily.Width] = new(SyntheticFamily.Width, StorageType.Double, null, false, new(width)),
                [SyntheticFamily.Height] = new(SyntheticFamily.Height, StorageType.Double, null, false, new(2)),
            }, []),
            TypeValues = new Dictionary<long, double> { [SyntheticFamily.Width] = width, [SyntheticFamily.Height] = 2 },
        };
        var placement = new FamilyPlacement(BoxInstance, BoxSymbol, BoxSymbol, [0, 1, 2], Identity, null)
        {
            Turn = new FamilyStandTurn(5, null, Math.PI / 2, BoxTurn, 0, true, 0, 1, 1) { Frame = new(0, 1, 3, 4) },
        };
        // The variables: the origin of the box, the axis, and the plane held on the face.
        var model = new FamilyModel([.. new[] { at[0], at[1], at[2], axisX, axisY }.Select(value => new FamilyVariable(value, true)), new(at[axis] + offset, false)],
            [new([new(5, 1), new(axis, -1)], null, 1, offset, BoxInstance)], [])
        {
            HeldPlanes = [new FamilyHeldPlane(BoxInstance, [], "measured") { Offsets = [new(tag ?? HeldFace, axis, offset, 0)] }],
            Placements = [placement],
        };
        var saved = new Dictionary<long, double> { [BoxTurn] = 0 };
        double[] stored = [.. model.Variables.Select(variable => variable.Stored)];
        var (solution, why) = FamilyNested.Solve(shape, placement, host, saved, stored);
        Assert.True(solution != null, $"{why?.Code} {why?.Detail}");
        var faces = FamilyNested.Faces(solution, placement).ToDictionary(face => (face.ElementId, face.Key), face => face.Face);
        var prepared = new FamilyPreparation(model, null, [BoxInstance], null)
        {
            SavedValues = saved, Nested = new Dictionary<int, NestedPlacementState> { [BoxInstance] = new(shape, faces) },
        };
        var family = new FamilyData
        {
            Elements = [], Records = host, Nested = [new(shape.Link, new FamilyData { Elements = [], Records = loaded }, shape.Formulas)],
        };
        static RvtFamilyType At(string name, double end) =>
            new(name, [new Parameter { Id = (int)BoxTurn, StorageType = StorageType.Double, Value = end }]);
        var types = new RvtFamilyTypes(0, [At("saved", 0), At("turned", angle)]);

        var result = FamilyHeldPlaces.Calculate(prepared, family, types, new Dictionary<int, NestedShape>(), MaterialOf);

        // The saved type is never refused for what stands on the face.
        Assert.Null(result.MovedTexts.ElementAtOrDefault(0));
        if (result.MovedTexts.ElementAtOrDefault(1) is { } refusal) return (null, refusal);
        var solved = FamilySolver.Solve(result.Model!, ElementMeshes.ValuesIn(result, types, 1), keepStored: true, holdsOf: result.Model);
        Assert.True(solved.Refusal == null, $"{solved.Refusal?.Code} {solved.Refusal?.Detail}");
        return (solved.Positions![5], null);
    }

    // A quarter turn back about (1, 1) carries the box from (2, 0) to the origin and its face along +y to the side of +x, where it
    // stands half a unit out: another face of the loaded family than the one held as saved.
    [Fact]
    public void APlaneOnAFaceOfABoxThatTurnsIsWhereTheTurnedBoxHasAFaceThatWay()
    {
        var (place, refusal) = OnFaceOfBox(-Math.PI / 2);

        Assert.Null(refusal);
        Assert.Equal(0.5, place!.Value, 9);
    }

    public static TheoryData<string> FacesThatAreNotFollowed() => new()
    {
        "no face that way", "a face of another outline", "a face carried aside", "a face across the axis of the turn", "that face of a box on the axis", "no face known",
    };

    [Theory]
    [MemberData(nameof(FacesThatAreNotFollowed))]
    public void ATypeWhoseTurnedInstanceHasNoSuchFaceThereIsRefused(string what)
    {
        var (_, refusal) = what switch
        {
            "no face that way" => OnFaceOfBox(-0.5),
            // The face along y of a box 3 wide is 3 wide, the one held 1.
            "a face of another outline" => OnFaceOfBox(-Math.PI / 2, width: 3),
            // Turned about (1, 0) the box goes to (1, -1): the face is a unit aside of where it was.
            "a face carried aside" => OnFaceOfBox(-Math.PI / 2, axisY: 0),
            "a face across the axis of the turn" => OnFaceOfBox(-Math.PI / 2, axis: 2),
            // The top of a square box has the same corners after a quarter turn about its middle, and has turned.
            "that face of a box on the axis" => OnFaceOfBox(-Math.PI / 2, axis: 2, axisX: 2, axisY: 0),
            _ => OnFaceOfBox(-Math.PI / 2, tag: 18),
        };

        Assert.Equal(new RvtFamilyRefusal("unsupported-construct", "measured"), refusal);
    }
}
