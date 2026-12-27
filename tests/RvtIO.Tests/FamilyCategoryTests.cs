using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A family reports the category the file stores for it, and what referred to it does not keep the category that was
/// guessed for the family from its references.</summary>
public class FamilyCategoryTests
{
    private const int Sheets = -2003100, Materials = -2000700, GenericAnnotation = -2000150, TitleBlocks = -2000280;
    private const int ReferencePlanes = -2000530, Doors = -2000023;
    private const int SheetId = 900, FamilyId = 600, SymbolId = 500;
    private const ushort MaterialElemClass = 2486, RefPlaneClass = 0x0D44;

    [Fact]
    public void PostProcess_GivesAFamilyItsStoredCategoryInsteadOfTheOneItsReferencesGive()
    {
        var family = new Element
        {
            Id = FamilyId, TypeId = -1, Name = "Family name", References = [SheetId],
            Parameters = [CategoryParameter(-1140362, -1), CategoryParameter(-1140363, -1)],
        };

        ElementBuilder.PostProcess(Info(family, Sheet()), State());

        Assert.Equal(TitleBlocks, family.CategoryId);
        Assert.Equal("OST_TitleBlocks", family.Category);
        // the parameter of a family itself is empty in Revit: its header states no category
        Assert.Equal(-1, family.ParameterById(-1140362)?.Value);
        Assert.Equal(-1, family.ParameterById(-1140363)?.Value);
        Assert.True(family.ParameterById(-1140362)?.HasNoRevitValue);
        Assert.Equal("Family name", family.Name);
    }

    [Fact]
    public void PostProcess_GivesNoCategoryToAnElementThatOnlyTookItFromAFamily()
    {
        var family = Family();
        // a font of the family, and a style that reaches the family only through the font
        var font = new Element { Id = 100, TypeId = -1, Name = "Font", References = [FamilyId], Parameters = [CategoryParameter(-1140362, Sheets)] };
        var style = new Element { Id = 101, TypeId = -1, References = [100] };

        ElementBuilder.PostProcess(Info(family, Sheet(), font, style), State());

        Assert.Equal(TitleBlocks, family.CategoryId);
        foreach (var element in new[] { font, style })
        {
            Assert.Null(element.CategoryId);
            Assert.Null(element.Category);
        }
        Assert.Equal(-1, font.ParameterById(-1140362)?.Value);
        Assert.True(font.ParameterById(-1140362)?.HasNoRevitValue);
        Assert.Equal("Font", font.Name);
    }

    /// <summary>The guessed category kept the element out of the pass that marks the elements without one. Once it is taken back the element
    /// of a file read by its own schema has the mark as well; one of a Revit 2022 file stays as it was.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PostProcess_MarksAnElementWhoseGuessWasTakenBackAsOneWithoutACategory(bool ownSchema)
    {
        var font = new Element { Id = 100, TypeId = -1, References = [FamilyId], ReadByOwnSchema = ownSchema };
        var state = State();
        if (ownSchema) (state.WideSchema, state.R22View) = (new FileSchema(new SchemaDocument()), true);

        ElementBuilder.PostProcess(Info(Family(), Sheet(), font), state);

        Assert.Null(font.CategoryId);
        foreach (int id in new[] { -1140362, -1140363 })
        {
            Assert.Equal(ownSchema ? -1 : null, font.ParameterById(id)?.Value);
            Assert.Equal(ownSchema, font.ParameterById(id)?.HasNoRevitValue == true);
        }
    }

    [Fact]
    public void PostProcess_KeepsTheCategoryOfAnElementThatDidNotTakeItFromAFamily()
    {
        var note = new Element { Id = 100, TypeId = -1, References = [SheetId] };

        ElementBuilder.PostProcess(Info(Family(), Sheet(), note), State());

        Assert.Equal(Sheets, note.CategoryId);
    }

