using RvtIO.Families;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests.Families;

// A parameter that chooses the type of an instance gives it a family other than the saved one (FamilyNested.Swapped): what the host
// gives the instance is paired with the parameters of that family by their names, and what nothing gives must be known.
public class FamilySwapTests
{
    private const int Instance = 5, SavedSymbol = 30, ChosenSymbol = 40, Form = 3;
    private const long HostWidth = 700, HostFinish = 701, HostChoice = 702, SharedId = 800;
    private const int MasterSymbol = 31;
    // The ids the host has for the parameters of each family, and the ids each family has for them.
    private const long SavedWidth = 100, SavedDepth = 101, ChosenWidth = 200, ChosenDepth = 201, ChosenFinish = 202;
    private const long Width = 1, Depth = 2, Finish = 3, OtherWidth = 11, OtherDepth = 12, OtherFinish = 13;

    private static NestedFamilyData Family(long hostFamily, Dictionary<long, long> pairs,
        (long Id, string Name, StorageType Storage)[] parameters, string? widthSpec = null)
    {
        var rows = parameters.ToDictionary(item => item.Id,
            item => new FamilyFormulas.Row(item.Id, item.Storage, null, false, new(0))
            { Name = item.Name, SpecType = item.Id == OtherWidth ? widthSpec : null });
        var type = new RvtFamilyType("", [.. parameters.Select(item =>
            new Parameter(new Definition { Id = (int)item.Id, Name = item.Name }) { Id = (int)item.Id, StorageType = item.Storage })]);
        return new(new(hostFamily, 1, hostFamily + 1, pairs), new FamilyData { Elements = [], Types = new(0, [type]) },
            new FamilyFormulas(null!, new WideBlockWalker.Walk(), rows, []));
    }

