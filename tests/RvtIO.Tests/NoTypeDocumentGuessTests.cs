using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests;

/// <summary>
/// The type that a document gives an element without one from the elements it refers to is never a graphic style or a category
/// element, and an element whose earlier guess named one of them stays without a type instead of getting another.
/// </summary>
public class NoTypeDocumentGuessTests
{
    private const int DuctsCategory = -2008000;

    private static Element Duct(int id, params int[] references) =>
        new() { Id = id, TypeId = -1, CategoryId = DuctsCategory, Category = "OST_DuctCurves", References = [.. references] };

    private static int? TypeParameter(Element element) =>
        element.Parameters.FirstOrDefault(parameter => parameter.DefinitionName == "ELEM_TYPE_PARAM")?.Value as int?;

    private static IReadOnlyDictionary<int, Element> Open(params Element[] elements)
    {
        var info = new RevitFileInfo();
        info.Elements.AddRange(elements);
        return RvtDocument.FromInfo(info).Elements.ToDictionary(element => element.Id);
    }

    [Fact]
    public void FromInfo_GivesAnElementWithoutTypeTheElementItRefersToAsItsType()
    {
        var type = Duct(2001);
        var duct = Duct(2003, 2001);

        var elements = Open(type, duct);

        Assert.Equal(2001, TypeParameter(elements[2003]));
    }

    [Fact]
    public void FromInfo_GivesNoOtherTypeToAnElementWhoseGuessWasNoType()
    {
        var type = Duct(2001);
        var duct = Duct(2003, 2001);
        duct.TypeGuessOnNoType = 2005;

        var elements = Open(type, duct);

        Assert.Null(TypeParameter(elements[2003]));
    }

    [Fact]
    public void FromInfo_TakesNoElementWhoseGuessWasNoTypeAsATypeOfAnother()
    {
        var flagged = Duct(2002);
        flagged.TypeGuessOnNoType = 2005;
        var duct = Duct(2003, 2002);

        var elements = Open(flagged, duct);

        Assert.Null(TypeParameter(elements[2003]));
    }

    /// <summary>A sketch that guessed the placed element it belongs to as its type does not make it one: in a file read by its own
    /// schema, which says that the class is no symbol, the element still takes the name of its type.</summary>
    [Theory]
    [InlineData(true, "Type A")]
    [InlineData(false, "a string near the id")]
    public void FromInfo_NamesAnElementByItsTypeAlthoughAnotherElementTookItForAType(bool ownSchema, string expected)
    {
        var type = Duct(2001);
        type.Name = "Type A";
        var duct = Duct(2003, 2001);
        duct.Name = "a string near the id";
        var guess = Duct(2009, 2003);
        foreach (var (element, typeId) in new[] { (duct, 2001), (guess, 2003) })
            element.Parameters.Add(RvtIO.Parsing.BipHelpers.MakeBipParam((int)BuiltIns.BuiltInParameter.ELEM_TYPE_PARAM, "ELEM_TYPE_PARAM", StorageType.ElementId, typeId));
        foreach (var element in new[] { type, duct, guess }) element.ReadByOwnSchema = ownSchema;
        type.NativeIsSymbol = true;
        duct.NativeIsSymbol = guess.NativeIsSymbol = false;

        Assert.Equal(expected, Open(type, duct, guess)[2003].Name);
    }

    [Fact]
    public void FromInfo_KeepsTheStyleAKnownTypeToTheElementsAfterTheOneThatNamedIt()
    {
        // the first duct names the style as its type, which makes the style a known type to the guess of the second duct;
        // that duct finds it before the other element of its category, as it always did, and so has no type
        var style = Duct(2005);
        style.NativeRecordClass = 2050;
        var other = Duct(2001);
        var first = Duct(2006, 2005);
        var second = Duct(2008, 2001, 2005);

        var elements = Open(style, other, first, second);

        Assert.Null(TypeParameter(elements[2006]));
        Assert.Null(TypeParameter(elements[2008]));
        Assert.Equal(2005, elements[2008].TypeGuessOnNoType);
    }