    [Fact]
    public void PostProcess_GivesAnInstanceThatRefersToAFamilyTheCategoryOfItsSymbolsFamily()
    {
        // an instance of a nested family inside the document of another one: it refers to its owner family before its symbol
        var symbol = new Element { Id = SymbolId, TypeId = -1 };
        var instance = new Element { Id = 100, TypeId = -1, References = [FamilyId, SymbolId] };
        var state = State();
        state.NativeParams[SymbolId] = Record(("1829:m_familyId", 601));
        state.NativeParams[601] = Record(("1773:m_categoryId", GenericAnnotation));
        state.NativeParams[100] = Record(("2237:m_symbolId", SymbolId));

        ElementBuilder.PostProcess(Info(Family(), Sheet(), instance, symbol), state);

        Assert.Equal(GenericAnnotation, instance.CategoryId);
        Assert.Equal("OST_GenericAnnotation", instance.Category);
        Assert.Equal(GenericAnnotation, symbol.CategoryId);
    }

    [Fact]
    public void PostProcess_GivesNoCategoryToAnElementTypedToAFamily()
    {
        // one family has a category when the elements typed to it take it, the other gets one from its references only later
        var early = new Element { Id = FamilyId, TypeId = -1, CategoryId = Sheets, Category = "OST_Sheets" };
        var late = new Element { Id = 601, TypeId = -1, References = [SheetId] };
        var first = new Element { Id = 100, TypeId = FamilyId };
        var second = new Element { Id = 101, TypeId = 601 };
        var state = State();
        state.NativeParams[601] = Record(("1773:m_categoryId", GenericAnnotation));

        ElementBuilder.PostProcess(Info(early, late, Sheet(), first, second), state);

        Assert.Equal(GenericAnnotation, late.CategoryId);
        Assert.Null(first.CategoryId);
        Assert.Null(second.CategoryId);
        Assert.Equal(-1, second.ParameterById(-1140362)?.Value);
    }

    [Fact]
    public void PostProcess_KeepsTheTypeAndTheNameOfAnElementWhoseCategoryItTakesBack()
    {
        var font = new Element { Id = 100, TypeId = 700, Name = "Font", References = [FamilyId] };
        var named = new Element { Id = 700, TypeId = -1, Name = "Type name" };

        ElementBuilder.PostProcess(Info(Family(), Sheet(), font, named), State());

        Assert.Null(font.CategoryId);
        Assert.Equal(700, font.TypeId);
        Assert.Equal("Type name", font.Name);
    }

    [Fact]
    public void PostProcess_KeepsTheMaterialCategoryOfAnElementWithItsOwnAppearance()
    {
        var painted = new Element { Id = 100, TypeId = -1, References = [FamilyId] };
        var state = State();
        state.MaterialAppearances[100] = new MaterialAppearance(null, 0, 0, 0, 0);

        ElementBuilder.PostProcess(Info(Family(), Sheet(), painted), state);

        Assert.Equal(Materials, painted.CategoryId);
    }

    [Fact]
    public void PostProcess_KeepsTheCategoryTakenFromATypeThatItsClassStates()
    {
        // the plane is guessed from the family first and gets the category of its class afterwards
        var plane = new Element { Id = 100, TypeId = -1, References = [FamilyId] };
        var typed = new Element { Id = 101, TypeId = 100 };
        var state = State();
        state.ElemClassIdx[100] = RefPlaneClass;

        ElementBuilder.PostProcess(Info(Family(), Sheet(), plane, typed), state);

        Assert.Equal(ReferencePlanes, plane.CategoryId);
        Assert.Equal(ReferencePlanes, typed.CategoryId);
    }

    [Fact]
    public void PostProcess_KeepsTheCategoryTheClassOrTheHeaderStates()
    {
        var material = new Element { Id = 100, TypeId = -1, References = [FamilyId] };
        var headed = new Element { Id = 101, TypeId = -1, References = [FamilyId], NativeHeaderCategoryId = GenericAnnotation };
        var state = State();
        state.ElemClassIdx[100] = MaterialElemClass;

        ElementBuilder.PostProcess(Info(Family(), Sheet(), material, headed), state);

        Assert.Equal(Materials, material.CategoryId);
        Assert.Equal(GenericAnnotation, headed.CategoryId);
    }

