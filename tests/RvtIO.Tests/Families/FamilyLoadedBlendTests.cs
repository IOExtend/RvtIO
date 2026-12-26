using RvtIO.Families;
using RvtIO.Model;
using Xunit;
using static RvtIO.Tests.Families.SyntheticLoadedProfile;
using static RvtIO.Tests.Families.SyntheticSweep;

namespace RvtIO.Tests.Families;

public class FamilyLoadedBlendTests
{
    // The profile family draws the same rectangle at both ends; the host drives how far it reaches inside the path with one
    // parameter at the start (Depth) and another at the end (Offset).
    private static readonly int Top = FamilyLoadedBlend.TopSweepId(Sweep);

    internal static FamilyRecords Blend(bool referenced = false)
    {
        var records = Swept(Rectangle() with { Sides = new Dictionary<int, FamilySideFace> { [1] = new(42, 61), [4] = new(43, 61) } });
        var bottom = records.Sweeps![0];
        var upper = Rectangle() with
        {
            Parameters = new Dictionary<long, long> { [Inside] = Offset },
            Sides = new Dictionary<int, FamilySideFace> { [1] = new(42, 61), [4] = new(43, 61) },
        };
        var top = bottom with
        {
            Id = Top, Loaded = upper,
            ProfilePlanes = [new(81, "ProfileRefPlane", 12, [0, 0, 2], [0, 0, 1])],
        };
        var form = new FamilyExtrusionRecord(Sweep, 0, 0, 2, [-1, 0, 0], [0, 0, 1], null, [[1, 2, 3, 4], [~1, ~2, ~3, ~4]],
            new Dictionary<int, FamilyProfileCurve>(), new Dictionary<int, int[]>(), new Dictionary<int, int[]>(), new Dictionary<int, int>()) { Blend = new(0, false, false) };
        var path = new FamilySweepRecord[] { bottom with { Path = [new(61, false)], Closed = false }, top with { Path = [new(61, false)], Closed = false } };
        var dimensions = records.Dimensions.Where(d => d.Id is not (31 or 32 or 34))
            .Append(SyntheticFamily.Alignment(35, 2, (8, 0, -1), (61, 0, 1)));
        if (referenced) dimensions = dimensions.Append(SyntheticFamily.Linear(36, 0, 12, [(2, 0, -1), (Sweep, 1, -1)], [1], [-1], [0.2]));
        return records with
        {
            Lines = [.. records.Lines.Where(line => line.Id == 61)],
            Joints = [],
            Dimensions = [.. dimensions],
            Sweeps = path,
            LoadedBlends = [new(form, Sweep, Top, [0, 1, 2, 3], 61, 0)],
        };
    }

    [Fact]
    public void ABlendOfTwoLoadedProfilesIsOneSolidFromTheOneToTheOther()
    {
        var faces = Solid(Blend(), (Width, 2), (Height, 2), (Depth, 0.2), (Offset, 0.4));

        Assert.Equal(6, faces.Count);
        var start = Assert.Single(faces, face => face.OuterVertices!.All(p => Math.Abs(p[2]) < 1e-9));
        var end = Assert.Single(faces, face => face.OuterVertices!.All(p => Math.Abs(p[2] - 2) < 1e-9));
        Assert.Equal(0.3, Extent(start), 9);
        Assert.Equal(0.5, Extent(end), 9);
    }

    // A dimension that measures to the face of a blend holds both profiles to it: a type that parts them leans the face.
    [Theory]
    [InlineData(0.2, false)]
    [InlineData(0.3, true)]
    public void AFaceOfTheBlendThatTheTwoProfilesPutApartIsRefused(double offset, bool refused)
    {
        var records = Blend(referenced: true);
        // The face of tag 1 is the inner side of the rectangle, which each profile reaches Inside the path.
        var given = new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2, [Offset] = offset };
        var model = Built(records);

        var solution = FamilySolver.Solve(model, given);

        Assert.Equal(refused, solution.Refusal != null);
    }

    // The branch of a family that leans is solved turned and its faces are turned back by the lean of the form: a blend of a
    // leaning branch keeps it, as the sweeps it stands for would.
    [Fact]
    public void ABlendOfALeaningBranchIsTurnedBack()
    {
        var records = Blend() with
        {
            Turned = new(0.3, new HashSet<int>(), new HashSet<int> { Sweep, Top }, new HashSet<int>(), new HashSet<int>(), new HashSet<int>()),
        };

        Assert.Equal(0.3, Assert.Single(Built(records).Extrusions).Lean);
    }

    // The profile that stands at the far end of the line is the one drawn there, whichever the file calls first.
    [Fact]
    public void TheFirstProfileAtTheEndOfTheLineIsDrawnAtThatEnd()
    {
        var records = Blend();
        records = records with { LoadedBlends = [records.LoadedBlends[0] with { BottomEnd = 1 }] };

        var faces = Solid(records, (Width, 2), (Height, 2), (Depth, 0.2), (Offset, 0.4));

        Assert.Equal(0.5, Extent(Assert.Single(faces, face => face.OuterVertices!.All(p => Math.Abs(p[2]) < 1e-9))), 9);
        Assert.Equal(0.3, Extent(Assert.Single(faces, face => face.OuterVertices!.All(p => Math.Abs(p[2] - 2) < 1e-9))), 9);
    }

    private static List<GeoFace> Solid(FamilyRecords records, params (long Id, double Value)[] values)
    {
        var model = Built(records);
        var given = values.ToDictionary(value => value.Id, value => value.Value);
        var solution = FamilySolver.Solve(model, given);
        Assert.Null(solution.Refusal);
        Assert.Null(FamilyContourChecks.Check(model, solution.Positions!, given));
        Assert.Empty(model.Sweeps);
        return FamilyExtrusionBuilder.Faces(Assert.Single(model.Extrusions), solution.Positions!, _ => 0);
    }

    private static double Extent(GeoFace face) => face.OuterVertices!.Max(p => p[0]) - face.OuterVertices!.Min(p => p[0]);
}
