using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;
using static RvtIO.Tests.Families.SyntheticSweep;

namespace RvtIO.Tests.Families;

public class FamilySweepTests
{
    [Fact]
    public void APathOfThreeSidesIsSweptWithMitredCorners()
    {
        var faces = Faces(Pi(), (Width, 3), (Height, 4), (Depth, 0.3));

        // Two ends, the two faces across the path as one each, and a face along each segment for the other two curves.
        Assert.Equal(10, faces.Count);
        AssertCorners(Assert.Single(faces, face => face.Normal[1] > 0.5), 0, 2,
            (-1.6, 0), (-1.6, 4.1), (1.6, 4.1), (1.6, 0), (1.2, 0), (1.2, 3.7), (-1.2, 3.7), (-1.2, 0));
        Assert.All(faces.Single(face => face.Normal[1] > 0.5).OuterVertices!, corner => Assert.Equal(0.25, corner[1], 1e-9));
        // The area of the profile times the length of the path of its centre.
        Assert.Equal(0.4 * 0.25 * (2 * 4 + 3 - 4 * 0.1), Volume(faces), 1e-9);
    }

    // A splitter cuts a face of the sweep into regions and moves nothing; only a paint mark could tell the regions apart.
    [Fact]
    public void AFaceSplitterOfASweepMovesNoForm()
    {
        var (model, refusal) = FamilyModelBuilder.Build(SyntheticSweep.Split());

        Assert.Null(refusal?.Detail);
        Assert.Contains(model!.Equations, equation => equation.SourceElementId == 35);
        Assert.Equal("paint of the faces of a split combination",
            FamilyModelBuilder.Build(SyntheticSweep.Split() with { HasPaint = true }).Refusal?.Detail);
    }

