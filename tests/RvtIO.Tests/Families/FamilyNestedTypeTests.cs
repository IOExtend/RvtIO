using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests.Families;

// A loaded family of several types, or one whose profile its symbol turns, as the family it is loaded into gives it.
public sealed class FamilyNestedTypeTests
{
    // Parameters of the loaded family, those of the host paired with them, and one of the host that chooses a symbol.
    private const long Width = 1, Depth = 2, Angle = 3, Caption = 4, Count = 5;
    private const long HostWidth = 101, HostAngle = 103, HostCaption = 104, HostCount = 105, HostCaptionToo = 106, Choice = 200;
    private const int Saved = 10, Other = 11, Instance = 20, Solid = 50;
    private const long Loaded = 999;

    // Each type holds a width and a depth; the width of the symbol tells which types give the depth.
    [Theory]
    [InlineData(0.5, 3, null)]
    [InlineData(0.7, 4, null)]
    public void TheTypesOfTheNumbersTheSymbolHoldsGiveTheRest(double width, double depth, string? code)
    {
        var (values, refusal) = Values(Shape([(0.5, 3), (0.7, 4)]), Host((Saved, width)));

        Assert.Equal(code, refusal?.Code);
        Assert.Equal(width, values![Width]);
        Assert.Equal(depth, values[Depth]);
    }

    [Fact]
    public void TypesTheSymbolDoesNotTellApartAreRefused()
    {
        var (values, refusal) = Values(Shape([(0.7, 3), (0.7, 4)]), Host((Saved, 0.7)));

        Assert.Null(values);
        Assert.Equal("unsupported-construct", refusal!.Code);
        Assert.Contains("2 types", refusal.Detail);
    }

    // Types that differ only in a number a formula gives agree on everything that is not calculated: the formula gives it again.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void TypesThatDifferOnlyInANumberAFormulaGivesAreTold(bool formula, bool told)
    {
        const long Version = 6;
        var one = new Dictionary<long, double> { [Width] = 0.5, [Version] = 1 };
        var other = new Dictionary<long, double> { [Width] = 0.5, [Version] = 2 };
        var shape = new NestedShape
        {
            Link = new(Loaded, 1, 5, Pairs), Model = new FamilyModel([], [], []),
            Formulas = new FamilyFormulas(null!, new WideBlockWalker.Walk(), new Dictionary<long, FamilyFormulas.Row>
            {
                [Width] = new(Width, StorageType.Double, null, false, new(0.5)),
                [Version] = new(Version, StorageType.Integer, formula ? 0 : null, false, new(1)),
            }, []),
            TypeValues = one, Types = [one, other],
        };

        var untyped = FamilyNested.Untyped(shape, new Dictionary<long, double> { [Width] = 0.5 }, new Dictionary<long, double>(), false);

        Assert.Equal(told, untyped != null);
    }

    // A symbol that no type of the document is like is taken where it holds every number of a type, but for what the host or a
    // formula gives and the default elevation.
    [Theory]
    [InlineData("all", true)]
    [InlineData("missing", false)]
    [InlineData("given by the host", true)]
    [InlineData("given by a formula", true)]
    [InlineData("elevation", true)]
    public void ASymbolOfNoTypeIsTakenWhereItHoldsEveryNumberOfAType(string depth, bool taken)
    {
        const long Elevation = (long)RvtIO.BuiltIns.BuiltInParameter.FAMILY_WPB_DEFAULT_ELEVATION;
        var shape = Shape([(0.5, 3)]);
        var typed = new Dictionary<long, double> { [Width] = 0.7, [Angle] = 0 };
        var given = new Dictionary<long, double>();
        if (depth is "all" or "elevation") typed[Depth] = 4;
        if (depth == "given by the host") given[Depth] = 4;
        shape = new NestedShape
        {
            Link = shape.Link, Model = shape.Model, TypeValues = shape.TypeValues,
            Formulas = depth != "given by a formula" ? shape.Formulas : new FamilyFormulas(null!, new(), new Dictionary<long, FamilyFormulas.Row>
            {
                [Depth] = new(Depth, StorageType.Double, 0, false, new(9)),
            }, []),
            Types = depth != "elevation" ? shape.Types : [new Dictionary<long, double>(shape.Types[0]) { [Elevation] = 1 }],
        };

        Assert.Equal(taken, FamilyNested.Untyped(shape, typed, given, saved: false) != null);
    }

    // The saved state shows what the symbol the instance is saved with is; it shows nothing of another one.
    [Fact]
    public void OnlyTheSavedSymbolMayHoldNumbersOfNoType()
    {
        var shape = Shape([(0.5, 3), (0.7, 3)]);
        var host = Host((Saved, 0.8), (Other, 0.8)) with { Associations = [new(Instance, -1, Choice)] };

        Assert.Equal(3, Values(shape, host, (Choice, Saved)).Values![Depth]);
        Assert.Contains("2 types", Values(shape, host, (Choice, Other)).Refusal!.Detail);
    }

    // A host that drives a number of a type has it in the symbol; it says nothing of which type that is.
    [Fact]
    public void ANumberTheHostGivesTellsNoTypeApart()
    {
        var shape = Shape([(0.5, 3), (0.7, 4)]);
        var host = Host((Saved, 0.7)) with { Associations = [new(Instance, HostWidth, Choice)] };

        var (values, refusal) = Values(shape, host, (Choice, 0.7));

        Assert.Null(values);
        Assert.Contains("2 types", refusal!.Detail);
    }

