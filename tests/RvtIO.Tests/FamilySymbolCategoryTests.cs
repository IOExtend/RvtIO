using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A family symbol whose own record states no category takes its family's, and neither it nor the family is taken
/// for a material because it refers to one.</summary>
public class FamilySymbolCategoryTests
{
    private const int Materials = -2000700, GenericAnnotation = -2000150, Doors = -2000023;
    private const ushort MaterialElemClass = 2486;

    [Fact]
    public void PostProcess_GivesASymbolAndItsInstancesTheCategoryOfItsFamily()
    {
        var material = Material(700, "Material name");
        var symbol = new Element { Id = 500, TypeId = -1, Name = "Symbol name", References = [700], Parameters = [TypeParameter(-1)] };
        var instance = new Element { Id = 100, TypeId = 500, Parameters = [TypeParameter(500)] };
        // Doors: a category that ELEM_CATEGORY_PARAM reports as Door Tags when it is only guessed
        var state = State(symbolFamily: 600, familyCategory: Doors);
        state.ElementNameTable[700] = "Material name";

        ElementBuilder.PostProcess(Info(material, symbol, instance), state);

        foreach (var element in new[] { symbol, instance })
        {
            Assert.Equal(Doors, element.CategoryId);
            Assert.Equal("OST_Doors", element.Category);
            Assert.Equal(Doors, element.ParameterById(-1140362)?.Value);
            Assert.Equal(Doors, element.ParameterById(-1140363)?.Value);
        }
        Assert.Equal("Symbol name", symbol.Name);
        Assert.Equal("Symbol name", instance.Name);
        Assert.Equal(Materials, material.CategoryId);
    }

    [Theory]
    [InlineData(700, 500)]
    [InlineData(500, 700)]
    public void PostProcess_UsesTheStoredMasterSymbolBeforeReferenceGuesses(int first, int second)
    {
        var symbol = new Element { Id = 500, References = [700] };
        var instance = new Element { Id = 100, References = [first, second] };
        var explicitCategory = new Element { Id = 101, CategoryId = GenericAnnotation, References = [first, second] };
        var state = State(symbolFamily: 600, familyCategory: Doors);
        foreach (uint id in new uint[] { 100, 101 })
        {
            var native = new TfBlockDeserializer.NativeParams();
            native.Fields["m_masterSymbolId"] = 500;
            state.NativeParams[id] = native;
        }

        ElementBuilder.PostProcess(Info(Material(700, "Material name"), symbol, instance, explicitCategory), state);

        Assert.Equal(500, instance.TypeId);
        Assert.Equal(Doors, instance.CategoryId);
        Assert.Equal(Doors, instance.ParameterById(-1140362)?.Value);
        Assert.Equal(Doors, instance.ParameterById(-1140363)?.Value);
        Assert.Equal(GenericAnnotation, explicitCategory.CategoryId);
    }

    [Fact]
    public void PostProcess_CopiesTheMasterNameInsteadOfALowerIdSymbolName()
    {
        var oak = new Element { Id = 1500, Name = "Oak", References = [1700] };
        var birch = new Element { Id = 1400, Name = "Birch", CategoryId = Doors };
        var instance = new Element { Id = 1100, Name = "Oak", References = [1700, 1500, 1400] };
        var state = State(symbolFamily: 1600, familyCategory: Doors, offset: 1000);
        state.NativeParams[1100] = new TfBlockDeserializer.NativeParams();
        state.NativeParams[1100].Fields["m_masterSymbolId"] = 1500;
        state.ElementNameTable[1100] = state.ElementNameTable[1500] = "Oak";
        state.ElementNameTable[1400] = "Birch";

        ElementBuilder.PostProcess(Info(instance, oak, birch, Material(1700, "Material name")), state);

        Assert.Equal(1500, instance.TypeId);
        Assert.Equal("Oak", instance.Name);
    }

