using RvtIO.BuiltIns;
using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A radial array turns one group of a loaded family about a centre by the angles it stores: the members stand a radius
/// from the centre, and the label of that radius is the one thing a type changes. The stored state is checked against the turn
/// before any member is placed by it.</summary>
public class FamilyRadialArrayTests
{
    private const int Symbol = 61, ArrayId = 80, Dimension = 84;
    private const long Count = 102, Radius = 104;
    private static readonly int[] Members = [60, 63, 64], Groups = [70, 71, 72];
    private static readonly double[][] Identity = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];
    private static readonly double[] Angles = [0, Math.PI / 2, Math.PI];

    private static FamilySymbolRecord Planes() => new(Symbol, 999, [], new Dictionary<int, FamilyLocalPlane>
    {
        [1] = new([0, 0, 0], [1, 0, 0]), [3] = new([0, 0, 0], [0, 1, 0]), [4] = new([0, 0, 0], [0, 0, 1]),
    });

    // Three members of a radius of 2 about (0, 0, 2) with the circle in the plane across Z, a quarter turn apart, and the one
    // dimension of the radius, labelled Radius.
    private static FamilyRecords Radial(Func<FamilyRadialArrayRecord, FamilyRadialArrayRecord>? change = null,
        FamilyRadialDimension? radius = null, double[][]? origins = null)
    {
        origins ??= [[2, 0, 2], [0, 2, 2], [-2, 0, 2]];
        var records = SyntheticFamily.Leaf();
        var circle = new FamilyArc([0, 0, 2], [1, 0, 0], [0, 1, 0], 2, 0, 2 * Math.PI);
        return records with
        {
            Instances = [.. Members.Select((id, index) => new FamilyInstanceRecord(id, Symbol, Symbol, origins[index], Identity, -1, Shown: true))],
            Symbols = [Planes()],
            Referrers =
            [
                .. records.Referrers,
                .. Groups.Zip(Members, (group, member) => new FamilyReferrer(group, "ElementGroup", FamilyEmptyContent.GroupMemberField, member)),
                .. Groups.Zip(Members, (group, member) =>
                    new FamilyReferrer(member, "FamilyInstance", "ElementGroupMembership.GroupMembership.m_groupId", group)),
                new FamilyReferrer(90, "ElementGroupType", "ElementGroupType.m_definingGroupInstId", Groups[0]),
                .. Groups.Select(group => new FamilyReferrer(ArrayId, "RadialArray", group == Groups[0] ? "RadialArray.m_origIds" : "RadialArray.m_copyIdArrs", group)),
            ],
            RadialArrays = [(change ?? (array => array))(new FamilyRadialArrayRecord(ArrayId, Count, Groups, Angles, circle, false, [0, 0, 0]))],
            RadialDimensions = [radius ?? new FamilyRadialDimension(Dimension, new(ArrayId, 6, -1), Radius, 2, 12, FamilyRules.UnlockedSegmentFlag, false, 0)],
        };
    }

    private static FamilyModel Built(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(refusal);
        return model!;
    }

    private static void AssertRefused(FamilyRecords records, string code, string detail)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(model);
        Assert.Equal(code, refusal!.Code);
        Assert.Contains(detail, refusal.Detail);
    }

    private static double[] Origin(FamilyModel model, double[] positions, int member)
    {
        var placement = model.Placements.Single(item => item.ElementId == member);
        return [.. placement.Origin.Select(variable => Math.Round(positions[variable], 9))];
    }

    // The label of the radius sets the distance of every member from the centre along the direction the stored state gives it, and
    // the coordinate across the circle stays.
    [Fact]
    public void TheMembersOfARadialArrayStandAtTheRadiusOfAType()
    {
        var model = Built(Radial());

        var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [Radius] = 3, [Count] = 3, [100] = 3, [101] = 2 });
        Assert.Null(solution.Refusal);
        Assert.Equal([[3d, 0, 2], [0, 3, 2], [-3, 0, 2]], Members.Select(member => Origin(model, solution.Positions!, member)));
        Assert.Equal(new[] { 0, 1, 2 }, model.Placements.OrderBy(item => item.Array!.Index).Select(item => item.Array!.Index));
        Assert.All(model.Placements, placement => Assert.True(placement.Array!.LastHeld));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACountOnlyArrayKeepsItsStoredPlacementsEvenOnATiltedCircle(bool tilted)
    {
        double y = tilted ? Math.Sqrt(0.5) : 1, z = tilted ? Math.Sqrt(0.5) : 0;
        double[][] origins = [[2, 0, 2], [0, 2 * y, 2 + 2 * z], [-2, 0, 2]];
        var records = Radial(array => array with { Circle = array.Circle with { YAxis = [0, y, z] } }, origins: origins)
            with { RadialDimensions = [] };
        var model = Built(records);
        var family = new FamilyPreparation(model, null, [], null);
        var values = new Dictionary<long, double> { [Count] = 3, [100] = 3, [101] = 2 };
        Assert.Null(family.UnstoredCount(values));
        var solved = FamilySolver.Solve(model, values);
        Assert.Null(solved.Refusal);
        Assert.Equal(origins.Select(origin => origin.Select(value => Math.Round(value, 9)).ToArray()),
            Members.Select(member => Origin(model, solved.Positions!, member)));
        values[Count] = 4;
        Assert.Equal("count of array 80", family.UnstoredCount(values)?.Detail);
    }

    // The stored count is the one the members are stored for, and a radius that is not above zero puts every member at the
    // centre: both are refused for the type.
    [Fact]
    public void ATypeThatGivesTheArrayAnotherCountOrNoRadiusIsRefused()
    {
        var array = Built(Radial()).Placements.First().Array!;

        Assert.Null(array.Refusal(new Dictionary<long, double> { [Radius] = 3, [Count] = 3 }));
        Assert.Equal("count of array 80", array.Refusal(new Dictionary<long, double> { [Radius] = 3, [Count] = 2 })?.Detail);
        Assert.Equal("radius of array 80", array.Refusal(new Dictionary<long, double> { [Radius] = 0, [Count] = 3 })?.Detail);
        Assert.Equal("radius of array 80", array.Refusal(new Dictionary<long, double> { [Count] = 3 })?.Detail);
    }

    [Theory]
    [InlineData(false, 3d)]
    [InlineData(true, 2d)]
    public void TheCountIsCheckedEvenWhenTheRadiusOnlyMeasures(bool reporting, double distance)
    {
        var records = Radial();
        var formulas = new FamilyFormulas(null!, new RvtIO.Parsing.WideBlockWalker.Walk(), new Dictionary<long, FamilyFormulas.Row>
        {
            [Radius] = new(Radius, RvtIO.Model.StorageType.Double, null, reporting, new(2)),
        }, []);
        var model = Built(FamilyRelationReader.WithoutMeasuring(records, formulas));
        var family = new FamilyPreparation(model, null, [], null);
        var values = new Dictionary<long, double> { [Radius] = 3, [Count] = 3, [100] = 3, [101] = 2 };
        Assert.Null(family.UnstoredCount(values));
        var stored = FamilySolver.Solve(model, values);
        Assert.Null(stored.Refusal);
        Assert.Equal([[distance, 0, 2], [0, distance, 2], [-distance, 0, 2]], Members.Select(member => Origin(model, stored.Positions!, member)));
        values[Count] = 4;
        Assert.Equal("count of array 80", family.UnstoredCount(values)?.Detail);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHiddenRadialArrayCannotMoveAnIntermediateMemberThatHostsAnInstance(bool hosted)
    {
        const int Follower = 65;
        const long Shows = 105;
        var records = Radial();
        var model = Built(records with
        {
            Instances = [.. records.Instances!, new FamilyInstanceRecord(Follower, Symbol, Symbol, [0, 2, 2], Identity,
                hosted ? Members[1] : -1, Shown: true) { Host = hosted ? new(Members[1], 3, -1) : null, HostNormal = [0, 1, 0] }],
            Associations = [.. Members.Select(id => new FamilyAssociation(id, (long)BuiltInParameter.IS_VISIBLE_PARAM, Shows))],
        });
        var family = new FamilyPreparation(model, null, [], null);
        var values = new Dictionary<long, double> { [Radius] = 2, [Count] = 3, [100] = 3, [101] = 2, [Shows] = 0 };
        Assert.Null(family.UnstoredCount(values));
        var stored = FamilySolver.Solve(model, values);
        Assert.Null(stored.Refusal);
        Assert.Equal([0d, 2, 2], Origin(model, stored.Positions!, Follower));

        values[Count] = 4;
        Assert.Equal(hosted ? "count of array 80" : null, family.UnstoredCount(values)?.Detail);
    }

    // Model text stands on a work plane as an instance does, and a sketch or a connector on one moves with it too.
    [Theory]
    [InlineData("nothing", null)]
    [InlineData("text", "count of array 80")]
    [InlineData("sketch plane", "count of array 80")]
    [InlineData("connector", "count of array 80")]
    public void AHiddenRadialArrayCannotMoveAnIntermediateMemberThatCarriesSomething(string carried, string? detail)
    {
        const int Carried = 65, Plane = 66;
        const long Shows = 105;
        var records = Radial();
        var host = new FamilyReference(Members[1], 3, -1);
        var model = Built(records with
        {
            Texts = [new FamilyInstanceRecord(Carried, -1, -1, [0, 2, 2], Identity, Plane,
                carried == "text" ? host : null, [0, 1, 0], Shown: true)],
            SketchPlanes = carried == "sketch plane"
                ? new Dictionary<int, FamilySketchPlane> { [Plane] = new([0, 1, 0], host) } : records.SketchPlanes,
            Connectors = carried == "connector"
                ? new Dictionary<int, FamilyConnectorRecord> { [Carried + 2] = new(Members[1], new Dictionary<int, double[]>(), false) } : records.Connectors,
            Associations = [.. Members.Select(id => new FamilyAssociation(id, (long)BuiltInParameter.IS_VISIBLE_PARAM, Shows))],
        });
        var family = new FamilyPreparation(model, null, [], null);
        var values = new Dictionary<long, double> { [Radius] = 2, [Count] = 3, [100] = 3, [101] = 2, [Shows] = 0 };
        Assert.Null(family.UnstoredCount(values));

        values[Count] = 4;
        Assert.Equal(detail, family.UnstoredCount(values)?.Detail);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHiddenRadialArrayCannotMoveAMemberThatHostsModelText(bool hosted)
    {
        const int Text = 65;
        const long Shows = 105;
        var records = Radial();
        var model = Built(records with
        {
            Texts = [new FamilyInstanceRecord(Text, -1, -1, [0, 2, 2], Identity, hosted ? Members[1] : -1,
                Host: hosted ? new(Members[1], 3, -1) : null, HostNormal: [0, 1, 0], Shown: true)],
            Associations = [.. Members.Select(id => new FamilyAssociation(id, (long)BuiltInParameter.IS_VISIBLE_PARAM, Shows))],
        });
        var family = new FamilyPreparation(model, null, [], null);
        var values = new Dictionary<long, double> { [Radius] = 2, [Count] = 3, [100] = 3, [101] = 2, [Shows] = 0 };
        Assert.Null(family.UnstoredCount(values));
        var stored = FamilySolver.Solve(model, values);
        Assert.Null(stored.Refusal);
        Assert.Equal([0d, 2, 2], Origin(model, stored.Positions!, Text));
        values[Count] = 4;
        Assert.Equal(hosted ? "count of array 80" : null, family.UnstoredCount(values)?.Detail);
    }

    [Theory]
    [InlineData(2048, 0)]
    [InlineData(2049, 2048)]
    public void VisibilityIsReadOnlyOncePerMemberAndOnlyForAChangedCount(int count, int reads)
    {
        const int Stored = 2048;
        const long Shows = 105;
        var model = Built(Radial());
        var member = model.Placements[0];
        var family = new FamilyPreparation(model with
        {
            Placements = [.. Enumerable.Range(0, Stored).Select(index => member with
            {
                ElementId = index + 1000, VisibilityParameterId = Shows,
                Array = member.Array! with { Index = index, Stored = Stored },
            })],
        }, null, [], null);
        var values = new CountVisibilityReads(Shows) { [Radius] = 2, [Count] = count, [Shows] = 0 };
        Assert.Null(family.UnstoredCount(values));
        Assert.Equal(reads, values.Reads);
    }

    private sealed class CountVisibilityReads(long visibility) : Dictionary<long, double>, IReadOnlyDictionary<long, double>
    {
        public int Reads { get; private set; }

        bool IReadOnlyDictionary<long, double>.TryGetValue(long key, out double value)
        {
            if (key == visibility) Reads++;
            return TryGetValue(key, out value);
        }
    }

    // A member the turn would not put where the file has it is no member of the array.
    [Fact]
    public void AMemberThatIsNotWhereTheTurnPutsItIsRefused() =>
        AssertRefused(Radial(origins: [[2, 0, 2], [0, 2, 2], [-2, 0.5, 2]]), "unsupported-construct", "radial array 80");

    [Fact]
    public void AnArrayWhoseFirstAngleIsNotZeroIsRefused() =>
        AssertRefused(Radial(array => array with { Angles = [0.1, Math.PI / 2, Math.PI] }), "unsupported-construct", "radial array 80");

    [Fact]
    public void AnArrayWhoseCircleIsNotAboutAnAxisIsRefused() =>
        AssertRefused(Radial(array => array with { Circle = array.Circle with { YAxis = [0, 0.6, 0.8] } }), "unsupported-construct", "radial array 80");

    [Fact]
    public void AnArrayThatIsOffsetIsRefused() =>
        AssertRefused(Radial(array => array with { Offset = [0, 0, 0.5] }), "unsupported-construct", "radial array 80");

    // The radius the file draws is the one the dimension holds, and one dimension holds it.
    [Fact]
    public void ADimensionThatSaysAnotherRadiusIsRefused() =>
        AssertRefused(Radial(radius: new FamilyRadialDimension(Dimension, new(ArrayId, 6, -1), Radius, 2.5, 12, FamilyRules.UnlockedSegmentFlag, false, 0)),
            "unrecognized-reference", "value of dimension 84");

    [Fact]
    public void ADimensionOfAnotherPartOfTheArrayIsRefused() =>
        AssertRefused(Radial(radius: new FamilyRadialDimension(Dimension, new(ArrayId, 5, -1), Radius, 2, 12, FamilyRules.UnlockedSegmentFlag, false, 0)),
            "unrecognized-reference", "reference of 84");

    // Another dimension that names a member would move it by another way than the radius.
    [Fact]
    public void ADimensionThatNamesAMemberOfTheArrayIsRefused()
    {
        var records = Radial();
        AssertRefused(records with
        {
            Dimensions = [.. records.Dimensions, SyntheticFamily.Alignment(65, 0, (3, 0, -1), (Members[1], 1, -1))],
        }, "unrecognized-reference", "dimensions of radial array 80");
    }

    // The same array mirrored: the circle is read the other way round (its normal is -Z), so that a positive angle turns clockwise
    // seen from above. Members the turn puts the way the circle's own direction says are read, and the same members the other way
    // are not, whichever way round the relation is written.
    [Fact]
    public void AMirroredCircleTurnsTheMembersTheOtherWay()
    {
        FamilyRadialArrayRecord Mirrored(FamilyRadialArrayRecord array) => array with { Circle = array.Circle with { YAxis = [0, -1, 0] } };

        var model = Built(Radial(Mirrored, origins: [[2, 0, 2], [0, -2, 2], [-2, 0, 2]]));
        var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [Radius] = 3, [Count] = 3, [100] = 3, [101] = 2 });
        Assert.Null(solution.Refusal);
        Assert.Equal([[3d, 0, 2], [0, -3, 2], [-3, 0, 2]], Members.Select(member => Origin(model, solution.Positions!, member)));
        AssertRefused(Radial(Mirrored), "unsupported-construct", "radial array 80");
    }

    // Members that turn with the array keep their basis turned by the stored angle; a member that keeps the first one's basis in
    // an array that turns them (or the reverse) is not the turn of the first.
    [Fact]
    public void ABasisThatDoesNotFollowTheTurnIsRefused()
    {
        double[][] Quarter = [[0, 1, 0], [-1, 0, 0], [0, 0, 1]], Half = [[-1, 0, 0], [0, -1, 0], [0, 0, 1]];
        var turning = Radial(array => array with { TurnsMembers = true });
        var turned = turning with
        {
            Instances = [turning.Instances![0], turning.Instances![1] with { Basis = Quarter }, turning.Instances![2] with { Basis = Half }],
        };
        Assert.NotNull(Built(turned));
        AssertRefused(turning, "unsupported-construct", "radial array 80");
        AssertRefused(Radial() with { Instances = turned.Instances }, "unsupported-construct", "radial array 80");
    }
}
