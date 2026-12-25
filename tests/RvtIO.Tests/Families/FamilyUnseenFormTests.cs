using RvtIO.Families;
using RvtIO.Internal;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

// A form no type draws (a void, or one not shown at the Fine detail level) takes part in the relations that name its faces:
// it goes where they place it, so does what they tie to it, and it is left out of the shape.
public class FamilyUnseenFormTests
{
    private const int Drawn = SyntheticFamily.Extrusion, Unseen = 80, Material = 40;
    private const long Width = 100, Height = 101;

    private static Dictionary<long, double> Values(double width = 3, double height = 2) =>
        new() { [Width] = width, [Height] = height };

    private static FamilyModel Model(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(refusal);
        return model!;
    }

    private static double[] Solved(FamilyModel model, double width, double height)
    {
        var solution = FamilySolver.Solve(model, Values(width, height));
        Assert.Null(solution.Refusal);
        return solution.Positions!;
    }

    /// <summary>The box with a second one, 80, that no type draws, drawn on the level over it. <paramref name="sides"/> are the
    /// planes its front, right, back and left are aligned to (null: a side nothing ties). The top plane holds its end, which
    /// holds the end of the drawn box.</summary>
    internal static FamilyRecords With(int? front = 5, int? right = 3, int? back = 6, int? left = 2)
    {
        var leaf = SyntheticFamily.Leaf().Without(34);
        double[][] corners = [[-1.5, -0.5, 0], [1.5, -0.5, 0], [1.5, 0.5, 0], [-1.5, 0.5, 0]];
        var lines = Enumerable.Range(0, 4).Select(i => new FamilySketchLine(91 + i, 90, true, corners[i], corners[(i + 1) % 4]));
        var locks = new[] { front, right, back, left }.Select((plane, i) => (plane, i)).Where(side => side.plane != null)
            .Select(side => SyntheticFamily.Alignment(71 + side.i, side.i % 2 == 0 ? 1 : 0, (side.plane!.Value, 0, -1), (91 + side.i, 0, -1)))
            .ToList();
        var box = leaf.Extrusions[0] with
        {
            Id = Unseen, SketchId = 90,
            ProfileCurves = new Dictionary<int, FamilyProfileCurve>
            {
                [0] = new(91, false), [1] = new(92, false), [2] = new(93, false), [3] = new(94, false),
            },
        };
        return leaf with
        {
            UndrawnForms = new HashSet<int> { Unseen },
            Extrusions = [.. leaf.Extrusions, box],
            Lines = [.. leaf.Lines, .. lines],
            Joints = [.. leaf.Joints, new(91, 1, 92, 0), new(92, 1, 93, 0), new(93, 1, 94, 0), new(94, 1, 91, 0)],
            Constraints = [.. leaf.Constraints, new(90, "VarSketchPPConstrObj"), new(90, "VarSketchHorVerConstrObj")],
            Dimensions = [.. leaf.Dimensions, .. locks, SyntheticFamily.Alignment(75, 2, (8, 0, -1), (Unseen, 0, -1)),
                SyntheticFamily.Alignment(76, 2, (Unseen, 0, -1), (Drawn, 0, -1))],
            Referrers = [.. leaf.Referrers,
                new(Unseen, "ExtrusionElem", "ExtrusionElemExtrusionHelper.ExtrusionHelper.m_sketchId", 90),
                new(90, "VarSketch", "SketchBase.m_userId", Unseen),
                .. Enumerable.Range(91, 4).Select(line => new FamilyReferrer(line, "CurveElem", "SketchMembership.GroupMembership.m_groupId", 90)),
                .. locks.Select(alignment => new FamilyReferrer(alignment.Id, "Alignment", "SketchMembership.GroupMembership.m_groupId", 90))],
        };
    }