    [Theory]
    // a family record whose category field was not decoded
    [InlineData(null)]
    public void PostProcess_LeavesAFamilyWithoutAStoredCategoryAsItsReferencesGiveIt(int? stored)
    {
        var family = Family();
        var state = new ParsingState();
        var record = new TfBlockDeserializer.NativeParams();
        if (stored is int category) record.Fields["1773:m_categoryId"] = category;
        state.NativeParams[FamilyId] = record;

        ElementBuilder.PostProcess(Info(family, Sheet()), state);

        Assert.Equal(Sheets, family.CategoryId);
    }

    [Fact]
    public void PostProcess_GivesNoCategoryToAFamilyThatStoresNoneAndToWhatTookItsGuess()
    {
        var family = Family();
        var font = new Element
        {
            Id = 100, TypeId = -1, Name = "Font", References = [FamilyId],
            Parameters = [CategoryParameter(-1140362, Sheets), CategoryParameter(-1140363, Sheets)],
        };
        var state = new ParsingState();
        state.NativeParams[FamilyId] = Record(("1773:m_categoryId", -1));

        var info = Info(family, Sheet(), font);
        ElementBuilder.PostProcess(info, state);

        Assert.Null(family.CategoryId);
        Assert.Null(family.Category);
        Assert.Null(font.CategoryId);
        foreach (int id in new[] { -1140362, -1140363 })
        {
            Assert.Equal(-1, font.ParameterById(id)?.Value);
            Assert.True(font.ParameterById(id)?.HasNoRevitValue);
        }
        var document = RvtDocument.FromInfo(info);
        Assert.DoesNotContain(document.Collector().OfCategory(BuiltIns.BuiltInCategory.OST_Sheets),
            element => element.Id == FamilyId || element.Id == 100);
        var read = document.GetElement(FamilyId)!;
        Assert.Null(read.CategoryId);
        Assert.Equal(-1, read.LookupParameter("ELEM_CATEGORY_PARAM")?.Value);
        Assert.True(read.LookupParameter("ELEM_CATEGORY_PARAM")?.HasNoRevitValue);
    }

    [Fact]
    public void PostProcess_KeepsAPositiveHeaderCategoryInBothCategoryParameters()
    {
        var family = new Element
        {
            Id = FamilyId, TypeId = -1, References = [SheetId], NativeHeaderCategoryId = 2301,
        };

        ElementBuilder.PostProcess(Info(family, Sheet()), State());

        Assert.Equal(TitleBlocks, family.CategoryId);
        foreach (int id in new[] { -1140362, -1140363 })
        {
            Assert.Equal(2301, family.ParameterById(id)?.Value);
            Assert.False(family.ParameterById(id)?.HasNoRevitValue ?? true);
        }
    }

    [Fact]
    public void Document_KeepsAPositiveHeaderCategoryInTheCategoryParameter()
    {
        // the family already had a category, so the reader adds no category parameter: the document supplies it
        var family = new Element
        {
            Id = FamilyId, TypeId = -1, CategoryId = Sheets, Category = "OST_Sheets",
            References = [SheetId], NativeHeaderCategoryId = 2301,
        };
        var info = Info(family, Sheet());
        ElementBuilder.PostProcess(info, State());

        var read = RvtDocument.FromInfo(info).GetElement(FamilyId)!;

        Assert.Equal(TitleBlocks, read.CategoryId);
        Assert.Equal(2301, read.LookupParameter("ELEM_CATEGORY_PARAM")?.Value);
        Assert.False(read.LookupParameter("ELEM_CATEGORY_PARAM")?.HasNoRevitValue ?? true);
    }

    [Theory]
    // the category of the header the own-schema reader gave the family, and one guessed from the sheet
    [InlineData(2301, false)]
    [InlineData(Sheets, true)]
    public void PostProcess_GivesAFamilyWhoseHeaderIsReadBothCategoryParametersWhateverItHadBefore(int before, bool guessed)
    {
        var family = new Element
        {
            Id = FamilyId, TypeId = -1, CategoryId = before, Category = guessed ? "OST_Sheets" : null,
            References = [SheetId], NativeHeaderCategoryId = 2301,
        };

        ElementBuilder.PostProcess(Info(family, Sheet()), State());

        Assert.Equal(TitleBlocks, family.CategoryId);
        foreach (int id in new[] { -1140362, -1140363 })
        {
            Assert.Equal(2301, family.ParameterById(id)?.Value);
            Assert.False(family.ParameterById(id)?.HasNoRevitValue ?? true);
        }
    }

