using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests.Families;

// Which number of an instance the planes of the host may stretch (FamilyHeldPlaces.FlexOf): a plane of the host held on the top of
// the cylinder follows the height, which nothing gives the instance.
public partial class FamilyTypeProgramTests
{
    private const long Spare = 900;

    private static readonly WideBlockWalker FormulaWalker = new(new SchemaDocument
    {
        Classes = [.. new[] { "ParameterExpression", "NumberConstantExpression", "StringConstantExpression", "ParenExpression",
                "UnaryOperatorExpression", "BinaryOperatorExpression", "FunctionExpression", "SomethingElse" }
            .Select((name, index) => new SchemaClass(index + 1, name, 0, 1, [], []))],
    }, (_, _) => null, []);

    // The expression "parameter * 0.5": the slot of its root.
    private static int HalfOf(WideBlockWalker.Walk walk, long parameter)
    {
        int Slot(int kind)
        {
            walk.Queue.Add(kind);
            return walk.Queue.Count - 1;
        }
        void Integer(string key, long value, int slot) =>
            walk.Captures.Add(new(key, WideBlockWalker.CaptureKind.Integer, value, 0, null, false, slot, "x", key));
        void Child(string key, int slot, int child) =>
            walk.Captures.Add(new(key, WideBlockWalker.CaptureKind.PointerClass, walk.Queue[child], 0, null, false, slot, "x", key, QueuePosition: child));
        int root = Slot(6), left = Slot(1), right = Slot(2);
        Integer("BinaryOperatorExpression.m_binaryOperator", 3, root);
        Integer("formula-reference", parameter, left);
        Child("BinaryOperatorExpression.m_pLeftSubexpression", root, left);
        walk.Captures.Add(new("NumberConstantExpression.m_value", WideBlockWalker.CaptureKind.Real, 0, 0.5, null, false, right,
            "NumberConstantExpression", "m_value"));
        walk.Captures.Add(new("NumberConstantExpression.m_specTypeId", WideBlockWalker.CaptureKind.Text, 0, 0, "autodesk.spec.aec:number-2.0.0",
            false, right, "NumberConstantExpression", "m_specTypeId"));
        Child("BinaryOperatorExpression.m_pRightSubexpression", root, right);
        return root;
    }