    private static (NestedShape? Shape, NestedFamilyData Chosen) Swap(double savedDepth = 3, double? chosenDepth = 3,
        string widthName = "Width", bool twice = false, bool otherBinding = false, bool finished = false, bool finishGiven = false,
        bool turned = false, string other = "", bool shared = false, string? spec = null, bool driven = false, bool reporting = false,
        int? ownMaterial = null, int style = -1, int? styleMaterial = null, bool undefinedSelfPairs = false,
        bool omitFirstDepth = false, int selector = 0)
    {
        var saved = Family(900, new() { [SavedWidth] = Width, [SavedDepth] = Depth },
            [(Width, "Width", StorageType.Double), (Depth, "Depth", StorageType.Double)]);
        (long, string, StorageType)[] parameters = [(OtherWidth, widthName, StorageType.Double), (OtherDepth, "Depth", StorageType.Double),
            (OtherFinish, "Finish", StorageType.ElementId)];
        var chosen = Family(901, new() { [ChosenWidth] = OtherWidth, [ChosenDepth] = OtherDepth, [ChosenFinish] = OtherFinish },
            twice ? [.. parameters, (14, widthName, StorageType.Double)] : parameters, spec);
        if (omitFirstDepth)
        {
            var full = chosen.Data.Types!.Types.Single();
            chosen = chosen with { Data = new FamilyData { Elements = [], Types = new(1,
                [full with { Parameters = [.. full.Parameters.Where(p => p.Id != OtherDepth)] }, full]) } };
        }
        if (shared)
        {
            // One shared parameter both families hold under the same id, which the host's copy has too.
            saved = Family(900, new() { [SharedId] = SharedId }, [(SharedId, "Depth", StorageType.Double)]);
            chosen = Family(901, new() { [SharedId] = SharedId }, [(SharedId, "Depth", StorageType.Double)]);
        }
        if (driven || reporting)
        {
            var rows = chosen.Formulas.Declarations.ToDictionary();
            rows[OtherWidth] = rows[OtherWidth] with { Formula = driven ? 0 : null, Reporting = reporting };
            chosen = chosen with { Formulas = new FamilyFormulas(null!, new WideBlockWalker.Walk(), rows, []) };
        }
        if (undefinedSelfPairs)
            chosen = chosen with
            {
                Link = chosen.Link with
                {
                    HostToNested = new Dictionary<long, long>(chosen.Link.HostToNested) { [SavedWidth] = SavedWidth, [SharedId] = SharedId },
                },
            };
        var model = new FamilyModel([], [], []);
        if (finished)
        {
            var (built, refusal) = FamilyModelBuilder.Build(SyntheticRevolution.Cylinder());
            Assert.Null(refusal);
            model = built! with { Revolutions = [built.Revolutions.Single() with { ElementId = Form, MaterialParameterId = OtherFinish }] };
        }
        var shape = new NestedShape
        {
            Link = chosen.Link, Model = model, Formulas = chosen.Formulas, TypeValues = new Dictionary<long, double>(),
            Types = [new Dictionary<long, double> { [OtherWidth] = 2, [OtherDepth] = 3 }],
            Matched = other == "unmatched" ? [] : [(Form, default, new GeoFace([0, 0, 0], [0, 0, 1])
            {
                RenderStyleId = ownMaterial, GeometryStyle = style,
            })],
            IsCutter = other == "cutter",
        };
        var symbol = new FamilySymbolRecord(ChosenSymbol, 901, otherBinding ? [new(ChosenSymbol, ChosenDepth, HostWidth)] : [],
            new Dictionary<int, FamilyLocalPlane>())
        {
            Values = shared ? new Dictionary<long, double> { [SharedId] = chosenDepth!.Value }
                : chosenDepth is double depth
                ? new Dictionary<long, double> { [ChosenWidth] = 2, [ChosenDepth] = depth } : new Dictionary<long, double> { [ChosenWidth] = 2 },
        };
        var host = SyntheticFamily.Leaf() with
        {
            Associations = finishGiven
                ? [new(Instance, SavedWidth, HostWidth), new(Instance, ChosenFinish, HostFinish)] : [new(Instance, SavedWidth, HostWidth)],
            Symbols =
            [
                new FamilySymbolRecord(SavedSymbol, 900, selector == 1 ? [new(SavedSymbol, -1, HostChoice)] : [], new Dictionary<int, FamilyLocalPlane>())
                {
                    Values = shared ? new Dictionary<long, double> { [SharedId] = savedDepth }
                        : new Dictionary<long, double> { [SavedWidth] = 1, [SavedDepth] = savedDepth },
                },
                new FamilySymbolRecord(MasterSymbol, 900, selector == 2 ? [new(MasterSymbol, -1, HostChoice)] : [], new Dictionary<int, FamilyLocalPlane>()),
                symbol,
            ],
        };
        var placement = new FamilyPlacement(Instance, SavedSymbol, selector == 2 ? MasterSymbol : SavedSymbol, [], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], null)
        {
            Spin = turned ? new(HostWidth, 0, 0, 1, 1) : null,
        };
        if (other == "array") placement = placement with { Array = new(1, HostWidth, 0, 1, false) };
        var was = new NestedShape
        {
            Link = saved.Link, Model = new FamilyModel([], [], []), Formulas = saved.Formulas, TypeValues = new Dictionary<long, double>(),
            TurnedBy = other == "turned profile" ? SavedDepth : null,
        };
        var swapped = FamilyNested.Swapped(shape, was, saved, chosen, symbol, placement, host,
            styleMaterial is int held ? new Dictionary<int, (int Material, int Category)> { [style] = (held, -2000151) } : null);
        if (selector != 0 && swapped != null)
        {
            // A selector of the newly chosen symbol is not a second choice for this placement.
            var selected = symbol with { Associations = [new(ChosenSymbol, -1, HostFinish)] };
            host = host with { Symbols = [.. host.Symbols!.Select(s => s.Id == ChosenSymbol ? selected : s)] };
            var variant = new NestedPlacementState(swapped, new Dictionary<(int, FamilyFaceKey), GeoFace>());
            var state = new NestedPlacementState(was, variant.Stored)
            {
                Variants = new Dictionary<int, NestedPlacementState> { [ChosenSymbol] = variant },
            };
            var values = new Dictionary<long, double> { [HostWidth] = 4, [HostChoice] = ChosenSymbol, [HostFinish] = SavedSymbol };
            var (active, standing) = state.For(placement, host, values);
            Assert.Same(variant, active);
            var (resolved, refusal) = FamilyNested.Values(active.Shape, standing, host, values);
            Assert.Null(refusal);
            Assert.Equal(4, resolved![OtherWidth]);
            Assert.Equal(3, resolved[OtherDepth]);
        }
        return (swapped, chosen);
    }

    [Fact]
    public void WhatTheHostGivesIsGivenToTheParameterOfTheSameName()
    {
        var (shape, chosen) = Swap();

        Assert.NotNull(shape);
        Assert.Equal(OtherWidth, shape!.Link.HostToNested[SavedWidth]);
        // The pairs of the loaded family itself are left as they are.
        Assert.False(chosen.Link.HostToNested.ContainsKey(SavedWidth));
    }

    // A name two parameters have, or none, pairs nothing: the association is then one the chosen family does not have, which refuses
    // the type where the numbers of the instance are taken.
    [Theory]
    [InlineData("Width", true)]
    [InlineData("Breadth", false)]
    public void AParameterWithoutOneOfItsNameIsNotPaired(string name, bool twice)
    {
        var (shape, _) = Swap(widthName: name, twice: twice, chosenDepth: 3);

        Assert.False(shape?.Link.HostToNested.ContainsKey(SavedWidth) == true);
    }

    // An instance keeps numbers of its own when its type changes: one nothing gives must be held by the chosen symbol, and be what
    // the instance had.
    [Theory]
    [InlineData(3.0, 4.0)]
    [InlineData(3.0, null)]
    public void ANumberOfTheInstanceThatIsNotKnownIsRefused(double saved, double? chosen) =>
        Assert.Null(Swap(savedDepth: saved, chosenDepth: chosen).Shape);

    [Theory]
    [InlineData(3.0, true)]
    [InlineData(9.0, false)]
    [InlineData(null, false)]
    public void AFirstTypeWithoutAnInstanceValueDoesNotRemoveItsDeclaration(double? chosen, bool taken) =>
        Assert.Equal(taken, Swap(chosenDepth: chosen, omitFirstDepth: true).Shape != null);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ASelectorOnTheOriginalSymbolIsNotAForwardedBinding(int selector) =>
        Assert.NotNull(Swap(selector: selector).Shape);

    // A shared parameter is paired by its id, not by its name; the instance keeps its number all the same.
    [Theory]
    [InlineData(3.0, true)]
    [InlineData(4.0, false)]
    public void ASharedNumberOfTheInstanceIsKept(double chosen, bool taken) =>
        Assert.Equal(taken, Swap(shared: true, chosenDepth: chosen).Shape != null);

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void AParameterTheChosenFamilyCalculatesOrMeasuresIsNotPaired(bool driven, bool reporting) =>
        Assert.False(Swap(driven: driven, reporting: reporting).Shape?.Link.HostToNested.ContainsKey(SavedWidth) == true);

    // A length and an angle of one name are two parameters.
    [Fact]
    public void AParameterOfAnotherSpecIsNotPaired() =>
        Assert.False(Swap(spec: "autodesk.spec.aec:angle-2.0.0").Shape?.Link.HostToNested.ContainsKey(SavedWidth) == true);

    // A hold measures the planes of the symbol by tag: only the named references mean the same plane in another family.
    [Theory]
    [InlineData(4, true, true)]
    [InlineData(12, true, false)]
    [InlineData(4, false, false)]
    public void AHoldIsMovedToAnotherFamilyByNamedReferencesOnly(int tag, bool inChosen, bool same)
    {
        var plane = new Dictionary<int, FamilyLocalPlane> { [tag] = new([0, 0, 0], [0, 0, 1]) };
        var records = SyntheticFamily.Leaf() with
        {
            Symbols = [new FamilySymbolRecord(SavedSymbol, 900, [], plane),
                new FamilySymbolRecord(ChosenSymbol, 901, [], inChosen ? plane : new Dictionary<int, FamilyLocalPlane>())],
        };
        var held = new FamilyHeldPlane(Instance, [], "plane") { Offsets = [new FamilyHeldOffset(tag, 0, 0, 0)] };

        Assert.Equal(same, FamilyHeldPlaces.SameReferences(records, held, SavedSymbol, ChosenSymbol));
    }

    [Fact]
    public void OtherAssociationsOfTheSymbolAreRefused() => Assert.Null(Swap(otherBinding: true).Shape);

    // The faces take the materials the document stores, so a parameter that gives one must be one the host gives.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void AMaterialParameterTheHostDoesNotGiveIsRefused(bool given, bool taken) =>
        Assert.Equal(taken, Swap(finished: true, finishGiven: given).Shape != null);

    // A face names its material by an id of the document of the chosen family, which may be any other element of the host.
    [Theory]
    [InlineData(null, -1, false, true)]
    [InlineData(-1, -1, false, true)]
    [InlineData(68, -1, false, false)]
    [InlineData(null, 68, false, false)]
    // The host gives the face its material: the one it has in the document of the chosen family is not taken.
    [InlineData(68, -1, true, true)]
    [InlineData(68, 68, true, false)]
    public void AMaterialOfTheDocumentOfTheChosenFamilyIsRefused(int? own, int style, bool given, bool taken) =>
        Assert.Equal(taken, Swap(finished: given, finishGiven: given, ownMaterial: own, style: style).Shape != null);

    // A graphics style of a chosen face may give a material in the document of the chosen family: the swap takes one only that
    // the styles of the file hold as giving none. One they do not hold, or one with a material, is refused.
    [Theory]
    [InlineData(null, false)]
    [InlineData(900, false)]
    [InlineData(-4000010, false)]
    [InlineData(-1, true)]
    [InlineData(0, true)]
    public void AChosenGraphicsStyleIsTakenOnlyWhereItGivesNoMaterial(int? material, bool taken) =>
        Assert.Equal(taken, Swap(style: 68, styleMaterial: material).Shape != null);

    // A shared parameter that the chosen family does not define is still a self-pair of its record; the saved family's
    // parameter of that id is paired with the chosen one of its name, and the undefined self-pair is left out.
    [Fact]
    public void AnUndefinedSharedSelfPairDoesNotBlockAPairingByName()
    {
        var (shape, _) = Swap(undefinedSelfPairs: true);

        Assert.NotNull(shape);
        Assert.Equal(OtherWidth, shape!.Link.HostToNested[SavedWidth]);
        Assert.False(shape.Link.HostToNested.ContainsKey(SharedId));
    }

    [Fact]
    public void AnInstanceThatTurnsIsNotSwapped() => Assert.Null(Swap(turned: true).Shape);

    [Theory]
    [InlineData("array")]
    [InlineData("cutter")]
    [InlineData("unmatched")]
    // The instance is stood as the saved family has its profile, which the chosen one does not have.
    [InlineData("turned profile")]
    public void OnlyPlainFormsOfAPlainInstanceAreSwapped(string other) => Assert.Null(Swap(other: other).Shape);
}

