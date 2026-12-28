using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The type an element gets from its references is the same whether the file is read by its own schema or in the Revit 2022
/// layout: the vote sees the same references. In a file with its own schema only elements that refer to each other and have no type are
/// treated apart: a viewport and the drawing of its view, lines, sketches and their planes, and two elements of one class.</summary>
public class OwnSchemaCategoryAndTypeTests
{
    private static int? VotedType(bool own, string rootClass, ushort elementClass, ushort typeClass)
    {
        static Element Of(int id) => new() { Id = id, CategoryId = -2000538 };
        var known = Of(1004);
        var user = Of(1005);
        user.Parameters.Add(BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, 1004));
        var element = Of(1006);
        element.NativeRootClassName = rootClass;
        element.TypeId = 1003;
        element.References = [1003, 1004];
        var info = new RevitFileInfo();
        info.Elements.AddRange([Of(1003), known, user, element]);
        var state = new ParsingState { WideSchema = own ? new FileSchema(new SchemaDocument()) : null, R22View = true };
        state.ElemClassIdx[1006] = elementClass;
        state.ElemClassIdx[1004] = typeClass;

        ElementBuilder.ResolveTypeParams(info, info.Elements.ToDictionary(e => e.Id), state);
        return element.Parameters.SingleOrDefault(p => p.Id == -1002050)?.Value as int?;
    }

    [Theory]
    [InlineData("SWall", 3524, 1829)]
    [InlineData("DBViewType", 1200, 1829)]
    [InlineData("HubsTracker", 1201, 1829)]
    [InlineData("BoundaryConditions", 1202, 1794)]
    [InlineData("RegenSplitterElem", 3413, 1829)]
    public void Vote_GivesTheTypeOfTheRevit2022Layout(string rootClass, int elementClass, int typeClass)
    {
        Assert.Equal(1004, VotedType(false, rootClass, (ushort)elementClass, (ushort)typeClass));
        Assert.Equal(1004, VotedType(true, rootClass, (ushort)elementClass, (ushort)typeClass));
    }

    /// <summary>A sketch, its plane and a line store no type; what they refer to is a neighbour.</summary>
    [Theory]
    [InlineData("SketchPlane", 3607, 4065)]
    [InlineData("VarSketch", 4065, 3607)]
    [InlineData("NonPlanarSketch", 2571, 3607)]
    [InlineData("CurveElem", 838, 838)]
    public void Vote_GivesASketchOfAnOwnLayoutNoType(string rootClass, int elementClass, int typeClass)
    {
        Assert.Equal(1004, VotedType(false, rootClass, (ushort)elementClass, (ushort)typeClass));
        Assert.Null(VotedType(true, rootClass, (ushort)elementClass, (ushort)typeClass));
    }

    /// <summary>Two surfaces that refer to each other are no types of each other; a symbol of the class of the element can be one.</summary>
    [Theory]
    [InlineData("SiteSurface", false, false)]
    [InlineData("SiteSurface", true, true)]
    [InlineData("SiteSurface", null, true)]
    [InlineData("SurfaceType", false, true)]
    public void AnElementOfTheSameClassIsNoTypeUnlessItIsASymbol(string otherClass, bool? symbol, bool expected)
    {
        var surface = new Element { Id = 1, NativeRootClassName = "SiteSurface", NativeIsSymbol = false };
        var other = new Element { Id = 2, NativeRootClassName = otherClass, NativeIsSymbol = symbol };
        Assert.Equal(expected, surface.CanTakeTypeFrom(other));
    }

    /// <summary>An element without a category of its own has that of its type; a sketch stores no type, so the link it got is another's.</summary>
    [Theory]
    [InlineData(1829, true, -2000011)]
    [InlineData(4065, true, null)]
    [InlineData(3607, true, null)]
    [InlineData(1829, false, null)]
    public void HeaderCategoryOfType_IsNoCategoryOfASketch(int elementClass, bool own, int? expected)
    {
        var type = new Element { Id = 10, NativeIsSymbol = true, NativeHeaderCategoryId = -2000011 };
        var element = new Element { Id = 11, TypeId = 10 };
        var state = new ParsingState { WideSchema = own ? new FileSchema(new SchemaDocument()) : null, R22View = true };
        state.ElemClassIdx[11] = (ushort)elementClass;

        Assert.Equal(expected, ElementBuilder.HeaderCategoryOfType(element, new Dictionary<int, Element> { [10] = type, [11] = element }, state));
    }

    /// <summary>A graphic style and a category element store no type in either reading.</summary>
    [Theory]
    [InlineData(2050)]
    [InlineData(632)]
    public void Vote_GivesAStyleAndACategoryElementNoType(int elementClass)
    {
        Assert.Null(VotedType(false, "GStyleElem", (ushort)elementClass, 1829));
        Assert.Null(VotedType(true, "GStyleElem", (ushort)elementClass, 1829));
    }

    /// <summary>A viewport and its drawing name each other as their type. An element without a category that refers to the viewport and to a
    /// symbol has the symbol, and the viewport where it refers to no symbol.</summary>
    [Theory]
    [InlineData("Viewport", true, true, 1003)]
    [InlineData("Viewport", true, false, 1002)]
    [InlineData("Viewport", false, true, 1002)]
    [InlineData("FamilySurrogate", true, true, 1002)]
    [InlineData("DimensionStyle", true, true, 1002)]
    public void Vote_TakesASymbolBeforeAViewport(string rootClass, bool own, bool symbol, int expected)
    {
        static Element Typed(int id, int type)
        {
            var element = new Element { Id = id };
            element.Parameters.Add(BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, type));
            return element;
        }
        var viewport = Typed(1002, 1003);
        viewport.NativeRootClassName = rootClass;
        viewport.NativeIsSymbol = false;
        var viewType = new Element { Id = 1003, NativeRootClassName = "DBViewType", NativeIsSymbol = symbol };
        var viewer = new Element { Id = 1006, References = [1002, 1003] };
        var info = new RevitFileInfo();
        info.Elements.AddRange([viewport, viewType, Typed(1005, 1002), viewer]);

        ElementBuilder.ResolveTypeParams(info, info.Elements.ToDictionary(e => e.Id),
            new ParsingState { WideSchema = own ? new FileSchema(new SchemaDocument()) : null, R22View = true });

        Assert.Equal(expected, viewer.ParameterById(-1002050)?.Value);
    }

    /// <summary>A viewport and the drawing of its view refer to each other, and neither is the type of the other: in a file read by its own
    /// schema they have no type unless they refer to a symbol, and the document guesses none for them either.</summary>
    [Theory]
    [InlineData("Viewport", true, false, null)]
    [InlineData("DBDrawing", true, false, null)]
    [InlineData("Viewport", true, true, 1004)]
    [InlineData("SketchPlane", true, false, 1004)]
    [InlineData("Viewport", false, false, 1004)]
    public void AViewportAndItsDrawingAreNoTypesOfEachOther(string rootClass, bool own, bool symbol, int? expected)
    {
        static Element Of(int id, bool own, params int[] references) =>
            new() { Id = id, TypeId = -1, CategoryId = -2000510, References = [.. references], ReadByOwnSchema = own };
        var other = Of(1004, own);
        other.NativeIsSymbol = symbol;
        var user = Of(1005, own);
        user.Parameters.Add(BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, 1004));
        var element = Of(1006, own, 1004);
        element.NativeRootClassName = rootClass;
        element.NativeIsSymbol = false;
        var info = new RevitFileInfo();
        info.Elements.AddRange([other, user, element]);

        ElementBuilder.ResolveTypeParams(info, info.Elements.ToDictionary(e => e.Id),
            new ParsingState { WideSchema = own ? new FileSchema(new SchemaDocument()) : null, R22View = true });

        Assert.Equal(expected, element.ParameterById(-1002050)?.Value as int?);
        Assert.Equal(expected, RvtDocument.FromInfo(info).Elements.Single(e => e.Id == 1006).ParameterById(-1002050)?.Value as int?);
    }

    /// <summary>A viewer of a family refers to the view and to the view type. Where its category is only a guess from the family, that guess
    /// makes the view no type of it.</summary>
    [Theory]
    [InlineData("Viewer", true, true, 1005)]
    [InlineData("Viewer", true, false, 1004)]
    [InlineData("Viewer", false, true, 1004)]
    [InlineData("SketchPlane", true, true, 1004)]
    public void AViewOfAGuessedCategoryIsNoTypeOfItsViewer(string rootClass, bool own, bool categoryOfFamily, int expected)
    {
        var view = new Element { Id = 1004, NativeRootClassName = "DBViewDrafting", NativeIsSymbol = false };
        var viewType = new Element { Id = 1005, NativeRootClassName = "DBViewType", NativeIsSymbol = true };
        var viewer = new Element { Id = 1006, NativeRootClassName = rootClass, NativeIsSymbol = false, References = [1006, 1004, 1005] };

        int type = ElementBuilder.SymbolBeforeViewport(viewer, 1004, new[] { view, viewType, viewer }.ToDictionary(e => e.Id),
            new ParsingState { WideSchema = own ? new FileSchema(new SchemaDocument()) : null, R22View = true }, categoryOfFamily);

        Assert.Equal(expected, type);
    }
}
