using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Writing;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>An instance of a loaded family that is not computed is taken as the file stores it, once that is the loaded family's
/// own stored shape placed where the instance stands, and serves the types that give the instance what the saved one does.</summary>
public class CarriedInstanceTests
{
    private const int Form = 7, Instance = 60, Symbol = 61;
    private const long Length = 100, Label = 101, Visible = 200, OfTheInstance = 4000, OfTheSymbol = 4001;
    private static readonly RvtFamilyRefusal Why = new("unsupported-construct", "nested family 5: forms that a parameter hides");

    // A turn by a quarter about z: x of the loaded family goes along y of the host.
    private static readonly double[][] Turn = [[0, 1, 0], [-1, 0, 0], [0, 0, 1]];

    private static GeoFace Square(double[] a, double[] b, double[] c, double[] d) => new(a, [0, 0, 1]) { OuterVertices = [a, b, c, d] };

    // The face the loaded family stores, placed at (x, 0, z).
    private static GeoFace Placed(double x = 2, double z = 1) => Square([x, 0, z], [x, 1, z], [x - 1, 1, z], [x - 1, 0, z]);

    private static CarriedInstance? Carry(IReadOnlyList<GeoFace> held, params RvtFamilyType[] types) =>
        CarryOf(held, new RvtFamilyTypes(0, types));

    private static CarriedInstance? CarryOf(IReadOnlyList<GeoFace> held, RvtFamilyTypes types, bool cutOrJoined = false, double[][]? basis = null,
        FamilyNested.CarriedMaterials? materials = null, Func<GeoFace, int>? materialOf = null)
    {
        var host = SyntheticFamily.Leaf() with
        {
            Associations = [new(Instance, OfTheInstance, Length), new(Instance, (long)BuiltInParameter.IS_VISIBLE_PARAM, Visible)],
            Symbols = [new FamilySymbolRecord(Symbol, 999, [new(Symbol, OfTheSymbol, Label)], new Dictionary<int, FamilyLocalPlane>())],
        };
        var placement = new FamilyPlacement(Instance, Symbol, Symbol, [0, 1, 2], basis ?? Turn, Visible);
        return FamilyNested.Carry(placement, host, types, held, Why, cutOrJoined, materials ?? FamilyNested.CarriedMaterials.None,
            materialOf ?? (_ => 0));
    }

    private static RvtFamilyType Type(double length, string label = "a", int visible = 1) => new("T",
    [
        new Parameter { Id = (int)Length, StorageType = StorageType.Double, Value = length },
        new Parameter { Id = (int)Label, StorageType = StorageType.String, Value = label },
        new Parameter { Id = (int)Visible, StorageType = StorageType.Integer, Value = visible },
    ]);

    // What shows or hides a computed instance is no parameter of the loaded family either: the host's types give the loaded family
    // only what the other associations of the instance and its symbols name.
    [Fact]
    public void TheVisibilityOfAComputedInstanceGivesTheLoadedFamilyNothing()
    {
        var shape = new NestedShape
        {
            Link = new(999, 1, 5, new Dictionary<long, long> { [OfTheInstance] = 1 }),
            Model = new FamilyModel([], [], []),
            Formulas = new FamilyFormulas(null!, null!, new Dictionary<long, FamilyFormulas.Row>(), []),
            TypeValues = new Dictionary<long, double>(),
        };
        var host = SyntheticFamily.Leaf() with
        {
            Associations = [new(Instance, OfTheInstance, Length), new(Instance, (long)BuiltInParameter.IS_VISIBLE_PARAM, Visible)],
            Symbols = [new FamilySymbolRecord(Symbol, 999, [], new Dictionary<int, FamilyLocalPlane>())],
        };
        var placement = new FamilyPlacement(Instance, Symbol, Symbol, [0, 1, 2], Turn, Visible);

        var (values, refusal) = FamilyNested.Values(shape, placement, host,
            new Dictionary<long, double> { [Length] = 3, [Visible] = 1 });

        Assert.Null(refusal);
        Assert.NotNull(values);
        // Another property of the instance that the loaded family has no parameter for is still not known.
        var other = host with { Associations = [new(Instance, OfTheSymbol, Length)] };
        Assert.Equal("unrecognized-reference", FamilyNested.Values(shape, placement, other,
            new Dictionary<long, double> { [Length] = 3, [Visible] = 1 }).Refusal?.Code);
    }

    // A material a parameter gives faces of a loaded family is not read, as in a family document: an instance is computed only
    // where that parameter gives none.
    [Theory]
    [InlineData(-1.0, null)]
    [InlineData(7.0, "unsupported-construct")]
    [InlineData(null, "unsupported-construct")]
    public void AnInstanceThatGivesFacesAMaterialIsRefused(double? material, string? code)
    {
        const long OfTheFaces = 300;
        var shape = new NestedShape
        {
            Link = new(999, 1, 5, new Dictionary<long, long>()),
            Model = new FamilyModel([], [], []) { FaceMaterialParameters = [OfTheFaces] },
            Formulas = new FamilyFormulas(null!, null!,
                material is double held ? new Dictionary<long, FamilyFormulas.Row> { [OfTheFaces] = new(OfTheFaces, StorageType.ElementId, null, false, new(held)) } : [], []),
            TypeValues = material is double saved ? new Dictionary<long, double> { [OfTheFaces] = saved } : [],
            Types = [material is double typed ? new Dictionary<long, double> { [OfTheFaces] = typed } : []],
            TypeNames = ["T"],
        };
        var host = SyntheticFamily.Leaf() with { Symbols = [new FamilySymbolRecord(Symbol, 999, [], new Dictionary<int, FamilyLocalPlane>())] };
        var placement = new FamilyPlacement(Instance, Symbol, Symbol, [0, 1, 2], Turn, null);

        Assert.Equal(code, FamilyNested.Values(shape, placement, host, new Dictionary<long, double>()).Refusal?.Code);
    }