    [Fact]
    public void FromInfo_KeepsTheStyleAKnownTypeToTheElementsAfterTheOneWhoseEarlierGuessNamedIt()
    {
        // the vote of the first duct named the style before: it counts as a known type here too
        var style = Duct(2005);
        style.NativeRecordClass = 2050;
        var other = Duct(2001);
        var first = Duct(2006);
        first.TypeGuessOnNoType = 2005;
        var second = Duct(2008, 2001, 2005);

        var elements = Open(style, other, first, second);

        Assert.Null(TypeParameter(elements[2008]));
        Assert.Equal(2005, elements[2008].TypeGuessOnNoType);
    }

    [Fact]
    public void FromInfo_GivesAStyleAndACategoryElementNoTypeFromTheElementsTheyRefer()
    {
        // the file stores no type for either: the element they refer to is a guess about something that has no type
        var type = Duct(2001);
        var style = Duct(2005, 2001);
        style.NativeRecordClass = 2050;
        var categoryElement = Duct(2007, 2001);
        categoryElement.NativeRecordClass = 632;
        var duct = Duct(2003, 2001);
        // nothing but a style names this one, so it is no type of anything
        var namedByStyleOnly = Duct(2011);
        var styleOfIt = Duct(2013, 2011);
        styleOfIt.NativeRecordClass = 2050;
        var info = new RevitFileInfo();
        info.Elements.AddRange([type, style, categoryElement, duct, namedByStyleOnly, styleOfIt]);

        var document = RvtDocument.FromInfo(info);
        var elements = document.Elements.ToDictionary(element => element.Id);

        Assert.Equal(2001, TypeParameter(elements[2003]));
        Assert.Null(TypeParameter(elements[2005]));
        Assert.Null(TypeParameter(elements[2007]));
        Assert.Null(TypeParameter(elements[2013]));
        Assert.Contains(2001, document.TypeElementIds);
        Assert.DoesNotContain(2011, document.TypeElementIds);
    }

    [Fact]
    public void FromInfo_KeepsTheAuthoredNameOfAMaterialWhoseTypeParameterNamesAnotherElement()
    {
        // a material is a document definition, not an instance: the element its type parameter points at never gives it its
        // name, as in the name pass of the reader
        var type = Duct(2001);
        type.Name = "Typical";
        var material = new Element { Id = 2020, TypeId = -1, CategoryId = -2000700, Category = "OST_Materials", Name = "Authored", NativeRecordClass = 2486 };
        material.Parameters.Add(Parsing.BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, 2001));

        var elements = Open(type, material);

        Assert.Equal("Authored", elements[2020].Name);
    }

    [Fact]
    public void FromInfo_GivesAnElementThatOnlyCarriesTheCategoryOfMaterialsTheNameOfItsType()
    {
        // an element gets this category from what it refers to, and is a material only when the file stores it as one
        var type = Duct(2001);
        type.Name = "Typical";
        var instance = new Element { Id = 2020, TypeId = -1, CategoryId = -2000700, Category = "OST_Materials", Name = "Own", NativeRecordClass = 1926 };
        instance.Parameters.Add(Parsing.BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, 2001));

        var elements = Open(type, instance);

        Assert.Equal("Typical", elements[2020].Name);
    }

    [Fact]
    public void FromInfo_TakesNoStyleOrCategoryElementAsTheTypeOfAnElement()
    {
        var style = Duct(2005);
        style.NativeRecordClass = 2050;
        var categoryElement = Duct(2007);
        categoryElement.NativeRecordClass = 632;
        var ofStyle = Duct(2006, 2005);
        var ofCategoryElement = Duct(2008, 2007);

        var elements = Open(style, categoryElement, ofStyle, ofCategoryElement);

        Assert.Null(TypeParameter(elements[2006]));
        Assert.Null(TypeParameter(elements[2008]));
        Assert.Equal(2005, elements[2006].TypeGuessOnNoType);
        Assert.Equal(2007, elements[2008].TypeGuessOnNoType);
    }
}
