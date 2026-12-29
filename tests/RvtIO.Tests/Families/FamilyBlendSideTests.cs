using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A line of a form's sketch aligned, locked, to a side face of a swept blend lies in the plane of that face: each end
/// of it is where the plane meets the sketch plane. The blend is the box of <see cref="SyntheticFamily.Blend"/> 3 wide at the
/// bottom and 2 at the top, swept 2 up its path, and the right side of it leans in 0.5. The form is a triangle in the plane y = 0,
/// whose slanted side is aligned to that side face.</summary>
public class FamilyBlendSideTests
{
    private const int Extrusion = SyntheticFamily.Extrusion, Triangle = 55, TriangleSketch = 56, RightSide = 3, Slanted = 81;
    private const long Top = 102;
    private const int Width = 100, Height = 101;

    private static FamilyReferrer Named(int dimension, string className, int line) =>
        new(dimension, className, "GeomSegInPlaneRef.GeomRef.m_elemId", line);

    /// <summary>The swept blend with a triangle: its slanted side 81 from the bottom of the right side face to the top of it, the
    /// side 82 along the top plane and the side 83 up the right plane. <paramref name="held"/> leaves out the dimension that
    /// holds the side 83 to the right plane, which leaves the lower end of the slanted side no place on its own.</summary>
    internal static FamilyRecords Beam(bool held = true, bool topLabelled = false)
    {
        var swept = FamilySweptBlendStayTests.Swept();
        FamilySketchLine[] lines =
        [
            new(Slanted, TriangleSketch, true, [1.5, 0, 0], [1, 0, 2]), new(82, TriangleSketch, true, [1, 0, 2], [1.5, 0, 2]),
            new(83, TriangleSketch, true, [1.5, 0, 2], [1.5, 0, 0]),
        ];
        var form = new FamilyExtrusionRecord(Triangle, TriangleSketch, 0, 1, [0, 0, 0], [0, 1, 0], null, [[0, 1, 2]],
            new Dictionary<int, FamilyProfileCurve> { [0] = new(Slanted, false), [1] = new(82, false), [2] = new(83, false) },
            new Dictionary<int, int[]> { [1] = [1], [0] = [2], [2] = [3, 0], [3] = [3, 1], [4] = [3, 2] },
            new Dictionary<int, int[]>(), new Dictionary<int, int>());
        var dimensions = swept.Dimensions.Where(dimension => !topLabelled || dimension.Id != 26).ToList();
        // The right side of the blend is the face of its second curve (the line 42 at the bottom, 62 at the top).
        dimensions.Add(SyntheticFamily.Alignment(100, 0, (Extrusion, RightSide, -1), (Slanted, 0, -1)));
        dimensions.Add(SyntheticFamily.Alignment(101, 2, (8, 0, -1), (82, 0, -1)));
        if (held) dimensions.Add(SyntheticFamily.Alignment(102, 0, (3, 0, -1), (83, 0, -1)));
        if (topLabelled) dimensions.Add(SyntheticFamily.Linear(26, 0, 8, [(9, 0, -1), (10, 0, -1)], [0], [Top], [2]));
        return swept with
        {
            Lines = [.. swept.Lines, .. lines],
            Joints = [.. swept.Joints, new(Slanted, 1, 82, 0), new(82, 1, 83, 0), new(83, 1, Slanted, 0)],
            Constraints = [.. swept.Constraints, new(TriangleSketch, "VarSketchPPConstrObj")],
            Dimensions = dimensions,
            Extrusions = [.. swept.Extrusions, form],
            Referrers =
            [
                .. swept.Referrers,
                new(Triangle, "ExtrusionElem", "ExtrusionElemExtrusionHelper.ExtrusionHelper.m_sketchId", TriangleSketch),
                new(Slanted, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", 82),
                new(TriangleSketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Slanted),
                Named(100, "Alignment", Slanted), Named(101, "Alignment", 82), Named(102, "Alignment", 83),
            ],
        };
    }

    private static (FamilyModel Model, FamilySolution Solution) Solve(FamilyRecords records, params (long, double)[] values)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        return (model!, FamilySolver.Solve(model!, values.Append((Height, 2)).ToDictionary(item => item.Item1, item => item.Item2)));
    }

    private static List<(double X, double Z)> Corners(FamilyModel model, FamilySolution solution) =>
        [.. model.Extrusions.Single(form => form.ElementId == Triangle).Loops[0]
            .Select(corner => (solution.Positions![corner.X], solution.Positions[corner.Z]))];

