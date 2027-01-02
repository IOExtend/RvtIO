using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Internal;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>What the options of <see cref="CutterWorld"/> change: the instances of a loaded family whose voids cut the plate, and
/// the cut the file stores for it.</summary>
internal sealed record CutterOptions
{
    /// <summary>Where the instances stand along x: one instance, or the three members of an array.</summary>
    public double[] Xs { get; init; } = [1.5];

    /// <summary>The width the saved type gives the voids.</summary>
    public double Size { get; init; } = 3;

    public bool LastHeld { get; init; }

    /// <summary>Where the slots of the cut the file stores are; where the instances are when null.</summary>
    public double[]? Stored { get; init; }

    /// <summary>The faces the file stores for the plate: the plate cut by the slots of <see cref="Stored"/>, when null.</summary>
    public Func<List<GeoFace>, List<GeoFace>>? Faces { get; init; }

    /// <summary>The records give the faces of the plate a material, and the file stores all of them in it.</summary>
    public bool Painted { get; init; }

    /// <summary>A parameter of the host shows and hides the first instance.</summary>
    public bool Hideable { get; init; }

    /// <summary>The member of the array that stands mirrored across x: a void as wide on both sides of its origin is the same
    /// void, but the member no longer stands as the others do.</summary>
    public int? MirroredMember { get; init; }

    /// <summary>Where the instances stand along y and z: the void is 1 deep and 2 high from there, so the default leaves the plate
    /// by its back and its top, and 0 and 0 covers its depth and height.</summary>
    public double Y { get; init; } = 0.25;

    public double Z { get; init; } = 0.5;

    /// <summary>A parameter of the host gives how high above its level the first instance stands.</summary>
    public bool Raised { get; init; }

    public double? LevelHeight { get; init; }

    /// <summary>The faces the file stores for the void of the loaded family; the box the void is when null.</summary>
    public Func<List<GeoFace>, List<GeoFace>>? VoidFaces { get; init; }

    /// <summary>The void is a round one, through the plate, and the stored cut is a round hole of the width <see cref="Size"/>.</summary>
    public bool Round { get; init; }

    /// <summary>The profile of the round void has a second circle of the radius 0.3, 2 further along x.</summary>
    public bool TwoCircles { get; init; }
}

/// <summary>A plate (3 wide, 1 deep and 2 high, centred on the origin) cut by the voids of instances of a loaded family: it holds
/// the form that stands for the face it is placed on, and a void, a box as wide as the number the host gives it, 1 deep and 2 high,
/// that the instance stands at x, 0.25 and 0.5 with. The void leaves the plate by its back and its top, so the cut is a slot.</summary>
internal static class CutterWorld
{
    public const int Plate = SyntheticFamily.Extrusion, StandIn = 200, Void = 201, SymbolId = 81, ArrayId = 80, Concrete = 30;
    public const long Width = 100, Height = 101, Size = 110, Count = 102, SizeOfInstance = 555, Shows = 111, Raise = 112;
    private const long Family = 999, Visibility = (long)BuiltInParameter.IS_VISIBLE_PARAM;
    public static readonly int[] Members = [60, 63, 64], Groups = [70, 71, 72];
    private static readonly double[][] Identity = [[1, 0, 0], [0, 1, 0], [0, 0, 1]], Mirror = [[-1, 0, 0], [0, 1, 0], [0, 0, 1]];

    private static Parameter Number(long id, double value) => new() { Id = (int)id, StorageType = StorageType.Double, Value = value };

    private static Parameter Whole(long id, int value) => new() { Id = (int)id, StorageType = StorageType.Integer, Value = value };

    /// <summary>A type of the host: the size of the voids, the count of the array, and whether the instances are shown.</summary>
    public static RvtFamilyType Type(double size, double count = 3, int shows = 1, double raise = 0.5) =>
        new($"{size} {count} {shows} {raise}",
            [Number(Width, 3), Number(Height, 2), Number(Size, size), Number(Count, count), Whole(Shows, shows), Number(Raise, raise)]);

    // A face that looks the way its outline runs counter-clockwise about.
    private static GeoFace Face(params double[][] ring)
    {
        double x = 0, y = 0, z = 0;
        for (int i = 0; i < ring.Length; i++)
        {
            double[] a = ring[i], b = ring[(i + 1) % ring.Length];
            x += (a[1] - b[1]) * (a[2] + b[2]);
            y += (a[2] - b[2]) * (a[0] + b[0]);
            z += (a[0] - b[0]) * (a[1] + b[1]);
        }
        double length = Math.Sqrt(x * x + y * y + z * z);
        return new((double[])ring[0].Clone(), [x / length, y / length, z / length]) { OuterVertices = [.. ring] };
    }

    /// <summary>The faces of a box, each looking out of it.</summary>
    public static List<GeoFace> Box(double x0, double y0, double z0, double x1, double y1, double z1)
    {
        double[] P(double x, double y, double z) => [x, y, z];
        return
        [
            Face(P(x0, y0, z1), P(x1, y0, z1), P(x1, y1, z1), P(x0, y1, z1)), Face(P(x0, y1, z0), P(x1, y1, z0), P(x1, y0, z0), P(x0, y0, z0)),
            Face(P(x0, y0, z0), P(x1, y0, z0), P(x1, y0, z1), P(x0, y0, z1)), Face(P(x1, y1, z0), P(x0, y1, z0), P(x0, y1, z1), P(x1, y1, z1)),
            Face(P(x1, y0, z0), P(x1, y1, z0), P(x1, y1, z1), P(x1, y0, z1)), Face(P(x0, y1, z0), P(x0, y0, z0), P(x0, y0, z1), P(x0, y1, z1)),
        ];
    }

