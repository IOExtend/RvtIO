using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A face of a combination of forms has a tag of its own, and the steps that add the members to the combination say
/// which face of which member it is. An alignment to a face of the combination holds that face of the member.</summary>
public class FamilyCombinationFaceTests
{
    private const int Combination = 60, Extrusion = SyntheticFamily.Extrusion;

    // The top of the box is held by the alignment 34 of its extrusion's end cap (tag 0) to the plane 8; here it names the tag 7 of
    // a combination of the extrusion instead, which is that cap.
    private static FamilyRecords Aligned(int tag, IReadOnlyDictionary<int, FamilyFaceOrigin>? faces) =>
        SyntheticFamily.Leaf().Without(34).Add(SyntheticFamily.Alignment(34, 2, (8, 0, -1), (Combination, tag, -1))) with
        {
            Combinations = [new(Combination, [Extrusion], faces)],
        };

    private static readonly Dictionary<int, FamilyFaceOrigin> Faces = new() { [7] = new(Extrusion, 0), [9] = new(Extrusion, 1) };

    private static void AssertRefused(FamilyRecords records, string code, string detail)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(model);
        Assert.Equal(code, refusal!.Code);
        Assert.Contains(detail, refusal.Detail);
    }

    [Fact]
    public void AnAlignmentToAFaceOfACombinationHoldsTheFaceOfTheMemberItIs()
    {
        var (model, refusal) = FamilyModelBuilder.Build(Aligned(7, Faces));

        Assert.Null(refusal);
        var solution = FamilySolver.Solve(model!, new Dictionary<long, double> { [100] = 3, [101] = 5 });
        Assert.Null(solution.Refusal);
        Assert.Equal(5, solution.Positions![model!.Extrusions.Single().End], 1e-9);
    }

    [Fact]
    public void ATagTheCombinationHasNoFaceForIsRefused() =>
        AssertRefused(Aligned(8, Faces), "unrecognized-reference", "tag 8 of element 60");

    // The steps of a combination that do not read the way the files seen so far do leave no face named.
    [Fact]
    public void ACombinationWhoseFacesAreNotReadIsRefused() =>
        AssertRefused(Aligned(7, null), "unrecognized-reference", "tag 7 of element 60");

    [Fact]
    public void AFaceOfAFormThatIsNoMemberIsRefused() =>
        AssertRefused(Aligned(7, new Dictionary<int, FamilyFaceOrigin> { [7] = new(99, 0) }), "unrecognized-reference",
            "tag 7 of element 60");

    [Fact]
    public void AFaceThatTheMemberHasNoTagForIsRefused() =>
        AssertRefused(Aligned(7, new Dictionary<int, FamilyFaceOrigin> { [7] = new(Extrusion, 77) }), "unrecognized-reference",
            "tag 77 of element 50");

    // An edge of a combination is an edge of a member, by the tag the member gives it. A member that has a face with the same number
    // reads the tag as the face, so what the reference names is not known and it is refused; an edge with a number of its own is read.
    [Theory]
    [InlineData(0, true)]
    [InlineData(6, false)]
    public void AnEdgeOfACombinationIsReadWhereTheMemberHasNoFaceWithItsNumber(int memberTag, bool refused)
    {
        var records = SyntheticFamily.Leaf().WithExtrusion(e => e with { EdgeHistory = new Dictionary<int, int[]> { [memberTag] = [1, 0, 0] } })
            .Add(SyntheticFamily.Alignment(35, 0, (3, 0, -1), (Combination, 7, 1))) with
        {
            Combinations = [new(Combination, [Extrusion]) { Edges = new Dictionary<int, FamilyFaceOrigin> { [7] = new(Extrusion, memberTag) } }],
        };

        if (refused) AssertRefused(records, "unrecognized-reference", "tag 7 of element 60");
        else Assert.Null(FamilyModelBuilder.Build(records).Refusal);
    }

    // A combination that lost a member keeps the numbers of the others in its group, and the steps name those; without a group a step
    // names its place among the steps.
    [Theory]
    [InlineData(2, 5, true, true)]
    [InlineData(0, 1, true, false)]
    [InlineData(0, 1, false, true)]
    [InlineData(2, 5, false, false)]
    public void AStepNamesItsMemberByTheNumberItHasInTheGroup(long first, long second, bool grouped, bool read)
    {
        var steps = new List<(int?, List<(int, List<long>)>)>
        {
            (Extrusion, [(7, [5, 0, first])]), (99, [(8, [5, 3, second])]),
        };

        var faces = FamilyRelationReader.MemberFaces(steps, [99, Extrusion],
            grouped ? new Dictionary<int, long> { [Extrusion] = 2, [99] = 5 } : null);

        Assert.Equal(read ? new Dictionary<int, FamilyFaceOrigin> { [7] = new(Extrusion, 0), [8] = new(99, 3) } : null, faces);
    }

    // A member the group has no number for is named by no step, whatever number the step gives.
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void AStepOfAMemberThatIsNotInTheGroupNamesNoFace(long number) =>
        Assert.Null(FamilyRelationReader.MemberFaces([(99, [(8, [5, 3, number])])], [99], new Dictionary<int, long> { [Extrusion] = 2 }));

    // The valve joins a revolution and an extrusion; each step lists the faces of its member by the tag they have in it.
    [SkippableFact]
    public void TheFacesOfTheCombinationOfTheValveAreReadFromTheStepsThatAddItsMembers()
    {
        var combination = Assert.Single(RvtDocument.Open(TestFiles.FindRelative("families/gate-valve.rfa"),
            new RvtReaderOptions { R22Layout = true }).RawData.Family!.Records!.Combinations!);

        var faces = combination.Faces!;
        // The bar (10164350): its top (tag 0) and its bottom (tag 1) are the faces 0 and 15 of the combination.
        Assert.Equal(new FamilyFaceOrigin(10164350, 0), faces[0]);
        Assert.Equal(new FamilyFaceOrigin(10164350, 1), faces[15]);
        Assert.Equal(new FamilyFaceOrigin(10164350, 71), faces[369]);
        // The revolution (10164322).
        Assert.Equal(new FamilyFaceOrigin(10164322, 16), faces[74]);
        Assert.Equal(new FamilyFaceOrigin(10164322, 33), faces[97]);
        Assert.Equal(34, faces.Count);
    }
}