    // On the back of the first leg of the joined sweep the line runs from its outer to its inner side: its ends, which the sketch only
    // keeps a length without a label to those sides for, go with the profile.
    [Fact]
    public void ThePaintedPieceOfASweepIsBoundedWhereItsSidesAre()
    {
        const int Combination = 160, Splitter = 171, Line = 172;
        var split = SyntheticSweep.Split();
        var records = split with
        {
            HasPaint = true, PaintIsSplit = true,
            Combinations = [new(Combination, [SyntheticSweep.Sweep], new Dictionary<int, FamilyFaceOrigin>
            {
                [10] = new(SyntheticSweep.Sweep, SyntheticSweep.SideTag(73, 61)), [11] = new(SyntheticSweep.Sweep, SyntheticSweep.SideTag(74, 61)),
                [12] = new(SyntheticSweep.Sweep, SyntheticSweep.SideTag(72, 61)),
            }) { SplitMarks = [new(8, 10, [Splitter])] }],
            Lines = [.. split.Lines.Where(line => line.Id != Line), new(Line, 170, true, [-1.1, 0.25, 1], [-0.8, 0.25, 1])],
            SketchPlanes = new Dictionary<int, FamilySketchPlane>(split.SketchPlanes) { [170] = new([0, 1, 0], new(4, 0, -1)) },
            Dimensions =
            [
                .. split.Dimensions.Where(dimension => dimension.Id != 35), SyntheticFamily.Linear(35, 2, 8, [(7, 0, -1), (Splitter, 0, -1)], [0], [300], [1]),
                SyntheticFamily.Linear(36, 0, 12, [(Line, 0, 0), (Combination, 11, -1)], [0], [-1], [0]),
                SyntheticFamily.Linear(37, 0, 12, [(Combination, 12, -1), (Line, 0, 1)], [0], [-1], [0]),
            ],
            Referrers = [.. split.Referrers.Select(referrer => referrer.TargetId == SyntheticSweep.Sweep && referrer.RecordId is Splitter or Line ? referrer with { TargetId = Combination } : referrer)],
        };

        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(refusal?.Detail);
        var line = Assert.Single(Assert.Single(Assert.Single(model!.Combinations).Paint).Lines);
        var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 3, [Height] = 4, [Depth] = 0.3, [300] = 2.5 });
        Assert.Null(solution.Refusal?.Detail);
        Assert.Equal([-1.6, 0.25, 2.5, -1.2, 0.25, 2.5], new[] { line.Start.X, line.Start.Y, line.Start.Z, line.End.X, line.End.Y, line.End.Z }
            .Select(variable => solution.Positions![variable]), (first, second) => Math.Abs(first - second) <= 1e-9);
    }

    [Fact]
    public void AClosedPathMakesARing()
    {
        var faces = Faces(Frame(), (Width, 3), (Height, 4), (Depth, 0.3));

        Assert.Equal(10, faces.Count);
        Assert.Equal(2, faces.Count(face => face.InnerVertices is { Count: 1 }));
        Assert.Equal(0.4 * 0.25 * (2 * 3 + 2 * 4 - 8 * 0.1), Volume(faces), 1e-9);
    }

    // What the file keeps of a 3D path (the record of the path, its members, the lines they were picked from) is known, and a line
    // of the sketch that no member was picked from moves nothing of the shape. Which line a member names is the reader's: the
    // test on the file below.
    [Fact]
    public void TheRecordsOfA3DPathAreKnownAndAnotherLineOfItsSketchMovesNothing()
    {
        var picked = Picked();

        var faces = Faces(picked, (Width, 3), (Height, 4), (Depth, 0.3));
        Assert.Equal(10, faces.Count);
        Assert.Equal(Volume(Faces(Pi(), (Width, 3), (Height, 4), (Depth, 0.3))), Volume(faces), 1e-9);
    }

    [Fact]
    public void AnythingElseThatNamesThePathOfASweepIsNotRead()
    {
        // A record of a path stands for the sweep it belongs to and holds the plane the profile stands on; one that names a line
        // of the model, or holds it, is some other thing.
        var picked = Picked();
        AssertRefused(picked with { Referrers = [.. picked.Referrers, new(58, "Path3d", "SketchBase.m_userId", 61)] },
            "unrecognized-reference", "Path3d 58");
        AssertRefused(picked with
        {
            Referrers = [.. picked.Referrers, new(58, "Path3d", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", 61)],
        }, "unrecognized-reference", "Path3d 58");
    }

    // A family with a sweep along a 3D path of two lines picked from a sketch, and a second sweep that no type shows, whose
    // profile is aligned to planes.
    private static RvtDocument PickedPathFamily() =>
        RvtDocument.Open(TestFiles.FindRelative("families/sweep-3d-path.rfa"), new RvtReaderOptions());

    // The path is the lines it was picked from: a length of the family that moves one of them moves the path.
    [SkippableFact]
    public void AParameterThatMovesALineOfTheFileMovesThePathOfItsSweep()
    {
        var family = PickedPathFamily().RawData.Family!;
        var (model, refusal) = FamilyModelBuilder.Build(family.Records!);
        Assert.Null(refusal);
        var values = ElementMeshes.ValuesOf(family.Types!.Types[family.Types.CurrentIndex]);
        double[] Corners(IReadOnlyDictionary<long, double> given)
        {
            var positions = FamilySolver.Solve(model!, given).Positions!;
            return [.. Assert.Single(model!.Sweeps).Path.SelectMany(corner => new[] { positions[corner.X], positions[corner.Y], positions[corner.Z] })];
        }
        var saved = Corners(values);

        var labels = family.Records!.Dimensions.SelectMany(dimension => dimension.ParameterIds).Where(values.ContainsKey).Distinct().ToList();
        Assert.Contains(labels, label => !Corners(new Dictionary<long, double>(values) { [label] = values[label] * 1.5 }).SequenceEqual(saved));
    }

    // A family with one sweep along a 3D path of a profile of a polygon and a circle the sketch holds as one closed arc, whose
    // second half the file names by no element. Both halves are curves of the profile, and the faces the file stores for each are
    // the faces of the sweep.
    [SkippableFact]
    public void ASweepOfACircleOfAFileIsReadAndComputedInEveryType()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/sweep-circle-profile.rfa"),
            new RvtReaderOptions());
        var family = document.RawData.Family!;
        var records = family.Records!;

        var sweep = Assert.Single(records.Sweeps!);
        var circle = Assert.Single(sweep.Loops, loop => loop.Count == 2);
        var halves = circle.Select(curve => records.Lines.Single(line => line.Id == curve.LineId)).ToList();
        Assert.All(halves, half => Assert.NotNull(half.CircleId));
        Assert.Equal(halves[0].CircleId, halves[1].CircleId);
        Assert.Contains(sweep.SideFaces.Values, face => face.ProfileLine == halves[0].Id);
        Assert.Contains(sweep.SideFaces.Values, face => face.ProfileLine == halves[1].Id);
        // The file stores each half as a row of four flat faces, and names the face at each end of the path.
        foreach (var (tag, _) in sweep.SideFaces.Where(side => halves.Any(half => half.Id == side.Value.ProfileLine)))
            Assert.Equal(4, sweep.FaceFacets![tag]);
        Assert.Equal([false, true], sweep.EndFaces!.Values.Order());
        Assert.Empty(records.UnsupportedContent);
        Assert.Null(FamilyModelBuilder.Build(records).Refusal);
        for (int type = 0; type < family.Types!.Types.Count; type++)
        {
            var shape = ElementMeshes.ComputeFamilyType(document, type, false);
            Assert.Null(shape.Refusal);
            Assert.Single(shape.Elements!, element => element.Meshes.Count > 0);
        }
    }

    [SkippableFact]
    public void ASweepAlongA3DPathOfAFileIsReadAndComputedInEveryType()
    {
        var document = PickedPathFamily();
        var family = document.RawData.Family!;
        var records = family.Records!;

        var sweep = Assert.Single(records.Sweeps!);
        Assert.Equal(2, sweep.Path.Count);
        Assert.False(sweep.Closed);
        Assert.Empty(records.UnsupportedContent);
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(refusal);
        Assert.Single(model!.Sweeps);

        for (int type = 0; type < family.Types!.Types.Count; type++)
        {
            var shape = ElementMeshes.ComputeFamilyType(document, type, false);
            Assert.Null(shape.Refusal);
            Assert.Single(shape.Elements!, element => element.Meshes.Count > 0);
        }
    }

    [Fact]
    public void AnArcOfTheProfileIsARowOfFlatFacesAlongEachSegment()
    {
        var faces = Faces(Rounded(), (Width, 2), (Height, 2), (Depth, 0.2));

        Assert.Equal(10 + 3 * 3, faces.Count);
        // Thirty degrees up the arc about (0.1, 0.15), at the corner of the left side and the top.
        double a = 0.1 + 0.1 * Math.Cos(Math.PI / 6), b = 0.15 + 0.1 * Math.Sin(Math.PI / 6);
        Assert.Contains(faces.SelectMany(face => face.OuterVertices!), corner =>
            Math.Abs(corner[0] - (-1 + a)) < 1e-9 && Math.Abs(corner[1] - b) < 1e-9 && Math.Abs(corner[2] - (2 - a)) < 1e-9);
        // A quarter cut in three: the corner loses a quarter of the square of the radius.
        Assert.Equal((0.3 * 0.25 - 0.01 / 4) * 1, Volume(faces) / PathLength(2, 2, RoundedCentre), 1e-9);
        Assert.Equal(10 + 3 * 12, Faces(Rounded(), 48, (Width, 2), (Height, 2), (Depth, 0.2)).Count);
    }

    // A circle the sketch holds as one closed arc is two half arcs in the profile, each a row of flat faces along each segment.
    [Fact]
    public void ACircleOfOneClosedArcIsTheProfileOfTwoHalfArcs()
    {
        var faces = Faces(Round(), 48, (Width, 2), (Height, 2), (Depth, 0.2));

        // Two ends, and along each of three segments 24 faces for each half.
        Assert.Equal(2 + 2 * 24 * 3, faces.Count);
        // The area of the circle (a 48-gon) times the length of the path of its centre, which is the path itself.
        double area = 48 * 0.5 * 0.1 * 0.1 * Math.Sin(2 * Math.PI / 48);
        Assert.Equal(area * (2 * 2 + 2), Volume(faces), 1e-6);
        // The diameter is the parameter: the circle about the path reaches half of it to the side.
        Assert.Equal(0.15, Faces(Round(), 48, (Width, 2), (Height, 2), (Depth, 0.3)).Max(face => face.OuterVertices!.Max(corner => corner[1])), 1e-9);
    }

    // The two ends of the path of a sweep that does not close are faces of it too: an alignment holds one to a plane as it holds the
    // end of a line, so the plane moves the end of the path.
    [Fact]
    public void AnAlignmentOfAnEndFaceOfASweepHoldsTheEndOfItsPath()
    {
        double Length(double offset) => Volume(Faces(Capped(), (Width, 3), (Height, 4), (Depth, 0.3), (Offset, offset)));

        // The first leg starts where the plane of its end face is: a leg shorter by a quarter loses a quarter of its profile.
        Assert.Equal(0.1 * 0.25, Length(0.25) - Length(0.5), 1e-9);
        Assert.Equal(0.4 * 0.25 * (2 * 4 + 3 - 4 * 0.1) - 0.1 * 0.5, Length(0.5), 1e-9);
    }

    // The start of the path is where its first curve starts and the end where its last stops, whichever way the line of that curve is
    // drawn: the plane that holds the start face moves the first leg and no other.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheEndFacesOfASweepAreAtTheStartAndTheEndOfItsPath(bool lastLineDrawnBackwards)
    {
        var faces = Faces(Capped(lastLineDrawnBackwards), (Width, 3), (Height, 4), (Depth, 0.3), (Offset, 0.25));

        // The legs go up on the left, along the top and down on the right: both end faces look down.
        var ends = faces.Where(face => face.Normal[2] < -0.99 && face.OuterVertices![0][2] < 1).ToList();
        Assert.Equal(2, ends.Count);
        Assert.All(ends.Where(face => face.OuterVertices!.All(corner => corner[0] < 0)), face => Assert.All(face.OuterVertices!, corner => Assert.Equal(0.25, corner[2], 1e-9)));
        Assert.All(ends.Where(face => face.OuterVertices!.All(corner => corner[0] > 0)), face => Assert.All(face.OuterVertices!, corner => Assert.Equal(0, corner[2], 1e-9)));
        Assert.Single(ends, face => face.OuterVertices!.All(corner => corner[0] < 0));
        Assert.Single(ends, face => face.OuterVertices!.All(corner => corner[0] > 0));
    }

    [Fact]
    public void AnEndFaceOfASweepIsHeldOnlyAlongItsPath()
    {
        var capped = Capped();
        // Across the path, the face is no place; a tag that is no face is none either.
        AssertRefused(capped with { Dimensions = [.. capped.Dimensions, SyntheticFamily.Alignment(35, 0, (1, 0, -1), (Sweep, StartCap, -1))] },
            "unrecognized-reference", $"reference of 35 to tag {StartCap} of element {Sweep}");
        AssertRefused(capped with { Dimensions = [.. capped.Dimensions, SyntheticFamily.Alignment(35, 2, (9, 0, -1), (Sweep, 77, -1))] },
            "unrecognized-reference", $"reference of 35 to tag 77 of element {Sweep}");
        // A path that closes has no ends, whatever tags the record names.
        var closed = Frame();
        AssertRefused(closed with
        {
            Sweeps = [closed.Sweeps![0] with { EndFaces = new Dictionary<int, bool> { [StartCap] = false } }],
            Dimensions = [.. closed.Dimensions, SyntheticFamily.Alignment(35, 2, (8, 0, -1), (Sweep, StartCap, -1))],
        }, "unrecognized-reference", $"reference of 35 to tag {StartCap} of element {Sweep}");
    }

    // The end faces are named by tags of their own: a side face is still the face it is swept from, with them in the record.
    [Fact]
    public void ASideFaceIsNotAnEndFaceOfASweep()
    {
        var records = Pi().Without(85) with
        {
            Planes = [.. Pi().Planes, new(9, "RefPlane", 12, [0, 0.25, 0], [0, 1, 0])],
        };
        records = records.Add(SyntheticFamily.Linear(40, 1, 8, [(4, 0, -1), (9, 0, -1)], [0], [Offset], [0.25]))
            .Add(SyntheticFamily.Alignment(41, 1, (9, 0, -1), (Sweep, SideTag(73, 62), -1)));
        records = records with
        {
            Sweeps = [records.Sweeps![0] with { EndFaces = new Dictionary<int, bool> { [StartCap] = false, [EndCap] = true } }],
        };

        var faces = Faces(records, (Width, 2), (Height, 2), (Depth, 0.2), (Offset, 0.5));

        Assert.Equal(0.3 * 0.5 * (2 * 2 + 2 - 4 * 0.05), Volume(faces), 1e-9);
    }

    // The file stores a curved side as a row of flat faces, as many as its face tag has faces: three to a quarter for the corners of
    // a frame, two for the circle of a plug.
    [Fact]
    public void AnArcHasAsManyFacetsAsTheFileStoresForItsFaces()
    {
        // Each half along each segment (the tags 10 to 15) four faces: an octagon.
        var octagon = Faces(Round(4), (Width, 2), (Height, 2), (Depth, 0.2));

        Assert.Equal(2 + 2 * 4 * 3, octagon.Count);
        Assert.All(octagon.Where(face => face.Normal.Count(component => Math.Abs(component) > 1e-9) == 1), cap => Assert.Equal(8, cap.OuterVertices!.Count));
        // Without it, three to a quarter.
        Assert.Equal(2 + 2 * 6 * 3, Faces(Round(), (Width, 2), (Height, 2), (Depth, 0.2)).Count);
    }

    // Each half has the faces of its own tags: four to the first, two to the second.
    [Fact]
    public void EachArcHasTheFacetsOfItsOwnFaces()
    {
        var faces = Faces(Round(new Dictionary<int, int> { [10] = 4, [11] = 4, [12] = 4, [13] = 2, [14] = 2, [15] = 2 }), (Width, 2), (Height, 2), (Depth, 0.2));

        Assert.Equal(2 + (4 + 2) * 3, faces.Count);
        Assert.All(faces.Where(face => face.Normal.Count(component => Math.Abs(component) > 1e-9) == 1), cap => Assert.Equal(6, cap.OuterVertices!.Count));
    }

    // The arc is cut the same along every segment, so faces the file cuts otherwise along them are not the faces of the sweep.
    [Fact]
    public void AnArcWhoseSegmentsHaveDifferentFacesIsRefused()
    {
        AssertRefused(Round(new Dictionary<int, int> { [10] = 4, [11] = 6, [12] = 4, [13] = 4, [14] = 4, [15] = 4 }), "unsupported-construct", "facets of curve -1 of sweep");
        // A segment with no face of the file does not say otherwise.
        Assert.Single(Built(Round(new Dictionary<int, int> { [10] = 4, [12] = 4, [13] = 4, [14] = 4, [15] = 4 })).Sweeps);
    }

    [Fact]
    public void AnArcWithAnEndHeldByNoAngleNeedsThatEndPlaced()
    {
        // Held: both ends; or one, and the other placed across each of its axes by a join and a locked dimension.
        Assert.Single(Built(Rounded()).Sweeps);
        Assert.Single(Built(Rounded(heldEnds: 1)).Sweeps);

        AssertRefused(Rounded(heldEnds: 1).Without(88), "unsupported-construct", "curve 75");
        AssertRefused(Rounded(heldEnds: 1).Without(88).Add(
            SyntheticFamily.Linear(88, 0, 12, [(82, 0, -1), (75, 0, 1)], [0], [-1], [0.1])), "unsupported-construct", "curve 75");
        AssertRefused(Rounded(heldEnds: 0), "unsupported-construct", "curve 75");
    }

    [Fact]
    public void AReferenceToASideFaceHoldsItsPlaceAlongTheSweep()
    {
        // The inner side face of the left segment held to a plane by a label, instead of the profile line it is swept from.
        var records = Pi().Without(87) with
        {
            Planes = [.. Pi().Planes, new(9, "RefPlane", 12, [-0.8, 0, 0], [1, 0, 0])],
        };
        records = records.Add(SyntheticFamily.Linear(40, 0, 8, [(2, 0, -1), (9, 0, -1)], [0], [Offset], [0.2]))
            .Add(SyntheticFamily.Alignment(41, 0, (9, 0, -1), (Sweep, SideTag(72, 61), -1)));

        var faces = Faces(records, (Width, 3), (Height, 4), (Offset, 0.5));

        Assert.Equal(0.6 * 0.25 * (2 * 4 + 3 - 4 * 0.2), Volume(faces), 1e-9);
    }

    // The inner face of the top segment is level: it holds the profile as far from that segment as it is from the plane.
    [Fact]
    public void AReferenceToASideFaceOfAnotherSegmentHoldsTheProfileAsFarFromIt()
    {
        var records = Pi().Without(87) with
        {
            Planes = [.. Pi().Planes, new(9, "RefPlane", 12, [0, 0, 1.8], [0, 0, 1])],
        };
        records = records.Add(SyntheticFamily.Linear(40, 2, 8, [(9, 0, -1), (8, 0, -1)], [0], [Offset], [0.2]))
            .Add(SyntheticFamily.Alignment(41, 2, (9, 0, -1), (Sweep, SideTag(72, 62), -1)));

        var faces = Faces(records, (Width, 3), (Height, 4), (Offset, 0.5));

        Assert.Equal(0.6 * 0.25 * (2 * 4 + 3 - 4 * 0.2), Volume(faces), 1e-9);
    }

    [Fact]
    public void AReferenceToAFaceAcrossTheNormalHoldsTheProfileLine()
    {
        var records = Pi().Without(85) with
        {
            Planes = [.. Pi().Planes, new(9, "RefPlane", 12, [0, 0.25, 0], [0, 1, 0])],
        };
        records = records.Add(SyntheticFamily.Linear(40, 1, 8, [(4, 0, -1), (9, 0, -1)], [0], [Offset], [0.25]))
            .Add(SyntheticFamily.Alignment(41, 1, (9, 0, -1), (Sweep, SideTag(73, 62), -1)));

        var faces = Faces(records, (Width, 2), (Height, 2), (Depth, 0.2), (Offset, 0.5));

        Assert.Equal(0.3 * 0.5 * (2 * 2 + 2 - 4 * 0.05), Volume(faces), 1e-9);
    }

    // Revit carries a profile with its path, so an unlocked dimension holds a profile line only from the profile's own side:
    // here the inner line, once from the centre plane of the family and once from the plane the profile is drawn from.
    [Fact]
    public void AnUnlockedDimensionFromOutsideHoldsNoPlaceOfAProfile()
    {
        var outside = Pi().Without(87).Add(SyntheticFamily.Linear(40, 0, 8, [(1, 0, -1), (72, 0, -1)], [0], [-1], [0.8]));
        var inside = Pi().Without(87).Add(SyntheticFamily.Linear(40, 0, 8, [(82, 0, -1), (72, 0, -1)], [0], [-1], [0.2]));

        Assert.Equal("underdetermined", Compute(outside, (Width, 3), (Height, 4)).Refusal?.Code);
        Assert.Equal(0.3 * 0.25 * (2 * 4 + 3 - 4 * 0.05), Volume(Faces(inside, (Width, 3), (Height, 4))), 1e-9);
    }

    // The top of the profile is measured by nothing but an unlocked length from a plane outside, which holds no place of a profile:
    // it stands where the file draws it while the plane of the path does. Nothing shows whether Revit carries it with that plane,
    // so a type that moves the plane is refused.
    [Fact]
    public void ATopOfAProfileThatNothingHoldsStandsWhileThePlaneOfThePathDoes()
    {
        var records = LooseTop();

        var faces = Faces(records, (Width, 3), (Height, 4), (Depth, 0.2), (Offset, 1));

        Assert.Equal(0.3 * 0.25 * (2 * 4 + 3 - 4 * 0.05), Volume(faces), 1e-9);
        Assert.Equal("unverified-anchor", Compute(records, (Width, 3), (Height, 4), (Depth, 0.2), (Offset, 2)).Refusal?.Code);
    }

    // The centre of the circle is tied across the segment it stands on to nothing: nothing shows that it goes with that segment,
    // so a type that moves the segment away from it is refused. An alignment to the plane the profile is drawn from, which goes
    // with the path, ties it. Across the plane of the path Revit was seen to carry such a circle (see below).
    [Theory]
    [InlineData(86, 4, 1)]
    public void ATypeThatMovesThePathAwayFromACircleNothingTiesToItIsRefused(int alignment, double width, double offset)
    {
        var tied = Round();
        tied = (tied with
        {
            Planes = [.. tied.Planes.Select(plane => plane.ElementId == 4 ? plane with { Origin = [0, -1, 0] } : plane),
                new(9, "RefPlane", 12, [0, 0, 0], [0, 1, 0])],
            Sweeps = [tied.Sweeps![0] with { PathHost = new(9, -1, -1) }],
        }).Add(SyntheticFamily.Linear(40, 1, 8, [(4, 0, -1), (9, 0, -1)], [0], [Offset], [1]));
        var loose = tied.Without(alignment);

        Assert.Null(Compute(tied, (Width, 3), (Height, 2), (Depth, 0.2), (Offset, 2)).Refusal);
        Assert.Null(Compute(loose, (Width, 2), (Height, 2), (Depth, 0.3), (Offset, 1)).Refusal);
        Assert.Equal("unverified-anchor", Compute(loose, (Width, width), (Height, 2), (Depth, 0.2), (Offset, offset)).Refusal?.Code);
    }

    // A circle on its path that nothing ties across the plane of the path goes with that plane, as Revit was seen to draw it:
    // the shape is the one the alignment to the plane the profile is drawn from gives.
    [Fact]
    public void ACircleOnThePathThatNothingTiesGoesWithThePlaneOfThePath()
    {
        var tied = Round();
        tied = (tied with
        {
            Planes = [.. tied.Planes.Select(plane => plane.ElementId == 4 ? plane with { Origin = [0, -1, 0] } : plane),
                new(9, "RefPlane", 12, [0, 0, 0], [0, 1, 0])],
            Sweeps = [tied.Sweeps![0] with { PathHost = new(9, -1, -1) }],
        }).Add(SyntheticFamily.Linear(40, 1, 8, [(4, 0, -1), (9, 0, -1)], [0], [Offset], [1]));
        IEnumerable<double> Corners(FamilyRecords records) => Faces(records, (Width, 3), (Height, 2), (Depth, 0.2), (Offset, 2))
            .SelectMany(face => face.OuterVertices!).SelectMany(corner => corner).Select(x => Math.Round(x, 9));

        Assert.Equal(Corners(tied), Corners(tied.Without(84)));
        // Not measured: a pinned circle, and a family loaded into the one that is read.
        var untied = tied.Without(84);
        Assert.Equal("unverified-anchor", Compute(untied with { Lines = [.. untied.Lines.Select(line => line with { Pinned = line.CircleId != null })] },
            (Width, 3), (Height, 2), (Depth, 0.2), (Offset, 2)).Refusal?.Code);
        Assert.Equal("unverified-anchor", Compute(tied.Without(84) with { IsLoadedFamily = true },
            (Width, 3), (Height, 2), (Depth, 0.2), (Offset, 2)).Refusal?.Code);
    }

    // A circle tied to the centre plane of the family stands where that puts it, wherever the plane of the path goes.
    [Fact]
    public void ACircleTiedOutsideTheProfileDoesNotHoldThePlaneOfThePath()
    {
        var records = Round();
        records = (records with
        {
            Planes = [.. records.Planes.Select(plane => plane.ElementId == 4 ? plane with { Origin = [0, -1, 0] } : plane),
                new(9, "RefPlane", 12, [0, 0, 0], [0, 1, 0]), new(10, "RefPlane", 4, [0, 0, 0], [0, 1, 0])],
            Sweeps = [records.Sweeps![0] with { PathHost = new(9, -1, -1) }],
        }).Without(84).Add(SyntheticFamily.Linear(40, 1, 8, [(4, 0, -1), (9, 0, -1)], [0], [Offset], [1]))
            .Add(SyntheticFamily.Alignment(84, 1, (10, 0, -1), (77, 1, -1)));

        Assert.Null(Compute(records, (Width, 2), (Height, 2), (Depth, 0.2), (Offset, 2)).Refusal);
        // An unlocked alignment ties it to nothing.
        records = records.Without(84).Add(SyntheticFamily.Alignment(84, 1, (10, 0, -1), (77, 1, -1)) with { SegmentFlags = [FamilyRules.UnlockedSegmentFlag] });
        Assert.Null(Compute(records, (Width, 2), (Height, 2), (Depth, 0.2), (Offset, 1)).Refusal);
        Assert.Equal("unverified-anchor", Compute(records, (Width, 2), (Height, 2), (Depth, 0.2), (Offset, 2)).Refusal?.Code);
    }

    // A bend of the path that is not where the profile stands moves nothing the profile holds: its radius may change while the
    // place of the profile stays where it is, and only a change of that place is refused.
    [Theory]
    [InlineData(84)]
    [InlineData(86)]
    public void ARadiusOfABendAwayFromTheProfileDoesNotRefuseTheType(int alignment)
    {
        var records = Bent().Without(alignment);

        Assert.Null(Compute(records, (Width, 2), (Height, 2), (Depth, 0.2), (Bend, 0.5)).Refusal);
        Assert.Null(Compute(records, (Width, 2), (Height, 2), (Depth, 0.2), (Bend, 0.8)).Refusal);
    }

    // An end of an arc that no angle holds is tied to the centre by the circle alone, which is no linear relation: the centre,
    // and the corner level with it, still go where that end does.
    [Fact]
    public void TheCentreOfAnArcGoesWithTheEndTheSketchHoldsAtNoAngle()
    {
        var records = HalfHeld(1.4);
        records = (records with
        {
            Planes = [.. records.Planes.Select(plane => plane.ElementId == 4 ? plane with { Origin = [0, -1, 0] } : plane),
                new(9, "RefPlane", 12, [0, 0, 0], [0, 1, 0])],
            Sweeps = [records.Sweeps![0] with { PathHost = new(9, -1, -1) }],
        }).Add(SyntheticFamily.Linear(40, 1, 8, [(4, 0, -1), (9, 0, -1)], [0], [Bend], [1]));

        Assert.Null(Compute(records, (Width, 40), (Height, 40), (Depth, 0.2), (Offset, 0.1 + 0.1 * Math.Cos(1.4)), (Bend, 2)).Refusal);
    }

    // The sketch holds the arc of the profile at one end and gives it neither a radius nor a centre: the arc goes with its two ends
    // as the file draws it, and a type that moves them apart is refused.
    [Fact]
    public void AnArcOfTheProfileHeldAtOneEndGoesWithItsEndsAsItIsDrawn()
    {
        var records = HalfHeld(1.4);
        double inside = 0.1 + 0.1 * Math.Cos(1.4);
        double Area(double depth, double offset) => Volume(Faces(records, (Width, 40), (Height, 40), (Depth, depth), (Offset, offset)));

        double drawn = Volume(Faces(Rounded(1.4), (Width, 40), (Height, 40), (Depth, 0.2)));
        Assert.Equal(drawn, Area(0.2, inside), 1e-9);
        // Five hundredths further in, the profile is wider by that over the height of its top, less what its mitres then lose.
        double top = 0.15 + 0.1 * Math.Sin(1.4);
        double added = Area(0.25, inside + 0.05) - drawn;
        Assert.InRange(added, 0.05 * top * (120 - 4), 0.05 * top * 120);
        Assert.NotNull(Compute(records, (Width, 40), (Height, 40), (Depth, 0.25), (Offset, inside)).Refusal);
    }

    // Whatever places both ends of an arc held at one of them gives it another radius when they move apart, which no radius of the
    // file says and Revit was not seen to do: a length that is locked or not, or nothing but the other end.
    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 0)]
    [InlineData(-1, 1)]
    public void ATypeThatGivesAnArcHeldAtOneEndAnotherRadiusIsRefused(int flags, int heldEnd)
    {
        var records = HalfHeld(1.4).Without(88)
            .Add(SyntheticFamily.Linear(88, 0, 12, [(82, 0, -1), (75, 0, 1)], [1], [-1], [0.1 + 0.1 * Math.Cos(1.4)])) with
        {
            ArcEndAngles = [new FamilyArcEndAngle(70, 75, heldEnd)],
        };
        if (flags >= 0) records = records.Add(SyntheticFamily.Linear(89, 1, 12, [(81, 0, -1), (75, 0, 0)], [flags], [-1], [0.15]));

        Assert.Null(Compute(records, (Width, 2), (Height, 3), (Depth, 0.2)).Refusal);
        Assert.NotNull(Compute(records, (Width, 2), (Height, 3), (Depth, 0.22)).Refusal);
    }

    // An arc aligned to such an arc has one radius with it, which still nothing gives, wherever the sketch holds that other arc.
    [Theory]
    [InlineData]
    [InlineData(1)]
    [InlineData(0, 1)]
    public void AnAlignmentToAnotherArcGivesAnArcHeldAtOneEndNoRadius(params int[] otherHeldEnds)
    {
        var records = HalfHeldPair() with
        {
            ArcEndAngles = [new FamilyArcEndAngle(70, 75, 0), .. otherHeldEnds.Select(end => new FamilyArcEndAngle(70, 76, end))],
        };
        // Two held ends and the radius of the first arc place the second: nothing else has to.
        if (otherHeldEnds.Length == 2) records = records.Without(87).Without(92);

        Assert.Null(Compute(records, (Width, 2), (Height, 3), (Depth, 0.2)).Refusal);
        Assert.Equal("unverified-anchor", Compute(records, (Width, 2), (Height, 3), (Depth, 0.22)).Refusal?.Code);
    }

    // A label gives the radius to the arc it measures and to the one aligned to that arc: a type that changes it is computed.
    [Theory]
    [InlineData(75)]
    [InlineData(76)]
    public void ALabelledRadiusReachesAnArcThroughAnAlignment(int labelled)
    {
        const long radius = 107;
        var records = HalfHeldPair().Without(88).Without(87);
        records = records with { RadialDimensions = [new(91, new(labelled, 0, -1), radius, 0.1, 8, 0, false, 0)] };

        var model = Built(records);
        Assert.Null(Compute(records, (Width, 2), (Height, 3), (Depth, 0.25), (radius, 0.12)).Refusal);
        var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 2, [Height] = 3, [Depth] = 0.25, [radius] = 0.12 });

        Assert.Null(solution.Refusal);
        var arcs = Assert.Single(model.Sweeps).Arcs!.SelectMany(loop => loop).OfType<FamilyArcSegment>().ToList();
        Assert.Equal(2, arcs.Count);
        Assert.All(arcs, arc => Assert.Equal(0.12, solution.Positions![arc.Radius], 9));
    }

    // A label moves the bottom of the profile and nothing holds its top: whether the top goes with it is not known.
    [Fact]
    public void ATypeThatMovesTheProfileUnderItsLooseTopIsRefused()
    {
        var records = Pi().Without(84).Without(85).Add(SyntheticFamily.Linear(84, 1, 8, [(81, 0, -1), (71, 0, -1)], [0], [Offset], [0]));

        Assert.Null(Compute(records, (Width, 2), (Height, 3), (Depth, 0.2), (Offset, 0)).Refusal);
        Assert.Equal("unverified-anchor", Compute(records, (Width, 2), (Height, 3), (Depth, 0.2), (Offset, 0.1)).Refusal?.Code);
    }

    // An unlocked alignment is of no plane that goes with the path: it leaves the top where the file draws it, and nothing shows
    // that Revit leaves it there when the plane of the path moves. So that type is refused, as it is without the alignment.
    [Fact]
    public void ATopThatOnlyAnUnlockedAlignmentHoldsIsRefusedWhereThePlaneOfThePathMoves()
    {
        var records = LooseTop().Without(41);
        records = (records with { Planes = [.. records.Planes, new(10, "RefPlane", 12, [0, 0.25, 0], [0, 1, 0])] })
            .Add(SyntheticFamily.Alignment(41, 1, (10, 0, -1), (73, 0, -1)) with { SegmentFlags = [0] });

        Assert.Null(Compute(records, (Width, 3), (Height, 4), (Depth, 0.2), (Offset, 1)).Refusal);
        Assert.Equal("unverified-anchor", Compute(records, (Width, 3), (Height, 4), (Depth, 0.2), (Offset, 1.1)).Refusal?.Code);
    }

    // The inner side of the profile is an arc that reaches 0.285 inside the path between corners 0.2 inside it.
    [Fact]
    public void AnArcOfTheProfileThatBulgesPastItsCornersFoldsANarrowSweep()
    {
        double reach = 0.15 + Math.Sqrt(0.05 * 0.05 + 0.125 * 0.125);

        Assert.Null(Compute(Bulged(), (Width, 2 * reach + 0.01), (Height, 2), (Depth, 0.2)).Refusal);
        Assert.Equal("degenerate-geometry", Compute(Bulged(), (Width, 2 * reach - 0.01), (Height, 2), (Depth, 0.2)).Refusal?.Code);
    }

    [Fact]
    public void OnlySideFacesAndPlanesAlongThePathTakePart()
    {
        AssertRefused(Pi().Add(SyntheticFamily.Alignment(40, 2, (7, 0, -1), (Sweep, 0, -1))),
            "unrecognized-reference", "tag 0 of element 50");
        AssertRefused(Pi().Add(SyntheticFamily.Alignment(40, 2, (7, 0, -1), (80, 0, -1))), "unsupported-construct", "plane 80");
    }

    [Fact]
    public void APathThatIsNotOneOfRightAnglesIsRefused()
    {
        var slanted = Pi().WithLine(62, line => line with { End = [1, 0, 2.5] })
            .WithLine(63, line => line with { Start = [1, 0, 2.5] });
        AssertRefused(slanted, "unsupported-construct", "62");
        var straight = Pi().WithLine(62, line => line with { End = [-1, 0, 3] })
            .WithLine(63, line => line with { Start = [-1, 0, 3], End = [-1, 0, 4] });
        AssertRefused(straight, "unsupported-construct", "path of 50");
        AssertRefused(Pi() with { Joints = Pi().Joints.Where(joint => joint.LineId != 61).ToList() },
            "unsupported-construct", "path of 50");
    }

    // A parameter that gives faces of a sweep their material is carried, as on a combination: it moves nothing.
    [Fact]
    public void AParameterThatGivesFacesOfASweepTheirMaterialIsCarried()
    {
        var model = Built(Pi() with { Associations = [new(Sweep, -1, 201), new(Sweep, -1, 201)] });

        Assert.Equal([201L], model.FaceMaterialParameters);
    }

    [Fact]
    public void ASlantedSideOfAProfileIsSweptAlongThePath()
    {
        var faces = Faces(SlantedSide(), (Width, 3), (Height, 4), (Depth, 0.3));

        // The area of the profile times the length of the path less four times how far inside the path its middle is.
        double area = 0.25 * (0.4 + 0.25) / 2;
        double moment = (0.25 * (0.3 * 0.3 + 0.3 * 0.15 + 0.15 * 0.15) / 3 - 0.25 * 0.1 * 0.1) / 2;
        Assert.Equal(area * (2 * 4 + 3) - 4 * moment, Volume(faces), 1e-9);
        // The two ends, a face over the whole path for each side level with it, and one for each leg of the other two sides.
        Assert.Equal(10, faces.Count);
        AssertFlatAndLookingOut(faces);
    }

    // The chamfer starts where a side level with the plane of the path stops: each keeps a face of its own, and the chamfer
    // one for each leg.
    [Fact]
    public void AChamferOfAProfileSweepsAPlaneOfItsOwnOnEachLeg()
    {
        var faces = Faces(Chamfered(), (Width, 3), (Height, 4), (Depth, 0.3));

        Assert.Equal(13, faces.Count);
        AssertFlatAndLookingOut(faces);
    }

    // The normal of each face is the one its outline runs round, and all its corners lie in the plane across it.
    private static void AssertFlatAndLookingOut(IReadOnlyList<GeoFace> faces) => Assert.All(faces, face =>
    {
        var ring = face.OuterVertices!;
        var area = new double[3];
        for (int i = 0; i < ring.Count; i++)
        {
            var (p, q) = (ring[i], ring[(i + 1) % ring.Count]);
            for (int k = 0; k < 3; k++) area[k] += (p[(k + 1) % 3] - q[(k + 1) % 3]) * (p[(k + 2) % 3] + q[(k + 2) % 3]);
        }
        double size = Math.Sqrt(area.Sum(component => component * component));
        for (int k = 0; k < 3; k++) Assert.Equal(area[k] / size, face.Normal[k], 1e-9);
        Assert.All((face.InnerVertices ?? []).Prepend(ring).SelectMany(corners => corners),
            corner => Assert.Equal(0, Enumerable.Range(0, 3).Sum(k => face.Normal[k] * (corner[k] - ring[0][k])), 1e-9));
    });

    [Fact]
    public void AProfileLineOutOfItsPlaneAnUnknownRecordAndAnotherAssociationRefuse()
    {
        AssertRefused(Pi().WithLine(73, line => line with { Start = [-0.8, 0.25, 0.1] }), "unsupported-construct", "73");
        AssertRefused(Pi().Add(new FamilyReferrer(83, "ProfileRefPlane", "ProfileRefPlane.m_masterPlaneId", 80)),
            "unrecognized-reference", "ProfileRefPlane 83");
        AssertRefused(Pi() with { Associations = [new(Sweep, (long)BuiltInParameter.EXTRUSION_END_PARAM, 200)] },
            "unrecognized-reference", "element 50");
    }

    [Fact]
    public void MaterialAndVisibilityParametersOfASweepAreCarried()
    {
        var sweep = Assert.Single(Built(Pi() with
        {
            Associations = [new(Sweep, (long)BuiltInParameter.MATERIAL_ID_PARAM, 200),
                new(Sweep, (long)BuiltInParameter.IS_VISIBLE_PARAM, 201)],
        }).Sweeps);

        Assert.Equal((200L, 201L), (sweep.MaterialParameterId, sweep.VisibilityParameterId));
    }

    [Theory]
    // The profile folds over the top of a path too narrow for it.
    [InlineData(3, 4, 1.6)]
    // The top segment is shorter than the profile reaches along it from both ends.
    [InlineData(0.5, 4, 0.3)]
    // A side shorter than the profile reaches down it.
    [InlineData(3, 0.2, 0.3)]
    public void ATypeThatFoldsTheSweepIsRefused(double width, double height, double depth)
    {
        var answer = Compute(Pi(), (Width, width), (Height, height), (Depth, depth));

        Assert.Equal("degenerate-geometry", answer.Refusal?.Code);
    }

    // A profile wholly to one side of its path reaches past each mitre, which hides from its corners that a segment has
    // turned round.
    [Fact]
    public void ATypeThatTurnsASegmentOfThePathRoundIsRefused()
    {
        Assert.Null(Compute(Outside(), (Width, 2), (Height, 2), (Depth, 0.1), (Offset, 0.5)).Refusal);

        var turned = Compute(Outside(), (Width, 2), (Height, 2), (Depth, 0.1), (Offset, 2.05));

        Assert.Equal("degenerate-geometry", turned.Refusal?.Code);
    }

    [Fact]
    public void CornersThatNoJoinMakesOneStayTogetherOrTheTypeIsRefused()
    {
        Assert.Single(Built(Split(0)).Sweeps.Single().Gaps);
        Assert.Null(Compute(Split(0), (Width, 2), (Height, 2), (Depth, 0.2), (Offset, 0)).Refusal);
        Assert.Equal("degenerate-geometry",
            Compute(Split(0), (Width, 2), (Height, 2), (Depth, 0.2), (Offset, 0.1)).Refusal?.Code);
        AssertRefused(Split(0.1), "inconsistent", "50");
    }

    [Fact]
    public void ASweepOfACombinationIsOneOfItsForms()
    {
        var model = Built(Pi() with { Combinations = [new(95, [Sweep])] });

        Assert.Equal([Sweep], Assert.Single(model.Combinations).Members);
    }

    // A corner of the path that is a quarter arc: the legs end where the arc starts and stops, and the profile turns about the centre
    // of the arc, each point of it on the circle of the radius of the arc less its distance to that side. The file cuts the arc in
    // divisions of 22.5 degrees, four to the quarter.
    [Fact]
    public void AQuarterArcOfThePathIsARowOfFlatFacesAboutItsCentre()
    {
        var faces = Faces(Bent(), 48, (Width, 2), (Height, 2), (Depth, 0.2), (Bend, 0.5));

        // Two ends; 24 faces for each half along each of three legs, and for each along the arc four times as many.
        Assert.Equal(2 + 2 * 24 * 3 + 2 * 24 * 4, faces.Count);
        // The arc of the top corner turns about (-0.5, 2 - 0.5) from the left leg to the top one; the top of the circle is where it is.
        for (int division = 0; division <= 4; division++)
        {
            double angle = Math.PI / 8 * division;
            double x = -0.5 - 0.5 * Math.Cos(angle), z = 1.5 + 0.5 * Math.Sin(angle);
            Assert.Contains(faces.SelectMany(face => face.OuterVertices!), corner =>
                Math.Abs(corner[0] - x) < 1e-9 && Math.Abs(corner[1] - 0.1) < 1e-9 && Math.Abs(corner[2] - z) < 1e-9);
        }
        // Every corner of the faces of the arc is within the profile of the circle about it.
        var ring = faces.Where(face => face.OuterVertices!.All(corner => corner[0] <= -0.4 + 1e-9 && corner[2] >= 1.5 - 1e-9)).ToList();
        Assert.Equal(2 * 24 * 4, ring.Count);
        Assert.All(ring.SelectMany(face => face.OuterVertices!), corner =>
        {
            double radius = Math.Sqrt(Math.Pow(corner[0] + 0.5, 2) + Math.Pow(corner[2] - 1.5, 2));
            Assert.InRange(radius, 0.4 - 1e-9, 0.6 + 1e-9);
        });
        // A circle of a 48-gon times the length of the path of its centre: the legs, and the arc in four chords of its quarter.
        double area = 48 * 0.5 * 0.1 * 0.1 * Math.Sin(2 * Math.PI / 48);
        double legs = (2 - 0.5) + (2 - 0.5) + 2;
        Assert.Equal(area * (legs + 4 * 0.5 * Math.Sin(Math.PI / 8)), Volume(faces), 1e-6);
        AssertFacetsFaceOut(ring);
    }

    // The same sweep, run from the other end: the path turns the other way about the arc.
    [Fact]
    public void TheFacetsOfAnArcFaceOutWhicheverWayThePathIsRun()
    {
        var bent = Bent();
        var sweep = bent.Sweeps![0];
        var backwards = bent with { Sweeps = [sweep with { Path = [.. sweep.Path.Reverse().Select(curve => curve with { Reversed = !curve.Reversed })] }] };
        var faces = Faces(backwards, 48, (Width, 2), (Height, 2), (Depth, 0.2), (Bend, 0.5));

        var ring = faces.Where(face => face.OuterVertices!.All(corner => corner[0] <= -0.4 + 1e-9 && corner[2] >= 1.5 - 1e-9)).ToList();
        Assert.Equal(2 * 24 * 4, ring.Count);
        AssertFacetsFaceOut(ring);
    }

    // Each facet of the arc about (-0.5, 1.5) faces out of the solid: away from the point of the centre line of the path (the circle
    // of the radius 0.5 about it) that is at its angle.
    private static void AssertFacetsFaceOut(IEnumerable<GeoFace> ring) =>
        Assert.All(ring, face =>
        {
            double[] middle = [.. Enumerable.Range(0, 3).Select(axis => face.OuterVertices!.Average(corner => corner[axis]))];
            double radial = Math.Sqrt(Math.Pow(middle[0] + 0.5, 2) + Math.Pow(middle[2] - 1.5, 2));
            double[] centre = [-0.5 + 0.5 * (middle[0] + 0.5) / radial, 0, 1.5 + 0.5 * (middle[2] - 1.5) / radial];
            double outward = Enumerable.Range(0, 3).Sum(axis => face.Normal[axis] * (middle[axis] - centre[axis]));
            Assert.True(outward > 0, $"facet at {middle[0]:F3}, {middle[2]:F3} faces into the solid");
        });

    [Fact]
    public void TheRadiusOfAnArcOfThePathShortensTheLegsItJoins()
    {
        double Length(double radius) => Volume(Faces(Bent(), 48, (Width, 2), (Height, 2), (Depth, 0.2), (Bend, radius)));
        double area = 48 * 0.5 * 0.1 * 0.1 * Math.Sin(2 * Math.PI / 48);

        Assert.Equal(area * ((2 - 0.8) + (2 - 0.8) + 2 + 4 * 0.8 * Math.Sin(Math.PI / 8)), Length(0.8), 1e-6);
        // At the width of the circle the arc has no inside.
        Assert.Equal("degenerate-geometry", Compute(Bent(), (Width, 2), (Height, 2), (Depth, 0.2), (Bend, 0.1)).Refusal?.Code);
        Assert.Equal("degenerate-geometry", Compute(Bent(), (Width, 2), (Height, 2), (Depth, 0.2), (Bend, 0.05)).Refusal?.Code);
        // Legs that the arc takes whole, or more; the top leg is shortened by a tenth more where its profile meets the right one.
        Assert.Equal("degenerate-geometry", Compute(Bent(), (Width, 2), (Height, 2), (Depth, 0.2), (Bend, 2)).Refusal?.Code);
        Assert.Equal("degenerate-geometry", Compute(Bent(), (Width, 2), (Height, 2), (Depth, 0.2), (Bend, 1.95)).Refusal?.Code);
        Assert.Null(Compute(Bent(), (Width, 2), (Height, 2), (Depth, 0.2), (Bend, 1.8)).Refusal);
    }

    // An arc that is the whole path: the legs that would run to its corner have no length, and the end faces stand at its ends.
    [Fact]
    public void AnArcThatIsTheWholePathHasEndFacesAtItsEnds()
    {
        var faces = Faces(Elbow(), 48, (Width, 2), (Height, 2), (Depth, 0.2), (Bend, 0.5));

        Assert.Equal(2 + 2 * 24 * 4, faces.Count);
        // It leaves the first end upwards and arrives at the second one towards the right.
        var start = Assert.Single(faces, face => face.Normal[2] < -0.99);
        var end = Assert.Single(faces, face => face.Normal[0] > 0.99);
        Assert.All(start.OuterVertices!, corner => Assert.Equal(0, corner[2], 1e-9));
        Assert.All(end.OuterVertices!, corner => Assert.Equal(-0.5, corner[0], 1e-9));
        Assert.Equal(48 * 0.5 * 0.1 * 0.1 * Math.Sin(2 * Math.PI / 48) * 4 * 0.5 * Math.Sin(Math.PI / 8), Volume(faces), 1e-6);
        // The radius is the parameter: the arc rises as far as it, and the circle reaches a tenth beyond.
        Assert.Equal(0.9, Faces(Elbow(), 48, (Width, 2), (Height, 2), (Depth, 0.2), (Bend, 0.8)).Max(face => face.OuterVertices!.Max(corner => corner[2])), 1e-9);
    }

    // The ends of an arc of a path are held by the angle the sketch holds them at, or by the line each is tangent to; one that is
    // neither may be turned by the solver of the sketch, which the model does not follow.
    [Fact]
    public void AnArcHeldAtOneEndAndKeptARoundCornerByTwoLockedLengthsNeedsNoTangent()
    {
        var model = Built(RoundCorner(0.5, 0.5));

        Assert.Single(model.Sweeps);
    }

    // One length, or a length that is not the radius, leaves the arc another turn.
    [Theory]
    [InlineData(0.5, null)]
    [InlineData(0.5, 0.4)]
    public void AnArcHeldAtOneEndWhoseLockedLengthsDoNotFixItIsRefused(double first, double? second) =>
        AssertRefused(RoundCorner(first, second), "unsupported-construct", "curve 65");

    // A stored tangent holds the other end as it always did, whatever the lengths say.
    [Fact]
    public void AnArcWithAStoredTangentAndTwoLockedLengthsIsStillBuilt()
    {
        var corner = RoundCorner(0.5, 0.5);

        var model = Built(corner with { Constraints = [.. corner.Constraints, new(60, "VarSketchTangentJoinConstrObj")] });

        Assert.Single(model.Sweeps);
    }

    // The arc of Bent held at its start only: each length runs from an end of it to the leg at the other end.
    private static FamilyRecords RoundCorner(double first, double? second)
    {
        var bent = Bent();
        FamilyDimensionRecord Locked(int id, int axis, int end, int leg, double length) =>
            SyntheticFamily.Linear(id, axis, 12, [(65, 0, end), (leg, 0, -1)], [FamilyRules.LockedSegmentFlag], [-1], [length]);
        return bent with
        {
            ArcEndAngles = [new(60, 65, 0)],
            Dimensions = [.. bent.Dimensions, Locked(95, 2, 0, 62, first),
                .. second is double other ? [Locked(96, 0, 1, 61, other)] : Array.Empty<FamilyDimensionRecord>()],
        };
    }

    [Fact]
    public void AnArcOfThePathHeldByNeitherAnAngleNorATangentIsRefused()
    {
        Assert.Single(Built(Bent()).Sweeps);
        Assert.Single(Built(Bent(tangents: true)).Sweeps);

        AssertRefused(Bent() with { ArcEndAngles = [new FamilyArcEndAngle(60, 65, 0)] }, "unsupported-construct", "curve 65");
        // A third tangent constraint has no end of an arc to hold.
        var tangent = Bent(tangents: true);
        AssertRefused(tangent with { Constraints = [.. tangent.Constraints, new(60, "VarSketchTangentJoinConstrObj")] },
            "unrecognized-reference", "VarSketchTangentJoinConstrObj of sketch 60");
        AssertRefused(Bent() with { ArcEndAngles = [] }, "unsupported-construct", "curve 65");
    }

    // An end that no angle holds is held by the tangent constraint only when it is joined to a leg of the path: the constraint
    // names no line, and the tangent to a line the path does not run along leaves the end free.
    [Fact]
    public void AnArcEndNoAngleHoldsIsHeldOnlyByAJointToALegOfThePath()
    {
        var elbow = Elbow();
        FamilySketchLine[] apart =
        [
            new(66, 60, true, [-1, 0, -1], [-1, 0, 0]), new(67, 60, true, [-0.5, 0, 0.5], [0.5, 0, 0.5]),
        ];
        var tangent = elbow with
        {
            Lines = [.. elbow.Lines, .. apart],
            Joints = [.. elbow.Joints, new(66, 1, 65, 0), new(65, 1, 67, 0)],
            ArcEndAngles = [],
            Constraints = [.. elbow.Constraints, new(60, "VarSketchTangentJoinConstrObj"), new(60, "VarSketchTangentJoinConstrObj")],
        };

        AssertRefused(tangent, "unsupported-construct", "curve 65");
    }

    // A tangent constraint names no line, so the count of them in the sketch is all the model has: the constraints of a fillet
    // elsewhere in the sketch are not those that hold the ends of the arc of the path.
    [Fact]
    public void ATangentConstraintOfAnotherArcOfTheSketchHoldsNoEndOfTheArcOfThePath()
    {
        var bent = Bent();
        var free = bent with { ArcEndAngles = [], Constraints = [.. bent.Constraints.Where(c => c.ClassName != "VarSketchArcEndAngleConstrObj")] };
        var arc = new FamilyArc([3.5, 0, 1], [1, 0, 0], [0, 0, 1], 0.5, Math.PI, Math.PI / 2);
        var fillet = free with
        {
            Lines = [.. free.Lines, new(66, 60, true, [3, 0, 0], [3, 0, 1]), new(67, 60, true, [3.5, 0, 1.5], [4.5, 0, 1.5]),
                new(68, 60, false, [3, 0, 1], [3.5, 0, 1.5], arc)],
            Joints = [.. free.Joints, new(66, 1, 68, 0), new(68, 1, 67, 0)],
        };

        // Nothing holds the ends of the arc of the path.
        AssertRefused(fillet, "unsupported-construct", "curve 65");
        // Two tangent constraints, the fillet's own, are as many as the ends that need one.
        AssertRefused(fillet with { Constraints = [.. fillet.Constraints, new(60, "VarSketchTangentJoinConstrObj"), new(60, "VarSketchTangentJoinConstrObj")] },
            "unrecognized-reference", "VarSketchTangentJoinConstrObj of sketch 60");
        // And the four that both arcs have hold the ends of the one of the path.
        Assert.Single(Built(fillet with { Constraints = [.. fillet.Constraints, .. Enumerable.Repeat(new FamilySketchConstraint(60, "VarSketchTangentJoinConstrObj"), 4)] }).Sweeps);
    }

    [Fact]
    public void AnArcOfThePathThatIsNoQuarterOrNoTangentOfItsLegsIsRefused()
    {
        // Three quarters, a half and an arc whose neighbour runs the other way along its axis.
        AssertRefused(Bent() with { Lines = [.. Bent().Lines.Select(line => line.Id == 65
            ? line with { Arc = line.Arc! with { EndAngle = Math.PI / 4 } } : line)] }, "unsupported-construct", "curve 65");
        AssertRefused(Bent() with { Lines = [.. Bent().Lines.Select(line => line.Id == 62
            ? line with { Start = [-0.5, 0, 2], End = [-1.5, 0, 2] } : line)] }, "unsupported-construct", "path of 50");
    }

    // A line of a profile carried round an arc of the path is a ring in a plane, a cylinder or a cone: the sweep closes up whatever
    // the number of facets, and the rings that stand in one plane are one face with the flat faces of the legs there.
    [Fact]
    public void AProfileOfLinesAlongAnArcIsBuiltFromRingsAndCylinders()
    {
        var square = PiOnABend();
        (long, double)[] values = [(Width, 2), (Height, 2), (Depth, 0.2), (Bend, 0.5)];
        var coarse = Faces(square, 48, values);
        Assert.True(Volume(coarse) > 0);
        Assert.Equal(Volume(coarse), Volume(Faces(square, 96, values)), 2);
        // Some lines of the profile are square to the axis of the arc: their rings are flat faces, not facets.
        Assert.Contains(coarse, face => face.Surface == null && face.OuterVertices!.Count > 4);
    }

    // A closed path of legs and arcs, which starts at a leg and ends on an arc, is a solid: it closes, and holds what the profile
    // sweeps along the path through the middle of its area (the chords of the arcs leave it a little short). A path that starts at an
    // arc is refused.
    [Fact]
    public void AClosedPathOfLegsAndArcsIsASolidThatCloses()
    {
        var records = RoundedFrame();
        var model = Built(records);
        Assert.Single(model.Sweeps);
        double[] values = [3, 2.5, 0.2, 0.5];
        var faces = Faces(records, (Width, values[0]), (Height, values[1]), (Depth, values[2]), (Bend, values[3]));
        // Closed: the volume does not depend on where the origin is.
        static double[] Moved(double[] point, double by) => [point[0] + by, point[1] + by, point[2] + by];
        double Shifted(double by) => Volume([.. faces.Select(face => new GeoFace(face.Origin, face.Normal)
        {
            OuterVertices = face.OuterVertices!.ConvertAll(point => Moved(point, by)),
            InnerVertices = face.InnerVertices?.ConvertAll(ring => ring.ConvertAll(point => Moved(point, by))),
        })]);
        Assert.Equal(Volume(faces), Shifted(7), 9);
        // The profile is 0.3 wide and 0.25 high, its middle 0.05 inside the path: 4 legs and 4 arcs of the radius 0.45 round it.
        double whole = 0.3 * 0.25 * (2 * (values[0] - 1) + 2 * (values[1] - 1) + 2 * Math.PI * 0.45);
        Assert.InRange(Volume(faces), 0.97 * whole, whole);
        // Every face is wound as its normal says.
        Assert.All(faces, face => Assert.True(Normal(face) > 0));
        // The reader starts such a path at a leg; one that starts at an arc is not built.
        var path = records.Sweeps![0].Path;
        AssertRefused(records with { Sweeps = [records.Sweeps[0] with { Path = [.. path.Skip(1), path[0]] }] }, "unsupported-construct", "path of 50");

        static double Normal(GeoFace face)
        {
            double x = 0, y = 0, z = 0;
            var ring = face.OuterVertices!;
            for (int i = 0; i < ring.Count; i++)
            {
                var (a, b) = (ring[i], ring[(i + 1) % ring.Count]);
                x += (a[1] - b[1]) * (a[2] + b[2]);
                y += (a[2] - b[2]) * (a[0] + b[0]);
                z += (a[0] - b[0]) * (a[1] + b[1]);
            }
            return x * face.Normal[0] + y * face.Normal[1] + z * face.Normal[2];
        }
    }

    // A line of the profile that is square to the axis of the arc is a ring in a plane, one parallel to it a cylinder: a type that
    // turns one into the other has other faces than the saved type, so it is refused.
    [Fact]
    public void ALineOfTheProfileThatChangesKindAlongAnArcIsRefused()
    {
        var model = Built(PiOnABend());
        var sweep = Assert.Single(model.Sweeps);
        double[] stored = [.. model.Variables.Select(variable => variable.Stored)];
        var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2, [Bend] = 0.5 });
        Assert.Null(solution.Refusal);
        Assert.True(FamilySweepBuilder.Holds(sweep, solution.Positions!, stored), $"unchanged {stored.Length} {solution.Positions!.Length}");
        // A line of the profile that a type shortens to nothing along the axis of the arc is a ring where it was a cylinder.
        var changed = false;
        int[] used = [.. sweep.Loops[0].SelectMany(corner => new[] { corner.X, corner.Y, corner.Z }).Where(variable => variable >= 0).Distinct()];
        foreach (int from in used)
            foreach (int to in used)
            {
                double[] moved = [.. solution.Positions!];
                moved[from] = moved[to];
                changed |= !FamilySweepBuilder.Holds(sweep, moved, stored);
            }
        Assert.True(changed);
    }

    // A line of the profile that leans where the saved one is parallel to the axis of the arc is a cone where it was a cylinder; one
    // that leans in the saved type may lean otherwise, and the sweep still closes.
    [Fact]
    public void ALineThatLeansWhereTheSavedOneDoesNotIsRefusedAlongAnArc()
    {
        var model = Built(PiOnABend());
        var sweep = Assert.Single(model.Sweeps);
        var solved = FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2, [Bend] = 0.5 }).Positions!;
        int along = sweep.Steps[sweep.On].Axis, u = (along + 1) % 3, v = (along + 2) % 3;
        static int Component(FamilyVertex corner, int axis) => axis == 0 ? corner.X : axis == 1 ? corner.Y : corner.Z;
        // The profile with a variable of its own at every corner (both results number them alike), the first one moved over.
        (FamilySweep Sweep, double[] Positions) Leaning(double lean)
        {
            var all = solved.ToList();
            var corners = sweep.Loops[0].Select((corner, i) =>
            {
                var variables = new int[3];
                variables[along] = Component(corner, along);
                all.Add(solved[Component(corner, u)] + (i == 0 ? lean : 0));
                variables[u] = all.Count - 1;
                all.Add(solved[Component(corner, v)]);
                variables[v] = all.Count - 1;
                return new FamilyVertex(variables[0], variables[1], variables[2]);
            }).ToList();
            return (sweep with { Loops = [corners] }, [.. all]);
        }
        var (square, saved) = Leaning(0);
        var (leaning, drawn) = Leaning(0.02);

        Assert.True(FamilySweepBuilder.Holds(square, saved, saved));
        Assert.False(FamilySweepBuilder.Holds(leaning, drawn, saved));
        Assert.False(FamilySweepBuilder.Holds(square, saved, drawn));
        Assert.True(FamilySweepBuilder.Holds(leaning, drawn, drawn));
        var faces = FamilySweepBuilder.Faces(leaning, drawn, 48);
        Assert.True(Volume(faces) > 0);
        Assert.Equal(Volume(faces), Volume([.. faces.Select(face => new GeoFace(face.Origin, face.Normal)
        {
            OuterVertices = face.OuterVertices!.ConvertAll(point => new[] { point[0] + 5, point[1] + 7, point[2] + 3 }),
            InnerVertices = face.InnerVertices?.ConvertAll(ring => ring.ConvertAll(point => new[] { point[0] + 5, point[1] + 7, point[2] + 3 })),
        })]), 9);
    }

    // The legs that no line of the file draws are as long as the arc takes of them: with the ends of the arc where they were placed, a
    // radius that is another one leaves a leg to stand where the file has none, which the sweep does not hold with.
    [Fact]
    public void ALegThatNoLineDrawsStaysWithoutLengthWhateverTheRadius()
    {
        var model = Built(Elbow());
        var sweep = Assert.Single(model.Sweeps);
        double[] stored = [.. model.Variables.Select(variable => variable.Stored)];
        int radius = Assert.Single(sweep.Bends, bend => bend >= 0);

        Assert.True(FamilySweepBuilder.Holds(sweep, stored, stored));
        foreach (double factor in new[] { 0.8, 1.2 })
        {
            double[] other = [.. stored];
            other[radius] *= factor;
            Assert.False(FamilySweepBuilder.Holds(sweep, other, stored), $"radius times {factor}");
        }
    }

    // A path of three arcs in a row has two legs of no length between them, so the leg that ends it is no neighbour of the leg
    // that starts it: where it is long enough to run back across that one the sweep folds over itself.
    [Fact]
    public void ALegThatArcsOfNoLengthSeparateFromAnotherStillKeepsClearOfIt()
    {
        var model = SyntheticSweep.Folded();
        var folded = Assert.Single(model.Sweeps);
        // The end of the path at x = -0.7, as saved, or at -1.5, where the last leg has gone back across the first.
        double[] Positions(double end)
        {
            double[] positions = [.. model.Variables.Select(variable => variable.Stored)];
            positions[^3] = end;
            return positions;
        }

        Assert.True(FamilySweepBuilder.Holds(folded, Positions(-0.7), Positions(-0.7)));
        Assert.False(FamilySweepBuilder.Holds(folded, Positions(-1.5), Positions(-0.7)));
    }

    [Fact]
    public void TheStoredFacesOfASweepAlongAnArcAreItsFacesAtTheStoredPositions()
    {
        var model = Built(Elbow());
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        // The file cuts the arc in the facets the sweep is cut in: one for one, each on the torus about the arc.
        var fine = FamilySweepBuilder.Faces(sweep, positions).Where(Curved).ToList();
        foreach (var face in fine)
            face.Surface = RvtIO.Internal.ExactSurface.RevolvedCircle([-0.5, 0, 0], [-1, 0, 0], [0, 0, 1], [0, 1, 0], 0.5, 0, 0.1);
        List<GeoFace> stored = [.. FamilySweepBuilder.Faces(sweep, positions).Where(face => !Curved(face)), .. fine];
        foreach (var face in stored) face.RenderStyleId = 7;
        string? Matched(IReadOnlyList<GeoFace> faces) => FamilySavedState.Match(model,
            new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2, [Bend] = 0.5 }, (_, _) => 0,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [Sweep] = faces }).Refusal?.Detail;

        Assert.Null(Matched(stored));
        // A torus of another radius about the arc, and a row of faces that stops short of the end.
        var wrong = stored.Select(face => face.Copy()).ToList();
        foreach (var face in wrong.Where(Curved))
            face.Surface = RvtIO.Internal.ExactSurface.RevolvedCircle([-0.5, 0, 0], [-1, 0, 0], [0, 0, 1], [0, 1, 0], 0.55, 0, 0.1);
        Assert.NotNull(Matched(wrong));
        Assert.NotNull(Matched([.. stored.Where(face => !Curved(face) || face.OuterVertices!.All(corner => corner[2] < 0.4))]));
    }

    // In the document of a loaded family a sweep whose parameter holds no material may store the one the host gives.
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void ASweepOfALoadedFamilyWithoutAMaterialMayStoreAny(bool loaded, bool reproduced)
    {
        var built = Built(Elbow());
        var sweep = Assert.Single(built.Sweeps);
        var model = built with { Sweeps = [sweep with { MaterialParameterId = 200 }] };
        var stored = FamilySweepBuilder.Faces(sweep, [.. built.Variables.Select(variable => variable.Stored)]);
        foreach (var face in stored.Where(Curved))
            face.Surface = RvtIO.Internal.ExactSurface.RevolvedCircle([-0.5, 0, 0], [-1, 0, 0], [0, 0, 1], [0, 1, 0], 0.5, 0, 0.1);
        foreach (var face in stored) face.RenderStyleId = 7;

        var refusal = FamilySavedState.Match(model,
            new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2, [Bend] = 0.5, [200] = -1 }, (_, _) => 0,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [Sweep] = stored }, loaded: loaded).Refusal;

        Assert.Equal(reproduced, refusal == null);
    }

    // The faces of a leaning branch are built in its turned frame and turned back: the stored ones, in the frame of the family,
    // are the faces of the sweep once turned back, and no others.
    [Fact]
    public void TheStoredFacesOfALeaningSweepAreItsFacesTurnedBack()
    {
        var model = Built(Pi());
        var leaning = Assert.Single(model.Sweeps) with { Lean = 0.6 };
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var stored = FamilySweepBuilder.Faces(leaning, positions);
        foreach (var face in stored) face.RenderStyleId = 7;
        string? Matched(IReadOnlyList<GeoFace> faces, double lean) => FamilySavedState.Match(model with { Sweeps = [leaning with { Lean = lean }] },
            new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2 }, (_, _) => 0,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [Sweep] = faces }).Refusal?.Detail;

        Assert.Null(Matched(stored, 0.6));
        // Faces of the sweep not turned, and turned by another angle, are not the stored ones.
        Assert.Equal($"element {Sweep}", Matched(stored, 0));
        Assert.Equal($"element {Sweep}", Matched(stored, 0.5));
    }

    // A parameter that holds no material (-1) leaves the faces the one their graphics style gives, which the file may also store
    // on them: the stored faces are those of the saved type when the style gives what they hold.
    [Fact]
    public void ASweepWhoseMaterialParameterHoldsNoMaterialIsStoredWithTheMaterialItsStyleGives()
    {
        var model = Built(Pi() with { Associations = [new(Sweep, (long)BuiltInParameter.MATERIAL_ID_PARAM, 200)] });
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var stored = FamilySweepBuilder.Faces(sweep, positions);
        foreach (var face in stored) face.RenderStyleId = 7;
        string? Matched(Func<GeoFace, int>? styled) => FamilySavedState.Match(model,
            new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2, [200] = -1 }, (_, _) => 0,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [Sweep] = stored }, styled).Refusal?.Detail;

        Assert.Null(Matched(_ => 7));
        // A style that gives another material, and no way to tell what the style gives.
        Assert.Equal($"element {Sweep}", Matched(_ => 8));
        Assert.Equal($"element {Sweep}", Matched(null));

        // Faces that store no material of their own are still the faces of that type, whatever material the style gives.
        foreach (var face in stored) face.RenderStyleId = null;
        Assert.Null(Matched(_ => 7));
        Assert.Null(Matched(null));
    }

    // An arc that is the whole path and turns through an angle a dimension of its own holds, the label of which is a parameter of
    // the type: the sketch holds the end where the path leaves the plane, the angle gives the other end.
    private static readonly (long, double)[] BendValues = [(Width, 2), (Height, 2), (Depth, 0.2), (Bend, 0.5)];

    private static (long, double)[] TurnedBy(double angle) => [.. BendValues, (SweepAngle, angle)];

    [Fact]
    public void TheAngleOfAnArcOfThePathThatADimensionOfItsOwnHoldsIsAVariableOfTheModel()
    {
        var model = Built(Turned(Math.PI / 4));
        var sweep = Assert.Single(model.Sweeps);

        var turn = Assert.IsType<FamilyTurn>(sweep.Turn);
        Assert.Equal(0.5, model.Variables[turn.Radius].Stored, 1e-9);
        Assert.Equal(Math.PI / 4, model.Variables[turn.Angle].Stored, 1e-9);
        // The label holds the angle (in radians, as the file keeps it); the path leaves upwards with the centre to the right.
        var label = Assert.Single(model.Equations, equation => equation.ParameterId == SweepAngle);
        Assert.Equal([new FamilyTerm(turn.Angle, 1)], label.Terms);
        Assert.Equal(new FamilyStep(2, 1), Assert.Single(sweep.Steps));
        Assert.Equal(new FamilyStep(0, 1), turn.Centre);
        Assert.Single(sweep.Path);
    }

    [Theory]
    [InlineData(90, 4)]
    [InlineData(45, 2)]
    [InlineData(60, 3)]
    [InlineData(180, 8)]
    // At most 22.5 degrees to a facet: exactly that is one, a little more is two.
    [InlineData(22.5, 1)]
    [InlineData(22.6, 2)]
    [InlineData(100, 5)]
    public void AnArcWhoseAngleIsAParameterIsARowOfFacetsAsFarAsItsAngleGoes(double degrees, int divisions)
    {
        double angle = degrees * Math.PI / 180;
        var faces = Faces(Turned(), 48, TurnedBy(angle));

        // Two end faces, and 24 faces for each half of the circle in each division of at most 22.5 degrees.
        Assert.Equal(2 + 2 * 24 * divisions, faces.Count);
        double area = 48 * 0.5 * 0.1 * 0.1 * Math.Sin(2 * Math.PI / 48);
        Assert.Equal(area * divisions * 0.5 * Math.Sin(angle / divisions), Volume(faces), 1e-6);
        // The path leaves (-1, 0, 0) upwards: that end face looks down, and the end face where the arc stops is square to the arc.
        var start = Assert.Single(faces, face => face.OuterVertices!.Count == 48 && Distance(Centre(face), [-1, 0, 0]) < 1e-9);
        Assert.Equal(-1, start.Normal[2], 1e-9);
        double[] stop = [-0.5 - 0.5 * Math.Cos(angle), 0, 0.5 * Math.Sin(angle)], tangent = [Math.Sin(angle), 0, Math.Cos(angle)];
        var end = Assert.Single(faces, face => face.OuterVertices!.Count == 48 && Distance(Centre(face), stop) < 1e-9);
        Assert.Equal(1, end.Normal[0] * tangent[0] + end.Normal[1] * tangent[1] + end.Normal[2] * tangent[2], 1e-9);
        Assert.All(end.OuterVertices!, corner =>
        {
            Assert.Equal(0, Enumerable.Range(0, 3).Sum(axis => (corner[axis] - stop[axis]) * tangent[axis]), 1e-9);
            Assert.Equal(0.1, Distance(corner, stop), 1e-9);
        });
        // Every facet of the arc is on the torus about the centre and faces out of it.
        Assert.All(faces.Where(face => face.OuterVertices!.Count == 4), face =>
        {
            double[] middle = [.. Enumerable.Range(0, 3).Select(axis => face.OuterVertices!.Average(corner => corner[axis]))];
            double radial = Math.Sqrt(Math.Pow(middle[0] + 0.5, 2) + Math.Pow(middle[2], 2));
            double[] line = [-0.5 + 0.5 * (middle[0] + 0.5) / radial, 0, 0.5 * middle[2] / radial];
            Assert.True(Enumerable.Range(0, 3).Sum(axis => face.Normal[axis] * (middle[axis] - line[axis])) > 0, $"facet at {middle[0]:F3}, {middle[2]:F3}");
        });
    }

    // An arc that is the whole path with no end held, drawn the same distance either side of a plane its centre is locked to: the
    // profile stands at the middle of the arc, which turns half of its angle each way, so the solid is the one of an arc held at an
    // end, turned about its centre.
    [Theory]
    [InlineData(90)]
    [InlineData(60)]
    [InlineData(150)]
    public void AnArcDrawnEitherSideOfAPlaneIsSweptFromItsMiddle(double degrees)
    {
        double angle = degrees * Math.PI / 180, half = angle / 2;
        var faces = Faces(Middle(angle), 48, TurnedBy(angle));
        var held = Faces(Turned(angle), 48, TurnedBy(angle));

        Assert.Equal(held.Count, faces.Count);
        Assert.Equal(Volume(held), Volume(faces), 1e-9);
        // The ends of the arc are caps square to it, half the angle from the profile either way; the profile has no cap.
        var caps = faces.Where(face => face.OuterVertices!.Count == 48).ToList();
        Assert.Equal(2, caps.Count);
        Assert.DoesNotContain(caps, cap => Distance(Centre(cap), [-1, 0, 0]) < 1e-9);
        foreach (int side in new[] { 1, -1 })
        {
            double[] end = [-0.5 - 0.5 * Math.Cos(half), 0, side * 0.5 * Math.Sin(half)];
            var cap = Assert.Single(caps, face => Distance(Centre(face), end) < 1e-9);
            // Each cap looks away from the arc: against the way it runs at the start, along it at the stop.
            Assert.Equal(0, Distance(cap.Normal, [Math.Sin(half), 0, side * Math.Cos(half)]), 1e-9);
        }
    }

    // The same turn at the saved angle in a type that gives the angle another value: the middle stays where the profile is.
    [Fact]
    public void TheMiddleOfAnArcStaysWhereTheProfileIsWhateverItsAngle()
    {
        var model = Built(Middle());
        foreach (double degrees in new[] { 40.0, 120.0 })
        {
            var solution = FamilySolver.Solve(model, new Dictionary<long, double>
                { [Width] = 2, [Height] = 2, [Depth] = 0.2, [Bend] = 0.5, [SweepAngle] = degrees * Math.PI / 180 });
            Assert.Null(solution.Refusal);
            var faces = FamilySweepBuilder.Faces(Assert.Single(model.Sweeps), solution.Positions!, 48);
            var ends = faces.Where(face => face.OuterVertices!.Count == 48).Select(Centre).ToList();
            Assert.Equal(2, ends.Count);
            // The ends are mirrored by the level and as far from the profile along X as the angle puts them.
            Assert.Equal(ends[0][2], -ends[1][2], 1e-9);
            Assert.Equal(-0.5 - 0.5 * Math.Cos(degrees * Math.PI / 360), ends[0][0], 1e-9);
        }
    }

    // What puts the ends of such an arc either side of the middle is the equality, the lock of the centre to its plane and the one
    // angle between the ends: with any of them gone, nothing says where the middle points, and the sweep is not computed.
    [Theory]
    [InlineData(94)]
    [InlineData(95)]
    public void AnArcWithNoEndHeldNeedsItsEqualityAndItsCentreOnThePlane(int dropped)
    {
        var records = Middle();
        var refused = records with { Dimensions = [.. records.Dimensions.Where(dimension => dimension.Id != dropped)] };
        var (model, refusal) = FamilyModelBuilder.Build(refused);
        Assert.Null(model);
        Assert.Equal("unsupported-construct", refusal!.Code);
        Assert.Contains("curve 65", refusal.Detail);
    }

    [Fact]
    public void AnArcWithNoEndHeldAndNoAngleOfItsOwnIsNotComputed()
    {
        var records = Middle();
        var (model, refusal) = FamilyModelBuilder.Build(records with { AngularDimensions = [] });
        Assert.Null(model);
        Assert.Equal("unsupported-construct", refusal!.Code);
    }

    // The model stands the profile at the middle of the arc: a file whose profile plane is anywhere else along the path is refused.
    [Theory]
    [InlineData(0.3)]
    [InlineData(1e-3)]
    public void AProfilePlaneThatIsNotAtTheMiddleOfAnArcWithNoEndHeldIsRefused(double lift)
    {
        var records = Middle();
        double[] Lift(double[] point) => [point[0], point[1], point[2] + lift];
        var sweep = records.Sweeps![0];
        var moved = records with
        {
            Lines = [.. records.Lines.Select(line => line.SketchId == 70
                ? line with { Start = Lift(line.Start), End = Lift(line.End), Arc = line.Arc == null ? null : line.Arc with { Center = Lift(line.Arc.Center) } } : line)],
            Sweeps = [sweep with { ProfileOrigin = Lift(sweep.ProfileOrigin),
                ProfilePlanes = [.. sweep.ProfilePlanes.Select(plane => plane.Normal[2] != 0 ? plane with { Origin = Lift(plane.Origin) } : plane)] }],
        };

        Assert.NotNull(Built(records));
        var (model, refusal) = FamilyModelBuilder.Build(moved);
        Assert.Null(model);
        Assert.Equal("unsupported-construct", refusal!.Code);
        Assert.Contains("profile of 50", refusal.Detail);
    }

    // A rectangle on a bent path has no arcs of its own to cut: the faces the file stores still say how the bend is cut.
    [Fact]
    public void AProfileOfStraightLinesOnAnArcIsCutAsTheFileCutsIt()
    {
        var model = Built(MiddleRectangle());
        var sweep = Assert.Single(model.Sweeps);
        Assert.Null(sweep.Arcs);
        var solution = FamilySolver.Solve(model, new Dictionary<long, double>
            { [Width] = 2, [Height] = 2, [Depth] = 0.2, [Bend] = 0.5, [SweepAngle] = Math.PI / 2 });
        Assert.Null(solution.Refusal);
        // The sides parallel to the axis of the arc are facets on cylinders about it.
        var stored = FamilySweepBuilder.Faces(sweep with { RingsByRule = true }, solution.Positions!);
        foreach (var face in stored.Where(face => face.OuterVertices!.Count == 4))
        {
            var radii = face.OuterVertices!.Select(corner => Math.Sqrt(Math.Pow(corner[0] + 0.5, 2) + corner[2] * corner[2])).ToList();
            if (radii.Max() - radii.Min() < 1e-9)
                face.Surface = RvtIO.Internal.ExactSurface.Cylinder([-0.5, 0, 0], [1, 0, 0], [0, 0, 1], [0, 1, 0], radii[0]);
        }

        var (cut, refusal) = FamilySweepBuilder.Cut(model, new Dictionary<int, IReadOnlyList<GeoFace>> { [sweep.ElementId] = stored });

        Assert.Null(refusal);
        Assert.True(Assert.Single(cut!.Sweeps).RingsByRule);
    }

    private static double[] Centre(GeoFace face) => [.. Enumerable.Range(0, 3).Select(axis => face.OuterVertices!.Average(corner => corner[axis]))];

    // The sweep is the same solid whichever way the arc is drawn and whichever end of it the path starts at: the profile stands at the
    // end the sketch holds, the one where the tangent runs along an axis.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void TheSameArcDrawnTheOtherWayRoundIsTheSameSolid(bool backwards, bool pathReversed)
    {
        var drawn = Turned(Math.PI / 4, backwards);
        if (backwards != pathReversed)
            drawn = drawn with { Sweeps = [drawn.Sweeps![0] with { Path = [new(65, pathReversed)] }] };
        var faces = Faces(drawn, 48, TurnedBy(Math.PI / 4));
        var expected = Faces(Turned(Math.PI / 4), 48, TurnedBy(Math.PI / 4));

        Assert.Equal(expected.Count, faces.Count);
        Assert.Equal(Volume(expected), Volume(faces), 1e-9);
        Assert.Equal(expected.Max(face => face.OuterVertices!.Max(corner => corner[2])), faces.Max(face => face.OuterVertices!.Max(corner => corner[2])), 1e-9);
        Assert.All(faces.Where(face => face.OuterVertices!.Count == 4), face =>
            Assert.Contains(expected, other => Distance(Centre(face), Centre(other)) < 1e-9 && Distance(face.Normal, other.Normal) < 1e-9));
    }

    // The faces of a tag along an arc are the facets of half the circle for each division of the angle, and the tag does not say how
    // many divisions the file cuts the arc in: the faces say (see CutOfAnArc below), so the count of a tag along an arc says nothing of
    // the facets, and no count of them is refused for it.
    [Theory]
    [InlineData(60, 25)]
    [InlineData(100, 12)]
    [InlineData(100, 13)]
    [InlineData(180, 7)]
    public void TheCountOfTheFacesTheFileStoresAlongAnArcSaysNothingOfItsFacets(double degrees, int count)
    {
        double angle = degrees * Math.PI / 180;
        var turned = Turned(angle);
        var counted = turned with
        {
            Sweeps = [turned.Sweeps![0] with { FaceFacets = new Dictionary<int, int> { [10] = count, [11] = count } }],
        };

        // Three facets to a quarter, as with no faces stored for it.
        Assert.Equal(Faces(turned, TurnedBy(angle)).Count, Faces(counted, TurnedBy(angle)).Count);
    }

    // Revit cuts an edge that is an arc into as many equal divisions as keep each chord within 1.5945 mm of it, and two at least; the
    // cases of 31 and 22 divisions are those of tubes Revit 2022 swept that bound that distance most closely.
    [Theory]
    [InlineData(180, 1240, 31)]
    [InlineData(120, 1285, 22)]
    [InlineData(90, 121.92, 5)]
    [InlineData(90, 182.88, 6)]
    [InlineData(30, 15, 2)]
    [InlineData(90, 0.5, 2)]
    public void AnArcEdgeIsCutByHowFarItsChordsMayBeFromIt(double degrees, double millimetres, int divisions) =>
        Assert.Equal(divisions, FamilySweepBuilder.ArcDivisions(degrees * Math.PI / 180, millimetres / 304.8));

    [Theory]
    [InlineData(18211807.29117827)] // 65536 divisions on both edges: their product wraps to zero in 32 bits.
    [InlineData(1e20)] // The chord angle rounds to zero.
    public void ExcessiveArcCutsAreRefusedBeforeBuildingFaces(double radius)
    {
        var model = Built(Turned(Math.PI));
        var sweep = SyntheticSweep.CutAs(Assert.Single(model.Sweeps), 12);
        var stored = model.Variables.Select(variable => variable.Stored).ToArray();
        var positions = (double[])stored.Clone();
        positions[sweep.Turn!.Value.Radius] = radius;

        Assert.False(FamilySweepBuilder.Holds(sweep, positions, stored));
        Assert.Equal("unsupported-construct", FamilySweepBuilder.Cut(sweep, positions, []).Refusal?.Code);
    }

    // The two edges of an arc of the profile are cut each in its own divisions; the facets run between the lines of both, and a corner
    // of an edge on a line of the other is on the chord of its own division there. The halves of this profile meet nearest to and
    // furthest from the centre of the arc: 0.5 ft and 0.7 ft, which a turn of a radian cuts in 4 and in 5.
    [Fact]
    public void AnArcOfTheProfileIsCutInTheDivisionsOfBothItsEdges()
    {
        var model = SyntheticSweep.Oriented(2, new FamilyStep(0, 1), 1);
        var sweep = SyntheticSweep.CutAs(Assert.Single(model.Sweeps), 6);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();

        var faces = FamilySweepBuilder.Faces(sweep, positions);

        // The point at the angle along the arc about (0.3, 0.4, 0.1), which starts towards -y and turns to +x.
        static double[] At(double angle, double radius) => [0.3 + radius * Math.Sin(angle), 0.4 - radius * Math.Cos(angle), 0.1];
        static double[] Chord(double[] from, double[] to, double part) => [.. from.Select((c, i) => c + part * (to[i] - c))];
        // Lines at 0, .2, .25, .4, .5, .6, .75, .8 and 1: eight divisions of twelve facets, and the two ends.
        Assert.Equal(2 + 12 * 8, faces.Count);
        var corners = faces.Where(face => face.OuterVertices!.Count == 4).SelectMany(face => face.OuterVertices!).ToList();
        void Has(double[] point) => Assert.Contains(corners, corner => Enumerable.Range(0, 3).All(i => Math.Abs(corner[i] - point[i]) < 1e-9));
        Has(Chord(At(0, 0.5), At(0.25, 0.5), 0.8));
        Has(Chord(At(0.2, 0.7), At(0.4, 0.7), 0.25));
        Has(At(0.25, 0.5));
    }

    // The corners of the edge nearest the centre lie on chords, inside its circle, which is outside the circle of the profile: the
    // faces with them are faces of the arc of the profile all the same. A corner nearer the centre than the chord is not.
    [Fact]
    public void FacesWithCornersOnTheChordsOfAnEdgeAreOfItsArcOfTheProfile()
    {
        var model = SyntheticSweep.Oriented(2, new FamilyStep(0, 1), 1);
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var stored = FamilySweepBuilder.Faces(SyntheticSweep.CutAs(sweep, 6), positions);
        var torus = RvtIO.Internal.ExactSurface.RevolvedCircle([0.3, 0.4, 0.1], [0, -1, 0], [1, 0, 0], [0, 0, 1], 0.6, 0, 0.1)!;
        foreach (var face in stored) face.RenderStyleId = 7;
        foreach (var face in stored.Where(face => face.OuterVertices!.Count == 4)) face.Surface = torus;
        (long, double)[] values = [(Bend, 0.6), (SweepAngle, 1)];

        var (cut, refusal) = FamilySweepBuilder.Cut(sweep, positions, stored);

        Assert.Null(refusal);
        Assert.All(cut!.Arcs!.SelectMany(loop => loop).OfType<FamilyArcSegment>(), arc => Assert.Equal(6, arc.Facets));
        Assert.Null(MatchedBy(model with { Sweeps = [cut] }, stored, values));
        // The corner on the inner chord at 0.2 of one face, moved on towards the centre.
        double[] on = [0.3 + 0.8 * 0.5 * Math.Sin(0.25), 0.4 - 0.5 * (0.2 + 0.8 * Math.Cos(0.25)), 0.1];
        bool Moved(double[] corner) => Enumerable.Range(0, 3).All(i => Math.Abs(corner[i] - on[i]) < 1e-9);
        var moved = stored.First(face => face.OuterVertices!.Any(Moved));
        moved.OuterVertices = [.. moved.OuterVertices!.Select(corner => Moved(corner)
            ? new[] { corner[0] - 0.01 * (corner[0] - 0.3), corner[1] - 0.03 * (corner[1] - 0.4), corner[2] } : corner)];

        Assert.Contains("sweep 50", FamilySweepBuilder.Cut(sweep, positions, stored).Refusal!.Detail);
    }

    // The file cuts an arc of the path by the chords of the edges of the arcs of the profile, and the circle of the profile in facets
    // of its own: its faces say how many facets, and that the arc is cut so.
    [Theory]
    [InlineData(90, 12)]
    [InlineData(90, 8)]
    [InlineData(60, 9)]
    [InlineData(180, 12)]
    [InlineData(45, 6)]
    public void TheCutOfAnArcIsReadFromTheFacesTheFileStoresForIt(double degrees, int facets)
    {
        double angle = degrees * Math.PI / 180;
        var model = Built(Turned(angle));
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var stored = StoredOnTorus(SyntheticSweep.CutAs(sweep, facets), positions);

        var (cut, refusal) = FamilySweepBuilder.Cut(sweep, positions, stored);

        Assert.Null(refusal);
        Assert.True(cut!.RingsByRule);
        Assert.All(cut.Arcs!.SelectMany(loop => loop).OfType<FamilyArcSegment>(), arc => Assert.Equal(facets, arc.Facets));
        // The sweep cut so is the stored one, face for face; cut as the model has it (three facets to a quarter, at most 22.5 degrees
        // to a division) it is not.
        Assert.Null(MatchedBy(model with { Sweeps = [cut] }, stored, [.. BendValues, (SweepAngle, angle)]));
        Assert.NotNull(MatchedBy(model, stored, [.. BendValues, (SweepAngle, angle)]));
        // A face more than the sweep has, and one less, are not the stored faces either.
        var facet = stored.First(face => face.Surface != null);
        Assert.NotNull(MatchedBy(model with { Sweeps = [cut] }, [.. stored, facet.Copy()], [.. BendValues, (SweepAngle, angle)]));
        Assert.NotNull(MatchedBy(model with { Sweeps = [cut] }, [.. stored.Where(face => !ReferenceEquals(face, facet))],
            [.. BendValues, (SweepAngle, angle)]));
    }

    // A facet whose corners at the cut lie elsewhere on the surface it is on is not the facet of the sweep, though the faces round it
    // are: the faces are compared by their corners, and not by the surface they are on.
    [Fact]
    public void AFaceWithACornerMovedOnItsSurfaceIsNotTheStoredFace()
    {
        var model = Built(Turned(Math.PI / 2));
        var sweep = SyntheticSweep.CutAs(Assert.Single(model.Sweeps), 12);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var stored = StoredOnTorus(sweep, positions);
        var held = model with { Sweeps = [sweep] };
        (long, double)[] values = [.. BendValues, (SweepAngle, Math.PI / 2)];
        Assert.Null(MatchedBy(held, stored, values));

        // The corners of one facet at 45 degrees, where it meets the facet beside it, are at 50 instead.
        var moved = stored.First(candidate => candidate.Surface != null
            && candidate.OuterVertices!.Any(corner => MovedCorner(corner, 45, 50) != corner));
        moved.OuterVertices = [.. moved.OuterVertices!.Select(corner => MovedCorner(corner, 45, 50))];

        Assert.NotNull(MatchedBy(held, stored, values));
    }

    // The corners of the faces the file stores at the end of an arc of half a turn come out a hair past it, on the other side of the
    // circle: they are at the end all the same.
    [Theory]
    [InlineData(0)]
    [InlineData(4e-7)]
    [InlineData(-4e-7)]
    public void TheFacesOfAnArcOfHalfATurnReachItsEndWithinTheToleranceFromEitherSide(double past)
    {
        var model = Built(Turned(Math.PI));
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var stored = StoredOnTorus(SyntheticSweep.CutAs(sweep, 12), positions);
        // The arc ends at x = 0 on the level, where it looks down: a corner past it is lower.
        foreach (var face in stored.Where(face => face.OuterVertices!.Count == 4))
            face.OuterVertices = [.. face.OuterVertices!.Select(corner =>
                corner[0] > -0.4 && Math.Abs(corner[2]) < 1e-9 ? new[] { corner[0], corner[1], corner[2] - past } : corner)];

        var (cut, refusal) = FamilySweepBuilder.Cut(sweep, positions, stored);

        Assert.Null(refusal);
        Assert.True(cut!.RingsByRule);
    }

    // The circle is cut in the same facets round every arc of the path: arcs whose faces say otherwise are refused.
    [Fact]
    public void ArcsWhoseFacesCutTheCircleInDifferentFacetsAreRefused()
    {
        var model = SyntheticSweep.Folded();
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        // The arc that leaves the left leg in twelve facets to a half, the others in eight.
        static bool First(GeoFace face) =>
            face.OuterVertices!.Average(corner => corner[0]) < -0.5 && face.OuterVertices!.Average(corner => corner[2]) > 1.5;
        var twelve = StoredOnTorus(SyntheticSweep.CutAs(sweep, 12), positions, [-0.5, 0, 1.5]);
        var eight = StoredOnTorus(SyntheticSweep.CutAs(sweep, 8), positions, [-0.5, 0, 1.5]);
        Assert.Null(FamilySweepBuilder.Cut(sweep, positions, twelve).Refusal);

        var (cut, refusal) = FamilySweepBuilder.Cut(sweep, positions,
            [.. twelve.Where(face => First(face) && face.OuterVertices!.Count == 4), .. eight.Where(face => !First(face) && face.OuterVertices!.Count == 4)]);

        Assert.Null(cut);
        Assert.Contains("sweep 50", refusal!.Detail);
    }

    // A type that turns the arc through another angle cuts it anew by the chords of its edges. The halves of this profile meet above
    // and below the path, so both edges are as far from the centre as the path, 0.6 ft.
    [Theory]
    [InlineData(90, 6)]
    [InlineData(60, 4)]
    [InlineData(30, 2)]
    [InlineData(180, 12)]
    public void AnArcCutByItsFacesIsCutByTheChordsForTheAngleOfTheType(double degrees, int divisions)
    {
        var model = SyntheticSweep.Oriented(1, new FamilyStep(0, 1), 1);
        var sweep = SyntheticSweep.CutAs(Assert.Single(model.Sweeps), 6);
        var solution = FamilySolver.Solve(model,
            new Dictionary<long, double> { [Bend] = 0.6, [SweepAngle] = degrees * Math.PI / 180 });
        Assert.Null(solution.Refusal);

        var faces = FamilySweepBuilder.Faces(sweep, solution.Positions!);

        Assert.Equal(2 + 12 * divisions, faces.Count);
    }

    // Cut smooth, every corner is on the surface: corners on the chords of an edge, beside those that are on it, would show as a
    // groove along the edge. All the arcs of the profile are cut in the divisions of the finest edge.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASmoothArcCutByItsFacesIsOnItsSurface(bool hollow)
    {
        var model = SyntheticSweep.Oriented(2, new FamilyStep(0, 1), 1, hollow: hollow);
        var sweep = SyntheticSweep.CutAs(Assert.Single(model.Sweeps), 6);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();

        var faces = FamilySweepBuilder.Faces(sweep, positions, 720);

        // The arc of 0.6 ft turns about (0.3, 0.4) in the plane z = 0.1; the profile is a circle of 0.1 about it, and one of 0.05
        // within that.
        Assert.All(faces.SelectMany(face => face.OuterVertices!), corner =>
        {
            double radial = Math.Sqrt(Math.Pow(corner[0] - 0.3, 2) + Math.Pow(corner[1] - 0.4, 2)) - 0.6;
            double tube = Math.Sqrt(radial * radial + Math.Pow(corner[2] - 0.1, 2));
            Assert.True(Math.Abs(tube - 0.1) < 1e-9 || hollow && Math.Abs(tube - 0.05) < 1e-9, $"{tube}");
        });
        // By its chords the edge furthest from the centre, of 0.7 ft, is cut in five. Shown, no division of the radian turns
        // more than the 6 degrees to which the faces of the file are smoothed: ten of them, in every arc of the profile.
        Assert.Equal(2 + (hollow ? 2 : 1) * 720 * 10, faces.Count);
    }

    // Faces cut in other divisions than the chords of the edges give are not a cut of the arc: it is refused.
    [Fact]
    public void AnArcWhoseFacesAreNotCutByTheChordsOfItsEdgesIsRefused()
    {
        var model = Built(Turned(Math.PI / 2));
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        // Four divisions of 22.5 degrees.
        var stored = StoredOnTorus(SyntheticSweep.CutAs(sweep, 12) with { RingsByRule = false }, positions);

        var (cut, refusal) = FamilySweepBuilder.Cut(sweep, positions, stored);

        Assert.Null(cut);
        Assert.Equal("unsupported-construct", refusal!.Code);
        Assert.Contains("sweep 50", refusal.Detail);
    }

    // An arc the file says nothing of is cut in a division at least, however little it turns.
    [Fact]
    public void AnArcIsCutInOneDivisionAtLeast() => Assert.Equal(1, FamilySweepBuilder.Divisions(1e-12));

    // The file may store no face of a ring, or none on one of the arcs of the profile: nothing is read of what is not there (the
    // faces that are missing are why the sweep is not the stored one, where its faces are compared). The ring is cut as the others
    // are, and the arc keeps the facets it has.
    [Fact]
    public void ARingTheFileStoresNoFaceOfIsCutAsTheOthersAndAnArcOfTheProfileKeepsItsFacets()
    {
        var folded = SyntheticSweep.Folded();
        var sweep = Assert.Single(folded.Sweeps);
        var positions = folded.Variables.Select(variable => variable.Stored).ToArray();
        var stored = StoredOnTorus(SyntheticSweep.CutAs(sweep, 12), positions, [-0.5, 0, 1.5]);

        // The second arc of the path runs from 90 to 180 degrees about the centre, the third from 180 to 270 (which comes out negative).
        var (cut, refusal) = FamilySweepBuilder.Cut(sweep, positions,
            [.. stored.Where(face => face.Surface == null || AngleAbout(face, -0.5, 1.5) <= 90)]);

        Assert.Null(refusal);
        Assert.True(cut!.RingsByRule);

        // The elbow with the faces of one half of its circle only: the other half has no face to say how many facets it is cut in.
        var model = Built(Turned(Math.PI / 2));
        var elbow = Assert.Single(model.Sweeps);
        positions = [.. model.Variables.Select(variable => variable.Stored)];
        int own = elbow.Arcs![0].OfType<FamilyArcSegment>().First().Facets;
        var half = StoredOnTorus(SyntheticSweep.CutAs(elbow, 12), positions);
        (cut, refusal) = FamilySweepBuilder.Cut(elbow, positions,
            [.. half.Where(face => face.Surface == null || face.OuterVertices!.Average(corner => corner[1]) < 0)]);

        Assert.Null(refusal);
        Assert.NotEqual(12, own);
        Assert.Equal([own, 12], cut!.Arcs!.SelectMany(loop => loop).OfType<FamilyArcSegment>().Select(arc => arc.Facets).Order());
    }

    // The angle (degrees) of the middle of a face about the centre (x, 0, z) of an arc that starts at the angle 0 straight out to the
    // left of it and goes up: the angle the corners of Turned and Folded are at.
    private static double AngleAbout(GeoFace face, double x, double z) =>
        Math.Atan2(face.OuterVertices!.Average(corner => corner[2]) - z, -(face.OuterVertices!.Average(corner => corner[0]) - x)) * 180 / Math.PI;

    // The corner of Turned moved on its circle about the arc (centre -0.5, 0, 0, starting at -1, 0, 0 and going up) from one angle
    // (degrees) to another: unmoved unless it is at the first.
    private static double[] MovedCorner(double[] corner, double from, double to)
    {
        double radial = Math.Sqrt(Math.Pow(corner[0] + 0.5, 2) + corner[2] * corner[2]);
        if (Math.Abs(Math.Atan2(corner[2], -(corner[0] + 0.5)) * 180 / Math.PI - from) > 1e-6) return corner;
        double angle = to * Math.PI / 180;
        return [-0.5 - radial * Math.Cos(angle), corner[1], radial * Math.Sin(angle)];
    }

    // Along the legs of a path the circle is cut in as many facets as round its arcs, and the legs themselves have faces that the arc
    // need not match: where they do not, the sweep is not the stored one.
    [Fact]
    public void TheFacesAlongTheLegsOfAPathAreOfAsManyFacetsAsTheFacesRoundItsArc()
    {
        var model = Built(Bent());
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var stored = StoredBent(SyntheticSweep.CutAs(sweep, 8), positions);

        var (cut, refusal) = FamilySweepBuilder.Cut(sweep, positions, stored);

        Assert.Null(refusal);
        Assert.True(cut!.RingsByRule);
        Assert.All(cut.Arcs!.SelectMany(loop => loop).OfType<FamilyArcSegment>(), arc => Assert.Equal(8, arc.Facets));
        Assert.Null(MatchedBy(model with { Sweeps = [cut] }, stored, BendValues));
        // The same arc with legs of twelve facets to a half: the arc is read from its own faces, and the legs are not the stored ones.
        var legs = StoredBent(SyntheticSweep.CutAs(sweep, 12), positions).Where(face => !OnArc(face));
        List<GeoFace> mixed = [.. stored.Where(OnArc), .. legs];
        var (again, why) = FamilySweepBuilder.Cut(sweep, positions, mixed);
        Assert.Null(why);
        Assert.NotNull(MatchedBy(model with { Sweeps = [again!] }, mixed, BendValues));
    }

    // The faces of a model are cut where the faces of the file are: the sweeps of the model with their cut, and a sweep with no faces
    // stored for it as it was.
    [Fact]
    public void TheCutOfAModelIsTheCutOfItsSweeps()
    {
        var model = Built(Turned(Math.PI / 2));
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var stored = StoredOnTorus(SyntheticSweep.CutAs(sweep, 12), positions);

        var (cut, refusal) = FamilySweepBuilder.Cut(model,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [Sweep] = stored });
        var (same, none) = FamilySweepBuilder.Cut(model, new Dictionary<int, IReadOnlyList<GeoFace>>());

        Assert.Null(refusal);
        Assert.True(Assert.Single(cut!.Sweeps).RingsByRule);
        Assert.Null(none);
        Assert.Same(model, same);
    }

    // The stored state of a sweep whose arc the file cuts as the model does not is reproduced by the model cut as its faces say: the
    // cut model is what the stored faces are, and the uncut one is not.
    [Fact]
    public void TheStoredStateOfASweepIsReproducedWithTheCutOfItsFaces()
    {
        var model = Built(Turned(Math.PI / 2));
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var stored = new Dictionary<int, IReadOnlyList<GeoFace>>
        {
            [Sweep] = StoredOnTorus(SyntheticSweep.CutAs(sweep, 12), positions),
        };
        var values = new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2, [Bend] = 0.5, [SweepAngle] = Math.PI / 2 };

        var (cut, faces, refusal) = FamilySavedState.Reproduce(model, values, (_, _) => 0, stored);

        Assert.Null(refusal);
        Assert.True(Assert.Single(cut!.Sweeps).RingsByRule);
        Assert.Contains((Sweep, FamilySweepBuilder.SideKey), faces!.Keys);
        Assert.NotNull(FamilySavedState.Match(model, values, (_, _) => 0, stored).Refusal);
        // A cut that is no cut is why it is not reproduced.
        foreach (var face in stored[Sweep].Where(face => face.OuterVertices!.Count == 4))
            face.OuterVertices = [.. face.OuterVertices!.Select(corner => MovedCorner(corner, 60, 45))];
        var (none, _, why) = FamilySavedState.Reproduce(model, values, (_, _) => 0, stored);
        Assert.Null(none);
        Assert.Equal("unsupported-construct", why!.Code);
    }

    // A family document is computed from the model cut as the faces of its file cut it, in the saved type and in every other: the
    // saved type is the stored faces, and one that turns the arc through another angle is cut by the same chords. The
    // end faces the file stores looking into the solid are so in every type too.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFamilyOfAFileIsComputedFromTheModelCutAsItsFacesCutIt(bool capsTurned)
    {
        var records = Turned(Math.PI / 2);
        var model = Built(records);
        var uncut = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var plain = SyntheticSweep.CutAs(uncut, 12);
        var cut = plain with { CapsTurned = capsTurned ? FamilyEnds.Both : FamilyEnds.None };
        var faces = StoredOnTorus(plain, positions);
        if (capsTurned) foreach (var cap in faces.Take(2)) FamilySavedState.TurnedOver(cap);
        var geometry = new GeometryData();
        geometry.Faces.AddRange(faces);
        var info = new RevitFileInfo { IsStandaloneFamily = true };
        info.Elements.Add(new Element { Id = Sweep, UniqueId = "x" + Sweep, Geometry = geometry });
        (long Id, double Value)[] saved = [(Width, 2), (Height, 2), (Depth, 0.2), (Bend, 0.5), (SweepAngle, Math.PI / 2)];
        (long Id, double Value)[] other = [(Width, 2), (Height, 2), (Depth, 0.2), (Bend, 0.5), (SweepAngle, Math.PI / 3)];
        RvtFamilyType Type(string name, (long Id, double Value)[] values) => new(name,
            [.. values.Select(value => new Parameter { Id = (int)value.Id, StorageType = StorageType.Double, Value = value.Value })]);
        info.Family = new FamilyData
        {
            Elements = [new FamilyElementFacts(Sweep, "SweepElem", true, true, false, true, false)],
            Types = new(0, [Type("saved", saved), Type("other", other)]),
            Records = records,
        };
        var document = RvtDocument.FromInfo(info);
        int Triangles(RvtFamilyTypeMeshes shape) => shape.Elements!.Sum(element => element.Meshes.Sum(mesh => mesh.Indices.Length / 3));
        RvtFamilyTypeMeshes Shape(FamilySweep sweep, (long Id, double Value)[] values) => ElementMeshes.ComputeShape(
            FamilyTypeProgramTests.Prepared(model with { Sweeps = [sweep] }), records, values.ToDictionary(value => value.Id, value => value.Value),
            _ => 0, 0);
        // The cut model is not the uncut one: the triangles of the saved type say which of them the family is computed from.
        Assert.NotEqual(Triangles(Shape(uncut, saved)), Triangles(Shape(cut, saved)));

        var computed = ElementMeshes.ComputeFamilyType(document, 0);
        var another = ElementMeshes.ComputeFamilyType(document, 1);

        Assert.True(computed.Refusal == null, computed.Refusal?.Detail);
        Assert.True(another.Refusal == null, another.Refusal?.Detail);
        Assert.Equal(Triangles(Shape(cut, saved)), Triangles(computed));
        Assert.Equal(Triangles(Shape(cut, other)), Triangles(another));
        // The end faces look the way the file has them: the normals of the computed meshes are those of the model that has them so.
        double[] Normals(RvtFamilyTypeMeshes shape) => [.. shape.Elements!.SelectMany(element => element.Meshes)
            .SelectMany(mesh => mesh.Normals.Select(value => (double)value))];
        Assert.Equal(Normals(Shape(cut, saved)), Normals(computed));
        Assert.Equal(Normals(Shape(cut, other)), Normals(another));
        Assert.NotEqual(Normals(Shape(plain with { CapsTurned = capsTurned ? FamilyEnds.None : FamilyEnds.Both }, other)), Normals(another));
    }

    // The file stores the end faces of a sweep of a circle looking into the solid, as it does the caps of an extrusion of one (its
    // faces of the sides are compared by their corners, so these are the faces that tell the way): a sweep whose stored end faces are
    // those it builds, turned over, both of them, has them so in every type.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheEndFacesOfASweepAreReadAsTheFileStoresThemTurnedOver(bool onAnArc)
    {
        var model = Built(onAnArc ? Turned(Math.PI / 2) : Rounded());
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var values = new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2, [Bend] = 0.5, [SweepAngle] = Math.PI / 2 };
        var stored = onAnArc ? StoredOnTorus(SyntheticSweep.CutAs(sweep, 12), positions) : Stored(model);
        Assert.All(stored.Take(2), cap => Assert.Null(cap.Surface));
        var held = new Dictionary<int, IReadOnlyList<GeoFace>> { [Sweep] = stored };

        // Built as the file says nothing of, they are as the model has them.
        var (outward, _, none) = FamilySavedState.Reproduce(model, values, (_, _) => 0, held);
        Assert.Null(none);
        Assert.Equal(FamilyEnds.None, Assert.Single(outward!.Sweeps).CapsTurned);

        foreach (var cap in stored.Take(2)) FamilySavedState.TurnedOver(cap);
        Assert.NotNull(FamilySavedState.Match(model, values, (_, _) => 0, held).Refusal);
        var (cut, faces, refusal) = FamilySavedState.Reproduce(model, values, (_, _) => 0, held);

        Assert.Null(refusal);
        var read = Assert.Single(cut!.Sweeps);
        Assert.Equal(FamilyEnds.Both, read.CapsTurned);
        Assert.Contains((Sweep, FamilySweepBuilder.SideKey), faces!.Keys);
        // Every type has them so: the first two faces are the end faces, which the sweep builds before any other.
        (long Id, double Value)[] other = onAnArc ? [(Width, 2), (Height, 2), (Depth, 0.3), (Bend, 0.5), (SweepAngle, Math.PI / 3)]
            : [(Width, 3), (Height, 4), (Depth, 0.2)];
        var solution = FamilySolver.Solve(cut, other.ToDictionary(item => item.Id, item => item.Value));
        Assert.Null(solution.Refusal);
        var turned = FamilySweepBuilder.Faces(read, solution.Positions!).Take(2).ToList();
        var plain = FamilySweepBuilder.Faces(read with { CapsTurned = FamilyEnds.None }, solution.Positions!).Take(2).ToList();
        foreach (var (own, theirs) in turned.Zip(plain))
        {
            Assert.Equal(theirs.Normal.Select(value => -value), own.Normal);
            Assert.Equal(theirs.OuterVertices!.AsEnumerable().Reverse(), own.OuterVertices!);
            Assert.Equal(theirs.InnerVertices?.Select(hole => hole.AsEnumerable().Reverse().ToList()), own.InnerVertices);
        }
    }

    // The end faces of a ring-shaped profile have holes: turned over, the holes run the other way round too, as in a face the file
    // stores turned over.
    [Fact]
    public void TheHolesOfTheEndFacesAreTurnedOverWithThem()
    {
        var model = SyntheticSweep.Oriented(2, new FamilyStep(0, 1), 1, hollow: true);
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var expected = FamilySweepBuilder.Faces(sweep, positions).Take(2).Select(FamilySavedState.TurnedOver).ToList();

        var turned = FamilySweepBuilder.Faces(sweep with { CapsTurned = FamilyEnds.Both }, positions).Take(2).ToList();

        foreach (var (own, theirs) in turned.Zip(expected))
        {
            Assert.NotEmpty(own.InnerVertices!);
            Assert.Equal(theirs.Normal, own.Normal);
            Assert.Equal(theirs.OuterVertices!, own.OuterVertices!);
            Assert.Equal(theirs.InnerVertices!, own.InnerVertices!);
        }
    }

    // The two end faces of a sweep need not look the same way: the file may store one of them looking into the solid and the other out
    // of it, so each is read by itself, and every type has each as the saved one.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void EachEndFaceOfASweepIsReadAsTheFileStoresIt(int end)
    {
        var model = Built(Rounded());
        var sweep = Assert.Single(model.Sweeps);
        var values = new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2 };
        var stored = Stored(model);
        FamilySavedState.TurnedOver(stored[end]);

        var (cut, _, refusal) = FamilySavedState.Reproduce(model, values, (_, _) => 0,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [Sweep] = stored });

        Assert.Null(refusal);
        var solution = FamilySolver.Solve(cut!, new Dictionary<long, double> { [Width] = 3, [Height] = 4, [Depth] = 0.2 });
        var read = FamilySweepBuilder.Faces(Assert.Single(cut!.Sweeps), solution.Positions!);
        var plain = FamilySweepBuilder.Faces(sweep, solution.Positions!);
        Assert.Equal(plain[end].Normal.Select(value => -value), read[end].Normal);
        Assert.Equal(plain[end].OuterVertices!.AsEnumerable().Reverse(), read[end].OuterVertices!);
        Assert.Equal(plain[1 - end].Normal, read[1 - end].Normal);
        Assert.Equal(plain[1 - end].OuterVertices!, read[1 - end].OuterVertices!);
    }

    // The file may cut the end faces of an arc coarser than its sides. They are the ends of the sweep all the same, and the sides are
    // as fine as the file has them, whether the model has them so from the face tags or they are read from the faces along the path.
    [Theory]
    [InlineData(5)]
    [InlineData(12)]
    public void EndFacesCutCoarserThanTheSidesAreTheStoredOnes(int modelled)
    {
        var model = Built(Rounded());
        var finer = Cut(Assert.Single(model.Sweeps), modelled);
        var values = new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2 };

        var stored = Stored(model);

        var (cut, _, refusal) = FamilySavedState.Reproduce(model with { Sweeps = [finer] }, values, (_, _) => 0,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [Sweep] = stored });

        Assert.Null(refusal);
        Assert.All(Assert.Single(cut!.Sweeps).Arcs!.SelectMany(loop => loop).OfType<FamilyArcSegment>(), arc => Assert.Equal(12, arc.Facets));
        // Such end faces say nothing of the sides, so a row of faces that lacks one does not pass with them.
        var inside = stored.Where(face => face.Surface != null).ElementAt(1);
        Assert.Equal("saved-state-mismatch", FamilySavedState.Reproduce(model with { Sweeps = [finer] }, values, (_, _) => 0,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [Sweep] = [.. stored.Where(face => face != inside)] }).Refusal?.Code);
    }

    // End faces with corners where equal facets of the arc do not put them are no cut of it: both ends lack the first of the two
    // corners inside the arc, so they agree on the number of facets and not on where they are.
    [Fact]
    public void EndFacesCutUnevenlyAreNoCutOfTheArc()
    {
        var model = Built(Rounded());
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var values = new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2 };
        var stored = Stored(model);
        foreach (int end in new[] { 0, 1 })
        {
            var corners = FamilySweepBuilder.Faces(Cut(sweep, 1), positions)[end].OuterVertices!;
            var points = stored[end].OuterVertices!;
            points.RemoveAt(points.FindIndex(point => !corners.Any(corner => Distance(corner, point) < 1e-9)));
        }

        var (cut, _, refusal) = FamilySavedState.Reproduce(model with { Sweeps = [Cut(sweep, 12)] }, values, (_, _) => 0,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [Sweep] = stored });

        Assert.Null(cut);
        Assert.Equal("saved-state-mismatch", refusal!.Code);
    }

    // Only coarser end faces than the sides have been met in a file: finer ones are refused.
    [Fact]
    public void EndFacesCutFinerThanTheSidesAreNotTheStoredOnes()
    {
        var model = Built(Rounded());
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var values = new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2 };
        var stored = FamilySweepBuilder.Faces(Cut(sweep, 12), positions).Where(face => !Curved(face))
            .Concat(FamilySweepBuilder.Faces(sweep, positions).Where(Curved)).ToList();
        foreach (var face in stored)
        {
            if (Curved(face)) face.Surface = CylinderOf(face, 0.1);
            face.RenderStyleId = 7;
        }

        var (cut, _, refusal) = FamilySavedState.Reproduce(model, values, (_, _) => 0,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [Sweep] = stored });

        Assert.Null(cut);
        Assert.Equal("saved-state-mismatch", refusal!.Code);
    }

    // The end faces of a ring on a path that is one arc, coarser than the sides: the end that the arc turns to is read where it is.
    [Fact]
    public void CoarserEndFacesOfARingOnAnArcAreTheStoredOnes()
    {
        var model = SyntheticSweep.Oriented(1, new FamilyStep(2, 1), -1, offset: 0.15, hollow: true);
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var values = new Dictionary<long, double> { [Bend] = 0.6, [SweepAngle] = 1 };
        var sides = SyntheticSweep.CutAs(sweep, 24);
        // The torus of the outside and that of the hole, about the circle the middle of the profile goes round.
        double[] n = Unit(1, 1), t = Unit(2, 1), c = Unit(0, -1), middle = Combine(SyntheticSweep.Start, 0.6, c);
        double core = 0.6 - CentreSide(1, 2, 1, -1) * 0.15;
        RvtIO.Internal.ExactSurface Torus(double tube) =>
            RvtIO.Internal.ExactSurface.RevolvedCircle(middle, Combine([0, 0, 0], -1, c), t, n, core, 0, tube)!;
        var facets = FamilySweepBuilder.Faces(sides, positions).Skip(2).ToList();
        foreach (var face in facets)
        {
            var d = Combine(face.OuterVertices![0], -1, middle);
            var flat = Combine(d, -Dot(d, n), n);
            double tube = Math.Sqrt(Math.Pow(Math.Sqrt(Dot(flat, flat)) - core, 2) + Dot(d, n) * Dot(d, n));
            face.Surface = Torus(tube > 0.075 ? 0.1 : 0.05);
        }
        List<GeoFace> stored = [.. FamilySweepBuilder.Faces(SyntheticSweep.CutAs(sweep, 12), positions).Take(2), .. facets];
        foreach (var face in stored) face.RenderStyleId = 7;

        var (cut, _, refusal) = FamilySavedState.Reproduce(model with { Sweeps = [sides] }, values, (_, _) => 0,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [Sweep] = stored });

        Assert.Null(refusal);
        Assert.All(Assert.Single(cut!.Sweeps).Arcs!.SelectMany(loop => loop).OfType<FamilyArcSegment>(), arc => Assert.Equal(24, arc.Facets));
    }

    // The sweep with every arc of its profile cut into as many facets.
    private static FamilySweep Cut(FamilySweep sweep, int facets) => sweep with
    {
        Arcs = [.. sweep.Arcs!.Select(loop => (IReadOnlyList<FamilyArcSegment?>)[.. loop.Select(arc =>
            arc is { } own ? own with { Facets = facets } : arc)])],
    };

    // A path that closes has no end faces: nothing of them is read, and the sweep is the one it was.
    [Fact]
    public void ASweepOfAClosedPathHasNoEndFacesToTurnOver()
    {
        var model = Built(Frame());
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var stored = FamilySweepBuilder.Faces(sweep, positions);
        foreach (var face in stored) face.RenderStyleId = 7;

        var (cut, _, refusal) = FamilySavedState.Reproduce(model, new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2 },
            (_, _) => 0, new Dictionary<int, IReadOnlyList<GeoFace>> { [Sweep] = stored });

        Assert.Null(refusal);
        Assert.Same(model, cut);
    }

    // A ring has as many faces on an arc of the profile as it has facets for each division: a face short is no whole number of them.
    [Fact]
    public void AnArcWhoseFacesAreNotAWholeNumberOfFacetsToTheDivisionIsRefused()
    {
        var model = Built(Turned(Math.PI / 2));
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var stored = StoredOnTorus(SyntheticSweep.CutAs(sweep, 12), positions);
        stored.Remove(stored.First(face => face.Surface != null));

        var (cut, refusal) = FamilySweepBuilder.Cut(sweep, positions, stored);

        Assert.Null(cut);
        Assert.Contains("sweep 50", refusal!.Detail);
    }

    // A form no type draws is looked at for its shape only: its arcs may be cut finer in the file than the model cuts them.
    [Fact]
    public void AFormNoTypeDrawsIsComparedByItsShapeWhateverTheCutOfItsArcs()
    {
        var model = Built(Turned(Math.PI / 2));
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        static bool Facet(GeoFace face) => face.OuterVertices!.Count == 4;
        var fine = FamilySweepBuilder.Faces(sweep, positions, 48).Where(Facet).ToList();
        foreach (var face in fine) face.Surface = TorusAbout([-0.5, 0, 0]);
        List<GeoFace> stored = [.. FamilySweepBuilder.Faces(sweep, positions).Where(face => !Facet(face)), .. fine];
        var values = new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2, [Bend] = 0.5, [SweepAngle] = Math.PI / 2 };
        string? Matched(FamilyModel held) => FamilySavedState.Match(held, values, (_, _) => 0,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [Sweep] = stored }).Refusal?.Detail;

        Assert.Null(Matched(model with { Sweeps = [], UnseenSweeps = [sweep] }));
        // Drawn, it is not the stored sweep: its facets are not the faces.
        Assert.NotNull(Matched(model));
    }

    // A path with no arc is cut as it was.
    [Fact]
    public void ASweepWithNoArcOnItsPathIsNotCut()
    {
        var model = Built(Round(4));
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();

        var (cut, refusal) = FamilySweepBuilder.Cut(sweep, positions, FamilySweepBuilder.Faces(sweep, positions));

        Assert.Null(refusal);
        Assert.Same(sweep, cut);
    }

    private static string? MatchedBy(FamilyModel model, IReadOnlyList<GeoFace> stored, IEnumerable<(long Id, double Value)> values) =>
        FamilySavedState.Match(model, values.ToDictionary(value => value.Id, value => value.Value), (_, _) => 0,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [Sweep] = stored }).Refusal?.Detail;

    private static RvtIO.Internal.ExactSurface TorusAbout(double[] centre) =>
        RvtIO.Internal.ExactSurface.RevolvedCircle(centre, [-1, 0, 0], [0, 0, 1], [0, 1, 0], 0.5, 0, 0.1)!;

    private static RvtIO.Internal.ExactSurface CylinderAbout(double[] origin, double[] x, double[] y, double[] z) =>
        RvtIO.Internal.ExactSurface.Cylinder(origin, x, y, z, 0.1)!;

    /// <summary>The faces of a sweep whose path is arcs about <paramref name="centre"/> (that of <see cref="Elbow"/> by default), as the
    /// file stores them: the facets on the torus about the arc.</summary>
    private static List<GeoFace> StoredOnTorus(FamilySweep sweep, double[] positions, double[]? centre = null)
    {
        var torus = TorusAbout(centre ?? [-0.5, 0, 0]);
        var faces = FamilySweepBuilder.Faces(sweep, positions);
        foreach (var face in faces) face.RenderStyleId = 7;
        foreach (var face in faces.Where(face => face.OuterVertices!.Count == 4)) face.Surface = torus;
        return faces;
    }

    // The middle of a face of Bent: on the arc where it is left of the top leg and above the left one.
    private static bool OnArc(GeoFace face) =>
        face.OuterVertices!.Average(corner => corner[0]) < -0.5 && face.OuterVertices!.Average(corner => corner[2]) > 1.5;

    /// <summary>The faces of <see cref="Bent"/>: the arc on its torus, each leg on its cylinder.</summary>
    private static List<GeoFace> StoredBent(FamilySweep sweep, double[] positions)
    {
        var torus = TorusAbout([-0.5, 0, 1.5]);
        var left = CylinderAbout([-1, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1]);
        var top = CylinderAbout([0, 0, 2], [0, 1, 0], [0, 0, 1], [1, 0, 0]);
        var right = CylinderAbout([1, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1]);
        var faces = FamilySweepBuilder.Faces(sweep, positions);
        foreach (var face in faces) face.RenderStyleId = 7;
        foreach (var face in faces.Where(face => face.OuterVertices!.Count == 4))
        {
            double x = face.OuterVertices!.Average(corner => corner[0]);
            face.Surface = OnArc(face) ? torus : x < -0.5 ? left : x < 0.85 ? top : right;
        }
        return faces;
    }

    // An angle with no label is not a parameter of the type: the arc turns as far as the file draws it.
    [Fact]
    public void AnAngleNoLabelNamesStaysAsTheFileHasIt()
    {
        var turned = Turned(Math.PI / 4);
        turned = turned with { AngularDimensions = [turned.AngularDimensions![0] with { ParameterId = -1 }] };
        var model = Built(turned);
        var turn = Assert.IsType<FamilyTurn>(Assert.Single(model.Sweeps).Turn);

        Assert.True(model.Variables[turn.Angle].Anchored);
        Assert.DoesNotContain(model.Equations, equation => equation.Terms.Any(term => term.Variable == turn.Angle));
        Assert.Equal(2 + 2 * 24 * 2, Faces(turned, 48, BendValues).Count);
    }

    [Fact]
    public void AnAngleOfNoTurnOrOfMoreThanAHalfTurnIsRefusedAsDegenerate()
    {
        foreach (double angle in new[] { 0, -0.5, Math.PI + 0.1, 7 })
            Assert.Equal("degenerate-geometry", Compute(Turned(), TurnedBy(angle)).Refusal?.Code);
        // Half a turn is the most it makes: the torus does not meet itself.
        Assert.Null(Compute(Turned(), TurnedBy(Math.PI)).Refusal);
        // A circle that reaches the centre of the arc has no inside.
        Assert.Equal("degenerate-geometry", Compute(Turned(), (Width, 2), (Height, 2), (Depth, 0.2), (Bend, 0.1), (SweepAngle, 1)).Refusal?.Code);
        Assert.Null(Compute(Turned(), (Width, 2), (Height, 2), (Depth, 0.2), (Bend, 0.11), (SweepAngle, 1)).Refusal);
    }

    // The ends of the arc are placed by the angle: a dimension to the end that the angle gives would name a place the model does not
    // compute, and an arc nothing holds at an angle, or held at both, is not turned by the angle alone.
    [Fact]
    public void AnArcOfThePathWhoseAngleThePathDoesNotHoldWhollyIsRefused()
    {
        var turned = Turned(Math.PI / 4);
        Assert.Single(Built(turned).Sweeps);
        string[] curve = ["unsupported-construct", "curve 65"];

        // Nothing holds an end at its angle, or both ends are held.
        AssertRefused(turned with { ArcEndAngles = [] }, curve[0], curve[1]);
        AssertRefused(turned with { ArcEndAngles = [new(60, 65, 0), new(60, 65, 1)] }, curve[0], curve[1]);
        // The angle is computed from other things; it is measured against a plane (which the model does not follow for an arc).
        AssertRefused(turned with { AngularDimensions = [turned.AngularDimensions![0] with { Driven = true }] }, curve[0], curve[1]);
        AssertRefused(turned with { AngularDimensions = [turned.AngularDimensions![0] with { References = [new(65, 0, 0), new(2, 0, -1)] }] },
            curve[0], curve[1]);
        // Another dimension names the end the angle places.
        AssertRefused(turned with
        {
            Dimensions = [.. turned.Dimensions, SyntheticFamily.Alignment(34, 0, (3, 0, -1), (65, 0, 1))],
        }, curve[0], curve[1]);
        // More than half a turn, an end held where it is on no axis, and an angle of the dimension that is not the arc's own.
        AssertRefused(Turned(1.2 * Math.PI), curve[0], curve[1]);
        AssertRefused(turned with
        {
            Lines = [.. turned.Lines.Select(line => line.Id == 65 ? line with { Arc = line.Arc! with { StartAngle = Math.PI - 0.2 } } : line)],
        }, curve[0], curve[1]);
        AssertRefused(turned with { AngularDimensions = [turned.AngularDimensions![0] with { Value = 0.5 }] }, "inconsistent", "93");
        // The profile stands across the path where the sketch holds the end, and nowhere else.
        AssertRefused(turned with { Sweeps = [turned.Sweeps![0] with { ProfileNormal = [1, 0, 0] }] }, "unsupported-construct", "profile plane of 50");
    }

    // A welded elbow draws its bend with no dimension of its own: an alignment gives the path arc the circle of an arc of another
    // sketch, which two radii as long as the bend hold, so a type bends the path by the radius of that arc.
    [Theory]
    [InlineData(0.5)]
    [InlineData(0.7)]
    public void AnArcAlignedToAnArcOfAnotherSketchTakesItsCentreAndRadius(double bend)
    {
        (long, double)[] values = [(Width, 2), (Height, 2), (Depth, 0.2), (Bend, bend), (SweepAngle, Math.PI / 2)];

        Assert.Equal(Volume(Faces(Turned(), 48, values)), Volume(Faces(Aligned(), 48, values)), 1e-9);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(0.7)]
    public void ARadialLabelOnAnAlignedArcDrivesTheBendWithoutConstructionLines(double bend)
    {
        var aligned = Aligned();
        var turned = Turned();
        var labelled = aligned with
        {
            Lines = [.. aligned.Lines.Where(line => line.Id is not (167 or 168))],
            Joints = turned.Joints,
            Dimensions = turned.Dimensions,
            Constraints = [.. turned.Constraints, new(160, "VarSketchArcEndAngleConstrObj")],
            RadialDimensions = [.. aligned.RadialDimensions!, new(92, new(166, 0, -1), Bend, 0.5, 12, 0, false, 0)],
            Referrers = [.. aligned.Referrers, new(92, "RadialDim", "ArcRef.GeomRef.m_elemId", 166)],
        };
        (long, double)[] values = [(Width, 2), (Height, 2), (Depth, 0.2), (Bend, bend), (SweepAngle, Math.PI / 2)];

        Assert.Equal(Volume(Faces(turned, 48, values)), Volume(Faces(labelled, 48, values)), 1e-9);
    }

    [Fact]
    public void AnAlignmentOfArcsThatIsNotReadOrDoesNotHoldIsRefused()
    {
        var aligned = Aligned();

        AssertRefused(aligned with { ArcAlignments = [] }, "unrecognized-reference", "ArcAlignment 195");
        // The two arcs are not one circle as drawn.
        AssertRefused(aligned with
        {
            Lines = [.. aligned.Lines.Select(line => line.Id == 166 ? line with { Arc = line.Arc! with { Radius = 0.6 } } : line)],
        }, "inconsistent", "195");
        AssertRefused(aligned with { ArcAlignments = [aligned.ArcAlignments[0] with { Flags = 1 }] },
            "unrecognized-reference", "flags 1 of dimension 195");
        // The angle of the arc that holds the circle is not one a type may turn: the label stays the angle the file has.
        Assert.NotNull(Compute(aligned, (Width, 2), (Height, 2), (Depth, 0.2), (Bend, 0.5), (SweepAngle, Math.PI / 4)).Refusal);
    }

    // Such an arc is followed only where the sketch holds an end of it at its angle and a label or a lock holds its span: a
    // lock of one coordinate of an end does not say that the arc cannot turn, and neither does an angle that holds nothing.
    [Fact]
    public void AnAlignedArcThatMayTurnOrSpanAnotherAngleIsRefused()
    {
        var aligned = Aligned();

        AssertRefused(aligned with
        {
            ArcEndAngles = [.. aligned.ArcEndAngles!.Where(angle => angle.ArcLineId != 166)],
            Dimensions = [.. aligned.Dimensions, SyntheticFamily.Alignment(198, 0, (2, 0, -1), (166, 0, 0))],
        }, "unsupported-construct", "curve 166");
        AssertRefused(aligned with
        {
            AngularDimensions = [.. aligned.AngularDimensions!.Select(angle => angle.Id == 193 ? angle with { ParameterId = -1 } : angle)],
        }, "unsupported-construct", "curve 166");
    }

    // Arcs that nothing follows are not made one circle: the alignment moves nothing that is computed.
    [Fact]
    public void AnAlignmentOfArcsThatTakeNoPartIsNotRelated()
    {
        var turned = Turned();
        var arc = new FamilyArc([2, 0, 0], [1, 0, 0], [0, 0, 1], 0.5, Math.PI, Math.PI / 2);
        var loose = turned with
        {
            Lines = [.. turned.Lines, new(180, 170, false, [1.5, 0, 0], [2, 0, 0.5], arc), new(181, 170, false, [1.5, 0, 0], [2, 0, 0.5], arc)],
            Referrers =
            [
                .. turned.Referrers, new(182, "ArcAlignment", "ArcRef.GeomRef.m_elemId", 180),
                new(182, "ArcAlignment", "ArcRef.GeomRef.m_elemId", 181),
            ],
        } with { ArcAlignments = [new(182, new(180, 0, -1), new(181, 0, -1), 14)] };
        (long, double)[] values = [(Width, 2), (Height, 2), (Depth, 0.2), (Bend, 0.5), (SweepAngle, Math.PI / 2)];

        Assert.Equal(Volume(Faces(turned, 48, values)), Volume(Faces(loose, 48, values)), 1e-9);
    }

    // A reference arc of the sketch of the circle that no alignment ties to the path: it is followed where locks of one plane
    // to its centre and to an end hold that end at its angle, as the sketch would. Its labelled radius is then related.
    [Fact]
    public void AReferenceArcAnEndOfWhichLocksHoldAtItsAngleIsFollowed()
    {
        var aligned = Aligned();
        var locked = Followed();

        Assert.Contains(Built(locked).Equations, equation => equation.ParameterId == ArcRadius);
        // Without one of the two locks nothing holds the end, and the arc may turn.
        foreach (int held in new[] { 177, 179 })
            AssertRefused(locked with { Dimensions = [.. locked.Dimensions.Where(dimension => dimension.Id != held)] },
                "unrecognized-reference", "AngularDim 178");
        // The two locks are of one point or plane: two points of one line are not one thing.
        AssertRefused(locked with
        {
            Dimensions =
            [
                .. locked.Dimensions.Where(dimension => dimension.Id is not (177 or 179)),
                SyntheticFamily.Alignment(177, 2, (168, 0, 0), (176, 1, -1)), SyntheticFamily.Alignment(179, 2, (168, 0, 1), (176, 0, 0)),
            ],
        }, "unrecognized-reference", "AngularDim 178");

        // A type that turns the radius inside out is refused: no contour of the arc would refuse it.
        var model = Built(locked);
        string? Refusal(double radius) => FamilySolver.Solve(model, new Dictionary<long, double>
        {
            [Width] = 2, [Height] = 2, [Depth] = 0.2, [Bend] = 0.5, [SweepAngle] = Math.PI / 2, [ArcRadius] = radius,
        }).Refusal?.Code;
        Assert.Equal([null, "inconsistent", "inconsistent"], new[] { 0.5, -0.5, 0 }.Select(Refusal));

        // Without its radius the centre has to be held along both axes of the arc: else a type could grow it or carry it along.
        var unsized = locked with { RadialDimensions = aligned.RadialDimensions };
        AssertRefused(unsized, "unrecognized-reference", "AngularDim 178");
        var centred = unsized with
        {
            Dimensions = [.. unsized.Dimensions, SyntheticFamily.Alignment(181, 0, (167, 0, -1), (176, 1, -1))],
        };
        Assert.Contains(Built(centred).Equations, equation => equation.SourceElementId == 176);
    }

    // An arc of a path that turns a quarter keeps the directions of both its ends where a dimension of its own measures that
    // quarter: Revit 2022 kept them so with no angle of the sketch and no tangent constraint holding either.
    [Fact]
    public void AnArcOfThePathThatADimensionMeasuresAQuarterNeedsNoAngleAtItsEnds()
    {
        var measured = Measured(Bent());

        var held = Faces(Bent(), 48, BendValues);
        var faces = Faces(measured, 48, [.. BendValues, (SweepAngle, Math.PI / 2)]);
        Assert.Equal(held.Count, faces.Count);
        Assert.Equal(Volume(held), Volume(faces), 1e-9);
        // The dimension is a quarter in every type: another angle would turn an end, and which one the model does not say.
        Assert.Equal("inconsistent", Compute(measured, [.. BendValues, (SweepAngle, 1)]).Refusal?.Code);
        // A dimension that is no quarter, or that only reports the arc, holds nothing.
        var angle = measured.AngularDimensions![0];
        AssertRefused(measured with { AngularDimensions = [angle with { Value = 1 }] }, "unsupported-construct", "curve 65");
        AssertRefused(measured with { AngularDimensions = [angle with { Driven = true }] }, "unsupported-construct", "curve 65");
        // Neither locked nor labelled, it shows the angle and holds nothing.
        AssertRefused(measured with { AngularDimensions = [angle with { ParameterId = -1 }] }, "unsupported-construct", "curve 65");
    }

    // Where a path stops as an arc no curve meets that end of it: Revit kept the measured quarter of such a path as well.
    [Fact]
    public void AnArcThatEndsAPathIsHeldThereByItsMeasuredQuarterAlone()
    {
        // The path starts with the arc, the profile drawn at its start.
        static FamilyRecords Starting(FamilyRecords records, params int[] path)
        {
            var sweep = records.Sweeps![0];
            return records with
            {
                Joints = [.. records.Joints.Where(joint => joint.LineId != 61)],
                Sweeps = [sweep with
                {
                    Path = [.. path.Select(id => new FamilyProfileCurve(id, false))],
                    SideFaces = sweep.SideFaces.Where(face => path.Contains(face.Value.PathLine)).ToDictionary(),
                }],
            };
        }
        var held = OnTheArc(Bent(), 0);
        var measured = Measured(held);

        var expected = Faces(Starting(held, 65, 62, 63), 48, BendValues);
        var faces = Faces(Starting(measured, 65, 62, 63), 48, [.. BendValues, (SweepAngle, Math.PI / 2)]);
        Assert.Equal(expected.Count, faces.Count);
        Assert.Equal(Volume(expected), Volume(faces), 1e-9);

        // The dimension stands for an angle or a tangent, not for a leg: an end that a curve running another way meets is not held.
        var turned = measured with
        {
            Joints = [.. measured.Joints.Select(joint => joint is { LineId: 65, OtherLineId: 62 } ? joint with { OtherLineId = 63 } : joint)],
        };
        AssertRefused(Starting(turned, 65, 63), "unsupported-construct", "curve 65");
    }

    // A profile drawn at an end of an arc between two legs stays there, whichever end of the arc the sketch holds.
    [Fact]
    public void AProfileAtAnEndOfAnArcBetweenTwoLegsIsNotMoved()
    {
        foreach (double along in new[] { 0, Math.PI / 2 })
        {
            foreach (var held in new FamilyArcEndAngle[][] { [new(60, 65, 0)], [new(60, 65, 1)], [] })
            {
                var records = OnTheArc(Bent(), along) with { ArcEndAngles = held };
                Assert.Same(records, FamilyProfileSlide.Apply(records, out string? detail));
                Assert.Null(detail);
            }
        }
    }

    // A profile may be drawn anywhere on an arc of the path between two legs, in a plane across the arc there: here at the
    // middle of the arc, as the elbow of a pipe draws its circle.
    [Fact]
    public void AProfileMayBeDrawnAtTheMiddleOfAnArcBetweenTwoLegs()
    {
        var expected = Faces(Bent(), 48, BendValues);

        foreach (var faces in new[]
        {
            Faces(AtTheMiddle(Bent()), 48, BendValues),
            // With no angle of the sketch at either end, and a dimension that measures the quarter.
            Faces(AtTheMiddle(Measured(Bent())), 48, [.. BendValues, (SweepAngle, Math.PI / 2)]),
        })
        {
            Assert.Equal(expected.Count, faces.Count);
            Assert.Equal(Volume(expected), Volume(faces), 1e-9);
            for (int axis = 0; axis < 3; axis++)
            {
                Assert.Equal(expected.Min(face => face.OuterVertices!.Min(corner => corner[axis])), faces.Min(face => face.OuterVertices!.Min(corner => corner[axis])), 1e-9);
                Assert.Equal(expected.Max(face => face.OuterVertices!.Max(corner => corner[axis])), faces.Max(face => face.OuterVertices!.Max(corner => corner[axis])), 1e-9);
            }
        }
    }

    /// <summary><see cref="Bent"/> whose arc no angle of the sketch holds, and a dimension of its own measures the quarter it
    /// turns, labelled <see cref="SweepAngle"/>.</summary>
    private static FamilyRecords Measured(FamilyRecords records) => records with
    {
        ArcEndAngles = [],
        Constraints = [.. records.Constraints.Where(c => c.ClassName != "VarSketchArcEndAngleConstrObj")],
        AngularDimensions = [new(93, [new(65, 0, 0), new(65, 0, 1)], SweepAngle, Math.PI / 2, 12, 0, false)],
        Referrers =
        [
            .. records.Referrers, new(93, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 65),
            new(93, "AngularDim", "SketchMembership.GroupMembership.m_groupId", 60),
        ],
    };

    /// <summary><see cref="Bent"/> with the profile of its first leg drawn at the middle of its arc.</summary>
    private static FamilyRecords AtTheMiddle(FamilyRecords records) => OnTheArc(records, Math.PI / 4);

    /// <summary><see cref="Bent"/> with the profile of its first leg drawn on its arc, at the angle <paramref name="along"/>
    /// from the start of the arc: its plane, lines and dimensions moved to where the arc starts and turned about the centre of
    /// the arc by that angle.</summary>
    private static FamilyRecords OnTheArc(FamilyRecords records, double along)
    {
        var sweep = records.Sweeps![0];
        // In the plane of the path (x, z), about the centre (-0.5, 1.5) of the arc, which starts 1.5 above the profile.
        double c = Math.Cos(-along), s = Math.Sin(-along);
        double[] Turn(double[] v) => [v[0] * c - v[2] * s, v[1], v[0] * s + v[2] * c];
        double[] Point(double[] p)
        {
            double[] turned = Turn([p[0] + 0.5, p[1], p[2]]);
            return [turned[0] - 0.5, turned[1], turned[2] + 1.5];
        }
        var profile = records.Lines.Where(line => line.SketchId == sweep.ProfileSketchId).Select(line => line.Id).ToHashSet();
        var planes = sweep.ProfilePlanes.Select(plane => plane.ElementId).ToHashSet();
        return records with
        {
            Lines = [.. records.Lines.Select(line => !profile.Contains(line.Id) ? line : line with
            {
                Start = Point(line.Start), End = Point(line.End),
                Arc = line.Arc! with { Center = Point(line.Arc.Center), XAxis = Turn(line.Arc.XAxis), YAxis = Turn(line.Arc.YAxis) },
            })],
            Dimensions = [.. records.Dimensions.Select(d => d.References.Any(r => planes.Contains(r.ElementId)) ? d with { Axis = Turn(d.Axis) } : d)],
            Referrers = [.. records.Referrers.Select(r => r.Field == "ProfileRefPlane.m_curveElemId" ? r with { TargetId = 65 } : r)],
            Sweeps = [sweep with
            {
                ProfileLine = 65, ProfileOrigin = Point(sweep.ProfileOrigin), ProfileNormal = Turn(sweep.ProfileNormal),
                ProfilePlanes = [.. sweep.ProfilePlanes.Select(plane => plane with { Origin = Point(plane.Origin), Normal = Turn(plane.Normal) })],
            }],
        };
    }

    // What the arc is held by: a join of the end the angle places would name where the path goes on from there, and without what holds the
    // end the sketch holds, or the radius, the sweep is not placed.
    [Fact]
    public void AnArcWhoseFarEndIsJoinedOrWhoseHeldEndOrRadiusNothingHoldsIsRefused()
    {
        var turned = Turned(Math.PI / 4);
        AssertRefused(turned with { Joints = [new(65, 1, 61, 0)] }, "unsupported-construct", "curve 65");

        var loose = turned with
        {
            Dimensions = [.. turned.Dimensions.Where(dimension => dimension.Id is not (30 or 33))],
        };
        // Nothing of a checked kind holds the arc then: it stays where it is stored, in a type that leaves it so. Another angle
        // moves its far end, which an element held there would keep.
        Assert.Null(Compute(loose, TurnedBy(Math.PI / 4)).Refusal);
        Assert.Equal("unverified-anchor", Compute(loose, TurnedBy(Math.PI / 3)).Refusal?.Code);

        // The radius and the angle place the rest of the arc from where the sketch holds it, so the group keeps them as well; so
        // does it the radius of an arc at a corner of the path.
        var model = Built(loose);
        var turn = Assert.Single(model.Sweeps).Turn!.Value;
        Assert.Contains(model.Stays, stay => stay.Variables.Contains(turn.Radius) && stay.Variables.Contains(turn.Angle));
        var elbow = Elbow();
        var bent = Built(elbow with { Dimensions = [.. elbow.Dimensions.Where(dimension => dimension.Id is not (30 or 33))] });
        int bend = Assert.Single(Assert.Single(bent.Sweeps).Bends, radius => radius >= 0);
        Assert.Contains(bent.Stays, stay => stay.Variables.Contains(bend));
        // Across the plane of the path the arc moves nothing: a plane of the path that nothing of a checked kind holds stays, and
        // another angle leaves it so.
        var across = turned with
        {
            Planes = [.. turned.Planes.Select(plane => plane.ElementId == 4 ? plane with { ReferenceName = 12 } : plane)],
        };
        Assert.NotEmpty(Built(across).Stays);
        Assert.Null(Compute(across, TurnedBy(Math.PI / 3)).Refusal);

        // No dimension gives the radius: it stays as drawn while the angle is the saved one, and another angle says nothing of
        // where the sweep is: the refusal names the sweep.
        Assert.Null(Compute(turned with { RadialDimensions = [] }, TurnedBy(Math.PI / 4)).Refusal);
        var free = Compute(turned with { RadialDimensions = [] }, TurnedBy(Math.PI / 3)).Refusal;
        Assert.Equal("underdetermined", free?.Code);
        Assert.Equal("50", free!.Detail);
    }

    [Fact]
    public void ADimensionToAFaceOfASweepAlongAnArcOfAnotherAngleIsRefused()
    {
        var turned = Turned(Math.PI / 4);
        var faced = turned with
        {
            Dimensions = [.. turned.Dimensions, SyntheticFamily.Alignment(34, 0, (3, 0, -1), (Sweep, EndCap, -1))],
            Sweeps = [turned.Sweeps![0] with { EndFaces = new Dictionary<int, bool> { [EndCap] = true } }],
        };

        AssertRefused(faced, "unrecognized-reference", "tag 9 of element 50");
    }

    // The profile is carried round the path from where it stands, so the solid does not depend on where that is: a profile that stands
    // elsewhere on the arc than where the sketch holds it (at the middle of it, in a plane the arc does not run along an axis in) is the
    // profile at the held end turned about the centre of the arc, whatever the type gives the radius or the angle.
    public static IEnumerable<object[]> ProfilesOnTheArc() =>
        from degrees in new[] { 45.0, 90, 180 }
        from backwards in new[] { false, true }
        from fraction in new[] { 0.25, 0.5, 1.0 }
        from shift in new[] { 0, 1, 2 }
        select new object[] { degrees, backwards, fraction, shift };

    private static double Far(FamilyRecords turned, double fraction)
    {
        var arc = turned.Lines.Single(line => line.Id == 65).Arc!;
        double near = turned.ArcEndAngles![0].End == 0 ? arc.StartAngle : arc.EndAngle, far = turned.ArcEndAngles[0].End == 0 ? arc.EndAngle : arc.StartAngle;
        return near + fraction * (far - near);
    }

    [Theory]
    [MemberData(nameof(ProfilesOnTheArc))]
    public void AProfileThatStandsElsewhereOnTheArcThanWhereTheSketchHoldsItMakesTheSameSolid(double degrees, bool backwards, double fraction, int shift)
    {
        double angle = degrees * Math.PI / 180;
        var held = Turned(angle, backwards);
        double to = Far(held, fraction);
        var slid = Slid(held, to);

        // The helper stands the profile on the arc, across it, and not where the sketch holds the arc.
        var arc = held.Lines.Single(line => line.Id == 65).Arc!;
        var sweep = Assert.Single(slid.Sweeps!);
        double[] at = [.. Enumerable.Range(0, 3).Select(i => arc.Center[i] + arc.Radius * (Math.Cos(to) * arc.XAxis[i] + Math.Sin(to) * arc.YAxis[i]))];
        Assert.True(Distance(at, sweep.ProfileOrigin) < 1e-9);
        Assert.True(Distance(sweep.ProfileOrigin, held.Sweeps![0].ProfileOrigin) > 0.05);
        double[] tangent = [.. Enumerable.Range(0, 3).Select(i => -Math.Sin(to) * arc.XAxis[i] + Math.Cos(to) * arc.YAxis[i])];
        Assert.Equal(1, Math.Abs(Dot(tangent, sweep.ProfileNormal)), 1e-9);

        foreach (double computed in new[] { angle, 1.0 })
        {
            var faces = Faces(Permuted(slid, shift), 48, TurnedBy(computed));
            var expected = Faces(Permuted(held, shift), 48, TurnedBy(computed));

            Assert.Equal(expected.Count, faces.Count);
            Assert.Equal(Volume(expected), Volume(faces), 1e-9);
            Assert.All(faces, face => Assert.Contains(expected, other =>
                Distance(Centre(face), Centre(other)) < 1e-9 && Distance(face.Normal, other.Normal) < 1e-9));
        }
    }

    // Where the profile stands is taken from the geometry as the file has it: no guess is made of a profile that does not stand on the
    // arc, across it, within its ends.
    [Fact]
    public void AProfileThatDoesNotStandOnTheArcAcrossItAndWithinItsEndsIsRefused()
    {
        var held = Turned(Math.PI / 2);
        var slid = Slid(held, Math.PI * 3 / 4);
        Assert.Single(Built(slid).Sweeps);
        var sweep = slid.Sweeps![0];
        var arc = held.Lines.Single(line => line.Id == 65).Arc!;
        string[] plane = ["unsupported-construct", "profile plane of 50"];

        // Off the arc (out of its plane), and across it at an angle that is not the one of the plane the profile is drawn in.
        AssertRefused(slid with { Sweeps = [sweep with { ProfileOrigin = [sweep.ProfileOrigin[0], 0.05, sweep.ProfileOrigin[2]] }] }, plane[0], plane[1]);
        AssertRefused(slid with { Sweeps = [sweep with { ProfileNormal = Rotated(sweep.ProfileNormal, Axis(arc), 0.3) }] }, plane[0], plane[1]);
        // Past the end of the arc, whether the arc is a quarter or the angle of the file is another.
        AssertRefused(Slid(held, Math.PI / 2 - 0.1), plane[0], plane[1]);
        AssertRefused(Slid(held, Math.PI + 0.1), plane[0], plane[1]);
    }

    // What is measured to the profile and to something that is not of it would be measured as it was drawn in the plane it stood in.
    [Fact]
    public void AProfileThatStandsElsewhereOnTheArcAndIsMeasuredToSomethingOutsideItIsRefused()
    {
        var slid = Slid(Turned(Math.PI / 2), Math.PI * 3 / 4);
        string[] measured = ["unsupported-construct", "profile of 50 measured by "];

        AssertRefused(slid with { Dimensions = [.. slid.Dimensions, SyntheticFamily.Alignment(94, 0, (2, 0, -1), (-1, 0, 0))] },
            measured[0], measured[1] + "94");
        AssertRefused(slid with
        {
            AngularDimensions = [.. slid.AngularDimensions!, new(95, [new(81, 0, -1), new(2, 0, -1)], -1, 1, 12, 0, false)],
        }, measured[0], measured[1] + "95");
        AssertRefused(slid with { ArcAlignments = [new(96, new(81, 0, -1), new(65, 0, -1), 14)] }, measured[0], measured[1] + "96");
    }

    // A profile at the end the sketch holds, or of a sweep that is not along one arc, is as the file has it: nothing is moved.
    [Fact]
    public void RecordsWhoseProfileStandsWhereTheSketchHoldsTheArcOrAlongNoArcAreNotMoved()
    {
        foreach (var records in new[] { Turned(Math.PI / 2), Turned(Math.PI / 4, true), Pi(), Elbow() })
        {
            Assert.Same(records, FamilyProfileSlide.Apply(records, out string? detail));
            Assert.Null(detail);
        }
    }

    private static bool Near(double[] a, double[] b) => a.Length == b.Length && a.Zip(b).All(pair => Math.Abs(pair.First - pair.Second) < 1e-9);

    // The solid does not see the y axis of an arc of the profile, so the records themselves are held against what was drawn at the
    // held end: every line of the profile, the frames of its arcs, the planes it is drawn from and the directions measured among them.
    [Theory]
    [InlineData(90.0, false, 0.5, 0.0)]
    [InlineData(45.0, true, 0.25, 0.0)]
    [InlineData(180.0, false, 1.0, 0.0)]
    [InlineData(90.0, false, 0.5, 0.6)]
    [InlineData(45.0, true, 0.25, 2.5)]
    public void EverythingDrawnOfAProfileThatStandsElsewhereOnTheArcIsCarriedBackToTheHeldEnd(double degrees, bool backwards, double fraction, double spin)
    {
        var turned = Turned(degrees * Math.PI / 180, backwards);
        // The frame of an arc of the profile spun about its own normal: both its axes are then across the one the profile is carried about.
        var held = turned with
        {
            Lines = [.. turned.Lines.Select(line => line.SketchId != turned.Sweeps![0].ProfileSketchId || line.Arc is not { } own ? line : line with
            {
                Arc = own with { XAxis = Rotated(own.XAxis, Axis(own), spin), YAxis = Rotated(own.YAxis, Axis(own), spin),
                    StartAngle = own.StartAngle - spin, EndAngle = own.EndAngle - spin },
            })],
        };
        var slid = Slid(held, Far(held, fraction));
        var moved = FamilyProfileSlide.Apply(slid, out string? detail);

        Assert.Null(detail);
        Assert.NotSame(slid, moved);
        Assert.Equal(held.Lines.Count(), moved.Lines.Count());
        Assert.Contains(held.Lines, line => line.SketchId == held.Sweeps![0].ProfileSketchId && line.Arc != null);
        foreach (var (expected, actual) in held.Lines.Zip(moved.Lines))
        {
            Assert.Equal(expected.Id, actual.Id);
            Assert.True(Near(expected.Start, actual.Start) && Near(expected.End, actual.End), $"line {expected.Id}");
            Assert.Equal(expected.Arc == null, actual.Arc == null);
            if (expected.Arc == null || actual.Arc == null) continue;
            Assert.True(Near(expected.Arc.Center, actual.Arc.Center), $"centre of {expected.Id}");
            Assert.True(Near(expected.Arc.XAxis, actual.Arc.XAxis), $"x axis of {expected.Id}");
            Assert.True(Near(expected.Arc.YAxis, actual.Arc.YAxis), $"y axis of {expected.Id}");
            Assert.Equal(expected.Arc.Radius, actual.Arc.Radius);
            Assert.Equal(expected.Arc.StartAngle, actual.Arc.StartAngle);
            Assert.Equal(expected.Arc.EndAngle, actual.Arc.EndAngle);
        }
        foreach (var (expected, actual) in held.Dimensions.Zip(moved.Dimensions))
            Assert.True(Near(expected.Axis, actual.Axis), $"axis of {expected.Id}");
        var (before, after) = (held.Sweeps![0], moved.Sweeps![0]);
        Assert.True(Near(before.ProfileOrigin, after.ProfileOrigin) && Near(before.ProfileNormal, after.ProfileNormal));
        foreach (var (expected, actual) in before.ProfilePlanes.Zip(after.ProfilePlanes))
            Assert.True(Near(expected.Origin, actual.Origin) && Near(expected.Normal, actual.Normal), $"plane {expected.ElementId}");
    }

    // The angle of the profile is taken round the arc as the arc has it: whole turns away from where the frame puts it are still the arc.
    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void AnArcWhoseAnglesAreWholeTurnsFromThoseOfItsFrameIsStillSlidTo(int turns)
    {
        var held = Turned(Math.PI / 2);
        var arc = held.Lines.Single(line => line.Id == 65).Arc!;
        var shifted = held with
        {
            Lines = [.. held.Lines.Select(line => line.Id != 65 ? line : line with
                { Arc = arc with { StartAngle = arc.StartAngle + 2 * Math.PI * turns, EndAngle = arc.EndAngle + 2 * Math.PI * turns } })],
        };
        var slid = Slid(shifted, Far(shifted, 0.5));
        Assert.True(Distance(slid.Sweeps![0].ProfileOrigin, held.Sweeps![0].ProfileOrigin) > 0.05);

        var moved = FamilyProfileSlide.Apply(slid, out string? detail);

        Assert.Null(detail);
        Assert.True(Distance(moved.Sweeps![0].ProfileOrigin, held.Sweeps![0].ProfileOrigin) < 1e-9);
    }

    // A profile in the plane of the arc but not on its circle is not at any place of the path: nothing is carried, and what builds the
    // model refuses it as it did before.
    [Fact]
    public void AProfileInThePlaneOfTheArcButNotOnItsCircleIsNotMoved()
    {
        var held = Turned(Math.PI / 2);
        var slid = Slid(held, Math.PI * 3 / 4);
        var sweep = slid.Sweeps![0];
        var arc = held.Lines.Single(line => line.Id == 65).Arc!;
        double[] radial = [.. sweep.ProfileOrigin.Select((c, i) => c - arc.Center[i])];
        double size = Math.Sqrt(Dot(radial, radial));

        foreach (double by in new[] { 0.05, -0.05 })
        {
            var off = slid with { Sweeps = [sweep with { ProfileOrigin = [.. sweep.ProfileOrigin.Select((c, i) => c + by * radial[i] / size)] }] };
            Assert.Same(off, FamilyProfileSlide.Apply(off, out string? detail));
            Assert.Null(detail);
            AssertRefused(off, "unsupported-construct", "profile plane of 50");
        }
    }

    // The profile is moved only along the arc it is drawn on and that the sketch holds at exactly one end.
    [Fact]
    public void AProfileOfAnotherLineThanThePathOrOfAnArcHeldAtNoEndOrBothIsNotMoved()
    {
        var held = Turned(Math.PI / 2);
        var slid = Slid(held, Far(held, 0.5));
        Assert.NotSame(slid, FamilyProfileSlide.Apply(slid, out _));

        foreach (var records in new[]
        {
            slid with { Sweeps = [slid.Sweeps![0] with { ProfileLine = 66 }] },
            slid with { ArcEndAngles = [new(60, 65, 0), new(60, 65, 1)] },
            slid with { ArcEndAngles = [] },
            slid with { ArcEndAngles = null },
        })
        {
            Assert.Same(records, FamilyProfileSlide.Apply(records, out string? detail));
            Assert.Null(detail);
        }

        // The end held is the one of this arc, said once or twice; what holds the ends of other arcs does not count.
        FamilyArcEndAngle[][] heldAt = [[new(60, 65, 0), new(60, 65, 0)], [new(60, 65, 0), new(60, 99, 1)], [new(61, 65, 1), new(60, 65, 0)]];
        foreach (var ends in heldAt)
        {
            var moved = FamilyProfileSlide.Apply(slid with { ArcEndAngles = ends }, out string? detail);
            Assert.Null(detail);
            Assert.True(Distance(moved.Sweeps![0].ProfileOrigin, held.Sweeps![0].ProfileOrigin) < 1e-9);
        }
    }

    // What stands on a plane the profile is drawn from stays where it was drawn while the plane goes with the angle of the arc, in every
    // type but the saved one: nothing that is placed on the profile is read.
    [Fact]
    public void AFormOrAnInstanceHostedOnWhatTheProfileIsDrawnFromIsRefusedNotMoved()
    {
        var held = Turned(Math.PI / 2);
        var slid = Slid(held, Far(held, 0.5));
        var sweep = slid.Sweeps![0];
        FamilyReference At(int id) => new(id, 0, -1);
        FamilyExtrusionRecord Extrusion(int id, int host) => new(id, 91, 0, 1, [0, 0, 0], [1, 0, 0], At(host), [], new Dictionary<int, FamilyProfileCurve>(),
            new Dictionary<int, int[]>(), new Dictionary<int, int[]>(), new Dictionary<int, int>());
        FamilyRevolutionRecord Revolution(int id, int host) => new(id, 92, 0, 1, [0, 0, 0], [1, 0, 0], At(host), [], 0);
        FamilyInstanceRecord Instance(int id, int host) => new(id, 1, 1, [0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], 5, At(host), [1, 0, 0]);

        foreach (int drawn in new[] { sweep.ProfilePlanes[0].ElementId, sweep.ProfilePlanes[^1].ElementId, held.Lines.First(line => line.SketchId == sweep.ProfileSketchId).Id })
        {
            var hosted = new (FamilyRecords Records, int Id)[]
            {
                (slid with { Extrusions = [.. slid.Extrusions, Extrusion(90, drawn)] }, 90),
                (slid with { Revolutions = [.. slid.Revolutions ?? [], Revolution(91, drawn)] }, 91),
                (slid with { Instances = [.. slid.Instances ?? [], Instance(92, drawn)] }, 92),
            };
            foreach (var (records, id) in hosted)
            {
                Assert.Same(records, FamilyProfileSlide.Apply(records, out string? detail));
                Assert.Equal($"profile of {sweep.Id} hosts {id}", detail);
            }
        }
        // Hosted on anything else, the profile is moved as it was.
        foreach (var records in new[]
        {
            slid with { Extrusions = [.. slid.Extrusions, Extrusion(90, 7)] },
            slid with { Revolutions = [.. slid.Revolutions ?? [], Revolution(91, 7)] },
            slid with { Instances = [.. slid.Instances ?? [], Instance(92, 7)] },
        })
        {
            Assert.NotSame(records, FamilyProfileSlide.Apply(records, out string? detail));
            Assert.Null(detail);
        }
    }

    // A normal that is no direction is no profile square to the arc: it is left as the file has it and refused further on, not thrown at.
    [Fact]
    public void AProfileNormalThatIsNoDirectionIsNotMovedAndIsNotAnError()
    {
        var held = Turned(Math.PI / 2);
        var slid = Slid(held, Far(held, 0.5));
        foreach (double[] normal in new double[][] { [double.NaN, 0, 1], [0, double.NaN, 0], [0, 0, 0], [double.PositiveInfinity, 0, 1], [0, 0, double.NegativeInfinity], [0, double.PositiveInfinity, 0] })
        {
            var records = slid with { Sweeps = [slid.Sweeps![0] with { ProfileNormal = normal }] };
            Assert.Same(records, FamilyProfileSlide.Apply(records, out string? detail));
            Assert.Null(detail);
        }
    }

    // The angles of an arc run the way its frame says: in a frame whose x axis points the other way the held end is the lower one, the
    // profile is carried up to it, and the normal of the profile is along the way the angles grow.
    [Theory]
    [InlineData(90.0, 0.5)]
    [InlineData(45.0, 0.25)]
    [InlineData(180.0, 1.0)]
    public void AnArcInAFrameWhoseHeldEndIsItsLowerOneIsSlidTheSame(double degrees, double fraction)
    {
        double angle = degrees * Math.PI / 180;
        var held = Turned(angle);
        var arc = held.Lines.Single(line => line.Id == 65).Arc!;
        // An angle t of the frame (x, y) is the angle pi - t of the frame (-x, y).
        var mirrored = held with
        {
            Lines = [.. held.Lines.Select(line => line.Id != 65 ? line : line with
                { Arc = arc with { XAxis = [.. arc.XAxis.Select(c => -c)], StartAngle = Math.PI - arc.StartAngle, EndAngle = Math.PI - arc.EndAngle } })],
        };
        Assert.True(mirrored.Lines.Single(line => line.Id == 65).Arc!.StartAngle < mirrored.Lines.Single(line => line.Id == 65).Arc!.EndAngle);

        var slid = Slid(mirrored, Far(mirrored, fraction));
        var expected = Slid(held, Far(held, fraction));
        var (before, after) = (expected.Sweeps![0], slid.Sweeps![0]);
        Assert.True(Distance(before.ProfileOrigin, after.ProfileOrigin) < 1e-9 && Distance(before.ProfileNormal, after.ProfileNormal) < 1e-9);
        // The profile stands square to the arc, its normal along the way the angles grow (a way no other test here has).
        var mirroredArc = mirrored.Lines.Single(line => line.Id == 65).Arc!;
        double to = Far(mirrored, fraction);
        Assert.Equal(1, Dot(after.ProfileNormal, [-Math.Sin(to) * mirroredArc.XAxis[0], 0, Math.Cos(to)]), 1e-9);

        var moved = FamilyProfileSlide.Apply(slid, out string? detail);
        Assert.Null(detail);
        Assert.True(Distance(moved.Sweeps![0].ProfileOrigin, mirrored.Sweeps![0].ProfileOrigin) < 1e-9);
        Assert.True(Distance(moved.Sweeps[0].ProfileNormal, mirrored.Sweeps[0].ProfileNormal) < 1e-9);
        var built = Faces(slid, 48, TurnedBy(angle));
        var reference = Faces(held, 48, TurnedBy(angle));
        Assert.Equal(reference.Count, built.Count);
        Assert.Equal(Volume(reference), Volume(built), 1e-9);
    }

    // Each sweep of the family is carried on from the records the one before it left, and none of them loses the others' move.
    [Fact]
    public void TwoSweepsAlongTheSameArcAreBothCarriedToTheHeldEnd()
    {
        var held = Turned(Math.PI / 2);
        var (first, second) = (Slid(held, Far(held, 0.25)), Slid(held, Far(held, 0.75)));
        const int shift = 1000;
        int sketch = held.Sweeps![0].ProfileSketchId;
        var copy = second.Sweeps![0] with
        {
            Id = second.Sweeps[0].Id + shift, ProfileSketchId = sketch + shift,
            ProfilePlanes = [.. second.Sweeps[0].ProfilePlanes.Select(plane => plane with { ElementId = plane.ElementId + shift })],
        };
        var two = first with
        {
            Lines = [.. first.Lines, .. second.Lines.Where(line => line.SketchId == sketch).Select(line => line with { Id = line.Id + shift, SketchId = sketch + shift })],
            Sweeps = [first.Sweeps![0], copy],
        };

        var moved = FamilyProfileSlide.Apply(two, out string? detail);

        Assert.Null(detail);
        foreach (var sweep in moved.Sweeps!)
        {
            Assert.True(Distance(sweep.ProfileOrigin, held.Sweeps[0].ProfileOrigin) < 1e-9);
            Assert.True(Distance(sweep.ProfileNormal, held.Sweeps[0].ProfileNormal) < 1e-9);
        }
        foreach (int by in new[] { 0, shift })
        {
            var profile = moved.Lines.Where(line => line.SketchId == sketch + by).ToList();
            var original = held.Lines.Where(line => line.SketchId == sketch).ToList();
            Assert.Equal(original.Count, profile.Count);
            Assert.All(original.Zip(profile), pair => Assert.True(Near(pair.First.Start, pair.Second.Start) && Near(pair.First.End, pair.Second.End)));
        }
    }

    /// <summary>Every way a path that is one arc can lie: the axis square to its plane, the axis it leaves along, the way along
    /// that axis, and the way to the centre along the third.</summary>
    public static IEnumerable<object[]> Orientations() =>
        from normal in new[] { 0, 1, 2 }
        from along in new[] { 0, 1, 2 }
        where along != normal
        from way in new[] { 1, -1 }
        from centre in new[] { 1, -1 }
        select new object[] { normal, along, way, centre };

    /// <summary>The orientations, each with a profile on the path, one moved to its side and with a hole, and one moved to the other
    /// side with a smaller arc: (offset, with a hole, radius).</summary>
    public static IEnumerable<object[]> OrientedProfiles() => Orientations().SelectMany(orientation => new object[][]
    {
        [.. orientation, 0.0, false, 0.6], [.. orientation, 0.15, true, 0.6], [.. orientation, -0.15, false, 0.35],
    });

    private static double[] Unit(int axis, int way) => [.. Enumerable.Range(0, 3).Select(i => i == axis ? (double)way : 0)];

    private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

    private static double[] Combine(double[] a, double by, double[] b) => [.. Enumerable.Range(0, 3).Select(i => a[i] + by * b[i])];

    private static double[] Cross(double[] a, double[] b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];

    /// <summary>Every way an arc can be drawn: the axis its plane is square to, the way its frame turns about that axis (the sign of
    /// the normal x axis crossed with y), the way its angle runs from the start to the end, the end the sketch holds, and the quarter
    /// turn of the circle (0 to 3) that end is at.</summary>
    public static IEnumerable<object[]> ArcDrawings() =>
        from normal in new[] { 0, 1, 2 }
        from turn in new[] { 1, -1 }
        from runs in new[] { 1, -1 }
        from end in new[] { 0, 1 }
        from quarter in new[] { 0, 1, 2, 3 }
        select new object[] { normal, turn, runs, end, quarter };

    // The path leaves the end the sketch holds the way the circle runs from there, and the centre is across it: taken here from the
    // parametric circle of the frame of the arc, for every way the frame can lie.
    [Theory]
    [MemberData(nameof(ArcDrawings))]
    public void TheWayAnArcLeavesTheEndTheSketchHoldsIsTheWayItsCircleRunsFromThere(int normal, int turn, int runs, int end, int quarter)
    {
        int u = (normal + 1) % 3, v = (normal + 2) % 3;
        double[] x = Unit(u, 1), y = Unit(v, turn);
        double theta = quarter * Math.PI / 2;
        double[] radial = Combine(Combine([0, 0, 0], Math.Cos(theta), x), Math.Sin(theta), y);
        // At the start the angle grows away from the held end if the arc runs on, at the end it falls.
        int goes = end == 0 ? runs : -runs;
        double[] tangent = Combine(Combine([0, 0, 0], -goes * Math.Sin(theta), x), goes * Math.Cos(theta), y);
        static FamilyStep Step(double[] vector) => new(Array.FindIndex(vector, value => Math.Abs(value) > 0.5), Math.Sign(vector.Sum()));

        var (leaves, centre) = FamilyModelBuilder.TurnFrame(normal, turn, runs, end, ((int)Math.Round(radial[u]), (int)Math.Round(radial[v])));

        Assert.Equal(Step(tangent), leaves);
        Assert.Equal(Step([-radial[0], -radial[1], -radial[2]]), centre);
    }

    // An arc that is the whole path is the same torus section whichever way it lies: its corners are all the radius of the profile
    // from the circle the profile's centre goes round, at the angles from where it starts to where the angle stops it, the facets look
    // out of the solid (into a hole), and the ends are square to the arc. All of it from the way the arc is put, not from the model.
    [Theory]
    [MemberData(nameof(OrientedProfiles))]
    public void AnArcOfAnyOrientationIsTheTorusSectionAboutTheCentreItIsGivenAt(int normal, int along, int way, int centre,
        double offset, bool hollow, double radius)
    {
        var model = SyntheticSweep.Oriented(normal, new FamilyStep(along, way), centre, offset, hollow);
        var sweep = Assert.Single(model.Sweeps);
        var turn = sweep.Turn!.Value;
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        positions[turn.Radius] = radius;
        const double angle = 1, pipe = 0.1, bore = 0.05;
        Assert.True(FamilySweepBuilder.Holds(sweep, positions, model.Variables.Select(variable => variable.Stored).ToArray()));
        var faces = FamilySweepBuilder.Faces(sweep, positions, 48);

        double[] n = Unit(normal, 1), t = Unit(along, way), c = Unit(3 - normal - along, centre);
        double q = Dot(Cross(n, t), c), core = radius - q * offset;
        Assert.Equal(1, Math.Abs(q));
        var middle = Combine(SyntheticSweep.Start, radius, c);
        // The circle the middle of the profile goes round; 0 is where it starts.
        double[] On(double theta) => Combine(Combine(middle, -core * Math.Cos(theta), c), core * Math.Sin(theta), t);
        int divisions = 3; // one radian is 2.55 times 22.5 degrees
        Assert.Equal(2 + (hollow ? 96 : 48) * divisions, faces.Count);

        foreach (var face in faces)
            foreach (var ring in (face.InnerVertices ?? []).Prepend(face.OuterVertices!))
                foreach (var corner in ring)
                {
                    var d = Combine(corner, -1, middle);
                    double high = Dot(d, n);
                    var flat = Combine(d, -high, n);
                    double theta = Math.Atan2(Dot(flat, t), -Dot(flat, c)), tube = Math.Sqrt(Math.Pow(Math.Sqrt(Dot(flat, flat)) - core, 2) + high * high);
                    Assert.InRange(theta, -1e-9, angle + 1e-9);
                    Assert.True(Math.Abs(tube - pipe) < 1e-9 || hollow && Math.Abs(tube - bore) < 1e-9, $"a corner {tube} from the circle");
                }

        var caps = faces.Where(face => face.OuterVertices!.Count == 48).ToList();
        Assert.Equal(2, caps.Count);
        var first = Assert.Single(caps, face => Distance(Centre(face), On(0)) < 1e-9);
        var last = Assert.Single(caps, face => Distance(Centre(face), On(angle)) < 1e-9);
        Assert.True(Distance(first.Normal, [-t[0], -t[1], -t[2]]) < 1e-9, "the start looks back along the path");
        Assert.True(Distance(last.Normal, Combine(Combine([0, 0, 0], Math.Sin(angle), c), Math.Cos(angle), t)) < 1e-9, "the end looks along the arc");
        Assert.Equal(hollow, first.InnerVertices != null && last.InnerVertices != null);

        foreach (var facet in faces.Where(face => face.OuterVertices!.Count == 4))
        {
            var middleOf = Centre(facet);
            var d = Combine(middleOf, -1, middle);
            var flat = Combine(d, -Dot(d, n), n);
            // From the point of the circle under the facet to the facet.
            var away = Combine(middleOf, -1, Combine(middle, core / Math.Sqrt(Dot(flat, flat)), flat));
            double tube = Math.Sqrt(Dot(away, away));
            bool inside = hollow && Math.Abs(tube - bore) < Math.Abs(tube - pipe);
            Assert.Equal(1, Math.Sqrt(Dot(facet.Normal, facet.Normal)), 1e-9);
            Assert.True(Dot(facet.Normal, away) * (inside ? -1 : 1) > 0.9 * tube, $"a facet {(inside ? "into the hole" : "out of the solid")}");
        }

        double area = 0.5 * 48 * (pipe * pipe - (hollow ? bore * bore : 0)) * Math.Sin(2 * Math.PI / 48);
        Assert.Equal(area * divisions * core * Math.Sin(angle / divisions), Volume(faces), 1e-6);
    }

    /// <summary>Which way the centre of an arc of <see cref="SyntheticSweep.Oriented"/> lies from the path, to the side the normal
    /// crossed with the direction of the path points to: 1 if it is that side, -1 if the other.</summary>
    internal static double CentreSide(int normal, int along, int way, int centre) =>
        Dot(Cross(Unit(normal, 1), Unit(along, way)), Unit(3 - normal - along, centre));

    // A profile reaches the centre of the arc only from the side the centre is on: the same profile, moved to the one side or the
    // other, is a pipe about the arc or a pipe that would pass through its centre, which is no solid.
    [Theory]
    [MemberData(nameof(Orientations))]
    public void AProfileReachesTheCentreOfAnArcOnlyFromTheSideTheCentreIsOn(int normal, int along, int way, int centre)
    {
        double q = CentreSide(normal, along, way, centre);
        foreach (double offset in new[] { 0.3, -0.3 })
        {
            var model = SyntheticSweep.Oriented(normal, new FamilyStep(along, way), centre, offset);
            var sweep = Assert.Single(model.Sweeps);
            var stored = model.Variables.Select(variable => variable.Stored).ToArray();
            foreach (double radius in new[] { 0.35, 0.7 })
            {
                var positions = (double[])stored.Clone();
                positions[sweep.Turn!.Value.Radius] = radius;
                // The middle of the circle of 0.1 is that far from the centre, and its edge nearest to it 0.1 less.
                bool whole = radius - q * offset > 0.1;

                Assert.True(whole == FamilySweepBuilder.Holds(sweep, positions, stored), $"offset {offset}, radius {radius}, {(whole ? "whole" : "to the centre")}");
            }
        }
    }

    [Fact]
    public void TheStoredFacesOfASweepAlongAnArcOfAnotherAngleAreItsFacesAtTheStoredPositions()
    {
        var model = Built(Turned(Math.PI / 4));
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        // The file cuts the arc in the facets the sweep is cut in: one for one, each on the torus about the arc.
        static bool Facet(GeoFace face) => face.OuterVertices!.Count == 4;
        var fine = FamilySweepBuilder.Faces(sweep, positions).Where(Facet).ToList();
        foreach (var face in fine)
            face.Surface = RvtIO.Internal.ExactSurface.RevolvedCircle([-0.5, 0, 0], [-1, 0, 0], [0, 0, 1], [0, 1, 0], 0.5, 0, 0.1);
        List<GeoFace> stored = [.. FamilySweepBuilder.Faces(sweep, positions).Where(face => !Facet(face)), .. fine];
        foreach (var face in stored) face.RenderStyleId = 7;
        string? Matched(IReadOnlyList<GeoFace> faces) => FamilySavedState.Match(model,
            new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2, [Bend] = 0.5, [SweepAngle] = Math.PI / 4 }, (_, _) => 0,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [Sweep] = faces }).Refusal?.Detail;

        Assert.Null(Matched(stored));
        // A torus of another radius, a row of faces that stops short of the end, and an end face that is not square to the arc.
        var wrong = stored.Select(face => face.Copy()).ToList();
        foreach (var face in wrong.Where(Facet))
            face.Surface = RvtIO.Internal.ExactSurface.RevolvedCircle([-0.5, 0, 0], [-1, 0, 0], [0, 0, 1], [0, 1, 0], 0.55, 0, 0.1);
        Assert.NotNull(Matched(wrong));
        Assert.NotNull(Matched([.. stored.Where(face => !Facet(face) || face.OuterVertices!.All(corner => corner[2] < 0.2))]));
        var crooked = stored.Select(face => face.Copy()).ToList();
        var cap = crooked.Single(face => !Facet(face) && face.Normal[0] > 0.5);
        cap.OuterVertices = [.. cap.OuterVertices!.Select(corner => new[] { corner[0], corner[1], corner[2] + 0.01 })];
        Assert.NotNull(Matched(crooked));
    }

    // The corners of the faces the file stores at the end of an arc of half a turn come out a hair past it, on the other side of the
    // circle, where the angle is minus a half turn: they are at the end all the same.
    [Fact]
    public void TheFacesOfASweepAlongAHalfTurnReachTheEndOfTheArcWithinTheToleranceFromEitherSide()
    {
        var model = Built(Turned(Math.PI));
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        static bool Facet(GeoFace face) => face.OuterVertices!.Count == 4;
        string? Matched(IReadOnlyList<GeoFace> faces) => FamilySavedState.Match(model,
            new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2, [Bend] = 0.5, [SweepAngle] = Math.PI }, (_, _) => 0,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [Sweep] = faces }).Refusal?.Detail;
        // The arc ends at x = 0 on the level, where it looks down: a corner past it is lower.
        List<GeoFace> Stored(double past)
        {
            var fine = FamilySweepBuilder.Faces(sweep, positions).Where(Facet).ToList();
            foreach (var face in fine)
            {
                face.Surface = RvtIO.Internal.ExactSurface.RevolvedCircle([-0.5, 0, 0], [-1, 0, 0], [0, 0, 1], [0, 1, 0], 0.5, 0, 0.1);
                face.OuterVertices = [.. face.OuterVertices!.Select(corner =>
                    corner[0] > -0.4 && Math.Abs(corner[2]) < 1e-9 ? new[] { corner[0], corner[1], corner[2] - past } : corner)];
            }
            List<GeoFace> stored = [.. FamilySweepBuilder.Faces(sweep, positions).Where(face => !Facet(face)), .. fine];
            foreach (var face in stored) face.RenderStyleId = 7;
            return stored;
        }

        Assert.Null(Matched(Stored(0)));
        Assert.Null(Matched(Stored(4e-7)));
        Assert.Null(Matched(Stored(-4e-7)));
        // Further off than the tolerance it is not at the end.
        Assert.NotNull(Matched(Stored(5e-6)));
        Assert.NotNull(Matched(Stored(-5e-6)));
    }

    [Fact]
    public void TheStoredFacesOfASweepAreItsFacesAtTheStoredPositions()
    {
        var model = Built(Rounded());
        var stored = Stored(model);

        Assert.Null(Match(model, stored));
        // One face in another place, one of another material, a curve of another radius and a segment without its curved faces.
        var moved = stored.Select(face => face.Surface == null ? face.Copy() : face).ToList();
        moved[0].OuterVertices = [.. moved[0].OuterVertices!.Select(corner => new[] { corner[0] + 0.01, corner[1], corner[2] })];
        Assert.NotNull(Match(model, moved));
        var painted = stored.Select(face => face.Copy()).ToList();
        painted[0].RenderStyleId = 8;
        Assert.NotNull(Match(model, painted));
        Assert.NotNull(Match(model, Stored(model, radius: 0.11)));
        Assert.NotNull(Match(model, [.. stored.Where(face => face.Surface == null || face.OuterVertices![0][0] > -0.5)]));
        // The file cuts the quarter into three chords and halves each: those corners lie on the chords.
        Assert.Null(Match(model, Stored(model, chords: true)));
    }

    // An arc of the profile that is no whole quarter is cut between the corners of its loop, as in an extrusion, and its corners lie
    // on its circle; the sweep along a straight path is no longer refused for it.
    [Fact]
    public void AnArcOfTheProfileThatIsNoWholeQuarterIsCutOnItsCircle()
    {
        double angle = 1.4, endY = 0.15 + 0.1 * Math.Sin(angle);
        var records = Rounded(angle);

        var faces = Faces(records, (Width, 2), (Height, 2), (Depth, 0.2));

        // The end of the left leg at the level: its corners between the ends of the arc are on the circle about (0.1, 0.15) in the
        // depth and the height of the profile.
        var between = faces.SelectMany(face => face.OuterVertices!)
            .Where(corner => Math.Abs(corner[2]) < 1e-9 && corner[0] < 0 && corner[1] > 0.15 + 1e-6 && corner[1] < endY - 1e-6)
            .DistinctBy(corner => Math.Round(corner[1], 9)).ToList();
        Assert.True(between.Count >= 2);
        Assert.All(between, corner =>
            Assert.Equal(0.1, Math.Sqrt(Math.Pow(corner[0] + 1 - 0.1, 2) + Math.Pow(corner[1] - 0.15, 2)), 1e-9));
    }

    // An arc of no whole quarters (Quarters 0) runs from the corner of its loop before it to the corner after it, as in an extrusion:
    // the quarter of the rounded profile written so is cut into the same faces, and the faces on its cylinder are the ones of its piece.
    [Fact]
    public void AnArcOfNoWholeQuartersIsCutBetweenTheCornersOfItsLoopAndTakesItsStoredFaces()
    {
        var model = Built(Rounded());
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var between = sweep with
        {
            Arcs = [.. sweep.Arcs!.Select(loop => (IReadOnlyList<FamilyArcSegment?>)[.. loop.Select(arc =>
                arc is { } own ? own with { StartQuarter = 0, Quarters = 0 } : arc)])],
        };

        var (quarter, turned) = (FamilySweepBuilder.Faces(sweep, positions), FamilySweepBuilder.Faces(between, positions));

        Assert.Equal(quarter.Count, turned.Count);
        Assert.Equal(Volume(quarter), Volume(turned), 1e-12);
        Assert.Null(Match(model with { Sweeps = [between] }, Stored(model)));
        Assert.NotNull(Match(model with { Sweeps = [between] }, Stored(model, radius: 0.11)));
    }

    private static string? Match(FamilyModel model, IReadOnlyList<GeoFace> stored) => FamilySavedState.Match(model,
        new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2 }, (_, _) => 0,
        new Dictionary<int, IReadOnlyList<GeoFace>> { [Sweep] = stored }).Refusal?.Detail;

    /// <summary>The faces the file stores for the rounded sweep as saved: its flat faces with three chords to the quarter, and
    /// the curved ones in finer flat pieces on their cylinders.</summary>
    private static List<GeoFace> Stored(FamilyModel model, double radius = 0.1, bool chords = false)
    {
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var flat = FamilySweepBuilder.Faces(sweep, positions).Where(face => !Curved(face));
        var fine = FamilySweepBuilder.Faces(sweep, positions, chords ? 24 : 48).Where(Curved).ToList();
        if (chords) fine = fine.ConvertAll(face => Halved(face, FamilySweepBuilder.Faces(sweep, positions)));
        foreach (var face in fine) face.Surface = CylinderOf(face, radius);
        List<GeoFace> faces = [.. flat, .. fine];
        foreach (var face in faces) face.RenderStyleId = 7;
        return faces;
    }

    // A flat face of the rounded sweep is square to an axis; a curved facet is square to the axis of its segment only.
    private static bool Curved(GeoFace face) => face.Normal.Count(component => Math.Abs(component) > 1e-9) > 1;

    // The corners of a quarter cut into six, moved onto the three chords of the coarse cut: every other one stays.
    private static GeoFace Halved(GeoFace face, List<GeoFace> coarse)
    {
        var corners = coarse.Where(Curved).SelectMany(quad => quad.OuterVertices!).ToList();
        double[] Near(double[] point)
        {
            if (corners.Any(corner => Distance(corner, point) < 1e-9)) return point;
            // The middle of the chord whose ends are the two nearest corners of the coarse cut.
            var two = corners.DistinctBy(corner => (Math.Round(corner[0], 9), Math.Round(corner[1], 9), Math.Round(corner[2], 9)))
                .OrderBy(corner => Distance(corner, point)).Take(2).ToList();
            return [(two[0][0] + two[1][0]) / 2, (two[0][1] + two[1][1]) / 2, (two[0][2] + two[1][2]) / 2];
        }
        var copy = face.Copy();
        copy.OuterVertices = [.. face.OuterVertices!.Select(Near)];
        return copy;
    }

    private static double Distance(double[] a, double[] b) => Math.Sqrt(a.Zip(b).Sum(p => (p.First - p.Second) * (p.First - p.Second)));

    // The cylinder of the quarter arc of the rounded profile along the segment the face is on: its axis runs along that segment.
    private static RvtIO.Internal.ExactSurface CylinderOf(GeoFace face, double radius)
    {
        var corners = face.OuterVertices!;
        // The facet is square to the direction of its segment: the axis its normal has nothing of.
        int along = Math.Abs(face.Normal[0]) < 1e-9 ? 0 : 2;
        bool top = along == 0;
        bool left = !top && corners[0][0] < 0;
        double[] origin = top ? [0, 0.15, 2 - 0.1] : [left ? -1 + 0.1 : 1 - 0.1, 0.15, 0];
        double[] z = top ? [1, 0, 0] : [0, 0, 1];
        double[] x = top ? [0, 1, 0] : [1, 0, 0];
        double[] y = top ? [0, 0, 1] : [0, 1, 0];
        return RvtIO.Internal.ExactSurface.Cylinder(origin, x, y, z, radius)!;
    }
}

