using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>Dimensions whose direction is along no axis, as the sides of a polygon that leans have them. The sketch is the
/// <see cref="FamilyModelBuilderTests.SlopedTrapezoid"/> whose right side leans half a foot to the left for each foot to the
/// back, held at that slope by an angle to the front plane. Its start, which nothing else holds once the right plane stops
/// being aligned to it, is placed by a dimension along the normal of the side, from the point a reference plane keeps for it.
/// Lengths are in feet.</summary>
public class FamilySlantedDimensionTests
{
    internal const long Width = 100, Height = 101, Depth = 102, Distance = 104, Tilt = 103;
    internal static readonly double Root5 = Math.Sqrt(5);

    // The normal of the right side, which runs from (1.5, -0.5) to (1, 0.5): (2, 1) over its length.
    private static readonly double[] Normal = [2 / Root5, 1 / Root5, 0];

    private static FamilyRecords SlopedWithoutRightAlignment() =>
        FamilyModelBuilderTests.SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag).Without(35);

    /// <summary>A length of one segment between two references along <paramref name="axis"/>, with the point the file keeps for
    /// each, and the dimension named by a referrer of the line.</summary>
    private static FamilyRecords With(FamilyRecords records, int id, int[] elements, double[] axis, long parameter, long segmentFlag,
        double value, double[][]? points, long flags = 12, int subTag = -1) =>
        records.Add(SyntheticFamily.Linear(id, 0, flags, [(elements[0], 0, -1), (elements[1], 0, subTag)], [segmentFlag], [parameter],
            [value]) with { Axis = axis, RefPoints = points })
            .Add(new FamilyReferrer(id, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 42));

    /// <summary>The distance from the origin, a point of plane 1, to the right side, labelled <see cref="Distance"/>: 2.5 over
    /// the root of 5 as drawn.</summary>
    internal static FamilyRecords FromCentre() => With(SlopedWithoutRightAlignment(), 39, [1, 42], Normal, Distance,
        FamilyRules.UnlockedSegmentFlag, 2.5 / Root5, [[0, 0, 0], [1.5, -0.5, 0]]);

    private static (FamilyModel Model, FamilySolution Solution) Solve(FamilyRecords records, double width, double depth, double distance)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        return (model!, FamilySolver.Solve(model!, new Dictionary<long, double>
            { [Width] = width, [Height] = 2, [Depth] = depth, [Distance] = distance }));
    }

    private static List<(double X, double Y)> Corners(FamilyRecords records, double width, double depth, double distance)
    {
        var (model, solution) = Solve(records, width, depth, distance);
        Assert.True(solution.Refusal is null, $"{solution.Refusal?.Code}: {solution.Refusal?.Detail}");
        return [.. Assert.Single(model.Extrusions).Loops[0]
            .Select(v => (Math.Round(solution.Positions![v.X], 7), Math.Round(solution.Positions[v.Y], 7)))];
    }

    // The side keeps its slope and the dimension places it: the width of the box, which no longer reaches it, does not.
    [Theory]
    [InlineData(4, 2, 3, 2.0)]
    [InlineData(3, 1, 2.5, 1.5)]
    [InlineData(3, 1, 3.5, 2.0)]
    public void ALengthAlongTheNormalOfASlantedSideFromThePointOfAPlanePlacesIt(double width, double depth, double over5, double right) =>
        Assert.Equal([(-width / 2, -depth / 2), (right, -depth / 2), (right - depth / 2, depth / 2), (-width / 2, depth / 2)],
            Corners(FromCentre(), width, depth, over5 / Root5));

    // The direction of a dimension is stored with the rounding of each: the two of one side are read as one. Left apart, the
    // last bits of their coefficients make two relations of what is one, which the exact elimination takes for two and lays the
    // corner wherever it likes.
    [Fact]
    public void TwoDimensionsOfOneSideThatAreAnUlpApartAreOne()
    {
        double[] back = [-Math.BitIncrement(Normal[0]), -Math.BitDecrement(Normal[1]), 0];
        var records = With(FromCentre(), 40, [42, 1], back, -1, FamilyRules.LockedSegmentFlag, 2.5 / Root5,
            [[1.5, -0.5, 0], [0, 0, 0]]);

        Assert.Equal([(-1.5, -0.5), (1.5, -0.5), (1, 0.5), (-1.5, 0.5)], Corners(records, 3, 1, 2.5 / Root5));
    }

    /// <summary>A square on its corner, 1 from the centre to each, whose four sides keep their slopes by locked angles to the centre
    /// plane 4 and are each <see cref="Distance"/> from the centre: no plane holds a corner, but the four lengths place them all.</summary>
    internal static FamilyRecords OnItsCorner()
    {
        double[][] corners = [[0, -1, 0], [1, 0, 0], [0, 1, 0], [-1, 0, 0]];
        var records = SyntheticFamily.Leaf();
        foreach (int id in new[] { 30, 31, 32, 33 }) records = records.Without(id);
        records = records with
        {
            Constraints = [new(40, "VarSketchPPConstrObj")],
            AngularDimensions = [.. Enumerable.Range(0, 4).Select(i => new FamilyAngularDimension(90 + i, [new(41 + i, 0, -1), new(4, 0, -1)], -1,
                Math.PI / 4, 12, FamilyRules.LockedSegmentFlag, false))],
            Referrers = [.. records.Referrers, .. Enumerable.Range(0, 4).Select(i => new FamilyReferrer(90 + i, "AngularDim",
                "GeomSegInPlaneRef.GeomRef.m_elemId", 41 + i))],
        };
        for (int i = 0; i < 4; i++)
        {
            var (from, to) = (corners[i], corners[(i + 1) % 4]);
            records = records.WithLine(41 + i, line => line with { Start = from, End = to });
            double[] normal = [(to[1] - from[1]) / Math.Sqrt(2), (from[0] - to[0]) / Math.Sqrt(2), 0];
            records = With(records, 80 + i, [1, 41 + i], normal, Distance, FamilyRules.UnlockedSegmentFlag, 1 / Math.Sqrt(2), [[0, 0, 0], from]);
        }
        return records;
    }

    // Nothing is left for an oldest element to hold: held where the file has it, it would contradict every type of another size.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(0.5)]
    public void SidesThatTheirLengthsPlaceAreHeldByNothingElse(double corner) =>
        Assert.Equal([(0, -corner), (corner, 0), (0, corner), (-corner, 0)], Corners(OnItsCorner(), 3, 1, corner / Math.Sqrt(2)));

    /// <summary>The slanted side of the box aligned, by its face of a combination, to a reference line of a sketch of its own that
    /// the right plane and the front one place, at the same slope and of a fixed length.</summary>
    private static FamilyRecords AlignedToAReferenceLine(IReadOnlyDictionary<int, FamilyFaceOrigin>? faces)
    {
        const int Sketch = 90, Along = 91, Tail = 92;
        var records = SlopedWithoutRightAlignment();
        return records with
        {
            Lines = [.. records.Lines, new(Along, Sketch, true, [-1.5, -0.5, 0], [1.5, -0.5, 0]), new(Tail, Sketch, true, [1.5, -0.5, 0], [1, 0.5, 0])],
            Joints = [.. records.Joints, new(Along, 1, Tail, 0)],
            Constraints = [.. records.Constraints, new(Sketch, "VarSketchPPConstrObj"), new(Sketch, "VarSketchHorVerConstrObj", Along)],
            Combinations = [new(60, [SyntheticFamily.Extrusion], faces)],
            Dimensions =
            [
                .. records.Dimensions,
                SyntheticFamily.Alignment(80, 0, (2, 0, -1), (Along, 0, 0)), SyntheticFamily.Alignment(81, 0, (3, 0, -1), (Along, 0, 1)),
                SyntheticFamily.Alignment(82, 1, (5, 0, -1), (Along, 0, -1)),
                SyntheticFamily.Linear(83, 0, 12, [(Tail, 0, 0), (Tail, 0, 1)], [FamilyRules.LockedSegmentFlag], [-1], [Root5 / 2])
                    with { Axis = [-1 / Root5, 2 / Root5, 0] },
                SyntheticFamily.Alignment(39, 0, (Tail, 0, -1), (60, 7, -1)) with { Axis = Normal },
            ],
            AngularDimensions = [.. records.AngularDimensions!, new(84, [new(Tail, 0, -1), new(Along, 0, -1)], -1, Math.Atan(2), 12,
                FamilyRules.LockedSegmentFlag, false)],
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [Sketch] = new([0, 0, 1], new(7, -1, -1)) },
            Referrers =
            [
                .. records.Referrers, .. new[] { 80, 81, 82 }.Select(id => new FamilyReferrer(id, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Along)),
                new(83, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", Tail), new(39, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Tail),
                new(84, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Tail), new(84, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Along),
                new(Along, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", Tail),
                new(Sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Along),
                new(Sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Tail),
            ],
        };
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void ASlantedFaceOfACombinationStandsOnTheLineItIsAlignedTo(double width) =>
        Assert.Equal([(-width / 2, -0.5), (width / 2, -0.5), (width / 2 - 0.5, 0.5), (-width / 2, 0.5)],
            Corners(AlignedToAReferenceLine(new Dictionary<int, FamilyFaceOrigin> { [7] = new(SyntheticFamily.Extrusion, 3) }), width, 1, 0));

    // The end of the box (tag 0) is no side, and a face that is not named is no place.
    [Theory]
    [InlineData(0)]
    [InlineData(null)]
    public void ASlantedAlignmentToWhatIsNoSideIsUnsupported(int? tag) =>
        AssertRefused(AlignedToAReferenceLine(tag is int own ? new Dictionary<int, FamilyFaceOrigin> { [7] = new(SyntheticFamily.Extrusion, own) } : null),
            "unsupported-construct", "slanted dimension 39");

    /// <summary>The right side, <see cref="Distance"/> short of the right plane (plane 3, across X) along its normal, measured to
    /// the point (1.5, 0) the file keeps on that plane.</summary>
    internal static FamilyRecords FromThePlaneOfTheRightEdge() =>
        With(SlopedWithoutRightAlignment(), 39, [42, 3], Normal, Distance, FamilyRules.UnlockedSegmentFlag,
            0.5 / Root5, [[1.5, -0.5, 0], [1.5, 0, 0]]);

    // The point is where the dimension meets the plane, and it moves with the plane across it (and no other way): in a type that
    // moves the plane the side moves with it, at the same slope and the same distance along its normal.
    [Theory]
    [InlineData(3, 1.5, 1.0)]
    [InlineData(4, 2.0, 1.5)]
    [InlineData(2, 1.0, 0.5)]
    public void ASideMeasuredFromAPlaneThatMovesFollowsIt(double width, double bottom, double top) =>
        Assert.Equal([(-width / 2, -0.5), (bottom, -0.5), (top, 0.5), (-width / 2, 0.5)],
            Corners(FromThePlaneOfTheRightEdge(), width, 1, 0.5 / Root5));

    // The same length read the other way round (from the plane to the side, along the opposite direction) places the same side.
    [Theory]
    [InlineData(3, 1.5, 1.0)]
    [InlineData(4, 2.0, 1.5)]
    public void ASideMeasuredFromAPlaneThatMovesFollowsItWhateverTheOrderOfTheReferences(double width, double bottom, double top) =>
        Assert.Equal([(-width / 2, -0.5), (bottom, -0.5), (top, 0.5), (-width / 2, 0.5)],
            Corners(With(SlopedWithoutRightAlignment(), 39, [3, 42], [-Normal[0], -Normal[1], 0], Distance, FamilyRules.UnlockedSegmentFlag,
                0.5 / Root5, [[1.5, 0, 0], [1.5, -0.5, 0]]), width, 1, 0.5 / Root5));

    // A plane that nothing places (no label, no centre plane) is held where it is saved, so a label of the length moves the side
    // measured from it, not the plane: which of the two Revit moves was not seen.
    [Theory]
    [InlineData(3, 0.5)]
    [InlineData(3, 0.4)]
    [InlineData(4, 0.4)]
    public void ASideMeasuredFromAPlaneNothingPlacesMovesAndThePlaneStays(double width, double distance)
    {
        var records = FromThePlaneOfTheRightEdge();
        records = records with
        {
            Planes = [.. records.Planes, new(9, "RefPlane", 12, [1.5, 0, 0], [1, 0, 0])],
            Dimensions = [.. records.Dimensions.Select(d => d.Id == 39 ? d with { References = [d.References[0], new(9, 0, -1)] } : d)],
        };
        double bottom = 1.5 + (0.5 - distance * Root5) / 2;

        Assert.Equal([(-width / 2, -0.5), (Math.Round(bottom, 7), -0.5), (Math.Round(bottom - 0.5, 7), 0.5), (-width / 2, 0.5)],
            Corners(records, width, 1, distance));
    }

    [Fact]
    public void ALengthToAPlaneThatTheFileKeepsNoPointForIsUnsupported() =>
        AssertRefused(With(SlopedWithoutRightAlignment(), 39, [1, 42], Normal, Distance, FamilyRules.UnlockedSegmentFlag,
            2.5 / Root5, null), "unsupported-construct", "39");

    // A side nothing holds at its slope is no place along its normal: its ends may follow other relations in other types.
    [Fact]
    public void ALengthToASideNothingHoldsAtItsSlopeIsUnsupported() =>
        AssertRefused(With(FamilyModelBuilderTests.Trapezoid(), 39, [1, 42], Normal, Distance,
            FamilyRules.UnlockedSegmentFlag, 2.5 / Root5, [[0, 0, 0], [1.5, -0.5, 0]]), "unsupported-construct", "39");

    // A side whose slope the label of an angle gives turns in the types that give the label another value, while a dimension along
    // no axis keeps the direction the file drew it with. Measured to the side, that direction is the normal of the side as drawn;
    // measured to an end of it, it is still a direction the side gives the dimension, which no Revit run showed to stay as the side
    // turns: both are refused, and so is a length along the side between its two ends.
    [Fact]
    public void ALengthToASideWhoseSlopeALabelGivesIsUnsupported()
    {
        var labelled = FamilyModelBuilderTests.SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, parameter: Tilt).Without(35);
        // Along the side, from its start (1.5, -0.5) to its end (1, 0.5): (-1, 2) over the root of 5.
        double[] along = [-1 / Root5, 2 / Root5, 0];
        var between = labelled.Add(SyntheticFamily.Linear(39, 0, 12, [(42, 0, 0), (42, 0, 1)], [FamilyRules.UnlockedSegmentFlag],
                [Distance], [Root5 / 2]) with { Axis = along, RefPoints = [[1.5, -0.5, 0], [1, 0.5, 0]] })
            .Add(new FamilyReferrer(39, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 42));

        AssertRefused(With(labelled, 39, [1, 42], Normal, Distance, FamilyRules.UnlockedSegmentFlag, 2.5 / Root5,
            [[0, 0, 0], [1.5, -0.5, 0]]), "unsupported-construct", "39");
        AssertRefused(With(labelled, 39, [1, 42], Normal, Distance, FamilyRules.UnlockedSegmentFlag, 2.5 / Root5,
            [[0, 0, 0], [1, 0.5, 0]], subTag: 1), "unsupported-construct", "39");
        AssertRefused(between, "unsupported-construct", "39");
    }

    // The same length along a side that keeps the slope the file draws it at is read.
    [Fact]
    public void ALengthAlongASideThatKeepsItsSlopeIsRead()
    {
        double[] along = [-1 / Root5, 2 / Root5, 0];
        var records = SlopedWithoutRightAlignment().Add(SyntheticFamily.Linear(39, 0, 12, [(42, 0, 0), (42, 0, 1)],
                [FamilyRules.UnlockedSegmentFlag], [Distance], [Root5 / 2]) with { Axis = along, RefPoints = [[1.5, -0.5, 0], [1, 0.5, 0]] })
            .Add(new FamilyReferrer(39, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 42));

        Assert.Null(FamilyModelBuilder.Build(records).Refusal);
    }

    // The whole side is measured to across its normal only.
    [Fact]
    public void ALengthToASideThatIsNotAcrossTheDirectionIsUnsupported() =>
        AssertRefused(With(SlopedWithoutRightAlignment(), 39, [1, 42], [0.6, 0.8, 0], Distance, FamilyRules.UnlockedSegmentFlag,
            0.8, [[0, 0, 0], [1.5, -0.5, 0]]), "unsupported-construct", "39");

    // An unlocked angle yields to what the lengths place, as it does without the dimension. The dimension measures to the whole
    // side along the normal the file drew it with, so a type that turns the side from that normal is refused, not measured to
    // the turned side from where its start is.
    [Fact]
    public void ASideItsUnlockedAngleLetsTurnIsRefusedWhereItTurns()
    {
        var records = TurnableSide();

        Assert.Null(Solve(records, 3, 1, 2.5 / Root5).Solution.Refusal);
        Assert.Equal("inconsistent", Solve(records, 4, 2, 2.5 / Root5).Solution.Refusal?.Code);
    }

    /// <summary>The side is held at its slope by an unlocked angle, and its upper end by a length that the depth does not move.</summary>
    internal static FamilyRecords TurnableSide() =>
        With(FamilyModelBuilderTests.SlopedTrapezoid(Depth, FamilyRules.UnlockedSegmentFlag, length: true).Without(35),
            39, [1, 42], Normal, Distance, FamilyRules.UnlockedSegmentFlag, 2.5 / Root5, [[0, 0, 0], [1.5, -0.5, 0]]);
    // The right side, which an unlocked angle holds, turns with the depth, and a locked angle joins it to the left side. The
    // two would turn together, which no relation follows: the type that turns one of them is refused.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASideALockedAngleJoinsToAnotherIsRefusedWhereItTurns(bool leftHeldByItsOwnAngle)
    {
        var records = TwoSlantedSides(FamilyRules.LockedSegmentFlag, leftHeldByItsOwnAngle);

        Assert.Null(Solve(records, 3, 1, 0).Solution.Refusal);
        Assert.Equal("inconsistent", Solve(records, 3, 2, 0).Solution.Refusal?.Code);
    }

    // Unlocked, the angle between the sides yields as any other: the right side turns and the left one keeps its slope.
    [Fact]
    public void ASideAnUnlockedAngleJoinsToAnotherTurns() =>
        Assert.Equal([(-1.5, -1), (1.5, -1), (1, 1), (-0.5, 1)],
            Corners(TwoSlantedSides(FamilyRules.UnlockedSegmentFlag, true), 3, 2, 0));

    // An angle between two sides turns one from the other; it cannot turn the side whose slope a label gives, which would lose
    // the label. Left unread, it is refused as any angle that holds nothing. The same sides with the right one unlabelled read it.
    [Theory]
    [InlineData(-1L, null)]
    [InlineData(Tilt, "AngularDim 46")]
    public void AnAngleBetweenSidesDoesNotTurnASideWhoseSlopeALabelGives(long rightLabel, string? refused)
    {
        var (model, refusal) = FamilyModelBuilder.Build(TwoSlantedSides(FamilyRules.UnlockedSegmentFlag, true, rightLabel));

        Assert.Equal(refused == null, model != null);
        if (refused == null) Assert.Null(refusal);
        else Assert.Equal(("unrecognized-reference", refused), (refusal!.Code, refusal.Detail));
    }

    /// <summary>The trapezoid with a left side that leans as the right one does: the right one held at its slope by an unlocked
    /// angle to the front plane, the left one by a locked angle to it or by none, and an angle between the two sides.</summary>
    private static FamilyRecords TwoSlantedSides(long between, bool leftHeldByItsOwnAngle, long rightLabel = -1)
    {
        var records = FamilyModelBuilderTests.SlopedTrapezoid(Depth, FamilyRules.UnlockedSegmentFlag, length: true, parameter: rightLabel)
            .WithLine(43, line => line with { End = [-1.0, 0.5, 0] })
            .WithLine(44, line => line with { Start = [-1.0, 0.5, 0] })
            .Without(33)
            .Add(SyntheticFamily.Alignment(33, 0, (2, 0, -1), (44, 0, 1)));
        FamilyAngularDimension Angle(int id, int first, int second, double value, long segment) =>
            new(id, [new(first, 0, -1), new(second, 0, -1)], -1, value, 12, segment, false);
        return records with
        {
            AngularDimensions =
            [
                .. records.AngularDimensions!,
                .. leftHeldByItsOwnAngle
                    ? new[] { Angle(45, 44, 5, Math.Atan(2), FamilyRules.LockedSegmentFlag) }
                    : [],
                Angle(46, 42, 44, 2 * Math.Atan(0.5), between),
            ],
            Referrers =
            [
                .. records.Referrers,
                .. leftHeldByItsOwnAngle
                    ? new[] { new FamilyReferrer(45, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 44) }
                    : [],
                new(46, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 42),
            ],
        };
    }

    // The end of the side is a place as well, where the side keeps its slope and the dimension places the end from the plane.
    [Theory]
    [InlineData(4, 2, 3, 2.0)]
    [InlineData(3, 1, 3.5, 2.0)]
    public void ALengthToTheEndOfASlantedSideFromThePointOfAPlanePlacesIt(double width, double depth, double over5, double right) =>
        Assert.Equal([(-width / 2, -depth / 2), (right, -depth / 2), (right - depth / 2, depth / 2), (-width / 2, depth / 2)],
            Corners(With(SlopedWithoutRightAlignment(), 39, [1, 42], Normal, Distance, FamilyRules.UnlockedSegmentFlag,
                2.5 / Root5, [[0, 0, 0], [1, 0.5, 0]], subTag: 1), width, depth, over5 / Root5));

    // What the file keeps for a dimension must say where its places are, or the dimension is not read.
    [Theory]
    [InlineData("alignment")]
    [InlineData("no direction")]
    [InlineData("one point for two references")]
    [InlineData("a point off its plane")]
    [InlineData("a point that is no number")]
    public void ADimensionThatTheFileDoesNotPlaceIsUnsupported(string what)
    {
        double[] axis = what == "no direction" ? [0, 0, 0] : Normal;
        double[][] points = what switch
        {
            "one point for two references" => [[0, 0, 0]],
            "a point off its plane" => [[5, 5, 5], [1.5, -0.5, 0]],
            "a point that is no number" => [[0, 0, double.NaN], [1.5, -0.5, 0]],
            _ => [[0, 0, 0], [1.5, -0.5, 0]],
        };

        AssertRefused(what == "alignment"
            ? SlopedWithoutRightAlignment().Add(SyntheticFamily.Alignment(39, 0, (1, 0, -1), (42, 0, -1)) with { Axis = axis, RefPoints = points })
                .Add(new FamilyReferrer(39, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 42))
            : With(SlopedWithoutRightAlignment(), 39, [1, 42], axis, Distance, FamilyRules.UnlockedSegmentFlag, 2.5 / Root5, points),
            "unsupported-construct", "39");
    }
    private static void AssertRefused(FamilyRecords records, string code, string detail)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(model);
        Assert.Equal(code, refusal!.Code);
        Assert.Contains(detail, refusal.Detail);
    }
}
