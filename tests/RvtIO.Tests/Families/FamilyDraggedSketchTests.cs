using RvtIO.BuiltIns;
using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A sketch of one reference line, drawn on the level after the planes it is aligned to: its line follows them and
/// holds no two planes to each other, so no relation of the model reads it (FindDraggedSketches). Each way a sketch may still
/// hold something is a sketch the model has to read.</summary>
public class FamilyDraggedSketchTests
{
    private const int Sketch = 60, Line = 61, SketchPlane = 62, Other = 63, OtherSketch = 64;
    private const string Ends = "GeomSegInPlaneRef.GeomRef.m_elemId";

    /// <summary>The leaf and a line from the front plane (4, across y) to the right side (3, across x), and a locked length of 3
    /// along x between its two ends. The line follows both planes: it stands where they put it.</summary>
    private static FamilyRecords Dragged()
    {
        var leaf = SyntheticFamily.Leaf();
        return leaf with
        {
            Lines = [.. leaf.Lines, new(Line, Sketch, true, [-1.5, 0, 0], [1.5, 0, 0])],
            Dimensions =
            [
                .. leaf.Dimensions,
                SyntheticFamily.Alignment(70, 0, (3, 0, -1), (Line, 0, 1)), SyntheticFamily.Alignment(71, 1, (4, 0, -1), (Line, 0, 0)),
                SyntheticFamily.Linear(72, 0, 12, [(Line, 0, 0), (Line, 0, 1)], [1], [-1], [3]),
            ],
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [Sketch] = new([0, 0, 1], new(7, -1, -1)) },
            Referrers =
            [
                .. leaf.Referrers,
                new(70, "Alignment", Ends, 3), new(70, "Alignment", Ends, Line), new(71, "Alignment", Ends, 4), new(71, "Alignment", Ends, Line),
                new(72, "LinearDimString", Ends, Line),
                new(SketchPlane, "SketchPlane", "OnDatumPlaneRef.OneElementMovablePlaneRef.m_datumPlaneId", 7),
                new(Line, "CurveElem", "CurveElem.m_sketchPlaneId", SketchPlane),
                new(Sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Line),
            ],
        };
    }

    /// <summary>Whether no relation of the model is made of the sketch: the model has the variables and equations of the box alone.</summary>
    private static bool IsInert(FamilyRecords records, out string? refused)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        refused = refusal?.Detail;
        if (model == null) return false;
        var box = FamilyModelBuilder.Build(SyntheticFamily.Leaf()).Model!;
        return model.Variables.Count == box.Variables.Count && model.Equations.Count == box.Equations.Count;
    }

    private static bool IsInert(FamilyRecords records) => IsInert(records, out _);

    /// <summary>The model is built (so the sketch is no ground for a refusal) and is made of the sketch too.</summary>
    private static void AssertRead(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(model != null, $"refused: {refusal?.Code}: {refusal?.Detail}");
        Assert.False(IsInert(records));
    }

    [Fact]
    public void ALineThatFollowsOnePlanePerAxisIsReadByNothing()
    {
        Assert.True(IsInert(Dragged(), out var refused), refused);
    }

    // The line is held to both sides, so the length of 3 between its ends is the distance of the planes.
    [Fact]
    public void ALineAlignedToTwoPlanesAcrossOneAxisHoldsThemToEachOther()
    {
        var records = Dragged();
        records = (records with
            {
                Dimensions = [.. records.Dimensions.Where(dimension => dimension.Id != 71), SyntheticFamily.Alignment(73, 0, (2, 0, -1), (Line, 0, 0))],
                Referrers = [.. records.Referrers.Where(referrer => referrer.RecordId != 71)],
            })
            .Add(new FamilyReferrer(73, "Alignment", Ends, 2)).Add(new FamilyReferrer(73, "Alignment", Ends, Line));

        AssertRead(records);
    }

    // The line again follows both sides, which the labelled width of the box holds to each other: with no length of its own it
    // holds nothing. A warning on it and a parameter that shows it change no form.
    private static FamilyRecords BetweenTheSides()
    {
        var records = Dragged().WithLine(Line, line => line with
        {
            IsStraight = false, Arc = new([0, 0, 0], [1, 0, 0], [0, 1, 0], 1.5, Math.PI, 2 * Math.PI),
        });
        return (records with
            {
                Dimensions = [.. records.Dimensions.Where(dimension => dimension.Id is not (71 or 72)), SyntheticFamily.Alignment(73, 0, (2, 0, -1), (Line, 0, 0))],
                Referrers = [.. records.Referrers.Where(referrer => referrer.RecordId is not (71 or 72))],
                Constraints = [.. records.Constraints, new(Sketch, "VarSketchArcEndAngleConstrObj")],
                Associations = [.. records.Associations, new(Line, (long)BuiltInParameter.IS_VISIBLE_PARAM, 77)],
                // The sketch is older than the sides it follows; its line is younger.
                SourceIds = new Dictionary<int, long> { [Sketch] = 1, [Line] = 20 },
            })
            .Add(new FamilyReferrer(73, "Alignment", Ends, 2)).Add(new FamilyReferrer(73, "Alignment", Ends, Line))
            .Add(new FamilyReferrer(91, "PostedWarningElem", "ElemsOverlapWarning.m_overlappingElems", Line));
    }

    [Fact]
    public void ALineBetweenTwoPlanesTheFamilyHoldsTogetherIsReadByNothing() =>
        Assert.True(IsInert(BetweenTheSides(), out var refused), refused);

    // The planes a label only measures between are held by nothing: the line may be what holds them.
    [Fact]
    public void ALineBetweenTwoPlanesALabelOnlyMeasuresIsRead()
    {
        static FamilyModel? Measured(FamilyRecords records) => FamilyModelBuilder.Build(records with { AssumedMeasured = new HashSet<int> { 100 } }).Model;

        // The measured label gives no equation, so the box to compare with is measured too.
        Assert.False(Measured(BetweenTheSides()) is { } model && model.Variables.Count == Measured(SyntheticFamily.Leaf())!.Variables.Count);
    }

    // With a held end angle, a straight line beside it can make a guide, which is read.
    [Fact]
    public void AStraightLineWithAHeldArcEndAngleIsRead() =>
        Assert.False(IsInert(BetweenTheSides().WithLine(Line, line => line with { IsStraight = true, Arc = null })));

    // A plane no dimension ties to the right side: the line may be what holds the two.
    [Fact]
    public void ALineBetweenTwoPlanesNothingElseHoldsIsRead()
    {
        var records = BetweenTheSides();
        records = records with
        {
            Planes = [.. records.Planes, new(9, "RefPlane", 12, [-1.5, 0, 0], [1, 0, 0], Pinned: true)],
            Dimensions = [.. records.Dimensions.Where(dimension => dimension.Id != 73), SyntheticFamily.Alignment(73, 0, (9, 0, -1), (Line, 0, 0))],
            Referrers = [.. records.Referrers.Where(referrer => referrer.TargetId != 2 || referrer.RecordId != 73),
                new(73, "Alignment", Ends, 9)],
        };

        AssertRead(records);
    }

    // The line is older than a plane it is aligned to: it does not follow that plane, the plane follows it.
    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void ALineOlderThanAPlaneItIsAlignedToIsRead(int plane) =>
        AssertRead(Dragged() with { SourceIds = new Dictionary<int, long> { [Line] = plane - 1 } });

    // A sketch older than a plane its younger line follows may hold that plane, where nothing else holds it with another.
    [Fact]
    public void ASketchOlderThanTheOnlyPlaneOfAnAxisIsRead() =>
        Assert.False(IsInert(Dragged() with { SourceIds = new Dictionary<int, long> { [Sketch] = 1, [Line] = 9 } }));

    // A connector that stands on the line follows it, and nothing names it: the line stays read by nothing.
    [Fact]
    public void AConnectorOnAnUnreadLineMovesNothing() =>
        Assert.True(IsInert(Dragged().Add(new FamilyReferrer(80, "ConnectorElem", Ends, Line)), out var refused), refused);

    // A connector that a relation (here a length) or anything else names is no follower of the line.
    [Fact]
    public void AConnectorThatSomethingNamesIsNotKnownToMoveNothing()
    {
        var records = Dragged().Add(new FamilyReferrer(80, "ConnectorElem", Ends, Line)).Add(new FamilyReferrer(81, "LinearDimString", Ends, 80));

        Assert.False(IsInert(records));
    }

    [Fact]
    public void ALineYoungerThanEveryPlaneItIsAlignedToFollowsThem() =>
        Assert.True(IsInert(Dragged() with { SourceIds = new Dictionary<int, long> { [Line] = 9, [Sketch] = 9 } }));

    // Along the normal of the plane the sketch is drawn on, a plane of the family would be held to the sketch plane.
    [Fact]
    public void AnAlignmentToAPlaneAcrossTheNormalOfTheSketchPlaneIsRead() =>
        AssertRead(Dragged() with { SketchPlanes = new Dictionary<int, FamilySketchPlane> { [Sketch] = new([1, 0, 0], new(7, -1, -1)) } });

    [Fact]
    public void ASketchWhosePlaneIsNotReadIsRead() =>
        AssertRead(Dragged() with { SketchPlanes = new Dictionary<int, FamilySketchPlane>() });

    // Each of these names the line or its sketch without being a dimension of it.
    [Theory]
    [InlineData("a record that is none of the dimensions")]
    [InlineData("a parameter is associated with the line")]
    [InlineData("a constraint of the sketch other than a joint")]
    public void ASketchSomethingElseNamesIsRead(string what)
    {
        var records = Dragged();
        records = what switch
        {
            "a record that is none of the dimensions" => records.Add(new FamilyReferrer(90, "FamilyInstance", "InsertableInst.m_hostId", Line)),
            "a parameter is associated with the line" => records with { Associations = [.. records.Associations, new(Line, 5, 77)] },
            _ => records with { Constraints = [.. records.Constraints, new(Sketch, "VarSketchHorVerConstrObj")] },
        };

        // The builder may refuse such a sketch instead: it is not read as one that holds nothing.
        Assert.False(IsInert(records));
    }

    // A length that names another line holds the two lines, and what they follow, together.
    [Fact]
    public void ALengthToALineOfAnotherSketchIsRead()
    {
        var records = Dragged();
        records = records with
        {
            Lines = [.. records.Lines, new(Other, OtherSketch, true, [-1.5, 1, 0], [1.5, 1, 0])],
            Dimensions = [.. records.Dimensions, SyntheticFamily.Linear(74, 1, 12, [(Line, 0, 0), (Other, 0, 0)], [1], [-1], [1])],
        };

        AssertRead(records);
    }

    // A dimension whose flags were never checked against Revit holds what it holds, which is not known.
    [Fact]
    public void ADimensionOfUnknownFlagsIsRead()
    {
        var records = Dragged();
        records = records with { Dimensions = [.. records.Dimensions.Select(dimension => dimension.Id == 72 ? dimension with { Flags = 99 } : dimension)] };

        // The builder may refuse such a sketch instead: it is not read as one that holds nothing.
        Assert.False(IsInert(records));
    }

    // A sketch of straight lines whose angle is held is a guide, whose angles are read and checked: it is no sketch to follow.
    [Fact]
    public void ALineWithAnAngleHeldToAPlaneIsReadAsAGuide()
    {
        var records = Dragged();
        records = (records with
        {
            AngularDimensions = [new(75, [new(3, 0, -1), new(Line, 0, -1)], -1, 0, 12, FamilyRules.LockedSegmentFlag, false)],
        }).Add(new FamilyReferrer(75, "AngularDim", Ends, 3)).Add(new FamilyReferrer(75, "AngularDim", Ends, Line));

        Assert.False(IsInert(records));
    }

    // A length to a whole line is a place nothing reads: only the ends of the lines are.
    [Fact]
    public void ALengthToAWholeLineIsRead()
    {
        var records = Dragged();
        records = (records with
        {
            Dimensions = [.. records.Dimensions.Where(dimension => dimension.Id != 71), SyntheticFamily.Linear(71, 1, 12, [(4, 0, -1), (Line, 0, -1)], [1], [-1], [0])],
        });

        Assert.False(IsInert(records));
    }

    // The line with its ends shown, not held, to the two older planes: it follows them, whatever the age of its sketch, and a
    // parameter may show or hide it.
    private static FamilyRecords Scaffold()
    {
        var records = Dragged();
        return records with
        {
            Dimensions =
            [
                .. records.Dimensions.Where(dimension => dimension.Id is not (70 or 71)),
                SyntheticFamily.Linear(70, 0, 12, [(3, 0, -1), (Line, 0, 1)], [0], [-1], [0]),
                SyntheticFamily.Linear(71, 1, 12, [(4, 0, -1), (Line, 0, 0)], [0], [-1], [0]),
            ],
            Associations = [.. records.Associations, new(Line, (long)BuiltInParameter.IS_VISIBLE_PARAM, 77)],
            SourceIds = new Dictionary<int, long> { [Sketch] = 2 },
        };
    }

    [Fact]
    public void AScaffoldThatOnlyShowsDistancesIsReadByNothing() => Assert.True(IsInert(Scaffold(), out var refused), refused);

    [Fact]
    public void AScaffoldAlignedToAPlaneIsRead()
    {
        var records = Scaffold();

        Assert.False(IsInert(records with
        {
            Dimensions = [.. records.Dimensions.Where(dimension => dimension.Id != 71), SyntheticFamily.Alignment(71, 1, (4, 0, -1), (Line, 0, 0))],
        }));
    }

    [Fact]
    public void AScaffoldWithAnotherParameterOnItsLineIsRead()
    {
        var records = Scaffold();

        Assert.False(IsInert(records with { Associations = [new(Line, 5, 77)] }));
    }

    // Lines that are the shape of a loaded profile are shown and hidden with it.
    [Fact]
    public void AScaffoldOfAFamilyWhoseLinesAreItsShapeIsRead() => Assert.False(IsInert(Scaffold() with { LinesAreShape = true }));

    // An unlocked length keeps the younger of its two ends at the older one: the right side, held by nothing but the unlocked lengths
    // from the driven left side to the line and from the line to it, goes with the line that is older than it.
    [Theory]
    [InlineData(2, 500, 1000)]
    [InlineData(500, 2, 1000)]
    public void APlaneThatFollowsAnOlderLineOfAScaffoldMovesWithIt(int left, int line, int right)
    {
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with
        {
            Lines = [.. leaf.Lines, new(Line, Sketch, true, [0.5, 0, 0], [0.5, 5, 0])],
            Dimensions =
            [
                .. leaf.Dimensions.Where(dimension => dimension.Id is not (20 or 21)),
                SyntheticFamily.Linear(21, 0, 8, [(2, 0, -1), (1, 0, -1)], [0], [100], [1.5]),
                SyntheticFamily.Linear(70, 0, 12, [(2, 0, -1), (Line, 0, 0)], [0], [-1], [2]),
                SyntheticFamily.Linear(71, 0, 12, [(Line, 0, 0), (3, 0, -1)], [0], [-1], [1]),
            ],
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [Sketch] = new([0, 0, 1], new(7, -1, -1)) },
            SourceIds = new Dictionary<int, long> { [2] = left, [Line] = line, [Sketch] = line, [3] = right },
            Referrers =
            [
                .. leaf.Referrers.Where(referrer => referrer.RecordId != 20),
                new(70, "LinearDimString", Ends, 2), new(70, "LinearDimString", Ends, Line),
                new(71, "LinearDimString", Ends, 3), new(71, "LinearDimString", Ends, Line),
                new(SketchPlane, "SketchPlane", "OnDatumPlaneRef.OneElementMovablePlaneRef.m_datumPlaneId", 7),
                new(Line, "CurveElem", "CurveElem.m_sketchPlaneId", SketchPlane),
                new(Sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Line),
            ],
        };

        var model = FamilyModelBuilder.Build(records).Model!;
        var positions = FamilySolver.Solve(model, new Dictionary<long, double> { [100] = 2.5, [101] = 2 }, keepStored: true).Positions!;
        var x = FamilyExtrusionBuilder.Faces(Assert.Single(model.Extrusions), positions, _ => 0)
            .SelectMany(face => face.OuterVertices!).Select(vertex => vertex[0]).ToList();

        Assert.Equal((-2.5, 0.5), (Math.Round(x.Min(), 9), Math.Round(x.Max(), 9)));
    }

    // A radius of an arc of the sketch is read, so its lines are no scaffold.
    [Fact]
    public void AnArcSketchWithARadiusIsNoScaffold()
    {
        var records = Scaffold().WithLine(Line, line => line with
        {
            IsStraight = false, Arc = new([0, -1, 0], [1, 0, 0], [0, 1, 0], 1.5, Math.PI, 2 * Math.PI),
        });

        Assert.False(IsInert((records with { RadialDimensions = [new(75, new(Line, 0, -1), -1, 1.5, 12, 0, false, 0)] })
            .Add(new FamilyReferrer(75, "RadialDim", Ends, Line))));
    }

    // Where an arc is drawn an angle of the sketch is read, so its lines are no scaffold.
    [Fact]
    public void AnArcSketchWithAnAngleIsNoScaffold()
    {
        var records = Scaffold().WithLine(Line, line => line with
        {
            IsStraight = false, Arc = new([0, -1, 0], [1, 0, 0], [0, 1, 0], 1.5, Math.PI, 2 * Math.PI),
        });

        Assert.False(IsInert((records with
        {
            AngularDimensions = [new(75, [new(3, 0, -1), new(Line, 0, -1)], -1, 0, 12, FamilyRules.LockedSegmentFlag, false)],
        }).Add(new FamilyReferrer(75, "AngularDim", Ends, 3)).Add(new FamilyReferrer(75, "AngularDim", Ends, Line))));
    }

    private const int Hosted = 80, HostedSymbol = 81, WorkPlane = 82;

    // A line along the right side, locked to it, and a work plane through the line.
    private static FamilyRecords WithWorkPlane()
    {
        var records = Dragged().WithLine(Line, line => line with { Start = [1.5, -1, 0], End = [1.5, 1, 0] });
        return records with
        {
            Dimensions = [.. records.Dimensions.Where(dimension => dimension.Id < 70), SyntheticFamily.Alignment(70, 0, (3, 0, -1), (Line, 0, -1))],
            Referrers = [.. records.Referrers.Where(referrer => referrer.RecordId is not (71 or 72)), new(WorkPlane, "SketchPlane", "GeomOnPlaneRef.GeomRef.m_elemId", Line)],
        };
    }

    // An instance that stands on that plane goes with the line, and the line with the side: the sketch places something.
    [Fact]
    public void AnInstanceOnAPlaneThroughTheLineMovesWithIt()
    {
        Assert.True(IsInert(WithWorkPlane(), out var refused), refused);
        var records = WithWorkPlane() with
        {
            Symbols = [new(HostedSymbol, 999, [], new Dictionary<int, FamilyLocalPlane>())],
            Instances = [new(Hosted, HostedSymbol, HostedSymbol, [1.5, 0, 0], [[0, 1, 0], [0, 0, 1], [1, 0, 0]], WorkPlane, new(Line, 0, -1), [1, 0, 0], Shown: true)],
        };

        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.True(model != null, refusal?.Detail);
        int across = Assert.Single(model.Placements).Origin[0];
        foreach (var (width, at) in new[] { (3.0, 1.5), (5.0, 2.5) })
            Assert.Equal(at, FamilySolver.Solve(model, new Dictionary<long, double> { [100] = width, [101] = 2 }).Positions![across], 1e-9);
    }

    [Theory]
    [InlineData("a sketch")]
    [InlineData("a form")]
    [InlineData("a text")]
    public void ASketchWithALineSomethingElseStandsOnIsRead(string what)
    {
        var records = WithWorkPlane();
        FamilyReference line = new(Line, 0, -1);
        records = what switch
        {
            "a sketch" => records with { SketchPlanes = new Dictionary<int, FamilySketchPlane>(records.SketchPlanes) { [OtherSketch] = new([1, 0, 0], line) } },
            "a form" => records.WithExtrusion(form => form with { PlaneHost = line }),
            _ => records with { Texts = [new(Hosted, -1, -1, [1.5, 0, 0], [[0, 1, 0], [0, 0, 1], [1, 0, 0]], WorkPlane, line, [1, 0, 0], Shown: true)] },
        };

        // The builder may refuse such a sketch instead: it is not read as one that holds nothing.
        Assert.False(IsInert(records));
    }
}