    // An instance keeps its own numbers when its type changes, so a chosen type may differ only in what its symbol holds.
    [Theory]
    [InlineData(3, null)]
    [InlineData(4, "may not change what the instance has")]
    public void AChosenTypeMayDifferOnlyInWhatItsSymbolHolds(double depth, string? detail)
    {
        var shape = Shape([(0.5, 3), (0.7, depth)]);
        var host = Host((Saved, 0.5), (Other, 0.7)) with { Associations = [new(Instance, -1, Choice)] };

        var (values, refusal) = Values(shape, host, (Choice, Other));

        if (detail == null) Assert.Equal(0.7, values![Width]);
        else Assert.Contains(detail, refusal!.Detail);
    }

    [Fact]
    public void AChosenTypeCannotLoseTheSavedDepthToTheCurrentType()
    {
        var shape = Shape([(0.4, 9), (0.5, 3), (0.7, 9)]);
        Assert.IsType<Dictionary<long, double>>(shape.Types[2]).Remove(Depth);
        var host = Host((Saved, 0.5), (Other, 0.7)) with { Associations = [new(Instance, -1, Choice)] };

        Assert.Equal(3, Values(shape, host, (Choice, Saved)).Values![Depth]);
        Assert.Contains("may not change what the instance has", Values(shape, host, (Choice, Other)).Refusal?.Detail);
    }

