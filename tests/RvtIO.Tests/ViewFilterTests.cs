using System.Text;
using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;
using static RvtIO.Model.ParameterFilter;

namespace RvtIO.Tests;

/// <summary>The filters of a view: reading them from the stored objects, deciding which elements a filter selects, and the
/// elements a view then leaves out.</summary>
public class ViewFilterTests
{
    private const int PipeCategory = (int)BuiltInCategory.OST_PipeCurves, FittingCategory = (int)BuiltInCategory.OST_PipeFitting,
        WallCategory = (int)BuiltInCategory.OST_Walls, Classification = (int)BuiltInParameter.RBS_SYSTEM_CLASSIFICATION_PARAM;
    private const int ViewId = 900, FilterId = 800, OtherFilterId = 801;

    // Class tags of the stored objects.
    private const int CategoryRule = 1868, AndData = 2356, OrData = 2357, ParameterData = 1350, StringRuleClass = 1896,
        Provider = 2894, InverseRule = 1879, IntegerRule = 1878, NumericEquals = 1880;

    // ---- reading the filter element

    [Fact]
    public void AFilterElementIsReadWithItsCategoriesAndItsStringRule()
    {
        var filter = ReadFilter(Words(2, PipeCategory, FittingCategory), AndData,
        [
            AndObject(ParameterData), ParameterObject(StringRuleClass), StringRule(StringContains, "Cold"), ProviderObject(Classification),
        ]);

        Assert.Equal(new[] { PipeCategory, FittingCategory }, filter.Categories.OrderByDescending(id => id));
        var all = Assert.IsType<Node>(filter.Root);
        Assert.Equal(NodeKind.All, all.Kind);
        var rules = Assert.Single(all.Children!);
        Assert.Equal(NodeKind.All, rules.Kind);
        var rule = Assert.Single(rules.Children!);
        Assert.Equal(NodeKind.StringRule, rule.Kind);
        Assert.Equal(Classification, rule.ParameterId);
        Assert.Equal(StringContains, rule.Evaluator);
        Assert.Equal("Cold", rule.Text);
        Assert.False(rule.OfType);
    }

    [Fact]
    public void ReadingTheFilterKeepsWhatTheWalkReadsFromTheOtherQueuedObjects()
    {
        // An empty cell list (653) queued beside the filter objects: the compact export asks which cells an element has.
        var result = ReadFilterElement(Words(1, PipeCategory), AndData, [AndObject(ParameterData), ParameterObject(653), Words(0)]);

        Assert.True(result!.TailWalkComplete);
        Assert.NotNull(result.ParameterFilter);
        Assert.NotNull(result.CellClasses);
    }

    [Fact]
    public void ABrowserWorkerLeavesARecordItsAnswerCannotCarryToTheReader()
    {
        byte[] block = Block(2892, FilterElementPayload(Words(1, PipeCategory), AndData,
            [AndObject(ParameterData), ParameterObject(653), Words(0)]));

        byte[] answer = RvtFileReader.DecodeBrowserParameterBatch(BrowserBatch.Of(group: 5, block));

        // A parameter filter is not part of the answer's format: the answer only names the owner.
        Assert.Equal(BitConverter.GetBytes(~5), BrowserBatch.Records(answer));
    }

    [Fact]
    public void AnInverseRuleIsReadAsTheNegationOfItsInnerRule()
    {
        var filter = ReadFilter(Words(1, PipeCategory), AndData,
        [
            AndObject(ParameterData), ParameterObject(InverseRule), Pointer(StringRuleClass),
            StringRule(StringEquals, "Waste"), ProviderObject(Classification),
        ]);

        var not = Assert.Single(Assert.Single(filter.Root!.Children!).Children!);
        Assert.Equal(NodeKind.Not, not.Kind);
        Assert.Equal("Waste", Assert.Single(not.Children!).Text);
    }

    [Fact]
    public void ALogicalOrOfTwoRulesKeepsBothAndTheDataInvertedFlag()
    {
        var filter = ReadFilter(Words(1, PipeCategory), OrData,
        [
            Concat([1], Words(2), Pointer(ParameterData), Pointer(ParameterData)), // or: inverted, two filters
            ParameterObject(StringRuleClass), ParameterObject(StringRuleClass),
            StringRule(StringContains, "a"), StringRule(StringBeginsWith, "b"),
            ProviderObject(Classification), ProviderObject(Classification),
        ]);

        Assert.Equal(NodeKind.Any, filter.Root!.Kind);
        Assert.True(filter.Root.Inverted);
        Assert.Equal(new[] { "a", "b" }, filter.Root.Children!.Select(child => Assert.Single(child.Children!).Text));
    }