    // The planes 9 to 12, pinned, where the front, right, back and left of both boxes are.
    private static FamilyRecords Pinned(FamilyRecords records) => records with
    {
        Planes = [.. records.Planes,
            new(9, "RefPlane", 12, [0, -0.5, 0], [0, 1, 0], Pinned: true), new(10, "RefPlane", 12, [1.5, 0, 0], [1, 0, 0], Pinned: true),
            new(11, "RefPlane", 12, [0, 0.5, 0], [0, 1, 0], Pinned: true), new(12, "RefPlane", 12, [-1.5, 0, 0], [1, 0, 0], Pinned: true)],
    };

    [Fact]
    public void AFormNoTypeDrawsCarriesWhatItsFacesTie()
    {
        var model = Model(With());
        var positions = Solved(model, 4, 5);

        var drawn = Assert.Single(model.Extrusions);
        var unseen = Assert.Single(model.UnseenExtrusions);
        Assert.Equal((Drawn, Unseen), (drawn.ElementId, unseen.ElementId));
        Assert.Equal(5, positions[drawn.End], 1e-12);
        Assert.Equal(5, positions[unseen.End], 1e-12);
    }

    // Nothing draws it, so where a side of it nothing ties would go does not matter.
    [Fact]
    public void AFreeSideOfAFormNoTypeDrawsDoesNotRefuseAType() => Solved(Model(With(right: null)), 4, 5);

    // Sides held only to each other make a group of their own, which nothing anchors.
    [Fact]
    public void SidesOfAFormNoTypeDrawsHeldOnlyToEachOtherNeedNoAnchor() => Solved(Model(
        With(right: null, left: null).Add(SyntheticFamily.Linear(77, 0, 12, [(94, 0, -1), (92, 0, -1)], [1], [-1], [3]))), 4, 5);

    [Fact]
    public void AFormNoTypeDrawsThatNoRelationNamesIsLeftOut()
    {
        var records = Pinned(With(9, 10, 11, 12)).Without(75).Without(76)
            .Add(SyntheticFamily.Alignment(34, 2, (8, 0, -1), (Drawn, 0, -1)));

        var model = Model(records);

        Assert.Equal([Drawn], model.Extrusions.Select(extrusion => extrusion.ElementId));
        Assert.Empty(model.UnseenExtrusions);
    }

    // The back of the drawn box is aligned to the back of the unseen one, which its sketch holds to a pinned plane.
    [Fact]
    public void TheSketchOfAFormARelationNamesHoldsWhatItsSidesTie() => Solved(Model(
        Pinned(With(9, 10, 11, 12)).Without(32).Add(SyntheticFamily.Alignment(77, 1, (Unseen, 4, -1), (43, 0, -1)))), 4, 5);

    // Nothing of it is drawn, so its materials are not compared; its shape is.
    [Fact]
    public void AFormNoTypeDrawsIsComparedWithItsStoredFaces()
    {
        var model = Model(With());
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        List<GeoFace> Faces(FamilyExtrusion extrusion) => FamilyExtrusionBuilder.Faces(extrusion, positions, _ => Material);
        var stored = new Dictionary<int, IReadOnlyList<GeoFace>>
        {
            [Drawn] = Faces(model.Extrusions[0]), [Unseen] = Faces(Assert.Single(model.UnseenExtrusions)),
        };
        string? Mismatch() => FamilySavedState.Check(model, Values(), (_, _) => Material, stored)?.Detail;
        foreach (var face in stored[Unseen]) face.RenderStyleId = Material + 1;
        Assert.Null(Mismatch());

        // The file stores a void inside out: every normal turned and every loop run the other way.
        static void TurnOver(GeoFace face)
        {
            face.Normal = [.. face.Normal.Select(value => -value)];
            face.OuterVertices!.Reverse();
        }
        TurnOver(stored[Unseen][0]);
        Assert.Equal($"element {Unseen}", Mismatch());
        foreach (var face in stored[Unseen].Skip(1)) TurnOver(face);
        Assert.Null(Mismatch());

        stored[Unseen][2].OuterVertices![1][0] += 2e-6;
        Assert.Equal($"element {Unseen}", Mismatch());

        stored.Remove(Unseen);
        Assert.Equal($"element {Unseen}", Mismatch());
    }