    // The host's parameters reach the loaded family through the symbol the instance is saved with.
    [Fact]
    public void AChosenTypeWithOtherParametersAssociatedIsRefused()
    {
        var shape = Shape([(0.5, 3), (0.7, 3)]);
        var saved = Host((Saved, 0.5), (Other, 0.7));
        var host = saved with
        {
            Associations = [new(Instance, -1, Choice)],
            Symbols = [saved.Symbols![0], saved.Symbols[1] with { Associations = [new(Other, HostCaption, Choice)] }],
        };

        Assert.Contains("other parameters associated", Values(shape, host, (Choice, Other)).Refusal!.Detail);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AChosenTypeMustKeepTheMasterSymbolBinding(bool keepsBinding)
    {
        const int Master = 12;
        var shape = Shape([(0.5, 3), (0.7, 3)]);
        var symbols = Host((Saved, 0.5), (Master, 0.5), (Other, 0.7)).Symbols!;
        var host = SyntheticFamily.Leaf() with
        {
            Associations = [new(Instance, -1, Choice)],
            Symbols =
            [
                symbols[0], symbols[1] with { Associations = [new(Master, HostWidth, HostWidth)] },
                symbols[2] with { Associations = keepsBinding ? [new(Other, HostWidth, HostWidth)] : [] },
            ],
        };

        var (values, refusal) = FamilyNested.Values(shape, Placement() with { MasterSymbolId = Master }, host,
            new Dictionary<long, double> { [Choice] = Other, [HostWidth] = 0.6 });

        if (keepsBinding) Assert.Equal(0.6, values![Width]);
        else Assert.Contains("other parameters associated", refusal?.Detail);
    }

    // The formulas are calculated with the texts of the current type, so one that is used may not differ between the types.
    [Theory]
    [InlineData(Caption)]
    [InlineData(8589934592L)]
    public void AUsedTextThatDiffersBetweenTheTypesIsRefused(long sourceCaption)
    {
        var records = SyntheticFamily.Leaf() with { Associations = [new(30, HostCaption, Caption)] };
        RvtFamilyType Type(string name, string caption) =>
            new(name, [new Parameter { Id = (int)Caption, StorageType = StorageType.String, Value = caption }]);
        var data = new FamilyData
        {
            Elements = [], Records = records,
            Types = new(0, [Type("A", "a"), Type("B", "b")])
            {
                SourceParameterIds = new Dictionary<long, long> { [Caption] = sourceCaption },
            },
        };
        var nested = new NestedFamilyData(new LoadedFamily(Loaded, 1, 5, Pairs), data, Formulas(new WideBlockWalker.Walk()));

        var (shape, refusal) = FamilyNested.Prepare(nested, null!);

        Assert.Null(shape);
        Assert.Contains("a text it passes on differs between its types", refusal!.Detail);
    }

    // A text that only a formula reads and the types give differently is that of the symbol; without it, it would be that of the
    // document.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ATextThatDiffersBetweenTheTypesIsTakenFromTheSymbol(bool held)
    {
        var shape = Shape([(0.5, 3)]);
        shape.TypedTexts = [Caption];
        var host = Host((Saved, 0.5));
        if (held) host = host with { Symbols = [host.Symbols![0] with { Texts = new Dictionary<long, string> { [HostCaption] = "b" } }] };

        var (values, refusal) = Values(shape, host);

        Assert.Equal(held, values != null);
        if (!held) Assert.Contains("differs between the types of its family", refusal!.Detail);
    }

    // The default elevation only says where a new instance is put: types that differ in it are no different instances.
    [Fact]
    public void TypesThatDifferInTheDefaultElevationAloneAreOne()
    {
        const long Elevation = (long)RvtIO.BuiltIns.BuiltInParameter.FAMILY_WPB_DEFAULT_ELEVATION;
        var shape = Shape([(0.5, 3)]);
        IReadOnlyDictionary<long, double> Type(long id, double value) => new Dictionary<long, double> { [id] = value };
        NestedShape With(long id) => new()
        {
            Link = shape.Link, Model = shape.Model, Formulas = shape.Formulas, TypeValues = shape.TypeValues,
            Types = [Type(id, 3), Type(id, 4)],
        };
        var none = new Dictionary<long, double>();

        Assert.NotNull(FamilyNested.Untyped(With(Elevation), none, none, saved: true));
        Assert.Null(FamilyNested.Untyped(With(Depth), none, none, saved: true));
    }

    // Where a formula, a dimension or an instance inside is given the default elevation, a shape may follow it.
    [Theory]
    [InlineData("formula")]
    [InlineData("dimension")]
    [InlineData("instance")]
    public void ADefaultElevationThatIsGivenOnTellsTypesApart(string use)
    {
        const long Elevation = (long)RvtIO.BuiltIns.BuiltInParameter.FAMILY_WPB_DEFAULT_ELEVATION;
        var shape = Shape([(0.5, 3)]);
        var walk = new WideBlockWalker.Walk();
        if (use == "formula")
            walk.Captures.Add(new("formula-reference", default, Elevation, 0, null, false, 0, "ParameterExpression", "formula-reference"));
        var used = new NestedShape
        {
            Link = shape.Link, Formulas = Formulas(walk), TypeValues = shape.TypeValues,
            Model = use == "dimension" ? new FamilyModel([new(0, true)], [new([new(0, 1)], Elevation, 1, 0, Solid)], []) : shape.Model,
            Inner = use == "instance"
                ? new NestedInner(null!, SyntheticFamily.Leaf() with { Associations = [new(Instance, HostWidth, Elevation)] }) : null,
        };

        Assert.False(FamilyNested.OnlyPlaces(used, Elevation));
    }

    // Two texts of the symbol that give one text differently are no more the one of the record order.
    [Theory]
    [InlineData("x", "x", null)]
    [InlineData("x", "y", "two parameters of the symbol give parameter")]
    public void TwoTextsOfTheSymbolThatGiveOneTextAreRefusedWhenTheyDiffer(string first, string second, string? detail)
    {
        var host = Host((Saved, 0.5));
        host = host with
        {
            Symbols = [host.Symbols![0] with { Texts = new Dictionary<long, string> { [HostCaption] = first, [HostCaptionToo] = second } }],
        };

        var (values, refusal) = Values(Shape([(0.5, 3)]), host);

        if (detail == null) Assert.NotNull(values);
        else Assert.Contains(detail, refusal!.Detail);
    }

    // Which way the angle turns a profile is verified with Revit for a path that runs back along x only.
    [Theory]
    [InlineData(0, -1, true)]
    [InlineData(0, 1, false)]
    [InlineData(1, -1, false)]
    public void TheProfileIsTurnedOnlyOnAPathThatRunsBackAlongX(int axis, int way, bool turns)
    {
        var sweep = new FamilySweep(Solid, 1, [new(1, 0, 0), new(0, 0, 0)], [new(axis, way)], false, 0, [], null, null);
        var model = new FamilyModel([new(0, true), new(1, true)], [], []) { Sweeps = [sweep] };
        var records = SyntheticFamily.Leaf() with
        {
            Associations = [new(Solid, (long)BuiltInParameter.PROFILE_ANGLE, Angle)],
        };

        // Only along x do the two points of this path differ in the one coordinate it runs along.
        if (axis != 0) model = model with { Variables = [new(0, true), new(0, true)] };

        Assert.Equal(turns ? Angle : null, FamilyNested.TurnedProfile(model, records));
    }

    // A text that no formula of the loaded family reads and that it passes on to nothing shapes nothing.
    [Theory]
    [InlineData(false, "nothing", 0)]
    [InlineData(true, "nothing", 1)]
    [InlineData(false, "an element", 1)]
    [InlineData(false, "a symbol", 1)]
    public void ATextTheLoadedFamilyDoesNothingWithGivesItNothing(bool read, string passed, int left)
    {
        var walk = new WideBlockWalker.Walk();
        if (read)
            walk.Captures.Add(new("formula-reference", default, Caption, 0, null, false, 0, "ParameterExpression", "formula-reference"));
        var records = SyntheticFamily.Leaf() with
        {
            Associations = passed == "an element" ? [new(30, HostCaption, Caption)] : [],
            Symbols = [new FamilySymbolRecord(Other, Loaded, passed == "a symbol" ? [new(Other, HostCaption, Caption)] : [],
                new Dictionary<int, FamilyLocalPlane>())],
        };
        var data = new FamilyData { Elements = [], Records = records };
        var nested = new NestedFamilyData(new LoadedFamily(Loaded, 1, 5, Pairs), data, Formulas(walk));
        var host = Host((Saved, 0.5)) with
        {
            Associations = [new(Instance, HostCaption, Caption)],
            Instances = [new(Instance, Saved, Saved, [0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], 0, Shown: true)],
        };
        var types = new RvtFamilyTypes(0, [new("T", [new Parameter { Id = (int)Caption, StorageType = StorageType.String, Value = "a" }])]);

        Assert.Equal(left, FamilyNested.WithoutIdleTexts(host, [nested], types).Associations.Count);
    }

    // A host text that the saved family ignores is idle only per active shape: when a type chooses another family whose
    // formula reads the same caption, the association is kept; a family that does not read it, or is not selected, is idle.
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void ATextIsKeptOnlyWhereAnActiveShapeReadsIt(bool chosenSelected, bool chosenReads, bool kept)
    {
        var (host, saved, chosen, types) = SelectableText(chosenReads, chosenSelected);

        var cleaned = FamilyNested.WithoutIdleTexts(host, [saved, chosen], types);

        Assert.Equal(kept, cleaned.Associations.Any(a => a.ElementPropertyId == HostCaption));
        Assert.Equal(kept, cleaned.HostTexts.ContainsKey(Caption));
    }

    [Fact]
    public void AChooserOnTheSymbolKeepsTheCaptionUsedByTheSelectedFamily()
    {
        var (host, saved, chosen, types) = SelectableText(chosenReads: true, chosenSelected: true);
        var chooser = host.Associations.Single(a => a.ElementPropertyId == -1);
        host = host with
        {
            Associations = [.. host.Associations.Where(a => a != chooser)],
            Symbols = [.. host.Symbols!.Select(symbol => symbol.Id == Saved ? symbol with { Associations = [chooser] } : symbol)],
        };

        var cleaned = FamilyNested.WithoutIdleTexts(host, [saved, chosen], types);

        Assert.Contains(cleaned.Associations, a => a.ElementPropertyId == HostCaption);
        Assert.Equal("given", Assert.Single(cleaned.HostTexts[Caption]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MatchingSymbolBindingsSurvivePruningEvenWhenOnlyTheSavedFamilyReadsTheText(bool chosenReads)
    {
        var (host, saved, chosen, types) = SelectableText(chosenReads, chosenSelected: true);
        var walk = new WideBlockWalker.Walk();
        walk.Captures.Add(new("formula-reference", default, Caption, 0, null, false, 0, "ParameterExpression", "formula-reference"));
        saved = saved with { Formulas = new FamilyFormulas(null!, walk, saved.Formulas.Declarations.ToDictionary(), []) };
        chosen = chosen with { Link = chosen.Link with { HostToNested = new Dictionary<long, long> { [HostCaption] = 14 } } };
        host = host with
        {
            Associations = [.. host.Associations.Where(a => a.ElementPropertyId == -1)],
            Symbols = [.. host.Symbols!.Select(symbol => symbol with { Associations = [new(symbol.Id, HostCaption, Caption)] })],
        };
        var cleaned = FamilyNested.WithoutIdleTexts(host, [saved, chosen], types);
        var selected = cleaned.Symbols!.Single(symbol => symbol.Id == Other);
        Assert.Single(cleaned.Symbols!.Single(symbol => symbol.Id == Saved).Associations);
        Assert.Equal(chosenReads, selected.Associations.Count != 0);
        var values = new Dictionary<long, double>();
        var shape = new NestedShape
        {
            Link = chosen.Link, Model = new FamilyModel([], [], []), Formulas = chosen.Formulas,
            TypeValues = values, Types = [values], Matched = [(Solid, default, new GeoFace([0, 0, 0], [0, 0, 1]))],
        };
        var was = new NestedShape { Link = saved.Link, Model = shape.Model, Formulas = saved.Formulas, TypeValues = values };
        var placement = new FamilyPlacement(Instance, Saved, Saved, [], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], null);

        Assert.NotNull(FamilyNested.Swapped(shape, was, saved, chosen, selected, placement, cleaned, null));
    }

    // Only a type that chooses another family reads the caption: the saved symbol keeps its binding for it, and its sibling,
    // which no instance is saved with, loses the same binding as idle. The two still switch.
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "has other parameters associated")]
    public void SymbolsOfTheSameBindingsSwitchWhereOnlyAnotherFamilyReadsTheText(bool siblingBound, string? detail)
    {
        const int Sibling = 12;
        var (host, saved, chosen, types) = SelectableText(chosenReads: true, chosenSelected: true);
        host = host with
        {
            Associations = [.. host.Associations.Where(a => a.ElementPropertyId == -1)],
            Symbols =
            [
                .. host.Symbols!.Select(symbol => symbol.Id == Saved
                    ? symbol with { Associations = [new(Saved, HostCaption, Caption)] } : symbol),
                new FamilySymbolRecord(Sibling, Loaded, siblingBound ? [new(Sibling, HostCaption, Caption)] : [],
                    new Dictionary<int, FamilyLocalPlane>()),
            ],
        };
        types = new RvtFamilyTypes(0, [.. types.Types, new("Sibling",
        [
            new Parameter { Id = (int)Caption, StorageType = StorageType.String, Value = "given" },
            new Parameter { Id = (int)Choice, StorageType = StorageType.Integer, Value = Sibling },
        ])]);
        var cleaned = FamilyNested.WithoutIdleTexts(host, [saved, chosen], types);
        Assert.Empty(cleaned.Symbols!.Single(symbol => symbol.Id == Sibling).Associations);
        var numbers = new Dictionary<long, double>();
        var shape = new NestedShape
        {
            Link = saved.Link, Model = new FamilyModel([], [], []), Formulas = saved.Formulas,
            TypeValues = numbers, Types = [numbers],
        };

        var (values, refusal) = Values(shape, cleaned, (Caption, 0), (Choice, Sibling));

        if (detail == null) Assert.NotNull(values);
        else Assert.Contains(detail, refusal!.Detail);
    }

    // The association kept for the chosen family gives it the host text by the caption of the same name.
    [Fact]
    public void AKeptTextReachesTheChosenShapeThatReadsIt()
    {
        var (host, saved, chosen, types) = SelectableText(chosenReads: true, chosenSelected: true);
        var cleaned = FamilyNested.WithoutIdleTexts(host, [saved, chosen], types);
        var shape = new NestedShape
        {
            Link = chosen.Link, Model = new FamilyModel([], [], []), Formulas = chosen.Formulas,
            TypeValues = new Dictionary<long, double>(), Matched = [(Solid, default, new GeoFace([0, 0, 0], [0, 0, 1]))],
        };
        var was = new NestedShape
        {
            Link = saved.Link, Model = new FamilyModel([], [], []), Formulas = saved.Formulas,
            TypeValues = new Dictionary<long, double>(),
        };
        var symbol = cleaned.Symbols!.Single(item => item.Id == Other);
        var placement = new FamilyPlacement(Instance, Saved, Saved, [], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], null);

        var swapped = FamilyNested.Swapped(shape, was, saved, chosen, symbol, placement, cleaned, null);

        Assert.NotNull(swapped);
        Assert.Equal(14, swapped!.Link.HostToNested[HostCaption]);
    }

