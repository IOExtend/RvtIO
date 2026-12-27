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

    // The line is older than a plane it is aligned to: it does not follow that plane, the plane follows it.
    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void ALineOlderThanAPlaneItIsAlignedToIsRead(int plane) =>
        AssertRead(Dragged() with { SourceIds = new Dictionary<int, long> { [Line] = plane - 1 } });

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