    [Fact]
    public void PostProcess_GivesAFamilyThatHadOnlyOneCategoryParameterTheHeaderCategoryInBoth()
    {
        var family = new Element
        {
            Id = FamilyId, TypeId = -1, CategoryId = Sheets, Category = "OST_Sheets", References = [SheetId],
            NativeHeaderCategoryId = 2301, Parameters = [CategoryParameter(-1140362, Sheets)],
        };

        ElementBuilder.PostProcess(Info(family, Sheet()), State());

        foreach (int id in new[] { -1140362, -1140363 })
            Assert.Equal(2301, family.ParameterById(id)?.Value);
        Assert.Single(family.Parameters, parameter => parameter.Id == -1140362);
    }

    [Theory]
    // a header that states no category, with a family that stores one and with one that stores none
    [InlineData(TitleBlocks, false)]
    [InlineData(-1, false)]
    [InlineData(TitleBlocks, true)]
    [InlineData(-1, true)]
    public void PostProcess_GivesAFamilyWhoseHeaderStatesNoCategoryBothCategoryParametersEmpty(int stored, bool categorized)
    {
        // a sheet guess comes first in the references of the family
        var family = new Element
        {
            Id = FamilyId, TypeId = -1, References = [SheetId], NativeHeaderCategoryId = -1,
            CategoryId = categorized ? Sheets : null, Category = categorized ? "OST_Sheets" : null,
        };
        var state = new ParsingState();
        state.NativeParams[FamilyId] = Record(("1773:m_categoryId", stored));
        var info = Info(family, Sheet());

        ElementBuilder.PostProcess(info, state);

        Assert.Equal(stored == -1 ? (int?)null : TitleBlocks, family.CategoryId);
        foreach (int id in new[] { -1140362, -1140363 })
        {
            Assert.Equal(-1, family.ParameterById(id)?.Value);
            Assert.True(family.ParameterById(id)?.HasNoRevitValue);
        }
        var read = RvtDocument.FromInfo(info).GetElement(FamilyId)!;
        Assert.Equal(-1, read.LookupParameter("ELEM_CATEGORY_PARAM")?.Value);
        Assert.True(read.LookupParameter("ELEM_CATEGORY_PARAM")?.HasNoRevitValue);
    }

    [Theory]
    // the stored category of the family, and none; before the passes the family had none, or the guess from the sheet
    [InlineData(TitleBlocks, false)]
    [InlineData(TitleBlocks, true)]
    [InlineData(-1, false)]
    [InlineData(-1, true)]
    public void PostProcess_KeepsTheCategoryParametersDecodedFromAFamilyWhoseHeaderIsUnread(int stored, bool categorized)
    {
        var family = new Element
        {
            Id = FamilyId, TypeId = -1, References = [SheetId],
            CategoryId = categorized ? Sheets : null, Category = categorized ? "OST_Sheets" : null,
            Parameters = [CategoryParameter(-1140362, 2301), CategoryParameter(-1140363, 2301)],
        };
        var state = new ParsingState();
        state.NativeParams[FamilyId] = Record(("1773:m_categoryId", stored));
        var info = Info(family, Sheet());

        ElementBuilder.PostProcess(info, state);

        Assert.Equal(stored == -1 ? (int?)null : TitleBlocks, family.CategoryId);
        foreach (int id in new[] { -1140362, -1140363 })
        {
            Assert.Equal(2301, family.ParameterById(id)?.Value);
            Assert.False(family.ParameterById(id)?.HasNoRevitValue ?? true);
        }
        var read = RvtDocument.FromInfo(info).GetElement(FamilyId)!;
        Assert.Equal(2301, read.LookupParameter("ELEM_CATEGORY_PARAM")?.Value);
        Assert.False(read.LookupParameter("ELEM_CATEGORY_PARAM")?.HasNoRevitValue ?? true);
    }

