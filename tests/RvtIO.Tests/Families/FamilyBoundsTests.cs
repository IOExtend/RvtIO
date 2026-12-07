using RvtIO.Families;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A crafted file chooses how long a chain of related coordinates or nested combinations is, and how wide an angle a
/// face spans; none of them may take the stack or the memory of the reader.</summary>
public class FamilyBoundsTests
{
    [Fact]
    public void AGroupChainAsLongAsAFileCanMakeIsFoundWithoutRecursion()
    {
        // 0 -> 1 -> ... -> n: the shape the union of places in an order of one's choosing leaves behind.
        const int n = 2_000_000;
        var parent = new Dictionary<int, int>(n + 1);
        for (int i = 0; i < n; i++) parent[i] = i + 1;
        parent[n] = n;

        Assert.Equal(n, FamilyModelBuilder.FindGroup(parent, 0));
        Assert.Equal(n, FamilyModelBuilder.FindGroup(parent, n / 2));
        Assert.Equal(n + 8, FamilyModelBuilder.FindGroup(parent, n + 8));
    }

    private static (Dictionary<int, FamilyRecordReader.ElementRecord> Own, ILookup<int, int> MembersOf) Chain(int length)
    {
        // Combination i holds combination i + 1; the last one holds nothing.
        var own = new Dictionary<int, FamilyRecordReader.ElementRecord>();
        for (int i = 0; i < length; i++)
            own[i] = new("FamilyGeomCombination", true, true, true, 1, false, null, false, null, false, false, false, []);
        var membersOf = Enumerable.Range(1, length - 1).ToLookup(member => member - 1, member => member);
        return (own, membersOf);
    }

    [Fact]
    public void ANestedCombinationOfFewLevelsIsShown()
    {
        var (own, membersOf) = Chain(4);
        Assert.Equal((true, false), FamilyRecordReader.Combined(0, own, membersOf, [], []));
    }

    [Fact]
    public void ACombinationNestedBeyondAnyFamilyIsUnknownWithoutRecursion()
    {
        var (own, membersOf) = Chain(300_000);
        Assert.Equal((null, null), FamilyRecordReader.Combined(0, own, membersOf, [], []));
    }

    [Fact]
    public void AnAngleNoFaceSpansKeepsItsSamples()
    {
        // About 1.2 million steps for a circle of a foot: more than a face may ask for.
        Assert.Equal<double>([0, 1e5], GRepParserV2.RefineAngularSamples([0, 1e5], 1));
    }

    [Fact]
    public void AnAngleWithNoCountOfStepsKeepsItsSamples()
    {
        Assert.Equal<double>([0, 1e12], GRepParserV2.RefineAngularSamples([0, 1e12], 1));
        Assert.Equal<double>([0, double.PositiveInfinity], GRepParserV2.RefineAngularSamples([0, double.PositiveInfinity], 1));
        Assert.Equal(2, GRepParserV2.RefineAngularSamples([0, double.NaN], 1).Count);
    }

    [Fact]
    public void AnAngleOfARealCircleIsStillRefined()
    {
        var refined = GRepParserV2.RefineAngularSamples([0, 2 * Math.PI], 1);
        Assert.InRange(refined.Count, 20, 1000);
        Assert.Equal(2 * Math.PI, refined[^1], 1e-12);
    }

    [Fact]
    public void ManyGapsTogetherAskForNoMoreThanAFaceMay()
    {
        // 20 gaps of 3 radians at a radius of 5 million feet: about 83 thousand steps each, which one gap may ask for, and
        // 1.7 million together, which a face may not.
        var samples = Enumerable.Range(0, 21).Select(i => 3.0 * i).ToList();
        Assert.InRange(GRepParserV2.RefineAngularSamples([0, 3], 5e6).Count, 50_000, GRepParserV2.MaxRefinedSamples - 1);

        var refined = GRepParserV2.RefineUncrossedAngles(samples, [], default, 5e6);

        Assert.InRange(refined.Count, 21, GRepParserV2.MaxRefinedSamples);
    }
    // With no trim edge the faces are the cells of the grid of the samples, which are many for a surface of a huge radius.
    private const int CellsOfAFace = 20_000;

    [Fact]
    public void ACylinderOfNoTrimIsNoMoreCellsThanAFaceMay()
    {
        var surface = new GRepParserV2.SurfaceRec { Kind = GRepParserV2.SurfKind.Cylinder, O = [0, 0, 0], X = [1, 0, 0],
            Y = [0, 1, 0], Z = [0, 0, 1], R = 5e6, Env = [0, 0, 6, 1] };

        int cells = GRepParserV2.TessellateCylinder(new GRepParserV2.RingGraph(), surface, [], [], hasAuthoredTrim: false)
            .Take(10 * CellsOfAFace).Count();

        Assert.InRange(cells, 1, CellsOfAFace);
    }

    [Fact]
    public void ARevolutionOfNoTrimIsNoMoreCellsThanAFaceMay()
    {
        var profile = new GRepParserV2.ArcRec { C = [0, 0, 0], X = [1, 0, 0], Y = [0, 0, 1], R = 5e6 };
        var surface = new GRepParserV2.SurfaceRec { Kind = GRepParserV2.SurfKind.Rev, O = [0, 0, 0], X = [1, 0, 0],
            Y = [0, 1, 0], Z = [0, 0, 1], Env = [0, 0, 6, 1.4] };

        int cells = GRepParserV2.TessellateRevolution(new GRepParserV2.RingGraph(), surface, profile, [], [],
            hasAuthoredTrim: false).Take(10 * CellsOfAFace).Count();

        Assert.InRange(cells, 1, CellsOfAFace);
    }
}
