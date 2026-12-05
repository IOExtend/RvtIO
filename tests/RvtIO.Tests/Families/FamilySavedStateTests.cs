using RvtIO.Families;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

public class FamilySavedStateTests
{
    private const int Material = 40;

    private static int Own(FamilyExtrusion extrusion, FamilyFaceKey key) => Material;

    private static Dictionary<long, double> Values(double width = 3) => new() { [100] = width, [101] = 2 };

    private static FamilyModel Leaf() => FamilyModelBuilder.Build(SyntheticFamily.Leaf()).Model!;

    private static List<GeoFace> Stored(FamilyModel model, int extrusion = 0) => FamilyExtrusionBuilder.Faces(
        model.Extrusions[extrusion], model.Variables.Select(v => v.Stored).ToArray(), _ => Material);

    private static Dictionary<int, IReadOnlyList<GeoFace>> Of(int element, List<GeoFace> faces) => new() { [element] = faces };

    /// <summary>A plate 4 by 4 and 1 high, with a square hole 2 by 2, whose variables are all anchored.</summary>
    private static FamilyModel Plate()
    {
        double[] stored = [0, 4, 1, 3, 0, 1];
        var variables = stored.Select(value => new FamilyVariable(value, true)).ToList();
        FamilyVertex[] Square(int low, int high) => [new(low, low, 4), new(high, low, 4), new(high, high, 4), new(low, high, 4)];
        return new(variables, [],
            [new(7, [Square(0, 1), Square(2, 3)], 2, 4, 5, new Dictionary<FamilyFaceKey, int>(), null, null)]);
    }

    [Fact]
    public void TheStoredStateMatches()
    {
        Assert.Null(FamilySavedState.Check(Leaf(), Values(), Own, Of(50, Stored(Leaf()))));
        Assert.Null(FamilySavedState.Check(Plate(), Values(), Own, Of(7, Stored(Plate()))));
    }

    // A stored loop may start at any corner and keep a point in the middle of a straight side.
    [Fact]
    public void AStoredLoopMayStartElsewhereAndKeepPointsOnItsSides()
    {
        var faces = Stored(Leaf());
        foreach (var face in faces)
        {
            var loop = face.OuterVertices!;
            double[] middle = [(loop[0][0] + loop[1][0]) / 2, (loop[0][1] + loop[1][1]) / 2, (loop[0][2] + loop[1][2]) / 2];
            face.OuterVertices = [loop[2], loop[3], loop[0], middle, loop[1]];
        }

        Assert.Null(FamilySavedState.Check(Leaf(), Values(), Own, Of(50, faces)));
    }

    [Theory]
    [InlineData("vertex")]
    [InlineData("material")]
    [InlineData("missing face")]
    [InlineData("extra face")]
    [InlineData("reversed loop")]
    [InlineData("normal")]
    public void AStoredFaceThatDiffersIsAMismatch(string difference)
    {
        var faces = Stored(Leaf());
        if (difference == "vertex") faces[2].OuterVertices![1][0] += 2e-6;
        if (difference == "material") faces[2].RenderStyleId = 41;
        if (difference == "missing face") faces.RemoveAt(2);
        if (difference == "extra face") faces.Add(faces[2]);
        if (difference == "reversed loop") faces[2].OuterVertices!.Reverse();
        if (difference == "normal") faces[2].Normal = faces[2].Normal.Select(v => -v).ToArray();

        var refusal = FamilySavedState.Check(Leaf(), Values(), Own, Of(50, faces));

        Assert.Equal("saved-state-mismatch", refusal!.Code);
        Assert.Contains("50", refusal.Detail);
    }

    [Fact]
    public void AHoleThatDiffersIsAMismatch()
    {
        var faces = Stored(Plate());
        faces.First(f => f.InnerVertices != null).InnerVertices![0][0][0] += 2e-6;

        Assert.Equal("saved-state-mismatch", FamilySavedState.Check(Plate(), Values(), Own, Of(7, faces))!.Code);
    }

    // No stored faces to compare with is a mismatch, not a pass.
    [Fact]
    public void NoStoredGeometryIsAMismatch() =>
        Assert.Equal("saved-state-mismatch",
            FamilySavedState.Check(Leaf(), Values(), Own, new Dictionary<int, IReadOnlyList<GeoFace>>())!.Code);

    // The stored positions give a width of 3: the type the file was saved at must say so.
    [Fact]
    public void ARelationThatTheStoredPositionsBreakIsAMismatch()
    {
        var refusal = FamilySavedState.Check(Leaf(), Values(3.1), Own, Of(50, Stored(Leaf())));

        Assert.Equal("saved-state-mismatch", refusal!.Code);
        Assert.Contains("21", refusal.Detail);
    }
}