    // A binding of an instance no type shows moves nothing where its loaded family reads the parameter only to show or hide
    // elements, or not at all.
    [Theory]
    [InlineData("unread", true)]
    [InlineData("shows", true)]
    [InlineData("dimension", false)]
    [InlineData("shows and more", false)]
    [InlineData("passed on", false)]
    [InlineData("formula", false)]
    [InlineData("records unread", false)]
    [InlineData("unpaired", false)]
    [InlineData("wide id", false)]
    [InlineData("shown instance", false)]
    [InlineData("other master", false)]
    [InlineData("undefined", false)]
    public void ABindingThatOnlyShowsOrHidesMovesNothing(string use, bool shapeless)
    {
        const long Bound = 500;
        long Own = use == "wide id" ? 1L << 40 : 501;
        var shows = new FamilyAssociation(80, (long)BuiltInParameter.IS_VISIBLE_PARAM, Own);
        var walk = new WideBlockWalker.Walk();
        if (use == "formula")
            walk.Captures.Add(new("formula-reference", default, Own, 0, null, false, 0, "ParameterExpression", "formula-reference"));
        var inside = SyntheticFamily.Leaf() with
        {
            UsedParameters = use == "records unread" ? null : use is "unread" or "wide id" or "shown instance" or "other master" or "undefined" ? new HashSet<long>() : new HashSet<long> { Own },
            Associations = use is "shows" or "passed on" ? [shows]
                : use == "shows and more" ? [shows, new(81, 502, Own)] : [],
            Symbols = use == "passed on"
                ? [new FamilySymbolRecord(82, 997, [new(82, 503, Own)], new Dictionary<int, FamilyLocalPlane>())] : [],
        };
        var loaded = new NestedFamilyData(
            new LoadedFamily(Loaded, 1, 5, use == "unpaired" ? new Dictionary<long, long>() : new Dictionary<long, long> { [Bound] = Own }),
            new FamilyData { Elements = [], Records = inside },
            new FamilyFormulas(null!, walk, use == "undefined" ? [] : new Dictionary<long, FamilyFormulas.Row>
            {
                [Own] = new(Own, StorageType.Integer, null, false, new(1)),
            }, []));
        var host = SyntheticFamily.Leaf() with
        {
            Associations = [new(Instance, Bound, Choice)],
            Instances = [new(Instance, Saved, use == "other master" ? Other : Saved, [0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], 0,
                Shown: use == "shown instance")],
            Symbols = [new FamilySymbolRecord(Saved, Loaded, [], new Dictionary<int, FamilyLocalPlane>())],
        };

        Assert.Equal(shapeless, FamilyNested.ShapelessBindings(host, [loaded]).Contains((Instance, Bound)));
    }