    // Whatever the styles of its stored faces are, a sweep or a revolution no type draws is compared by its shape alone.
    [Fact]
    public void ASweepNoTypeDrawsIsComparedByItsShapeAlone()
    {
        var built = SyntheticSweep.Built(SyntheticSweep.Pi());
        var faces = FamilySweepBuilder.Faces(Assert.Single(built.Sweeps), Stored(built), 0);
        faces[0].RenderStyleId = Material;
        faces[1].GeometryStyle = 5;

        ComparedByShape(built with { Sweeps = [], UnseenSweeps = built.Sweeps }, SyntheticSweep.Sweep, faces,
            new() { [SyntheticSweep.Width] = 2, [SyntheticSweep.Height] = 2, [SyntheticSweep.Depth] = 0.2 });
    }

    [Fact]
    public void ARevolutionNoTypeDrawsIsComparedByItsShapeAlone()
    {
        var built = Model(SyntheticRevolution.Cylinder());
        var revolution = Assert.Single(built.Revolutions);
        var faces = FamilyRevolutionBuilder.Faces(revolution, Stored(built), _ => 0);
        foreach (var face in faces.Where((_, index) => index % 2 == 0)) face.RenderStyleId = Material;

        ComparedByShape(built with { Revolutions = [], UnseenRevolutions = built.Revolutions }, revolution.ElementId, faces,
            new() { [Width] = 1, [Height] = 2 });
    }

    // Only a sweep no type draws is compared with its stored faces without its arcs having been cut first, so only here can an
    // edge have more divisions than an int counts.
    [Fact]
    public void ACornerFarInsideAnArcIsOnNoChordOfAnEdgeOfMoreDivisionsThanCanBeDoubled()
    {
        // The path is one arc of the radius 1000 about (0, 1000, 0), turned far enough to cut an edge that many times; the
        // profile is a circle of 0.25 about it, in two halves.
        const double radius = 1000, angle = 3_000_000 * 2 * Math.PI + 1.5;
        double[] positions = [0, radius, angle, 0.25, -0.25];
        Assert.Equal(int.MaxValue, FamilySweepBuilder.ArcDivisions(angle, radius));
        FamilyArcSegment Half(int start) => new(0, 0, 3, 1, start, 2, 2);
        var sweep = new FamilySweep(1, 2, [new(0, 0, 0)], [new(0, 1)], false, 0, [[new(0, 3, 0), new(0, 4, 0)]], null, null,
            [[Half(0), Half(2)]])
        {
            Turn = new FamilyTurn(1, 2, new FamilyStep(1, 1)),
        };
        var torus = ExactSurface.RevolvedCircle([0, radius, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], radius, 0, 0.25)!;
        // The point of the profile at a to the side of the path and b above its plane, where the arc has turned through theta.
        double[] At(double theta, double a, double b) =>
            [(radius - a) * Math.Sin(theta), radius - (radius - a) * Math.Cos(theta), b];
        GeoFace Face(double middle, params double[][] more)
        {
            List<double[]> corners =
                [At(0, 0.25, 0), At(0, -0.25, 0), At(angle, 0.25, 0), At(angle, -0.25, 0), At(0, 0, middle), .. more];
            return new(corners[0], [0, 0, 1]) { OuterVertices = corners, Surface = torus };
        }
        GeoFace? Match(GeoFace upper) =>
            FamilySweepBuilder.Match(sweep, positions, [upper, Face(-0.25)], null, shapeOnly: true);

        Assert.NotNull(Match(Face(0.25)));
        // A tenth of the way from the path to the centre of its arc.
        Assert.Null(Match(Face(0.25, At(0, radius / 10, 0))));
    }

    private static void ComparedByShape(FamilyModel model, int form, List<GeoFace> faces, Dictionary<long, double> values)
    {
        var stored = new Dictionary<int, IReadOnlyList<GeoFace>> { [form] = faces };
        string? Mismatch() => FamilySavedState.Check(model, values, (_, _) => 0, stored)?.Detail;

        Assert.Null(Mismatch());
        faces[2].OuterVertices![1] = [.. faces[2].OuterVertices![1].Select(value => value + 2e-3)];
        Assert.Equal($"element {form}", Mismatch());
    }

