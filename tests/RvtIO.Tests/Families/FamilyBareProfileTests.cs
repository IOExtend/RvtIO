using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>The straight profile of a drawn extrusion that nothing names (no dimension, alignment, label or other element reaches
/// its lines, and its constraints only join its curves or keep a line level) stays where the file draws it, as any group of
/// relations does that holds no value a type gives. Anything that names one of its corners keeps the old refusal.</summary>
public class FamilyBareProfileTests
{
    // The leaf with every relation of its sketch left out: only the end of the extrusion is still placed by a plane.
    private static FamilyRecords Bare()
    {
        var leaf = SyntheticFamily.Leaf();
        return leaf with
        {
            Dimensions = [.. leaf.Dimensions.Where(dimension => dimension.Id == 34)],
            Referrers = [.. leaf.Referrers.Where(referrer => referrer.ClassName != "Alignment")],
        };
    }

    private static (double X, double Y)[] Corners(FamilyRecords records, double width)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(refusal);
        var solution = FamilySolver.Solve(model!, new Dictionary<long, double> { [100] = width, [101] = 2 });
        Assert.Null(solution.Refusal);
        var extrusion = Assert.Single(model!.Extrusions);
        return [.. extrusion.Loops[0].Select(v => (Math.Round(solution.Positions![v.X], 9), Math.Round(solution.Positions[v.Y], 9)))];
    }

    [Fact]
    public void ABareProfileStaysWhereTheFileDrawsItInEveryType()
    {
        (double, double)[] saved = [(-1.5, -0.5), (1.5, -0.5), (1.5, 0.5), (-1.5, 0.5)];

        Assert.Equal(saved, Corners(Bare(), 3));
        Assert.Equal(saved, Corners(Bare(), 5));
    }

    [Fact]
    public void AProfileOneAlignmentNamesStaysUnderdetermined()
    {
        var one = Bare().Add(SyntheticFamily.Alignment(30, 1, (5, 0, -1), (41, 0, -1)));

        var (model, refusal) = FamilyModelBuilder.Build(one);
        Assert.Null(refusal);
        Assert.Equal("underdetermined", FamilySolver.Solve(model!, new Dictionary<long, double> { [100] = 3, [101] = 2 }).Refusal?.Code);
    }

    // Left where it is, the profile would build and solve in every type; the guard leaves it free, so a type is refused.
    private static void AssertFree(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(refusal);
        Assert.Equal("underdetermined", FamilySolver.Solve(model!, new Dictionary<long, double> { [100] = 3, [101] = 2 }).Refusal?.Code);
    }

    [Fact]
    public void AProfileAnotherElementRefersToIsNotLeftWhereItIs() =>
        AssertFree(Bare().Add(new FamilyReferrer(30, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", 41)));

    [Fact]
    public void AProfileWhoseSketchALabelReachesIsNotLeftWhereItIs()
    {
        var bare = Bare();
        AssertFree(bare with { Associations = [.. bare.Associations, new(40, 4000, 100)] });
    }

    [Fact]
    public void AProfileOfAnotherConstraintIsNotLeftWhereItIs()
    {
        var bare = Bare();
        AssertFree(bare with { Constraints = [.. bare.Constraints, new(40, "VarSketchLSegPerpToLSegConstrObj")] });
    }

    [Fact]
    public void ABareProfileWithAnArcIsNotLeftWhereItIs() =>
        AssertFree(Bare().WithLine(41, line => line with
        {
            IsStraight = false, Arc = new([0, -0.5, 0], [1, 0, 0], [0, 1, 0], 1.5, Math.PI, 2 * Math.PI),
        }));
}