    /// <summary>The plate cut by a slot of the width <paramref name="size"/> at each of <paramref name="xs"/>.</summary>
    public static List<GeoFace> Cut(double size, IEnumerable<double> xs, double y = 0.25, double z = 0.5)
    {
        var slots = xs.Select(x => (IReadOnlyList<GeoFace>)Box(x - size / 2, y - 0.5, z, x + size / 2, y + 0.5, z + 2)).ToList();
        IReadOnlyList<IReadOnlyList<GeoFace>> plate = [Box(-1.5, -0.5, 0, 1.5, 0.5, 2)];
        return FamilyCombine.Join(plate, slots, _ => 0) ?? throw new InvalidOperationException("the plate cannot be cut");
    }

    /// <summary>The plate cut by a round hole of the width <paramref name="size"/> at each of <paramref name="xs"/>, its walls
    /// stored curved.</summary>
    private static List<GeoFace> RoundCut(double size, IEnumerable<double> xs, double y = 0.25, double z = 0.5)
    {
        var holes = xs.Select(x => (IReadOnlyList<GeoFace>)Cylinder(x, y, size / 2, z, z + 2)).ToList();
        IReadOnlyList<IReadOnlyList<GeoFace>> plate = [Box(-1.5, -0.5, 0, 1.5, 0.5, 2)];
        var cut = FamilyCombine.Join(plate, holes, _ => 0) ?? throw new InvalidOperationException("the plate cannot be cut");
        foreach (var face in cut)
        {
            var corners = face.OuterVertices!;
            bool OnPlate = corners.TrueForAll(point => Math.Abs(Math.Abs(point[0]) - 1.5) <= 1e-9)
                || corners.TrueForAll(point => Math.Abs(Math.Abs(point[1]) - 0.5) <= 1e-9)
                || corners.TrueForAll(point => Math.Abs(point[2]) <= 1e-9)
                || corners.TrueForAll(point => Math.Abs(point[2] - 2) <= 1e-9);
            if (!OnPlate) face.CurvedSurface = true;
        }
        return cut;
    }

    /// <summary>The faces of a cylinder along Z, of the radius and from the level to the other, as 18 facets.</summary>
    private static List<GeoFace> Cylinder(double x, double y, double radius, double start, double end)
    {
        double[] positions = [x + radius, y, x - radius, x, y, radius, start, end];
        var extrusion = new FamilyExtrusion(1, [[new(0, 1, -1), new(2, 1, -1)]], 2, 6, 7,
            new Dictionary<FamilyFaceKey, int>(), null, null,
            [[new FamilyArcSegment(3, 4, 5, 1, 0, 2, 9), new FamilyArcSegment(3, 4, 5, 1, 2, 2, 9)]]);
        return FamilyExtrusionBuilder.Faces(extrusion, positions, _ => 0);
    }

    /// <summary>The loaded family: the form that stands for the face, and a void, both aligned to the planes of the family, so
    /// that the width its parameter gives them is the width of both. With <paramref name="round"/>, the void is a round one
    /// about the centre planes; with <paramref name="twoCircles"/> too, its profile has a second circle.</summary>
    internal static FamilyRecords Loaded(bool round = false, bool twoCircles = false)
    {
        var with = FamilyUnseenFormTests.With();
        if (round) with = RoundVoid(with);
        if (twoCircles) with = SecondCircle(with);
        int Map(int id) => id == SyntheticFamily.Extrusion ? StandIn : id == 80 ? Void : id;
        return with with
        {
            Extrusions = [.. with.Extrusions.Select(form => form with { Id = Map(form.Id) })],
            Dimensions = [.. with.Dimensions.Select(dimension => dimension with
            {
                References = [.. dimension.References.Select(reference => reference with { ElementId = Map(reference.ElementId) })],
            })],
            Referrers = [.. with.Referrers.Select(referrer => referrer with { RecordId = Map(referrer.RecordId), TargetId = Map(referrer.TargetId) })],
            Associations = [.. with.Associations.Select(association => association with { ElementId = Map(association.ElementId) })],
            UndrawnForms = new HashSet<int> { StandIn, Void },
            // The centre planes are pinned, as a template pins them: they hold the forms that nothing else holds.
            Planes = [.. with.Planes.Select(plane => plane.ElementId is 1 or 4 ? plane with { Pinned = true } : plane)],
        };
    }