    // The cylinder of the loaded family, 2 high, with a plane of the host on its top. The radius is given by the host, or follows the
    // height by a formula (radiusByFormula); a spare number follows it by a formula nothing reads (spare); a plane of the loaded
    // family itself is held by the height (held); a symbol of the host holds the height as a number of its type (typed).
    private static (FamilyHeldPlaces.HeldCalc Calc, FamilyRecords Host, Dictionary<long, double> Saved, double[] Stored) Stretchable(
        bool radiusByFormula = false, bool spare = false, bool held = false, bool typed = false, bool freeRadius = false, double height = 2)
    {
        var loaded = Revolved();
        var walk = new WideBlockWalker.Walk();
        var rows = new Dictionary<long, FamilyFormulas.Row>
        {
            [SyntheticSweep.Width] = new(SyntheticSweep.Width, StorageType.Double, radiusByFormula ? HalfOf(walk, SyntheticSweep.Height) : null,
                false, new(1)),
            [SyntheticSweep.Height] = new(SyntheticSweep.Height, StorageType.Double, null, false, new(2)),
        };
        if (spare) rows[Spare] = new(Spare, StorageType.Double, HalfOf(walk, SyntheticSweep.Height), false, new(1));
        var host = SyntheticFamily.Leaf() with
        {
            Associations = radiusByFormula || freeRadius ? [] : [new(Standing, OfTheInstanceRadius, HostRadius)],
            Symbols = [new FamilySymbolRecord(NestedSymbol, 999, [], new Dictionary<int, FamilyLocalPlane>())
            {
                Values = typed ? new Dictionary<long, double> { [OfTheInstanceHeight] = 2 } : new Dictionary<long, double>(),
            }],
        };
        var shape = new NestedShape
        {
            Link = new(999, 1, 5, new Dictionary<long, long>
            {
                [OfTheInstanceRadius] = SyntheticSweep.Width, [OfTheInstanceHeight] = SyntheticSweep.Height,
            }),
            Model = held ? loaded with { HeldPlanes = [new FamilyHeldPlane(77, [SyntheticSweep.Height], "plane")] } : loaded,
            Formulas = new FamilyFormulas(FormulaWalker, walk, rows, []),
            TypeValues = new Dictionary<long, double> { [SyntheticSweep.Width] = 1, [SyntheticSweep.Height] = height },
        };
        var placement = new FamilyPlacement(Standing, NestedSymbol, NestedSymbol, [0, 1, 2], Identity, null);
        double[] stored = [1.5, 0.25, 2];
        var saved = new Dictionary<long, double> { [HostRadius] = 1 };
        // The place of the loaded family that follows the height by one for one.
        var (plain, _) = FamilyNested.Solve(shape, placement, host, saved, stored);
        var (longer, _) = FamilyNested.Solve(shape, placement with { Flex = new(SyntheticSweep.Height, 3) }, host, saved, [.. stored, 1]);
        int follows = Enumerable.Range(0, plain!.Positions.Length).First(i => Math.Abs(longer!.Positions[i] - plain.Positions[i] - 1) < 1e-9);
        var offset = new FamilyHeldOffset(0, 2, plain.Positions[follows], 0);
        var calc = new FamilyHeldPlaces.HeldCalc(new FamilyHeldPlane(Standing, [], "face") { Offsets = [offset] }, placement, shape,
            [new(follows, plain.Positions[follows], 1)], [800], [follows]);
        return (calc, host, saved, stored);
    }

    // A number of the type that a formula carries on is stretched alone, as Revit was seen to do it.
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    public void ALengthNothingGivesIsTheOneThePlanesStretch(bool radiusByFormula, bool spare, bool typed)
    {
        var (calc, host, saved, stored) = Stretchable(radiusByFormula, spare, typed: typed);

        var flex = FamilyHeldPlaces.FlexOf(calc, host, saved, stored);

        Assert.Equal(SyntheticSweep.Height, flex?.Parameter);
        Assert.Equal([1.0], flex?.Slopes);
    }

    // The page adds the stretch to the number alone. What follows the number in the loaded family and shapes it (the radius by a
    // formula of the height, a plane the loaded family holds by it) would be drawn as it was: no stretch then.
    [Theory]
    [InlineData("formula")]
    [InlineData("plane")]
    public void ANumberWhoseFollowersShapeTheInstanceIsNotStretched(string why)
    {
        var (calc, host, saved, stored) = Stretchable(radiusByFormula: why == "formula", held: why == "plane");

        Assert.Null(FamilyHeldPlaces.FlexOf(calc, host, saved, stored));
    }

    // A hold that follows no number of the loaded family has none to stretch.
    [Fact]
    public void AHoldThatNoNumberMovesHasNoStretch()
    {
        var (calc, host, saved, stored) = Stretchable();
        var (plain, _) = FamilyNested.Solve(calc.Shape, calc.Placement, host, saved, stored);
        var (longer, _) = FamilyNested.Solve(calc.Shape, calc.Placement with { Flex = new(SyntheticSweep.Height, 3) }, host, saved, [.. stored, 1]);
        int stays = Enumerable.Range(0, plain!.Positions.Length).First(i => Math.Abs(longer!.Positions[i] - plain.Positions[i]) < 1e-9);

        Assert.Null(FamilyHeldPlaces.FlexOf(calc with { Sources = [new(stays, plain.Positions[stays], 1)] }, host, saved, stored));
    }