    [Theory]
    // a header with a category, and one that states none
    [InlineData(2301)]
    [InlineData(-1)]
    public void PostProcess_TakesTheHeaderOfAFamilyReadOutsideTheElementTable(int header)
    {
        // the record was found outside the element table, so the element was built without its header
        var family = new Element
        {
            Id = FamilyId, TypeId = -1, References = [SheetId], IsDiscovered = true,
            Parameters = [CategoryParameter(-1140362, 2499), CategoryParameter(-1140363, 2499)],
        };
        var state = State();
        state.HeaderCategories[FamilyId] = header;
        var info = Info(family, Sheet());

        ElementBuilder.PostProcess(info, state);

        Assert.Equal(TitleBlocks, family.CategoryId);
        foreach (int id in new[] { -1140362, -1140363 })
        {
            Assert.Equal(header, family.ParameterById(id)?.Value);
            Assert.Equal(header == -1, family.ParameterById(id)?.HasNoRevitValue);
        }
        var read = RvtDocument.FromInfo(info).GetElement(FamilyId)!;
        Assert.Equal(header, read.LookupParameter("ELEM_CATEGORY_PARAM")?.Value);
    }

    [Theory]
    // a reference whose category has a category parameter of its own (doors give door tags), and one without
    [InlineData(Doors, "OST_Doors")]
    [InlineData(Sheets, "OST_Sheets")]
    public void PostProcess_GivesAFamilyWhoseHeaderIsUnreadNoCategoryParameterGuessedFromItsReferences(int category, string name)
    {
        var family = new Element { Id = FamilyId, TypeId = -1, References = [901] };
        var referred = new Element { Id = 901, TypeId = -1, CategoryId = category, Category = name };
        var info = Info(family, referred);

        ElementBuilder.PostProcess(info, State());

        Assert.Equal(TitleBlocks, family.CategoryId);
        foreach (int id in new[] { -1140362, -1140363 })
        {
            Assert.Equal(-1, family.ParameterById(id)?.Value);
            Assert.True(family.ParameterById(id)?.HasNoRevitValue);
        }
        var read = RvtDocument.FromInfo(info).GetElement(FamilyId)!;
        Assert.Equal(-1, read.LookupParameter("ELEM_CATEGORY_PARAM")?.Value);
    }

    [Fact]
    public void PostProcess_LetsAHeaderThatStatesNoCategoryOverrideTheCategoryParametersDecodedFromAFamily()
    {
        var family = new Element
        {
            Id = FamilyId, TypeId = -1, References = [SheetId], NativeHeaderCategoryId = -1,
            Parameters = [CategoryParameter(-1140362, 2301), CategoryParameter(-1140363, 2301)],
        };

        ElementBuilder.PostProcess(Info(family, Sheet()), State());

        foreach (int id in new[] { -1140362, -1140363 })
        {
            Assert.Equal(-1, family.ParameterById(id)?.Value);
            Assert.True(family.ParameterById(id)?.HasNoRevitValue);
        }
    }

    [Fact]
    public void PostProcess_KeepsTheCategoryParametersOfAFamilyWhoseTypeLinkLaterGetsACategory()
    {
        // the family is typed to a plane, which gets the category of its class only after the passes that guess from links
        var family = new Element
        {
            Id = FamilyId, TypeId = 100, Parameters = [CategoryParameter(-1140362, 2301), CategoryParameter(-1140363, 2301)],
        };
        var plane = new Element { Id = 100, TypeId = -1 };
        var state = State();
        state.ElemClassIdx[100] = RefPlaneClass;

        ElementBuilder.PostProcess(Info(family, plane), state);

        Assert.Equal(TitleBlocks, family.CategoryId);
        foreach (int id in new[] { -1140362, -1140363 })
            Assert.Equal(2301, family.ParameterById(id)?.Value);
    }