    // The void 80 of the records as a round one of the diameter Width, stored in 18 facets, its centre on the centre planes.
    private static FamilyRecords RoundVoid(FamilyRecords with)
    {
        const int sketch = 90;
        const double radius = 1.5; // Width 3 over two
        FamilySketchLine[] arcs =
        [
            SyntheticArcs.Arc(91, sketch, [0, 0, 0], radius, 0, Math.PI),
            SyntheticArcs.Arc(92, sketch, [0, 0, 0], radius, Math.PI, 2 * Math.PI),
        ];
        var box = with.Extrusions.Single(extrusion => extrusion.Id == 80);
        var round = box with
        {
            Loops = [[0, 1]],
            ProfileCurves = new Dictionary<int, FamilyProfileCurve> { [0] = new(91, false), [1] = new(92, false) },
            FaceHistory = new Dictionary<int, int[]> { [1] = [1], [0] = [2], [2] = [3, 0], [3] = [3, 1] },
            FaceFacets = new Dictionary<int, int> { [2] = 9, [3] = 9 },
        };
        var alignments = new[]
        {
            SyntheticFamily.Alignment(71, 0, (1, 0, -1), (91, 1, -1)),
            SyntheticFamily.Alignment(72, 1, (4, 0, -1), (91, 1, -1)),
        };
        var radial = new FamilyRadialDimension(95, new(91, 0, -1), Width, 2 * radius, 12, 0, false, 9);
        return with with
        {
            Lines = [.. with.Lines.Where(line => line.SketchId != sketch), .. arcs],
            Joints = [.. with.Joints.Where(joint => joint.LineId < 91 || joint.LineId > 94)
                .Where(joint => joint.OtherLineId < 91 || joint.OtherLineId > 94), new(91, 1, 92, 0), new(92, 1, 91, 0)],
            Constraints =
            [
                .. with.Constraints.Where(constraint => constraint.SketchId != sketch),
                new(sketch, "VarSketchPPConstrObj"), new(sketch, "VarSketchArcEndAngleConstrObj"),
            ],
            Dimensions = [.. with.Dimensions.Where(dimension => dimension.Id is not (71 or 72 or 73 or 74)), .. alignments],
            RadialDimensions = [.. with.RadialDimensions ?? [], radial],
            ArcEndAngles =
            [
                .. with.ArcEndAngles ?? [], new(sketch, 91, 0), new(sketch, 91, 1), new(sketch, 92, 0), new(sketch, 92, 1),
            ],
            Extrusions = [.. with.Extrusions.Select(extrusion => extrusion.Id == 80 ? round : extrusion)],
            Referrers =
            [
                .. with.Referrers.Where(referrer => referrer.RecordId is not (71 or 72 or 73 or 74 or 91 or 92 or 93 or 94)),
                .. arcs.Select(arc => new FamilyReferrer(arc.Id, "CurveElem", "SketchMembership.GroupMembership.m_groupId", sketch)),
                .. alignments.Select(alignment => new FamilyReferrer(alignment.Id, "Alignment",
                    "SketchMembership.GroupMembership.m_groupId", sketch)),
                new(95, "RadialDim", "ArcRef.GeomRef.m_elemId", 91),
                new(91, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", 92),
                new(92, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", 91),
            ],
        };
    }

    // A second circle in the sketch of the round void, a second loop of its profile, locked at the radius 0.3: its centre is
    // on the front/back centre plane and on a pinned plane 2 to the right of the other one.
    private static FamilyRecords SecondCircle(FamilyRecords round)
    {
        const int sketch = 90;
        FamilySketchLine[] arcs =
        [
            SyntheticArcs.Arc(93, sketch, [2, 0, 0], 0.3, 0, Math.PI),
            SyntheticArcs.Arc(94, sketch, [2, 0, 0], 0.3, Math.PI, 2 * Math.PI),
        ];
        var alignments = new[]
        {
            SyntheticFamily.Alignment(96, 0, (9, 0, -1), (93, 1, -1)),
            SyntheticFamily.Alignment(97, 1, (4, 0, -1), (93, 1, -1)),
        };
        return round with
        {
            Planes = [.. round.Planes, new(9, "RefPlane", 12, [2, 0, 0], [1, 0, 0], Pinned: true)],
            Lines = [.. round.Lines, .. arcs],
            Joints = [.. round.Joints, new(93, 1, 94, 0), new(94, 1, 93, 0)],
            Dimensions = [.. round.Dimensions, .. alignments],
            RadialDimensions =
            [
                .. round.RadialDimensions!,
                new FamilyRadialDimension(98, new(93, 0, -1), -1, 0.6, 12, FamilyRules.LockedSegmentFlag, false, 9),
            ],
            ArcEndAngles =
            [
                .. round.ArcEndAngles!, new(sketch, 93, 0), new(sketch, 93, 1), new(sketch, 94, 0), new(sketch, 94, 1),
            ],
            Extrusions = [.. round.Extrusions.Select(extrusion => extrusion.Id != 80 ? extrusion : extrusion with
            {
                Loops = [[0, 1], [2, 3]],
                ProfileCurves = new Dictionary<int, FamilyProfileCurve>(extrusion.ProfileCurves) { [2] = new(93, false), [3] = new(94, false) },
                FaceHistory = new Dictionary<int, int[]>(extrusion.FaceHistory) { [4] = [3, 2], [5] = [3, 3] },
                FaceFacets = new Dictionary<int, int>(extrusion.FaceFacets!) { [4] = 9, [5] = 9 },
            })],
            Referrers =
            [
                .. round.Referrers,
                .. arcs.Select(arc => new FamilyReferrer(arc.Id, "CurveElem", "SketchMembership.GroupMembership.m_groupId", sketch)),
                .. alignments.Select(alignment => new FamilyReferrer(alignment.Id, "Alignment",
                    "SketchMembership.GroupMembership.m_groupId", sketch)),
                new(98, "RadialDim", "ArcRef.GeomRef.m_elemId", 93),
                new(93, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", 94),
                new(94, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", 93),
            ],
        };
    }

    /// <summary>The records of the host: the plate, cut by the instances.</summary>
    internal static FamilyRecords Host(CutterOptions options)
    {
        var leaf = SyntheticFamily.Leaf();
        bool array = options.Xs.Length > 1;
        int[] ids = array ? Members : [Members[0]];
        var records = leaf with
        {
            Planes = options.LevelHeight is double elevation
                ? [.. leaf.Planes.Select(plane => plane.ClassName == "Level" ? plane with { ClassName = "RefPlane", Pinned = true } : plane),
                    new(95, "Level", 0, [0, 0, elevation], [0, 0, 1])]
                : leaf.Planes,
            Instances = [.. ids.Select((id, index) => new FamilyInstanceRecord(id, SymbolId, SymbolId, [options.Xs[index], options.Y, options.Z],
                options.MirroredMember == index ? Mirror : Identity, -1, Shown: true))],
            Symbols = [new FamilySymbolRecord(SymbolId, Family, [], new Dictionary<int, FamilyLocalPlane>())],
            Associations =
            [
                .. leaf.Associations, .. ids.Select(id => new FamilyAssociation(id, SizeOfInstance, Size)),
                .. options.Hideable ? [new FamilyAssociation(ids[0], Visibility, Shows)] : Array.Empty<FamilyAssociation>(),
                .. options.Raised
                    ? [new FamilyAssociation(ids[0], (long)BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM, Raise)]
                    : Array.Empty<FamilyAssociation>(),
            ],
            CutForms = new Dictionary<int, IReadOnlyList<int>> { [Plate] = ids },
        };
        if (options.Painted)
            records = records with
            {
                Extrusions = [records.Extrusions![0] with { FaceMaterials = Enumerable.Range(0, 6).ToDictionary(tag => tag, _ => (int)Concrete) }],
            };
        if (!array) return records;
        var xs = options.Xs;
        FamilyDimensionRecord Spacing(int id, int axis) => SyntheticFamily.Linear(id, axis, FamilyRules.ArraySpacingFlags,
            [.. Groups.Select(group => (group, axis, -1))], [2, 2], [-1, -1], [axis == 0 ? xs[1] - xs[0] : 0, axis == 0 ? xs[2] - xs[1] : 0])
            with { SpacesArray = true };
        return records with
        {
            Dimensions = [.. records.Dimensions, Spacing(81, 0), Spacing(82, 1), Spacing(83, 2)],
            Referrers =
            [
                .. records.Referrers,
                .. Groups.Zip(Members, (group, member) => new FamilyReferrer(group, "ElementGroup", FamilyEmptyContent.GroupMemberField, member)),
                .. Groups.Zip(Members, (group, member) =>
                    new FamilyReferrer(member, "FamilyInstance", "ElementGroupMembership.GroupMembership.m_groupId", group)),
                new FamilyReferrer(90, "ElementGroupType", "ElementGroupType.m_definingGroupInstId", Groups[0]),
                new FamilyReferrer(ArrayId, "Pattern", "Pattern.m_origIds", Groups[0]),
            ],
            Arrays = [new FamilyArrayRecord(ArrayId, Count, Groups, [81, 82, 83], options.LastHeld)],
        };
    }

    /// <summary>The document of the host with the loaded family placed in it, and the types it has.</summary>
    internal static RvtDocument Document(CutterOptions options, params RvtFamilyType[] types)
    {
        var loaded = Loaded(options.Round, options.TwoCircles);
        var (nestedModel, refusal) = FamilyModelBuilder.Build(loaded);
        Assert.Null(refusal);
        var host = Host(options);
        var ids = host.Instances!.Select(instance => instance.Id).ToArray();
        var voidForm = nestedModel!.UnseenExtrusions.Single(form => form.ElementId == Void);

        var info = new RevitFileInfo { FamilyOwnerId = 1, IsStandaloneFamily = true };
        info.Elements.Add(new Element { Id = Concrete, Name = "Concrete", CategoryId = (int)BuiltInCategory.OST_Materials });
        var stored = options.Stored ?? options.Xs;
        var whole = options.Round ? RoundCut(options.Size, stored, options.Y, options.Z)
            : Cut(options.Size, stored, options.Y, options.Z);
        var plate = options.Faces?.Invoke(whole) ?? whole;
        var voidFaces = FamilyExtrusionBuilder.Faces(voidForm, [.. nestedModel.Variables.Select(variable => variable.Stored)], _ => 0);
        foreach (var (id, faces) in new[]
                 {
                     (Plate, plate),
                     (Void, options.VoidFaces?.Invoke(voidFaces) ?? voidFaces),
                 })
        {
            var geometry = new GeometryData();
            geometry.Faces.AddRange(faces);
            info.Elements.Add(new Element { Id = id, UniqueId = "x" + id, Geometry = geometry });
        }
        var rows = new Dictionary<long, FamilyFormulas.Row>
        {
            [Width] = new(Width, StorageType.Double, null, false, new(3)),
            [Height] = new(Height, StorageType.Double, null, false, new(2)),
        };
        var nested = new NestedFamilyData(
            new LoadedFamily(Family, 1, 5, new Dictionary<long, long> { [SizeOfInstance] = Width }),
            new FamilyData
            {
                Elements =
                [
                    new(StandIn, "ExtrusionElem", true, true, false, true, false, DrawsNothing: true, CutBy: [Void]),
                    new(Void, "ExtrusionElem", true, true, true, true, false),
                ],
                ElementRecordsRead = true, HostStandIn = StandIn,
                Types = new(0, [new("loaded", [Number(Width, 3), Number(Height, 2)])]),
                Records = loaded,
            },
            new FamilyFormulas(null!, new WideBlockWalker.Walk(), rows, []));
        var table = new RvtFamilyTypes(0, types);
        info.Family = new FamilyData
        {
            Elements =
            [
                new(Plate, "ExtrusionElem", true, true, false, true, false, CutBy: ids),
                .. ids.Select(id => new FamilyElementFacts(id, "FamilyInstance", true, true, false, true, false, OnlyCuts: true)),
            ],
            Types = table, Records = FamilyNested.WithoutIdleTexts(host, [nested], table, null), Nested = [nested],
        };
        return RvtDocument.FromInfo(info);
    }

    /// <summary>What a type draws of the plate.</summary>
    internal static IReadOnlyList<TriangleMesh> Drawn(RvtFamilyTypeMeshes computed)
    {
        Assert.True(computed.Refusal == null, computed.Refusal?.Detail);
        return Assert.Single(computed.Elements!, element => element.ElementId == Plate).Meshes;
    }

    /// <summary>The distinct places along x the corners of what a type draws of the plate are at.</summary>
    internal static List<double> CornersAlongX(IReadOnlyList<TriangleMesh> meshes) =>
        [.. meshes.SelectMany(mesh => mesh.Positions.Where((_, index) => index % 3 == 0)).Select(x => Math.Round(x, 9)).Distinct().Order()];
}

// A form that the file stores cut by instances of a loaded family is computed whole and cut by the voids those instances have in
// each type, and the cut they make at the saved type must be the one the file stores.
public class FamilyCutFormMeshTests
{
    private const int Plate = CutterWorld.Plate;

    private static RvtFamilyTypeMeshes Compute(RvtDocument document, int type = 0) => ElementMeshes.ComputeFamilyType(document, type);

    private static double Volume(RvtDocument document, int type = 0) => ClosedSolid.Volume(CutterWorld.Drawn(Compute(document, type)));

    // The void is 1.5 wide and 0.75 deep in the plate, from the height the type gives the instance up to the top at 2.
    [Theory]
    [InlineData(0.5)]
    [InlineData(1)]
    public void AnInstanceRaisedByAParameterStandsWhereEachTypePutsIt(double raise)
    {
        var document = CutterWorld.Document(new CutterOptions { Raised = true }, CutterWorld.Type(3), CutterWorld.Type(3, raise: raise));

        Assert.Equal(6 - 1.5 * 0.75 * (2 - raise), Volume(document, 1), 1e-9);
    }

    [Fact]
    public void ASavedHeightThatDoesNotGiveTheStoredPlaceOfAnInstanceIsRefused()
    {
        var refusal = Compute(CutterWorld.Document(new CutterOptions { Raised = true }, CutterWorld.Type(3, raise: 0.7))).Refusal;

        Assert.Equal(("saved-state-mismatch", $"relation of {CutterWorld.Members[0]}"), (refusal?.Code, refusal?.Detail));
    }

    [Fact]
    public void ThePlateIsCutByTheVoidOfItsInstanceAsTheFileStoresIt()
    {
        var document = CutterWorld.Document(new CutterOptions(), CutterWorld.Type(3));

        // 3 x 1 x 2 less the slot, 1.5 wide, 0.75 deep and 1.5 high, at its corner.
        Assert.Equal(6 - 1.5 * 0.75 * 1.5, Volume(document), 9);
        Assert.Equal([-1.5, 0, 1.5], CutterWorld.CornersAlongX(CutterWorld.Drawn(Compute(document))));
    }

    // The void stands for its stand-in nowhere: only the plate is drawn, and the instance draws nothing.
    [Fact]
    public void OnlyThePlateIsDrawn()
    {
        var computed = Compute(CutterWorld.Document(new CutterOptions(), CutterWorld.Type(3)));

        Assert.Null(computed.Refusal);
        Assert.Equal([Plate], computed.Elements!.Select(element => element.ElementId));
    }

    [Fact]
    public void TheVoidIsAsWideAsTheTypeGivesIt()
    {
        var document = CutterWorld.Document(new CutterOptions(), CutterWorld.Type(3), CutterWorld.Type(2), CutterWorld.Type(1));

        Assert.Equal(6 - 1.5 * 0.75 * 1.5, Volume(document, 0), 9);
        Assert.Equal(6 - 1.0 * 0.75 * 1.5, Volume(document, 1), 9);
        Assert.Equal(6 - 0.5 * 0.75 * 1.5, Volume(document, 2), 9);
    }

    [Fact]
    public void AVoidTheTypeGivesNoWidthIsRefused()
    {
        var document = CutterWorld.Document(new CutterOptions(), CutterWorld.Type(3), CutterWorld.Type(0));

        Assert.Equal("degenerate-geometry", Compute(document, 1).Refusal?.Code);
    }

    // The wall of a slot stands in the plane the void has it in, and the cut leaves the sides of the plate where they are.
    [Fact]
    public void TheWallsOfTheCutStandWhereTheVoidHasThem()
    {
        var document = CutterWorld.Document(new CutterOptions(), CutterWorld.Type(3), CutterWorld.Type(2));

        Assert.Equal([-1.5, 0.5, 1.5], CutterWorld.CornersAlongX(CutterWorld.Drawn(Compute(document, 1))));
    }

    // Members at -1.2, -0.6 and 0, 0.4 wide: five slots hold 5 x 0.45 of the plate when the type gives the array five members.
    private static CutterOptions Slots(double[]? xs = null, bool lastHeld = false) =>
        new() { Xs = xs ?? [-1.2, -0.6, 0], Size = 0.4, LastHeld = lastHeld };

    [Theory]
    [InlineData(3, 3 * 0.45)]
    [InlineData(2, 2 * 0.45)]
    [InlineData(4, 4 * 0.45)]
    [InlineData(5, 5 * 0.45)]
    public void AnArrayOfCuttersCutsAsManyTimesAsTheTypeGivesItMembers(double count, double removed)
    {
        var document = CutterWorld.Document(Slots(), CutterWorld.Type(0.4, 3), CutterWorld.Type(0.4, count));

        Assert.Equal(6 - removed, Volume(document, 1), 9);
    }

    // The members beyond the stored ones stand on along the line of the first two: a larger step puts the fourth one further on.
    [Theory]
    [InlineData(-1.2, -0.6, 0.6, 1.2)]
    [InlineData(-1.2, -0.7, 0.3, 0.8)]
    public void TheMembersBeyondTheStoredOnesContinueTheLineOfTheFirstTwo(double first, double second, double fourth, double fifth)
    {
        double step = second - first;
        var document = CutterWorld.Document(Slots([first, second, second + step]), CutterWorld.Type(0.4, 3), CutterWorld.Type(0.4, 5));

        var corners = CutterWorld.CornersAlongX(CutterWorld.Drawn(Compute(document, 1)));

        Assert.Contains(Math.Round(fourth - 0.2, 9), corners);
        Assert.Contains(Math.Round(fourth + 0.2, 9), corners);
        Assert.Contains(Math.Round(fifth - 0.2, 9), corners);
        Assert.Contains(Math.Round(fifth + 0.2, 9), corners);
    }

    // The members are not found in the file beyond the stored ones, so a count the file cannot be extended to is refused: none or
    // one member (no array has fewer than two), part of one, more than a bound, and any beyond the stored ones of an array that
    // holds its last member.
    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 0)]
    [InlineData(false, 2.5)]
    [InlineData(false, -1)]
    [InlineData(false, FamilyArrayPlace.MaxExtendedMembers + 1)]
    [InlineData(false, 1001)]
    [InlineData(false, int.MaxValue)]
    [InlineData(true, 4)]
    public void ACountTheFileCannotBeExtendedToIsRefused(bool lastHeld, double count)
    {
        var document = CutterWorld.Document(Slots(lastHeld: lastHeld), CutterWorld.Type(0.4, 3), CutterWorld.Type(0.4, count));

        var refusal = Compute(document, 1).Refusal;

        Assert.Equal("unsupported-construct", refusal?.Code);
        Assert.Equal($"count of array {CutterWorld.ArrayId}", refusal?.Detail);
    }

    // The saved type shows the cuts the file stores. A cutter too many, one too few, one moved: each is a cut that is not the stored one.
    [Theory]
    [InlineData("too many")]
    [InlineData("too few")]
    [InlineData("moved")]
    [InlineData("none")]
    public void ACutThatIsNotTheStoredOneIsRefused(string mutation)
    {
        double[] xs = [-1.2, -0.6, 0];
        double[] stored = mutation switch
        {
            "too many" => xs[..2],
            "too few" => [.. xs, 0.6],
            "moved" => [xs[0], xs[1], 0.05],
            _ => [],
        };
        var document = CutterWorld.Document(Slots() with { Stored = stored }, CutterWorld.Type(0.4, 3), CutterWorld.Type(0.4, 2));

        Assert.Equal("saved-state-mismatch", Compute(document, 0).Refusal?.Code);
        Assert.Equal("saved-state-mismatch", Compute(document, 1).Refusal?.Code);
    }

    // A cutter whose void lies outside the plate cuts nothing there: no face of the stored cut tells its size.
    [Fact]
    public void ACutterThatCutsNothingAtTheSavedTypeIsRefused()
    {
        // The plate ends at 1.5 and the last void starts at 1.6: the cut is the stored one with it and without it.
        var document = CutterWorld.Document(Slots([-1.2, 0.3, 1.8]) with { Stored = [-1.2, 0.3] }, CutterWorld.Type(0.4, 3));

        Assert.Equal(new RvtFamilyRefusal("saved-state-mismatch", $"element {Plate}"), Compute(document).Refusal);
    }

    private static IEnumerable<(GeoFace Face, bool Flat)> Sources(bool flat = true) =>
        CutterWorld.Box(-1.5, -0.5, 0, 1.5, 0.5, 2).Concat(CutterWorld.Box(-1, -0.25, 0.5, 0, 0.75, 2.5)).Select(face => (face, flat));

    // Areas do not tell a cut from another where the file stores curved faces, so the flat faces are counted plane by plane.
    [Fact]
    public void ACutWithAWallTheFileDoesNotStoreIsNotTheStoredCut()
    {
        var cut = CutterWorld.Cut(1, [-0.5]);
        var whole = CutterWorld.Box(-1.5, -0.5, 0, 1.5, 0.5, 2);

        Assert.True(FamilyCutForms.SamePlanes(cut, cut, Sources()));
        Assert.False(FamilyCutForms.SamePlanes(cut, whole, Sources()));
        Assert.False(FamilyCutForms.SamePlanes(whole, cut, Sources()));
        // The same walls as facets of a curved side lie in no plane the file must have.
        var facets = cut.Where(face => !whole.Exists(side => side.Normal.SequenceEqual(face.Normal)
            && Math.Abs(side.Normal.Zip(side.Origin, (n, o) => n * o).Sum() - face.Normal.Zip(face.OuterVertices![0], (n, o) => n * o).Sum()) < 1e-9));
        Assert.False(FamilyCutForms.SamePlanes([.. whole, .. facets], whole, Sources()));
        Assert.True(FamilyCutForms.SamePlanes([.. whole, .. facets], whole, Sources(flat: false)));
    }

    // A plane that holds another number of faces than the file has in it is another cut, though each face of it lies in a stored plane.
    [Fact]
    public void ACutWithAnotherNumberOfFacesInAPlaneIsNotTheStoredCut()
    {
        var whole = CutterWorld.Box(-1.5, -0.5, 0, 1.5, 0.5, 2);
        var strips = CutterWorld.Box(-1.5, -0.5, 0, -0.5, 0.5, 2).Concat(CutterWorld.Box(0.5, -0.5, 0, 1.5, 0.5, 2))
            .Where(face => Math.Abs(face.Normal[0]) < 0.5).Concat(whole.Where(face => Math.Abs(face.Normal[0]) > 0.5)).ToList();

        Assert.False(FamilyCutForms.SamePlanes(strips, whole, Sources()));
        Assert.False(FamilyCutForms.SamePlanes(whole, strips, Sources()));
    }

    // The slots divide the plate into strips: each plane of a strip holds as many faces as the file has in it.
    [Fact]
    public void ThePlateIsDividedIntoStripsBySlotsThatReachItsTopAndItsBack()
    {
        var document = CutterWorld.Document(Slots(), CutterWorld.Type(0.4, 3));

        var corners = CutterWorld.CornersAlongX(CutterWorld.Drawn(Compute(document)));

        Assert.Equal([-1.5, -1.4, -1.0, -0.8, -0.4, -0.2, 0.2, 1.5], corners);
    }

    // The faces of a cut form take their style from the faces the file stores for it, so a file whose faces differ in it is refused.
    [Fact]
    public void TheFacesOfACutFormThatTheFileStoresInTwoStylesAreRefused()
    {
        var document = CutterWorld.Document(new CutterOptions
        {
            Faces = faces =>
            {
                faces[0].RenderStyleId = CutterWorld.Concrete;
                return faces;
            },
        }, CutterWorld.Type(3));

        var refusal = Compute(document).Refusal;

        Assert.Equal("saved-state-mismatch", refusal?.Code);
        Assert.Equal($"materials of the cut faces of element {Plate}", refusal?.Detail);
    }

    // The material the records give the form is the one of every face of the cut, the walls of the slot with them.
    [Fact]
    public void TheFacesOfACutFormHaveTheMaterialTheFormHas()
    {
        var document = CutterWorld.Document(new CutterOptions
        {
            Painted = true, Faces = faces => { faces.ForEach(face => face.RenderStyleId = CutterWorld.Concrete); return faces; },
        }, CutterWorld.Type(3), CutterWorld.Type(2));

        Assert.All(CutterWorld.Drawn(Compute(document, 1)), mesh => Assert.Equal(CutterWorld.Concrete, mesh.MaterialId));
    }

    // A parameter of the host that shows and hides a cutter leaves it either no cutter or one the file does not prove.
    [Fact]
    public void ACutterThatAParameterShowsAndHidesIsRefused()
    {
        var document = CutterWorld.Document(new CutterOptions { Hideable = true }, CutterWorld.Type(3));

        var refusal = Compute(document).Refusal;

        Assert.Equal("unsupported-construct", refusal?.Code);
        Assert.Equal($"cutter {CutterWorld.Members[0]} of element {Plate}", refusal?.Detail);
    }

    // The members beyond the stored ones are the second member moved on, so they are only known where all the members stand alike.
    // A member that stands mirrored draws the same void here, but a file does not say that a member beyond it would too.
    [Fact]
    public void MembersThatDoNotStandAlikeAreNotExtended()
    {
        var document = CutterWorld.Document(Slots() with { MirroredMember = 2 }, CutterWorld.Type(0.4, 3), CutterWorld.Type(0.4, 5));

        Assert.Equal(6 - 3 * 0.45, Volume(document, 0), 9);
        var refusal = Compute(document, 1).Refusal;
        Assert.Equal("unsupported-construct", refusal?.Code);
        Assert.Equal($"members of array {CutterWorld.ArrayId} differ", refusal?.Detail);
    }

    // The material the records give the form at the saved type is the one the file stores for its faces, as for a form that is not cut.
    [Fact]
    public void AFormWhoseMaterialIsNotTheOneTheFileStoresIsRefused()
    {
        var document = CutterWorld.Document(new CutterOptions
        {
            Painted = true, Faces = faces => { faces.ForEach(face => face.RenderStyleId = CutterWorld.Concrete + 1); return faces; },
        }, CutterWorld.Type(3));

        var refusal = Compute(document).Refusal;

        Assert.Equal("saved-state-mismatch", refusal?.Code);
        Assert.Equal($"materials of the cut faces of element {Plate}", refusal?.Detail);
    }

    // A type that gives the voids more than the saved type holds the plate in: nothing is left of it, and no shape of that is known.
    [Theory]
    [InlineData(2, 2.0)]
    [InlineData(3, 0)]
    [InlineData(4, 0)]
    public void VoidsThatLeaveNothingOfThePlateAreRefused(double size, double volume)
    {
        var document = CutterWorld.Document(new CutterOptions { Xs = [0], Y = 0, Z = 0, Size = 2 }, CutterWorld.Type(2), CutterWorld.Type(size));

        Assert.Equal(2.0, Volume(document), 9);
        var computed = Compute(document, 1);
        if (volume > 0) Assert.Equal(volume, ClosedSolid.Volume(CutterWorld.Drawn(computed)), 9);
        else Assert.Equal("degenerate-geometry", computed.Refusal?.Code);
    }

    // The work of joining a void to the plate is not bounded by anything the type gives it but its size: a void further out than
    // any model reaches is refused before it is joined, and one within the bound cuts as it does.
    [Theory]
    [InlineData(1e5, false)]
    [InlineData(1e7, true)]
    [InlineData(1e10, true)]
    public void AVoidFurtherOutThanAnyModelReachesIsRefused(double size, bool refused)
    {
        var document = CutterWorld.Document(new CutterOptions { Size = 0.4 }, CutterWorld.Type(0.4), CutterWorld.Type(size));

        var computed = Compute(document, 1);

        // The void is wider than the plate, so it takes all of its width in the slot.
        if (!refused) Assert.Equal(6 - 3 * 0.75 * 1.5, ClosedSolid.Volume(CutterWorld.Drawn(computed)), 6);
        else
        {
            Assert.Equal("unsupported-construct", computed.Refusal?.Code);
            Assert.Equal($"size of the voids that cut element {Plate}", computed.Refusal?.Detail);
        }
    }

    // The loaded family of a cutter is compared with the faces its file stores for its voids: a cutter that does not match is no
    // cutter this form can be cut by, and the form says which instance it is.
    [Fact]
    public void ACutterWhoseVoidIsNotTheOneItsFileStoresIsRefusedAsACutterOfTheForm()
    {
        var document = CutterWorld.Document(new CutterOptions { VoidFaces = _ => CutterWorld.Box(0, 0, 0, 1, 1, 1) }, CutterWorld.Type(3));

        var refusal = Compute(document).Refusal;

        Assert.Equal("unsupported-construct", refusal?.Code);
        Assert.StartsWith($"cutter {CutterWorld.Members[0]}: saved-state-mismatch", refusal?.Detail);
    }

    // A member the saved type hides by the count of its array is no cutter the saved cut can be compared with.
    [Fact]
    public void AMemberThatTheSavedTypeHidesByTheCountOfItsArrayIsRefused()
    {
        var document = CutterWorld.Document(Slots(), CutterWorld.Type(0.4, 2), CutterWorld.Type(0.4, 3));

        var refusal = Compute(document, 1).Refusal;

        Assert.Equal("unsupported-construct", refusal?.Code);
        Assert.Equal($"cutter {CutterWorld.Members[2]} of element {Plate}", refusal?.Detail);
    }

    // A round hole through the plate: the curve of its walls is compared with the arc of the placed void, and a void of
    // another radius is refused, though both are round.
    [Theory]
    [InlineData(0.6, false)]
    [InlineData(0.9, true)]
    public void ARoundVoidOfAnotherRadiusThanTheStoredHoleIsRefused(double size, bool refused)
    {
        var document = CutterWorld.Document(new CutterOptions { Round = true, Xs = [0], Y = 0, Z = 0, Size = 0.6 },
            CutterWorld.Type(size));

        var computed = Compute(document);

        if (!refused)
        {
            Assert.Null(computed.Refusal);
            double radius = size / 2, polygon = 0.5 * 18 * radius * radius * Math.Sin(2 * Math.PI / 18);
            Assert.Equal(6 - 2 * polygon, ClosedSolid.Volume(CutterWorld.Drawn(computed)), 7);
        }
        else Assert.Equal(new RvtFamilyRefusal("saved-state-mismatch", $"element {Plate}"), computed.Refusal);
    }

    // The file draws a round wall as chords, so where another cut crosses a chord the corner is beside the arc, on the chord: the
    // surface the file stores for the wall says which arc it is of. A void of another radius is still not the one of that surface.
    [Theory]
    [InlineData(0.6, false)]
    [InlineData(0.9, true)]
    public void ACornerOnAChordOfARoundWallIsComparedByTheSurfaceOfTheWall(double size, bool refused)
    {
        List<GeoFace> Crossed(List<GeoFace> faces)
        {
            foreach (var face in faces.Where(face => face.CurvedSurface))
            {
                face.Surface = ExactSurface.Cylinder([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], 0.3);
                var ring = face.OuterVertices!;
                int at = ring.FindIndex(corner => Math.Abs(corner[2] - ring[(ring.IndexOf(corner) + 1) % ring.Count][2]) < 1e-9);
                var (a, b) = (ring[at], ring[(at + 1) % ring.Count]);
                ring.Insert(at + 1, [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2, a[2]]);
            }
            return faces;
        }
        var document = CutterWorld.Document(new CutterOptions { Round = true, Xs = [0], Y = 0, Z = 0, Size = 0.6, Faces = Crossed },
            CutterWorld.Type(size));

        Assert.Equal(refused ? new RvtFamilyRefusal("saved-state-mismatch", $"element {Plate}") : null, Compute(document).Refusal);
    }

    // The profile of one void has two circles: the walls of the second hole lie on the arcs of its second loop. The type sizes
    // the first circle only.
    [Fact]
    public void AVoidWithTwoCirclesCutsBothRoundHoles()
    {
        var options = new CutterOptions { Round = true, TwoCircles = true, Xs = [-1], Y = 0, Z = 0, Size = 0.6, Stored = [-1, 1] };
        var document = CutterWorld.Document(options, CutterWorld.Type(0.6), CutterWorld.Type(0.4));

        // The plate less a hole 2 high of 18 facets.
        double Hole(double radius) => 2 * 0.5 * 18 * radius * radius * Math.Sin(2 * Math.PI / 18);
        Assert.Equal(6 - 2 * Hole(0.3), Volume(document, 0), 7);
        Assert.Equal(6 - Hole(0.2) - Hole(0.3), Volume(document, 1), 7);
    }
}
