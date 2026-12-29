using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>An instance of a loaded family that no type shows (its visibility parameter is a no in every type) is none of the shape:
/// the relations that only place it are left out, and what they name besides it has to stand without them.</summary>
public class FamilyHiddenInstanceTests
{
    private const int Instance = 60, SymbolId = 61, Visible = 90, Slant = 62, Turn = 63, Line = 70, Sketch = 71;
    private static readonly double[][] Identity = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];
    private static readonly double[] Diagonal = [Math.Sqrt(0.5), Math.Sqrt(0.5), 0];

    private static FamilyInstanceRecord Placed(int host = -1, bool pinned = false) =>
        new(Instance, SymbolId, SymbolId, [0, 0, 0], Identity, host, null, null, true) { Pinned = pinned };

    private static FamilyDimensionRecord Slanted(params (int, int, int)[] references) =>
        SyntheticFamily.Linear(Slant, 0, 12, references, [FamilyRules.UnlockedSegmentFlag], [-1], [0]) with { Axis = Diagonal };

    private static FamilyAngularDimension Turned(params FamilyReference[] references) =>
        new(Turn, references, -1, 1, 12, FamilyRules.UnlockedSegmentFlag, false);

    private static FamilyRecords Hidden(FamilyInstanceRecord? instance = null, bool slanted = true, bool angled = true,
        Func<FamilyRecords, FamilyRecords>? change = null)
    {
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with
        {
            Instances = [instance ?? Placed()],
            Symbols = [new FamilySymbolRecord(SymbolId, 999, [], new Dictionary<int, FamilyLocalPlane> { [1] = new([0, 0, 0], [1, 0, 0]) })],
            Dimensions = [.. leaf.Dimensions, .. slanted ? new[] { Slanted((1, 0, -1), (Instance, 1, 0)) } : []],
            AngularDimensions = angled ? [Turned(new(1, 0, -1), new(Instance, 1, -1))] : [],
        };
        return change == null ? records : change(records);
    }

    private static (FamilyRecords Records, HashSet<int> Hidden) Hide(FamilyRecords records) =>
        FamilyEmptyContent.HideInstances(records, [Instance]);

    [Fact]
    public void ARelationOfAnInstanceNoTypeShowsThatNothingElseReadsIsLeftOut()
    {
        var (records, hidden) = Hide(Hidden());

        Assert.Equal([Instance], hidden);
        Assert.DoesNotContain(records.Dimensions, d => d.Id == Slant);
        Assert.Empty(records.AngularDimensions!);
        Assert.False(records.Instances![0].Shown);
        // What the relations name besides the instance is kept to be proven placed.
        Assert.Equal([Slant, Turn], records.LeftOut.Select(left => left.Relation).Order());
    }

    [Theory]
    [InlineData("pinned")]
    [InlineData("hosted")]
    [InlineData("axis")]
    [InlineData("stood-on")]
    [InlineData("segments")]
    [InlineData("flags")]
    public void AnInstanceThatSomethingElseStandsOnOrAReaderPlacesIsKept(string case_)
    {
        var records = case_ switch
        {
            "pinned" => Hidden(Placed(pinned: true)),
            "hosted" => Hidden(Placed(host: 7)),
            // a length along an axis is placed by the readers of instances
            "axis" => Hidden(change: r => r with { Dimensions = [.. r.Dimensions.Select(d => d.Id == Slant ? d with { Axis = [1, 0, 0] } : d)] }),
            "stood-on" => Hidden(change: r => r with { Instances = [.. r.Instances!, Placed(host: Instance) with { Id = 64 }] }),
            "segments" => Hidden(change: r => r with { Dimensions = [.. r.Dimensions.Select(d => d.Id == Slant ? d with { ParameterIds = [] } : d)] }),
            _ => Hidden(change: r => r with { AngularDimensions = [r.AngularDimensions![0] with { SegmentFlags = 0x55 }] }),
        };

        var (kept, hidden) = Hide(records);

        Assert.Empty(hidden);
        Assert.Same(records, kept);
    }

    [Fact]
    public void ARelationOfTheInstanceToSomethingElseThatItDoesNotNameKeepsTheInstance()
    {
        var (_, hidden) = Hide(Hidden(change: r => r with { Referrers = [.. r.Referrers, new(65, "Alignment", "Alignment.m_ref", Instance)] }));

        Assert.Empty(hidden);
    }

    private static RvtFamilyType Type(double visible) =>
        new("t", [new Parameter(new Definition { Id = Visible }) { Id = Visible, StorageType = StorageType.Integer, Value = (int)visible }]);

    private static FamilyRecords Bound(FamilyRecords records) =>
        records with { Associations = [new(Instance, (long)BuiltInParameter.IS_VISIBLE_PARAM, Visible)] };

    [Theory]
    // a no in every type; one type shows it; the same parameter of two instances is no matter
    [InlineData(0, 0, true)]
    [InlineData(0, 1, false)]
    [InlineData(1, 1, false)]
    public void AnInstanceIsNeverShownWhenItsParameterIsANoInEveryType(double first, double second, bool never)
    {
        var records = Bound(Hidden());
        var types = new RvtFamilyTypes(0, [Type(first), Type(second)]);

        Assert.Equal(never, FamilyEmptyContent.NeverShown(records, types, []).Contains(Instance));
    }

    // The family that holds a loaded one can hand it a value for the parameter that shows the instance: its own types do not say.
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void AnInstanceOfALoadedFamilyIsNotNeverShownByItsOwnTypes(int depth, bool never) =>
        Assert.Equal(never, FamilyEmptyContent.NeverShown(Bound(Hidden()), new RvtFamilyTypes(0, [Type(0)]), [], depth).Contains(Instance));

    [Fact]
    public void AnInstanceThatCutsAFormOrWhoseParameterAnyTypeLacksIsNotNeverShown()
    {
        var records = Bound(Hidden());

        Assert.Empty(FamilyEmptyContent.NeverShown(records, new RvtFamilyTypes(0, [Type(0)]), [Instance]));
        Assert.Empty(FamilyEmptyContent.NeverShown(records, new RvtFamilyTypes(0, [Type(0), new RvtFamilyType("none", [])]), []));
        Assert.Empty(FamilyEmptyContent.NeverShown(Hidden(), new RvtFamilyTypes(0, [Type(0)]), []));
    }

    // The line with nothing that places it, apart from the instance.
    private static FamilyRecords WithLine(FamilyRecords records, int sketch = Sketch) => records with
    {
        Lines = [.. records.Lines, new(Line, sketch, true, [0, 0, 0], [0.5, 0.5, 0])],
        Constraints = [.. records.Constraints, new(sketch, "VarSketchPPConstrObj")],
        SketchPlanes = new Dictionary<int, FamilySketchPlane>(records.SketchPlanes ?? new Dictionary<int, FamilySketchPlane>())
            { [sketch] = new([0, 0, 1], new(7, -1, -1)) },
        Referrers = [.. records.Referrers, new(sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Line)],
    };

    [Fact]
    public void WhatTheRelationsOfTheHiddenInstanceNameMustStandWithoutThem()
    {
        // Planes that stay stand; a line only the relations of the instance place does not.
        var (stays, _) = Hide(Hidden());
        Assert.Null(FamilyModelBuilder.Build(stays).Refusal);

        var (loose, _) = Hide(WithLine(Hidden(slanted: false, angled: false, change: r => r with
        {
            AngularDimensions = [Turned(new(Line, 0, -1), new(Instance, 1, -1))],
        })));
        var (model, refusal) = FamilyModelBuilder.Build(loose);

        Assert.Null(model);
        Assert.Contains($"reference of {Turn}", refusal!.Detail);
    }

    // The reference line of a press bend: the instance is aligned to it. The sketch of the line places it where it holds a length (the
    // corner two pinned planes cross, the direction a label gives), and then the instance only follows it.
    private static FamilyRecords AlignedToTheReferenceLine(bool length)
    {
        var press = FamilyPressBendTests.Records();
        const int Reference = FamilyPressBendTests.Reference, Measure = 175, Pressed = 260, PressedSymbol = 261, Relation = 262;
        double[] along = [Math.Sin(0.6), 0, Math.Cos(0.6)];
        return press with
        {
            Instances = [new FamilyInstanceRecord(Pressed, PressedSymbol, PressedSymbol, [0, 0, 0], Identity, -1, null, null, true)],
            Symbols = [new FamilySymbolRecord(PressedSymbol, 999, [], new Dictionary<int, FamilyLocalPlane> { [1] = new([0, 0, 0], [1, 0, 0]) })],
            Dimensions =
            [
                .. press.Dimensions, Slanted((Reference, 0, -1), (Pressed, 1, 0)) with { Id = Relation },
                .. length ? new[]
                {
                    SyntheticFamily.Linear(Measure, 0, 12, [(Reference, 0, 0), (Reference, 0, 1)], [FamilyRules.UnlockedSegmentFlag],
                        [FamilyPressBendTests.LengthLabel], [1]) with { Axis = along },
                } : [],
            ],
            Referrers =
            [
                .. press.Referrers, new(Relation, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Pressed), new(Relation, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Reference),
                .. length ? new FamilyReferrer[] { new(Measure, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", Reference) } : [],
            ],
        };
    }

    [Fact]
    public void AReferenceLineThatItsSketchPlacesStandsWithoutTheRelationsOfTheInstance()
    {
        var (records, hidden) = FamilyEmptyContent.HideInstances(AlignedToTheReferenceLine(length: true), [260]);

        Assert.Equal([260], hidden);
        Assert.Null(FamilyModelBuilder.Build(records).Refusal);
    }

    [Fact]
    public void AReferenceLineThatItsSketchLeavesFreeIsNotPlacedWithoutThem()
    {
        var (records, hidden) = FamilyEmptyContent.HideInstances(AlignedToTheReferenceLine(length: false), [260]);
        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Equal([260], hidden);
        Assert.Null(model);
        Assert.Contains("reference of 262", refusal!.Detail);
    }
}