    [Theory]
    [InlineData(-1002050, "ELEM_TYPE_PARAM")]
    [InlineData(-1002000, "SYMBOL_ID_PARAM")]
    [InlineData(-1002052, "ELEM_FAMILY_AND_TYPE_PARAM")]
    public void PostProcess_PreservesTheStoredTypeParameterBeforeMaterialReferences(int id, string name)
    {
        var symbol = new Element { Id = 1500, References = [1700] };
        var instance = new Element
        {
            Id = 1100, References = [1700, 1500],
            Parameters = [BipHelpers.MakeBipParam(id, name, StorageType.ElementId, 1500)],
        };
        var state = State(symbolFamily: 1600, familyCategory: Doors, offset: 1000);

        ElementBuilder.PostProcess(Info(Material(1700, "Material name"), symbol, instance), state);

        Assert.Equal(1500, instance.TypeId);
        Assert.Equal(1500, instance.ParameterById(id)?.Value);
        Assert.Equal(Doors, instance.CategoryId);
        Assert.Equal(Doors, instance.ParameterById(-1140362)?.Value);
        Assert.Equal(Doors, instance.ParameterById(-1140363)?.Value);
    }

    [Fact]
    public void Document_DoesNotTreatACategorizedFamilyAndItsSymbolAsEachOthersType()
    {
        var family = new Element { Id = 1600, CategoryId = Doors, Category = "OST_Doors", Name = "Family name", References = [1500, 1700] };
        var symbol = new Element { Id = 1500, Name = "Symbol name", References = [1700, 1600] };
        var instance = new Element { Id = 1100, References = [1500] };
        var state = State(symbolFamily: 1600, familyCategory: Doors, offset: 1000);
        var native = new TfBlockDeserializer.NativeParams();
        native.Fields["m_masterSymbolId"] = 1500;
        state.NativeParams[1100] = native;
        var info = Info(Material(1700, "Material name"), family, symbol, instance);

        ElementBuilder.PostProcess(info, state);

        Assert.Equal("Family name", family.Name);
        Assert.Equal("Symbol name", symbol.Name);
        Assert.NotEqual(symbol.Id, family.TypeId);
        Assert.NotEqual(family.Id, symbol.TypeId);
        var document = RvtDocument.FromInfo(info);
        Assert.NotEqual(symbol.Id, family.FamilyTypeId);
        Assert.NotEqual(family.Id, symbol.FamilyTypeId);
        Assert.Equal("Family name", document.GetElement(1600)!.Name);
        Assert.Equal("Symbol name", document.GetElement(1500)!.Name);
        Assert.Equal("Symbol name", document.GetElement(1100)!.Name);
    }

    [Fact]
    public void Document_DoesNotTreatASiblingSymbolAsAnOccurrenceType()
    {
        var oak = new Element { Id = 1500, Name = "Oak", References = [1700, 1600, 1400] };
        var birch = new Element { Id = 1400, Name = "Birch", References = [1700, 1600] };
        var family = new Element { Id = 1600, References = [1500, 1400] };
        var instance = new Element { Id = 1100, References = [1500] };
        var state = State(symbolFamily: 1600, familyCategory: Doors, offset: 1000);
        state.NativeParams[1400] = new TfBlockDeserializer.NativeParams();
        state.NativeParams[1400].Fields["1829:m_familyId"] = 1600;
        state.NativeParams[1100] = new TfBlockDeserializer.NativeParams();
        state.NativeParams[1100].Fields["m_masterSymbolId"] = 1500;
        state.ElementNameTable[1500] = "Oak";
        state.ElementNameTable[1400] = "Birch";
        var info = Info(oak, birch, family, instance, Material(1700, "Material name"));

        ElementBuilder.PostProcess(info, state);

        Assert.True(oak.TypeId <= 0);
        Assert.Equal("Oak", oak.Name);
        var document = RvtDocument.FromInfo(info);
        Assert.True(document.GetElement(1500)!.FamilyTypeId <= 0);
        Assert.Equal("Oak", document.GetElement(1500)!.Name);
        Assert.Equal("Birch", document.GetElement(1400)!.Name);
        Assert.Equal("Oak", document.GetElement(1100)!.Name);
    }