    [Theory]
    [InlineData(3.0, 1.5)]
    [InlineData(4.0, 2)]
    [InlineData(2.4, 1.2)]
    public void TheEndsOfALineInTheSideFaceFollowTheEdgesOfTheFace(double width, double bottom)
    {
        var (model, solution) = Solve(Beam(), (Width, width));

        Assert.True(solution.Refusal is null, $"{solution.Refusal?.Code}: {solution.Refusal?.Detail}");
        var corners = Corners(model, solution);
        // The bottom end is on the bottom edge of the face (half the width out, at the bottom), the top end on the top edge (1 out, at 2).
        Assert.Contains(corners, corner => Math.Abs(corner.X - bottom) < 1e-9 && Math.Abs(corner.Z) < 1e-9);
        Assert.Contains(corners, corner => Math.Abs(corner.X - 1) < 1e-9 && Math.Abs(corner.Z - 2) < 1e-9);
    }

    // The two references of an alignment come in either order.
    [Fact]
    public void TheOrderOfTheReferencesOfTheAlignmentDoesNotMatter()
    {
        var records = Beam();
        var swapped = records with
        {
            Dimensions = [.. records.Dimensions.Select(dimension => dimension.Id == 100
                ? SyntheticFamily.Alignment(100, 0, (Slanted, 0, -1), (Extrusion, RightSide, -1)) : dimension)],
        };

        var (model, solution) = Solve(swapped, (Width, 4));

        Assert.Null(solution.Refusal);
        Assert.Contains(Corners(model, solution), corner => Math.Abs(corner.X - 2) < 1e-9 && Math.Abs(corner.Z) < 1e-9);
    }

    [Fact]
    public void AnEndThatNothingPlacesAlongWithTheFaceIsRefused()
    {
        var (model, refusal) = FamilyModelBuilder.Build(Beam(held: false));

        Assert.Null(model);
        Assert.Equal("unsupported-construct", refusal!.Code);
        Assert.Contains("side of a swept blend", refusal.Detail);
    }

    [Fact]
    public void ATypeWhoseEdgesOfTheFaceShareALevelIsRefused()
    {
        var records = Beam(topLabelled: true);

        // The top edge as far out as the bottom one makes the face upright: the line may run anywhere up it.
        Assert.Null(Solve(records, (Width, 3), (Top, 2)).Solution.Refusal);
        var solution = Solve(records, (Width, 4), (Top, 4)).Solution;
        Assert.Equal("inconsistent", solution.Refusal?.Code);
        Assert.Equal("100", solution.Refusal?.Detail);
    }

    [Fact]
    public void AnAlignmentToAnotherFaceOfTheBlendIsNotTakenForTheSide()
    {
        // The end face has no history of a side.
        var records = Beam();
        var other = records with
        {
            Dimensions = [.. records.Dimensions.Select(dimension => dimension.Id == 100
                ? SyntheticFamily.Alignment(100, 0, (Extrusion, 1, -1), (Slanted, 0, -1)) : dimension)],
        };

        var (model, refusal) = FamilyModelBuilder.Build(other);

        Assert.Null(model);
        Assert.NotNull(refusal);
    }

    [Fact]
    public void ThePageFollowsTheSideAsCSharpDoes()
    {
        var (model, _) = Solve(Beam(topLabelled: true), (Width, 3), (Top, 2));
        var codes = FamilyTypeProgramTests.AssertSame(FamilyTypeProgramTests.Prepared(model), [(Width, 3), (Top, 2), (Height, 2)],
            [(Width, 4), (Top, 2), (Height, 2)], [(Width, 4), (Top, 4), (Height, 2)]);

        Assert.Equal(["", "", "inconsistent"], codes);
    }

    // Its sides do not go from a curve of the one profile to a curve of the other, which the line of the face is found from.
    [Fact]
    public void ASideOfABlendJoinedByPairsIsNotRead()
    {
        var records = Beam();
        var form = records.Extrusions[0];
        var pairs = records with { Extrusions = [form with { Blend = form.Blend! with { Steps = [] } }, .. records.Extrusions.Skip(1)] };

        var (model, refusal) = FamilyModelBuilder.Build(pairs);

        Assert.Null(model);
        Assert.Contains("side of a swept blend", refusal!.Detail);
    }

    // The plane a profile is drawn on stands on the line of the path; it is named only where the reader found it so.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AProfilePlaneThatStandsOnThePathLineIsReadOnlyWhereTheBlendOwnsIt(bool owned)
    {
        var records = FamilySweptBlendStayTests.Swept();
        var form = records.Extrusions[0];
        var swept = form.Blend!.Swept! with { Stands = owned ? [13, 14] : [] };
        var named = records with
        {
            Extrusions = [form with { Blend = form.Blend with { Swept = swept } }],
            Referrers = [.. records.Referrers, new(13, "ProfileRefPlane", "ProfileRefPlane.m_curveElemId", 45)],
        };

        var (model, refusal) = FamilyModelBuilder.Build(named);

        Assert.Equal(owned, model != null);
        if (!owned) Assert.Equal("unrecognized-reference", refusal!.Code);
    }
}
