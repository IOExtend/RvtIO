using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A guide triangle in a reference sketch that no form uses, as a family template draws it under a grille: its apex is
/// aligned to a plane that a label moves and to the centre plane, its base is as wide as a label says, equally far from the
/// centre, and both sides are held at 60 degrees to the plane. Its angles are the only relations that name its sloping sides, so
/// the sketch has to be read for the family to be read at all; it is solved with the rest and a type it does not hold is
/// refused.</summary>
public class FamilyGuideSketchTests
{
    private const int Sketch = 90, Base = 91, Left = 92, Right = 93, Moving = 9;
    internal const long Offset = 102, GuideWidth = 104;
    private const double HalfWidth = 0.5;
    private static readonly double Rise = HalfWidth * Math.Tan(Math.PI / 3);

    /// <summary>The leaf with a plane (<see cref="Moving"/>) <see cref="Offset"/> beyond its back plane, and on the level a guide
    /// triangle: <see cref="Left"/> runs from the left end of the base up to the apex on that plane and the centre plane,
    /// <see cref="Right"/> down from the apex to the right end, the base closes it. <paramref name="second"/> is the angle the
    /// right side is held at, the left one is held at 60 degrees.</summary>
    internal static FamilyRecords WithGuide(double? second = null)
    {
        var leaf = SyntheticFamily.Leaf();
        double apex = 2, base_ = apex - Rise;
        return leaf with
        {
            Planes = [.. leaf.Planes, new(Moving, "RefPlane", 12, [0, apex, 0], [0, 1, 0])],
            Lines =
            [
                .. leaf.Lines,
                new(Base, Sketch, true, [HalfWidth, base_, 0], [-HalfWidth, base_, 0]),
                new(Left, Sketch, true, [-HalfWidth, base_, 0], [0, apex, 0]),
                new(Right, Sketch, true, [0, apex, 0], [HalfWidth, base_, 0]),
            ],
            Joints = [.. leaf.Joints, new(Base, 1, Left, 0), new(Left, 1, Right, 0), new(Right, 1, Base, 0)],
            Constraints = [.. leaf.Constraints, new(Sketch, "VarSketchPPConstrObj")],
            Dimensions =
            [
                .. leaf.Dimensions,
                SyntheticFamily.Linear(80, 1, 8, [(6, 0, -1), (Moving, 0, -1)], [0], [Offset], [apex - 0.5]),
                SyntheticFamily.Alignment(81, 1, (Moving, 0, -1), (Right, 0, 0)),
                SyntheticFamily.Alignment(82, 0, (1, 0, -1), (Right, 0, 0)),
                SyntheticFamily.Linear(83, 0, 140, [(Left, 0, 0), (1, 0, -1), (Right, 0, 1)], [2, 2], [-1, -1], [HalfWidth, HalfWidth]),
                SyntheticFamily.Linear(84, 0, 12, [(Left, 0, 0), (Right, 0, 1)], [0], [GuideWidth], [2 * HalfWidth]),
            ],
            AngularDimensions =
            [
                new(85, [new(Moving, 0, -1), new(Left, 0, -1)], -1, Math.PI / 3, 12, FamilyRules.LockedSegmentFlag, false),
                new(86, [new(Right, 0, -1), new(Moving, 0, -1)], -1, second ?? Math.PI / 3, 12, FamilyRules.LockedSegmentFlag, false),
            ],
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [Sketch] = new([0, 0, 1], new(7, -1, -1)) },
            Referrers =
            [
                .. leaf.Referrers,
                new(80, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", Moving),
                new(81, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Moving), new(81, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Right),
                new(82, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Right),
                new(83, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", Left), new(83, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", Right),
                new(84, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", Left), new(84, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", Right),
                new(85, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Moving), new(85, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Left),
                new(86, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Moving), new(86, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Right),
                new(Base, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", Left),
                new(Left, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", Right),
                new(Right, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", Base),
                new(Sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Base),
                new(Sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Left),
                new(Sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Right),
            ],
        };
    }

    private static FamilySolution Solve(FamilyRecords records, double offset = 1.5, double width = 1)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        return FamilySolver.Solve(model!, new Dictionary<long, double>
            { [FamilyReferenceSketchSlantTests.Width] = 3, [FamilyReferenceSketchSlantTests.Height] = 2, [Offset] = offset, [GuideWidth] = width });
    }

    // The sides of the triangle hang from the plane a label moves and are as wide as another label says: whatever the types give
    // them, the sketch is met by the places of its ends, and it places nothing of the box.
    [Theory]
    [InlineData(1.5, 1)]
    [InlineData(2.5, 1)]
    [InlineData(1.5, 1.8)]
    [InlineData(0.75, 0.4)]
    public void AGuideTriangleIsSolvedInEveryType(double offset, double width) => Assert.Null(Solve(WithGuide(), offset, width).Refusal);

    // The apex hangs from the moving plane and the angles are kept, so a wider base stands lower: none of it reaches the box.
    [Fact]
    public void TheGuideTrianglePlacesNothingOfTheBox()
    {
        List<(double X, double Y)> Corners(double offset, double width)
        {
            var records = WithGuide();
            var (model, _) = FamilyModelBuilder.Build(records);
            var solution = Solve(records, offset, width);
            Assert.Null(solution.Refusal);
            return [.. Assert.Single(model!.Extrusions).Loops[0].Select(v => (solution.Positions![v.X], solution.Positions[v.Y]))];
        }

        Assert.Equal([(-1.5, -0.5), (1.5, -0.5), (1.5, 0.5), (-1.5, 0.5)], Corners(1.5, 1));
        Assert.Equal(Corners(1.5, 1), Corners(2.5, 1.8));
    }

    // The angle of a side is stored with the rounding of its own computation: two sides of one triangle at 60 degrees come
    // a few bits apart, and exact elimination must not take the second relation they make for one more.
    [Theory]
    [InlineData(0)]
    [InlineData(4e-15)]
    [InlineData(-9e-15)]
    [InlineData(2.3e-14)]
    public void TwoSidesAtTheSameAngleABitApartAreSolvedAsTheSame(double noise) =>
        Assert.Null(Solve(WithGuide(Math.PI / 3 + noise)).Refusal);

    // Without the angles that the file draws, the sides are no places anything holds, as before: the angle to the moving plane is
    // not read as one that moves nothing.
    [Fact]
    public void AnAngleAwayFromTheOneTheFileDrawsIsRefused()
    {
        var (model, refusal) = FamilyModelBuilder.Build(WithGuide(Math.PI / 3 + 0.2));

        Assert.Null(model);
        Assert.Equal("unrecognized-reference", refusal!.Code);
        // The reason is the one of the first pass, which stops at the first angle of the sketch.
        Assert.Contains("AngularDim 85", refusal.Detail);
    }

    // An angle with a flag that was not checked against Revit holds nothing of the sides.
    [Fact]
    public void AnAngleOfUnknownFlagsIsRefused()
    {
        var records = WithGuide();
        records = records with { AngularDimensions = [records.AngularDimensions![0], records.AngularDimensions[1] with { Flags = 99 }] };

        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(model);
        Assert.Equal("unrecognized-reference", refusal!.Code);
    }

    /// <summary>The guide whose base is held by a second length, labelled with <see cref="Offset"/>, as wide as the first.</summary>
    internal static FamilyRecords WithConflictingWidth()
    {
        var records = WithGuide();
        return records with
        {
            Dimensions =
            [
                .. records.Dimensions,
                SyntheticFamily.Linear(87, 0, 12, [(Left, 0, 0), (Right, 0, 1)], [0], [Offset], [2 * HalfWidth]),
            ],
            Referrers =
            [
                .. records.Referrers,
                new(87, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", Left), new(87, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", Right),
            ],
        };
    }

    /// <summary>The leaf whose width only a guide line gives: it runs at 60 degrees from the crossing of the centre planes to the
    /// right plane and the plane <see cref="Moving"/>, which stands a locked foot before one that <see cref="Offset"/> places.</summary>
    private static FamilyRecords WithPlacingGuide(double beyond = 0)
    {
        const int label = 11, past = 13;
        var leaf = SyntheticFamily.Leaf();
        // The guide ends on the right plane, or on a plane that a locked length holds beyond it.
        double end = 1.5 + beyond, rise = end * Math.Tan(Math.PI / 3);
        int right = beyond == 0 ? 3 : past;
        return leaf with
        {
            Planes =
            [
                .. leaf.Planes, new(Moving, "RefPlane", 12, [0, rise, 0], [0, 1, 0]), new(label, "RefPlane", 12, [0, rise + 1, 0], [0, 1, 0]),
                .. beyond == 0 ? Array.Empty<FamilyPlaneRecord>() : [new(past, "RefPlane", 12, [end, 0, 0], [1, 0, 0])],
            ],
            Lines = [.. leaf.Lines, new(Left, Sketch, true, [0, 0, 0], [end, rise, 0])],
            Constraints = [.. leaf.Constraints, new(Sketch, "VarSketchPPConstrObj")],
            Dimensions =
            [
                .. leaf.Dimensions.Where(dimension => dimension.Id != 21),
                SyntheticFamily.Linear(80, 1, 8, [(4, 0, -1), (label, 0, -1)], [0], [Offset], [rise + 1]),
                SyntheticFamily.Linear(81, 1, 12, [(Moving, 0, -1), (label, 0, -1)], [1], [-1], [1]),
                SyntheticFamily.Alignment(82, 0, (1, 0, -1), (Left, 0, 0)), SyntheticFamily.Alignment(83, 1, (4, 0, -1), (Left, 0, 0)),
                SyntheticFamily.Alignment(84, 0, (right, 0, -1), (Left, 0, 1)), SyntheticFamily.Alignment(86, 1, (Moving, 0, -1), (Left, 0, 1)),
                .. beyond == 0 ? Array.Empty<FamilyDimensionRecord>() : [SyntheticFamily.Linear(88, 0, 12, [(3, 0, -1), (past, 0, -1)], [1], [-1], [beyond])],
            ],
            AngularDimensions = [new(85, [new(4, 0, -1), new(Left, 0, -1)], -1, Math.PI / 3, 12, FamilyRules.LockedSegmentFlag, false)],
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [Sketch] = new([0, 0, 1], new(7, -1, -1)) },
            Referrers =
            [
                .. leaf.Referrers,
                .. new[] { 82, 83, 84, 86 }.Select(id => new FamilyReferrer(id, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Left)),
                new(85, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Left),
                new(Sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Left),
            ],
        };
    }

    /// <summary>That leaf with an unlocked width beside the guide line.</summary>
    internal static FamilyRecords WithAgreeingGuide()
    {
        var records = WithPlacingGuide();
        return records with { Dimensions = [.. records.Dimensions, SyntheticFamily.Linear(21, 0, 12, [(2, 0, -1), (3, 0, -1)], [0], [-1], [3])] };
    }

    private static void AssertNotRead(FamilyRecords records, bool loaded = false)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records, loaded);

