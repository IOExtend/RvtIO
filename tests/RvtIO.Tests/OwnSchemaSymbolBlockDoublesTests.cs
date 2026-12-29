using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The numbers a symbol stores, those it lists inline for its nested components included, reach an element's parameter list,
/// and a value a file's own schema stored stands unless it is a zero.</summary>
public class OwnSchemaSymbolBlockDoublesTests
{
    private const uint Symbol = 100;
    private const int Stored = 5, Inline = 7, Flag = 8;

    private static TfBlockDeserializer.NativeParams Definition(int paramClass, string? spec = "autodesk.spec.aec:length-1.0.0")
    {
        var definition = new TfBlockDeserializer.NativeParams();
        definition.Fields["2870:m_pParamDef.class"] = paramClass;
        if (spec != null) definition.StringFields[TfClassNames.Key("ParamDefValue", "m_specTypeId")] = spec;
        return definition;
    }

    private static TfBlockDeserializer.NamedParamRecord Record(int id, double number) => new(id, null, number, 0, 0, true, false);

    private static ParsingState State(bool own, double stored = 2.5, double inline = 0.9)
    {
        var state = new ParsingState { WideSchema = own ? new FileSchema(new SchemaDocument()) : null, R22View = true };
        state.NativeParams[Stored] = Definition(612);
        state.NativeParams[Inline] = Definition(612);
        state.NativeParams[Flag] = Definition(2866, null);
        state.ElemClassIdx[Symbol] = 1829;
        var symbol = new TfBlockDeserializer.NativeParams();
        symbol.NamedParams.Add(Record(Stored, stored));
        symbol.InlineNamedParams.Add(Record(Inline, inline));
        state.NativeParams[Symbol] = symbol;
        // The raw symbol block of the Revit 2022 layout holds the same two numbers.
        if (!own) state.FamilySymbolBlockDoubles[Symbol] = new() { [Stored] = stored, [Inline] = inline };
        return state;
    }

    private static Element Instance(params Parameter[] parameters)
    {
        var element = new Element { Id = 1, TypeId = (int)Symbol };
        element.Parameters.AddRange(parameters);
        return element;
    }

    private static Parameter Number(int id, object? value, bool native = false) =>
        new() { Id = id, StorageType = StorageType.Double, Value = value, FromNativeFields = native };

    private static void Propagate(ParsingState state, Element element) =>
        ElementBuilder.PropagateFamilySymbolParameters(new RevitFileInfo { Elements = [element] }, state, [],
            new Dictionary<int, Element> { [element.Id] = element });

    private static object? ValueOf(Element element, int id) => Assert.Single(element.Parameters, p => p.Id == id).Value;

    /// <summary>The numbers a symbol stores are its own, whether it refers to another symbol or not and whatever that one lists. A zero adds
    /// no parameter, and a value the symbol has already stands.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASymbolHasTheNumbersItStoresWithoutAnotherSymbolListingThem(bool refersToAnother)
    {
        const int other = 2;
        const uint width = 9, zero = 10, residue = 11, kept = 12;
        var state = State(own: true);
        state.ElemClassIdx[other] = 1829;
        var native = new TfBlockDeserializer.NativeParams();
        foreach (var (id, number) in new[] { (width, 1.5), (zero, 0.0), (residue, 1e-13), (kept, 3.0) })
        {
            state.NativeParams[id] = Definition(612);
            native.InlineNamedParams.Add(Record((int)id, number));
        }
        state.NativeParams[other] = native;
        var symbol = new Element { Id = other, References = refersToAnother ? [(int)Symbol] : [] };
        symbol.Parameters.Add(Number((int)kept, 4.0));

        Propagate(state, symbol);

        Assert.Equal(1.5, ValueOf(symbol, (int)width));
        Assert.Equal(4.0, ValueOf(symbol, (int)kept));
        Assert.DoesNotContain(symbol.Parameters, p => p.Id is (int)zero or (int)residue);
        Assert.Equal(refersToAnother, symbol.Parameters.Any(p => p.Id == Stored && p.Value is 2.5));
    }