    [Fact]
    public void Document_KeepsAuthoredNamesWhenFamilyAndSymbolReferenceEachOther()
    {
        var family = new Element { Id = 600, Name = "Family name", References = [500, 700] };
        var symbol = new Element { Id = 500, Name = "Symbol name", References = [700, 600] };
        var state = State(symbolFamily: 600, familyCategory: Doors);
        state.ElementNameTable[600] = "Family name";
        state.ElementNameTable[500] = "Symbol name";
        var info = Info(Material(700, "Material name"), family, symbol);

        ElementBuilder.PostProcess(info, state);

        Assert.Equal("Family name", family.Name);
        Assert.Equal("Symbol name", symbol.Name);
        var document = RvtDocument.FromInfo(info);
        Assert.Equal("Family name", document.GetElement(600)!.Name);
        Assert.Equal("Symbol name", document.GetElement(500)!.Name);
    }

    [Theory]
    [InlineData(700, 500)]
    [InlineData(500, 700)]
    public void Document_DoesNotGiveAGraphicStyleTheCategoryOfAReferencedSymbol(int first, int second)
    {
        var symbol = new Element { Id = 500, References = [700] };
        var style = new Element { Id = 100, References = [first, second] };
        var state = State(symbolFamily: 600, familyCategory: Doors);
        state.ElemClassIdx[100] = 2050;
        var info = Info(Material(700, "Material name"), symbol, style);

        ElementBuilder.PostProcess(info, state);
        var document = RvtDocument.FromInfo(info);

        Assert.DoesNotContain(document.Collector().OfCategory(BuiltIns.BuiltInCategory.OST_Doors), e => e.Id == style.Id);
        Assert.Null(style.CategoryId);
        Assert.Equal(-1, style.ParameterById(-1140362)?.Value);
        Assert.Equal(-1, style.ParameterById(-1140363)?.Value);
    }