    [Fact]
    public void AFilterWithoutRulesSelectsEveryElementOfItsCategories()
    {
        var filter = ReadFilter(Words(1, PipeCategory), combination: null, []);

        Assert.Null(filter.Root);
        Assert.True(filter.Matches(Item(1, PipeCategory, text: null)));
        Assert.False(filter.Matches(Item(1, WallCategory, text: null)));
    }

    [Fact]
    public void ARuleOfAnotherTypeIsKeptAsUnsupportedAndDecidesNothing()
    {
        var filter = ReadFilter(Words(1, PipeCategory), AndData,
        [
            AndObject(ParameterData), ParameterObject(IntegerRule),
            Concat(Pointer(Provider), Pointer(NumericEquals), Words(5)), // value provider, evaluator, value
            ProviderObject(Classification),
        ]);

        Assert.Equal(NodeKind.Unsupported, Assert.Single(Assert.Single(filter.Root!.Children!).Children!).Kind);
        Assert.Null(filter.Matches(Item(1, PipeCategory, "Domestic Cold Water")));
        Assert.False(filter.Matches(Item(1, WallCategory, "Domestic Cold Water")));
    }

    [Fact]
    public void AStringRuleWithoutAValueProviderIsKeptAsUnsupported()
    {
        var filter = ReadFilter(Words(1, PipeCategory), AndData,
        [
            AndObject(ParameterData), ParameterObject(StringRuleClass),
            Concat(Pointer(NumericEquals), Pointer(StringContains), Text("Cold")), // the first object is no value provider
        ]);

        Assert.Equal(NodeKind.Unsupported, Assert.Single(Assert.Single(filter.Root!.Children!).Children!).Kind);
    }

    [Fact]
    public void AFilterWhoseObjectsAreNotAllReadIsNotKept()
    {
        var result = ReadFilterElement(Words(1, PipeCategory), AndData,
        [
            AndObject(ParameterData), ParameterObject(StringRuleClass), StringRule(StringContains, "Cold"),
            // the value provider is missing
        ]);

        Assert.NotNull(result);
        Assert.False(result.TailWalkComplete);
        Assert.Null(result.ParameterFilter);
    }

    // ---- the filters of a view