    /// <summary>A symbol that refers to another one keeps the zero it stores, and still takes a number it stores none for.</summary>
    [Theory]
    [InlineData(0.0)]
    [InlineData(1e-13)]
    public void AZeroASymbolStoresIsNotReplacedByTheNumberOfAnotherSymbol(double zero)
    {
        const int other = 2;
        var state = State(own: true);
        state.ElemClassIdx[other] = 1829;
        var native = new TfBlockDeserializer.NativeParams();
        native.NamedParams.Add(Record(Stored, zero));
        state.NativeParams[other] = native;
        var symbol = new Element { Id = other, References = [(int)Symbol] };
        symbol.Parameters.AddRange([Number(Stored, zero, native: true), Number(Inline, 0.0)]);

        Propagate(state, symbol);

        Assert.Equal(zero, ValueOf(symbol, Stored));
        Assert.Equal(0.9, ValueOf(symbol, Inline));
    }

    /// <summary>A symbol lists the number of a nested component and refers to another symbol that has one for the same parameter: the
    /// parameter it lacks is added with its own number.</summary>
    [Theory]
    [InlineData(1.5)]
    [InlineData(0.0)]
    public void ASymbolThatListsANumberGetsItRatherThanTheOneOfAnotherSymbol(double listed)
    {
        const int other = 2;
        var state = State(own: true);
        state.ElemClassIdx[other] = 1829;
        var native = new TfBlockDeserializer.NativeParams();
        native.InlineNamedParams.Add(Record(Inline, listed));
        state.NativeParams[other] = native;
        var symbol = new Element { Id = other, References = [(int)Symbol] };

        Propagate(state, symbol);

        Assert.Equal(listed, ValueOf(symbol, Inline));
        Assert.Equal(2.5, ValueOf(symbol, Stored));
    }

    [Fact]
    public void ANumberTheSymbolListsInlineAddsAParameterTheElementLacks()
    {
        var state = State(own: true);
        var element = Instance();

        Propagate(state, element);

        Assert.Equal(2.5, ValueOf(element, Stored));
        Assert.Equal(0.9, ValueOf(element, Inline));
    }

    [Fact]
    public void ANumberTheSymbolListsInlineFillsAnUnsetParameterAsInTheRevit2022Reading()
    {
        var state = State(own: true);
        var element = Instance(Number(Inline, 0.0), Number(Stored, 0.0));

        Propagate(state, element);

        Assert.Equal(0.9, ValueOf(element, Inline));
        Assert.Equal(2.5, ValueOf(element, Stored));
    }