    // The faces of a form no type draws are not among those the saved type lists: they are gathered to compare it.
    [Fact]
    public void AFamilyWithAFormNoTypeDrawsIsComputedInEveryType()
    {
        var document = RvtDocument.FromInfo(Saved(With(), Type(3, 2), Type(4, 5)));

        for (int type = 0; type < 2; type++)
        {
            var computed = ElementMeshes.ComputeFamilyType(document, type);

            Assert.True(computed.Refusal == null, computed.Refusal?.Detail);
            Assert.Equal([Drawn], computed.Elements!.Select(element => element.ElementId));
        }
    }

    [Fact]
    public void ALoadedFamilyWithAFormNoTypeDrawsIsComputed()
    {
        var info = Saved(With(), Type(3, 2));
        var nested = new NestedFamilyData(new LoadedFamily(999, 1, 5, new Dictionary<long, long>()), info.Family!,
            new FamilyFormulas(null!, null!, new Dictionary<long, FamilyFormulas.Row>(), []));

        var (shape, refusal) = FamilyNested.Prepare(nested, info);

        Assert.True(refusal == null, refusal?.Detail);
        Assert.Equal([Unseen], shape!.Model.UnseenExtrusions.Select(extrusion => extrusion.ElementId));
    }

    // A loaded family that measures to a plane of an instance of its own that misses its origin holds it where its own saved
    // type has it, which the host does not say it gives that instance: it is not computed, even though no type shows the
    // instance. A parameter reaches the instance, so the dimension is not one that only places it.
    [Fact]
    public void ALoadedFamilyThatHoldsAPlaneOfAnInstanceOfItsOwnIsRefused()
    {
        var records = With();
        records = records with
        {
            Instances = [new FamilyInstanceRecord(60, 61, 61, [1, 0.25, 2], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], -1)],
            Symbols = [new FamilySymbolRecord(61, 999, [], new Dictionary<int, FamilyLocalPlane> { [2] = new([0.5, 0, 0], [1, 0, 0]) })],
            Dimensions = [.. records.Dimensions, SyntheticFamily.Alignment(62, 0, (3, 0, -1), (60, 2, -1))],
            Associations = [.. records.Associations, new(60, 555, 103)],
        };
        var info = Saved(records, Type(3, 2));
        var nested = new NestedFamilyData(new LoadedFamily(999, 1, 5, new Dictionary<long, long>()), info.Family!,
            new FamilyFormulas(null!, null!, new Dictionary<long, FamilyFormulas.Row>(), []));

        var (shape, refusal) = FamilyNested.Prepare(nested, info);

