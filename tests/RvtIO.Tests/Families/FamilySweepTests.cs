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

    // A channel turned through a right angle: a sweep along a 3D path of two lines picked from a sketch, and a second sweep that
    // no type shows, whose profile is aligned to planes. The types differ in a text only.
    private static RvtDocument ChannelBend() =>
        RvtDocument.Open(TestFiles.FindRelative("families/sweep-3d-path.rfa"), new RvtReaderOptions { R22Layout = true });

    // The path is the lines it was picked from: a length of the family that moves one of them moves the path.
    [SkippableFact]
    public void AParameterThatMovesALineOfTheFileMovesThePathOfItsSweep()
    {
        var family = ChannelBend().RawData.Family!;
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

    [SkippableFact]
    public void ASweepAlongA3DPathOfAFileIsReadAndComputedInEveryType()
    {
        var document = ChannelBend();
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

    [Fact]
    public void ASlantedProfileLineAnUnknownRecordAndAnotherAssociationRefuse()
    {
        AssertRefused(Pi().WithLine(73, line => line with { Start = [-0.8, 0.3, 0] }), "unsupported-construct", "73");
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

    public static void AssertRefused(FamilyRecords records, string code, string detail)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(model);
        Assert.Equal(code, refusal!.Code);
        Assert.Contains(detail, refusal.Detail);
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
