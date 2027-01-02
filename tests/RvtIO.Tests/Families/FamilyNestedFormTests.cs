using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Internal;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests.Families;

// A family loaded into another whose form is a revolution or a sweep, or is shown and given a material by parameters of the
// host: the instance is computed for what each type of the host gives it.
public class FamilyNestedFormTests
{
    // NestedConcrete is what the loaded family's document calls its own copy of Concrete.
    private const int Instance = 80, SymbolId = 81, Form = 90, Concrete = 30, Steel = 31, NestedConcrete = 77;
    private const long Width = 100, Height = 101, Radius = 110, Shows = 111, Finish = 112;
    private const long RadiusOfInstance = 555, ShowsOfInstance = 556, FinishOfInstance = 557, Chooser = 113, IdleOfHost = 116;
    private static readonly double[] Origin = [1.5, 0.25, 2];
    private static readonly double[][] Identity = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];

    [Fact]
    public void ALoadedRevolutionIsComputedForTheRadiusTheHostGives()
    {
        var document = Host(Cylinder(), Type(radius: 1), Type(radius: 2));

        for (int type = 0; type < 2; type++)
        {
            var computed = ElementMeshes.ComputeFamilyType(document, type);

            Assert.True(computed.Refusal == null, computed.Refusal?.Detail);
            Assert.Equal(type + 1, Reach(Meshes(computed)), 9);
        }
    }

    [Fact]
    public void ALoadedFormIsHiddenWhereTheHostSaysSo()
    {
        var document = Host(Cylinder(visibility: true), Type(radius: 1), Type(radius: 2, shows: 0), Type(radius: 2));

        var hidden = ElementMeshes.ComputeFamilyType(document, 1);
        var shown = ElementMeshes.ComputeFamilyType(document, 2);

        Assert.True(hidden.Refusal == null, hidden.Refusal?.Detail);
        Assert.Empty(Meshes(hidden));
        Assert.True(shown.Refusal == null, shown.Refusal?.Detail);
        Assert.Equal(2, Reach(Meshes(shown)), 9);
    }

    // The saved type gives the loaded family a radius its own file does not hold: the faces the file stores for the instance are
    // those of the cylinder at that radius, cut as the file cuts them, and are compared with its surfaces, not face for face.
    [Fact]
    public void ARoundInstanceThatTheSavedTypeResizesIsComputed()
    {
        // Turned so that undoing the turn is not the turn itself.
        double[][] turned = [[0, 1, 0], [0, 0, 1], [1, 0, 0]];
        foreach (var basis in new[] { Identity, turned })
        {
            var computed = ElementMeshes.ComputeFamilyType(Resized(2, basis), 1);

            Assert.True(computed.Refusal == null, computed.Refusal?.Detail);
            var positions = Meshes(computed).SelectMany(mesh => mesh.Positions).ToList();
            var spans = Enumerable.Range(0, 3)
                .Select(axis => positions.Where((_, index) => index % 3 == axis).ToList())
                .Select(along => along.Max() - along.Min()).Order().ToList();
            // The height, and the diameter along the axis the facets of the circle have corners on.
            Assert.Equal(2, spans[0], 9);
            Assert.Equal(6, spans[2], 9);
            // The faces of another radius are not those of that cylinder.
            Assert.Equal("saved-state-mismatch", ElementMeshes.ComputeFamilyType(Resized(1.5, basis), 1).Refusal?.Code);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PatchesOfOneSideMustAgreeOnTheSymbolMaterial(bool conflicting, bool reversed)
    {
        var document = Resized(2, Identity);
        var faces = document.GetElement(Instance)!.Geometry!.Faces;
        var side = faces.Where(face => face.Surface != null).ToList();
        foreach (var face in side) face.NestedRenderStyleId = Concrete;
        if (conflicting) side[0].NestedRenderStyleId = Steel;
        if (reversed) faces.Reverse();

        var computed = ElementMeshes.ComputeFamilyType(document, 1);
        if (conflicting) Assert.Equal("saved-state-mismatch", computed.Refusal?.Code);
        else Assert.Contains(Meshes(computed), mesh => mesh.MaterialId == Concrete);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SavedPatchesMustAgreeOnTheSymbolMaterial(bool conflicting, bool reversed)
    {
        var document = OfSymbol(Host(Cylinder(), Type(radius: 1), Type(radius: 2)));
        var side = document.GetElement(Instance)!.Geometry!.Faces.Where(face => Math.Abs(face.Normal[2]) < 1e-9).ToList();
        foreach (var face in side) face.NestedRenderStyleId = Concrete;
        if (conflicting) side[0].NestedRenderStyleId = Steel;
        if (reversed) document.GetElement(Form)!.Geometry!.Faces.Reverse();

        var computed = ElementMeshes.ComputeFamilyType(document, 1);
        if (conflicting) Assert.Equal("saved-state-mismatch", computed.Refusal?.Code);
        else Assert.Contains(Meshes(computed), mesh => mesh.MaterialId == Concrete);
    }

    [Theory]
    [InlineData(true, 18, 2)]
    [InlineData(false, 18, 2)]
    [InlineData(true, 36, 1)]
    [InlineData(false, 36, 1)]
    [InlineData(true, 36, 2)]
    [InlineData(false, 36, 2)]
    public void AFlatCapAndADomeWithTheSameRimAreNotInterchangeable(bool exact, int facets, double radius)
    {
        var document = Resized(radius, Identity, facets: facets, savedRadius: radius);
        var cap = document.GetElement(Instance)!.Geometry!.Faces.First(face => face.Surface == null);
        double[] centre = [.. Enumerable.Range(0, 3).Select(i => cap.OuterVertices!.Average(point => point[i]))];
        if (exact) cap.Surface = ExactSurface.RevolvedCircle(centre, Identity[0], Identity[1], Identity[2], 0, 0, radius);
        else cap.CurvedSurface = true;

        Assert.Null(ElementMeshes.ComputeFamilyType(Resized(radius, Identity, facets: facets, savedRadius: radius), 1).Refusal);
        Assert.Equal("saved-state-mismatch", ElementMeshes.ComputeFamilyType(document, 1).Refusal?.Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PatchesMustCoverTheWholeTurn(bool keepOnlyOne)
    {
        var document = Resized(2, Identity);
        var faces = document.GetElement(Instance)!.Geometry!.Faces;
        var first = faces.First(face => face.Surface != null);
        faces.RemoveAll(face => face.Surface != null && (keepOnlyOne ? face != first : face == first));

        Assert.Equal("saved-state-mismatch", ElementMeshes.ComputeFamilyType(document, 1).Refusal?.Code);
    }

    [Theory]
    [InlineData(18, 2)]
    [InlineData(36, 1)]
    [InlineData(36, 2)]
    public void ABarrelThatMeetsBothRimsOfACylinderIsNotItsSide(int facets, double radius)
    {
        var document = Resized(radius, Identity, facets: facets, savedRadius: radius);
        double[] centre = [Origin[0], Origin[1], Origin[2] + 1];
        var sphere = ExactSurface.RevolvedCircle(centre, Identity[0], Identity[1], Identity[2], 0, 0, Math.Sqrt(radius * radius + 1));
        foreach (var face in document.GetElement(Instance)!.Geometry!.Faces.Where(face => face.Surface != null))
            face.Surface = sphere;

        Assert.Equal("saved-state-mismatch", ElementMeshes.ComputeFamilyType(document, 1).Refusal?.Code);
    }

    // A cylinder cut by a plane along its axis has its flat face on corners of the cylinder: the corners alone do not tell it
    // from the whole one.
    [Fact]
    public void ARoundInstanceWithAFaceThatIsNoPatchOfItsSurfaceIsNotComputed()
    {
        Assert.Equal("saved-state-mismatch", ElementMeshes.ComputeFamilyType(Resized(2, Identity, cut: true), 1).Refusal?.Code);
        // A patch of another surface is no patch of this cylinder, whatever corners it has.
        var other = ExactSurface.Cylinder([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], 7);
        Assert.Equal("saved-state-mismatch",
            ElementMeshes.ComputeFamilyType(Resized(2, Identity, cut: true, other), 1).Refusal?.Code);
    }

    /// <summary>The host of the cylinder with its instance turned by <paramref name="basis"/>, the first type giving it the
    /// radius <paramref name="savedRadius"/> and the second 3, and the faces held at <paramref name="radius"/>: its round
    /// side as patches of that cylinder and its ends flat. With <paramref name="cut"/> part of the side is replaced by one face
    /// with the surface <paramref name="patch"/> (null for a flat face) on the two edges that bound the part.</summary>
    private static RvtDocument Resized(double radius, double[][] basis, bool cut = false, ExactSurface? patch = null,
        int facets = 2 * FamilyRevolutionBuilder.Facets, double savedRadius = 2)
    {
        var document = Host(Cylinder(), Type(radius: savedRadius), Type(radius: 3));
        var family = document.RawData.Family!;
        var records = family.Records!;
        document.RawData.Family = new FamilyData
        {
            Elements = family.Elements, Types = family.Types, Nested = family.Nested,
            Records = records with { Instances = [records.Instances![0] with { Basis = basis }] },
        };
        var (model, _) = FamilyModelBuilder.Build(Cylinder());
        var positions = FamilySolver.Solve(model!, new Dictionary<long, double> { [Width] = radius, [Height] = 2 }).Positions!;
        var revolution = Assert.Single(model!.Revolutions);
        var faces = FamilyRevolutionBuilder.Faces(revolution, positions, _ => 0, facets);
        int axis = revolution.Axis, normal = revolution.Normal, across = 3 - axis - normal;
        double[] centre = new double[3];
        (centre[across], centre[normal]) = (positions[revolution.AxisPosition], positions[revolution.PlanePosition]);
        double[] Turned(double[] direction) =>
            [.. Enumerable.Range(0, 3).Select(row => Enumerable.Range(0, 3).Sum(c => direction[c] * basis[c][row]))];
        double[] Moved(double[] point) => [.. Turned(point).Select((x, row) => Origin[row] + x)];
        double[] Along(int i) => [.. Enumerable.Range(0, 3).Select(c => c == i ? 1.0 : 0)];
        var surface = ExactSurface.Cylinder(Moved(centre), Turned(Along(across)), Turned(Along(normal)), Turned(Along(axis)), radius);
        bool Round(GeoFace face) => face.OuterVertices!.Max(p => p[axis]) - face.OuterVertices!.Min(p => p[axis]) > 1e-9;
        double Angle(double[] p) => Math.Atan2(p[normal] - centre[normal], p[across] - centre[across]);
        var removed = faces.Where(face => cut && Round(face) && face.OuterVertices!.All(p => Math.Abs(Angle(p)) < Math.PI / 4)).ToList();
        var kept = faces.Except(removed).Select(face => Face(face.OuterVertices!, face.Normal, Round(face) ? surface : null,
            face.InnerVertices)).ToList();
        if (cut)
        {
            var corners = removed.SelectMany(face => face.OuterVertices!).ToList();
            var (low, high) = (corners.Min(Angle), corners.Max(Angle));
            double[] At(double angle, Func<IEnumerable<double>, double> end) =>
                corners.First(p => Math.Abs(Angle(p) - angle) < 1e-9 && Math.Abs(p[axis] - end(corners.Select(c => c[axis]))) < 1e-9);
            kept.Add(Face([At(low, Enumerable.Min), At(high, Enumerable.Min), At(high, Enumerable.Max), At(low, Enumerable.Max)],
                Along(across), patch, null));
        }
        var geometry = document.GetElement(Instance)!.Geometry!;
        geometry.Faces.Clear();
        geometry.Faces.AddRange(kept);
        return document;

        GeoFace Face(IReadOnlyList<double[]> points, double[] direction, ExactSurface? lies, List<List<double[]>>? holes)
        {
            var outer = points.Select(Moved).ToList();
            return new GeoFace(outer[0], Turned(direction))
            {
                OuterVertices = outer, InnerVertices = holes?.Select(hole => hole.Select(Moved).ToList()).ToList(), Surface = lies,
            };
        }
    }

    [Fact]
    public void ALoadedFormTakesTheMaterialTheHostGives()
    {
        var document = Host(Cylinder(material: true), Type(radius: 1), Type(radius: 1, finish: Steel));

        var saved = ElementMeshes.ComputeFamilyType(document, 0);
        var other = ElementMeshes.ComputeFamilyType(document, 1);

        Assert.True(saved.Refusal == null, saved.Refusal?.Detail);
        Assert.Equal(Concrete, Assert.Single(Meshes(saved)).MaterialId);
        Assert.True(other.Refusal == null, other.Refusal?.Detail);
        Assert.Equal(Steel, Assert.Single(Meshes(other)).MaterialId);
    }

    // The face of an instance holds the material its symbol gives it apart from its own. The material of each type takes its
    // place, and a type that gives no material leaves none, not the material of the saved type.
    [Fact]
    public void ALoadedFormWhoseFacesHoldTheMaterialOfTheirSymbolTakesTheOneTheHostGives()
    {
        var document = OfSymbol(Host(Cylinder(material: true), Type(radius: 1), Type(radius: 1, finish: Steel), Type(radius: 1, finish: -1)));

        foreach (var (type, material) in new[] { (0, Concrete), (1, Steel), (2, 0) })
        {
            var computed = ElementMeshes.ComputeFamilyType(document, type);

            Assert.True(computed.Refusal == null, computed.Refusal?.Detail);
            Assert.Equal(material, Assert.Single(Meshes(computed)).MaterialId);
        }
    }

    // The material of a parameter the host does not give names an element of the loaded family's document, not of the host:
    // the faces keep the material the file stores for them.
    [Fact]
    public void ALoadedFormKeepsTheStoredMaterialThatTheHostDoesNotGive()
    {
        var document = Host(Cylinder(material: true), own: NestedConcrete, Type(radius: 1), Type(radius: 2));

        for (int type = 0; type < 2; type++)
        {
            var computed = ElementMeshes.ComputeFamilyType(document, type);

            Assert.True(computed.Refusal == null, computed.Refusal?.Detail);
            Assert.Equal(Concrete, Assert.Single(Meshes(computed)).MaterialId);
        }
    }

    [Fact]
    public void ALoadedSweepIsComputedForTheWidthTheHostGives()
    {
        var document = Host(Sweep(), Type(radius: 2), Type(radius: 3));

        var saved = ElementMeshes.ComputeFamilyType(document, 0);
        var other = ElementMeshes.ComputeFamilyType(document, 1);

        Assert.True(saved.Refusal == null, saved.Refusal?.Detail);
        Assert.True(other.Refusal == null, other.Refusal?.Detail);
        Assert.Equal(0.5, Reach(Meshes(other)) - Reach(Meshes(saved)), 9);
    }

    // The host aligns its right side to a reference plane of the instance, which the loaded family places by the width the
    // host gives it: the instance stands where each type puts that plane against the side.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHeldPlaneThatTheLoadedFamilyPlacesStandsWhereEachTypePutsIt(bool turned)
    {
        var document = AlignedHost(turned, numbered: true, Type(radius: 3), Type(radius: 5), Type(radius: 3, width: 5));

        AssertStandsAgainstTheSide(document, turned);
    }

    // Without the number that tells which element of the loaded family the plane of the symbol is, for a type whose loaded
    // family is not computed, or where the loaded family solved for the saved type does not put the plane where the symbol has
    // it, the plane stays held as saved.
    [Theory]
    [InlineData(false, 3.0, 5.0)]
    [InlineData(true, 3.0, 0.0)]
    [InlineData(true, 4.0, 5.0)]
    public void AHeldPlaneThatCannotBePlacedForATypeRefusesIt(bool numbered, double saved, double width)
    {
        var document = AlignedHost(turned: false, numbered, Type(radius: saved), Type(radius: width));

        Assert.Null(ElementMeshes.ComputeFamilyType(document, 0).Refusal);
        Assert.Equal($"plane 2 of instance {Instance} measured by 62", ElementMeshes.ComputeFamilyType(document, 1).Refusal?.Detail);
    }

    // A plane held as saved stands for a type that gives the instance another number nothing in the loaded family reads. Where
    // the records of the loaded family are not all read, that is not known.
    [Theory]
    [InlineData("idle number", null)]
    [InlineData("idle number read", "plane 2 of instance 80 measured by 62")]
    [InlineData("idle number, family read in part", "plane 2 of instance 80 measured by 62")]
    public void AHeldPlaneStaysWhereATypeGivesTheInstanceANumberNothingReads(string tie, string? refusal)
    {
        RvtFamilyType Given(double number) => Type(radius: 3) is var type
            ? type with { Parameters = [.. type.Parameters, Number(IdleOfHost, number)] } : type;
        var document = AlignedHost(turned: false, numbered: false, hidden: false, asLine: false, sketch: null, centred: false,
            tie, Given(1), Given(2));

        Assert.Null(ElementMeshes.ComputeFamilyType(document, 0).Refusal);
        Assert.Equal(refusal, ElementMeshes.ComputeFamilyType(document, 1).Refusal?.Detail);
    }

    // A plane of a symbol that no number of its history names is the one reference plane of the loaded family that its tag
    // names: the tags 0 to 8 are the "Is Reference" settings, of which 2 is the right side.
    [Theory]
    [InlineData("named")]
    [InlineData("named at origin")]
    public void AHeldPlaneThatItsNameTellsStandsWhereEachTypePutsIt(string tie)
    {
        var document = AlignedHost(turned: false, numbered: false, hidden: false, asLine: false, sketch: null, centred: false,
            tie, Type(radius: 3), Type(radius: 5), Type(radius: 3, width: 5));

        AssertStandsAgainstTheSide(document, turned: false);
    }

    // A planar face of the shape the file stores for a symbol is the faces the loaded family builds on its plane.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHeldFaceThatTheLoadedFamilyBuildsStandsWhereEachTypePutsIt(bool turned)
    {
        var document = AlignedHost(turned, numbered: false, hidden: false, asLine: false, sketch: null, centred: false,
            tie: "face", Type(radius: 3), Type(radius: 5), Type(radius: 3, width: 5));

        AssertStandsAgainstTheSide(document, turned);
    }

    [Theory]
    [InlineData("face and plane")]
    [InlineData("face and plane reversed")]
    public void AHeldFaceDoesNotDetermineAnIndependentPlane(string tie)
    {
        var document = AlignedHost(false, true, false, false, null, false, tie, Type(radius: 3), Type(radius: 5));

        Assert.Null(ElementMeshes.ComputeFamilyType(document, 0).Refusal);
        Assert.Equal("unsupported-construct", ElementMeshes.ComputeFamilyType(document, 1).Refusal?.Code);
    }

    // A face on whose plane the loaded family builds nothing stays held as saved.
    [Fact]
    public void AHeldFaceThatTheLoadedFamilyDoesNotBuildRefusesTheType()
    {
        var document = AlignedHost(turned: false, numbered: false, hidden: false, asLine: false, sketch: null, centred: false,
            tie: "face beside", Type(radius: 3), Type(radius: 5));

        Assert.Null(ElementMeshes.ComputeFamilyType(document, 0).Refusal);
        Assert.Equal($"face 11 of instance {Instance} measured by 62", ElementMeshes.ComputeFamilyType(document, 1).Refusal?.Detail);
    }

    // The right side of the instance is against the right side of the host in a type of each width of the instance and of the host.
    private static void AssertStandsAgainstTheSide(RvtDocument document, bool turned)
    {
        foreach (var (type, side, wide) in new[] { (0, 1.5, 3.0), (1, 1.5, 5.0), (2, 2.5, 3.0) })
        {
            var computed = ElementMeshes.ComputeFamilyType(document, type);

            Assert.True(computed.Refusal == null, computed.Refusal?.Detail);
            var along = Meshes(computed).SelectMany(mesh => mesh.Positions.Where((_, index) => index % 3 == 0)).ToList();
            // A half turn lays the plane, at the right of its symbol, on the left of the instance, so the instance is beyond the side.
            Assert.Equal(turned ? side : side - wide, along.Min(), 9);
            Assert.Equal(turned ? side + wide : side, along.Max(), 9);
        }
    }

    // An instance that is not computed from its loaded family keeps the hold, even where that family could be solved: here the
    // saved type hides an instance whose stored faces are not those the loaded family gives.
    [Fact]
    public void AHeldPlaneOfAnInstanceThatIsNotComputedRefusesTheType()
    {
        var document = AlignedHost(turned: false, numbered: true, hidden: true, asLine: false, sketch: null, centred: false,
            tie: "", Type(radius: 3, shows: 0), Type(radius: 5, shows: 0));

        Assert.Null(ElementMeshes.ComputeFamilyType(document, 0).Refusal);
        Assert.Equal($"plane 2 of instance {Instance} measured by 62", ElementMeshes.ComputeFamilyType(document, 1).Refusal?.Detail);
    }

    // A plane through the origin that nothing in the loaded family moves is where the instance stands in every type: it holds
    // nothing, even of an instance that is not computed or that no type shows. One that the loaded family moves stays held, and
    // so does one of an instance that a parameter may give a family of another kind.
    [Theory]
    [InlineData("centre", SymbolId, null)]
    [InlineData("provisional", SymbolId, "plane 2 of instance 80 measured by 62")]
    [InlineData("named at origin", SymbolId, "plane 2 of instance 80 measured by 62")]
    [InlineData("centre chosen", SymbolId, null)]
    [InlineData("centre chosen", 999, "plane 1 of instance 80 measured by 62")]
    [InlineData("centre unshown", SymbolId, null)]
    [InlineData("level unshown", SymbolId, null)]
    [InlineData("centre idle text unshown", SymbolId, null)]
    [InlineData("centre pinned passed text", SymbolId, null)]
    [InlineData("centre pinned passed text unshown", SymbolId, null)]
    // A plane the loaded family moves is held for an instance no type shows only where its family does not reproduce its saved state;
    // else the family stands in for the instance and gives the place of the plane in each type.
    [InlineData("named at origin unshown", SymbolId, null)]
    // The centre stays where locked relations that no width gives hold it, or where a pin holds it whatever else is aligned to it.
    [InlineData("centre locked", SymbolId, null)]
    [InlineData("centre locked unshown", SymbolId, null)]
    [InlineData("centre spaced", SymbolId, null)]
    [InlineData("centre spaced unshown", SymbolId, null)]
    [InlineData("centre aligned", SymbolId, null)]
    [InlineData("centre aligned unshown", SymbolId, null)]
    [InlineData("centre pinned", SymbolId, null)]
    [InlineData("centre pinned unshown", SymbolId, null)]
    // An alignment without a lock between planes no pin holds leaves the centre where Revit may let it go.
    [InlineData("centre unpinned", SymbolId, "plane 1 of instance 80 measured by 62")]
    [InlineData("centre unpinned unshown", SymbolId, "plane 1 of instance 80 measured by 62")]
    // The master symbol gives the width, so it has to be of the family of the loaded document like the symbol of the instance.
    [InlineData("centre master", SymbolId, null)]
    [InlineData("centre master unshown", SymbolId, null)]
    [InlineData("centre master apart unshown", SymbolId, "plane 1 of instance 80 measured by 62")]
    // The loaded family may be one that is not computed, its geometry having gaps or its faces not being read: what its
    // relations say proves a plane that no relation names, and nothing else, since they are not checked against the faces.
    [InlineData("centre unnamed unshown", SymbolId, null)]
    [InlineData("centre unnamed gap unshown", SymbolId, null)]
    [InlineData("centre unnamed unread unshown", SymbolId, null)]
    [InlineData("centre unread unshown", SymbolId, "plane 1 of instance 80 measured by 62")]
    [InlineData("centre gap unshown", SymbolId, "plane 1 of instance 80 measured by 62")]
    [InlineData("centre locked gap unshown", SymbolId, "plane 1 of instance 80 measured by 62")]
    [InlineData("centre aligned gap unshown", SymbolId, "plane 1 of instance 80 measured by 62")]
    [InlineData("named at origin gap unshown", SymbolId, "plane 2 of instance 80 measured by 62")]
    public void APlaneAtTheOriginOfAnInstanceThatIsNotComputedIsHeldOnlyWhereItCanMove(string tie, int chosen, string? refusal)
    {
        RvtFamilyType Chosen(RvtFamilyType type, int symbol) =>
            type with { Parameters = [.. type.Parameters, Key(Chooser, symbol)] };
        var document = AlignedHost(turned: false, numbered: false, hidden: !tie.EndsWith("unshown", StringComparison.Ordinal),
            asLine: false, sketch: null, centred: false, tie, Chosen(Type(radius: 3, shows: 0), SymbolId),
            Chosen(Type(radius: 5, shows: 0), chosen));

        Assert.Null(ElementMeshes.ComputeFamilyType(document, 0).Refusal);
        Assert.Equal(refusal, ElementMeshes.ComputeFamilyType(document, 1).Refusal?.Detail);
    }

    [Theory]
    [InlineData("centre", null)]
    [InlineData("named at origin", "plane 2 of instance 80 measured by 62")]
    [InlineData("centre chosen", "plane 1 of instance 80 measured by 62")]
    [InlineData("centre locked", null)]
    [InlineData("centre spaced", null)]
    [InlineData("centre aligned", null)]
    [InlineData("centre pinned", null)]
    [InlineData("centre unpinned", "plane 1 of instance 80 measured by 62")]
    public void AHiddenTypeCanOmitTheWidthOfAnInstanceHeldByAFixedCentre(string tie, string? refusal)
    {
        RvtFamilyType Visible(RvtFamilyType type) => type with { Parameters = [.. type.Parameters, Key(Chooser, SymbolId)] };
        var hidden = Type(3, shows: 0);
        if (tie != "centre chosen")
            hidden = hidden with { Parameters = [.. hidden.Parameters.Where(parameter => parameter.Id != Radius)] };
        var document = AlignedHost(turned: false, numbered: false, hidden: false, asLine: false, sketch: null, centred: false,
            tie, Visible(Type(3)), hidden, Visible(Type(4)));

        for (int index = 0; index < 3; index++)
            Assert.Equal(refusal, ElementMeshes.ComputeFamilyType(document, index).Refusal?.Detail);
        var program = ElementMeshes.BuildFamilyTypeProgram(document, [0, 1, 2], 1);
        Assert.Equal(refusal, program.Refusal?.Detail);
        if (refusal == null) Assert.NotNull(program.Data);
    }

    // The centre of the instance is against the right side of the host in a type of each width of the instance and of the host.
    [Theory]
    [InlineData("centre")]
    [InlineData("centre locked")]
    [InlineData("centre spaced")]
    [InlineData("centre aligned")]
    [InlineData("centre pinned")]
    public void AnInstanceHeldByAPinnedPlaneAtItsOriginStandsOnIt(string tie)
    {
        var document = AlignedHost(turned: false, numbered: false, hidden: false, asLine: false, sketch: null, centred: false,
            tie, Type(radius: 3), Type(radius: 5), Type(radius: 3, width: 5));

        foreach (var (type, least, most) in new[] { (0, 0.0, 3.0), (1, -1.0, 4.0), (2, 1.0, 4.0) })
        {
            var computed = ElementMeshes.ComputeFamilyType(document, type);

            Assert.True(computed.Refusal == null, computed.Refusal?.Detail);
            var along = Meshes(computed).SelectMany(mesh => mesh.Positions.Where((_, index) => index % 3 == 0)).ToList();
            Assert.Equal(least, along.Min(), 9);
            Assert.Equal(most, along.Max(), 9);
        }
    }

    // A number that the history of the symbol gives for a curve does not say which reference plane a plane of the symbol is.
    [Fact]
    public void TheNumberOfACurveIsNotTakenForAPlane()
    {
        var document = AlignedHost(turned: false, numbered: true, hidden: false, asLine: true, sketch: null, centred: false,
            tie: "", Type(radius: 3), Type(radius: 5));

        Assert.Null(ElementMeshes.ComputeFamilyType(document, 0).Refusal);
        Assert.Equal($"plane 2 of instance {Instance} measured by 62", ElementMeshes.ComputeFamilyType(document, 1).Refusal?.Detail);
    }

    // The line of the symbol is a line of a sketch of the loaded family whose plane is across the axis and follows nothing:
    // nothing moves it along the axis, so the instance stays as far from the side of the host in every type.
    [Fact]
    public void AHeldLineOfASketchThatStaysAcrossTheAxisIsWhereItWasInEveryType()
    {
        var document = AlignedHost(turned: false, numbered: true, hidden: false, asLine: false, new FamilySketchPlane([1, 0, 0], null),
            centred: false, tie: "", Type(radius: 3), Type(radius: 5), Type(radius: 3, width: 5));

        // The line stands half a foot from the origin of the loaded family, so the origin stays half a foot short of the side.
        foreach (var (type, least, most) in new[] { (0, -0.5, 2.5), (1, -1.5, 3.5), (2, 0.5, 3.5) })
        {
            var computed = ElementMeshes.ComputeFamilyType(document, type);

            Assert.True(computed.Refusal == null, computed.Refusal?.Detail);
            var along = Meshes(computed).SelectMany(mesh => mesh.Positions.Where((_, index) => index % 3 == 0)).ToList();
            Assert.Equal(least, along.Min(), 9);
            Assert.Equal(most, along.Max(), 9);
        }
    }

    // A sketch whose plane follows one that the parameters move, or that is not across the axis, does not say where the line is,
    // even where the plane it follows is a centre plane, which stays only where nothing moves it.
    [Theory]
    [InlineData(1, true, false)]
    [InlineData(2, false, false)]
    [InlineData(1, true, true)]
    public void AHeldLineOfASketchThatCanMoveItRefusesTheType(int axis, bool follows, bool centred)
    {
        double[] normal = axis == 1 ? [1, 0, 0] : [0, 0, 1];
        var document = AlignedHost(turned: false, numbered: true, hidden: false, asLine: false,
            new FamilySketchPlane(normal, follows ? new FamilyReference(3, -1, -1) : null), centred, tie: "", Type(radius: 3), Type(radius: 5));

        Assert.Null(ElementMeshes.ComputeFamilyType(document, 0).Refusal);
        Assert.Equal($"line 2 of instance {Instance} measured by 62", ElementMeshes.ComputeFamilyType(document, 1).Refusal?.Detail);
    }

    // The door leaf, as a loaded family in itself, placed in the door leaf with its right side aligned to the plane of its symbol
    // that is its own right side; the file stores the first type, in which the leaf loaded is as wide as the host.
    internal static RvtDocument AlignedHost(bool turned, bool numbered, params RvtFamilyType[] types) =>
        AlignedHost(turned, numbered, hidden: false, asLine: false, sketch: null, centred: false, tie: "", types);

    /// <summary>As <see cref="AlignedHost(bool, bool, RvtFamilyType[])"/>; with <paramref name="hidden"/>, a parameter of the
    /// host shows the instance, and the file stores it with faces away from those of its loaded family. With
    /// <paramref name="asLine"/> the symbol has the number of its plane as that of a curve. With <paramref name="sketch"/> the
    /// symbol has in place of the plane a line half a foot from its origin, a line of a sketch of the loaded family on that
    /// plane, and the instance stands where that line is on the side of the host. With <paramref name="centred"/> the right side
    /// of the loaded family, which its width moves, is a centre plane. With <paramref name="tie"/> "named" that right side is
    /// named as the right one; with "face" the symbol has in place of the plane a planar face of its shape on that side, and with
    /// "face beside" one 0.3 short of it. With "centre" the plane of the symbol is the centre of the loaded family instead, and
    /// with "centre chosen" a parameter of the host also gives the instance its type; with "centre locked" or "centre aligned" a
    /// pinned plane of the loaded family holds the centre by a locked relation, and with "centre pinned" the centre is pinned and
    /// aligned, without a lock, to another pinned plane (with "centre unpinned", to a plane that is not). With "master" a master
    /// symbol gives the width instead of the instance, one of another family with "apart". With "gap" the loaded family has a
    /// form without geometry, and with "unread" one whose faces are not stored, so that it is not computed. With "idle number" the
    /// host gives the instance one more number, which the loaded family uses only with "read".</summary>
    private static RvtDocument AlignedHost(bool turned, bool numbered, bool hidden, bool asLine, FamilySketchPlane? sketch,
        bool centred, string tie, params RvtFamilyType[] types)
    {
        const int Plane = 2, Numbered = 7, Right = 3, Face = 11, Line = 9001, Sketch = 9002, MasterId = 82;
        var leaf = SyntheticFamily.Leaf();
        var loaded = leaf with
        {
            Extrusions = [leaf.Extrusions[0] with { Id = Form }],
            Dimensions = [.. leaf.Dimensions.Select(dimension => dimension with
            {
                References = [.. dimension.References.Select(reference => reference.ElementId == SyntheticFamily.Extrusion
                    ? reference with { ElementId = Form } : reference)],
            })],
            Referrers = [.. leaf.Referrers.Select(referrer => referrer.RecordId == SyntheticFamily.Extrusion
                ? referrer with { RecordId = Form } : referrer)],
            Numbered = new Dictionary<long, int> { [Numbered] = sketch == null ? Right : Line },
        };
        if (centred)
            loaded = loaded with
            {
                Planes = [.. loaded.Planes.Select(plane => plane.ElementId == Right ? plane with { ReferenceName = 1 } : plane)],
            };
        if (tie == "named" || tie.StartsWith("named at origin", StringComparison.Ordinal))
            loaded = loaded with
            {
                Planes = [.. loaded.Planes.Select(plane => plane.ElementId == Right ? plane with { ReferenceName = Plane } : plane)],
            };
        // The centre that the symbol names is a pinned plane at the origin that no relation names; the plane the relations name
        // stands beside it unnamed.
        if (tie.StartsWith("centre unnamed", StringComparison.Ordinal))
            loaded = loaded with
            {
                Planes = [.. loaded.Planes.Select(plane => plane.ElementId == 1 ? plane with { ReferenceName = 0 } : plane),
                    new(93, "RefPlane", 1, [0, 0, 0], [1, 0, 0], Pinned: true)],
            };
        if (tie == "provisional")
            loaded = loaded with
            {
                Planes = [.. loaded.Planes, new(91, "RefPlane", Plane, [0, 0, 0], [1, 0, 0])],
                Dimensions = [.. loaded.Dimensions, SyntheticFamily.Alignment(64, 0, (91, 0, -1), (Right, 0, -1))
                    with { SegmentFlags = [0] }],
            };
        // A pinned plane holds the centre by a relation that no width gives: a locked distance of one from a plane at -1, or a
        // locked alignment with a plane at the origin.
        if (tie.StartsWith("centre locked", StringComparison.Ordinal))
            loaded = loaded with
            {
                Planes = [.. loaded.Planes, new(91, "RefPlane", 12, [-1, 0, 0], [1, 0, 0], Pinned: true)],
                Dimensions = [.. loaded.Dimensions, SyntheticFamily.Linear(64, 0, 12, [(91, 0, -1), (1, 0, -1)], [1], [-1], [1])],
            };
        // Only together do equal spacing and the locked second gap place the centre from the pinned first plane.
        if (tie.StartsWith("centre spaced", StringComparison.Ordinal))
            loaded = loaded with
            {
                Planes = [.. loaded.Planes, new(91, "RefPlane", 12, [-1, 0, 0], [1, 0, 0], Pinned: true),
                    new(92, "RefPlane", 12, [1, 0, 0], [1, 0, 0])],
                Dimensions = [.. loaded.Dimensions,
                    SyntheticFamily.Linear(64, 0, 136, [(91, 0, -1), (1, 0, -1), (92, 0, -1)], [2, 2], [-1, -1], [1, 1]),
                    SyntheticFamily.Linear(65, 0, 12, [(1, 0, -1), (92, 0, -1)], [1], [-1], [1])],
            };
        if (tie.StartsWith("centre aligned", StringComparison.Ordinal))
            loaded = loaded with
            {
                Planes = [.. loaded.Planes, new(91, "RefPlane", 12, [0, 0, 0], [1, 0, 0], Pinned: true)],
                Dimensions = [.. loaded.Dimensions, SyntheticFamily.Alignment(64, 0, (91, 0, -1), (1, 0, -1))],
            };
        // The centre and another plane at the origin, aligned without a lock, as pinned planes that nothing needs the alignment to
        // hold or as ordinary ones that only it keeps there.
        if (tie.StartsWith("centre pinned", StringComparison.Ordinal) || tie.StartsWith("centre unpinned", StringComparison.Ordinal))
        {
            bool pinned = tie.StartsWith("centre pinned", StringComparison.Ordinal);
            loaded = loaded with
            {
                Planes = [.. loaded.Planes.Select(plane => plane.ElementId == 1 ? plane with { Pinned = pinned } : plane),
                    new(91, "RefPlane", 12, [0, 0, 0], [1, 0, 0], Pinned: pinned)],
                Dimensions = [.. loaded.Dimensions, SyntheticFamily.Alignment(64, 0, (91, 0, -1), (1, 0, -1)) with { SegmentFlags = [0] }],
            };
        }
        bool face = tie.StartsWith("face", StringComparison.Ordinal);
        bool centre = tie.StartsWith("centre", StringComparison.Ordinal);
        // The width of the instance given by a master symbol instead of the instance, one of another family with "apart".
        bool master = tie.Contains("master", StringComparison.Ordinal);
        // An instance that no type shows: a symbol drawn in views, say.
        bool unshown = tie.EndsWith("unshown", StringComparison.Ordinal);
        // The tags 1 and 2 of the planes of a symbol name its centre and its right side.
        int tag = centre ? 1 : Plane;
        bool atOrigin = tie.StartsWith("named at origin", StringComparison.Ordinal);
        double at = tie == "face beside" ? 1.2 : centre || atOrigin || tie == "provisional" ? 0 : 1.5;
        if (atOrigin)
        {
            // Translate the loaded leaf, compensating in the placement so the saved geometry stays the same.
            double[] Shift(double[] p) => [p[0] - 1.5, p[1], p[2]];
            loaded = loaded with
            {
                Planes = [.. loaded.Planes.Select(p => p with { Origin = Shift(p.Origin) })],
                Lines = [.. loaded.Lines.Select(l => l with { Start = Shift(l.Start), End = Shift(l.End) })],
            };
        }
        if (sketch != null)
            loaded = loaded with
            {
                Lines = [.. loaded.Lines, new FamilySketchLine(Line, Sketch, true, [0.5, 0, 0], [0.5, 1, 0])],
                SketchPlanes = new Dictionary<int, FamilySketchPlane> { [Sketch] = sketch },
            };
        double[][] basis = turned ? [[-1, 0, 0], [0, -1, 0], [0, 0, 1]] : Identity;
        double[] origin = [sketch != null ? 1 : turned ? 3 : 1.5 - at, 0, 2];
        var byNumber = new Dictionary<int, long> { [Plane] = Numbered };
        var none = new Dictionary<int, long>();
        var symbol = new FamilySymbolRecord(SymbolId, 999, [], sketch == null && !face
            ? new Dictionary<int, FamilyLocalPlane> { [tag] = new([at, 0, 0], [1, 0, 0]) }
            : new Dictionary<int, FamilyLocalPlane>())
        {
            Faces = face
                ? new Dictionary<int, FamilyLocalPlane> { [Face] = new([at, 0, 0], [1, 0, 0]) }
                : new Dictionary<int, FamilyLocalPlane>(),
            Lines = sketch == null
                ? new Dictionary<int, FamilyLocalLine>()
                : new Dictionary<int, FamilyLocalLine> { [Plane] = new([0.5, 0, 0], [0, 1, 0]) },
            PlaneNumbers = numbered && !asLine && sketch == null ? byNumber : none,
            LineNumbers = asLine || sketch != null ? byNumber : none,
        };
        var host = leaf with
        {
            Instances = [new FamilyInstanceRecord(Instance, SymbolId, master ? MasterId : SymbolId, origin, basis, -1, Shown: !unshown)],
            Symbols = master ? [symbol, new FamilySymbolRecord(MasterId, tie.Contains("apart", StringComparison.Ordinal) ? 998 : 999,
                [new FamilyAssociation(MasterId, RadiusOfInstance, Radius)], new Dictionary<int, FamilyLocalPlane>())] : [symbol],
            Dimensions = [.. leaf.Dimensions, SyntheticFamily.Alignment(62, 0, (Right, 0, -1), (Instance, face ? Face : tag, -1))],
            Associations =
            [
                .. leaf.Associations,
                .. master ? Array.Empty<FamilyAssociation>() : [new FamilyAssociation(Instance, RadiusOfInstance, Radius)],
                .. tie == "centre chosen" ? [new FamilyAssociation(Instance, -1, Chooser)] : Array.Empty<FamilyAssociation>(),
                .. hidden || types.Any(type => type.Parameters.Any(p => p.Id == Shows && Equals(p.Value, 0))) && !unshown
                    ? [new FamilyAssociation(Instance, (long)BuiltInParameter.IS_VISIBLE_PARAM, Shows)] : Array.Empty<FamilyAssociation>(),
            ],
        };
        if (tie == "level unshown")
        {
            loaded = loaded with { Numbered = new Dictionary<long, int> { [Numbered] = 7 } };
            host = host with
            {
                Dimensions = leaf.Dimensions,
                Extrusions = [leaf.Extrusions[0] with { PlaneHost = new(Instance, 7, -1) }],
                Symbols = [symbol with
                {
                    Planes = new Dictionary<int, FamilyLocalPlane> { [7] = new([0, 0, 0], [0, 0, 1]) },
                    PlaneNumbers = new Dictionary<int, long> { [7] = Numbered },
                }],
            };
        }
        if (tie.StartsWith("face and plane", StringComparison.Ordinal))
        {
            // Width fixes the spacing, not the location of either plane along Y.
            var spacing = SyntheticFamily.Linear(64, 1, 8, [(91, 0, -1), (92, 0, -1)], [0], [Width], [3]);
            if (tie.EndsWith("reversed", StringComparison.Ordinal))
                spacing = spacing with { Axis = [0, -1, 0], References = [.. spacing.References.Reverse()] };
            loaded = loaded with
            {
                Planes = [.. loaded.Planes, new(91, "RefPlane", 12, [0, -2.5, 0], [0, 1, 0]),
                    new(92, "RefPlane", 12, [0, 0.5, 0], [0, 1, 0])],
                Dimensions = [.. loaded.Dimensions, spacing],
                Numbered = new Dictionary<long, int> { [Numbered] = 92 },
            };
            host = host with
            {
                Symbols = [symbol with { Planes = new Dictionary<int, FamilyLocalPlane> { [Plane] = new([0, 0.5, 0], [0, 1, 0]) } }],
                Dimensions = [.. host.Dimensions, SyntheticFamily.Alignment(63, 1, (6, 0, -1), (Instance, Plane, -1))],
            };
        }
        var (model, refusal) = FamilyModelBuilder.Build(loaded);
        Assert.Null(refusal);
        var (hostModel, hostRefusal) = FamilyModelBuilder.Build(leaf);
        Assert.Null(hostRefusal);
        var faces = FamilyExtrusionBuilder.Faces(Assert.Single(model!.Extrusions),
            [.. model.Variables.Select(variable => variable.Stored)], _ => 0);
        var placed = faces.ConvertAll(face =>
        {
            double[] Moved(double[] point) => [.. Enumerable.Range(0, 3).Select(row =>
                origin[row] + (hidden && row == 1 ? 1 : 0) + Enumerable.Range(0, 3).Sum(column => point[column] * basis[column][row]))];
            double[] normal = [.. Enumerable.Range(0, 3).Select(row =>
                Enumerable.Range(0, 3).Sum(column => face.Normal[column] * basis[column][row]))];
            var outer = face.OuterVertices!.Select(Moved).ToList();
            return new GeoFace(outer[0], normal) { OuterVertices = outer };
        });

        var info = new RevitFileInfo { FamilyOwnerId = 1, IsStandaloneFamily = true };
        var stored = new List<(int Id, List<GeoFace> Faces)>
        {
            (SyntheticFamily.Extrusion, FamilyExtrusionBuilder.Faces(Assert.Single(hostModel!.Extrusions),
                [.. hostModel.Variables.Select(variable => variable.Stored)], _ => 0)),
            (Instance, placed),
        };
        // With "gap" the reader holds no faces for the form of the loaded family, which then has a gap; with "unread" it holds
        // none though the loaded family says it has some. The loaded family is not computed in either case.
        bool gap = tie.Contains("gap", StringComparison.Ordinal);
        if (!gap && !tie.Contains("unread", StringComparison.Ordinal)) stored.Add((Form, faces));
        foreach (var (id, held) in stored)
        {
            var geometry = new GeometryData();
            geometry.Faces.AddRange(held);
            info.Elements.Add(new Element { Id = id, UniqueId = "x" + id, Geometry = geometry });
        }
        var rows = new Dictionary<long, FamilyFormulas.Row>
        {
            [Width] = new(Width, StorageType.Double, null, false, new(3)),
            [Height] = new(Height, StorageType.Double, null, false, new(2)),
        };
        var map = new Dictionary<long, long> { [RadiusOfInstance] = Width };
        if (tie.Contains("text", StringComparison.Ordinal))
        {
            const int Caption = 114, CaptionOfInstance = 558;
            if (tie.Contains("passed text", StringComparison.Ordinal))
                loaded = loaded with
                {
                    Symbols = [new FamilySymbolRecord(MasterId, 998, [new(MasterId, CaptionOfInstance, Caption)],
                        new Dictionary<int, FamilyLocalPlane>())],
                };
            map[CaptionOfInstance] = Caption;
            rows[Caption] = new(Caption, StorageType.String, null, false, new(Text: "a"));
            host = host with { Associations = [.. host.Associations, new(Instance, CaptionOfInstance, Caption)] };
            var text = new Parameter { Id = Caption, StorageType = StorageType.String, Value = "a" };
            types = [.. types.Select(type => type with { Parameters = [.. type.Parameters, text] })];
        }
        if (tie.StartsWith("idle number", StringComparison.Ordinal))
        {
            const int Idle = 115, IdleOfInstance = 559;
            loaded = loaded with { UsedParameters = tie.EndsWith("read", StringComparison.Ordinal) ? new HashSet<long> { Width, Height, Idle } : new HashSet<long> { Width, Height } };
            map[IdleOfInstance] = Idle;
            rows[Idle] = new(Idle, StorageType.Double, null, false, new(1));
            host = host with { Associations = [.. host.Associations, new(Instance, IdleOfInstance, IdleOfHost)] };
        }
        var nested = new NestedFamilyData(
            new LoadedFamily(999, 1, 5, map),
            new FamilyData
            {
                Elements = [new(Form, "ExtrusionElem", true, !gap, false, true, false)],
                ElementRecordsRead = !tie.EndsWith("read in part", StringComparison.Ordinal),
                Types = new(0, [new("loaded", [Number(Width, 3), Number(Height, 2)])]),
                Records = loaded,
            },
            new FamilyFormulas(null!, new WideBlockWalker.Walk(), rows, []));
        if (unshown) Assert.Contains(nested.Link.HostFamilyId, FamilyRecordReader.UnshownFamilies(host));
        var table = new RvtFamilyTypes(0, types);
        info.Family = new FamilyData
        {
            Elements =
            [
                new(SyntheticFamily.Extrusion, "ExtrusionElem", true, true, false, true, false),
                new(Instance, "FamilyInstance", true, true, false, true, hidden, DrawnInViewsOnly: unshown),
            ],
            Types = table, Records = FamilyNested.WithoutIdleTexts(host, unshown ? null : [nested], table, unshown ? [nested] : null),
            Nested = unshown ? null : [nested], Unshown = unshown ? [nested] : null,
        };
        return RvtDocument.FromInfo(info);
    }

    // The loaded family's document and the instance store the curved faces as the file cuts them, not as they are built.
    private static List<GeoFace> FileFaces(FamilyModel model, int style)
    {
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var faces = FamilyRevolutionBuilder.Faces(Assert.Single(model.Revolutions), positions, _ => 0,
            2 * FamilyRevolutionBuilder.Facets);
        foreach (var face in faces) face.RenderStyleId = style;
        return faces;
    }

    private static GeoFace Placed(GeoFace face)
    {
        List<double[]> Moved(List<double[]> ring) => [.. ring.Select(point => point.Zip(Origin, (p, o) => p + o).ToArray())];
        var outer = Moved(face.OuterVertices!);
        return new GeoFace(outer[0], face.Normal)
        {
            OuterVertices = outer,
            InnerVertices = face.InnerVertices?.Select(Moved).ToList(),
            RenderStyleId = face.RenderStyleId,
        };
    }

    /// <summary>The cylinder of radius 1 and height 2 as a loaded family of one type, shown and given its material by parameters
    /// when asked.</summary>
    internal static FamilyRecords Cylinder(bool visibility = false, bool material = false)
    {
        var records = SyntheticRevolution.Cylinder();
        var associations = new List<FamilyAssociation>(records.Associations);
        if (visibility) associations.Add(new(Form, (long)BuiltInParameter.IS_VISIBLE_PARAM, Shows));
        if (material) associations.Add(new(Form, (long)BuiltInParameter.MATERIAL_ID_PARAM, Finish));
        return records with { Revolutions = [records.Revolutions![0] with { Id = Form }], Associations = [.. associations] };
    }

    /// <summary>The sweep of a rounded profile along a path in the shape of the letter pi, 2 wide and 2 high, as a loaded family.</summary>
    internal static FamilyRecords Sweep()
    {
        var records = SyntheticSweep.Pi();
        return records with { Sweeps = [records.Sweeps![0] with { Id = Form }] };
    }

    private static Parameter Number(long id, double value) => new() { Id = (int)id, StorageType = StorageType.Double, Value = value };

    private static Parameter Whole(long id, int value) => new() { Id = (int)id, StorageType = StorageType.Integer, Value = value };

    private static Parameter Key(long id, int value) => new() { Id = (int)id, StorageType = StorageType.ElementId, Value = value };

    internal static RvtFamilyType Type(double radius, int shows = 1, int finish = Concrete, double width = 3) =>
        new($"{radius} {shows} {finish} {width}",
            [Number(Width, width), Number(Height, 2), Number(Radius, radius), Whole(Shows, shows), Key(Finish, finish)]);

    // The loaded family's top edge is a quarter of an ellipse: the host holds the instance, which its saved type resizes, as faces
    // of that ellipse cut into pieces, with no exact surface; a face between the same two rims that is straight is a cone.
    // The file says of its patches that they are curved.
    private static RvtDocument ResizedEllipse(int pieces, bool curved = true, bool atSavedRadius = false,
        bool tallProfile = false, bool splitGenerators = false, bool narrowProfile = false, bool splitFacet = false)
    {
        double radius = atSavedRadius ? 2 : 3;
        double topRadius = narrowProfile ? 0.05 : tallProfile ? 0.3 : 0.5;
        double topHeight = tallProfile || narrowProfile ? 0.5 : 0.3;
        var loaded = SyntheticRevolution.Ellipsed(across: topRadius, along: topHeight, inward: narrowProfile);
        loaded = loaded with { Revolutions = [loaded.Revolutions![0] with { Id = Form }] };
        var document = Host(loaded, null, 2, [Number(102, topRadius), Number(103, topHeight)], [Type(radius), Type(radius: 2.5)]);
        var (model, _) = FamilyModelBuilder.Build(loaded);
        var revolution = Assert.Single(model!.Revolutions);
        var cut = revolution with
        {
            Arcs = [.. revolution.Arcs!.Select(loop => (IReadOnlyList<FamilyArcSegment?>)[.. loop.Select(arc => arc is { } one
                ? one with { Facets = pieces } : (FamilyArcSegment?)null)])],
        };
        var positions = FamilySolver.Solve(model, new Dictionary<long, double>
            { [Width] = radius, [Height] = 2, [102] = topRadius, [103] = topHeight }).Positions!;
        var geometry = document.GetElement(Instance)!.Geometry!;
        geometry.Faces.Clear();
        var keys = new List<FamilyFaceKey>();
        var faces = FamilyRevolutionBuilder.Faces(cut, positions, key => { keys.Add(key); return 0; });
        int axis = revolution.Axis, normal = revolution.Normal, across = 3 - axis - normal;
        double[] centre = new double[3];
        (centre[across], centre[normal]) = (positions[revolution.AxisPosition], positions[revolution.PlanePosition]);
        double[] Along(int i) => [.. Enumerable.Range(0, 3).Select(c => c == i ? 1.0 : 0)];
        var round = ExactSurface.Cylinder([.. centre.Select((c, i) => c + Origin[i])], Along(across), Along(normal), Along(axis), radius);
        // Side 1 of the profile is the straight side, a cylinder the file stores with its surface; side 2 is the ellipse.
        foreach (var (face, key) in faces.Zip(keys))
        {
            var placed = Placed(face);
            if (key is { Kind: FamilyFaceKind.Side, Segment: 1 }) placed.Surface = round;
            placed.CurvedSurface = curved && key is { Kind: FamilyFaceKind.Side, Segment: 1 or 2 };
            if (splitGenerators && key is { Kind: FamilyFaceKind.Side, Segment: 2 })
            {
                var ring = placed.OuterVertices!;
                for (int i = ring.Count - 1; i >= 0; i--)
                {
                    var (a, b) = (ring[i], ring[(i + 1) % ring.Count]);
                    if (Math.Abs(a[axis] - b[axis]) < 1e-9) continue; // An edge of a rim, not a generator.
                    var (low, high) = a[axis] < b[axis] ? (a, b) : (b, a);
                    ring.Insert(i + 1, [.. low.Zip(high, (p, q) => p + (q - p) * (1.25e-6 / topHeight))]);
                }
            }
            if (splitFacet && key is { Kind: FamilyFaceKind.Side, Segment: 2 })
            {
                var ring = placed.OuterVertices!;
                var low = ring.Where(p => p[axis] < Origin[axis] + 2).ToArray();
                var high = ring.Where(p => p[axis] >= Origin[axis] + 2).ToArray();
                Assert.Equal(2, low.Length);
                Assert.Equal(2, high.Length);
                // At mid-height the trapezoid cuts a chord. Pick the point on it at the ellipse radius.
                double[] Midpoint(double[] a, double[] b) => [.. a.Zip(b, (p, q) => (p + q) / 2)];
                var mid = Midpoint(Midpoint(low[0], low[1]), Midpoint(high[0], high[1]));
                double midRadius = double.Hypot(mid[across] - Origin[across], mid[normal] - Origin[normal]);
                double ellipseRadius = radius - topRadius * Math.Cos(Math.PI / 6);
                double step = Math.Sqrt(ellipseRadius * ellipseRadius - midRadius * midRadius);
                double chord = double.Hypot(low[1][across] - low[0][across], low[1][normal] - low[0][normal]);
                Assert.InRange(step, 0, (radius - topRadius / 2) * Math.Sin(Math.PI / FamilyRevolutionBuilder.Facets));
                double[] point = [.. mid.Select((p, i) => p + step / chord * (low[1][i] - low[0][i]))];
                for (int i = 0; i < ring.Count; i++)
                {
                    var triangle = placed.Copy();
                    triangle.OuterVertices = [ring[i], ring[(i + 1) % ring.Count], point];
                    geometry.Faces.Add(triangle);
                }
            }
            else geometry.Faces.Add(placed);
        }
        if (atSavedRadius)
        {
            // The same loops in the loaded document and the host can match without a surface comparison.
            var stored = document.GetElement(Form)!.Geometry!.Faces;
            stored.Clear();
            stored.AddRange(faces);
        }
        return document;
    }

    [Theory]
    [InlineData(2, true, false)]
    [InlineData(4, true, false)]
    [InlineData(4, false, false)]
    [InlineData(2, true, true)]
    public void AnEllipseTheHostCutsInPiecesIsComputed(int pieces, bool curved, bool tallProfile)
    {
        var computed = ElementMeshes.ComputeFamilyType(ResizedEllipse(pieces, curved, tallProfile: tallProfile), 1, smooth: true);

        Assert.True(computed.Refusal == null, computed.Refusal?.Detail);
        double radial = tallProfile ? 0.3 : 0.5, axial = tallProfile ? 0.5 : 0.3;
        double x = Origin[0] + 2.5 - radial + radial * Math.Cos(Math.PI / 6), z = Origin[2] + 2 - axial / 2;
        Assert.Contains(Meshes(computed).SelectMany(mesh => mesh.Positions.Chunk(3)), point =>
            Math.Abs(point[0] - x) < 1e-6 && Math.Abs(point[1] - Origin[1]) < 1e-6 && Math.Abs(point[2] - z) < 1e-6);
    }

    // One piece has its corners on the two rims only: it is a cone as much as an ellipse, so the stored faces do not tell.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEllipseTheHostStoresAsOneStraightPieceIsRefused(bool tallProfile)
    {
        Assert.Equal("saved-state-mismatch", ElementMeshes.ComputeFamilyType(ResizedEllipse(1, tallProfile: tallProfile), 1).Refusal?.Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACornerOnAStraightGeneratorDoesNotProveAnEllipse(bool curved)
    {
        var computed = ElementMeshes.ComputeFamilyType(ResizedEllipse(1, curved, tallProfile: true, splitGenerators: true), 1);

        Assert.Equal("saved-state-mismatch", computed.Refusal?.Code);
    }

    [Theory]
    [InlineData(1, false, "saved-state-mismatch")]
    [InlineData(1, true, "saved-state-mismatch")]
    [InlineData(2, false, null)]
    public void ACornerInsideAPlanarConeFacetDoesNotProveAnEllipse(int pieces, bool splitFacet, string? refusal)
    {
        var document = ResizedEllipse(pieces, narrowProfile: true, splitFacet: splitFacet);
        var computed = ElementMeshes.ComputeFamilyType(document, 1, smooth: true);

        Assert.Equal(refusal, computed.Refusal?.Code);
        if (refusal != null) return;
        double x = Origin[0] + 2.5 - 0.05 * Math.Cos(Math.PI / 6);
        Assert.Contains(Meshes(computed).SelectMany(mesh => mesh.Positions.Chunk(3)), point =>
            Math.Abs(point[0] - x) < 1e-6 && Math.Abs(point[1] - Origin[1]) < 1e-6 && Math.Abs(point[2] - Origin[2] - 1.75) < 1e-6);
    }

    [Theory]
    [InlineData(1, "saved-state-mismatch")]
    [InlineData(2, null)]
    public void MatchingStoredEllipseLoopsStillNeedEvidenceOfCurvature(int pieces, string? refusal)
    {
        var computed = ElementMeshes.ComputeFamilyType(ResizedEllipse(pieces, atSavedRadius: true), 1);

        Assert.Equal(refusal, computed.Refusal?.Code);
    }

    /// <summary>The door leaf with an instance of the loaded family at <see cref="Origin"/>, whose radius (the width of a sweep),
    /// visibility and material its parameters give; the file stores the first type.</summary>
    internal static RvtDocument Host(FamilyRecords loaded, params RvtFamilyType[] types) => Host(loaded, own: null, types);

    /// <summary>As <see cref="Host(FamilyRecords, RvtFamilyType[])"/>, or, with <paramref name="own"/>, with the material the
    /// loaded family's own type gives, which the host does not.</summary>
    private static RvtDocument Host(FamilyRecords loaded, int? own, params RvtFamilyType[] types) => Host(loaded, own, null, null, types);

    // ownWidth is the width the loaded family's own type gives (the sweep and the cylinder have theirs); extra, its other parameters.
    private static RvtDocument Host(FamilyRecords loaded, int? own, double? ownWidth, Parameter[]? extra, RvtFamilyType[] types)
    {
        var (nestedModel, refusal) = FamilyModelBuilder.Build(loaded);
        Assert.Null(refusal);
        var leaf = SyntheticFamily.Leaf();
        var host = leaf with
        {
            Instances = [new FamilyInstanceRecord(Instance, SymbolId, SymbolId, Origin, Identity, -1, Shown: true)],
            Symbols = [new FamilySymbolRecord(SymbolId, 999, [], new Dictionary<int, FamilyLocalPlane>())],
            Associations =
            [
                .. leaf.Associations, new(Instance, RadiusOfInstance, Radius), new(Instance, ShowsOfInstance, Shows),
                .. own == null ? [new FamilyAssociation(Instance, FinishOfInstance, Finish)] : Array.Empty<FamilyAssociation>(),
            ],
        };
        var (model, hostRefusal) = FamilyModelBuilder.Build(host);
        Assert.Null(hostRefusal);
        var positions = model!.Variables.Select(variable => variable.Stored).ToArray();
        var extrusion = Assert.Single(model.Extrusions);
        bool painted = loaded.Associations.Any(association => association.FamilyParameterId == Finish);
        bool swept = nestedModel!.Sweeps.Count > 0;
        int finish = own ?? Concrete;
        List<GeoFace> Stored(int style) => swept
            ? FamilySweepBuilder.Faces(nestedModel.Sweeps[0], [.. nestedModel.Variables.Select(variable => variable.Stored)], 0)
            : FileFaces(nestedModel, painted ? style : 0);
        var faces = Stored(finish);
        // The loaded family's own parameters 100, 101 and 105: the radius and the height of the cylinder, or the width, height
        // and depth of the sweep.
        const long Depth = 105;
        double first = ownWidth ?? (swept ? 2 : 1);

        var info = new RevitFileInfo { FamilyOwnerId = 1, IsStandaloneFamily = true };
        info.Elements.Add(new Element { Id = Concrete, Name = "Concrete", CategoryId = (int)BuiltInCategory.OST_Materials });
        info.Elements.Add(new Element { Id = Steel, Name = "Steel", CategoryId = (int)BuiltInCategory.OST_Materials });
        foreach (var (id, held) in new[]
                 {
                     (extrusion.ElementId, FamilyExtrusionBuilder.Faces(extrusion, positions, _ => 0)),
                     (Instance, Stored(Concrete).ConvertAll(Placed)), (Form, faces),
                 })
        {
            var geometry = new GeometryData();
            geometry.Faces.AddRange(held);
            info.Elements.Add(new Element { Id = id, UniqueId = "x" + id, Geometry = geometry });
        }
        var rows = new Dictionary<long, FamilyFormulas.Row>
        {
            [Width] = new(Width, StorageType.Double, null, false, new(first)),
            [Height] = new(Height, StorageType.Double, null, false, new(2)),
            [Depth] = new(Depth, StorageType.Double, null, false, new(0.2)),
            [Shows] = new(Shows, StorageType.Integer, null, false, new(1)),
            [Finish] = new(Finish, StorageType.ElementId, null, false, new(finish)),
        };
        foreach (var other in extra ?? []) rows[other.Id] = new(other.Id, StorageType.Double, null, false, new((double)other.Value!));
        var nested = new NestedFamilyData(
            new LoadedFamily(999, 1, 5, new Dictionary<long, long>
            {
                [RadiusOfInstance] = Width, [ShowsOfInstance] = Shows, [FinishOfInstance] = Finish,
            }),
            new FamilyData
            {
                Elements = [new(Form, swept ? "SweepElem" : "RevolutionElem", true, true, false, true, false)],
                ElementRecordsRead = true,
                Types = new(0, [new("loaded",
                    [Number(Width, first), Number(Height, 2), Number(Depth, 0.2), Whole(Shows, 1), Key(Finish, finish), .. extra ?? []])]),
                Records = loaded,
            },
            new FamilyFormulas(null!, null!, rows, []));
        info.Family = new FamilyData
        {
            Elements =
            [
                new(extrusion.ElementId, "ExtrusionElem", true, true, false, true, false),
                new(Instance, "FamilyInstance", true, true, false, true, false),
            ],
            Types = new(0, types), Records = host, Nested = [nested],
        };
        return RvtDocument.FromInfo(info);
    }

    /// <summary>The document with the materials of the faces of the instance held as those of their symbol.</summary>
    internal static RvtDocument OfSymbol(RvtDocument document)
    {
        foreach (var face in document.GetElement(Instance)!.Geometry!.Faces)
            (face.RenderStyleId, face.NestedRenderStyleId) = (null, face.RenderStyleId);
        return document;
    }

    private static IReadOnlyList<TriangleMesh> Meshes(RvtFamilyTypeMeshes computed) =>
        Assert.Single(computed.Elements!, element => element.ElementId == Instance).Meshes;

    /// <summary>How far the meshes reach from the axis of the instance along X.</summary>
    private static double Reach(IReadOnlyList<TriangleMesh> meshes) =>
        meshes.SelectMany(mesh => mesh.Positions.Where((_, index) => index % 3 == 0)).Max() - Origin[0];
}