    // Two numbers that nothing gives and that the planes follow are two stretches: which of them the relations ask for is not told.
    [Fact]
    public void TwoLengthsThatThePlanesFollowGiveNoStretch()
    {
        var (calc, host, saved, stored) = Stretchable(freeRadius: true);
        var (plain, _) = FamilyNested.Solve(calc.Shape, calc.Placement, host, saved, stored);
        var (wider, _) = FamilyNested.Solve(calc.Shape, calc.Placement with { Flex = new(SyntheticSweep.Width, 3) }, host, saved, [.. stored, 1]);
        int follows = Enumerable.Range(0, plain!.Positions.Length).First(i => Math.Abs(wider!.Positions[i] - plain.Positions[i]) > 1e-9);
        var both = calc with
        {
            Held = calc.Held with { Offsets = [.. calc.Held.Offsets, new(1, 2, plain.Positions[follows], 1)] },
            Sources = [.. calc.Sources, new(follows, plain.Positions[follows], 1)],
            Ids = [.. calc.Ids, 801],
        };

        Assert.Equal(SyntheticSweep.Height, FamilyHeldPlaces.FlexOf(calc, host, saved, stored)?.Parameter);
        Assert.Null(FamilyHeldPlaces.FlexOf(both, host, saved, stored));
    }

    // The probes stretch the number by a quarter foot either way: a number the shorter stretch would take through zero is not
    // known to be followed in a line, and is not stretched.
    [Fact]
    public void ALengthTheFarProbeWouldTakeThroughZeroIsNotStretched()
    {
        var (calc, host, saved, stored) = Stretchable(height: 0.2);

        Assert.Null(FamilyHeldPlaces.FlexOf(calc, host, saved, stored));
    }

    // Two instances in a row between two planes the type places: how far each stretches is not told by the relations, and which of
    // the two the other relations let go is the order of the weak ones. Revit's choice is not known, so the type is refused.
    [Fact]
    public void TwoStretchesThatTheRelationsOnlyAddUpAreRefused()
    {
        FamilyEquation Gap(int far, int near, int stretch, int source) =>
            new([new(far, 1), new(near, -1), new(stretch, -1)], null, 1, 1, source);
        FamilyEquation Keep(int stretch, int source) => new([new(stretch, 1)], null, 1, 0, source, IsWeak: true);
        // Planes 0 and 2 are the type's, 1 is between the instances, 3 and 4 are their stretches.
        FamilyVariable[] variables = [new(0, true), new(1, false), new(2.5, true), new(0, false), new(0, false)];
        var model = new FamilyModel(variables, [Gap(1, 0, 3, 10), Gap(2, 1, 4, 11), Keep(3, 80), Keep(4, 81)], [])
        {
            Placements =
            [
                new FamilyPlacement(80, NestedSymbol, NestedSymbol, [0, 0, 0], Identity, null) { Flex = new(101, 3) },
                new FamilyPlacement(81, NestedSymbol, NestedSymbol, [0, 0, 0], Identity, null) { Flex = new(101, 4) },
            ],
        };

        Assert.Equal("inconsistent", FamilySolver.Solve(model, new Dictionary<long, double>()).Refusal?.Code);
    }