    [Fact]
    public void PostProcess_KeepsTheCategoryParametersOfAFamilyTypedToASymbolOfAnotherFamily()
    {
        var family = new Element
        {
            Id = FamilyId, TypeId = SymbolId, Parameters = [CategoryParameter(-1140362, 2301), CategoryParameter(-1140363, 2301)],
        };
        var symbol = new Element { Id = SymbolId, TypeId = -1 };
        var state = State();
        state.NativeParams[SymbolId] = Record(("1829:m_familyId", 601));
        state.NativeParams[601] = Record(("1773:m_categoryId", GenericAnnotation));

        ElementBuilder.PostProcess(Info(family, symbol), state);

        Assert.Equal(GenericAnnotation, symbol.CategoryId);
        Assert.Equal(TitleBlocks, family.CategoryId);
        foreach (int id in new[] { -1140362, -1140363 })
            Assert.Equal(2301, family.ParameterById(id)?.Value);
    }

    [Theory]
    [InlineData("m_masterSymbolId")]
    [InlineData("1794:m_masterSymbolId")]
    public void PostProcess_GivesANestedInstanceTheCategoryOfItsMasterSymbolsFamilyWhenItsDisplaySymbolIsUnread(string masterKey)
    {
        // an instance of a nested generic annotation in the document of a title block: its owner family comes first in its
        // references, its display symbol has no decoded record, and only its master symbol names the family
        var family = Family();
        var master = new Element { Id = SymbolId, TypeId = -1, CategoryId = GenericAnnotation, Category = "OST_GenericAnnotation" };
        var instance = new Element
        {
            Id = 100, TypeId = -1, References = [FamilyId, SymbolId],
            Parameters = [CategoryParameter(-1140362, Sheets), CategoryParameter(-1140363, Sheets)],
        };
        var state = State();
        state.NativeParams[SymbolId] = Record(("1829:m_familyId", 601));
        state.NativeParams[601] = Record(("1773:m_categoryId", GenericAnnotation));
        state.NativeParams[100] = Record((masterKey, SymbolId));
        state.NativeParams[100].Fields["2237:m_symbolId"] = 999;

        ElementBuilder.PostProcess(Info(family, Sheet(), instance, master), state);

        Assert.Equal(GenericAnnotation, instance.CategoryId);
        Assert.Equal("OST_GenericAnnotation", instance.Category);
        Assert.Equal(GenericAnnotation, instance.ParameterById(-1140362)?.Value);
        Assert.Equal(GenericAnnotation, instance.ParameterById(-1140363)?.Value);
    }

    [Fact]
    public void PostProcess_UsesTheMasterSymbolFamilyRatherThanTheGuessedType()
    {
        var family = Family();
        var guessed = new Element { Id = 700, TypeId = -1, CategoryId = Sheets, Category = "OST_Sheets", References = [SheetId] };
        var master = new Element { Id = SymbolId, TypeId = -1, CategoryId = GenericAnnotation, Category = "OST_GenericAnnotation" };
        var instance = new Element
        {
            Id = 100, TypeId = 700, References = [FamilyId],
            Parameters = [CategoryParameter(-1140362, Sheets)],
        };
        var state = State();
        state.NativeParams[700] = Record(("1773:m_categoryId", Sheets));
        state.NativeParams[SymbolId] = Record(("1829:m_familyId", 601));
        state.NativeParams[601] = Record(("1773:m_categoryId", GenericAnnotation));
        state.NativeParams[100] = Record(("1794:m_masterSymbolId", SymbolId));

        ElementBuilder.PostProcess(Info(family, Sheet(), guessed, master, instance), state);

        Assert.Equal(GenericAnnotation, instance.CategoryId);
        Assert.Equal(GenericAnnotation, instance.ParameterById(-1140362)?.Value);
    }

    [Fact]
    public void Document_KeepsTheCategoryParameterOfAFamilyEmpty()
    {
        var info = Info(Family(), Sheet());
        ElementBuilder.PostProcess(info, State());

        var family = RvtDocument.FromInfo(info).GetElement(FamilyId)!;

        Assert.Equal(TitleBlocks, family.CategoryId);
        Assert.Equal(-1, family.LookupParameter("ELEM_CATEGORY_PARAM")?.Value);
        Assert.True(family.LookupParameter("ELEM_CATEGORY_PARAM")?.HasNoRevitValue);
    }