    // A saved family and a family a type may choose for its instance: the chosen family's caption is of another id and is
    // read by a formula; the saved family has no use for the text.
    private static (FamilyRecords Host, NestedFamilyData Saved, NestedFamilyData Chosen, RvtFamilyTypes Types) SelectableText(
        bool chosenReads, bool chosenSelected)
    {
        const long ChosenCaption = 14, ChosenFamily = 998;
        var savedType = new RvtFamilyType("", [new Parameter(new Definition { Id = (int)Caption, Name = "Caption" })
            { Id = (int)Caption, StorageType = StorageType.String, Value = "saved" }]);
        var chosenType = new RvtFamilyType("", [new Parameter(new Definition { Id = (int)ChosenCaption, Name = "Caption" })
            { Id = (int)ChosenCaption, StorageType = StorageType.String, Value = "chosen" }]);
        var saved = new NestedFamilyData(new LoadedFamily(Loaded, 1, 5, new Dictionary<long, long> { [HostCaption] = Caption }),
            new FamilyData { Elements = [], Types = new(0, [savedType]), Records = SyntheticFamily.Leaf() with { Associations = [] } },
            new FamilyFormulas(null!, new WideBlockWalker.Walk(), new Dictionary<long, FamilyFormulas.Row>
            {
                [Caption] = new(Caption, StorageType.String, null, false, new(Text: "saved")) { Name = "Caption" },
            }, []));
        var walk = new WideBlockWalker.Walk();
        if (chosenReads)
            walk.Captures.Add(new("formula-reference", default, ChosenCaption, 0, null, false, 0, "ParameterExpression", "formula-reference"));
        var chosen = new NestedFamilyData(new LoadedFamily(ChosenFamily, 1, 5, new Dictionary<long, long>()),
            new FamilyData { Elements = [], Types = new(0, [chosenType]), Records = SyntheticFamily.Leaf() with { Associations = [] } },
            new FamilyFormulas(null!, walk, new Dictionary<long, FamilyFormulas.Row>
            {
                [ChosenCaption] = new(ChosenCaption, StorageType.String, null, false, new(Text: "chosen")) { Name = "Caption" },
            }, []));
        var host = SyntheticFamily.Leaf() with
        {
            Associations = [new(Instance, HostCaption, Caption), new(Instance, -1, Choice)],
            Instances = [new(Instance, Saved, Saved, [0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], 0, Shown: true)],
            Symbols =
            [
                new FamilySymbolRecord(Saved, Loaded, [], new Dictionary<int, FamilyLocalPlane>()),
                new FamilySymbolRecord(Other, ChosenFamily, [], new Dictionary<int, FamilyLocalPlane>()),
            ],
        };
        var types = new RvtFamilyTypes(0,
        [
            new("T", [
                new Parameter { Id = (int)Caption, StorageType = StorageType.String, Value = "given" },
                new Parameter { Id = (int)Choice, StorageType = StorageType.Integer, Value = chosenSelected ? Other : Saved },
            ]),
        ]);
        return (host, saved, chosen, types);
    }