        Assert.Null(model);
        Assert.Contains("AngularDim 85", refusal!.Detail);
    }

    // The slope holds as well for a line turned over, and nothing shows what Revit does with such a type: a guide line that
    // alone gives the box its width is not read.
    [Fact]
    public void AGuideLineThatPlacesAFormIsNotRead() => AssertNotRead(WithPlacingGuide());

    // Without the width the box has places nothing gives, and they stay as stored. The guide triangle is tied to none of them,
    // so it cannot be what places them.
    [Fact]
    public void AGuideTiedToNoFreePlaceOfAFormLeavesItAsStored()
    {
        var records = WithGuide();
        records = records with { Dimensions = [.. records.Dimensions.Where(dimension => dimension.Id != 21)] };

        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        var values = new Dictionary<long, double>
            { [FamilyReferenceSketchSlantTests.Width] = 3, [FamilyReferenceSketchSlantTests.Height] = 2, [Offset] = 2.5, [GuideWidth] = 1.8 };
        var solution = FamilySolver.Solve(model!, values, keepStored: true);
        Assert.Null(solution.Refusal);
        Assert.Equal([(-1.5, -0.5), (1.5, -0.5), (1.5, 0.5), (-1.5, 0.5)],
            Assert.Single(model!.Extrusions).Loops[0].Select(v => (solution.Positions![v.X], solution.Positions[v.Y])));
    }

    // A guide tied to a free place only through a relation to another free place may place that one as well.
    [Fact]
    public void AGuideTiedToAFreePlaceThroughARelationIsNotRead() => AssertNotRead(WithPlacingGuide(beyond: 1));

    // The guide names place 0. Place 1 is one a form or an instance uses, tied to it by a relation or by the end of an arc.
    [Theory]
    [InlineData("nothing", false)]
    [InlineData("instance", true)]
    [InlineData("end of an arc", true)]
    [InlineData("stand of an instance", true)]
    [InlineData("form kept as stored", true)]
    [InlineData("anchored place", false)]
    [InlineData("place a label gives", false)]
    public void AGuideReachesWhateverUsesAFreePlaceTiedToIt(string by, bool reached)
    {
        var instance = new FamilyPlacement(80, 81, 81, [1, 2, 2], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], null);
        var variables = new FamilyVariable[] { new(0, false), new(1, by == "anchored place"), new(2, true) };
        var tie = new FamilyEquation([new(0, 1), new(1, -1)], null, 1, -1, 70);
        var model = new FamilyModel(variables, [tie], [])
        {
            Guides = [new([new(0, 1)], null, 1, 0, 71)], Placements = [instance],
        };
        model = by switch
        {
            "nothing" => model with { Equations = [] },
            "end of an arc" => model with { Equations = [], ArcEnds = [new(0, 2, 1, 2, 2, null, 72)] },
            "stand of an instance" => model with
            {
                Placements = [instance with { Origin = [2, 2, 2], Turn = new(50, null, 0, null, 1, false, 0, 1, 1) { Fixed = [1] } }],
            },
            "form kept as stored" => model with
            {
                Placements = [], Stored = new Dictionary<int, FamilyStoredPlaces> { [51] = new([1], new("unsupported-construct", "curve 48")) },
            },
            "place a label gives" => model with { Equations = [tie, new([new(1, 1)], 100, 1, 0, 73)] },
            _ => model,
        };

        Assert.Equal(reached, FamilySolver.GuidesReachForms(model));
    }

    // Where an unlocked width gives the box its place, the guide line may only agree with it: it moves nothing, and a type in
    // which the two differ is refused.
    [Fact]
    public void AGuideLineOnlyAgreesWithWhatAnUnlockedDimensionPlaces()
    {
        var records = WithAgreeingGuide();
        double saved = 1.5 * Math.Tan(Math.PI / 3) + 1;

        Assert.Null(Solve(records, saved).Refusal);
        foreach (double offset in new[] { saved + 1, 1, 0.25 })
            Assert.Equal(("inconsistent", "85"), Solve(records, offset).Refusal is { } refusal ? (refusal.Code, refusal.Detail) : default);
    }

    // The front side of a box whose right side is an arc is where the arc starts, on its circle of an unlocked radius. A guide line
    // ends on that side, and in a type it would meet the circle on the other side of the centre: the side stays where the circle has
    // it, and the type is refused.
    [Fact]
    public void AGuideLineMovesNoEndOfAnArcAlongItsCircle()
    {
        const int low = 913, guide = 992;
        const double radius = 1.6;
        double back = radius * Math.Sin(Math.PI / 3), reach = Math.Sqrt(radius * radius - 0.25), slope = Math.Tan(Math.PI / 3);
        var bulged = SyntheticArcs.BulgedLeaf();
        FamilySketchLine Moved(int id, double[] from, double[] to) => bulged.Lines.Single(line => line.Id == id) with { Start = from, End = to };
        var arc = bulged.Lines.Single(line => line.Id == 42);
        var records = bulged with
        {
            Planes = [.. bulged.Planes.Where(plane => plane.ElementId is not (5 or 6)), new(6, "RefPlane", 12, [0, back, 0], [0, 1, 0]),
                new(low, "RefPlane", 12, [0, -0.5 - slope, 0], [0, 1, 0], Pinned: true)],
            Lines =
            [
                Moved(41, [-1.5, -0.5, 0], [reach, -0.5, 0]),
                SyntheticArcs.Arc(42, 40, [0, 0, 0], radius, -Math.Asin(0.5 / radius), Math.PI / 3),
                Moved(43, [radius / 2, back, 0], [-1.5, back, 0]), Moved(44, [-1.5, back, 0], [-1.5, -0.5, 0]),
                new(guide, Sketch, true, [0, -0.5 - slope, 0], [1, -0.5, 0]),
            ],
            RadialDimensions = [bulged.RadialDimensions![0] with { ParameterId = -1, SegmentFlags = FamilyRules.UnlockedSegmentFlag }],
            Constraints = [.. bulged.Constraints, new(Sketch, "VarSketchPPConstrObj")],
            Dimensions =
            [
                .. bulged.Dimensions.Where(dimension => dimension.Id is not (22 or 23 or 30)),
                SyntheticFamily.Linear(80, 1, 8, [(4, 0, -1), (6, 0, -1)], [1], [-1], [back]),
                SyntheticFamily.Linear(81, 0, 8, [(1, 0, -1), (42, 0, 0)], [1], [-1], [reach]),
                SyntheticFamily.Alignment(82, 0, (1, 0, -1), (guide, 0, 0)),
                SyntheticFamily.Linear(83, 1, 8, [(guide, 0, 0), (4, 0, -1)], [1], [-1], [0.5 + slope]),
                SyntheticFamily.Alignment(84, 1, (41, 0, -1), (guide, 0, 1)),
                SyntheticFamily.Linear(86, 0, 8, [(1, 0, -1), (guide, 0, 1)], [0], [Offset], [1]),
            ],
            AngularDimensions = [new(85, [new(low, 0, -1), new(guide, 0, -1)], -1, Math.PI / 3, 12, FamilyRules.LockedSegmentFlag, false)],
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [Sketch] = new([0, 0, 1], new(7, -1, -1)) },
            Referrers =
            [
                .. bulged.Referrers.Where(referrer => referrer.RecordId is not (22 or 23 or 30)),
                .. new[] { 82, 83, 84, 86 }.Select(id => new FamilyReferrer(id, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", guide)),
                new(84, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", 41),
                new(85, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", guide),
                new(Sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", guide),
            ],
        };

        Assert.Null(Solve(records, 1).Refusal);
        foreach (double run in new[] { 1 + 1 / slope, 1.2 })
            Assert.Equal(("inconsistent", "85"), Solve(records, run).Refusal is { } refusal ? (refusal.Code, refusal.Detail) : default);
    }

    // The relations of a loaded profile are laid behind those of the family, which the guide line is looked at beside.
    [Fact]
    public void AGuideSketchBesideASweepOfALoadedProfileIsRead()
    {
        const int left = 912, low = 913, level = 914, below = 915, top = 916, right = 917, guide = 992;
        double rise = Math.Tan(Math.PI / 3);
        var swept = SyntheticLoadedProfile.Swept(SyntheticLoadedProfile.Rectangle());
        FamilyPlaneRecord Plane(int id, double[] origin, double[] normal, bool pinned = true) => new(id, "RefPlane", 12, origin, normal, pinned);
        var records = swept with
        {
            Planes = [.. swept.Planes, Plane(left, [0, 0, 0], [1, 0, 0]), Plane(low, [0, 0, 0], [0, 1, 0]), Plane(level, [0, 0, 0], [0, 0, 1]),
                Plane(below, [0, -10, 0], [0, 1, 0]), Plane(top, [0, rise, 0], [0, 1, 0], false), Plane(right, [1, 0, 0], [1, 0, 0])],
            Lines = [.. swept.Lines, new(guide, Sketch, true, [0, 0, 0], [1, rise, 0])],
            Constraints = [.. swept.Constraints, new(Sketch, "VarSketchPPConstrObj")],
            Dimensions =
            [
                .. swept.Dimensions,
                SyntheticFamily.Alignment(981, 0, (left, 0, -1), (guide, 0, 0)), SyntheticFamily.Alignment(982, 1, (low, 0, -1), (guide, 0, 0)),
                SyntheticFamily.Alignment(983, 0, (right, 0, -1), (guide, 0, 1)), SyntheticFamily.Alignment(984, 1, (top, 0, -1), (guide, 0, 1)),
                SyntheticFamily.Linear(980, 1, 8, [(below, 0, -1), (top, 0, -1)], [0], [1102], [10 + rise]),
            ],
            AngularDimensions = [new(985, [new(low, 0, -1), new(guide, 0, -1)], -1, Math.PI / 3, 12, FamilyRules.LockedSegmentFlag, false)],
            SketchPlanes = new Dictionary<int, FamilySketchPlane>(swept.SketchPlanes ?? new Dictionary<int, FamilySketchPlane>())
                { [Sketch] = new([0, 0, 1], new(level, -1, -1)) },
            Referrers =
            [
                .. swept.Referrers,
                .. new[] { 981, 982, 983, 984 }.Select(id => new FamilyReferrer(id, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", guide)),
                new(985, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", guide),
                new(Sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", guide),
            ],
        };

        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        Assert.Single(model!.Guides);
    }

    // The family it is loaded into may ask where the plane under the guide goes, which no form of this one tells.
    [Fact]
    public void AGuideSketchOfALoadedFamilyIsNotRead() => AssertNotRead(WithGuide(), loaded: true);

    private const int LeftUpper = 94;

    /// <summary>The guide whose left side is two lines, <see cref="Left"/> to the middle of the side and <see cref="LeftUpper"/> from
    /// there to the apex, at 60 degrees to the moving plane each, with the sides of the two aligned (they stay on one line).</summary>
    private static FamilyRecords WithSplitLeftSide()
    {
        var records = WithGuide();
        double apex = 2, base_ = apex - Rise;
        double[] middle = [-HalfWidth / 2, (apex + base_) / 2, 0];
        return records with
        {
            Lines =
            [
                .. records.Lines.Select(line => line.Id == Left ? line with { End = middle } : line),
                new(LeftUpper, Sketch, true, middle, [0, apex, 0]),
            ],
            Joints = [.. records.Joints.Where(joint => joint.LineId != Left || joint.OtherLineId != Right)
                .Select(joint => joint.LineId == Left && joint.End == 1 ? joint with { OtherLineId = LeftUpper } : joint),
                new(Left, 1, LeftUpper, 0), new(LeftUpper, 1, Right, 0)],
            AngularDimensions =
            [
                .. records.AngularDimensions!,
                new(87, [new(Moving, 0, -1), new(LeftUpper, 0, -1)], -1, Math.PI / 3, 12, FamilyRules.LockedSegmentFlag, false),
            ],
            Referrers =
            [
                .. records.Referrers.Where(referrer => !(referrer.RecordId == Left && referrer.TargetId == Right)),
                new(87, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Moving), new(87, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", LeftUpper),
                new(Left, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", LeftUpper),
                new(LeftUpper, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", Right),
                new(Left, "CurveElem", "CurveElemDriver.std::pair< ElementId, SideAlignment >.first", LeftUpper),
                new(Sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", LeftUpper),
            ],
        };
    }

    // Two guide lines whose sides are aligned stay on one line only while both keep their slopes, which every type has to meet
    // (a guide is a check of the model): the sketch is read, where it was refused for lines whose slopes nothing held firm.
    [Fact]
    public void TheSlopesOfGuideLinesWhoseSidesAreAlignedHaveToHold()
    {
        var (model, refusal) = FamilyModelBuilder.Build(WithSplitLeftSide());

        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        // Both slopes are checks of the model, which a type has to meet.
        Assert.NotEmpty(model!.Guides);
        Assert.Null(Solve(WithSplitLeftSide(), 2.5, 1.8).Refusal);
    }

    // Nothing moves the plane of a guide that follows nothing, so the family it is loaded into has nothing to ask of it.
    [Fact]
    public void AGuideSketchOfALoadedFamilyOnAPlaneThatFollowsNothingIsRead()
    {
        var records = WithGuide();
        records = records with
        {
            SketchPlanes = records.SketchPlanes!.ToDictionary(pair => pair.Key, pair => pair.Value with { Host = null }),
        };

        var (model, refusal) = FamilyModelBuilder.Build(records, loaded: true);

        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        Assert.NotEmpty(model!.Guides);
    }

    // Only locked angles of guide sketches were compared with Revit.
    [Fact]
    public void AnUnlockedAngleOfAGuideLineIsNotRead()
    {
        var records = WithGuide();
        AssertNotRead(records with
        {
            AngularDimensions = [.. records.AngularDimensions!.Select(angle => angle with { SegmentFlags = FamilyRules.UnlockedSegmentFlag })],
        });
    }

    // The second side held at its angle to the first, not to the plane, has the same slope to the last bit.
    [Fact]
    public void ASideHeldAtItsAngleToTheOtherSideIsSolved()
    {
        var records = WithGuide();
        records = records with
        {
            AngularDimensions = [records.AngularDimensions![0],
                records.AngularDimensions[1] with { References = [new(Right, 0, -1), new(Left, 0, -1)] }],
        };

        Assert.Null(Solve(records).Refusal);
        Assert.Null(Solve(records, 2.5, 1.8).Refusal);
    }

    // Where the base is held by a second length that a type gives another value than the sides leave it, the sketch is not
    // met: the type is refused, not drawn with one of the two.
    [Fact]
    public void ATypeTheGuideTriangleDoesNotHoldIsRefused() =>
        Assert.Equal("inconsistent", Solve(WithConflictingWidth(), offset: 1.5, width: 1).Refusal?.Code);
}