    [Fact]
    public void PostProcess_GivesAFamilyThatHadNoCategoryBothCategoryParametersEmpty()
    {
        // nothing gives this family a category or a parameter before the stored one does
        var family = new Element { Id = FamilyId, TypeId = -1, References = [SheetId] };

        ElementBuilder.PostProcess(Info(family, Sheet()), State());

        foreach (int id in new[] { -1140362, -1140363 })
        {
            Assert.Equal(-1, family.ParameterById(id)?.Value);
            Assert.True(family.ParameterById(id)?.HasNoRevitValue);
        }
    }

    [Fact]
    public void Document_ReportsNoCategoryInTheParameterOfAnElementThatOnlyTookItFromAFamily()
    {
        // no parameters of its own: the reader adds none to an element that still had a category when it added them
        var font = new Element { Id = 100, TypeId = -1, References = [FamilyId] };
        var info = Info(Family(), Sheet(), font);
        ElementBuilder.PostProcess(info, State());

        var read = RvtDocument.FromInfo(info).GetElement(100)!;

        Assert.Null(read.CategoryId);
        Assert.Equal(-1, read.LookupParameter("ELEM_CATEGORY_PARAM")?.Value);
        Assert.True(read.LookupParameter("ELEM_CATEGORY_PARAM")?.HasNoRevitValue);
    }

    [Fact]
    public void Document_GuessesNoNewTypeForAnElementWhoseCategoryWasTakenBack()
    {
        // the font had the family's guessed category when the types were guessed; the other element never had one
        var font = new Element { Id = 101, TypeId = -1, Name = "Font", References = [FamilyId, 700] };
        var info = Info(Family(), Sheet(), font, new Element { Id = 700, TypeId = -1, Name = "Other" });
        ElementBuilder.PostProcess(info, State());

        var read = RvtDocument.FromInfo(info).GetElement(101)!;

        Assert.Null(read.CategoryId);
        Assert.True(read.FamilyTypeId <= 0);
    }

    [Theory]
    // an element of Sheets keeps its own name, and so does a family that was taken for a material
    [InlineData(Sheets, "OST_Sheets", false)]
    [InlineData(Materials, "OST_Materials", true)]
    public void Document_KeepsTheNameByTheCategoryBeforeItWasReplaced(int before, string name, bool family)
    {
        var element = new Element
        {
            Id = 101, TypeId = -1, Name = "Own name", Parameters = [TypeParameter(700)], Replaced = new(before, name, family),
        };
        var named = new Element { Id = 700, TypeId = -1, Name = "Type name" };

        var document = RvtDocument.FromInfo(Info(element, named));

        Assert.Equal("Own name", document.GetElement(101)!.Name);
    }

    /// <summary>A project with one family, which stores Title Blocks.</summary>
    private static ParsingState State()
    {
        var state = new ParsingState();
        state.NativeParams[FamilyId] = Record(("1773:m_categoryId", TitleBlocks));
        return state;
    }

    private static TfBlockDeserializer.NativeParams Record((string Key, int Value) field)
    {
        var record = new TfBlockDeserializer.NativeParams();
        record.Fields[field.Key] = field.Value;
        return record;
    }

    private static Element Family() => new() { Id = FamilyId, TypeId = -1, References = [SheetId] };

    private static Element Sheet() => new() { Id = SheetId, TypeId = -1, CategoryId = Sheets, Category = "OST_Sheets" };

    private static RevitFileInfo Info(params Element[] elements)
    {
        var info = new RevitFileInfo();
        info.Elements.AddRange(elements);
        return info;
    }

    private static Parameter TypeParameter(int typeId)
        => BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, typeId);

    private static Parameter CategoryParameter(int parameterId, int category)
        => BipHelpers.MakeBipParam(parameterId, "ELEM_CATEGORY_PARAM", StorageType.ElementId, category);
}