    // The sweep runs along x through the origin: the profile its symbol has a quarter turned is the whole family turned about it.
    [Fact]
    public void TheAngleOfTheProfileTheSymbolHasTurnsTheInstanceAboutItsPath()
    {
        var shape = Shape([(0.5, 3)], turned: true);
        var host = Host(Math.PI / 2, (Saved, 0.5));

        var placement = FamilyNested.Turned(shape, Placement(), host);

        Assert.Equal([[1, 0, 0], [0, 0, -1], [0, 1, 0]], placement.Basis);
        Assert.Null(Values(shape, host).Refusal);
    }

    // The instance is turned once, so a type that chooses a symbol with the profile turned another way is not computed.
    [Fact]
    public void ATypeWhoseSymbolTurnsTheProfileAnotherWayIsRefused()
    {
        var shape = Shape([(0.5, 3)], turned: true);
        var other = new FamilySymbolRecord(Other, Loaded, [], new Dictionary<int, FamilyLocalPlane>())
        {
            Values = new Dictionary<long, double> { [HostWidth] = 0.5, [HostAngle] = 0 },
        };
        var saved = Host(Math.PI / 2, (Saved, 0.5));
        var host = saved with { Symbols = [.. saved.Symbols!, other], Associations = [new(Instance, -1, Choice)] };

        var (values, refusal) = Values(shape, host, (Choice, Other));

        Assert.Null(values);
        Assert.Contains("turns its profile", refusal!.Detail);
    }

    // Turning the instance turns the profile only about a path through the origin, and a type may move the path off it.
    [Theory]
    [InlineData(0.5, false)]
    [InlineData(0.7, true)]
    public void ATypeThatMovesThePathOffTheOriginIsRefused(double width, bool refused)
    {
        var shape = Shape([(width, 3)], turned: true, lifted: true);
        var host = Host(Math.PI / 2, (Saved, width));

        var (_, refusal) = Values(shape, host);

        Assert.Equal(refused, refusal?.Detail.Contains("beside its origin") ?? false);
    }

    // A symbol holds the whole number of a yes/no or a count beside the real one, which is then zero: the instance has the whole.
    [Fact]
    public void AWholeNumberTheSymbolHoldsIsTheNumberOfTheInstance()
    {
        var host = WithWholes(Host((Saved, 0.5)), (HostCount, 3));

        Assert.Equal(3, Values(Shape([(0.5, 3)]), host).Values![Count]);
        Assert.Equal(1, Values(Shape([(0.5, 3)]), Host((Saved, 0.5))).Values![Count]);
    }

    // A real number and a whole one of one id are two numbers: each is taken by the storage of the parameter of the loaded family.
    [Fact]
    public void ARealNumberIsNotTakenForAWholeOneNorAWholeOneForARealOne()
    {
        var host = WithWholes(Host((Saved, 0.5)), (HostCount, 3), (HostWidth, 9));
        host = host with { Symbols = [host.Symbols![0] with { Values = new Dictionary<long, double> { [HostWidth] = 0.5, [HostCount] = 7 } }] };

        var values = Values(Shape([(0.5, 3)]), host).Values!;

        Assert.Equal(3, values[Count]);
        Assert.Equal(0.5, values[Width]);
        // The real number a symbol holds for a whole parameter is the zero beside its whole, and is not taken for it.
        host = host with { Symbols = [host.Symbols![0] with { Wholes = new Dictionary<long, long>() }] };
        Assert.Equal(1, Values(Shape([(0.5, 3)]), host).Values![Count]);
    }