    [Theory]
    [InlineData(true, false, 0.0, 2.5)]    // a placeholder of a parameter no native field gave
    [InlineData(true, true, 0.0, 2.5)]     // a stored zero stands for the value of the type
    [InlineData(true, true, 1e-13, 2.5)]   // the residue of a computed zero is no value
    [InlineData(true, true, 1e-8, 1e-8)]
    [InlineData(true, true, 0.75, 0.75)]   // a stored number stands
    [InlineData(true, false, 0.75, 0.75)]
    [InlineData(false, true, 0.0, 2.5)]    // the Revit 2022 reading fills every placeholder
    [InlineData(false, false, 1e-13, 1e-13)]
    [InlineData(false, true, 0.75, 0.75)]
    public void AStoredNumberIsKeptUnlessItIsAZero(bool own, bool native, double held, double expected)
    {
        var element = Instance(Number(Stored, held, native));

        Propagate(State(own), element);

        Assert.Equal(expected, ValueOf(element, Stored));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData("")]
    public void AValueThatIsNotANumberOfAnOwnSchemaFieldIsNotReplaced(object? held)
    {
        var element = Instance(Number(Stored, held, native: true));

        Propagate(State(own: true), element);

        Assert.Equal(held, ValueOf(element, Stored));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    public void APlaceholderOfTheRevit2022ReadingIsFilledWhateverItsSource(object? held)
    {
        var element = Instance(Number(Stored, held, native: true));

        Propagate(State(own: false), element);

        Assert.Equal(2.5, ValueOf(element, Stored));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    public void APlaceholderNoNativeFieldGaveIsFilledInAnOwnSchemaFile(object? held)
    {
        var element = Instance(Number(Stored, held, native: false));

        Propagate(State(own: true), element);

        Assert.Equal(2.5, ValueOf(element, Stored));
    }

    [Fact]
    public void TheRevit2022ReadingTakesItsNumbersFromTheRawBlockOnly()
    {
        var state = State(own: false);
        state.FamilySymbolBlockDoubles.Clear();
        var element = Instance();

        Propagate(state, element);

        Assert.Empty(element.Parameters);
    }

    [Fact]
    public void TheRevit2022ReadingFillsAParameterTheSymbolListsInlineToo()
    {
        var element = Instance(Number(Inline, 0.0));

        Propagate(State(own: false), element);

        Assert.Equal(0.9, ValueOf(element, Inline));
    }

    [Fact]
    public void AZeroNumberIsNotPropagated()
    {
        var element = Instance();

        Propagate(State(own: true, stored: 0.0), element);

        Assert.DoesNotContain(element.Parameters, p => p.Id == Stored);
        Assert.Contains(element.Parameters, p => p.Id == Inline);
    }

    [Fact]
    public void StoredSymbolDoubles_KeepsTheStoredNumberOverTheInlineOne()
    {
        var state = State(own: true);
        state.NativeParams[Symbol].InlineNamedParams.Add(Record(Stored, 9.0)); // the stored list already has it

        var values = Assert.Single(ElementBuilder.StoredSymbolDoubles(state)).Value;

        Assert.Equal(2.5, values[(uint)Stored]);
        Assert.Equal(0.9, values[(uint)Inline]);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(1e29)]
    [InlineData(-1e30)]
    public void StoredSymbolDoubles_LeavesOutAnUnsetNumberOfEitherList(double unset)
    {
        var state = State(own: true, stored: unset, inline: unset);

        Assert.Empty(ElementBuilder.StoredSymbolDoubles(state));
    }

    [Fact]
    public void StoredSymbolDoubles_LeavesOutAYesNoParameterAndAnIdThatIsNoElement()
    {
        var state = State(own: true);
        state.NativeParams[Symbol].InlineNamedParams.Add(Record(Flag, 1.0));
        state.NativeParams[Symbol].InlineNamedParams.Add(Record(0, 1.0));
        state.NativeParams[Symbol].InlineNamedParams.Add(Record(-4, 1.0));
        state.NativeParams[Symbol].InlineNamedParams.Add(Record(99, 1.0)); // no definition record
        // numbers whose ids a lookup by the unsigned value would find a definition for
        state.NativeParams[0] = Definition(612);
        state.NativeParams[unchecked((uint)-4)] = Definition(612);
        state.NativeParams[Symbol].NamedParams.Add(Record(0, 1.0));
        state.NativeParams[Symbol].NamedParams.Add(Record(-4, 1.0));

        var values = Assert.Single(ElementBuilder.StoredSymbolDoubles(state)).Value;

        Assert.Equal([(uint)Stored, (uint)Inline], values.Keys.Order());
    }

    [Fact]
    public void StoredSymbolDoubles_ReadsASymbolWithOnlyInlineNumbers()
    {
        var state = State(own: true);
        var inlineOnly = new TfBlockDeserializer.NativeParams();
        inlineOnly.InlineNamedParams.Add(Record(Inline, 0.9));
        state.NativeParams[Symbol] = inlineOnly;

        var values = Assert.Single(ElementBuilder.StoredSymbolDoubles(state)).Value;

        Assert.Equal(0.9, Assert.Single(values).Value);
    }
}
