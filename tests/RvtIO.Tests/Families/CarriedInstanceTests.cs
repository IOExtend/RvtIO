using RvtIO.BuiltIns;
using RvtIO.Families;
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
        CarryOf([Square([0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0])], held, types);

    private static CarriedInstance? CarryOf(List<GeoFace> own, IReadOnlyList<GeoFace> held, params RvtFamilyType[] types) =>
        CarryOf(own, held, new RvtFamilyTypes(0, types));

    private static CarriedInstance? CarryOf(List<GeoFace> own, IReadOnlyList<GeoFace> held, RvtFamilyTypes types)
    {
        var info = new RevitFileInfo { Elements = [new Element { Id = Form, Geometry = new GeometryData { Faces = own } }] };
        var nested = new NestedFamilyData(new LoadedFamily(999, 1, 5, new Dictionary<long, long>()),
            new FamilyData { Elements = [new FamilyElementFacts(Form, "ExtrusionElem", true, true, false, true, false)] }, null!);
        var host = SyntheticFamily.Leaf() with
        {
            Associations = [new(Instance, OfTheInstance, Length), new(Instance, (long)BuiltInParameter.IS_VISIBLE_PARAM, Visible)],
            Symbols = [new FamilySymbolRecord(Symbol, 999, [new(Symbol, OfTheSymbol, Label)], new Dictionary<int, FamilyLocalPlane>())],
        };
        var placement = new FamilyPlacement(Instance, Symbol, Symbol, [0, 1, 2], Turn, Visible);
        return FamilyNested.Carry(nested, info, placement, host, types, [2, 0, 1], held, Why);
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

    // The loaded family's own copy of a combination winds some of its faces the other way round: the instance is drawn as the
    // host stores it.
    [Fact]
    public void AStoredInstanceWithAFaceWoundTheOtherWayRoundIsTaken()
    {
        var turned = new GeoFace([2, 0, 1], [0, 0, -1]) { OuterVertices = [[1, 0, 1], [1, 1, 1], [2, 1, 1], [2, 0, 1]] };

        var carried = Carry([turned], Type(1));

        Assert.NotNull(carried);
        Assert.Same(turned, Assert.Single(carried.Faces));
    }

    // A tessellated surface has slivers with all their points on one line: each is still the face it is.
    [Fact]
    public void AStoredInstanceWithSliversIsTaken()
    {
        var sliver = new GeoFace([0, 0, 0], [0, 0, 0]) { OuterVertices = [[0, 0, 0], [1, 0, 0], [1, 0, 0]] };
        var placed = new GeoFace([2, 0, 1], [0, 0, 0]) { OuterVertices = [[2, 0, 1], [2, 1, 1], [2, 1, 1]] };

        Assert.NotNull(CarryOf([sliver], [placed], Type(1)));
        Assert.Null(CarryOf([sliver], [new GeoFace([2, 0, 1], [0, 0, 0]) { OuterVertices = [[2, 0, 1], [2, 1, 1], [2, 2, 1]] }], Type(1)));
    }

    [Fact]
    public void AStoredInstanceThatIsSomethingElseIsNotTaken()
    {
        Assert.Null(Carry([Placed(3)], Type(1)));
        Assert.Null(Carry([Placed(), Placed(3)], Type(1)));
        Assert.Null(Carry([], Type(1)));
    }

    // The faces come from the file: one that is no face leaves the instance untaken.
    [Theory]
    [InlineData("no corners")]
    [InlineData("a corner of two numbers")]
    [InlineData("a normal of two numbers")]
    [InlineData("a hole with a corner of two numbers")]
    public void AnInstanceOfAFamilyWithABrokenFaceIsNotTaken(string broken)
    {
        double[][] square = [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]];
        var face = broken switch
        {
            "no corners" => new GeoFace([0, 0, 0], [0, 0, 1]) { OuterVertices = [] },
            "a corner of two numbers" => new GeoFace([0, 0, 0], [0, 0, 1]) { OuterVertices = [square[0], square[1], [1, 1]] },
            "a normal of two numbers" => new GeoFace([0, 0, 0], [0, 0]) { OuterVertices = [.. square] },
            _ => new GeoFace([0, 0, 0], [0, 0, 1]) { OuterVertices = [.. square], InnerVertices = [[[0.5, 0.5]]] },
        };

        Assert.Null(CarryOf([face], [Placed()], Type(1)));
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
        Assert.NotNull(CarryOf([Square([0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0])], [Placed()],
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
    [InlineData(BuiltInParameter.STRUCTURAL_SECTION_COMMON_PERIMETER, "autodesk.spec.aec.structural:surfaceAreaPerUnitLength", "m\u00B2")]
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

    private const int Other = 8;
    private const long ShowsForm = 5000, ShowsOther = 5001;

    private static RvtFamilyType Showing(string name, params (long Parameter, int Value)[] values) =>
        new(name, [.. values.Select(value => new Parameter { Id = (int)value.Parameter, StorageType = StorageType.Integer, Value = value.Value })]);

    // A loaded family of two forms, each shown by a parameter of its own, saved with the type "one"; the instance is of the
    // host's symbol named <paramref name="symbol"/>. The second form is a square two above the first unless given.
    private static CarriedInstance? CarryOfTypes(string symbol, IReadOnlyList<GeoFace> held, GeoFace? second = null, int? standIn = null)
    {
        var info = new RevitFileInfo
        {
            Elements =
            [
                new Element { Id = Form, Geometry = new GeometryData { Faces = [Square([0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0])] } },
                new Element { Id = Other, Geometry = new GeometryData { Faces = [second ?? Square([0, 0, 2], [1, 0, 2], [1, 1, 2], [0, 1, 2])] } },
                new Element { Id = Symbol, Name = symbol },
            ],
        };
        var nested = new NestedFamilyData(new LoadedFamily(999, 1, 5, new Dictionary<long, long>()), new FamilyData
        {
            Elements =
            [
                new FamilyElementFacts(Form, "ExtrusionElem", true, true, false, true, false),
                new FamilyElementFacts(Other, "ExtrusionElem", true, true, false, true, true),
            ],
            Types = new RvtFamilyTypes(0,
            [
                Showing("one", (ShowsForm, 1), (ShowsOther, 0)),
                Showing("two", (ShowsForm, 0), (ShowsOther, 1)),
                Showing("both", (ShowsForm, 1), (ShowsOther, 1)),
                Showing("silent"),
            ]),
            Records = SyntheticFamily.Leaf() with
            {
                Associations =
                [
                    new(Form, (long)BuiltInParameter.IS_VISIBLE_PARAM, ShowsForm),
                    new(Other, (long)BuiltInParameter.IS_VISIBLE_PARAM, ShowsOther),
                ],
            },
            HostStandIn = standIn,
        }, null!);
        var host = SyntheticFamily.Leaf() with { Symbols = [new FamilySymbolRecord(Symbol, 999, [], new Dictionary<int, FamilyLocalPlane>())] };
        var placement = new FamilyPlacement(Instance, Symbol, Symbol, [0, 1, 2], Turn, null);
        return FamilyNested.Carry(nested, info, placement, host, new RvtFamilyTypes(0, [new("T", [])]), [2, 0, 1], held, Why);
    }

    // The loaded family is saved with one of its types; an instance shows what the type it was placed with shows.
    [Theory]
    [InlineData("two", true)]
    [InlineData("one", false)]
    [InlineData("no such type", false)]
    public void AnInstanceIsItsFamilyAtTheTypeNamedAsItsSymbol(string symbol, bool taken) =>
        Assert.Equal(taken, CarryOfTypes(symbol, [Placed(z: 3)]) != null);

    [Fact]
    public void ATypeThatDoesNotSayWhatShowsAFormTakesNoInstance() =>
        Assert.Null(CarryOfTypes("silent", [Placed(), Placed(z: 3)]));

    // A family placed on a face has a form that stands for the face.
    [Fact]
    public void TheFormStandingForTheFaceIsNoPartOfAnInstance()
    {
        Assert.Null(CarryOfTypes("both", [Placed()]));
        Assert.NotNull(CarryOfTypes("both", [Placed()], standIn: Other));
    }

    // Two forms that touch have a face in the same place, seen from its two sides, which the instance holds once.
    [Fact]
    public void AFaceTwoFormsShareIsHeldOnce() =>
        Assert.NotNull(CarryOfTypes("both", [Placed()],
            second: new GeoFace([0, 1, 0], [0, 0, -1]) { OuterVertices = [[0, 1, 0], [1, 1, 0], [1, 0, 0], [0, 0, 0]] }));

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
}