    // A whole number of the symbol tells the types of the loaded family apart that its real numbers do not.
    [Fact]
    public void AWholeNumberTheSymbolHoldsTellsTypesApart()
    {
        var shape = TypesByCount();
        var host = WithWholes(Host((Saved, 0.5)), (HostCount, 2));

        Assert.Equal(4, Values(shape, host).Values![Depth]);
        Assert.Contains("2 types", Values(shape, Host((Saved, 0.5))).Refusal!.Detail);
    }

    // A chosen symbol that holds no whole number tells no type apart: only the saved symbol is taken for the type of the saved state.
    [Fact]
    public void ASymbolThatHoldsNoWholeNumberTellsNoTypeApart()
    {
        var shape = TypesByCount();
        var host = Host((Saved, 0.5), (Other, 0.5)) with { Associations = [new(Instance, -1, Choice)] };
        host = host with { Symbols = [host.Symbols![0] with { Wholes = new Dictionary<long, long> { [HostCount] = 2 } }, host.Symbols[1]] };

        Assert.Equal(4, Values(shape, host, (Choice, Saved)).Values![Depth]);
        Assert.Contains("2 types", Values(shape, host, (Choice, Other)).Refusal!.Detail);
    }

    // A whole number that is measured is given by no symbol.
    [Fact]
    public void AMeasuredWholeNumberIsGivenByNoSymbol()
    {
        var shape = Shape([(0.5, 3)]);
        shape = new NestedShape
        {
            Link = shape.Link, Model = shape.Model, TypeValues = shape.TypeValues, Types = shape.Types,
            Formulas = new FamilyFormulas(null!, new WideBlockWalker.Walk(), new Dictionary<long, FamilyFormulas.Row>
            {
                [Width] = new(Width, StorageType.Double, null, false, new(9)),
                [Depth] = new(Depth, StorageType.Double, null, false, new(9)),
                [Angle] = new(Angle, StorageType.Double, null, false, new(0)),
                [Caption] = new(Caption, StorageType.String, null, false, new(Text: "a")),
                [Count] = new(Count, StorageType.Integer, null, true, new(1)),
            }, []),
        };

        var (values, refusal) = Values(shape, WithWholes(Host((Saved, 0.5)), (HostCount, 3)));

        // A measured number is given by no one: it is not the whole of the symbol.
        Assert.Null(values);
        Assert.Equal("underdetermined", refusal!.Code);
    }

    // A length that the loaded family only measures and that no formula reads is given by no one and keeps no type from it.
    [Fact]
    public void AMeasuredLengthThatNoFormulaReadsIsLeftOut()
    {
        const long Gap = 900;
        var shape = Shape([(0.5, 3)]);
        shape = new NestedShape
        {
            Link = shape.Link, Model = shape.Model, TypeValues = shape.TypeValues, Types = shape.Types,
            Formulas = new FamilyFormulas(null!, new WideBlockWalker.Walk(), new Dictionary<long, FamilyFormulas.Row>
            {
                [Width] = new(Width, StorageType.Double, null, false, new(9)),
                [Depth] = new(Depth, StorageType.Double, null, false, new(9)),
                [Angle] = new(Angle, StorageType.Double, null, false, new(0)),
                [Caption] = new(Caption, StorageType.String, null, false, new(Text: "a")),
                [Count] = new(Count, StorageType.Integer, null, false, new(3)),
                [Gap] = new(Gap, StorageType.Double, null, true, new(2)),
            }, []),
        };

        var (values, refusal) = Values(shape, WithWholes(Host((Saved, 0.5)), (HostCount, 3)));

        Assert.Null(refusal);
        Assert.DoesNotContain(Gap, values!.Keys);
    }

    // Two parameters of the host that give one text of the loaded family give it one only where they give the same.
    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public void TwoTextsOfTheHostForOneParameterAreRefusedWhereTheyDiffer(int second, bool refused)
    {
        const long One = 301, Two = 302;
        var host = Host((Saved, 0.5)) with
        {
            Associations = [new(Instance, HostCaption, One), new(Saved, HostCaption, Two)],
            HostTexts = new Dictionary<long, IReadOnlyList<string>> { [One] = ["a", "b"], [Two] = ["a", "b"] },
        };
        host = host with { Associations = [host.Associations[0]], Symbols = [host.Symbols![0] with { Associations = [new(Saved, HostCaption, Two)] }] };

        var (values, refusal) = Values(Shape([(0.5, 3)]), host, (One, 0), (Two, second));

        Assert.Equal(refused, values == null);
        if (refused) Assert.Contains($"two parameters of the host give parameter {Caption}", refusal!.Detail);
    }