    [Fact]
    public void AViewListsItsFiltersWithTheirVisibilityAndSwitch()
    {
        var view = ReadView([(900, false, true), (901, true, true), (902, false, false)], categories: [-2003400]);

        Assert.Equal(new[] { new ViewFilterSetting(900, false, true), new ViewFilterSetting(901, true, true), new ViewFilterSetting(902, false, false) },
            view.ViewFilters);
        // The reading of the objects around the list is not disturbed.
        Assert.Equal(-2003400, Assert.Single(view.ViewHiddenCategories!));
        Assert.Equal(71, Assert.Single(view.ViewHiddenElements!));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AViewWithoutFiltersListsNone(bool emptyList)
    {
        var view = ReadView([], categories: [-2003400], queueOverrides: emptyList);

        Assert.Null(view.ViewFilters);
        Assert.Equal(-2003400, Assert.Single(view.ViewHiddenCategories!));
    }

    [Fact]
    public void ASwitchThatIsNeitherZeroNorOneEndsTheList()
    {
        var view = ReadView([(900, false, true), (901, true, true)], categories: [-2003400], badFlagAt: 1);

        Assert.Equal(new[] { new ViewFilterSetting(900, false, true) }, view.ViewFilters);
    }

    // ---- which elements a filter selects

    [Theory]
    [InlineData(StringContains, "Domestic", "Domestic Cold Water", true)]
    [InlineData(StringContains, "domestic", "Domestic Cold Water", true)]
    [InlineData(StringContains, "Sanitary", "Domestic Cold Water", false)]
    [InlineData(StringBeginsWith, "Domestic", "Domestic Cold Water", true)]
    [InlineData(StringBeginsWith, "domestic", "Domestic Cold Water", true)]
    [InlineData(StringBeginsWith, "Cold", "Domestic Cold Water", false)]
    [InlineData(StringEndsWith, "water", "Domestic Cold Water", true)]
    [InlineData(StringEndsWith, "Domestic", "Domestic Cold Water", false)]
    [InlineData(StringEquals, "domestic cold water", "Domestic Cold Water", true)]
    [InlineData(StringEquals, "Domestic", "Domestic Cold Water", false)]
    // Greater, less and the like are not read.
    [InlineData(1892, "Domestic", "Domestic Cold Water", null)]
    public void AStringRuleComparesTheParameterTextWithoutRegardToCase(int evaluator, string text, string value, bool? expected)
    {
        var filter = new ParameterFilter(new HashSet<int> { PipeCategory }, Rule(evaluator, text));

        Assert.Equal(expected, filter.Matches(Item(1, PipeCategory, value)));
    }

    [Fact]
    public void AnElementOutsideTheCategoriesIsNotSelectedAndOneWithoutTheParameterIsUndecided()
    {
        var filter = new ParameterFilter(new HashSet<int> { PipeCategory }, Rule(StringContains, "Domestic"));

        Assert.False(filter.Matches(Item(1, WallCategory, "Domestic Cold Water")));
        Assert.False(filter.Matches(new Element { Id = 1 }));
        Assert.Null(filter.Matches(Item(1, PipeCategory, text: null)));
        var number = new Element { Id = 1, CategoryId = PipeCategory };
        number.Parameters.Add(new Parameter { Id = Classification, StorageType = StorageType.Integer, Value = 3 });
        Assert.Null(filter.Matches(number));
    }

    [Fact]
    public void ARuleOnTheTypeParameterIsUndecided()
    {
        var filter = new ParameterFilter(new HashSet<int> { PipeCategory },
            Rule(StringContains, "Domestic") with { OfType = true });

        Assert.Null(filter.Matches(Item(1, PipeCategory, "Domestic Cold Water")));
    }

    [Theory]
    // and: one false decides, an unknown otherwise leaves it open (1 holds, 0 does not, -1 is not decided)
    [InlineData(false, new[] { 1, 1 }, true)]
    [InlineData(false, new[] { 1, 0 }, false)]
    [InlineData(false, new[] { 1, -1 }, null)]
    [InlineData(false, new[] { 0, -1 }, false)]
    [InlineData(false, new int[0], true)]
    // or: one true decides
    [InlineData(true, new[] { 0, 0 }, false)]
    [InlineData(true, new[] { 0, 1 }, true)]
    [InlineData(true, new[] { 0, -1 }, null)]
    [InlineData(true, new[] { 1, -1 }, true)]
    [InlineData(true, new int[0], null)]
    public void LogicalDataDecidesAsAndOrDoesWithUnknownOnes(bool or, int[] answers, bool? expected)
    {
        var node = new Node(or ? NodeKind.Any : NodeKind.All, Children: answers.Select(Answer).ToList());

        Assert.Equal(expected, new ParameterFilter(new HashSet<int> { PipeCategory }, node).Matches(Item(1, PipeCategory, "x")));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    [InlineData(-1, -1)]
    public void ANegationTurnsADecidedAnswerAndKeepsAnUndecidedOne(int inner, int expected)
    {
        var rule = new ParameterFilter(new HashSet<int> { PipeCategory }, new Node(NodeKind.Not, Children: [Answer(inner)]));
        var data = new ParameterFilter(new HashSet<int> { PipeCategory }, Answer(inner) with { Inverted = true });
        var element = Item(1, PipeCategory, "x");

        Assert.Equal(Decided(expected), rule.Matches(element));
        Assert.Equal(Decided(expected), data.Matches(element));
    }

    // ---- which elements a view leaves out

    [Fact]
    public void AViewLeavesOutWhatAFilterThatIsOnAndNotShowingSelects()
    {
        var info = Info(
        [
            Item(10, PipeCategory, "Domestic Cold Water"), Item(11, FittingCategory, "Sanitary"), Item(12, PipeCategory, "Hydronic Supply"),
            Item(13, WallCategory, "Domestic Cold Water"), Item(14, PipeCategory, text: null),
        ], new ViewFilterSetting(FilterId, false, true));

        var hidden = ViewPhaseVisibility.HiddenInView(info, ViewId);

        // The wall is no pipe and the pipe without a system classification is not decided: both stay.
        Assert.Equal(new[] { 10, 11 }, hidden!.OrderBy(id => id));
        Assert.True(ViewPhaseVisibility.Hides(info, ViewId, 10));
        Assert.False(ViewPhaseVisibility.Hides(info, ViewId, 12));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public void AFilterThatShowsItsElementsOrIsSwitchedOffHidesNothing(bool visible, bool enabled)
    {
        var info = Info([Item(10, PipeCategory, "Domestic Cold Water")], new ViewFilterSetting(FilterId, visible, enabled));

        Assert.True(ViewPhaseVisibility.HiddenInView(info, ViewId) is null or { Count: 0 });
    }

    [Fact]
    public void AFilterTheFileDoesNotGiveOrAnotherViewHidesNothing()
    {
        var info = Info([Item(10, PipeCategory, "Domestic Cold Water")], new ViewFilterSetting(OtherFilterId, false, true));

        Assert.True(ViewPhaseVisibility.HiddenInView(info, ViewId) is null or { Count: 0 });
        Assert.True(ViewPhaseVisibility.HiddenInView(info, ViewId + 1) is null or { Count: 0 });
    }

    [Fact]
    public void AViewIsNotAffectedByTheFiltersOfAnotherView()
    {
        var info = Info([Item(10, PipeCategory, "Domestic Cold Water")], new ViewFilterSetting(FilterId, false, true));

        Assert.True(ViewPhaseVisibility.HiddenInView(info, ViewId + 1) is null or { Count: 0 });
        Assert.False(ViewPhaseVisibility.Hides(info, ViewId + 1, 10));
    }

    [Fact]
    public void AnElementIsLeftOutWhenOneOfSeveralHidingFiltersSelectsIt()
    {
        var info = new RevitFileInfo
        {
            Elements = [Item(10, PipeCategory, "Domestic Cold Water"), Item(11, WallCategory, "Domestic Cold Water"),
                Item(12, WallCategory, "Hydronic Supply")],
            ViewFilters = new Dictionary<int, IReadOnlyList<ViewFilterSetting>>
            {
                [ViewId] = [new ViewFilterSetting(FilterId, false, true), new ViewFilterSetting(OtherFilterId, false, true)],
            },
            ParameterFilters = new Dictionary<int, ParameterFilter>
            {
                [FilterId] = Domestic(),
                [OtherFilterId] = new(new HashSet<int> { WallCategory }, Rule(StringContains, "Domestic")),
            },
        };

        Assert.Equal(new[] { 10, 11 }, ViewPhaseVisibility.HiddenInView(info, ViewId)!.OrderBy(id => id));
    }

    [Fact]
    public void TheFiltersAreCombinedWithTheViewsOwnHiddenElements()
    {
        var info = Info([Item(10, PipeCategory, "Domestic Cold Water"), Item(11, PipeCategory, "Hydronic Supply")],
            new ViewFilterSetting(FilterId, false, true));
        info.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [ViewId] = [11] };

        Assert.Equal(new[] { 10, 11 }, ViewPhaseVisibility.HiddenInView(info, ViewId)!.OrderBy(id => id));
    }

    // ---- builders

    // The filter of a view: pipes and fittings whose system classification contains "Domestic" or "Sanitary".
    private static ParameterFilter Domestic() => new(new HashSet<int> { PipeCategory, FittingCategory },
        new Node(NodeKind.All, Children: [new Node(NodeKind.All, Children:
        [
            new Node(NodeKind.Any, Children: [Rule(StringContains, "Domestic"), Rule(StringContains, "Sanitary")]),
        ])]));

    private static Node Rule(int evaluator, string text) =>
        new(NodeKind.StringRule, ParameterId: Classification, Evaluator: evaluator, Text: text);

    // A rule that holds (1) or does not hold (0) for an element whose classification is "x", or one that is not understood (-1).
    private static Node Answer(int answer) => answer switch
    {
        1 => Rule(StringContains, "x"),
        0 => Rule(StringContains, "y"),
        _ => new Node(NodeKind.Unsupported),
    };

    private static bool? Decided(int answer) => answer switch { 1 => true, 0 => false, _ => null };

    private static Element Item(int id, int category, string? text)
    {
        var element = new Element { Id = id, CategoryId = category };
        if (text != null)
            element.Parameters.Add(new Parameter { Id = Classification, StorageType = StorageType.String, Value = text });
        return element;
    }

    private static RevitFileInfo Info(IEnumerable<Element> elements, ViewFilterSetting setting) => new()
    {
        Elements = elements.ToList(),
        ViewFilters = new Dictionary<int, IReadOnlyList<ViewFilterSetting>> { [ViewId] = [setting] },
        ParameterFilters = new Dictionary<int, ParameterFilter> { [FilterId] = Domestic() },
    };

    // ---- bytes of the stored objects

    private static ParameterFilter ReadFilter(byte[] categories, int? combination, byte[][] objects)
    {
        var result = ReadFilterElement(categories, combination, objects);
        Assert.NotNull(result);
        Assert.True(result.TailWalkComplete);
        return Assert.IsType<ParameterFilter>(result.ParameterFilter);
    }

    // A ParameterFilterElement (2892): the fields of Element, the name, the pointers to the category rule and to the rule
    // combination (a null one is 4 bytes) and the proxy view; then the queued objects, breadth first.
    private static TfBlockDeserializer.NativeParams? ReadFilterElement(byte[] categories, int? combination, byte[][] objects)
        => ReadBlock(2892, FilterElementPayload(categories, combination, objects));

    private static byte[] FilterElementPayload(byte[] categories, int? combination, byte[][] objects)
    {
        byte[] root = Concat(new byte[17 * sizeof(int) + 3], Text("Pipes"), Pointer(CategoryRule),
            combination is int cls ? Pointer(cls) : Words(0), Words(-1));
        return Concat(root, categories, Concat(objects));
    }

    // The objects of the queue: a logical data (inverted, filters), a parameter data (inverted, quick prefilter, rules),
    // a string rule (value provider, evaluator, text) and a value provider (type flag, parameter).
    private static byte[] AndObject(int childClass) => Concat([0], Words(1), Pointer(childClass));
    private static byte[] ParameterObject(int ruleClass) => Concat([0, 0], Words(1), Pointer(ruleClass));
    private static byte[] StringRule(int evaluator, string text) => Concat(Pointer(Provider), Pointer(evaluator), Text(text));
    private static byte[] ProviderObject(int parameter) => Words(0, parameter);
    private static byte[] Text(string text) => Concat(Words(text.Length), Encoding.Unicode.GetBytes(text));

    // A section view (1016): the fields of Element and DBView up to the hidden elements, the filter overrides (queued when
    // asked), the draw filters (queued), the rest of the fields; then the queued objects: the overrides with their pointers,
    // the draw filters, the settings.
    private static TfBlockDeserializer.NativeParams ReadView((int Id, bool Visible, bool Enabled)[] settings, int[] categories,
        bool queueOverrides = true, int badFlagAt = -1)
    {
        byte[] overrides = queueOverrides ? Concat(Words(45), Tag(1886), Words(0, 0)) : new byte[3 * sizeof(int)];
        byte[] list = Concat(Words(settings.Length),
            Concat(settings.Select((_, i) => Concat(Words(46 + i), Tag(1877))).ToArray()));
        byte[] stored = Concat(settings.Select((s, i) =>
            Concat(Words(s.Id), [(byte)(i == badFlagAt ? 2 : s.Visible ? 1 : 0), (byte)(s.Enabled ? 1 : 0)], Words(0))).ToArray());
        byte[] payload = Concat(
            new byte[17 * sizeof(int) + 3],
            new byte[5 * sizeof(int)], Words(1, 71), overrides,
            Words(1, 44), Tag(2190),
            new byte[13 * sizeof(int) + 13 * sizeof(double) + 15 * sizeof(int) + 4],
            Words(0, 0),
            queueOverrides ? list : [],
            new byte[5], Words(0, categories.Length), Words(categories.Select(c => (long)c).ToArray()),
            stored);
        return ReadBlock(1016, payload)!;
    }

    private static TfBlockDeserializer.NativeParams? ReadBlock(ushort rootClass, byte[] payload)
    {
        var block = Block(rootClass, payload);
        return TfBlockDeserializer.ExtractParams(block, 0, BitConverter.ToUInt32(block, 8), rootClass);
    }

    private static byte[] Block(ushort rootClass, byte[] payload)
    {
        using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
        uint size = (uint)payload.Length + 2;
        writer.Write(100); writer.Write(0u); writer.Write(size); writer.Write(rootClass);
        writer.Write(payload); writer.Write(size);
        return stream.ToArray();
    }

    private static byte[] Pointer(int cls) => Concat(Words(-1), Tag(cls));
    private static byte[] Tag(int cls) => BitConverter.GetBytes((ushort)cls);
    private static byte[] Words(params long[] words) => words.SelectMany(w => BitConverter.GetBytes(unchecked((uint)w))).ToArray();
    private static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
}