/// <summary>A profile of 0.3 by 0.25 swept up the left side, along the top and down the right side of an opening 2 wide and 2
/// high, standing on a level, as a door frame is made: the profile is drawn from planes that stand on the left side of the path,
/// with its lines held to them.</summary>
internal static class SyntheticSweep
{
    public const int Sweep = 50;
    public const long Width = 100, Height = 101, Depth = 105, Offset = 106;

    /// <summary>How far inside the path the middle of the area of the rounded profile is: the rectangle, less the square of the
    /// corner, with the three triangles of the quarter cut in three.</summary>
    public static readonly double RoundedCentre =
        (0.075 * 0.05 - (0.01 * 0.15 - 0.0025 * (3 * 0.1 + 0.1 / 3 * (2 + Math.Sqrt(3))))) / 0.0725;

    private static readonly (int Profile, int Path)[] Sides =
        [(71, 61), (71, 62), (71, 63), (71, 64), (72, 61), (72, 62), (72, 63), (72, 64), (73, 61), (73, 62), (74, 61), (74, 62), (74, 63), (74, 64)];

    public static int SideTag(int profile, int path) => 10 + Array.IndexOf(Sides, (profile, path));

    public static FamilyRecords Pi() => Records(false);

    // A face splitter on the sweep: a sketch of one straight line, the ends of which stick to its faces.
    public static FamilyRecords Split()
    {
        const int Splitter = 171, SplitterSketch = 170, SplitterLine = 172;
        var records = Pi();
        return records with
        {
            Lines = [.. records.Lines, new(SplitterLine, SplitterSketch, true, [-1, 0, 2], [1, 0, 2])],
            Dimensions = [.. records.Dimensions, SyntheticFamily.Alignment(35, 2, (8, 0, -1), (Splitter, 0, -1))],
            Referrers =
            [
                .. records.Referrers,
                new(Splitter, "FaceSplitter", "FaceSplitter.m_sketchId", SplitterSketch),
                new(Splitter, "FaceSplitter", "Pick.ElemPick.m_elemId", Sweep),
                new(SplitterLine, "CurveElem", "SketchStickToEndRefCurveData.GeomRef.m_elemId", Sweep),
                new(SplitterLine, "CurveElem", "SketchMembership.GroupMembership.m_groupId", SplitterSketch),
            ],
        };
    }