    // A text of the saved symbol that a formula reads and the chosen symbol does not hold would be that of the document.
    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(false, false, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    public void AChosenTypeWithoutATextTheSavedOneHoldsIsRefusedWhereAFormulaReadsIt(bool read, bool held, bool given, bool refused)
    {
        const long One = 301;
        var walk = new WideBlockWalker.Walk();
        if (read) walk.Captures.Add(new("formula-reference", default, Caption, 0, null, false, 0, "ParameterExpression", "formula-reference"));
        var shape = Shape([(0.5, 3), (0.7, 3)]);
        shape = new NestedShape { Link = shape.Link, Model = shape.Model, Formulas = Formulas(walk), TypeValues = shape.TypeValues, Types = shape.Types };
        var host = Host((Saved, 0.5), (Other, 0.7));
        var text = new Dictionary<long, string> { [HostCaption] = "b" };
        host = host with
        {
            Associations = given ? [new(Instance, -1, Choice), new(Instance, HostCaption, One)] : [new(Instance, -1, Choice)],
            HostTexts = new Dictionary<long, IReadOnlyList<string>> { [One] = ["c"] },
            Symbols = [host.Symbols![0] with { Texts = text }, held ? host.Symbols[1] with { Texts = text } : host.Symbols[1]],
        };

        var (values, refusal) = Values(shape, host, (Choice, Other), (One, 0));

        Assert.Equal(refused, values == null);
        if (refused) Assert.Contains("may not change what the instance has", refusal!.Detail);
        Assert.NotNull(Values(shape, host, (Choice, Saved), (One, 0)).Values);
    }

    private static FamilyRecords WithWholes(FamilyRecords host, params (long Id, long Value)[] wholes) =>
        host with { Symbols = [.. host.Symbols!.Select(symbol => symbol with { Wholes = wholes.ToDictionary(whole => whole.Id, whole => whole.Value) })] };

    // Two types of one width that differ in the depth and in the count.
    private static NestedShape TypesByCount()
    {
        var shape = Shape([(0.5, 3)]);
        IReadOnlyDictionary<long, double> one = new Dictionary<long, double> { [Width] = 0.5, [Depth] = 3, [Angle] = 0, [Count] = 1 };
        IReadOnlyDictionary<long, double> two = new Dictionary<long, double> { [Width] = 0.5, [Depth] = 4, [Angle] = 0, [Count] = 2 };
        return new NestedShape { Link = shape.Link, Model = shape.Model, Formulas = shape.Formulas, TypeValues = two, Types = [one, two] };
    }

    private static readonly Dictionary<long, long> Pairs = new()
    {
        [HostWidth] = Width, [HostAngle] = Angle, [HostCaption] = Caption, [HostCount] = Count, [HostCaptionToo] = Caption,
    };

    private static FamilyFormulas Formulas(WideBlockWalker.Walk walk) => new(null!, walk, new Dictionary<long, FamilyFormulas.Row>
    {
        [Width] = new(Width, StorageType.Double, null, false, new(9)),
        [Depth] = new(Depth, StorageType.Double, null, false, new(9)),
        [Angle] = new(Angle, StorageType.Double, null, false, new(0)),
        [Caption] = new(Caption, StorageType.String, null, false, new(Text: "a")),
        [Count] = new(Count, StorageType.Integer, null, false, new(1)),
    }, []);

    // A square of 1 about the x axis, swept back along it from 1 to 0; its profile turned by the parameter Angle. A lifted path
    // stands as far above the origin as the width is over a half.
    private static NestedShape Shape(IReadOnlyList<(double Width, double Depth)> types, bool turned = false, bool lifted = false)
    {
        FamilyVariable[] variables = [new(0, true), new(1, true), new(-0.5, true), new(0.5, true), new(0, false)];
        FamilyEquation[] equations = [new([new(4, 1), new(2, -1)], Width, 1, 0, Solid)];
        int height = lifted ? 4 : 0;
        var sweep = new FamilySweep(Solid, 1, [new(1, 0, height), new(0, 0, height)], [new(0, -1)], false, 0,
            [[new(0, 2, 2), new(0, 3, 2), new(0, 3, 3), new(0, 2, 3)]], null, null);
        return new NestedShape
        {
            Link = new(Loaded, 1, 5, Pairs),
            Model = turned ? new FamilyModel(variables, equations, []) { Sweeps = [sweep] } : new FamilyModel([], [], []),
            Formulas = Formulas(new WideBlockWalker.Walk()),
            TypeValues = new Dictionary<long, double> { [Width] = types[0].Width, [Depth] = types[0].Depth, [Angle] = 0 },
            Types = [.. types.Select(type => new Dictionary<long, double>
            {
                [Width] = type.Width, [Depth] = type.Depth, [Angle] = 0,
            })],
            TurnedBy = turned ? Angle : null,
        };
    }

    private static FamilyRecords Host(params (int Id, double Width)[] symbols) => Host(null, symbols);

    private static FamilyRecords Host(double? angle, params (int Id, double Width)[] symbols) => SyntheticFamily.Leaf() with
    {
        Associations = [],
        Symbols = [.. symbols.Select(symbol => new FamilySymbolRecord(symbol.Id, Loaded, [], new Dictionary<int, FamilyLocalPlane>())
        {
            Values = angle is double turn
                ? new Dictionary<long, double> { [HostWidth] = symbol.Width, [HostAngle] = turn }
                : new Dictionary<long, double> { [HostWidth] = symbol.Width },
        })],
    };

    private static FamilyPlacement Placement() =>
        new(Instance, Saved, Saved, [0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], null);

    private static (IReadOnlyDictionary<long, double>? Values, RvtFamilyRefusal? Refusal) Values(NestedShape shape,
        FamilyRecords host, params (long Id, double Value)[] values) =>
        FamilyNested.Values(shape, Placement(), host, values.ToDictionary(value => value.Id, value => value.Value));
}
