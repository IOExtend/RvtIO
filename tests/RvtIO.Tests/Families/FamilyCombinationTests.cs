using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A combination of forms joins solid forms into one shape. The family draws it as the faces of its members, whole;
/// the faces Revit stores for the joined shape are trimmed where the members overlap, and are not compared one by one.</summary>
public class FamilyCombinationTests
{
    private const int Combination = 60, Extrusion = SyntheticFamily.Extrusion, Material = 40;

    private static FamilyRecords Leaf(params FamilyCombinationRecord[] combinations) =>
        SyntheticFamily.Leaf() with { Combinations = combinations };

    private static FamilyCombinationRecord Of(params int[] members) => new(Combination, members);

    private static void AssertRefused(FamilyRecords records, string code, string detail)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(model);
        Assert.Equal(code, refusal!.Code);
        Assert.Contains(detail, refusal.Detail);
    }

    [Fact]
    public void ACombinationOfTheFormsOfTheModelIsCarriedWithItsMembers()
    {
        var (model, refusal) = FamilyModelBuilder.Build(Leaf(Of(Extrusion)));

        Assert.Null(refusal);
        var combination = Assert.Single(model!.Combinations);
        Assert.Equal(Combination, combination.ElementId);
        Assert.Equal([Extrusion], combination.Members);
    }

    [Fact]
    public void AFamilyWithoutCombinationsHasNone() =>
        Assert.Empty(FamilyModelBuilder.Build(SyntheticFamily.Leaf()).Model!.Combinations);

    [Fact]
    public void AMemberThatIsNoSolidFormOfTheModelIsRefused() =>
        AssertRefused(Leaf(Of(Extrusion, 99)), "unrecognized-reference", "member 99 of 60");

    [Fact]
    public void ACombinationOfNothingIsRefused() => AssertRefused(Leaf(Of()), "unsupported-construct", "combination 60");

    [Fact]
    public void AFormThatTwoCombinationsHoldIsRefused() =>
        AssertRefused(Leaf(Of(Extrusion), new(61, [Extrusion])), "unsupported-construct", "member 50 of 61");

    // Whether a form that a parameter can hide is part of the joined shape is not recorded: the shape of another type is not
    // known.
    [Fact]
    public void AMemberWhoseVisibilityAParameterDrivesIsRefused() =>
        AssertRefused(Leaf(Of(Extrusion)) with { Associations = [new(Extrusion, -1006205, 201)] }, "unsupported-construct",
            "visibility of member 50");

    [Fact]
    public void AMemberWhoseMaterialAParameterGivesIsCarried()
    {
        var (model, refusal) = FamilyModelBuilder.Build(Leaf(Of(Extrusion)) with { Associations = [new(Extrusion, -1002107, 200)] });

        Assert.Null(refusal);
        Assert.Equal(200, Assert.Single(model!.Extrusions).MaterialParameterId);
    }

    // Whichever of the two gives a face its material, it is the same.
    [Fact]
    public void AMaterialOfTheCombinationThatItsMembersTakeTooIsCarried() => Assert.Null(FamilyModelBuilder
        .Build(Leaf(Of(Extrusion)) with { Associations = [new(Extrusion, -1002107, 200), new(Combination, -1002107, 200)] }).Refusal);

    [Theory]
    [InlineData(null)]
    [InlineData(201L)]
    public void AMaterialOfTheCombinationThatAMemberDoesNotTakeIsRefused(long? member) => AssertRefused(
        Leaf(Of(Extrusion)) with
        {
            Associations = [new(Combination, -1002107, 200), .. member is long own ? [new FamilyAssociation(Extrusion, -1002107, own)] : Array.Empty<FamilyAssociation>()],
        }, "unrecognized-reference", "element 60");

    [Fact]
    public void AParameterThatDrivesTheCombinationItselfIsRefused() =>
        AssertRefused(Leaf(Of(Extrusion)) with { Associations = [new(Combination, -1006205, 201)] }, "unrecognized-reference",
            "element 60");

    [Fact]
    public void ACombinationMayReferToItsMembersAndToNothingElseInTheModel()
    {
        var members = new FamilyReferrer(Combination, "GeomCombination", "AddGeomToCombinationGStep.m_memberId", Extrusion);
        var back = new FamilyReferrer(Extrusion, "ExtrusionElem", "GroupMembership.m_groupId", Combination);
        Assert.Null(FamilyModelBuilder.Build(Leaf(Of(Extrusion)).Add(members).Add(back)).Refusal);

        // The sketch of the extrusion, a plane: the combination moves none of them.
        AssertRefused(Leaf(Of(Extrusion)).Add(members).Add(new FamilyReferrer(Combination, "GeomCombination", "X.m_id", 40)),
            "unrecognized-reference", "GeomCombination 60");
        // A record that is no combination of the model and refers to a member.
        AssertRefused(Leaf(Of(Extrusion)).Add(new FamilyReferrer(99, "GeomCombination", "X.m_id", Extrusion)),
            "unrecognized-reference", "GeomCombination 99");
    }

    private static FamilyModel Joined()
    {
        var model = FamilyModelBuilder.Build(Leaf(Of(Extrusion))).Model!;
        Assert.Single(model.Combinations);
        return model;
    }

    private static List<GeoFace> Built(FamilyModel model) => FamilyExtrusionBuilder.Faces(
        model.Extrusions[0], model.Variables.Select(v => v.Stored).ToArray(), _ => Material);

    private static Dictionary<int, IReadOnlyList<GeoFace>> Stored(IReadOnlyList<GeoFace> member, IReadOnlyList<GeoFace>? joined) =>
        joined == null ? new() { [Extrusion] = member } : new() { [Extrusion] = member, [Combination] = joined };

    private static (Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>? Faces, RvtFamilyRefusal? Refusal) Match(
        FamilyModel model, IReadOnlyList<GeoFace> member, IReadOnlyList<GeoFace>? joined) =>
        FamilySavedState.Match(model, new Dictionary<long, double> { [100] = 3, [101] = 2 }, (_, _) => Material,
            Stored(member, joined));

    [Fact]
    public void TheStoredStateOfACombinationMatchesWhenItsMembersDoAndTheJoinedShapeHasTheirBox()
    {
        var model = Joined();

        var matched = Match(model, Built(model), Built(model));

        Assert.Null(matched.Refusal);
        // Each face of a member is the stored face of the member: the combination adds no face of its own.
        Assert.NotEmpty(matched.Faces!);
        Assert.All(matched.Faces!.Keys, key => Assert.Equal(Extrusion, key.ElementId));
    }

    [Fact]
    public void AJoinedShapeThatIsSmallerThanItsMembersIsAMismatch()
    {
        var model = Joined();
        var joined = Built(model);
        foreach (var face in joined)
            foreach (var corner in face.OuterVertices!)
                corner[0] *= 0.5;

        var matched = Match(model, Built(model), joined);

        Assert.Equal("saved-state-mismatch", matched.Refusal!.Code);
        Assert.Contains("element 60", matched.Refusal.Detail);
    }

    [Fact]
    public void AJoinedShapeThatReachesBeyondItsMembersIsAMismatch()
    {
        var model = Joined();
        var joined = Built(model);
        joined.SelectMany(face => face.OuterVertices!).MaxBy(corner => corner[2])![2] += 1e-3;

        Assert.Contains("element 60", Match(model, Built(model), joined).Refusal!.Detail);
    }

    [Fact]
    public void ACombinationWithoutStoredFacesIsAMismatch()
    {
        var model = Joined();

        Assert.Contains("element 60", Match(model, Built(model), null).Refusal!.Detail);
        Assert.Contains("element 60", Match(model, Built(model), []).Refusal!.Detail);
    }

    [Fact]
    public void AMemberThatDiffersFromItsStoredFacesIsAMismatchOfTheMember()
    {
        var model = Joined();
        var member = Built(model);
        member[2].OuterVertices![1][0] += 2e-6;

        Assert.Contains("element 50", Match(model, member, Built(model)).Refusal!.Detail);
    }

    // The sample family of the Revit MEP extension (seven extrusions, seven types), with two of its forms joined into a combination
    // that the document did not have: the body of the combination holds the stored faces of its two members.
    private const int FirstForm = 2507, SecondForm = 2553, JoinedForm = 99999;

    private static RvtDocument WithACombination(bool storedShapeIsTheFirstMemberOnly = false)
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/rme_advanced_sample_family.rfa"),
            new RvtReaderOptions { R22Layout = true });
        var family = document.RawData.Family!;
        var members = document.RawData.Elements.Where(element => element.Id is FirstForm or SecondForm).OrderBy(element => element.Id).ToList();
        var stored = members.Take(storedShapeIsTheFirstMemberOnly ? 1 : 2).SelectMany(member =>
            (member.SerializedComputedSymbolGeometry ?? member.Geometry)!.Faces).ToList();
        var joined = members[0].ShallowCopy();
        joined.Id = JoinedForm;
        joined.SerializedComputedSymbolGeometry = null;
        joined.Geometry = new GeometryData { Faces = stored };
        document.RawData.Elements.Add(joined);
        document.RawData.Family = new FamilyData
        {
            Elements = [.. family.Elements.Select(facts => facts.ElementId is FirstForm or SecondForm ? facts with { CombinationMember = true } : facts),
                new FamilyElementFacts(JoinedForm, "FamilyGeomCombination", true, true, false, true, false, Members: [FirstForm, SecondForm])],
            Types = family.Types, TypesError = family.TypesError,
            Records = family.Records! with { Combinations = [new FamilyCombinationRecord(JoinedForm, [FirstForm, SecondForm])] },
        };
        return document;
    }

    private static HashSet<string> Corners(ElementMesh mesh) =>
        [.. mesh.Meshes.SelectMany(part => part.Positions.Chunk(3)).Select(corner => string.Join(' ', corner.Select(value => value.ToString("F6"))))];

    [SkippableFact]
    public void ACombinationOfAFamilyIsDrawnAsTheFacesItsMembersDrawAloneInEveryType()
    {
        var plain = RvtDocument.Open(TestFiles.FindRelative("families/rme_advanced_sample_family.rfa"), new RvtReaderOptions { R22Layout = true });
        var document = WithACombination();

        Assert.Equal(7, document.FamilyTypes!.Types.Count);
        for (int type = 0; type < 7; type++)
        {
            var computed = ElementMeshes.ComputeFamilyType(document, type);
            Assert.True(computed.Elements != null, $"type {type}: {computed.Refusal?.Code} {computed.Refusal?.Detail}");

            var alone = ElementMeshes.ComputeFamilyType(plain, type).Elements!;
            // The members are no elements of their own: the combination holds them.
            Assert.Equal(alone.Select(mesh => mesh.ElementId).Where(id => id is not (FirstForm or SecondForm)).Append(JoinedForm).Order(),
                computed.Elements!.Select(mesh => mesh.ElementId).Order());
            var joined = Assert.Single(computed.Elements!, mesh => mesh.ElementId == JoinedForm);
            Assert.Equal(MeshCoverage.Complete, joined.Coverage);
            var expected = alone.Where(mesh => mesh.ElementId is FirstForm or SecondForm).SelectMany(Corners).ToHashSet();
            Assert.NotEmpty(expected);
            Assert.Equal(expected, Corners(joined));
            // The forms that are not joined are drawn as before.
            foreach (var other in computed.Elements!.Where(mesh => mesh.ElementId != JoinedForm))
                Assert.Equal(Corners(alone.Single(mesh => mesh.ElementId == other.ElementId)), Corners(other));
        }
    }

    // What the file stores for the joined shape is held against its members by its box: a joined shape that is not that of the
    // two members is no combination of them, and the family is not computed.
    [SkippableFact]
    public void ACombinationWhoseStoredShapeHasNotTheBoxOfItsMembersIsRefused()
    {
        var computed = ElementMeshes.ComputeFamilyType(WithACombination(storedShapeIsTheFirstMemberOnly: true), 0);

        Assert.Null(computed.Elements);
        Assert.Equal("saved-state-mismatch", computed.Refusal!.Code);
        Assert.Equal("element 99999", computed.Refusal.Detail);
    }
}