        Assert.Null(shape);
        Assert.Equal(("unsupported-construct", "nested family 5: instances of its own"),
            (refusal?.Code, refusal?.Detail));
    }

    private static double[] Stored(FamilyModel model) => [.. model.Variables.Select(variable => variable.Stored)];

    private static RvtFamilyType Type(double width, double height) => new($"{width} by {height}",
    [
        new Parameter { Id = (int)Width, StorageType = StorageType.Double, Value = width },
        new Parameter { Id = (int)Height, StorageType = StorageType.Double, Value = height },
    ]);

    // A family document of the records, saved with the first of the types, that stores the faces of every form of its model as
    // the builder makes them at their stored positions.
    private static RevitFileInfo Saved(FamilyRecords records, params RvtFamilyType[] types)
    {
        var model = Model(records);
        var info = new RevitFileInfo { IsStandaloneFamily = true };
        var facts = new List<FamilyElementFacts>();
        foreach (var (extrusion, drawn) in model.Extrusions.Select(form => (form, true))
                     .Concat(model.UnseenExtrusions.Select(form => (form, false))))
        {
            var geometry = new GeometryData();
            geometry.Faces.AddRange(FamilyExtrusionBuilder.Faces(extrusion, Stored(model), _ => 0));
            info.Elements.Add(new Element { Id = extrusion.ElementId, UniqueId = "x" + extrusion.ElementId, Geometry = geometry });
            facts.Add(new(extrusion.ElementId, "ExtrusionElem", true, true, false, drawn, false));
        }
        info.Family = new FamilyData { Elements = facts, Types = new(0, types), Records = records };
        return info;
    }

    /// <summary>The sweep 80 that no type draws and no relation names, so that it is not read. Its profile is the sketch 90, whose
    /// sides the alignments hold to planes, and the plane 82 is the one of that sketch the sweep names as its own.</summary>
    private static FamilyRecords UnreadSweep()
    {
        var records = With().Without(75).Without(76);
        return records with
        {
            UndrawnForms = new HashSet<int>(),
            Extrusions = [.. records.Extrusions.Where(form => form.Id != Unseen)],
            Referrers =
            [
                .. records.Referrers.Where(referrer => referrer.ClassName != "ExtrusionElem" || referrer.RecordId != Unseen),
                new(Unseen, "SweepElem", "ProfileData.m_profileSketchId", 90), new(Unseen, "SweepElem", "ProfileData.m_thirdRefPlaneId", 82),
                new(82, "ProfileRefPlane", "SketchMembership.GroupMembership.m_groupId", 90),
            ],
        };
    }

    // The sides of its profile follow the planes they are aligned to, and nothing that is drawn follows them.
    [Fact]
    public void ASweepNoTypeDrawsThatIsNotReadHoldsNothingOfTheFamily()
    {
        var model = Model(UnreadSweep());

        Assert.Equal([Drawn], model.Extrusions.Select(extrusion => extrusion.ElementId));
        Assert.Empty(model.UnseenSweeps);
        Solved(model, 4, 5);
    }

    [Fact]
    public void APlaneOfAProfileThatNoSweepNamesIsStillNotRecognized() => SyntheticSweep.AssertRefused(
        UnreadSweep().Add(new FamilyReferrer(83, "ProfileRefPlane", "SketchMembership.GroupMembership.m_groupId", 90)),
        "unrecognized-reference", "ProfileRefPlane 83");

    // What is read: the forms of the shape, and of the forms no type draws those that a relation which holds something names.
    [Fact]
    public void AFormNoTypeDrawsIsReadWhenARelationNamesIt()
    {
        static FamilyElementFacts Form(int id, bool cutting) => new(id, "ExtrusionElem", true, true, cutting, true, false);
        var shown = SyntheticFamily.Linear(77, 0, 12, [(1, 0, -1), (81, 0, -1)], [0], [-1], [3]);
        Assert.True(shown.OnlyShows);

        var read = FamilyRelationReader.FormsToRead([Form(Drawn, false), Form(Unseen, true), Form(81, true)],
            [.. With().Dimensions, shown]);

        Assert.Equal([Drawn, Unseen], read.Select(form => form.ElementId));
    }

    [Theory]
    // a void, whatever its visibility; a form not shown at the Fine detail level
    [InlineData("ExtrusionElem", true, null, false, true)]
    [InlineData("SweepElem", true, true, false, true)]
    [InlineData("RevolutionElem", false, false, false, true)]
    // a solid that is shown is read as part of the shape; one whose visibility is not known, a member of a combination and a
    // form of another kind are not read
    [InlineData("ExtrusionElem", false, true, false, false)]
    [InlineData("ExtrusionElem", false, null, false, false)]
    [InlineData("ExtrusionElem", true, null, true, false)]
    [InlineData("Blend", true, null, false, false)]
    // a member of a combination that is off at the Fine detail level is in no type, as its combination is
    [InlineData("ExtrusionElem", false, false, true, true)]
    [InlineData("ExtrusionElem", true, true, true, false)]
    // a void off at Fine is computed when a relation names it, in a combination or not
    [InlineData("ExtrusionElem", true, false, true, true)]
    public void TheFormsNoTypeDrawsThatAreComputed(string className, bool cutting, bool? shown, bool member, bool computed)
    {
        var facts = new FamilyElementFacts(1, className, true, true, cutting, shown, false, member);

        Assert.Equal(computed, FamilyRelationReader.IsUnseenForm(facts));
    }
}