    // A side that wishes to stay level and an instance that wishes to keep its length: where the other relations give one end of the
    // side a place its other end has not, either the side turns or the instance is stretched. Which one gives way is not known (the
    // wish of the side alone gives way where nothing is stretched), so the type is refused where an instance may be stretched.
    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "inconsistent")]
    public void ASideThatTurnsWhereAnInstanceMayBeStretchedIsRefused(bool stretchable, string? refusal)
    {
        // 0 is a plane that stays, 7 and 8 are the ends of the side, 9 the stretch: the first end is placed, the second stands 2
        // beyond the plane and the stretch.
        var model = new FamilyModel([new(0, true), .. Enumerable.Repeat(new FamilyVariable(0, true), 6), .. Enumerable.Repeat(new FamilyVariable(0, false), 3)],
        [
            new([new(7, 1), new(0, -1)], null, 1, 1, 40),
            new([new(8, 1), new(0, -1), new(9, -1)], null, 1, 2, 41),
            new([new(9, 1)], null, 1, 0, 80, IsWeak: true),
            new([new(8, 1), new(7, -1)], null, 1, 0, 42, IsWeak: true, Level: true),
        ], [])
        {
            Placements = stretchable ? [new FamilyPlacement(80, NestedSymbol, NestedSymbol, [0, 0, 0], Identity, null) { Flex = new(101, 9) }] : [],
        };

        var solution = FamilySolver.Solve(model, new Dictionary<long, double>(), asked: [7, 8]);

        Assert.Equal(refusal, solution.Refusal?.Code);
    }

    // A void of the loaded family is as wide as the number the type gives it, and the stretch of the planes of the host: the page
    // adds it as C# does.
    [SkippableFact]
    public void AVoidThatThePlanesOfTheHostStretchIsComputedAsInCSharp()
    {
        var document = CutterWorld.Document(new CutterOptions(), CutterWorld.Type(3), CutterWorld.Type(2));
        double Volume() => ClosedSolid.Volume(CutterWorld.Drawn(ElementMeshes.ComputeFamilyType(document, 1, smooth: true)));
        double before = Volume();
        var prepared = document.RawData.Family!.Prepared!;
        var model = prepared.Model!;
        int stretch = model.Variables.Count;
        var cutter = model.Placements.Single();
        document.RawData.Family.Prepared = prepared with
        {
            Model = model with
            {
                Variables = [.. model.Variables, new FamilyVariable(0, false)],
                Equations = [.. model.Equations, new FamilyEquation([new(stretch, 1)], null, 1, 0.4, cutter.ElementId)],
                Placements = [cutter with { Flex = new(CutterWorld.Width, stretch) }],
            },
        };

        var codes = AssertSameCut(document);

        Assert.Equal(["", ""], codes);
        // The slot is 0.4 wider about its centre, which stands at the edge of the plate: 0.2 by 0.75 by 1.5 more of it is gone.
        Assert.Equal(before - 0.225, Volume(), 9);
    }

    // The page refuses that type as C# does.
    [SkippableFact]
    public void ASideThatTurnsWhereAnInstanceMayBeStretchedIsRefusedAsInCSharp()
    {
        var (prepared, host) = StandIn(Revolved(), Identity, SavedRevolved,
            new Dictionary<long, double> { [SyntheticSweep.Width] = 1, [SyntheticSweep.Height] = 2 }, stretch: 0.5);
        // The numbers 3 (the stretch) and 4 and 5 (the ends of a side) are free: the first end is placed, the second stands 2 beyond
        // the stretch, and the side wishes to stay level.
        var model = prepared.Model! with
        {
            Variables = [.. prepared.Model!.Variables.Take(3), new(0.5, false), new(1, false), new(2.5, false)],
            Equations =
            [
                new([new(4, 1)], null, 1, 1, Standing),
                new([new(5, 1), new(3, -1)], null, 1, 2, Standing),
                new([new(3, 1)], null, 1, 0, Standing, IsWeak: true),
                new([new(5, 1), new(4, -1)], null, 1, 0, Standing, IsWeak: true, Level: true),
            ],
        };

        var codes = AssertSameNested(prepared with { Model = model }, host, Type(1, 2), Type(1.4, 2));

        Assert.Equal(["inconsistent", "inconsistent"], codes);
    }

    // A stretch that takes the length through zero or beyond it draws no instance Revit would: the loaded family is refused.
    [Theory]
    [InlineData(-2.0)]
    [InlineData(-2.5)]
    public void AStretchThatTakesTheLengthToZeroOrBelowIsRefused(double stretch)
    {
        var (calc, host, saved, stored) = Stretchable();

        var (solution, _) = FamilyNested.Solve(calc.Shape, calc.Placement with { Flex = new(SyntheticSweep.Height, 3) }, host, saved,
            [.. stored, stretch]);

        Assert.Null(solution);
    }
}
