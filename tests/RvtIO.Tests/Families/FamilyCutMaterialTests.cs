using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>Whether the cut the file stores for a combination, in a family with paint, has the materials that joining its solids
/// as they are styled at the saved type gives it: the same in each plane, over the same extent.</summary>
public class FamilyCutMaterialTests
{
    private const int Concrete = 401, Paint = 403, Other = 404;

    private static int MaterialOf(GeoFace face) => Math.Max(face.RenderStyleId ?? 0, 0);

    // A rectangle of the plane y = -0.5, x from 0 to 1 and z from z0 to z1.
    private static GeoFace Front(double z0, double z1, int material) => new()
    {
        OuterVertices = [[0, -0.5, z0], [1, -0.5, z0], [1, -0.5, z1], [0, -0.5, z1]], RenderStyleId = material,
    };

    // A material that two faces of a plane have is no proof that they have it in the same places: the stored cut may be painted
    // where the faces the solids give it are not, and the cut is taken from the solids.
    [Fact]
    public void TheMaterialsOfAFlatFaceOfACutAreHeldOverTheSameExtent()
    {
        GeoFace[] built = [Front(-2, -1, Paint), Front(-1, 0, Concrete), Front(0, 1, Concrete)];

        Assert.True(FamilySavedState.SameCut(built, [Front(-2, -1, Paint), Front(-1, 0, Concrete), Front(0, 1, Concrete)], MaterialOf));
        // The middle face is painted in the file only: both have 401 and 403 in the plane, and the shapes are the same.
        GeoFace[] stored = [Front(-2, -1, Paint), Front(-1, 0, Paint), Front(0, 1, Concrete)];
        Assert.True(FamilySavedState.SameCut(built, stored));
        Assert.False(FamilySavedState.SameCut(built, stored, MaterialOf));
        // Another face of the plane that has the material in all of it where the built one has it in a part.
        Assert.False(FamilySavedState.SameCut([Front(-2, -1, Paint), Front(-1, 1, Concrete)],
            [Front(-2, 0, Paint), Front(0, 1, Concrete)], MaterialOf));
    }

    private const long MaterialParameter = 7;

    private static FamilyExtrusion Box(int id, int x0, int x1, int y0, int y1, int z0, int z1, long? material = null) =>
        new(id, [[new(x0, y0, z0), new(x1, y0, z0), new(x1, y1, z0), new(x0, y1, z0)]], 2, z0, z1,
            new Dictionary<FamilyFaceKey, int>(), material, null);

    // A cylinder under a box, whose bottom is painted, and a void that cuts only the box: the solids are of two kinds of form, and
    // the cut has two materials. The cut is what joining the solids gives, so it is the stored one; a material that is not where
    // the solids have it is not.
    [Fact]
    public void ACutOfARevolvedSolidWithPaintUnderABoxIsTheStoredOneWhereItsSolidsGiveIt()
    {
        FamilyVariable[] variables =
        [
            new(0, true), new(1, true), new(-1, true), new(0, true), new(2, true), new(-2, true), new(2, true), new(-2, true),
            new(2, true), new(0.5, true), new(1.5, true), new(-0.5, true), new(0.5, true), new(1, true),
        ];
        var cylinder = new FamilyRevolution(50, [[new(0, 0, 2), new(1, 0, 2), new(1, 0, 3), new(0, 0, 3)]], 2, 1, 0, 0,
            new Dictionary<FamilyFaceKey, int>(), null, null);
        var model = new FamilyModel(variables, [], [Box(51, 5, 6, 7, 8, 3, 4, MaterialParameter), Box(52, 9, 10, 11, 12, 13, 4)])
        {
            Revolutions = [cylinder],
            Combinations = [new FamilyCombination(60, [50, 51, 52]) { Voids = [52] }],
        };
        double[] positions = [.. variables.Select(variable => variable.Stored)];
        var stored = new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>();

        // The file stores the bottom of the cylinder in paint and every other face of the solids in concrete.
        var keys = new List<FamilyFaceKey>();
        var bare = FamilyRevolutionBuilder.Faces(cylinder, positions, key => { keys.Add(key); return Concrete; }, 0);
        var bottom = keys[bare.FindIndex(face => face.Normal[2] < -0.5)];
        keys.Clear();
        var turned = FamilyRevolutionBuilder.Faces(cylinder, positions, key => { keys.Add(key); return key == bottom ? Paint : Concrete; }, 0);
        foreach (var (face, key) in turned.Zip(keys)) stored[(50, key)] = face;
        keys.Clear();
        var box = model.Extrusions[0];
        var boxFaces = FamilyExtrusionBuilder.Faces(box, positions, key => { keys.Add(key); return Concrete; }, 0, allOut: true);
        foreach (var (face, key) in boxFaces.Zip(keys)) stored[(51, key)] = face;
        // The faces of the form 51 in the file look as the form builds them, not all out.
        keys.Clear();
        foreach (var (face, key) in FamilyExtrusionBuilder.Faces(box, positions, key => { keys.Add(key); return Concrete; }).Zip(keys))
            stored[(51, key)] = face;

        var cut = FamilyCombine.Join([turned, boxFaces], [FamilyCombine.Shape(model, 52, positions, 0)], MaterialOf);
        Assert.NotNull(cut);
        Assert.Equal([Concrete, Paint], cut.Select(MaterialOf).Distinct().Order());
        var stores = new Dictionary<int, IReadOnlyList<GeoFace>> { [60] = cut };
        var combination = model.Combinations[0];
        var saved = new Dictionary<long, double> { [MaterialParameter] = Concrete };

        Assert.True(ElementMeshes.CutKeepsItsMaterials(model, combination, saved, stored, stores, MaterialOf));

        // A material in the file that no solid gives that place.
        cut[^1].RenderStyleId = Other;
        Assert.False(ElementMeshes.CutKeepsItsMaterials(model, combination, saved, stored, stores, MaterialOf));
    }
}