// A loaded family that stores no types (FamilyTypeTable.OfLoaded).
public class FamilyTypelessTests
{
    [Theory]
    [InlineData(true, 1, 0)]
    [InlineData(false, 0, -1)]
    public void ALoadedFamilyWithoutTypesIsOneTypeAndAFamilyOfItsOwnHasNone(bool loaded, int types, int current)
    {
        var (found, saved) = FamilyTypeTable.OfLoaded([], -1, loaded, () => new(0, []));

        Assert.Equal((types, current), (found.Length, saved));
    }
}

// A parameter that chooses the type leaves an instance with a length the host stretches as it is, and one that cuts
// (NestedPlacementState.For).
public class FamilySwapStretchTests
{
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void AnInstanceThatIsStretchedOrCutsIsNotSwapped(bool stretched, bool cuts, bool swapped)
    {
        var shape = new NestedShape
        {
            Link = new(900, 1, 901, new Dictionary<long, long>()), Model = new FamilyModel([], [], []),
            Formulas = new FamilyFormulas(null!, null!, new Dictionary<long, FamilyFormulas.Row>(), []),
            TypeValues = new Dictionary<long, double>(), IsCutter = cuts,
        };
        var variant = new NestedPlacementState(shape, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>());
        var state = variant with { Variants = new Dictionary<int, NestedPlacementState> { [40] = variant } };
        var host = SyntheticFamily.Leaf() with
        {
            Associations = [new(5, -1, 700)], Symbols = [new FamilySymbolRecord(30, 900, [], new Dictionary<int, FamilyLocalPlane>())],
        };
        var placement = new FamilyPlacement(5, 30, 30, [], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], null)
        {
            Flex = stretched ? new(1, 0) : null,
        };

        var (found, standing) = state.For(placement, host, new Dictionary<long, double> { [700] = 40 });

        Assert.Equal(swapped, ReferenceEquals(found, variant));
        Assert.Equal(swapped ? 40 : 30, standing.SymbolId);
    }
}