    [Fact]
    public void Document_GuessesNoNewTypeAfterTheMaterialCategoryIsTakenBack()
    {
        var material = Material(700, "Material name");
        // both refer to the material; the style also refers to an element that has no category
        var family = new Element { Id = 600, TypeId = -1, Name = "Family name", References = [700] };
        var style = new Element { Id = 500, TypeId = -1, Name = "Style name", References = [900, 700] };
        var uncategorized = new Element { Id = 900, TypeId = -1, Name = "Uncategorized name" };
        var annotation = new Element
        {
            Id = 100, TypeId = -1, CategoryId = GenericAnnotation, Name = "Annotation name", References = [600],
        };
        var info = Info(material, family, style, uncategorized, annotation);
        ElementBuilder.PostProcess(info, State(symbolFamily: null, familyCategory: GenericAnnotation));

        var document = RvtDocument.FromInfo(info);

        Assert.Null(document.GetElement(500)!.CategoryId);
        Assert.NotEqual(900, document.GetElement(500)!.FamilyTypeId);
        Assert.NotEqual("Uncategorized name", document.GetElement(500)!.Name);
        Assert.True(document.GetElement(100)!.FamilyTypeId <= 0);
        Assert.Equal("Annotation name", document.GetElement(100)!.Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Document_ReportsTheStoredFamilyCategoryWithOrWithoutADirectMaterialReference(bool direct)
    {
        var family = new Element { Id = 1600, References = direct ? [1500, 1700] : [1500] };
        var symbol = new Element { Id = 1500, References = [1700, 1600] };
        var owner = new Element { Id = 1100, References = [1500, 1600] };
        var state = State(symbolFamily: 1600, familyCategory: Doors, offset: 1000);
        var info = Info(Material(1700, "Material name"), family, symbol, owner);

        ElementBuilder.PostProcess(info, state);
        var document = RvtDocument.FromInfo(info);

        Assert.Equal(Doors, family.CategoryId);
        Assert.Equal("OST_Doors", family.Category);
        // the parameter of a family itself is its header category, and this one states none
        Assert.Equal(-1, family.ParameterById(-1140362)?.Value);
        Assert.Equal(-1, family.ParameterById(-1140363)?.Value);
        Assert.Equal(Doors, symbol.CategoryId);
        Assert.Null(owner.CategoryId);
        Assert.Contains(document.Collector().OfCategory(BuiltIns.BuiltInCategory.OST_Doors), e => e.Id == family.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Document_DoesNotInferARestoredFamilyAsAnAnnotationType(bool direct)
    {
        var family = new Element { Id = 1600, Name = "Family name", References = direct ? [1500, 1700] : [1500] };
        var symbol = new Element { Id = 1500, References = [1700, 1600] };
        var annotation = new Element { Id = 1200, Name = "Annotation name", CategoryId = GenericAnnotation, References = [1600] };
        var info = Info(family, symbol, annotation, Material(1700, "Material name"));
        var state = State(symbolFamily: 1600, familyCategory: GenericAnnotation, offset: 1000);

        ElementBuilder.PostProcess(info, state);

        Assert.Equal(GenericAnnotation, family.CategoryId);
        Assert.True(annotation.TypeId <= 0);
        Assert.Equal("Annotation name", annotation.Name);
        var copy = RvtDocument.FromInfo(info).GetElement(1200)!;
        Assert.True(copy.FamilyTypeId <= 0);
        Assert.Equal("Annotation name", copy.Name);
    }

    [Theory]
    [InlineData(1800, 1700)]
    [InlineData(1700, 1800)]
    public void Document_PrefersStoredFamilyCategoryToReferenceOrder(int first, int second)
    {
        var symbol = new Element { Id = 1500, References = [1700] };
        var family = new Element { Id = 1600, References = [1500, first, second] };
        var window = new Element { Id = 1800, CategoryId = (int)BuiltIns.BuiltInCategory.OST_Windows };
        var info = Info(symbol, family, window, Material(1700, "Material name"));

        ElementBuilder.PostProcess(info, State(symbolFamily: 1600, familyCategory: Doors, offset: 1000));

        Assert.Equal(Doors, family.CategoryId);
        // the parameter of a family itself is its header category, and this one states none
        Assert.Equal(-1, family.ParameterById(-1140362)?.Value);
        Assert.Equal(-1, family.ParameterById(-1140363)?.Value);
        Assert.Contains(RvtDocument.FromInfo(info).Collector().OfCategory(BuiltIns.BuiltInCategory.OST_Doors), e => e.Id == family.Id);
    }

    // The scan of the references stops at a symbol that has the category of its family: it does not look past it for another
    // reference to guess from, as main does not look past the first element that has a category.
    [Theory]
    [InlineData(1500, 1800, 1550)]
    [InlineData(1500, 1550, 1800)]
    [InlineData(1550, 1500, 1800)]
    public void PostProcess_GivesAnInstanceOfAMasterThatStoresItsOwnCategoryTheCategoryOfTheMaster(int first, int second, int third)
    {
        var master = new Element { Id = 1550, Name = "Oak", CategoryId = Doors, Category = "OST_Doors", References = [1700] };
        var sibling = new Element { Id = 1500, Name = "Birch", References = [1700] };
        var window = new Element { Id = 1800, Name = "Window", CategoryId = (int)BuiltIns.BuiltInCategory.OST_Windows };
        var instance = new Element { Id = 1100, Name = "Window", References = [first, second, third] };
        var state = State(symbolFamily: 1600, familyCategory: Doors, offset: 1000);
        state.NativeParams[1550] = new TfBlockDeserializer.NativeParams();
        state.NativeParams[1550].Fields["1829:m_familyId"] = 1600;
        state.NativeParams[1100] = new TfBlockDeserializer.NativeParams();
        state.NativeParams[1100].Fields["m_masterSymbolId"] = 1550;
        state.ElementNameTable[1550] = "Oak";
        state.ElementNameTable[1500] = "Birch";
        var info = Info(Material(1700, "Material name"), master, sibling, window, instance);

        ElementBuilder.PostProcess(info, state);
        var document = RvtDocument.FromInfo(info);

        Assert.Equal(1550, instance.TypeId);
        Assert.Equal(Doors, instance.CategoryId);
        // The reader leaves the name the file stores; the document gives the occurrence the name of its type.
        Assert.Equal("Oak", document.GetElement(1100)!.Name);
        Assert.Contains(document.Collector().OfCategory(BuiltIns.BuiltInCategory.OST_Doors), e => e.Id == instance.Id);
        Assert.DoesNotContain(document.Collector().OfCategory(BuiltIns.BuiltInCategory.OST_Windows), e => e.Id == instance.Id);
    }

    // A graphic style that refers to a symbol of a family with a category takes none from a reference after it: neither an element
    // of another category nor the material that main would have guessed, which the reader takes back.
    [Theory]
    [InlineData(1500, 1800, 1700, false)]
    [InlineData(1500, 1700, 1800, false)]
    [InlineData(1500, 1800, 1700, true)]
    [InlineData(1500, 1700, 1800, true)]
    public void Document_KeepsAGraphicStyleOutOfTheReferencesPastASymbolOfAFamily(int first, int second, int third, bool transitive)
    {
        var symbol = new Element { Id = 1500, References = [1700] };
        var window = new Element { Id = 1800, CategoryId = (int)BuiltIns.BuiltInCategory.OST_Windows };
        var between = new Element { Id = 1900, References = [first, second, third] };
        var style = new Element { Id = 100, References = transitive ? [1900] : [first, second, third] };
        var state = State(symbolFamily: 1600, familyCategory: Doors, offset: 1000);
        state.ElemClassIdx[100] = 2050;
        var info = Info(Material(1700, "Material name"), symbol, window, between, style);

        ElementBuilder.PostProcess(info, state);
        var document = RvtDocument.FromInfo(info);

        Assert.Null(style.CategoryId);
        Assert.Equal(-1, style.ParameterById(-1140362)?.Value);
        Assert.Equal(-1, style.ParameterById(-1140363)?.Value);
        foreach (var category in new[] { BuiltIns.BuiltInCategory.OST_Doors, BuiltIns.BuiltInCategory.OST_Windows })
            Assert.DoesNotContain(document.Collector().OfCategory(category), e => e.Id == style.Id);
    }

    // A symbol is a definition and is never placed: the references that give an insert its host give a symbol none.
    [Fact]
    public void PostProcess_GivesNoHostToASymbolThatTookTheCategoryOfItsFamily()
    {
        var wall = new Element { Id = 1900, CategoryId = (int)BuiltIns.BuiltInCategory.OST_Walls, Category = "OST_Walls" };
        var symbol = new Element { Id = 1500, References = [1700, 1900, 1600] };
        var insert = new Element { Id = 1100, References = [1700, 1900, 1600] };
        var state = State(symbolFamily: 1600, familyCategory: Doors, offset: 1000);
        state.NativeParams[1100] = new TfBlockDeserializer.NativeParams();
        state.NativeParams[1100].Fields["m_masterSymbolId"] = 1500;

        ElementBuilder.PostProcess(Info(Material(1700, "Material name"), wall, symbol, insert), state);

        Assert.Equal(Doors, symbol.CategoryId);
        Assert.Null(symbol.HostId);
        Assert.Equal(Doors, insert.CategoryId);
        Assert.Equal(1900, insert.HostId);
    }

    // A family that stores its own category is a family definition whether or not the reader had to give it one: a reference to
    // the symbol of another family makes it no occurrence of that symbol, and it keeps the name it has.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Document_KeepsTheNameOfAFamilyWithItsOwnCategoryThatRefersToTheSymbolOfAnotherFamily(bool refersToAnother)
    {
        var material = Material(1700, "Material name");
        var own = new Element { Id = 1550, Name = "Own symbol", References = [1700, 1650] };
        var other = new Element { Id = 1500, Name = "Birch", References = [1700, 1600] };
        var family = new Element
        {
            Id = 1650, Name = "Family name", CategoryId = Doors, Category = "OST_Doors",
            References = refersToAnother ? [1550, 1500, 1700] : [1550, 1700],
        };
        var state = State(symbolFamily: 1600, familyCategory: Doors, offset: 1000);
        state.NativeParams[1550] = new TfBlockDeserializer.NativeParams();
        state.NativeParams[1550].Fields["1829:m_familyId"] = 1650;
        state.NativeParams[1650] = new TfBlockDeserializer.NativeParams();
        state.NativeParams[1650].Fields["1773:m_categoryId"] = Doors;
        state.ElementNameTable[1500] = "Birch";
        state.ElementNameTable[1550] = "Own symbol";
        var info = Info(material, own, other, family);

        ElementBuilder.PostProcess(info, state);
        var document = RvtDocument.FromInfo(info);

        Assert.True(family.TypeId <= 0);
        Assert.Equal("Family name", family.Name);
        Assert.True(document.GetElement(1650)!.FamilyTypeId <= 0);
        Assert.Equal("Family name", document.GetElement(1650)!.Name);
    }

    [Fact]
    public void PostProcess_GivesAFamilyThatRefersToAMaterialItsStoredCategory()
    {
        var material = Material(700, "Material name");
        var family = new Element { Id = 600, TypeId = -1, Name = "Family name", References = [700] };
        // a parameter definition of the family: typed to it, but the file states no category for it
        var definition = new Element { Id = 100, TypeId = 600, Name = "Width", References = [700] };

        ElementBuilder.PostProcess(Info(material, family, definition), State(symbolFamily: null, familyCategory: GenericAnnotation));

        Assert.Equal(GenericAnnotation, family.CategoryId);
        Assert.Equal("OST_GenericAnnotation", family.Category);
        // unlike that of a symbol, the parameter of a family itself is its header category
        Assert.Equal(-1, family.ParameterById(-1140362)?.Value);
        Assert.Null(definition.CategoryId);
    }

    [Theory]
    // no family link, a family without a stored category, a link to nothing
    [InlineData(null, null)]
    [InlineData(600, null)]
    [InlineData(601, GenericAnnotation)]
    public void PostProcess_GivesNoMaterialCategoryToAnElementThatOnlyRefersToAMaterial(int? symbolFamily, int? familyCategory)
    {
        var material = Material(700, "Material name");
        var symbol = new Element { Id = 500, TypeId = -1, Name = "Symbol name", References = [700], Parameters = [TypeParameter(-1)] };
        var instance = new Element { Id = 100, TypeId = 500, Parameters = [TypeParameter(500)] };
        var state = State(symbolFamily, familyCategory);
        state.ElementNameTable[700] = "Material name";

        ElementBuilder.PostProcess(Info(material, symbol, instance), state);

        Assert.Null(symbol.CategoryId);
        Assert.Null(symbol.Category);
        Assert.Equal(-1, symbol.ParameterById(-1140362)?.Value);
        Assert.Null(instance.CategoryId);
        Assert.Equal(-1, instance.ParameterById(-1140362)?.Value);
    }

    /// <summary>The model text of a family refers to its material and states its own category in its header, which stands once the guess is
    /// taken back in a file read by its own schema.</summary>
    [Theory]
    [InlineData(true, -2000151, -2000151)]
    [InlineData(true, -1, null)]
    [InlineData(false, -2000151, null)]
    public void PostProcess_GivesAnElementThatOnlyRefersToAMaterialTheCategoryItsHeaderStates(bool ownSchema, int header, int? expected)
    {
        var text = new Element { Id = 701, TypeId = -1, References = [700], ReadByOwnSchema = ownSchema, NativeHeaderCategoryId = header };
        var state = State(symbolFamily: null, familyCategory: null);
        if (ownSchema) (state.WideSchema, state.R22View) = (new FileSchema(new SchemaDocument()), true);

        ElementBuilder.PostProcess(Info(Material(700, "Material name"), text), state);

        Assert.Equal(expected, text.CategoryId);
        Assert.Equal(expected ?? -1, text.ParameterById(-1140362)?.Value ?? -1);
    }

    /// <summary>A model text whose header states no category has the one the header of its type states once the category guessed from a
    /// family is taken back; in the Revit 2022 layout it has none.</summary>
    [Theory]
    [InlineData(true, -2000151, true, -2000151)]
    [InlineData(true, -1, true, null)]
    [InlineData(true, -2000151, false, null)]
    [InlineData(false, -2000151, true, null)]
    public void PostProcess_GivesAnInstanceWhoseGuessWasTakenBackTheCategoryTheHeaderOfItsTypeStates(bool ownSchema, int header, bool symbol, int? expected)
    {
        var type = new Element { Id = 702, TypeId = -1, NativeHeaderCategoryId = header, NativeIsSymbol = symbol };
        var family = new Element { Id = 600, TypeId = -1, CategoryId = GenericAnnotation, Category = "OST_GenericAnnotation" };
        var text = new Element { Id = 701, TypeId = 702, References = [600], ReadByOwnSchema = ownSchema };
        var state = State(symbolFamily: null, familyCategory: GenericAnnotation);
        var stored = new TfBlockDeserializer.NativeParams();
        stored.Fields["1773:m_categoryId"] = GenericAnnotation;
        state.NativeParams[600] = stored;
        if (ownSchema) (state.WideSchema, state.R22View) = (new FileSchema(new SchemaDocument()), true);

        ElementBuilder.PostProcess(Info(type, family, text), state);

        Assert.Equal(expected, text.CategoryId);
    }

    [Fact]
    public void PostProcess_KeepsTheStoredCategoryOfASymbol()
    {
        var symbol = new Element { Id = 500, TypeId = -1, CategoryId = -2000280, Category = "OST_TitleBlocks" };

        ElementBuilder.PostProcess(Info(symbol), State(symbolFamily: 600, familyCategory: GenericAnnotation));

        Assert.Equal(-2000280, symbol.CategoryId);
    }

    [Fact]
    public void PostProcess_KeepsTheMaterialCategoryOfAnElementWithItsOwnAppearance()
    {
        var material = Material(700, "Material name");
        var painted = new Element { Id = 701, TypeId = -1, References = [700] };
        var state = State(symbolFamily: null, familyCategory: null);
        state.MaterialAppearances[701] = new MaterialAppearance(null, 0, 0, 0, 0);

        ElementBuilder.PostProcess(Info(material, painted), state);

        Assert.Equal(Materials, painted.CategoryId);
    }

    [Fact]
    public void PostProcess_KeepsTheCategoryOfAStoredMaterialThatFirstGotItByReference()
    {
        var material = Material(700, "Material name");
        var other = new Element { Id = 701, TypeId = -1, References = [700] };
        var state = new ParsingState();
        state.ElemClassIdx[700] = MaterialElemClass;
        state.ElemClassIdx[701] = MaterialElemClass;

        ElementBuilder.PostProcess(Info(material, other), state);

        Assert.Equal(Materials, other.CategoryId);
    }

    private static ParsingState State(int? symbolFamily, int? familyCategory, uint offset = 0)
    {
        var state = new ParsingState();
        state.ElemClassIdx[offset + 700] = MaterialElemClass;
        var symbol = new TfBlockDeserializer.NativeParams();
        if (symbolFamily is int family) symbol.Fields["1829:m_familyId"] = family;
        state.NativeParams[offset + 500] = symbol;
        var stored = new TfBlockDeserializer.NativeParams();
        if (familyCategory is int category) stored.Fields["1773:m_categoryId"] = category;
        state.NativeParams[offset + 600] = stored;
        return state;
    }

    private static Element Material(int id, string name)
        => new() { Id = id, TypeId = -1, Name = name, CategoryId = Materials, Category = "OST_Materials" };

    private static RevitFileInfo Info(params Element[] elements)
    {
        var info = new RevitFileInfo();
        info.Elements.AddRange(elements);
        return info;
    }

    private static Parameter TypeParameter(int typeId)
        => BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, typeId);
}
