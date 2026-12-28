using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>
/// A graphic style and a category element are no type, no material and no fill pattern. The guess of the type of an element that
/// lands on one of them makes no type (the other guesses stay as they were), and an element is a material or a fill pattern only
/// when the file stores it so.
/// </summary>
public class NoTypeElementLinkTests
{
    private const ushort GraphicStyleClass = 2050, CategoryElementClass = 632, FillPatternClass = 1851, MaterialClass = 2486;
    private const int WallsCategory = -2000011, MaterialsCategory = -2000700, DuctsCategory = -2008000;

    private static Element WithCategory(Element element, int categoryId, string category)
    {
        element.CategoryId = categoryId;
        element.Category = category;
        return element;
    }

    private static ParsingState StateOf(params (uint Id, ushort Class)[] classes)
    {
        var state = new ParsingState();
        foreach (var (id, elementClass) in classes) state.ElemClassIdx[id] = elementClass;
        return state;
    }

    private static Parameter TypeParameter(int typeId) =>
        BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, typeId);

    private static bool HasTypeParameter(Element element) => element.Parameters.Any(parameter => parameter.Id == -1002050);

    [Fact]
    public void PostProcess_GivesAnElementNoStyleOrCategoryElementAsItsTypeId()
    {
        // the category element and the style carry the category of the duct; the file stores them without one
        var categoryElement = WithCategory(new Element { Id = 5, TypeId = -1 }, DuctsCategory, "OST_DuctCurves");
        var style = WithCategory(new Element { Id = 6, TypeId = -1 }, DuctsCategory, "OST_DuctCurves");
        var type = WithCategory(new Element { Id = 4, TypeId = -1 }, DuctsCategory, "OST_DuctCurves");
        var laterType = WithCategory(new Element { Id = 11, TypeId = -1 }, DuctsCategory, "OST_DuctCurves");
        // the lowest id among the references that carry its category decides, as it always did
        var ductOfType = WithCategory(new Element { Id = 40, TypeId = -1, References = [4, 5, 6] }, DuctsCategory, "OST_DuctCurves");
        var ductOfCategoryElement = WithCategory(new Element { Id = 41, TypeId = -1, References = [5, 6, 11] }, DuctsCategory, "OST_DuctCurves");
        var byParameter = WithCategory(new Element { Id = 42, TypeId = -1, Parameters = [TypeParameter(5)] }, DuctsCategory, "OST_DuctCurves");
        var info = new RevitFileInfo();
        info.Elements.AddRange([categoryElement, style, type, laterType, ductOfType, ductOfCategoryElement, byParameter]);
        var state = StateOf((5, CategoryElementClass), (6, GraphicStyleClass));

        ElementBuilder.PostProcess(info, state);

        Assert.Equal(4, ductOfType.TypeId);
        Assert.Equal(-1, ductOfCategoryElement.TypeId);    // none, and not the type that comes after the category element
        Assert.Equal(-1, byParameter.TypeId);
    }

    /// <summary>The lines of an outline refer to each other and share a category. In a file read by its own schema
    /// none of them becomes the type of another; a wall of the same file still gets its type from its references.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALineGetsNoTypeFromTheLinesItRefersTo(bool ownSchema)
    {
        const int sketchLines = -2000045;
        var first = WithCategory(new Element { Id = 1040, TypeId = -1, References = [1041, 1042] }, sketchLines, "OST_SketchLines");
        var second = WithCategory(new Element { Id = 1041, TypeId = -1, References = [1040, 1042] }, sketchLines, "OST_SketchLines");
        var type = WithCategory(new Element { Id = 1060, TypeId = -1 }, WallsCategory, "OST_Walls");
        var wall = WithCategory(new Element { Id = 1061, TypeId = -1, References = [1060] }, WallsCategory, "OST_Walls");
        var info = new RevitFileInfo();
        info.Elements.AddRange([first, second, type, wall]);
        var state = StateOf((1040, 838), (1041, 838));
        if (ownSchema) (state.WideSchema, state.R22View) = (new FileSchema(new SchemaDocument()), true);
        state.NativeParams[1040] = new TfBlockDeserializer.NativeParams(); // the class of an element is kept with its stored values

        ElementBuilder.PostProcess(info, state);

        Assert.Equal(ownSchema ? [-1, -1] : [1041, 1040], new[] { first.TypeId, second.TypeId });
        Assert.Equal(1060, wall.TypeId);
        Assert.Equal(ownSchema, first.HasNoType);
    }

    [Fact]
    public void PostProcess_VotesTheTypeParametersOfAnElementWhoseTypeIdGuessWasAStyleOrCategoryElement()
    {
        // 1011 is a known type: a duct carries it. The duct that refers to the category element has no type id, and the
        // references still vote for its type parameters
        var categoryElement = WithCategory(new Element { Id = 1005, TypeId = -1 }, DuctsCategory, "OST_DuctCurves");
        var type = WithCategory(new Element { Id = 1011, TypeId = -1 }, DuctsCategory, "OST_DuctCurves");
        var carrier = WithCategory(new Element { Id = 1039, TypeId = -1, Parameters = [TypeParameter(1011)] }, DuctsCategory, "OST_DuctCurves");
        var ductOfCategoryElement = WithCategory(new Element { Id = 1040, TypeId = -1, References = [1005, 1011] }, DuctsCategory, "OST_DuctCurves");
        var ductOfType = WithCategory(new Element { Id = 1041, TypeId = -1, References = [1011] }, DuctsCategory, "OST_DuctCurves");
        var info = new RevitFileInfo();
        info.Elements.AddRange([categoryElement, type, carrier, ductOfCategoryElement, ductOfType]);
        var state = StateOf((1005, CategoryElementClass));

        ElementBuilder.PostProcess(info, state);

        Assert.Equal(-1, ductOfCategoryElement.TypeId);
        Assert.Equal(1011, ductOfCategoryElement.Parameters.Single(parameter => parameter.Id == -1002050).Value);
        Assert.Equal(0, ductOfCategoryElement.TypeGuessOnNoType);
        Assert.Equal(1011, ductOfType.TypeId);
    }

    [Fact]
    public void PostProcess_KeepsTheStyleAKnownTypeWhereItWouldHaveReplacedTheValueOfATypeParameter()
    {
        // the type parameter of the carrier holds a value that is no element; its type id guess lands on the style, which the
        // parameter used to take as its value and so made a known type. The duct that refers to the type first and to the style
        // after it votes for the known style as before and so gets no type, instead of the type that comes first
        var style = WithCategory(new Element { Id = 1005, TypeId = -1 }, DuctsCategory, "OST_DuctCurves");
        var type = WithCategory(new Element { Id = 1011, TypeId = -1 }, DuctsCategory, "OST_DuctCurves");
        var carrier = WithCategory(new Element { Id = 1030, TypeId = -1, References = [1005], Parameters = [TypeParameter(528)] }, DuctsCategory, "OST_DuctCurves");
        var bothTypesRefer = WithCategory(new Element { Id = 1040, TypeId = -1, References = [1011, 1005] }, DuctsCategory, "OST_DuctCurves");
        var ofType = WithCategory(new Element { Id = 1041, TypeId = -1, References = [1011] }, DuctsCategory, "OST_DuctCurves");
        var info = new RevitFileInfo();
        info.Elements.AddRange([style, type, carrier, bothTypesRefer, ofType]);
        var state = StateOf((1005, GraphicStyleClass));

        ElementBuilder.PostProcess(info, state);

        Assert.False(HasTypeParameter(bothTypesRefer));
        Assert.Equal(1005, bothTypesRefer.TypeGuessOnNoType);
        Assert.Equal(1011, ofType.Parameters.Single(parameter => parameter.Id == -1002050).Value);
    }

    [Fact]
    public void PostProcess_DoesNotLetAStyleTypeIdReplaceTheVotedTypeParameters()
    {
        // the vote of the wall gives 1011, which has no category; the type id guess lands on the style that has the category of the
        // wall, which used to replace the voted type because it improved the category. There is no such type, so the wall has none
        var style = WithCategory(new Element { Id = 1005, TypeId = -1 }, WallsCategory, "OST_Walls");
        var votedType = new Element { Id = 1011, TypeId = -1 };
        var carrier = WithCategory(new Element { Id = 1030, TypeId = -1, Parameters = [TypeParameter(1011)] }, WallsCategory, "OST_Walls");
        var wall = WithCategory(new Element { Id = 1040, TypeId = -1, References = [1005, 1011] }, WallsCategory, "OST_Walls");
        // the same wall where the style has no category of its own: the type id does not improve the category, the vote stands
        var styleWithoutCategory = new Element { Id = 1006, TypeId = -1 };
        var otherWall = WithCategory(new Element { Id = 1041, TypeId = -1, References = [1006, 1011] }, WallsCategory, "OST_Walls");
        var info = new RevitFileInfo();
        info.Elements.AddRange([style, votedType, carrier, wall, styleWithoutCategory, otherWall]);
        var state = StateOf((1005, GraphicStyleClass), (1006, GraphicStyleClass));

        ElementBuilder.PostProcess(info, state);

        Assert.Equal(-1, wall.TypeId);
        Assert.False(HasTypeParameter(wall));
        Assert.Equal(1005, wall.TypeGuessOnNoType);
        Assert.Equal(1011, otherWall.Parameters.Single(parameter => parameter.Id == -1002050).Value);
    }

    [Fact]
    public void PostProcess_MakesNoFamilyParameterWhereTheVoteLandedOnAStyleAndTheTypeIdIsBelow1000()
    {
        // the type id (29) is the only reference that carries the category of the walls; the references vote for the style, which
        // has none, so the type parameters follow the type id. The family parameter is made only from a type above 1000, which
        // the vote used to give (the style) and the type id does not: the file stores the family parameter when there is one, and
        // the walls get none made up
        var type = WithCategory(new Element { Id = 29, TypeId = -1 }, WallsCategory, "OST_Walls");
        var style = new Element { Id = 1005, TypeId = -1 };
        var walls = Enumerable.Range(1040, 2).Select(id => WithCategory(
            new Element { Id = id, TypeId = -1, References = [29, 1005] }, WallsCategory, "OST_Walls")).ToArray();
        var info = new RevitFileInfo();
        info.Elements.AddRange(walls);
        info.Elements.AddRange([type, style]);
        var state = StateOf((1005, GraphicStyleClass));

        ElementBuilder.PostProcess(info, state);

        Assert.All(walls, wall => Assert.Equal(29, wall.TypeId));
        Assert.All(walls, wall => Assert.Equal(29, wall.Parameters.Single(parameter => parameter.Id == -1002050).Value));
        Assert.All(walls, wall => Assert.DoesNotContain(wall.Parameters, parameter => parameter.Id == -1002051));
    }

    [Fact]
    public void ResolveTypeParams_TakesNoStyleOrCategoryElementAsTheTypeOfAnElement()
    {
        // walls refer to a style, a category element and the type of the walls; the references vote and the style comes first
        var style = new Element { Id = 1001 };
        var categoryElement = new Element { Id = 1002 };
        var wallType = WithCategory(new Element { Id = 1003 }, WallsCategory, "OST_Walls");
        var walls = Enumerable.Range(1, 3).Select(id => WithCategory(
            new Element { Id = id, References = [1001, 1002, 1003] }, WallsCategory, "OST_Walls")).ToArray();
        // walls whose references vote for the type first
        var typeFirst = Enumerable.Range(4, 3).Select(id => WithCategory(
            new Element { Id = id, References = [1003, 1001] }, WallsCategory, "OST_Walls")).ToArray();
        var info = new RevitFileInfo();
        info.Elements.AddRange(walls);
        info.Elements.AddRange(typeFirst);
        info.Elements.AddRange([style, categoryElement, wallType]);
        var state = StateOf((1001, GraphicStyleClass), (1002, CategoryElementClass));

        ElementBuilder.ResolveTypeParams(info, info.Elements.ToDictionary(element => element.Id), state);

        Assert.All(walls, wall => Assert.False(HasTypeParameter(wall)));
        Assert.All(walls, wall => Assert.Equal(1001, wall.TypeGuessOnNoType));
        Assert.All(typeFirst, wall => Assert.Equal(1003, wall.Parameters.Single(parameter => parameter.Id == -1002050).Value));
        Assert.All(typeFirst, wall => Assert.Equal(0, wall.TypeGuessOnNoType));
    }

    [Fact]
    public void ResolveTypeParams_CountsOneVotePerOwnerAndKeepsTheFirstTiedReference()
    {
        var first = WithCategory(new Element { Id = 1, References = [1002, 1001, 1001] }, WallsCategory, "OST_Walls");
        var second = WithCategory(new Element { Id = 2, References = [1001, 1002] }, WallsCategory, "OST_Walls");
        var alone = WithCategory(new Element { Id = 3, References = [1003, 1003] }, WallsCategory, "OST_Walls");
        var info = new RevitFileInfo();
        info.Elements.AddRange([first, second, alone, new() { Id = 1001 }, new() { Id = 1002 }, new() { Id = 1003 }]);

        ElementBuilder.ResolveTypeParams(info, info.Elements.ToDictionary(element => element.Id));

        Assert.Equal(1002, Assert.Single(first.Parameters, p => p.Id == -1002050).Value);
        Assert.Equal(1001, Assert.Single(second.Parameters, p => p.Id == -1002050).Value);
        Assert.False(HasTypeParameter(alone));
    }

    [Fact]
    public void ResolveTypeParams_FollowsTheTypeIdOfAnElementWhoseVoteLandsOnAStyle()
    {
        // the references of all walls vote for the style, which comes first; the type id of one wall names a type of walls
        var style = new Element { Id = 1001 };
        var wallType = WithCategory(new Element { Id = 1003 }, WallsCategory, "OST_Walls");
        var withTypeId = WithCategory(new Element { Id = 1, TypeId = 1003, References = [1001, 1003] }, WallsCategory, "OST_Walls");
        var withoutTypeId = WithCategory(new Element { Id = 2, TypeId = -1, References = [1001, 1003] }, WallsCategory, "OST_Walls");
        var info = new RevitFileInfo();
        info.Elements.AddRange([style, wallType, withTypeId, withoutTypeId]);
        var state = StateOf((1001, GraphicStyleClass));

        ElementBuilder.ResolveTypeParams(info, info.Elements.ToDictionary(element => element.Id), state);

        Assert.Equal(1003, withTypeId.Parameters.Single(parameter => parameter.Id == -1002050).Value);
        Assert.Equal(0, withTypeId.TypeGuessOnNoType);
        Assert.False(HasTypeParameter(withoutTypeId));
        Assert.Equal(1001, withoutTypeId.TypeGuessOnNoType);
    }

    [Fact]
    public void ResolveTypeParams_DoesNotFollowTheTypeIdWhereTheStyleHasTheCategoryOfTheElement()
    {
        // the style carries the category of the walls, so the type id does not improve the category of the guess
        var style = WithCategory(new Element { Id = 1001 }, WallsCategory, "OST_Walls");
        var wallType = WithCategory(new Element { Id = 1003 }, WallsCategory, "OST_Walls");
        var walls = Enumerable.Range(1, 3).Select(id => WithCategory(
            new Element { Id = id, TypeId = 1003, References = [1001, 1003] }, WallsCategory, "OST_Walls")).ToArray();
        var info = new RevitFileInfo();
        info.Elements.AddRange(walls);
        info.Elements.AddRange([style, wallType]);
        var state = StateOf((1001, GraphicStyleClass));

        ElementBuilder.ResolveTypeParams(info, info.Elements.ToDictionary(element => element.Id), state);

        Assert.All(walls, wall => Assert.False(HasTypeParameter(wall)));
        Assert.All(walls, wall => Assert.Equal(1001, wall.TypeGuessOnNoType));
    }

    [Fact]
    public void ResolveTypeParams_DoesNotFollowATypeIdThatIsNoTypeOfTheCategoryOfTheElement()
    {
        // the type id of the walls names an element that has no category: it is no type of walls, and the later fix of the type
        // parameters would not put it in the place of the style either, so the walls have none
        var style = new Element { Id = 1001 };
        var notAType = new Element { Id = 1003 };
        var walls = Enumerable.Range(1, 2).Select(id => WithCategory(
            new Element { Id = id, TypeId = 1003, References = [1001, 1003] }, WallsCategory, "OST_Walls")).ToArray();
        var info = new RevitFileInfo();
        info.Elements.AddRange(walls);
        info.Elements.AddRange([style, notAType]);
        var state = StateOf((1001, GraphicStyleClass));

        ElementBuilder.ResolveTypeParams(info, info.Elements.ToDictionary(element => element.Id), state);

        Assert.All(walls, wall => Assert.False(HasTypeParameter(wall)));
        Assert.All(walls, wall => Assert.Equal(1001, wall.TypeGuessOnNoType));
    }

    [Fact]
    public void ResolveTypeParams_TakesNoStyleAsTheDimensionStyleOfAWeakDimension()
    {
        // a weak dimension takes the first thing it refers to as its type; it does not take a style
        var style = new Element { Id = 277 };
        var dimensionStyle = new Element { Id = 278 };
        var byStyle = WithCategory(new Element { Id = 1, References = [277] }, -2000261, "OST_Dimensions");
        var byDimensionStyle = WithCategory(new Element { Id = 2, References = [278] }, -2000261, "OST_Dimensions");
        // 1003 is a known type (another dimension carries it); the guess of this dimension stops at the style
        var carrier = WithCategory(new Element { Id = 3, Parameters = [TypeParameter(1003)] }, -2000261, "OST_Dimensions");
        var byStyleThenType = WithCategory(new Element { Id = 4, References = [277, 1003] }, -2000261, "OST_Dimensions");
        var info = new RevitFileInfo();
        info.Elements.AddRange([style, dimensionStyle, byStyle, byDimensionStyle, carrier, byStyleThenType]);
        var state = StateOf((277, GraphicStyleClass));

        ElementBuilder.ResolveTypeParams(info, info.Elements.ToDictionary(element => element.Id), state);

        Assert.False(HasTypeParameter(byStyle));
        Assert.False(HasTypeParameter(byStyleThenType));    // the vote does not take another type in the style's place
        Assert.Equal(277, byStyle.TypeGuessOnNoType);
        Assert.Equal(277, byStyleThenType.TypeGuessOnNoType);
        Assert.Equal(278, byDimensionStyle.Parameters.Single(parameter => parameter.Id == -1002050).Value);
    }

    [Fact]
    public void ResolveTypeParams_TakesNoStyleAsTheKnownTypeOfAnElementWithoutCategory()
    {
        // another element names the style as its type parameter, which makes it a known type; it stays no type for the element
        var style = new Element { Id = 1001 };
        var wallType = WithCategory(new Element { Id = 1003 }, WallsCategory, "OST_Walls");
        var carrier = WithCategory(new Element { Id = 1, Parameters = [TypeParameter(1001)] }, WallsCategory, "OST_Walls");
        var wall = WithCategory(new Element { Id = 2, Parameters = [TypeParameter(1003)] }, WallsCategory, "OST_Walls");
        var onlyTheStyle = new Element { Id = 1002, References = [1001] };
        var theTypeOfWalls = new Element { Id = 1004, References = [1003] };
        var info = new RevitFileInfo();
        info.Elements.AddRange([style, wallType, carrier, wall, onlyTheStyle, theTypeOfWalls]);
        var state = StateOf((1001, GraphicStyleClass));

        ElementBuilder.ResolveTypeParams(info, info.Elements.ToDictionary(element => element.Id), state);

        Assert.False(HasTypeParameter(onlyTheStyle));
        // an element of another kind keeps taking the known type
        Assert.Equal(1003, theTypeOfWalls.Parameters.Single(parameter => parameter.Id == -1002050).Value);
    }

    [Fact]
    public void PostProcess_TakesNoGraphicStyleAsTheMaterialOfAWall()
    {
        var material = WithCategory(new Element { Id = 12, TypeId = -1 }, MaterialsCategory, "OST_Materials");
        var materialLike = WithCategory(new Element { Id = 13, TypeId = -1 }, MaterialsCategory, "OST_Materials");
        // the style takes the category of the element its type guess names, and then counts as a material by category
        var style = new Element { Id = 30, TypeId = 13 };
        var wall = WithCategory(new Element { Id = 40, TypeId = -1, References = [30, 12] }, WallsCategory, "OST_Walls");
        var info = new RevitFileInfo();
        info.Elements.AddRange([material, materialLike, style, wall]);
        var state = StateOf((12, 2486), (30, GraphicStyleClass));

        ElementBuilder.PostProcess(info, state);

        Assert.Equal(12, wall.Parameters.Single(parameter => parameter.Id == -1005500).Value);
    }

    [Fact]
    public void EnrichTypeLevelBips_TakesAsMaterialOnlyAMaterialElement()
    {
        // an element carries the category of materials when the elements it refers to do; that makes it no material
        var carrier = WithCategory(new Element { Id = 20, TypeId = -1, Name = "Arrow 1" }, MaterialsCategory, "OST_Materials");
        var material = WithCategory(new Element { Id = 21, TypeId = -1, Name = "Concrete" }, MaterialsCategory, "OST_Materials");
        var onlyCarrier = WithCategory(new Element { Id = 50, TypeId = -1, References = [20] }, WallsCategory, "OST_Walls");
        var withMaterial = WithCategory(new Element { Id = 51, TypeId = -1, References = [20, 21] }, WallsCategory, "OST_Walls");
        var elements = new[] { carrier, material, onlyCarrier, withMaterial };
        var info = new RevitFileInfo();
        info.Elements.AddRange(elements);
        var state = StateOf((20, 3972), (21, MaterialClass));

        ElementBuilder.EnrichTypeLevelBips(info, state, elements.ToDictionary(element => element.Id));

        Assert.DoesNotContain(onlyCarrier.Parameters, parameter => parameter.Id == -1005500);
        Assert.Equal(21, withMaterial.Parameters.Single(parameter => parameter.Id == -1005500).Value);
    }

    /// <summary>A number the scan finds under the cover parameter, which holds an element, does not take the place of the cover type.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AddBipDoubles_LeavesAParameterThatHoldsAnElementToItsReference(bool ownLayout)
    {
        var cover = WithCategory(new Element { Id = 30, TypeId = -1 }, -2009014, "OST_CoverType");
        var column = WithCategory(new Element { Id = 50, TypeId = -1, References = [30] }, -2001330, "OST_StructuralColumns");
        var state = new ParsingState { WideSchema = ownLayout ? new FileSchema(new SchemaDocument()) : null, R22View = true };
        state.ElemBipDoubles[50] = new() { [-1013437] = 0, [-1001105] = 10 };

        ElementBuilder.AddBipDoubles(column, 50, state, []);
        var info = new RevitFileInfo { Elements = [cover, column] };
        ElementBuilder.EnrichTypeLevelBips(info, state, info.Elements.ToDictionary(element => element.Id));

        var other = column.Parameters.Single(parameter => parameter.Id == -1013437);
        Assert.Equal(30, other.Value);
        Assert.Equal(ownLayout ? StorageType.ElementId : StorageType.Double, other.StorageType);
        Assert.Equal(10.0, column.Parameters.Single(parameter => parameter.Id == -1001105).Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EnrichTypeLevelBips_TakesAsFillPatternOnlyAFillPatternElement(bool categorized)
    {
        // named elements without a category in the id range of the old guess: a dimension style and a parameter element
        var dimensionStyle = new Element { Id = 277, TypeId = -1, Name = "Arrow 1" };
        var parameterElement = new Element { Id = 3000, TypeId = -1, Name = "Floor number" };
        var fillPattern = new Element { Id = 442, TypeId = -1, Name = "Concrete" };
        var category = WithCategory(new Element { Id = 443, TypeId = -1 }, -2000081, "OST_FillPatterns");
        var style = new Element { Id = 444, TypeId = -1, Category = "OST_FillPatterns" };
        if (categorized) WithCategory(fillPattern, -2000081, "OST_FillPatterns");
        var onlyOthers = WithCategory(new Element { Id = 50, TypeId = -1, References = [277, 3000] }, WallsCategory, "OST_Walls");
        var onlyCategory = WithCategory(new Element { Id = 51, TypeId = -1, References = [443] }, WallsCategory, "OST_Walls");
        var onlyStyle = WithCategory(new Element { Id = 52, TypeId = -1, References = [444] }, WallsCategory, "OST_Walls");
        var withFillPattern = WithCategory(new Element { Id = 53, TypeId = -1, References = [443, 444, 442] }, WallsCategory, "OST_Walls");
        var elements = new[] { dimensionStyle, parameterElement, fillPattern, category, style, onlyOthers, onlyCategory, onlyStyle, withFillPattern };
        var info = new RevitFileInfo();
        info.Elements.AddRange(elements);
        var state = StateOf((277, 174), (3000, 2873), (442, FillPatternClass), (443, CategoryElementClass), (444, GraphicStyleClass));

        ElementBuilder.EnrichTypeLevelBips(info, state, elements.ToDictionary(element => element.Id));

        Assert.DoesNotContain(onlyOthers.Parameters, parameter => parameter.Id == -1002106);
        Assert.DoesNotContain(onlyCategory.Parameters, parameter => parameter.Id == -1002106);
        Assert.DoesNotContain(onlyStyle.Parameters, parameter => parameter.Id == -1002106);
        Assert.Equal(442, withFillPattern.Parameters.Single(parameter => parameter.Id == -1002106).Value);
    }

    [Fact]
    public void EnrichTypeLevelBips_RemovesAVotedTypeOfAnotherCategoryOnlyWhereTheStyleOfTheTypeIdHasTheCategoryOfTheElement()
    {
        // 1011 is a voted type of ducts. The type id of the first wall named a style that has no category of walls: the type id
        // would not have replaced the voted type, so it stays. The style of the second wall has the category of walls: the type id
        // would have replaced the voted type, so there is none now, and no other takes its place
        var voted = WithCategory(new Element { Id = 1011, TypeId = -1 }, DuctsCategory, "OST_DuctCurves");
        var styleOfDucts = WithCategory(new Element { Id = 1005, TypeId = -1 }, DuctsCategory, "OST_DuctCurves");
        var styleOfWalls = WithCategory(new Element { Id = 1006, TypeId = -1 }, WallsCategory, "OST_Walls");
        var keeps = WithCategory(new Element { Id = 50, TypeId = -1, Parameters = [TypeParameter(1011)] }, WallsCategory, "OST_Walls");
        keeps.TypeIdOnNoType = 1005;
        var loses = WithCategory(new Element { Id = 51, TypeId = -1, Parameters = [TypeParameter(1011)] }, WallsCategory, "OST_Walls");
        loses.TypeIdOnNoType = 1006;
        var elements = new[] { voted, styleOfDucts, styleOfWalls, keeps, loses };
        var info = new RevitFileInfo();
        info.Elements.AddRange(elements);
        var state = StateOf((1005, GraphicStyleClass), (1006, GraphicStyleClass));

        ElementBuilder.EnrichTypeLevelBips(info, state, elements.ToDictionary(element => element.Id));

        Assert.Equal(1011, keeps.Parameters.Single(parameter => parameter.Id == -1002050).Value);
        Assert.Equal(0, keeps.TypeGuessOnNoType);
        Assert.False(HasTypeParameter(loses));
        Assert.Equal(1006, loses.TypeGuessOnNoType);
    }

    [Fact]
    public void EnrichTypeLevelBips_KeepsATypeParameterThatTheFileStoresWhereTheTypeIdNamedAStyle()
    {
        // what the file stores in the fields of an element stays as it was read, also where the type id named a style
        var voted = WithCategory(new Element { Id = 1011, TypeId = -1 }, DuctsCategory, "OST_DuctCurves");
        var styleOfWalls = WithCategory(new Element { Id = 1006, TypeId = -1 }, WallsCategory, "OST_Walls");
        var parameter = TypeParameter(1011);
        parameter.FromNativeFields = true;
        var wall = WithCategory(new Element { Id = 50, TypeId = -1, Parameters = [parameter] }, WallsCategory, "OST_Walls");
        wall.TypeIdOnNoType = 1006;
        var elements = new[] { voted, styleOfWalls, wall };
        var info = new RevitFileInfo();
        info.Elements.AddRange(elements);
        var state = StateOf((1006, GraphicStyleClass));

        ElementBuilder.EnrichTypeLevelBips(info, state, elements.ToDictionary(element => element.Id));

        Assert.Equal(1011, wall.Parameters.Single(candidate => candidate.Id == -1002050).Value);
        Assert.Equal(0, wall.TypeGuessOnNoType);
    }

    [Fact]
    public void PostProcess_GivesAStyleAndACategoryElementNoTypeIdAndNoTypeParametersFromTheirReferences()
    {
        // the file stores no type for a graphic style or a category element: what the references of one would give it (the type id
        // of the lowest same-category reference, the vote of the type parameters, the family parameter that follows) is a guess
        // about something that has no type, while an element that is not one of them gets the same guess as ever
        var type = WithCategory(new Element { Id = 1011, TypeId = -1 }, DuctsCategory, "OST_DuctCurves");
        var carrier = WithCategory(new Element { Id = 1039, TypeId = -1, Parameters = [TypeParameter(1011)] }, DuctsCategory, "OST_DuctCurves");
        var style = WithCategory(new Element { Id = 1040, TypeId = -1, References = [1011, 1040] }, DuctsCategory, "OST_DuctCurves");
        var categoryElement = WithCategory(new Element { Id = 1041, TypeId = -1, References = [1011, 1041] }, DuctsCategory, "OST_DuctCurves");
        var duct = WithCategory(new Element { Id = 1042, TypeId = -1, References = [1011] }, DuctsCategory, "OST_DuctCurves");
        var info = new RevitFileInfo();
        info.Elements.AddRange([type, carrier, style, categoryElement, duct]);
        var state = StateOf((1040, GraphicStyleClass), (1041, CategoryElementClass));

        ElementBuilder.PostProcess(info, state);

        Assert.Equal(1011, duct.TypeId);
        Assert.Equal(1011, duct.Parameters.Single(parameter => parameter.Id == -1002050).Value);
        foreach (var noType in new[] { style, categoryElement })
        {
            Assert.Equal(-1, noType.TypeId);
            Assert.DoesNotContain(noType.Parameters, parameter => parameter.Id is -1002050 or -1002000 or -1002052 or -1002051);
        }
    }

    [Fact]
    public void PostProcess_KeepsTheFamilyThatTheFileStoresOnAStyle()
    {
        // m_famId of the record is what the file stores: the family parameter of a style is the family that owns it
        var family = WithCategory(new Element { Id = 1011, TypeId = -1 }, DuctsCategory, "OST_DuctCurves");
        var familyParameter = BipHelpers.MakeBipParam(-1002051, "ELEM_FAMILY_PARAM", StorageType.ElementId, 1011);
        familyParameter.FromNativeFields = true;
        var style = WithCategory(new Element { Id = 1040, TypeId = -1, References = [1011, 1040], Parameters = [familyParameter] },
            DuctsCategory, "OST_DuctCurves");
        var info = new RevitFileInfo();
        info.Elements.AddRange([family, style]);

        ElementBuilder.PostProcess(info, StateOf((1040, GraphicStyleClass)));

        Assert.Equal(-1, style.TypeId);
        Assert.Equal(1011, style.Parameters.Single(parameter => parameter.Id == -1002051).Value);
        Assert.DoesNotContain(style.Parameters, parameter => parameter.Id is -1002050 or -1002000 or -1002052);
    }
}