    // A shared parameter is paired with itself for every loaded family, also one that has no such parameter.
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "unrecognized-reference")]
    public void AParameterPairedWithItselfIsKnownWhereTheLoadedFamilyHasIt(bool has, string? code)
    {
        var rows = new Dictionary<long, FamilyFormulas.Row>();
        if (has) rows[OfTheInstance] = new(OfTheInstance, StorageType.Double, null, false, new(1));
        var shape = new NestedShape
        {
            Link = new(999, 1, 5, new Dictionary<long, long> { [OfTheInstance] = OfTheInstance }),
            Model = new FamilyModel([], [], []),
            Formulas = new FamilyFormulas(null!, null!, rows, []),
            TypeValues = new Dictionary<long, double>(),
        };
        var host = SyntheticFamily.Leaf() with
        {
            Associations = [new(Instance, OfTheInstance, Length)],
            Symbols = [new FamilySymbolRecord(Symbol, 999, [], new Dictionary<int, FamilyLocalPlane>())],
        };
        var placement = new FamilyPlacement(Instance, Symbol, Symbol, [0, 1, 2], Turn, Visible);

        Assert.Equal(code, FamilyNested.Values(shape, placement, host, new Dictionary<long, double> { [Length] = 3 }).Refusal?.Code);
    }

    [Fact]
    public void AStoredInstanceThatIsItsFamilyPlacedIsTaken()
    {
        var held = Placed();

        var carried = Carry([held], Type(1), Type(2, visible: 0));

        Assert.NotNull(carried);
        Assert.Same(held, Assert.Single(carried.Faces));
        Assert.Equal(Why, carried.Why);
        // What shows the instance gives it nothing.
        Assert.True(carried.TakesTheSame(new Dictionary<long, double> { [Length] = 1, [Visible] = 0 }));
        Assert.False(carried.TakesTheSame(new Dictionary<long, double> { [Length] = 2, [Visible] = 1 }));
        Assert.False(carried.TakesTheSame(new Dictionary<long, double> { [Visible] = 1 }));
    }

    // A tessellated surface has slivers with all their points on one line: each is still a face.
    [Fact]
    public void AStoredInstanceWithSliversIsTaken() =>
        Assert.NotNull(Carry([new GeoFace([2, 0, 1], [0, 0, 0]) { OuterVertices = [[2, 0, 1], [2, 1, 1], [2, 1, 1]] }], Type(1)));

    // The file stores the shape of the instance: it is taken whatever the document of its loaded family stores, which is not read.
    [Fact]
    public void AStoredInstanceIsTakenWhateverItsFamilyStores()
    {
        var held = new List<GeoFace> { Placed(3), Placed(), new GeoFace([0, 0, 0], [0, 0, 1]) { OuterVertices = [[0, 0, 0], [1, 0, 0], [1, 1, 0]] } };

        Assert.Equal(held, Carry(held, Type(1))!.Faces);
    }

    [Fact]
    public void APaintedRegionOfAStoredFaceIsDrawnWithItsMaterial()
    {
        static List<double[]> Strip(double from, double to) => [[0, from, 1], [4, from, 1], [4, to, 1], [0, to, 1]];
        var face = new GeoFace([0, 0, 1], [0, 0, 1])
        {
            OuterVertices = Strip(0, 2), NestedRenderStyleId = 7, SurfaceRegions = [new(8, Strip(1, 2), []), new(7, Strip(0, 1), [])],
        };
        var carried = CarryOf([face], new RvtFamilyTypes(0, [Type(1)]), materialOf: FamilyTypeProgramTests.MaterialOf)!;

        Assert.Equal([7, 8], ElementMeshes.CarriedMeshes(carried, FamilyTypeProgramTests.MaterialOf, false).Meshes.Select(mesh => mesh.MaterialId).Order());
    }

    [Fact]
    public void AnInstanceWithNoStoredFaceIsNotTaken() => Assert.Null(Carry([], Type(1)));

    // What the host cuts or joins moves relative to the instance in another type, so the stored shape is not that of it there.
    [Fact]
    public void AnInstanceCutOrJoinedByTheHostIsNotTaken()
    {
        Assert.NotNull(CarryOf([Placed()], new RvtFamilyTypes(0, [Type(1)])));
        Assert.Null(CarryOf([Placed()], new RvtFamilyTypes(0, [Type(1)]), cutOrJoined: true));
    }

    // The file records a cut of the element itself: the voids of its own family cut it, and so may a void of the host, which the
    // record does not tell apart.
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    public void AnInstanceIsCutOrJoinedWhereItIsAMemberOrRecordsACut(bool member, bool cutStep, bool expected)
    {
        var facts = new FamilyElementFacts(Instance, "FamilyInstance", true, true, false, true, false, CombinationMember: member, CutByOwnStep: cutStep);

        Assert.Equal(expected, ElementMeshes.CutOrJoined(new FamilyData { Elements = [facts] }, Instance));
    }

    // An instance the facts do not name exactly once is not known to stand alone.
    [Fact]
    public void AnInstanceTheFactsDoNotNameOnceIsCutOrJoined()
    {
        var facts = new FamilyElementFacts(Instance, "FamilyInstance", true, true, false, true, false);

        Assert.True(ElementMeshes.CutOrJoined(new FamilyData { Elements = [] }, Instance));
        Assert.True(ElementMeshes.CutOrJoined(new FamilyData { Elements = [facts, facts] }, Instance));
    }

    // A plane of the instance that a relation of the host measures to stays where the file has it for the types that give the
    // instance what the saved one does; another type is refused whether or not it shows the instance.
    [Fact]
    public void APlaneOfACarriedInstanceIsHeldOnlyForTheTypesThatGiveItTheSavedNumbers()
    {
        var model = new FamilyModel([], [], []) { HeldPlanes = [new FamilyHeldPlane(Instance, [Length], "plane 1 of instance 60")] };
        var prepared = new FamilyPreparation(model, null, [], null) { SavedValues = new Dictionary<long, double> { [Length] = 1 } };

        Assert.Null(prepared.MovedPlane(new Dictionary<long, double> { [Length] = 1 }));
        Assert.Equal("plane 1 of instance 60", prepared.MovedPlane(new Dictionary<long, double> { [Length] = 2 })?.Detail);
        Assert.Equal("plane 1 of instance 60", prepared.MovedPlane(new Dictionary<long, double>())?.Detail);
    }

    // The stand of an instance is a rotation or a mirror, whatever a type does.
    [Fact]
    public void AnInstanceThatStandsInNoRotationIsNotTaken() =>
        Assert.Null(CarryOf([Placed()], new RvtFamilyTypes(0, [Type(1)]), basis: [[2, 0, 0], [0, 1, 0], [0, 0, 1]]));

    private static readonly double[][] Upright = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];

    // A stand that is the one the file stores needs no motion; a turn of it is the rotation between the two stands.
    [Fact]
    public void TheMotionBetweenTwoStandsIsTheRotationThatTakesTheOneToTheOther()
    {
        Assert.Empty(FamilyNested.RotationBetween(Turn, Turn)!);
        // Upright to a quarter turn about z: x goes to y, y to -x.
        double[] quarter = [0, -1, 0, 1, 0, 0, 0, 0, 1];
        Assert.Equal(quarter, FamilyNested.RotationBetween(Upright, [[0, 1, 0], [-1, 0, 0], [0, 0, 1]])!, new Near());
        // The same turn is the same motion from a stand that is a quarter turn already.
        Assert.Equal(quarter, FamilyNested.RotationBetween(Turn, [[-1, 0, 0], [0, -1, 0], [0, 0, 1]])!, new Near());
    }

    // The same mirror in both stands turns like the rotation it is turned by; a mirror in one only is no rigid motion.
    [Fact]
    public void TheMotionBetweenTwoStandsIsNoMirrorAndNoStretch()
    {
        double[][] mirrored = [[1, 0, 0], [0, 1, 0], [0, 0, -1]], mirroredTurn = [[0, 1, 0], [-1, 0, 0], [0, 0, -1]];

        Assert.NotNull(FamilyNested.RotationBetween(mirrored, mirroredTurn));
        Assert.Null(FamilyNested.RotationBetween(Upright, mirrored));
        Assert.Null(FamilyNested.RotationBetween(mirrored, Upright));
        Assert.Null(FamilyNested.RotationBetween(Upright, [[2, 0, 0], [0, 1, 0], [0, 0, 1]]));
        Assert.Null(FamilyNested.RotationBetween([[1, 0, 0], [0, 1, 0]], Upright));
    }

    private sealed class Near : IEqualityComparer<double>
    {
        public bool Equals(double a, double b) => Math.Abs(a - b) <= 1e-12;

        public int GetHashCode(double value) => 0;
    }

    // The shape of a turned instance is the stored one turned about the point the instance stands at, normals with it, and then moved.
    [Fact]
    public void ATurnedInstanceIsTheStoredShapeTurnedAboutItsOriginAndMoved()
    {
        double[] quarter = [0, -1, 0, 1, 0, 0, 0, 0, 1];
        var mesh = new TriangleMesh { Positions = [3, 1, 5, 4, 1, 5, 3, 2, 5], Normals = [0, 0, 1, 0, 0, 1, 1, 0, 0], Indices = [0, 1, 2], MaterialId = 7 };

        var moved = ElementMeshes.Moved(mesh, quarter, [2, 1, 0], [0.5, 0, 0]);

        // (3, 1, 5) is (1, 0, 5) from the origin (2, 1, 0): turned (0, 1, 5), at (2.5, 2, 5) once moved.
        Assert.Equal([2.5, 2, 5, 2.5, 3, 5, 1.5, 2, 5], moved.Positions, new Near());
        Assert.Equal([0, 0, 1, 0, 0, 1, 0, 1, 0], moved.Normals, new Near());
        Assert.Equal(7, moved.MaterialId);
        Assert.Equal([0, 1, 2], moved.Indices);
        // No turn is the move alone, with the normals as they are.
        var shifted = ElementMeshes.Moved(mesh, [], [2, 1, 0], [0.5, 0, 0]);
        Assert.Equal([3.5, 1, 5, 4.5, 1, 5, 3.5, 2, 5], shifted.Positions, new Near());
        Assert.Same(mesh.Normals, shifted.Normals);
    }

    // Whatever the stand (a rotation or a mirror), the axis it turns about, the way and how far it turns, the stored shape turned by the
    // motion between the stands and moved is what the loaded family stands as in the stand of the type, at the point moved to.
    [Theory]
    [InlineData(0, false, 0.7)]
    [InlineData(1, false, -0.4)]
    [InlineData(2, true, 1.3)]
    [InlineData(1, true, -1.5)]
    [InlineData(2, false, 0.0)]
    [InlineData(0, true, 1e-12)]
    public void ATurnedStoredShapeIsTheLoadedFamilyStoodInTheNewStand(int axis, bool mirrored, double angle)
    {
        double[][] saved = mirrored ? [[0, 1, 0], [-1, 0, 0], [0, 0, -1]] : Turn;
        double[][] stood = FamilyBasisTurn.About(saved, (axis + 1) % 3, (axis + 2) % 3, angle);
        double[] origin = [3, -2, 5], shift = [0.5, 1.5, -0.25], newOrigin = [.. origin.Select((value, i) => value + shift[i])];
        List<double[]> local = [[0, 0, 0], [1, 0, 0], [1, 2, 0], [0, 1, 3]];
        var was = FamilyNested.Place(saved, origin, [0, 0, 1], local, null).OuterVertices!;
        var mesh = new TriangleMesh { Positions = [.. was.SelectMany(point => point)], Normals = [.. was.SelectMany(_ => saved[2])], Indices = [0, 1, 2] };

        var turn = FamilyNested.RotationBetween(saved, stood)!;
        var moved = ElementMeshes.Moved(mesh, turn, origin, shift);

        var expected = FamilyNested.Place(stood, newOrigin, [0, 0, 1], local, null).OuterVertices!;
        // Mirrored stands list the corners the other way round.
        var drawn = Enumerable.Range(0, 4).Select(i => moved.Positions[(3 * i)..(3 * i + 3)]).ToList();
        Assert.All(expected, corner => Assert.Contains(drawn, point => Enumerable.Range(0, 3).All(k => Math.Abs(point[k] - corner[k]) <= 1e-9)));
        // The normal of the face is the third axis of the new stand.
        for (int i = 0; i < 4; i++)
            Assert.Equal(stood[2], moved.Normals[(3 * i)..(3 * i + 3)], new Near());
    }

    // The faces come from the file: one that is no face leaves the instance untaken.
    [Theory]
    [InlineData("no corners")]
    [InlineData("a corner of two numbers")]
    [InlineData("a corner that is no number")]
    [InlineData("a normal of two numbers")]
    [InlineData("a hole with a corner of two numbers")]
    [InlineData("an empty hole")]
    public void AnInstanceWithABrokenFaceIsNotTaken(string broken)
    {
        double[][] square = [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]];
        var face = broken switch
        {
            "no corners" => new GeoFace([0, 0, 0], [0, 0, 1]) { OuterVertices = [] },
            "a corner of two numbers" => new GeoFace([0, 0, 0], [0, 0, 1]) { OuterVertices = [square[0], square[1], [1, 1]] },
            "a corner that is no number" => new GeoFace([0, 0, 0], [0, 0, 1]) { OuterVertices = [square[0], square[1], [1, double.NaN, 0]] },
            "a normal of two numbers" => new GeoFace([0, 0, 0], [0, 0]) { OuterVertices = [.. square] },
            "an empty hole" => new GeoFace([0, 0, 0], [0, 0, 1]) { OuterVertices = [.. square], InnerVertices = [[]] },
            _ => new GeoFace([0, 0, 0], [0, 0, 1]) { OuterVertices = [.. square], InnerVertices = [[[0.5, 0.5]]] },
        };

        Assert.Null(Carry([Placed(), face], Type(1)));
    }

    // The types are compared by their numbers: a text that differs between them would go unseen.
    [Fact]
    public void AnInstanceGivenATextThatDiffersBetweenTheTypesIsNotTaken() =>
        Assert.Null(Carry([Placed()], Type(1), Type(1, "b")));

    // So would a parameter whose value is not read as a number, such as a built-in of a kind that is not established, or an
    // element that has no key.
    [Theory]
    [InlineData(StorageType.None)]
    [InlineData(StorageType.ElementId)]
    public void AnInstanceGivenAParameterThatHasNoNumberInATypeIsNotTaken(StorageType storage)
    {
        var unread = new RvtFamilyType("U", [.. Type(1).Parameters.Where(parameter => parameter.Id != Length),
            new Parameter { Id = (int)Length, StorageType = storage }]);

        Assert.Null(Carry([Placed()], unread));
        Assert.Null(Carry([Placed()], Type(1), unread));
        // Unless every type stores it the same, whatever it holds.
        Assert.NotNull(CarryOf([Placed()],
            new RvtFamilyTypes(0, [unread, unread]) { StoredAlike = new HashSet<long> { Length } }));
    }

    [Fact]
    public void TheParametersThatEveryTypeStoresAlikeAreTold()
    {
        static WideBlockWalker.Capture Slot(long integer = 0, double real = 0, string? text = null) =>
            new("slot", WideBlockWalker.CaptureKind.Integer, integer, real, text, true, -1, "", "");
        // The slots of a row: a text, a formula, a number, an element, the parameter, a whole number, and two flags.
        static LoadedFamilyParameterWriter.NamedValue Row(long id, double real = 0, string text = "", long element = -1, long whole = 0) =>
            new([Slot(text: text), Slot(), Slot(real: real), Slot(element), Slot(id), Slot(whole), Slot(), Slot()]);
        static FamilyTypeTable.StoredType Stored(params LoadedFamilyParameterWriter.NamedValue[] rows) =>
            new("T", new LoadedFamilyParameterWriter.FamilyStore(0, rows));

        var alike = FamilyRecordReader.StoredAlike(
        [
            Stored(Row(-1, 0.5), Row(2, 1), Row(3, text: "a"), Row(4, element: 8), Row(5, whole: 1)),
            Stored(Row(-1, 0.5), Row(2, 2), Row(3, text: "b"), Row(4, element: 9), Row(5, whole: 2), Row(6)),
        ]);

        Assert.Equal([-1], alike);
    }

    // A number of a built-in parameter is read where Revit is known to give the parameter a number; any other kind that is not
    // established, a text or a switch among them, is still not read.
    [Theory]
    [InlineData(BuiltInParameter.FAMILY_WIDTH_PARAM, StorageType.Double)]
    [InlineData(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM, StorageType.ElementId)]
    [InlineData(BuiltInParameter.RBS_CABLETRAY_THICKNESS, StorageType.Double)]
    [InlineData(BuiltInParameter.RBS_FAMILY_CONTENT_TAKEOFF_LENGTH, StorageType.Double)]
    [InlineData(BuiltInParameter.TRUSS_LENGTH, StorageType.Double)]
    [InlineData(BuiltInParameter.RBS_ELEC_PANEL_SUPPLY_FROM_PARAM, StorageType.None)]
    [InlineData((BuiltInParameter)(-1), StorageType.None)]
    public void ABuiltInParameterOfATypeIsReadAsTheKindItIsKnownToHave(BuiltInParameter parameter, StorageType kind) =>
        Assert.Equal(kind, FamilyRecordReader.BuiltInKind((int)parameter));

    // The unit of a number is that of the quantity Revit is known to measure with it, not of the words of its name: an arrow width that
    // is an angle, a perimeter that is an area to a length.
    [Theory]
    [InlineData(BuiltInParameter.FAMILY_WIDTH_PARAM, null, "mm")]
    [InlineData(BuiltInParameter.RBS_CABLETRAY_THICKNESS, "autodesk.spec.aec.electrical:cableTraySize", "mm")]
    [InlineData(BuiltInParameter.LEADER_ARROW_WIDTH, "autodesk.spec.aec:angle", "\u00B0")]
    [InlineData(BuiltInParameter.STRUCTURAL_SECTION_COMMON_PERIMETER, "autodesk.spec.aec.structural:surfaceAreaPerUnitLength", "m\u00B2/m")]
    public void ABuiltInNumberHasTheUnitOfItsQuantity(BuiltInParameter parameter, string? spec, string symbol)
    {
        var units = FamilyRecordReader.BuiltInUnits((int)parameter);

        Assert.Equal((spec, symbol), (units?.SpecType, units?.Symbol));
    }

    [Fact]
    public void ANumberThatDiffersOnlyByRoundingIsStoredAlike()
    {
        static LoadedFamilyParameterWriter.NamedValue Row(long id, double real) => new(
        [
            new("slot", WideBlockWalker.CaptureKind.Integer, 0, 0, "", true, -1, "", ""),
            new("slot", WideBlockWalker.CaptureKind.Integer, 0, 0, null, true, -1, "", ""),
            new("slot", WideBlockWalker.CaptureKind.Integer, 0, real, null, true, -1, "", ""),
            new("slot", WideBlockWalker.CaptureKind.Integer, -1, 0, null, true, -1, "", ""),
            new("slot", WideBlockWalker.CaptureKind.Integer, id, 0, null, true, -1, "", ""),
            new("slot", WideBlockWalker.CaptureKind.Integer, 0, 0, null, true, -1, "", ""),
            new("slot", WideBlockWalker.CaptureKind.Integer, 0, 0, null, true, -1, "", ""),
            new("slot", WideBlockWalker.CaptureKind.Integer, 0, 0, null, true, -1, "", ""),
        ]);
        static FamilyTypeTable.StoredType Stored(params LoadedFamilyParameterWriter.NamedValue[] rows) =>
            new("T", new LoadedFamilyParameterWriter.FamilyStore(0, rows));

        // A formula gives 1: 0.1 + 0.2 in one type and 0.3 written in another; 2: two lengths a millionth of a foot apart.
        var alike = FamilyRecordReader.StoredAlike([Stored(Row(1, 0.1 + 0.2), Row(2, 1)), Stored(Row(1, 0.3), Row(2, 1.000001))]);

        Assert.Equal([1], alike);
    }

    // A family record names the element standing for the face when its one reference type is that of a face.
    [Theory]
    [InlineData(7, 1, true, 1234L)]
    [InlineData(1, 1, true, null)]
    [InlineData(7, 2, true, null)]
    [InlineData(7, 1, false, null)]
    public void TheFormStandingForTheFaceIsReadFromTheFamilyRecord(int referenceType, int references, bool elementReference, long? named)
    {
        static WideBlockWalker.Capture Read(string key, long value, int queue = -1, int position = -1) =>
            new(key, WideBlockWalker.CaptureKind.Integer, value, 0, null, queue < 0, queue, "", "", QueuePosition: position);
        WideBlockWalker.Capture[] captures =
        [
            Read("all:Family.m_refTypeIds#", 1), Read("all:Family.m_refTypeIds@0", referenceType),
            Read("all:Family.m_refs#", references), Read("all:Family.m_refs@0", 40, position: 3),
            Read("FamilyElemRef.m_elemId", 999, queue: 2), Read("FamilyElemRef.m_elemId", 1234, queue: 3),
        ];

        Assert.Equal(named, FamilyRecordReader.FaceHost(captures, tag => elementReference && tag == 40));
    }

    // What a loaded family reads of a parameter only as the material of the forms it draws.
    private const long Finish = 300, Other = 301;

    private static FamilyRecords Inside(params FamilyAssociation[] associations) =>
        SyntheticFamily.Leaf() with { Associations = associations, UsedParameters = new HashSet<long>() };

    private static FamilyAssociation Paints(int form, long parameter = Finish) => new(form, (long)BuiltInParameter.MATERIAL_ID_PARAM, parameter);

    private static FamilyNested.CarriedMaterials MaterialsOf(FamilyRecords inside, int[]? drawn = null, FamilyRecords? host = null,
        Func<long, IReadOnlySet<long>?>? calculates = null, params (long Property, long Own)[] link)
    {
        host ??= SyntheticFamily.Leaf() with
        {
            Associations = [new(Instance, OfTheInstance, Length)],
            Symbols = [new FamilySymbolRecord(Symbol, 999, [], new Dictionary<int, FamilyLocalPlane>())],
        };
        var placement = new FamilyPlacement(Instance, Symbol, Symbol, [0, 1, 2], Turn, Visible);
        return FamilyNested.MaterialsOf(inside, calculates ?? (_ => new HashSet<long>()),
            (link.Length == 0 ? [(OfTheInstance, Finish)] : link).ToDictionary(pair => pair.Property, pair => pair.Own),
            drawn ?? [Form], placement, host);
    }

    [Fact]
    public void AParameterOnlyTheMaterialOfTheDrawnFormsReadsGivesThemTheirMaterial()
    {
        var materials = MaterialsOf(Inside(Paints(Form), Paints(Form + 1)), [Form, Form + 1]);

        Assert.Equal(Length, materials.Parameter);
        Assert.Equal([Length], materials.OnlyMaterial);
    }

    // The parameter is only a material of a form that is not drawn: it changes no face of the instance.
    [Fact]
    public void AParameterThatPaintsAFormThatIsNotDrawnChangesNoFace()
    {
        var materials = MaterialsOf(Inside(Paints(Form + 5)));

        Assert.Null(materials.Parameter);
        Assert.Equal([Length], materials.OnlyMaterial);
    }

    // Each way the loaded family may read the parameter for more than a material leaves it an input of the shape.
    [Theory]
    [InlineData("a record reads it")]
    [InlineData("a formula calculates a number that is read from it")]
    [InlineData("a formula calculates a material from it")]
    [InlineData("a formula of nothing known reads it")]
    [InlineData("another property of an element is given by it")]
    [InlineData("a family inside follows it")]
    [InlineData("the loaded family holds paint")]
    [InlineData("the host holds paint")]
    public void AParameterTheLoadedFamilyReadsForMoreThanAMaterialIsStillAnInput(string reads)
    {
        var inside = Inside(Paints(Form));
        var host = SyntheticFamily.Leaf() with
        {
            Associations = [new(Instance, OfTheInstance, Length)],
            Symbols = [new FamilySymbolRecord(Symbol, 999, [], new Dictionary<int, FamilyLocalPlane>())],
            HasPaint = reads == "the host holds paint",
        };
        Func<long, IReadOnlySet<long>?>? formula = null;
        switch (reads)
        {
            case "a record reads it": inside = inside with { UsedParameters = new HashSet<long> { Finish } }; break;
            case "a formula calculates a number that is read from it":
                inside = inside with { UsedParameters = new HashSet<long> { Other } };
                formula = _ => new HashSet<long> { Other };
                break;
            case "a formula calculates a material from it":
                inside = inside with { Associations = [.. inside.Associations, Paints(Form + 1, Other)] };
                formula = _ => new HashSet<long> { Other };
                break;
            case "a formula of nothing known reads it": formula = _ => null; break;
            case "another property of an element is given by it":
                inside = inside with { Associations = [.. inside.Associations, new(Form + 1, (long)BuiltInParameter.IS_VISIBLE_PARAM, Finish)] };
                break;
            case "a family inside follows it":
                inside = inside with { Symbols = [new FamilySymbolRecord(9, 5, [new(9, 4000, Finish)], new Dictionary<int, FamilyLocalPlane>())] };
                break;
            case "the loaded family holds paint": inside = inside with { HasPaint = true }; break;
        }

        var materials = MaterialsOf(inside, host: host, calculates: formula);

        Assert.Empty(materials.OnlyMaterial);
        Assert.Null(materials.Parameter);
    }

    // A parameter that nothing in the loaded family reads, nor what its formulas calculate from it, moves nothing: also where the
    // forms drawn take two materials, which leaves a parameter that gives one of them an input.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void AParameterTheLoadedFamilyDoesNothingWithIsNoInput(bool calculated, bool twoMaterials)
    {
        const long Idle = 302, Result = 303;
        var inside = twoMaterials ? Inside(Paints(Form), Paints(Form + 1, Other)) : Inside();

        var materials = MaterialsOf(inside, [Form, Form + 1], calculates: _ => calculated ? new HashSet<long> { Result } : new HashSet<long>(),
            link: [(OfTheInstance, Idle)]);

        Assert.Equal([Length], materials.OnlyMaterial);
        Assert.Null(materials.Parameter);
    }

    // A parameter of the host that gives the loaded family another number too is read for it.
    [Fact]
    public void AParameterThatAlsoGivesAnotherNumberIsStillAnInput()
    {
        var host = SyntheticFamily.Leaf() with
        {
            Associations = [new(Instance, OfTheInstance, Length), new(Instance, OfTheSymbol, Length)],
            Symbols = [new FamilySymbolRecord(Symbol, 999, [], new Dictionary<int, FamilyLocalPlane>())],
        };
        var inside = Inside(Paints(Form)) with { UsedParameters = new HashSet<long> { Other } };

        var materials = MaterialsOf(inside, host: host, link: [(OfTheInstance, Finish), (OfTheSymbol, Other)]);

        Assert.Empty(materials.OnlyMaterial);
    }

    // The faces of the instance are those of the forms drawn: every one has to take the same material, or none does.
    [Theory]
    [InlineData("one of two forms drawn takes it")]
    [InlineData("two forms take different ones")]
    [InlineData("nothing is drawn")]
    [InlineData("two parameters of the host give it")]
    public void AnInstanceWhoseFacesTakeTheMaterialInPartIsLeftAnInput(string case_)
    {
        var inside = Inside(Paints(Form), Paints(Form + 1, Other));
        int[] drawn = [Form, Form + 1];
        var host = SyntheticFamily.Leaf() with
        {
            Associations = [new(Instance, OfTheInstance, Length)],
            Symbols = [new FamilySymbolRecord(Symbol, 999, [], new Dictionary<int, FamilyLocalPlane>())],
        };
        switch (case_)
        {
            case "one of two forms drawn takes it": inside = Inside(Paints(Form)); break;
            case "nothing is drawn": drawn = []; break;
            case "two parameters of the host give it":
                inside = Inside(Paints(Form));
                drawn = [Form];
                host = host with { Associations = [.. host.Associations, new(Instance, OfTheSymbol, Other)] };
                break;
        }

        var materials = MaterialsOf(inside, drawn, host, link: [(OfTheInstance, Finish), (OfTheSymbol, case_ == "two parameters of the host give it" ? Finish : Other)]);

        Assert.Empty(materials.OnlyMaterial);
        Assert.Null(materials.Parameter);
    }

    // A shared parameter is paired with itself for every loaded family: one the loaded family has not is bound to nothing
    // there. Nor does a family whose records are not all read show what reads a parameter.
    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, true)]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(true, false, true, false)]
    public void OnlyABoundParameterOfAFamilyReadWholeIsNoInput(bool has, bool read, bool painted, bool noInput)
    {
        var materials = LoadedMaterialsOf(painted ? Inside(Paints(Form, OfTheInstance), Paints(Form + 1, OfTheInstance)) : Inside(),
            read: read, shared: has);
        var carried = CarryOf([Painted(7)], new RvtFamilyTypes(0, [Type(7), Type(8)]), materials: materials, materialOf: Style)!;

        Assert.Equal(noInput, materials.OnlyMaterial.Contains(Length));
        Assert.Equal(noInput, carried.TakesTheSame(new Dictionary<long, double> { [Length] = 8 }));
    }

    // With <paramref name="shared"/> the parameter given is a shared one, which the loaded family has or has not.
    private static FamilyNested.CarriedMaterials LoadedMaterialsOf(FamilyRecords inside, FamilyRecords? host = null,
        bool typed = true, bool hiddenForm = true, string? visibilitySource = null, bool read = true, bool? shared = null)
    {
        host ??= SyntheticFamily.Leaf() with
        {
            Associations = [new(Instance, OfTheInstance, Length)],
            Symbols = [new FamilySymbolRecord(Symbol, 999, [], new Dictionary<int, FamilyLocalPlane>())],
        };
        RvtFamilyType TypeWithVisibility(string name, int value) => new(name,
            [new Parameter { Id = (int)Other, StorageType = StorageType.Integer, Value = value }]);
        var info = new RevitFileInfo { Elements = [new Element { Id = Form }, new Element { Id = Form + 1 }, new Element { Id = Form + 5 }] };
        var data = new FamilyData
        {
            Records = inside,
            ElementRecordsRead = read,
            Types = new RvtFamilyTypes(0, typed ? [TypeWithVisibility("Saved", 0), TypeWithVisibility("Other", 1)] : [TypeWithVisibility("Saved", 0)]),
            Elements =
            [
                new(Form, "ExtrusionElem", true, true, false, true, false),
                new(Form + 1, "ExtrusionElem", true, true, false, hiddenForm, true),
                new(Form + 5, "RefPlane", false, false, false, true, false),
            ],
        };
        var rows = new Dictionary<long, FamilyFormulas.Row>
        {
            [Other] = new(Other, StorageType.Integer, visibilitySource == "formula" ? 1 : null, visibilitySource == "reporting", new(0))
                { Instance = visibilitySource == "instance" },
        };
        if (shared == true) rows[OfTheInstance] = new(OfTheInstance, StorageType.ElementId, null, false, new(0));
        var formulas = new FamilyFormulas(null!, new WideBlockWalker.Walk(), rows, []);
        var nested = new NestedFamilyData(new LoadedFamily(999, 1, 5,
            new Dictionary<long, long> { [OfTheInstance] = shared == null ? Finish : OfTheInstance, [OfTheSymbol] = Other }), data, formulas);
        return FamilyNested.MaterialsOf(nested, info, new FamilyPlacement(Instance, Symbol, Symbol, [0, 1, 2], Turn, Visible), host);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ForAFamilyOfSeveralTypesThatShowsAFormByAParameterTheDrawnFormsAreNotKnown(bool typed, bool shows)
    {
        var inside = Inside(Paints(Form), shows ? new FamilyAssociation(Form + 1, (long)BuiltInParameter.IS_VISIBLE_PARAM, Other) : Paints(Form + 5, Finish));

        var materials = LoadedMaterialsOf(inside, typed: typed, hiddenForm: shows);

        Assert.Equal(typed && shows, materials.OnlyMaterial.Count == 0);
    }

    [Fact]
    public void AHostVisibilityOverridePreventsRepaintingUnidentifiedStoredFaces()
    {
        var inside = Inside(Paints(Form), new(Form + 1, (long)BuiltInParameter.IS_VISIBLE_PARAM, Other));
        var host = SyntheticFamily.Leaf() with
        {
            Associations = [new(Instance, OfTheInstance, Length), new(Instance, OfTheSymbol, Label)],
            Symbols = [new FamilySymbolRecord(Symbol, 999, [], new Dictionary<int, FamilyLocalPlane>())],
        };
        // Only the painted form is visible in the loaded document. The host can show the other form of the same type.
        var materials = LoadedMaterialsOf(inside, host, typed: false);

        Assert.Null(materials.Parameter);
        Assert.DoesNotContain(Length, materials.OnlyMaterial);
    }

    [Theory]
    [InlineData(0L, null, true)]
    [InlineData(1L, null, false)]
    [InlineData(null, null, false)]
    [InlineData(0L, "instance", false)]
    [InlineData(0L, "formula", false)]
    [InlineData(0L, "reporting", false)]
    [InlineData(0L, "host", false)]
    public void ATypeVisibilityMatchingTheDocumentKeepsItsHiddenFormOutOfRepainting(long? symbolValue, string? visibilitySource, bool repaints)
    {
        var inside = Inside(Paints(Form), new(Form + 1, (long)BuiltInParameter.IS_VISIBLE_PARAM, Other));
        var host = SyntheticFamily.Leaf() with
        {
            Associations = visibilitySource == "host" ? [new(Instance, OfTheInstance, Length), new(Instance, OfTheSymbol, Label)]
                : [new(Instance, OfTheInstance, Length)],
            Symbols = [new FamilySymbolRecord(Symbol, 999, [], new Dictionary<int, FamilyLocalPlane>())
            {
                Wholes = symbolValue is long value ? new Dictionary<long, long> { [OfTheSymbol] = value } : new Dictionary<long, long>(),
            }],
        };
        var materials = LoadedMaterialsOf(inside, host, visibilitySource: visibilitySource);

        Assert.Equal(repaints ? Length : (long?)null, materials.Parameter);
    }

    [Fact]
    public void AnUncertainFormDoesNotBlockRepaintingWhenItTakesTheSameMaterial()
    {
        var inside = Inside(Paints(Form), Paints(Form + 1), new(Form + 1, (long)BuiltInParameter.IS_VISIBLE_PARAM, Other));
        var materials = LoadedMaterialsOf(inside);

        Assert.Equal(Length, materials.Parameter);
        Assert.Equal([Length], materials.OnlyMaterial);
    }

    [Fact]
    public void AVisibilityAssociationOutsideTheListedFormsDoesNotBlockRepainting()
    {
        var inside = Inside(Paints(Form), new(Form + 5, (long)BuiltInParameter.IS_VISIBLE_PARAM, Other));
        var materials = LoadedMaterialsOf(inside, hiddenForm: false);

        Assert.Equal(Length, materials.Parameter);
        Assert.Equal([Length], materials.OnlyMaterial);
    }

    [Fact]
    public void FormsThatTakeNoMaterialOfTheHostLeaveItsParametersAlone()
    {
        // The drawn form is painted by a parameter the host gives nothing: the material of the faces is the file's.
        var materials = MaterialsOf(Inside(Paints(Form, Other), Paints(Form + 5)), [Form]);

        Assert.Null(materials.Parameter);
    }

    private static GeoFace Painted(int own, int nested = 0) =>
        new(Placed().Origin, [0, 0, 1]) { OuterVertices = Placed().OuterVertices, RenderStyleId = own, NestedRenderStyleId = nested };

    // Materials 7 and 8 are the face's own; what gives a face without one a material is the nested style 9.
    private static int Style(GeoFace face) => face.RenderStyleId is 7 or 8 ? face.RenderStyleId!.Value : face.NestedRenderStyleId is 9 ? 9 : 0;

    private static readonly FamilyNested.CarriedMaterials PaintsByLength = new(new HashSet<long> { Length }, Length);

    private static RvtFamilyTypes Finishes(params int[] finishes) => new(0, [.. finishes.Select(finish => Type(finish))]);

    // The material is what the types give; the stored faces show what the saved type gives, and nothing else changes with it.
    [Fact]
    public void AnInstanceWhoseMaterialTheTypesChangeKeepsItsFacesAndTakesTheMaterial()
    {
        var carried = CarryOf([Painted(7), Painted(7)], Finishes(7, 8), materials: PaintsByLength, materialOf: Style);

        Assert.NotNull(carried);
        Assert.Equal(Length, carried.Material);
        Assert.DoesNotContain(Length, carried.Inputs.Keys);
        Assert.True(carried.TakesTheSame(new Dictionary<long, double> { [Length] = 8 }));
        // Without the proof the number is an input of the shape: another number is another shape.
        Assert.False(CarryOf([Painted(7)], Finishes(7, 8), materialOf: Style)!.TakesTheSame(new Dictionary<long, double> { [Length] = 8 }));
    }

    [Theory]
    [InlineData("the faces do not show what the saved type gives")]
    [InlineData("the faces would differ without the parameter")]
    [InlineData("the saved type gives no number")]
    public void AnInstanceWhoseFacesAreNotTheMaterialOfTheSavedTypeIsNotTaken(string case_)
    {
        var types = case_ == "the saved type gives no number" ? new RvtFamilyTypes(0, [new RvtFamilyType("T", [.. Type(1).Parameters.Where(parameter => parameter.Id != Length)])]) : Finishes(7, 8);
        List<GeoFace> faces = case_ switch
        {
            "the faces do not show what the saved type gives" => [Painted(8)],
            "the faces would differ without the parameter" => [Painted(7, nested: 9), Painted(7)],
            _ => [Painted(7)],
        };

        Assert.Null(CarryOf(faces, types, materials: PaintsByLength, materialOf: Style));
        // The same faces are taken once each of those holds.
        Assert.NotNull(CarryOf([Painted(7)], Finishes(7), materials: PaintsByLength, materialOf: Style));
    }

    // A parameter that holds no more than the material of the forms moves no plane of the instance that the host holds.
    [Fact]
    public void ThePlanesOfAnInstanceAreNotMovedByAParameterThatOnlyGivesItsMaterial()
    {
        var model = new FamilyModel([], [], []) { HeldPlanes = [new(Instance, [Length, Label], "a"), new(Instance + 1, [Length], "b")] };
        var saved = new Dictionary<long, double> { [Length] = 1, [Label] = 1 };
        var other = new Dictionary<long, double> { [Length] = 2, [Label] = 1 };

        var freed = FamilyNested.WithoutInputs(model, Instance, new HashSet<long> { Length });

        Assert.Equal([Label], freed.HeldPlanes[0].Inputs);
        // The planes of another instance stay held by it.
        Assert.Equal([Length], freed.HeldPlanes[1].Inputs);
        Assert.Equal("b", new FamilyPreparation(freed, null, [], null) { SavedValues = saved }.MovedPlane(other)?.Detail);
        Assert.Equal("a", new FamilyPreparation(model, null, [], null) { SavedValues = saved }.MovedPlane(other)?.Detail);
    }
}