    public static FamilyRecords Frame() => Records(true);

    private static FamilyRecords Records(bool closed)
    {
        FamilyPlaneRecord[] planes =
        [
            new(1, "RefPlane", 1, [0, 0, 0], [1, 0, 0]), new(2, "RefPlane", 12, [-1, 0, 0], [1, 0, 0]),
            new(3, "RefPlane", 12, [1, 0, 0], [1, 0, 0]), new(4, "RefPlane", 4, [0, 0, 0], [0, 1, 0]),
            new(7, "Level", 0, [0, 0, 0], [0, 0, 1]), new(8, "RefPlane", 8, [0, 0, 2], [0, 0, 1]),
        ];
        List<FamilyDimensionRecord> dimensions =
        [
            SyntheticFamily.Linear(20, 0, 136, [(2, 0, -1), (1, 0, -1), (3, 0, -1)], [2, 2], [-1, -1], [1, 1]),
            SyntheticFamily.Linear(21, 0, 8, [(2, 0, -1), (3, 0, -1)], [0], [Width], [2]),
            SyntheticFamily.Linear(24, 2, 8, [(7, 0, -1), (8, 0, -1)], [0], [Height], [2]),
            SyntheticFamily.Alignment(30, 0, (2, 0, -1), (61, 0, -1)), SyntheticFamily.Alignment(31, 0, (3, 0, -1), (63, 0, -1)),
            SyntheticFamily.Alignment(32, 2, (8, 0, -1), (62, 0, -1)),
            // The profile: its lower line on the third plane, the upper one 0.25 from it, the outer one 0.1 outside the fourth
            // and the inner one the depth inside it.
            SyntheticFamily.Alignment(84, 1, (81, 0, -1), (71, 0, -1)),
            SyntheticFamily.Linear(85, 1, 12, [(81, 0, -1), (73, 0, -1)], [1], [-1], [0.25]),
            SyntheticFamily.Linear(86, 0, 12, [(74, 0, -1), (82, 0, -1)], [1], [-1], [0.1]),
            SyntheticFamily.Linear(87, 0, 8, [(82, 0, -1), (72, 0, -1)], [0], [Depth], [0.2]),
        ];
        List<FamilySketchLine> lines =
        [
            new(61, 60, true, [-1, 0, 0], [-1, 0, 2]), new(62, 60, true, [-1, 0, 2], [1, 0, 2]),
            new(63, 60, true, [1, 0, 2], [1, 0, 0]),
            new(71, 70, true, [-1.1, 0, 0], [-0.8, 0, 0]), new(72, 70, true, [-0.8, 0, 0], [-0.8, 0.25, 0]),
            new(73, 70, true, [-0.8, 0.25, 0], [-1.1, 0.25, 0]), new(74, 70, true, [-1.1, 0.25, 0], [-1.1, 0, 0]),
        ];
        List<FamilySketchJoint> joints = [new(61, 1, 62, 0), new(62, 1, 63, 0), new(71, 1, 72, 0), new(72, 1, 73, 0),
            new(73, 1, 74, 0), new(74, 1, 71, 0)];
        if (closed)
        {
            lines.Add(new(64, 60, true, [1, 0, 0], [-1, 0, 0]));
            joints.AddRange([new(63, 1, 64, 0), new(64, 1, 61, 0)]);
            dimensions.Add(SyntheticFamily.Alignment(33, 2, (7, 0, -1), (64, 0, -1)));
        }
        else
            dimensions.AddRange([SyntheticFamily.Alignment(33, 2, (7, 0, -1), (61, 0, 0)),
                SyntheticFamily.Alignment(34, 2, (7, 0, -1), (63, 0, 1))]);
        var sweep = new FamilySweepRecord(Sweep, 60, [0, 0, 0], [0, 1, 0], new(4, -1, -1),
            closed ? [new(61, false), new(62, false), new(63, false), new(64, false)] : [new(61, false), new(62, false), new(63, false)],
            closed, 70, [-1, 0, 0], [0, 0, 1], [[new(71, false), new(72, false), new(73, false), new(74, false)]], 61,
            [
                new(80, "ProfileRefPlane", 12, [-1, 0, 0], [0, 0, 1]), new(81, "ProfileRefPlane", 12, [-1, 0, 0], [0, 1, 0]),
                new(82, "ProfileRefPlane", 12, [-1, 0, 0], [1, 0, 0]),
            ],
            Sides.Where(side => closed || side.Path != 64).ToDictionary(side => SideTag(side.Profile, side.Path),
                side => new FamilySideFace(side.Profile, side.Path)));
        return new FamilyRecords(dimensions, lines, joints,
            [new(60, "VarSketchPPConstrObj"), new(70, "VarSketchPPConstrObj"), new(70, "VarSketchHorVerConstrObj")], planes, [],
            [
                new(Sweep, "SweepElem", "SweepElem.m_pathSketchId", 60), new(Sweep, "SweepElem", "ProfileData.m_profileSketchId", 70),
                new(Sweep, "SweepElem", "ProfileData.m_profileRefPlaneId", 80),
                new(80, "ProfileRefPlane", "ProfileRefPlane.m_curveElemId", 61),
                new(80, "ProfileRefPlane", "SketchMembership.GroupMembership.m_groupId", 60),
                new(81, "ProfileRefPlane", "ProfileRefPlane.m_masterPlaneId", 80),
                new(82, "ProfileRefPlane", "SketchMembership.GroupMembership.m_groupId", 70),
                new(90, "SketchPlane", "OnDatumPlaneRef.OneElementMovablePlaneRef.m_datumPlaneId", 80),
                new(61, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", 62),
                new(60, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", 61),
            ], [], new HashSet<long>(), [], Sweeps: [sweep]);
    }

    /// <summary><see cref="Pi"/> with the inner side of its profile slanted: the depth places its lower end and a lock its
    /// upper one, 0.15 inside the path.</summary>
    public static FamilyRecords SlantedSide() => Holding71(Pi().WithLine(72, line => line with { End = [-0.85, 0.25, 0] })
        .WithLine(73, line => line with { Start = [-0.85, 0.25, 0] }).Without(87)
        .Add(SyntheticFamily.Linear(87, 0, 8, [(82, 0, -1), (72, 0, 0)], [0], [Depth], [0.2]))
        .Add(SyntheticFamily.Linear(88, 0, 12, [(82, 0, -1), (73, 0, 0)], [1], [-1], [0.15])));

    /// <summary><see cref="Pi"/> with a chamfer (75) between the top of its profile and its outer side.</summary>
    public static FamilyRecords Chamfered()
    {
        var records = Pi().WithLine(73, line => line with { End = [-0.95, 0.25, 0] })
            .WithLine(74, line => line with { Start = [-1.1, 0.2, 0] }).Without(85)
            .Add(SyntheticFamily.Linear(85, 1, 12, [(81, 0, -1), (73, 0, -1)], [1], [-1], [0.25]))
            .Add(SyntheticFamily.Linear(88, 0, 12, [(82, 0, -1), (73, 0, 1)], [1], [-1], [0.05]))
            .Add(SyntheticFamily.Linear(89, 1, 12, [(81, 0, -1), (74, 0, 0)], [1], [-1], [0.2]));
        var sweep = records.Sweeps![0];
        return Holding71(records with
        {
            Lines = [.. records.Lines, new(75, 70, true, [-0.95, 0.25, 0], [-1.1, 0.2, 0])],
            Joints = [.. records.Joints.Where(joint => joint.LineId != 73), new(73, 1, 75, 0), new(75, 1, 74, 0)],
            Sweeps = [sweep with { Loops = [[new(71, false), new(72, false), new(73, false), new(75, false), new(74, false)]] }],
        });
    }

    // Beside a slanted line a horizontal or vertical constraint has to name the line it holds.
    private static FamilyRecords Holding71(FamilyRecords records) => records with
    {
        Constraints = [.. records.Constraints.Select(c => c.ClassName == "VarSketchHorVerConstrObj" ? c with { CurveId = 71 } : c)],
    };

    /// <summary>The sweep of <see cref="Pi"/> along a 3D path: its path is the three lines it was picked from, in a sketch of
    /// model lines that holds a fourth, and the record of the path (59) names the sweep, as the member that stands for the first
    /// line (57) names that line, which the plane the profile stands on names through the member.</summary>
    public static FamilyRecords Picked()
    {
        var records = Pi();
        return records with
        {
            Lines = [.. records.Lines, new(65, 60, true, [-2, 0, 0], [-2, 0, 1]), new(57, 0, true, [-1, 0, 0], [-1, 0, 2])],
            Referrers =
            [
                .. records.Referrers.Where(referrer => referrer.Field is not ("SweepElem.m_pathSketchId" or "ProfileRefPlane.m_curveElemId")),
                new(Sweep, "SweepElem", "SweepElem.m_path3dId", 59), new(59, "Path3d", "SketchBase.m_userId", Sweep),
                // The record of the path holds the plane the profile stands on and the member, as a sketch holds its lines.
                new(59, "Path3d", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", 80),
                new(59, "Path3d", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", 57),
                new(57, "CurveElem", "EdgeRefCurveData.GeomRef.m_elemId", 61), new(57, "CurveElem", "Path3dMembership.GroupMembership.m_groupId", 59),
                new(80, "ProfileRefPlane", "ProfileRefPlane.m_curveElemId", 57),
                new(80, "ProfileRefPlane", "Path3dMembership.GroupMembership.m_groupId", 59),
            ],
        };
    }

    /// <summary>The sweep with the upper inner corner of its profile rounded by a quarter arc of radius 0.1, whose ends the
    /// sketch holds at their angles: both, one (the other placed by its join and a locked dimension) or none.</summary>
    public static FamilyRecords Rounded(int heldEnds = 2)
    {
        var records = Pi();
        var sweep = records.Sweeps![0];
        var arc = new FamilyArc([-0.9, 0.15, 0], [1, 0, 0], [0, 1, 0], 0.1, 0, Math.PI / 2);
        List<FamilySketchLine> lines = [.. records.Lines.Where(line => line.Id is not (72 or 73)),
            new(72, 70, true, [-0.8, 0, 0], [-0.8, 0.15, 0]), new(75, 70, false, [-0.8, 0.15, 0], [-0.9, 0.25, 0], arc),
            new(73, 70, true, [-0.9, 0.25, 0], [-1.1, 0.25, 0])];
        return records with
        {
            Lines = lines,
            Joints = [.. records.Joints.Where(joint => joint.LineId is not (72 or 73)), new(72, 1, 75, 0), new(75, 1, 73, 0),
                new(73, 1, 74, 0)],
            ArcEndAngles = [.. new[] { new FamilyArcEndAngle(70, 75, 0), new FamilyArcEndAngle(70, 75, 1) }.Take(heldEnds)],
            Dimensions =
            [
                .. records.Dimensions,
                SyntheticFamily.Linear(88, 0, 12, [(82, 0, -1), (75, 0, 1)], [1], [-1], [0.1]),
                // The radius of the arc is what its centre and its ends leave: the end of the lower side holds it.
                SyntheticFamily.Linear(89, 1, 12, [(75, 0, 0), (73, 0, -1)], [1], [-1], [0.1]),
            ],
            RadialDimensions = [new(91, new(75, 0, -1), -1, 0.1, 12, 1, false, 0)],
            Constraints = [.. records.Constraints, new(70, "VarSketchArcEndAngleConstrObj")],
            Sweeps = [sweep with
            {
                Loops = [[new(71, false), new(72, false), new(75, false), new(73, false), new(74, false)]],
            }],
        };
    }

    /// <summary><see cref="Rounded"/> with the arc turned only <paramref name="angle"/> from its start, so that it is no whole
    /// quarter: the sketch holds both ends at their angles, the radius 0.1 and the centre as before, and the end of the arc is
    /// where its line 73 and the dimensions 85 and 88 put it.</summary>
    public static FamilyRecords Rounded(double angle)
    {
        var records = Rounded();
        double endX = -0.9 + 0.1 * Math.Cos(angle), endY = 0.15 + 0.1 * Math.Sin(angle);
        var arc = new FamilyArc([-0.9, 0.15, 0], [1, 0, 0], [0, 1, 0], 0.1, 0, angle);
        return records.WithLine(75, line => line with { End = [endX, endY, 0], Arc = arc })
            .WithLine(73, line => line with { Start = [endX, endY, 0], End = [-1.1, endY, 0] })
            .WithLine(74, line => line with { Start = [-1.1, endY, 0] })
            .Without(85).Without(88).Without(89)
            .Add(SyntheticFamily.Linear(85, 1, 12, [(81, 0, -1), (73, 0, -1)], [1], [-1], [endY]))
            .Add(SyntheticFamily.Linear(88, 0, 12, [(82, 0, -1), (75, 0, 1)], [1], [-1], [0.1 + 0.1 * Math.Cos(angle)]))
            .Add(SyntheticFamily.Linear(89, 1, 12, [(75, 0, 0), (73, 0, -1)], [1], [-1], [0.1 * Math.Sin(angle)]));
    }

    /// <summary><see cref="Rounded(double)"/> with the arc held at its start only, and without the radius: the parameter
    /// <see cref="Offset"/> gives how far inside the path its other end is.</summary>
    public static FamilyRecords HalfHeld(double angle)
    {
        var records = Rounded(angle);
        return records.Without(88).Without(89)
            .Add(SyntheticFamily.Linear(88, 0, 8, [(82, 0, -1), (75, 0, 1)], [0], [Offset], [0.1 + 0.1 * Math.Cos(angle)])) with
        {
            ArcEndAngles = [new FamilyArcEndAngle(70, 75, 0)],
            RadialDimensions = [],
        };
    }

    /// <summary><see cref="HalfHeld"/> with a second arc (76) below the first on the same circle, aligned to it: the sketch holds
    /// both where they meet, <see cref="Depth"/> inside the path, and locked lengths place their other ends.</summary>
    public static FamilyRecords HalfHeldPair()
    {
        const double angle = 1.4;
        double inside = 0.1 + 0.1 * Math.Cos(angle), lowX = -1 + inside, lowY = 0.15 - 0.1 * Math.Sin(angle);
        var arc = new FamilyArc([-0.9, 0.15, 0], [1, 0, 0], [0, 1, 0], 0.1, 2 * Math.PI - angle, 2 * Math.PI);
        var records = HalfHeld(angle).Without(87).Without(88)
            .WithLine(71, line => line with { End = [lowX, 0, 0] })
            .WithLine(72, line => line with { Start = [lowX, 0, 0], End = [lowX, lowY, 0] })
            .Add(SyntheticFamily.Linear(87, 0, 12, [(82, 0, -1), (72, 0, -1)], [1], [-1], [inside]))
            .Add(SyntheticFamily.Linear(88, 0, 12, [(82, 0, -1), (75, 0, 1)], [1], [-1], [inside]))
            .Add(SyntheticFamily.Linear(89, 1, 12, [(81, 0, -1), (75, 0, 0)], [1], [-1], [0.15]))
            .Add(SyntheticFamily.Linear(92, 1, 12, [(81, 0, -1), (76, 0, 0)], [1], [-1], [lowY]))
            .Add(SyntheticFamily.Linear(93, 0, 8, [(82, 0, -1), (75, 0, 0)], [0], [Depth], [0.2]));
        return records with
        {
            Lines = [.. records.Lines, new(76, 70, false, [lowX, lowY, 0], [-0.8, 0.15, 0], arc)],
            Joints = [.. records.Joints.Where(joint => (joint.LineId, joint.OtherLineId) != (72, 75)), new(72, 1, 76, 0), new(76, 1, 75, 0)],
            ArcEndAngles = [new FamilyArcEndAngle(70, 75, 0), new FamilyArcEndAngle(70, 76, 1)],
            ArcAlignments = [new(195, new(76, 0, -1), new(75, 0, -1), 14)],
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [70] = new([0, 0, 1], new(80, -1, -1)) },
            Sweeps = [records.Sweeps![0] with
            {
                Loops = [[new(71, false), new(72, false), new(76, false), new(75, false), new(73, false), new(74, false)]],
            }],
        };
    }

    /// <summary><see cref="Pi"/> with an arc of no whole quarters for the inner side of its profile (72), about a centre 0.15 inside
    /// the path, both ends of which the sketch holds at their angles.</summary>
    public static FamilyRecords Bulged()
    {
        double half = Math.Atan2(0.125, 0.05);
        var arc = new FamilyArc([-0.85, 0.125, 0], [1, 0, 0], [0, 1, 0], Math.Sqrt(0.05 * 0.05 + 0.125 * 0.125), -half, half);
        var records = Pi().WithLine(72, line => new(72, 70, false, line.Start, line.End, arc)).Without(87)
            .Add(SyntheticFamily.Linear(87, 0, 8, [(82, 0, -1), (72, 0, 0)], [0], [Depth], [0.2]))
            .Add(SyntheticFamily.Linear(88, 0, 12, [(82, 0, -1), (72, 0, 1)], [1], [-1], [0.2]));
        return records with
        {
            ArcEndAngles = [new FamilyArcEndAngle(70, 72, 0), new FamilyArcEndAngle(70, 72, 1)],
            Constraints = [.. records.Constraints, new(70, "VarSketchArcEndAngleConstrObj")],
        };
    }

    /// <summary><see cref="Pi"/> with its path on a plane (9) the parameter <see cref="Offset"/> in front of the centre plane, and
    /// the top of its profile measured by nothing but an unlocked length from that centre plane.</summary>
    public static FamilyRecords LooseTop()
    {
        var records = Pi().Without(85);
        return (records with
        {
            Planes = [.. records.Planes.Select(plane => plane.ElementId == 4 ? plane with { Origin = [0, -1, 0] } : plane),
                new(9, "RefPlane", 12, [0, 0, 0], [0, 1, 0])],
            Sweeps = [records.Sweeps![0] with { PathHost = new(9, -1, -1) }],
        }).Add(SyntheticFamily.Linear(40, 1, 8, [(4, 0, -1), (9, 0, -1)], [0], [Offset], [1]))
            .Add(SyntheticFamily.Linear(41, 1, 12, [(4, 0, -1), (73, 0, -1)], [0], [-1], [1.25]));
    }

    /// <summary>The tags of the end faces of <see cref="Capped"/>: the start of its path and the end.</summary>
    public const int StartCap = 8, EndCap = 9;

    /// <summary>The sweep of <see cref="Pi"/> whose start leg begins on a plane the parameter <see cref="Offset"/> above the level,
    /// which holds the end face at the start of the path; the end of the path is held by the end face to the level. With
    /// <paramref name="lastLineDrawnBackwards"/> the line of the last leg is drawn up, and the path runs it from its end.</summary>
    public static FamilyRecords Capped(bool lastLineDrawnBackwards = false)
    {
        var records = Pi();
        var sweep = records.Sweeps![0];
        return records with
        {
            Planes = [.. records.Planes, new(9, "RefPlane", 12, [0, 0, 0.5], [0, 0, 1])],
            Lines = [.. records.Lines.Select(line => line.Id == 61 ? line with { Start = [-1, 0, 0.5] }
                : line.Id == 63 && lastLineDrawnBackwards ? line with { Start = line.End, End = line.Start } : line)],
            Joints = [.. records.Joints.Select(joint => lastLineDrawnBackwards && joint is { LineId: 62, OtherLineId: 63 } ? joint with { OtherEnd = 1 } : joint)],
            Dimensions =
            [
                .. records.Dimensions.Where(dimension => dimension.Id is not (33 or 34)),
                SyntheticFamily.Linear(40, 2, 8, [(7, 0, -1), (9, 0, -1)], [0], [Offset], [0.5]),
                SyntheticFamily.Alignment(33, 2, (9, 0, -1), (Sweep, StartCap, -1)),
                SyntheticFamily.Alignment(34, 2, (7, 0, -1), (Sweep, EndCap, -1)),
            ],
            Sweeps = [sweep with
            {
                EndFaces = new Dictionary<int, bool> { [StartCap] = false, [EndCap] = true },
                Path = lastLineDrawnBackwards ? [new(61, false), new(62, false), new(63, true)] : sweep.Path,
            }],
        };
    }

    /// <summary>The sweep of <see cref="Pi"/> with a circle for its profile, about the path: the closed arc 77 of its sketch as the
    /// file has it, and the two half arcs, -1 and -2, the profile has of it. Its diameter is the parameter <see cref="Depth"/>.</summary>
    public static FamilyRecords Round(int? facets = null) =>
        Round(facets is int count ? Enumerable.Range(10, 6).ToDictionary(tag => tag, _ => count) : null);

    /// <summary>The sweep of <see cref="Round(int?)"/> with the faces the file stores for each of the six tags (10 to 12 for the
    /// first half along the three segments, 13 to 15 for the second), or for none of them.</summary>
    public static FamilyRecords Round(Dictionary<int, int>? facets)
    {
        var records = Pi();
        var sweep = records.Sweeps![0];
        FamilyArc Half(double from) => new([-1, 0, 0], [1, 0, 0], [0, 1, 0], 0.1, from, from + Math.PI);
        double[] East = [-0.9, 0, 0], West = [-1.1, 0, 0];
        return records with
        {
            Lines = [.. records.Lines.Where(line => line.Id < 70),
                new(77, 70, false, East, East, Half(0) with { EndAngle = 0 }),
                new(-1, 70, false, East, West, Half(0), 77), new(-2, 70, false, West, East, Half(Math.PI), 77)],
            Joints = [.. records.Joints.Where(joint => joint.LineId < 70), new(-1, 1, -2, 0), new(-2, 1, -1, 0)],
            Constraints = [new(60, "VarSketchPPConstrObj"), new(70, "VarSketchPPConstrObj")],
            Dimensions =
            [
                .. records.Dimensions.Where(dimension => dimension.Id < 80),
                SyntheticFamily.Alignment(84, 1, (81, 0, -1), (77, 1, -1)), SyntheticFamily.Alignment(86, 0, (82, 0, -1), (77, 1, -1)),
            ],
            RadialDimensions = [new(91, new(77, 0, -1), Depth, 0.2, 12, 0, false, 9)],
            Referrers = [.. records.Referrers, new(91, "RadialDim", "ArcRef.GeomRef.m_elemId", 77)],
            Sweeps = [sweep with
            {
                Loops = [[new(-1, false), new(-2, false)]],
                SideFaces = Enumerable.Range(0, 6).ToDictionary(i => 10 + i, i => new FamilySideFace(-1 - i / 3, 61 + i % 3)),
                FaceFacets = facets,
            }],
        };
    }

    /// <summary>The radius of the arc of the path of <see cref="Bent"/> and <see cref="Elbow"/>.</summary>
    public const long Bend = 107;

    private static readonly int[] BentPath = [61, 65, 62, 63];

    /// <summary>The sweep of <see cref="Round(int?)"/> whose path turns from the left leg into the top one along a quarter arc of
    /// the radius <see cref="Bend"/> (0.5): the left leg stops where the arc starts, and the top one starts where it stops. The ends
    /// of the arc are held at their angles, or with <paramref name="tangents"/> by the tangent each has to a leg. With
    /// <paramref name="facets"/> the faces of each half of the circle along a leg are that many, and along the arc four times as many.</summary>
    public static FamilyRecords Bent(bool tangents = false, int? facets = null)
    {
        var records = Round();
        var sweep = records.Sweeps![0];
        var arc = new FamilyArc([-0.5, 0, 1.5], [1, 0, 0], [0, 0, 1], 0.5, Math.PI, Math.PI / 2);
        return records with
        {
            Lines = [.. records.Lines.Select(line => line.Id switch
                {
                    61 => line with { End = [-1, 0, 1.5] },
                    62 => line with { Start = [-0.5, 0, 2] },
                    _ => line,
                }),
                new(65, 60, false, [-1, 0, 1.5], [-0.5, 0, 2], arc)],
            Joints = [.. records.Joints.Where(joint => joint is not { LineId: 61, OtherLineId: 62 }), new(61, 1, 65, 0), new(65, 1, 62, 0)],
            ArcEndAngles = tangents ? [] : [new(60, 65, 0), new(60, 65, 1)],
            Constraints = [.. records.Constraints, .. tangents
                ? new[] { new FamilySketchConstraint(60, "VarSketchTangentJoinConstrObj"), new FamilySketchConstraint(60, "VarSketchTangentJoinConstrObj") }
                : [new FamilySketchConstraint(60, "VarSketchArcEndAngleConstrObj")]],
            RadialDimensions = [.. records.RadialDimensions!, new(92, new(65, 0, -1), Bend, 0.5, 12, 0, false, 0)],
            Referrers = [.. records.Referrers, new(92, "RadialDim", "ArcRef.GeomRef.m_elemId", 65),
                new(61, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", 65), new(65, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", 62)],
            Sweeps = [sweep with
            {
                Path = [.. BentPath.Select(id => new FamilyProfileCurve(id, false))],
                SideFaces = Enumerable.Range(0, 8).ToDictionary(i => 10 + i, i => new FamilySideFace(-1 - i / 4, BentPath[i % 4])),
                FaceFacets = facets is int count ? Enumerable.Range(0, 8).ToDictionary(i => 10 + i, i => i % 4 == 1 ? 4 * count : count) : null,
            }],
        };
    }

    /// <summary>The sweep of <see cref="Round(int?)"/> along one quarter arc of the radius <see cref="Bend"/> (0.5): it starts
    /// at the left plane on the level, where the plane of the profile stands, leaves it upwards, and arrives to the right at the
    /// height of the radius. Both ends of the arc are held at their angles.</summary>
    public static FamilyRecords Elbow()
    {
        var records = Round();
        var sweep = records.Sweeps![0];
        var arc = new FamilyArc([-0.5, 0, 0], [1, 0, 0], [0, 0, 1], 0.5, Math.PI, Math.PI / 2);
        return records with
        {
            Lines = [.. records.Lines.Where(line => line.Id is not (61 or 62 or 63)), new(65, 60, false, [-1, 0, 0], [-0.5, 0, 0.5], arc)],
            Joints = [.. records.Joints.Where(joint => joint.LineId is not (61 or 62 or 63))],
            ArcEndAngles = [new(60, 65, 0), new(60, 65, 1)],
            Constraints = [.. records.Constraints, new(60, "VarSketchArcEndAngleConstrObj")],
            Dimensions =
            [
                .. records.Dimensions.Where(dimension => dimension.Id is not (30 or 31 or 32 or 33 or 34)),
                SyntheticFamily.Alignment(30, 0, (2, 0, -1), (65, 0, 0)), SyntheticFamily.Alignment(33, 2, (7, 0, -1), (65, 0, 0)),
            ],
            RadialDimensions = [.. records.RadialDimensions!, new(92, new(65, 0, -1), Bend, 0.5, 12, 0, false, 0)],
            Referrers =
            [
                .. records.Referrers.Where(referrer => referrer.RecordId is not (61 or 62 or 63) && referrer.TargetId is not (61 or 62 or 63)),
                new(92, "RadialDim", "ArcRef.GeomRef.m_elemId", 65), new(80, "ProfileRefPlane", "ProfileRefPlane.m_curveElemId", 65),
                new(60, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", 65),
            ],
            Sweeps = [sweep with
            {
                Path = [new(65, false)], ProfileLine = 65,
                SideFaces = Enumerable.Range(0, 2).ToDictionary(i => 10 + i, i => new FamilySideFace(-1 - i, 65)),
                FaceFacets = null,
            }],
        };
    }

    /// <summary>The parameter that is the angle the arc of <see cref="Turned"/> turns through.</summary>
    public const long SweepAngle = 110;

    /// <summary>The sweep of <see cref="Elbow"/> whose arc turns through <paramref name="angle"/> instead of a quarter, as a
    /// dimension of its own labelled <see cref="SweepAngle"/> measures between the ends of the arc. The sketch holds only the end
    /// where the path leaves the left plane at its angle: the other end follows from the angle. With <paramref name="backwards"/>
    /// the arc is drawn from its far end to that one, and the path runs it from there.</summary>
    public static FamilyRecords Turned(double angle = Math.PI / 2, bool backwards = false)
    {
        var records = Elbow();
        var sweep = records.Sweeps![0];
        double far = Math.PI - angle;
        var arc = backwards ? new FamilyArc([-0.5, 0, 0], [1, 0, 0], [0, 0, 1], 0.5, far, Math.PI)
            : new FamilyArc([-0.5, 0, 0], [1, 0, 0], [0, 0, 1], 0.5, Math.PI, far);
        double[] near = [-1, 0, 0], away = [-0.5 + 0.5 * Math.Cos(far), 0, 0.5 * Math.Sin(far)];
        int held = backwards ? 1 : 0;
        return records with
        {
            Lines = [.. records.Lines.Select(line => line.Id == 65
                ? line with { Start = backwards ? away : near, End = backwards ? near : away, Arc = arc } : line)],
            ArcEndAngles = [new(60, 65, held)],
            Dimensions =
            [
                .. records.Dimensions.Where(dimension => dimension.Id is not (30 or 33)),
                SyntheticFamily.Alignment(30, 0, (2, 0, -1), (65, 0, held)), SyntheticFamily.Alignment(33, 2, (7, 0, -1), (65, 0, held)),
            ],
            AngularDimensions = [new(93, [new(65, 0, 0), new(65, 0, 1)], SweepAngle, angle, 12, 0, false)],
            Referrers =
            [
                .. records.Referrers, new(93, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 65),
                new(93, "AngularDim", "SketchMembership.GroupMembership.m_groupId", 60),
            ],
            Sweeps = [sweep with { Path = [new(65, backwards)] }],
        };
    }

    /// <summary>The sweep of <see cref="Elbow"/> whose arc has no end held: it is drawn the same distance either side of the level
    /// (an equality of the two ends with the level between them, its centre locked to the level and to a plane 0.5 from the profile),
    /// and a dimension of its own labelled <see cref="SweepAngle"/> measures between the ends. The profile stands at the middle of
    /// the arc, where the file keeps it, and the arc runs half of the angle either side of it.</summary>
    public static FamilyRecords Middle(double angle = Math.PI / 2)
    {
        var records = Elbow();
        double half = angle / 2, reach = 0.5 * Math.Sin(half);
        var arc = new FamilyArc([-0.5, 0, 0], [1, 0, 0], [0, 0, 1], 0.5, Math.PI - half, Math.PI + half);
        return records with
        {
            Lines = [.. records.Lines.Select(line => line.Id == 65
                ? line with { Start = [-0.5 - 0.5 * Math.Cos(half), 0, reach], End = [-0.5 - 0.5 * Math.Cos(half), 0, -reach], Arc = arc } : line)],
            ArcEndAngles = [],
            Planes = [.. records.Planes, new(9, "RefPlane", 12, [-0.5, 0, 0], [1, 0, 0])],
            Dimensions =
            [
                .. records.Dimensions.Where(dimension => dimension.Id is not (30 or 33)),
                SyntheticFamily.Linear(94, 2, 140, [(65, 0, 0), (7, 0, -1), (65, 0, 1)], [2, 2], [-1, -1], [reach, reach]),
                SyntheticFamily.Alignment(95, 2, (7, 0, -1), (65, 1, -1)), SyntheticFamily.Alignment(96, 0, (9, 0, -1), (65, 1, -1)),
            ],
            AngularDimensions = [new(93, [new(65, 0, 0), new(65, 0, 1)], SweepAngle, angle, 12, 0, false)],
            Referrers =
            [
                .. records.Referrers, new(93, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 65),
                new(93, "AngularDim", "SketchMembership.GroupMembership.m_groupId", 60),
                new(94, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 7),
            ],
        };
    }

    /// <summary><see cref="Middle"/> with a rectangle for its profile, which has no arc of its own.</summary>
    public static FamilyRecords MiddleRectangle(double angle = Math.PI / 2)
    {
        var round = Middle(angle);
        var rectangle = Pi();
        static bool Own(int id) => id is >= 71 and <= 74;
        return round with
        {
            Lines = [.. round.Lines.Where(line => line.Id < 70), .. rectangle.Lines.Where(line => Own(line.Id))],
            Joints = [.. round.Joints.Where(joint => joint.LineId < 70), .. rectangle.Joints.Where(joint => Own(joint.LineId))],
            Constraints = [.. round.Constraints.Where(constraint => constraint.SketchId != 70),
                .. rectangle.Constraints.Where(constraint => constraint.SketchId == 70)],
            Dimensions = [.. round.Dimensions.Where(dimension => dimension.Id is not (84 or 86)),
                .. rectangle.Dimensions.Where(dimension => dimension.Id is >= 84 and <= 87)],
            RadialDimensions = [.. round.RadialDimensions!.Where(radial => radial.Id != 91)],
            Referrers = [.. round.Referrers.Where(referrer => referrer.RecordId != 91)],
            Sweeps = [round.Sweeps![0] with
            {
                Loops = rectangle.Sweeps![0].Loops,
                SideFaces = Enumerable.Range(0, 4).ToDictionary(i => 10 + i, i => new FamilySideFace(71 + i, 65)),
            }],
        };
    }

    /// <summary>The sweep of <see cref="Turned"/> whose bend radius no dimension of its path arc holds: a quarter arc of a
    /// sketch of its own, between two radii of which one is as long as <see cref="Bend"/>, holds its circle, and an alignment
    /// of the two arcs gives it to the path.</summary>
    public static FamilyRecords Aligned()
    {
        var records = Turned();
        var arc = new FamilyArc([-0.5, 0, 0], [1, 0, 0], [0, 0, 1], 0.5, Math.PI, Math.PI / 2);
        return records with
        {
            Lines = [.. records.Lines, new(166, 160, false, [-1, 0, 0], [-0.5, 0, 0.5], arc),
                new(167, 160, true, [-0.5, 0, 0], [-0.5, 0, 0.5]), new(168, 160, true, [-0.5, 0, 0], [-1, 0, 0])],
            Joints = [.. records.Joints, new(166, 1, 167, 1), new(166, 0, 168, 1), new(167, 0, 168, 0)],
            ArcEndAngles = [.. records.ArcEndAngles!, new(160, 166, 0)],
            Constraints = [.. records.Constraints, new(160, "VarSketchArcEndAngleConstrObj"), new(160, "VarSketchPPConstrObj"),
                new(160, "VarSketchHorVerConstrObj")],
            Dimensions =
            [
                .. records.Dimensions,
                SyntheticFamily.Linear(194, 0, 12, [(168, 0, 0), (168, 0, 1)], [1], [Bend], [0.5]),
                SyntheticFamily.Alignment(196, 0, (2, 0, -1), (168, 0, 1)), SyntheticFamily.Alignment(197, 2, (7, 0, -1), (168, 0, 1)),
            ],
            RadialDimensions = [.. records.RadialDimensions!.Where(radial => radial.Id != 92)],
            AngularDimensions = [.. records.AngularDimensions!, new(193, [new(166, 0, 0), new(166, 0, 1)], SweepAngle, Math.PI / 2, 12, 0, false)],
            Referrers =
            [
                .. records.Referrers.Where(referrer => referrer.RecordId != 92),
                new(195, "ArcAlignment", "ArcRef.GeomRef.m_elemId", 65), new(195, "ArcAlignment", "ArcRef.GeomRef.m_elemId", 166),
                new(193, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 166),
                new(193, "AngularDim", "SketchMembership.GroupMembership.m_groupId", 160),
            ],
            // The sketch of the arc stands where that of the path does.
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [160] = new([0, 1, 0], records.Sweeps![0].PathHost) },
        } with { ArcAlignments = [new(195, new(65, 0, -1), new(166, 0, -1), 14)] };
    }

    public const long ArcRadius = 5000;

    /// <summary><see cref="Aligned"/> with a reference arc (176) of the sketch of the circle drawn as the arc 166: the plane
    /// across z is locked to its centre and to the end where it leaves it along x, its span is an angle (178) and its radius
    /// is labelled <see cref="ArcRadius"/>.</summary>
    public static FamilyRecords Followed()
    {
        var aligned = Aligned();
        return aligned with
        {
            Lines = [.. aligned.Lines, new(176, 160, true, [-1, 0, 0], [-0.5, 0, 0.5], aligned.Lines.Single(line => line.Id == 166).Arc)],
            Dimensions =
            [
                .. aligned.Dimensions, SyntheticFamily.Alignment(177, 2, (7, 0, -1), (176, 1, -1)),
                SyntheticFamily.Alignment(179, 2, (7, 0, -1), (176, 0, 0)),
            ],
            RadialDimensions = [.. aligned.RadialDimensions!, new(180, new(176, 0, -1), ArcRadius, 0.5, 12, 1, false, 0)],
            AngularDimensions = [.. aligned.AngularDimensions!, new(178, [new(176, 0, 0), new(176, 0, 1)], SweepAngle, Math.PI / 2, 12, 0, false)],
            Referrers = [.. aligned.Referrers, new(178, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 176)],
        };
    }

    /// <summary>The vector turned about the unit <paramref name="axis"/> by <paramref name="angle"/> (right-handed).</summary>
    public static double[] Rotated(double[] vector, double[] axis, double angle)
    {
        double cos = Math.Cos(angle), sin = Math.Sin(angle), dot = vector[0] * axis[0] + vector[1] * axis[1] + vector[2] * axis[2];
        double[] cross = [axis[1] * vector[2] - axis[2] * vector[1], axis[2] * vector[0] - axis[0] * vector[2],
            axis[0] * vector[1] - axis[1] * vector[0]];
        return [.. Enumerable.Range(0, 3).Select(i => vector[i] * cos + cross[i] * sin + axis[i] * dot * (1 - cos))];
    }

    /// <summary>The unit normal of the frame of an arc: its x axis crossed with its y axis.</summary>
    public static double[] Axis(FamilyArc arc) => [arc.XAxis[1] * arc.YAxis[2] - arc.XAxis[2] * arc.YAxis[1],
        arc.XAxis[2] * arc.YAxis[0] - arc.XAxis[0] * arc.YAxis[2], arc.XAxis[0] * arc.YAxis[1] - arc.XAxis[1] * arc.YAxis[0]];

    /// <summary>The sweep of <paramref name="records"/> (a path of one arc, the end of it the sketch holds where the profile stands)
    /// with the profile stood where the arc is at the angle <paramref name="to"/> of its own frame instead: what is drawn in the
    /// profile (its sketch, the planes it is drawn from, the directions the dimensions among them measure along) turned about the
    /// centre of the arc as far as the angle is from the held end.</summary>
    public static FamilyRecords Slid(FamilyRecords records, double to)
    {
        var sweep = Assert.Single(records.Sweeps!);
        var arc = records.Lines.Single(line => line.Id == sweep.ProfileLine).Arc!;
        double[] axis = Axis(arc);
        double by = to - (Assert.Single(records.ArcEndAngles!).End == 0 ? arc.StartAngle : arc.EndAngle);
        double[] Direction(double[] vector) => Rotated(vector, axis, by);
        double[] Point(double[] point) => [.. Rotated([.. point.Select((c, i) => c - arc.Center[i])], axis, by).Select((c, i) => c + arc.Center[i])];
        var drawn = records.Lines.Where(line => line.SketchId == sweep.ProfileSketchId).Select(line => line.Id)
            .Concat(sweep.ProfilePlanes.Select(plane => plane.ElementId)).ToHashSet();
        return records with
        {
            Lines = [.. records.Lines.Select(line => line.SketchId != sweep.ProfileSketchId ? line : line with
            {
                Start = Point(line.Start), End = Point(line.End),
                Arc = line.Arc is { } own ? own with { Center = Point(own.Center), XAxis = Direction(own.XAxis), YAxis = Direction(own.YAxis) } : null,
            })],
            Dimensions = [.. records.Dimensions.Select(dimension =>
                dimension.References.All(reference => drawn.Contains(reference.ElementId)) ? dimension with { Axis = Direction(dimension.Axis) } : dimension)],
            Sweeps = [sweep with
            {
                ProfileOrigin = Point(sweep.ProfileOrigin), ProfileNormal = Direction(sweep.ProfileNormal),
                ProfilePlanes = [.. sweep.ProfilePlanes.Select(plane => plane with { Origin = Point(plane.Origin), Normal = Direction(plane.Normal) })],
                Loaded = sweep.Loaded is { } loaded
                    ? loaded with { Origin = Point(loaded.Origin), PlaneX = Direction(loaded.PlaneX), PlaneY = Direction(loaded.PlaneY) } : null,
            }],
        };
    }

    /// <summary>The records with every coordinate and direction carried to the next axis <paramref name="shift"/> times (x to y, y to
    /// z, z to x), a turn of the whole family that puts the arc and the profile in another plane.</summary>
    public static FamilyRecords Permuted(FamilyRecords records, int shift)
    {
        double[] Carry(double[] vector) => [.. Enumerable.Range(0, 3).Select(i => vector[(i + shift) % 3])];
        FamilyPlaneRecord Plane(FamilyPlaneRecord plane) => plane.Origin.Length == 0 ? plane : plane with { Origin = Carry(plane.Origin), Normal = Carry(plane.Normal) };
        return records with
        {
            Planes = [.. records.Planes.Select(Plane)],
            Lines = [.. records.Lines.Select(line => line with
            {
                Start = Carry(line.Start), End = Carry(line.End),
                Arc = line.Arc is { } arc ? arc with { Center = Carry(arc.Center), XAxis = Carry(arc.XAxis), YAxis = Carry(arc.YAxis) } : null,
            })],
            Dimensions = [.. records.Dimensions.Select(dimension => dimension with { Axis = Carry(dimension.Axis) })],
            Sweeps = [.. records.Sweeps!.Select(sweep => sweep with
            {
                PathOrigin = Carry(sweep.PathOrigin), PathNormal = Carry(sweep.PathNormal), ProfileOrigin = Carry(sweep.ProfileOrigin),
                ProfileNormal = Carry(sweep.ProfileNormal), ProfilePlanes = [.. sweep.ProfilePlanes.Select(Plane)],
            })],
        };
    }

    /// <summary>The corner an arc of <see cref="Oriented"/> starts at.</summary>
    public static readonly double[] Start = [0.3, -0.2, 0.1];

    /// <summary>The model of a sweep whose path is one arc, put any way round: it leaves <see cref="Start"/> along
    /// <paramref name="tangent"/> in the plane square to the axis <paramref name="normal"/>, with the centre of the arc <see cref="Bend"/>
    /// (0.6 as saved) from there along the third axis the way <paramref name="centre"/> says, and turns through <see cref="SweepAngle"/>
    /// (1 as saved). The profile is a circle of 0.1, <paramref name="offset"/> to the side of the path that the normal crossed with
    /// the direction of the path points to, and with <paramref name="hollow"/> one of 0.05 within it, each half of a circle 24 facets.</summary>
    public static FamilyModel Oriented(int normal, FamilyStep tangent, int centre, double offset = 0, bool hollow = false)
    {
        int along = tangent.Axis, across = 3 - normal - along, u = (along + 1) % 3, v = (along + 2) % 3;
        // The side the profile is moved to: the axis of the centre of the arc, the way the normal crossed with the path points.
        double side = (normal == (across + 1) % 3 ? 1 : 0) * (along == (across + 2) % 3 ? tangent.Way : 0)
            - (normal == (across + 2) % 3 ? 1 : 0) * (along == (across + 1) % 3 ? tangent.Way : 0);
        Assert.NotEqual(0.0, side);
        double m = Start[across] + side * offset, b = Start[normal];
        bool sideFirst = u == across;
        var (centreU, centreV) = sideFirst ? (m, b) : (b, m);

        var variables = new List<FamilyVariable>();
        int Add(double value, bool anchored = true)
        {
            variables.Add(new(value, anchored));
            return variables.Count - 1;
        }
        var corner = new FamilyVertex(Add(Start[0]), Add(Start[1]), Add(Start[2]));
        int radius = Add(0.6, false), angle = Add(1, false), cu = Add(centreU), cv = Add(centreV);
        FamilyVertex Vertex(double atU, double atV)
        {
            double[] at = [.. Start];
            (at[u], at[v]) = (atU, atV);
            return new(Add(at[0]), Add(at[1]), Add(at[2]));
        }
        var loops = new List<List<FamilyVertex>>();
        var arcs = new List<List<FamilyArcSegment?>>();
        foreach (double r in hollow ? new[] { 0.1, 0.05 } : [0.1])
        {
            int own = Add(r);
            loops.Add([Vertex(centreU + r, centreV), Vertex(centreU - r, centreV)]);
            arcs.Add([new FamilyArcSegment(cu, cv, own, 1, 0, 2, 24), new FamilyArcSegment(cu, cv, own, 1, 2, 2, 24)]);
        }
        var sweep = new FamilySweep(Sweep, normal, [corner], [tangent], false, 0, loops, null, null, arcs)
        {
            Turn = new FamilyTurn(radius, angle, new FamilyStep(across, centre)),
        };
        return new FamilyModel(variables,
            [new([new FamilyTerm(radius, 1)], Bend, 1, 0.6, 900), new([new FamilyTerm(angle, 1)], SweepAngle, 1, 1, 901)], [])
        {
            Sweeps = [sweep],
        };
    }

    /// <summary>The parameter that puts the end of the path of <see cref="Folded"/> at x = -<see cref="Reach"/>.</summary>
    public const long Reach = 109;

    /// <summary>The model of <see cref="Elbow"/> whose sweep runs a path of three arcs of the radius <see cref="Bend"/> in a row: up
    /// the line x = -1, to the right, down, and left to the end at x = -<see cref="Reach"/> (0.7 as saved), which the last leg
    /// reaches back across the first from 1 on. The legs between the arcs have no length. The corners are the last 15 variables.</summary>
    public static FamilyModel Folded()
    {
        var model = Built(Elbow());
        var elbow = Assert.Single(model.Sweeps);
        int radius = Assert.Single(elbow.Bends, bend => bend >= 0), first = model.Variables.Count;
        double[] corners = [-1, 0, 0, -1, 0, 2, 0, 0, 2, 0, 0, 1, -0.7, 0, 1];
        return model with
        {
            Variables = [.. model.Variables, .. corners.Select((corner, i) => new FamilyVariable(corner, i != 12))],
            Equations = [.. model.Equations, new([new FamilyTerm(first + 12, 1)], Reach, -1, -0.7, 1)],
            Sweeps =
            [
                elbow with
                {
                    Path = [.. Enumerable.Range(0, 5).Select(corner => new FamilyVertex(first + 3 * corner, first + 3 * corner + 1, first + 3 * corner + 2))],
                    Steps = [new(2, 1), new(0, 1), new(2, -1), new(0, -1)],
                    Bends = [-1, radius, radius, radius, -1],
                    On = 0,
                },
            ],
        };
    }

    /// <summary>The sweep whose lower profile side is two lines on one line, with no join where they meet: the second held to a
    /// plane that stands the parameter <see cref="Offset"/> from the third plane, saved with none. With
    /// <paramref name="apart"/> above 0 their ends are drawn apart.</summary>
    public static FamilyRecords Split(double apart)
    {
        var records = Pi();
        var sweep = records.Sweeps![0];
        return records with
        {
            Planes = [.. records.Planes, new(9, "RefPlane", 12, [0, 0, 0], [0, 1, 0])],
            Lines = [.. records.Lines.Where(line => line.Id != 71),
                new(71, 70, true, [-1.1, 0, 0], [-0.95, 0, 0]), new(76, 70, true, [-0.95 + apart, 0, 0], [-0.8, 0, 0])],
            Joints = [.. records.Joints.Where(joint => joint.LineId is not (71 or 74)), new(76, 1, 72, 0), new(74, 1, 71, 0)],
            Dimensions =
            [
                .. records.Dimensions,
                SyntheticFamily.Linear(43, 1, 8, [(4, 0, -1), (9, 0, -1)], [0], [Offset], [0]),
                SyntheticFamily.Alignment(44, 1, (9, 0, -1), (76, 0, -1)),
                SyntheticFamily.Linear(45, 0, 12, [(82, 0, -1), (71, 0, 1)], [1], [-1], [0.05]),
                SyntheticFamily.Linear(46, 0, 28, [(71, 0, 1), (76, 0, 0)], [0], [-1], [apart]),
            ],
            Sweeps = [sweep with
            {
                Loops = [[new(71, false), new(76, false), new(72, false), new(73, false), new(74, false)]],
            }],
        };
    }

    /// <summary>The sweep with its profile wholly outside the path, and the foot of the right side on a plane that stands the
    /// parameter <see cref="Offset"/> above the level.</summary>
    public static FamilyRecords Outside()
    {
        var records = Pi();
        return records with
        {
            Planes = [.. records.Planes, new(9, "RefPlane", 12, [0, 0, 0.5], [0, 0, 1])],
            Lines = [.. records.Lines.Where(line => line.Id is 61 or 62), new(63, 60, true, [1, 0, 2], [1, 0, 0.5]),
                new(71, 70, true, [-1.4, 0, 0], [-1.1, 0, 0]), new(72, 70, true, [-1.1, 0, 0], [-1.1, 0.25, 0]),
                new(73, 70, true, [-1.1, 0.25, 0], [-1.4, 0.25, 0]), new(74, 70, true, [-1.4, 0.25, 0], [-1.4, 0, 0])],
            Dimensions =
            [
                .. records.Dimensions.Where(dimension => dimension.Id is not (34 or 86 or 87)),
                SyntheticFamily.Linear(40, 2, 8, [(7, 0, -1), (9, 0, -1)], [0], [Offset], [0.5]),
                SyntheticFamily.Alignment(34, 2, (9, 0, -1), (63, 0, 1)),
                SyntheticFamily.Linear(86, 0, 12, [(74, 0, -1), (82, 0, -1)], [1], [-1], [0.4]),
                SyntheticFamily.Linear(87, 0, 8, [(82, 0, -1), (72, 0, -1)], [0], [Depth], [0.1]),
            ],
        };
    }

    public static FamilyModel Built(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(refusal);
        return model!;
    }

    /// <summary>The sweep cut as a file cuts it: the arcs of its path by the chords of the edges of the arcs of its profile, and
    /// each arc of its profile in <paramref name="facets"/> facets.</summary>
    public static FamilySweep CutAs(FamilySweep sweep, int facets)
    {
        FamilyArcSegment? Cut(FamilyArcSegment? arc) => arc is { } own ? own with { Facets = facets } : null;
        return sweep with
        {
            RingsByRule = true,
            Arcs = [.. sweep.Arcs!.Select(loop => (IReadOnlyList<FamilyArcSegment?>)[.. loop.Select(Cut)])],
        };
    }

    public static void AssertRefused(FamilyRecords records, string code, string detail)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(model);
        Assert.Equal(code, refusal!.Code);
        Assert.Contains(detail, refusal.Detail);
    }

    /// <summary>The profile of a Pi (lines only) carried round the quarter arc of the bent path.</summary>
    public static FamilyRecords PiOnABend()
    {
        var (bent, pi) = (Bent(), Pi());
        int[] path = [61, 65, 62, 63];
        var square = bent with
        {
            Lines = [.. bent.Lines.Where(line => line.SketchId == 60), .. pi.Lines.Where(line => line.SketchId == 70)],
            Joints = [.. bent.Joints.Where(joint => joint.LineId is 61 or 65 or 62), .. pi.Joints.Where(joint => joint.LineId >= 71)],
            Dimensions = [.. bent.Dimensions.Where(dimension => dimension.Id < 80), .. pi.Dimensions.Where(dimension => dimension.Id >= 80)],
            Constraints = [.. bent.Constraints, new(70, "VarSketchHorVerConstrObj")],
            RadialDimensions = [.. bent.RadialDimensions!.Where(radial => radial.Id == 92)],
            Referrers = [.. bent.Referrers.Where(referrer => referrer.RecordId != 91)],
            Sweeps = [bent.Sweeps![0] with
            {
                Loops = pi.Sweeps![0].Loops,
                SideFaces = Enumerable.Range(0, 16).ToDictionary(i => 10 + i, i => new FamilySideFace(71 + i / 4, path[i % 4])),
                FaceFacets = null,
            }],
        };

        return square;
    }

    /// <summary>The profile of a Pi (lines only) carried round a closed path of four legs and four quarter arcs of the radius
    /// <see cref="Bend"/> (0.5), that starts at a leg: the frame of <see cref="Frame"/> with its corners rounded, the profile on the
    /// left leg lifted to where the leg starts.</summary>
    public static FamilyRecords RoundedFrame()
    {
        var frame = Frame();
        FamilyArc Arc(double x, double z, double start, double end) => new([x, 0, z], [1, 0, 0], [0, 0, 1], 0.5, start, end);
        FamilySketchLine[] path =
        [
            new(61, 60, true, [-1, 0, 0.5], [-1, 0, 1.5]),
            new(65, 60, false, [-1, 0, 1.5], [-0.5, 0, 2], Arc(-0.5, 1.5, Math.PI, Math.PI / 2)),
            new(62, 60, true, [-0.5, 0, 2], [0.5, 0, 2]),
            new(66, 60, false, [0.5, 0, 2], [1, 0, 1.5], Arc(0.5, 1.5, Math.PI / 2, 0)),
            new(63, 60, true, [1, 0, 1.5], [1, 0, 0.5]),
            new(67, 60, false, [1, 0, 0.5], [0.5, 0, 0], Arc(0.5, 0.5, 2 * Math.PI, 1.5 * Math.PI)),
            new(64, 60, true, [0.5, 0, 0], [-0.5, 0, 0]),
            new(68, 60, false, [-0.5, 0, 0], [-1, 0, 0.5], Arc(-0.5, 0.5, 1.5 * Math.PI, Math.PI)),
        ];
        int[] ids = [.. path.Select(line => line.Id)], arcs = [65, 66, 67, 68];
        var sweep = frame.Sweeps![0];
        double[] Lift(double[] point) => [point[0], point[1], point[2] + 0.5];
        return frame with
        {
            Lines = [.. frame.Lines.Where(line => line.SketchId == 70).Select(line => line with { Start = Lift(line.Start), End = Lift(line.End) }),
                .. frame.Lines.Where(line => line.SketchId is not (60 or 70)), .. path],
            Joints = [.. frame.Joints.Where(joint => joint.LineId >= 71),
                .. ids.Select((id, i) => new FamilySketchJoint(id, 1, ids[(i + 1) % ids.Length], 0))],
            ArcEndAngles = [.. arcs.SelectMany(arc => new[] { new FamilyArcEndAngle(60, arc, 0), new FamilyArcEndAngle(60, arc, 1) })],
            Constraints = [.. frame.Constraints, .. arcs.Select(_ => new FamilySketchConstraint(60, "VarSketchArcEndAngleConstrObj"))],
            RadialDimensions = [.. arcs.Select((arc, i) => new FamilyRadialDimension(92 + i, new(arc, 0, -1), Bend, 0.5, 12, 0, false, 0))],
            Referrers =
            [
                .. frame.Referrers,
                .. arcs.Select((arc, i) => new FamilyReferrer(92 + i, "RadialDim", "ArcRef.GeomRef.m_elemId", arc)),
                .. ids.Select((id, i) => new FamilyReferrer(id, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", ids[(i + 1) % ids.Length])),
            ],
            Sweeps = [sweep with
            {
                Path = [.. ids.Select(id => new FamilyProfileCurve(id, false))], ProfileOrigin = Lift(sweep.ProfileOrigin),
                ProfilePlanes = [.. sweep.ProfilePlanes.Select(plane => plane with { Origin = Lift(plane.Origin) })],
                SideFaces = new Dictionary<int, FamilySideFace>(),
            }],
        };
    }

    /// <summary>The faces of the one sweep for the values of a type.</summary>
    public static List<GeoFace> Faces(FamilyRecords records, params (long Id, double Value)[] values) => Faces(records, 0, values);

    public static List<GeoFace> Faces(FamilyRecords records, int facetsPerTurn, params (long Id, double Value)[] values)
    {
        var model = Built(records);
        var solution = FamilySolver.Solve(model, values.ToDictionary(value => value.Id, value => value.Value));
        Assert.Null(solution.Refusal);
        Assert.Null(FamilyContourChecks.Check(model, solution.Positions!, values.ToDictionary(value => value.Id, value => value.Value)));
        return FamilySweepBuilder.Faces(Assert.Single(model.Sweeps), solution.Positions!, facetsPerTurn);
    }

    public static RvtFamilyTypeMeshes Compute(FamilyRecords records, params (long Id, double Value)[] values)
    {
        var model = Built(records);
        return ElementMeshes.ComputeShape(FamilyTypeProgramTests.Prepared(model), records,
            values.ToDictionary(value => value.Id, value => value.Value), _ => 0, 0);
    }

    /// <summary>The volume faces that all look out of a solid close in.</summary>
    public static double Volume(IReadOnlyList<GeoFace> faces) => faces.Sum(face =>
    {
        var point = face.OuterVertices![0];
        return (face.InnerVertices ?? []).Prepend(face.OuterVertices).Sum(ring =>
        {
            double x = 0, y = 0, z = 0;
            for (int i = 0; i < ring.Count; i++)
            {
                var (a, b) = (ring[i], ring[(i + 1) % ring.Count]);
                x += (a[1] - b[1]) * (a[2] + b[2]);
                y += (a[2] - b[2]) * (a[0] + b[0]);
                z += (a[0] - b[0]) * (a[1] + b[1]);
            }
            return (x * point[0] + y * point[1] + z * point[2]) / 6;
        });
    });

    /// <summary>The length of the path of the point of the profile <paramref name="inside"/> inside the path of three sides.</summary>
    public static double PathLength(double width, double height, double inside) => 2 * height + width - 4 * inside;

    public static void AssertCorners(GeoFace face, int u, int v, params (double U, double V)[] expected)
    {
        var corners = face.OuterVertices!;
        Assert.Equal(expected.Length, corners.Count);
        foreach (var (eu, ev) in expected)
            Assert.Contains(corners, corner => Math.Abs(corner[u] - eu) < 1e-9 && Math.Abs(corner[v] - ev) < 1e-9);
    }
}
