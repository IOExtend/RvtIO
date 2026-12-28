using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A blend swept along one straight line: its profiles stand at the ends of the line. Revit kept the start of such a
/// path where the file has it, whatever the length of the path did, so the start of the path stays and the rest may move.</summary>
public class FamilySweptBlendStayTests
{
    private const int Path = 45, AcrossX = 11, AcrossY = 12;
    private const long Length = 110;

    /// <summary>The blend of <see cref="SyntheticFamily.Blend"/> swept along a line of no sketch (a 3D path) up the middle, whose end a
    /// plane holds. Nothing holds the start of the line.</summary>
    internal static FamilyRecords Swept()
    {
        var blend = SyntheticFamily.Blend();
        var planes = new FamilyPlaneRecord[] { new(AcrossX, "RefPlane", 12, [0, 0, 0], [1, 0, 0]), new(AcrossY, "RefPlane", 12, [0, 0, 0], [0, 1, 0]) };
        return blend with
        {
            Lines = [.. blend.Lines, new(Path, 0, true, [0, 0, 0], [0, 0, 2])],
            Dimensions = [.. blend.Dimensions, SyntheticFamily.Alignment(90, 2, (8, 0, -1), (Path, 0, 1))],
            Extrusions = [blend.Extrusions[0] with { Blend = blend.Extrusions[0].Blend! with { Swept = new FamilySweptPath(Path, 0, planes, []) } }],
            Referrers = [.. blend.Referrers, new(90, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Path),
                new(Path, "SweptBlendElem", "SweptBlendElem.m_path3dId", Path)],
        };
    }

    [Fact]
    public void TheStartOfTheStraightPathOfASweptBlendStaysWhereTheFileHasIt()
    {
        var (model, refusal) = FamilyModelBuilder.Build(Swept());
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        Assert.Contains(model!.Stays, stay => stay.ElementId == Path && stay.Verified);
    }

    /// <summary>The corners of the faces on the side of a half circle of 24 facets of radius 1 at the end
    /// <paramref name="offset"/> up the normal.</summary>
    private static double[][] Circle(double offset) =>
        [.. Enumerable.Range(0, 25).Select(i => new[] { Math.Cos(i * Math.PI / 24), Math.Sin(i * Math.PI / 24), offset })];

    // A blend swept along a line has the centre of each arc at its own end, where the profile stands; the arc of any other blend has
    // it in the plane of its sketch. Each reads its 24 facets from the corners on its side: with the offset of the end taken twice
    // for the swept one, no corner is on the circle and the arc is cut into the facets it has at the fewest.
    [Theory]
    [InlineData(true, 2.0)]
    [InlineData(false, 2.0)]
    [InlineData(true, 0.0)]
    public void TheFacetsOfAnArcAreFoundWhereTheProfileStands(bool swept, double offset)
    {
        double[] centre = [0, 0, swept ? offset : 0];
        var arc = new FamilyArc(centre, [1, 0, 0], [0, 1, 0], 1, 0, Math.PI);

        Assert.Equal(24, FamilyRelationReader.FacetsOf(arc, Circle(offset), [0, 0, 0], [0, 0, 1], offset, swept));
    }

    [Fact]
    public void ACircleOffTheCentreOfTheArcHasNoFacetsToCount()
    {
        var arc = new FamilyArc([0.5, 0, 2], [1, 0, 0], [0, 1, 0], 1, 0, Math.PI);

        Assert.Equal(0, FamilyRelationReader.FacetsOf(arc, Circle(2), [0, 0, 0], [0, 0, 1], 2, true));
    }
}
