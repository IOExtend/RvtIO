using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The type an element gets from its references is the same whether the file is read by its own schema or in the Revit 2022
/// layout: the vote sees the same references. Where the file has its own schema, that also says which
/// elements are symbols: only these are types, and lines, sketches and their planes have none.</summary>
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

    /// <summary>Only a symbol is a type, whatever the class of the element, and a symbol has no type itself. A file in the Revit 2022
    /// layout has no schema to tell.</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(null, null, true)]
    public void OnlyASymbolIsATypeAndItHasNone(bool? symbol, bool? otherSymbol, bool expected)
    {
        var element = new Element { Id = 1, NativeRootClassName = "SiteSurface", NativeIsSymbol = symbol };
        var other = new Element { Id = 2, NativeRootClassName = "SurfaceType", NativeIsSymbol = otherSymbol };
        Assert.Equal(expected, element.CanTakeTypeFrom(other));
    }

    /// <summary>The view of the project browser refers to the browser organizations of the file, which are symbols but no view types.</summary>
    [Theory]
    [InlineData("DBViewProject", "BrowserOrganization", false)]
    [InlineData("DBViewProject", "DBViewType", true)]
    [InlineData("DBViewProject", "DBViewTypeAreaPlan", true)]
    [InlineData("Wall", "BrowserOrganization", true)]
    public void OnlyAViewTypeIsTheTypeOfAView(string elementClass, string typeClass, bool expected)
    {
        var element = new Element { Id = 1, NativeRootClassName = elementClass, NativeIsSymbol = false,
            NativeRootClassChain = elementClass == "DBViewProject" ? ["DBViewProject", "DBView", "Element"] : [elementClass, "Element"] };
        var type = new Element { Id = 2, NativeRootClassName = typeClass, NativeIsSymbol = true,
            NativeRootClassChain = typeClass == "DBViewTypeAreaPlan" ? [typeClass, "DBViewType", "Symbol"] : [typeClass, "Symbol"] };
        Assert.Equal(expected, element.CanTakeTypeFrom(type));
    }

    /// <summary>A run refers to its own type and to the type of its support, which another run has as its type parameter: where the file names
    /// the type of the run, its parameters name that one. So do they with a type that was
    /// picked among the references, for the element is named by that one. Where the header stores no category, as for an element that watches
    /// a link, the vote has to find a type as well.</summary>
    [Theory]
    [InlineData(true, false, true, 1004)]
    [InlineData(false, false, true, 1004)]
    [InlineData(true, true, true, 1004)]
    [InlineData(false, true, true, 1004)]
    [InlineData(true, true, false, 1004)]
    [InlineData(false, true, false, null)]
    public void TheTypeParametersNameTheTypeTheElementIsKnownBy(bool support, bool picked, bool headerCategory, int? expected)
    {
        static Element Of(int id, string name, bool symbol, int type, params int[] references) => new()
        {
            Id = id, TypeId = type, CategoryId = -2009000, NativeRootClassName = name, NativeIsSymbol = symbol, ReadByOwnSchema = true,
            References = [.. references],
        };
        var run = Of(1006, "StairsRun", false, 1004, support ? [1005, 1004] : [1004]);
        run.NativeHeaderCategoryId = headerCategory ? -2009000 : -1;
        var other = Of(1007, "StairsRun", false, -1);
        other.Parameters.Add(BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, 1005));
        var info = new RevitFileInfo();
        info.Elements.AddRange([Of(1004, "StairsRunType", true, -1), Of(1005, "StairsSupportType", true, -1), run, other]);
        var state = new ParsingState { WideSchema = new FileSchema(new SchemaDocument()), R22View = true };
        if (picked) state.PickedTypes.Add(1006);

        ElementBuilder.ResolveTypeParams(info, info.Elements.ToDictionary(e => e.Id), state);

        foreach (int id in new[] { -1002050, -1002052, -1002000 }) Assert.Equal(expected, run.ParameterById(id)?.Value as int?);
    }

    /// <summary>A run that names no type refers to two symbols of its category, and another run stores the second one. The vote decides once: the
    /// type id, the type parameters and the name follow the same symbol, also in the document made of the elements.</summary>
    [Theory]
    [InlineData(true, 1005)]
    [InlineData(false, 1004)]
    public void APickedTypeIsTheOneOfTheParametersAndTheName(bool voted, int expected)
    {
        static Element Of(int id, string name, bool symbol, params int[] references) => new()
        {
            Id = id, TypeId = -1, CategoryId = -2000920, NativeRootClassName = name, NativeIsSymbol = symbol, References = [.. references],
            NativeHeaderCategoryId = -2000920, ReadByOwnSchema = true,
        };
        var (first, second) = (Of(1004, "StairsRunType", true), Of(1005, "StairsRunType", true));
        (first.Name, second.Name) = ("First", "Second");
        var run = Of(1006, "StairsRun", false, 1004, 1005);
        var other = Of(1007, "StairsRun", false, 1005);
        if (voted)
        {
            other.TypeId = 1005;
            other.Parameters.Add(BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, 1005));
        }
        else other.References = [];
        var info = new RevitFileInfo();
        info.Elements.AddRange([first, second, run, other]);

        ElementBuilder.PostProcess(info, OwnState());

        foreach (var element in new[] { run, RvtDocument.FromInfo(info).Elements.Single(e => e.Id == 1006) })
        {
            Assert.Equal(expected, element.TypeElementId);
            foreach (int id in new[] { -1002050, -1002052, -1002000 }) Assert.Equal(expected, element.ParameterById(id)?.Value);
            Assert.Equal(expected == 1005 ? "Second" : "First", element.Name);
        }
    }

    /// <summary>A viewport names its drawing and the view it shows, and that view stores its type: the drawing takes that one of the view types
    /// it refers to, in any order, and whether the viewport or another view type has the lowest id. It takes no view type it does not refer to.</summary>
    [Theory]
    [InlineData(1002, true, true, 1005)]
    [InlineData(1002, false, true, 1005)]
    [InlineData(1009, true, true, 1005)]
    [InlineData(1009, false, true, 1005)]
    [InlineData(1002, true, false, -1)]
    public void ADrawingTakesTheTypeOfTheViewItsViewportShows(int viewportId, bool otherFirst, bool refersToTypes, int expected)
    {
        static Element Of(int id, string name, bool symbol, params int[] references) => new()
        {
            Id = id, TypeId = -1, CategoryId = -2000510, NativeRootClassName = name, NativeIsSymbol = symbol, References = [.. references],
            NativeHeaderCategoryId = -2000510, ReadByOwnSchema = true,
        };
        int[] types = !refersToTypes ? [] : otherFirst ? [1004, 1005] : [1005, 1004];
        var drawing = Of(1006, "DBDrawing", false, [viewportId, .. types]);
        var info = new RevitFileInfo();
        info.Elements.AddRange([Of(viewportId, "Viewport", false), Of(1004, "DBViewType", true), Of(1005, "DBViewType", true), drawing]);
        var state = OwnState();
        var (viewport, view) = (new TfBlockDeserializer.NativeParams(), new TfBlockDeserializer.NativeParams());
        viewport.Fields["1990:m_dbDrawingId"] = 1006;
        viewport.Fields["1990:m_dbViewId"] = 1008;
        view.Fields["m_dbViewTypeId"] = 1005;
        (state.NativeParams[(uint)viewportId], state.NativeParams[1008]) = (viewport, view);

        ElementBuilder.PostProcess(info, state);

        Assert.Equal(expected, drawing.TypeElementId);
        Assert.Equal(expected > 0 ? expected : null, drawing.ParameterById(-1002050)?.Value as int?);
    }

    /// <summary>The stored view type of a drawing needs no vote, whatever category its header stores: the type and the parameters are that one,
    /// also in the document made of the elements, which makes no guess of its own. No type names the drawing: its view has no name here.</summary>
    [Theory]
    [InlineData(null, true)]
    [InlineData(null, false)]
    [InlineData(-1, true)]
    [InlineData(-1, false)]
    [InlineData(-2000510, true)]
    public void TheStoredViewTypeOfADrawingIsTheOneOfItsParameters(int? headerCategory, bool otherFirst)
    {
        static Element Of(int id, string name, bool symbol, params int[] references) => new()
        {
            Id = id, TypeId = -1, CategoryId = -2000510, NativeRootClassName = name, NativeIsSymbol = symbol, References = [.. references],
            NativeHeaderCategoryId = -2000510, ReadByOwnSchema = true,
        };
        var drawing = Of(1006, "DBDrawing", false, otherFirst ? [1002, 1004, 1005] : [1002, 1005, 1004]);
        drawing.NativeHeaderCategoryId = headerCategory;
        var (other, shown) = (Of(1004, "DBViewType", true), Of(1005, "DBViewType", true));
        (other.Name, shown.Name) = ("Other", "Shown");
        var info = new RevitFileInfo();
        info.Elements.AddRange([Of(1002, "Viewport", false), other, shown, drawing]);
        var state = OwnState();
        var (viewport, view) = (new TfBlockDeserializer.NativeParams(), new TfBlockDeserializer.NativeParams());
        viewport.Fields["1990:m_dbDrawingId"] = 1006;
        viewport.Fields["1990:m_dbViewId"] = 1008;
        view.Fields["m_dbViewTypeId"] = 1005;
        (state.NativeParams[1002], state.NativeParams[1008]) = (viewport, view);

        ElementBuilder.PostProcess(info, state);

        foreach (var element in new[] { drawing, RvtDocument.FromInfo(info).Elements.Single(e => e.Id == 1006) })
        {
            Assert.Equal(1005, element.TypeElementId);
            foreach (int id in new[] { -1002050, -1002052, -1002000 }) Assert.Equal(1005, element.ParameterById(id)?.Value);
            Assert.Null(element.Name);
        }
    }

    /// <summary>The stored view type of a drawing stays its type where it refers to a family symbol as well, also where that has the lowest id or
    /// another drawing has it as its type: the vote is for guesses only.</summary>
    [Theory]
    [InlineData(1002, true)]
    [InlineData(1002, false)]
    [InlineData(1009, true)]
    [InlineData(1009, false)]
    public void NoVoteReplacesTheStoredViewTypeOfADrawing(int viewportId, bool voted)
    {
        static Element Of(int id, string name, bool symbol, params int[] references) => new()
        {
            Id = id, TypeId = -1, CategoryId = -2000510, NativeRootClassName = name, NativeIsSymbol = symbol, References = [.. references],
            NativeHeaderCategoryId = -2000510, ReadByOwnSchema = true,
        };
        var (other, shown) = (Of(1004, "FamilySymbol", true), Of(1005, "DBViewType", true));
        (other.Name, shown.Name) = ("Other", "Shown");
        var drawing = Of(1006, "DBDrawing", false, viewportId, 1004, 1005);
        var next = Of(1007, "DBDrawing", false, 1004);
        if (voted) next.Parameters.Add(BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, 1004));
        else next.References = [];
        var info = new RevitFileInfo();
        info.Elements.AddRange([Of(viewportId, "Viewport", false), other, shown, drawing, next]);
        var state = OwnState();
        var (viewport, view) = (new TfBlockDeserializer.NativeParams(), new TfBlockDeserializer.NativeParams());
        viewport.Fields["1990:m_dbDrawingId"] = 1006;
        viewport.Fields["1990:m_dbViewId"] = 1008;
        view.Fields["m_dbViewTypeId"] = 1005;
        (state.NativeParams[(uint)viewportId], state.NativeParams[1008]) = (viewport, view);

        ElementBuilder.PostProcess(info, state);

        foreach (var element in new[] { drawing, RvtDocument.FromInfo(info).Elements.Single(e => e.Id == 1006) })
        {
            Assert.Equal(1005, element.TypeElementId);
            foreach (int id in new[] { -1002050, -1002052, -1002000 }) Assert.Equal(1005, element.ParameterById(id)?.Value);
            Assert.Null(element.Name);
        }
    }

    /// <summary>The type the record of a wall names stays its type, whatever the ids and the votes of the other symbols it refers to are. A record
    /// that is there twice names none.</summary>
    [Theory]
    [InlineData(1, 1005)]
    [InlineData(2, 1004)]
    public void NoVoteReplacesTheTypeTheRecordOfAWallNames(int blocks, int expected)
    {
        static Element Of(int id, string name, bool symbol, params int[] references) => new()
        {
            Id = id, TypeId = -1, CategoryId = -2000011, NativeRootClassName = name, NativeIsSymbol = symbol, References = [.. references],
            NativeHeaderCategoryId = -2000011, ReadByOwnSchema = true,
        };
        var wall = Of(1006, "SWall", false, 1004, 1005);
        var next = Of(1007, "SWall", false, 1004);
        next.Parameters.Add(BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, 1004));
        var info = new RevitFileInfo();
        info.Elements.AddRange([Of(1004, "BasicWallType", true), Of(1005, "BasicWallType", true), wall, next]);
        var state = OwnState();
        state.SystemOccurrenceTypeIds[1006] = (blocks, 3524, 1005);

        ElementBuilder.PostProcess(info, state);

        Assert.Equal(expected, wall.TypeElementId);
        foreach (int id in new[] { -1002050, -1002052, -1002000 }) Assert.Equal(expected, wall.ParameterById(id)?.Value);
    }

    /// <summary>A foundation slab is filed under the floors and its type under the foundations: the type its record names is its type, in the reader
    /// and in the document, whether or not it refers to an ordinary floor type as well.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFoundationSlabTakesTheTypeOfAnotherCategoryItsRecordNames(bool refersToFloorType)
    {
        static Element Of(int id, string name, int category, bool symbol, params int[] references) => new()
        {
            Id = id, TypeId = -1, CategoryId = category, NativeRootClassName = name, NativeIsSymbol = symbol, References = [.. references],
            NativeHeaderCategoryId = category, ReadByOwnSchema = true,
        };
        var (ordinary, foundation) = (Of(1004, "FloorAttributes", -2000032, true), Of(1005, "FloorAttributes", -2001300, true));
        (ordinary.Name, foundation.Name) = ("Ordinary", "Foundation");
        var slab = Of(1006, "Floor", -2000032, false, refersToFloorType ? [1004, 1005] : [1005]);
        var info = new RevitFileInfo();
        info.Elements.AddRange([ordinary, foundation, slab]);
        var state = OwnState();
        state.SystemOccurrenceTypeIds[1006] = (1, 1913, 1005);

        ElementBuilder.PostProcess(info, state);

        foreach (var element in new[] { slab, RvtDocument.FromInfo(info).Elements.Single(e => e.Id == 1006) })
        {
            Assert.Equal(1005, element.TypeElementId);
            foreach (int id in new[] { -1002050, -1002052, -1002000 }) Assert.Equal(1005, element.ParameterById(id)?.Value);
            Assert.Equal("Foundation", element.Name);
        }
    }

    /// <summary>A viewer that refers to no symbol of its category takes the type its view stores, in all four type parameters. It is named by the
    /// view and not by the view type: where the view stores no name, the viewer gets none either, also in the document.</summary>
    [Theory]
    [InlineData(null, "North")]
    [InlineData(null, null)]
    [InlineData(-2003100, "North")]
    [InlineData(-2003100, null)]
    public void AViewerWithTheStoredTypeOfItsViewIsNotNamedByTheType(int? category, string? viewName)
    {
        static Element Of(int id, string name, int? category, bool symbol, params int[] references) => new()
        {
            Id = id, TypeId = -1, CategoryId = category, NativeRootClassName = name, NativeIsSymbol = symbol, References = [.. references],
            NativeHeaderCategoryId = category, ReadByOwnSchema = true,
        };
        var type = Of(1005, "DBViewType", -2000279, true);
        type.Name = "Elevation Type";
        var viewer = Of(1006, "Viewer", category, false, 1005);
        viewer.Parameters.Add(BipHelpers.MakeBipParam(-1002051, "ELEM_FAMILY_PARAM", StorageType.ElementId, -1));
        var info = new RevitFileInfo();
        info.Elements.AddRange([type, viewer]);
        var state = OwnState();
        var (own, view) = (new TfBlockDeserializer.NativeParams(), new TfBlockDeserializer.NativeParams());
        own.Fields[WideNativeParams.ViewerViewKey] = 1008;
        view.Fields["m_dbViewTypeId"] = 1005;
        (state.NativeParams[1006], state.NativeParams[1008]) = (own, view);
        if (viewName != null) state.WideNames[1008] = viewName;

        ElementBuilder.PostProcess(info, state);

        foreach (var element in new[] { viewer, RvtDocument.FromInfo(info).Elements.Single(e => e.Id == 1006) })
        {
            Assert.Equal(1005, element.TypeElementId);
            foreach (int id in new[] { -1002050, -1002051, -1002052, -1002000 }) Assert.Equal(1005, element.ParameterById(id)?.Value);
            Assert.Equal(viewName, element.Name);
        }
    }

    /// <summary>A drawing is named by the view its viewport shows, whether it refers to the type that view stores alone, to another view type first,
    /// to a symbol others have as their type, only to such a symbol, or to none.</summary>
    [Theory]
    [InlineData(1005, 1005)]
    [InlineData(1005, 1004, 1005)]
    [InlineData(1005, 1005, 1004)]
    [InlineData(1005, 1003, 1005)]
    [InlineData(1003, 1003)]
    [InlineData(-1)]
    public void ADrawingIsNamedByTheViewItShowsWhateverItRefersTo(int expected, params int[] references)
    {
        static Element Of(int id, string name, int category, bool symbol, params int[] refs) => new()
        {
            Id = id, TypeId = -1, CategoryId = category, NativeRootClassName = name, NativeIsSymbol = symbol, References = [.. refs],
            NativeHeaderCategoryId = category, ReadByOwnSchema = true, Name = symbol ? $"Type {id}" : null,
        };
        var drawing = Of(1006, "DBDrawing", -2000510, false, references);
        var next = Of(1007, "DBDrawing", -2000510, false, 1003);
        next.Parameters.Add(BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, 1003));
        var info = new RevitFileInfo();
        info.Elements.AddRange([Of(1003, "FamilySymbol", -2000510, true), Of(1004, "DBViewType", -2000510, true),
            Of(1005, "DBViewType", references.Length == 1 ? -2000279 : -2000510, true), drawing, next]);
        var state = OwnState();
        var (viewport, view) = (new TfBlockDeserializer.NativeParams(), new TfBlockDeserializer.NativeParams());
        viewport.Fields["1990:m_dbDrawingId"] = 1006;
        viewport.Fields["1990:m_dbViewId"] = 1008;
        view.Fields["m_dbViewTypeId"] = 1005;
        (state.NativeParams[1002], state.NativeParams[1008]) = (viewport, view);
        state.WideNames[1008] = "North";

        ElementBuilder.PostProcess(info, state);

        foreach (var element in new[] { drawing, RvtDocument.FromInfo(info).Elements.Single(e => e.Id == 1006) })
        {
            Assert.Equal((expected, "North", "North"), (element.TypeElementId, element.Name, element.StoredViewName));
            Assert.Equal(expected > 0 ? expected : null, element.ParameterById(-1002050)?.Value as int?);
        }
    }

    /// <summary>A view, its viewer and its drawing have one name, in the model and in the JSON: the one the view stores, else a name of the table
    /// that is not blank. A name the table has for the viewer or the drawing itself is not theirs, also where the view has none. An element
    /// outside the element table is built without its class.</summary>
    [Theory]
    [InlineData("North", null, "North", false)]
    [InlineData("North", "Alias", "North", false)]
    [InlineData("North", "Alias", "North", true)]
    [InlineData("North", " ", "North", false)]
    [InlineData(" ", "Alias", "Alias", false)]
    [InlineData(null, "Alias", "Alias", false)]
    [InlineData(null, "Alias", "Alias", true)]
    [InlineData(null, " ", null, false)]
    [InlineData(" ", null, null, false)]
    [InlineData(" ", " ", null, true)]
    public void AViewItsViewerAndItsDrawingHaveOneName(string? stored, string? listed, string? expected, bool discovered)
    {
        var info = new RevitFileInfo();
        var state = StateWithViews();
        info.Elements.AddRange([Of(1006, "DBDrawing"), Of(1007, "Section", "Viewer"), Of(1008, "DBViewSection", "DBView")]);
        Element Of(int id, params string[] chain)
        {
            state.NativeRootClassNames[(uint)id] = chain[0];
            var element = new Element { Id = id, TypeId = -1, ReadByOwnSchema = true, IsDiscovered = discovered };
            if (id != 1008) element.Name = "Sheet";
            if (!discovered) (element.NativeRootClassName, element.NativeRootClassChain, element.NativeIsSymbol) = (chain[0], chain, false);
            return element;
        }
        var (viewport, viewer) = (new TfBlockDeserializer.NativeParams(), new TfBlockDeserializer.NativeParams());
        viewport.Fields["1990:m_dbDrawingId"] = 1006;
        viewport.Fields["1990:m_dbViewId"] = 1008;
        viewer.Fields[WideNativeParams.ViewerViewKey] = 1008;
        (state.NativeParams[1002], state.NativeParams[1007]) = (viewport, viewer);
        if (stored != null) state.WideNames[1008] = stored;
        if (listed != null) state.ElementNameTable[1008] = listed;
        (state.ElementNameTable[1006], state.ElementNameTable[1007]) = ("Sheet 1", "Sheet 2");

        ElementBuilder.PostProcess(info, state);

        var byId = info.Elements.ToDictionary(e => e.Id);
        var counts = byId.Keys.ToDictionary(id => id, _ => 1);
        foreach (var element in info.Elements)
        {
            Assert.Equal(expected, element.StoredViewName);
            Assert.Equal(expected, element.Name);
            var names = RvtIO.Export.ValidatedElementNames.Candidates(element, byId, counts, state).Select(name => name.Name).Distinct();
            Assert.Equal(expected != null ? [expected] : [], names);
        }
    }

    /// <summary>The string found in the block of a view does not replace the name the file stores for the view, neither in the view nor in its
    /// viewer. Where the file stores none, it stays the name. A viewport whose link was not read reports the view it refers to, but is not named
    /// by that guess.</summary>
    [Theory]
    [InlineData("North", "North")]
    [InlineData(null, "Scan Alias")]
    public void AStringOfTheBlockDoesNotReplaceTheStoredNameOfAView(string? stored, string expected)
    {
        static Element Of(int id, int category, string[] chain, params int[] references) => new()
        {
            Id = id, TypeId = -1, CategoryId = category, NativeRootClassName = chain[0], NativeRootClassChain = chain, NativeIsSymbol = false,
            ReadByOwnSchema = true, References = [.. references],
        };
        var info = new RevitFileInfo();
        info.Elements.AddRange([Of(1002, -2000515, ["Viewport"], 1008), Of(1007, -2000278, ["Section", "Viewer"], 1008),
            Of(1008, -2000279, ["DBViewSection", "DBView"])]);
        var state = OwnState();
        var viewer = new TfBlockDeserializer.NativeParams();
        viewer.Fields[WideNativeParams.ViewerViewKey] = 1008;
        state.NativeParams[1007] = viewer;
        if (stored != null) state.WideNames[1008] = stored;
        (state.ViewNames[1007], state.ViewNames[1008]) = ("Scan Alias", "Scan Alias");

        ElementBuilder.PostProcess(info, state);

        Assert.All(info.Elements, element => Assert.Equal((element.IsViewport ? null : expected, expected),
            (element.Name, element.ParameterById(-1005112)?.Value as string)));
    }

    /// <summary>A viewport reports the view it stores, not the first one it refers to, also where no string was found in a block. It takes the
    /// name its type has or the file stores for that view, not a string found in the block of the view.</summary>
    [Theory]
    [InlineData(-2000515, "North", true, false, "North", "North")]
    [InlineData(-2000515, "North", false, false, "North", "North")]
    [InlineData(-2000515, "North", false, true, "North", "Title")]
    [InlineData(-2000515, null, true, false, "North Alias", null)]
    [InlineData(-2000515, null, false, false, null, null)]
    [InlineData(-2000515, "", true, false, null, null)]
    [InlineData(-2000510, "North", true, false, "North", "North")]
    [InlineData(-2000510, "North", true, true, "North", "Title")]
    [InlineData(-2000510, "North", false, true, "North", "Title")]
    [InlineData(-2000510, null, false, true, null, "Title")]
    [InlineData(-2000510, "", true, true, null, "Title")]
    public void AViewportReportsTheViewItStores(int category, string? stored, bool blockNames, bool typed, string? expected, string? expectedName)
    {
        static Element Of(int id, int category, string[] chain, params int[] references) => new()
        {
            Id = id, TypeId = -1, CategoryId = category, NativeRootClassName = chain[0], NativeRootClassChain = chain, NativeIsSymbol = false,
            ReadByOwnSchema = true, References = [.. references],
        };
        var info = new RevitFileInfo();
        var viewport = Of(1002, category, ["Viewport"], 1009, 1008);
        if (typed)
        {
            viewport.TypeId = 1010;
            info.Elements.Add(new Element { Id = 1010, TypeId = -1, CategoryId = category, Name = "Title", NativeRootClassName = "ViewportType", NativeIsSymbol = true, ReadByOwnSchema = true });
        }
        info.Elements.AddRange([viewport, Of(1008, -2000279, ["DBViewSection", "DBView"]), Of(1009, -2000279, ["DBViewSection", "DBView"])]);
        var state = OwnState();
        var record = new TfBlockDeserializer.NativeParams();
        record.Fields["1990:m_dbViewId"] = 1008;
        state.NativeParams[1002] = record;
        if (stored != null)
        {
            state.WideNames[1008] = stored;
            state.NativeParams[1008] = ReadView(stored);
        }
        state.WideNames[1009] = "South";
        if (blockNames) (state.ViewNames[1008], state.ViewNames[1009]) = ("North Alias", "South Alias");

        ElementBuilder.PostProcess(info, state);

        Assert.Equal((expectedName, expected), (viewport.Name, viewport.ParameterById(-1005112)?.Value as string));
    }

    /// <summary>A name another source has for a viewport is not its name: a viewport has that of its type, and without a type that of the view it
    /// shows, in the reader, the document and the JSON.</summary>
    [Theory]
    [InlineData("A101", null, "North", null, "North")]
    [InlineData(null, null, "North", null, "North")]
    [InlineData(null, null, "North", "Scan Alias", "North")]
    [InlineData("A101", null, "", null, null)]
    [InlineData("A101", null, null, null, null)]
    [InlineData(null, null, null, "Scan Alias", null)]
    [InlineData("A101", "Title", "North", null, "Title")]
    [InlineData(null, "Title", "North", null, "Title")]
    [InlineData(null, "Title", null, "Scan Alias", "Title")]
    public void AViewportIsNamedByItsTypeOrByItsView(string? alias, string? typeName, string? viewName, string? blockName, string? expected)
    {
        var viewport = new Element
        {
            Id = 1002, TypeId = -1, CategoryId = -2000510, Name = alias, NativeRootClassName = "Viewport", NativeRootClassChain = ["Viewport"],
            NativeIsSymbol = false, ReadByOwnSchema = true, References = [1008],
        };
        var info = new RevitFileInfo();
        info.Elements.AddRange([viewport, ViewElement(1008, -2000279, "DBViewSection")]);
        var state = OwnState();
        state.NativeParams[1002] = ViewportRecord(1008);
        if (viewName != null) state.NativeParams[1008] = ReadView(viewName);
        if (alias != null) state.ElementNameTable[1002] = alias;
        if (blockName != null) state.ViewNames[1008] = blockName;
        if (typeName != null)
        {
            viewport.TypeId = 1010;
            viewport.Parameters.Add(BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, 1010));
            info.Elements.Add(new Element
            {
                Id = 1010, TypeId = -1, CategoryId = -2000510, Name = typeName, NativeRootClassName = "ViewportType",
                NativeIsSymbol = true, ReadByOwnSchema = true,
            });
        }

        ElementBuilder.PostProcess(info, state);

        var byId = info.Elements.ToDictionary(e => e.Id);
        var counts = byId.Keys.ToDictionary(id => id, _ => 1);
        // The name of a type is validated through the name of its family, which has no part here.
        if (typeName != null) byId[1010].ValidatedIfcTypeOwnName = typeName;
        Assert.Equal(expected, viewport.Name);
        Assert.Equal(string.IsNullOrEmpty(viewName) ? blockName : viewName, viewport.ParameterById(-1005112)?.Value as string);
        Assert.Equal(expected, RvtIO.Export.ValidatedElementNames.Resolve(viewport, byId, counts, state)?.Name);
        Assert.Equal(expected, RvtDocument.FromInfo(info).Elements.Single(e => e.Id == 1002).Name);
    }

    /// <summary>A viewport stores its sheet and its view. The view it shows and the viewer of that view stand on the sheet with it, not another
    /// view it refers to.</summary>
    [Theory]
    [InlineData(-2000510, false)]
    [InlineData(-2000510, true)]
    [InlineData(-2000515, false)]
    public void AViewIsPlacedOnTheSheetOfItsViewport(int category, bool owned)
    {
        var (info, state) = Sheets(("A101", 1006));
        var viewport = Viewport(1002, category, view: 1008, state, 1009, 1008, 1006);
        if (owned) (viewport.SerializedOwnerDbViewId, viewport.References) = (1006, [1009, 1008]);
        var viewer = ViewElement(1007, -2000278, "Section", "Viewer");
        var record = new TfBlockDeserializer.NativeParams();
        record.Fields[WideNativeParams.ViewerViewKey] = 1008;
        state.NativeParams[1007] = record;
        info.Elements.AddRange([viewport, viewer, ViewElement(1008, -2000279, "DBViewSection"), ViewElement(1009, -2000279, "DBViewSection")]);

        ElementBuilder.PostProcess(info, state);

        Assert.Equal(["A101", "A101", "A101", "A101", "---"], new[] { 1006, 1002, 1007, 1008, 1009 }.Select(id => SheetNumberOf(info, id)));
        Assert.Equal([null, "-"], new[] { 1008, 1009 }.Select(id => info.Elements.Single(e => e.Id == id).ParameterById(-1006602)?.Value as string));
    }

    /// <summary>A viewport that stands on no sheet places nothing: every view has one, also a sheet, whose own viewport refers to it, and a stored
    /// owner that is no sheet comes before a sheet the viewport only refers to.</summary>
    [Fact]
    public void AViewportOnNoSheetPlacesNothing()
    {
        var (info, state) = Sheets(("A101", 1006));
        var unplaced = Viewport(1003, -2000510, view: 1009, state, 1006, 1009);
        unplaced.SerializedOwnerDbViewId = -1;
        info.Elements.AddRange([Viewport(1002, -2000510, view: 1006, state, 1006), unplaced, Viewport(1004, -2000510, view: 1008, state, 1008),
            ViewElement(1008, -2000279, "DBViewSection"), ViewElement(1009, -2000279, "DBViewSection")]);

        ElementBuilder.PostProcess(info, state);

        Assert.Equal(["A101", null, null, null, "---", "---"], new[] { 1006, 1002, 1003, 1004, 1008, 1009 }.Select(id => SheetNumberOf(info, id)));
    }

    /// <summary>A viewport can store that it shows no view: it reports the sheet that owns it, and the views it refers to neither stand on
    /// that sheet nor name it. A link that was not read says nothing, and an owner stored as none places nothing.</summary>
    [Theory]
    [InlineData(-2000510, -1, 1006, "A101", "---", null)]
    [InlineData(-2000510, -1, -1, null, "---", null)]
    [InlineData(-2000515, -1, 1006, "A101", "---", null)]
    [InlineData(-2000515, -1, -1, null, "---", null)]
    [InlineData(-2000515, null, null, "A101", "A101", "North")]
    [InlineData(-2000515, null, -1, null, "---", "North")]
    public void AnEmptyLinkOfAViewportIsNotReplacedByItsReferences(int category, int? view, int? owner, string? sheet, string viewSheet, string? viewName)
    {
        var (info, state) = Sheets(("A101", 1006));
        var viewport = Viewport(1002, category, view ?? 0, state, 1006, 1008, 1009);
        if (view == null) state.NativeParams[1002] = new TfBlockDeserializer.NativeParams();
        viewport.SerializedOwnerDbViewId = owner;
        viewport.Name = "Scan Alias";
        info.Elements.AddRange([viewport, ViewElement(1008, -2000279, "DBViewSection"), ViewElement(1009, -2000279, "DBViewSection")]);
        (state.ViewNames[1008], state.ViewNames[1009]) = ("North", "South");

        ElementBuilder.PostProcess(info, state);

        Assert.Equal([sheet, viewSheet, viewSheet], new[] { 1002, 1008, 1009 }.Select(id => SheetNumberOf(info, id)));
        var read = RvtDocument.FromInfo(info).Elements.Single(e => e.Id == 1002);
        Assert.Equal((null, viewName), (read.Name, read.ParameterById(-1005112)?.Value as string));
    }

    /// <summary>The owner a viewport stores is its sheet: neither a reference of another sheet to the viewport nor a reference of the viewport to
    /// another sheet replaces it, in the model and in the sheet catalog. Only an owner that was not read leaves the references.</summary>
    [Theory]
    [InlineData(-1, -1, true, null, "---")]
    [InlineData(1005, -1, true, "A101", "---")]
    [InlineData(1005, null, false, "A101", "A101")]
    [InlineData(1007, null, false, null, "---")]
    [InlineData(null, null, false, "A102", "A102")]
    [InlineData(null, -1, true, "A102", "---")]
    public void AStoredOwnerOfAViewportIsNotReplacedByReferences(int? owner, int? view, bool sheetRefers, string? sheet, string viewSheet)
    {
        var (info, state) = Sheets(("A101", 1005), ("A102", 1006));
        foreach (var e in info.Elements)
            e.Parameters.Add(BipHelpers.MakeBipParam(-1007401, "SHEET_NUMBER", StorageType.String, state.SheetInfo[(uint)e.Id].Number));
        var viewport = Viewport(1002, -2000515, view ?? 0, state, sheetRefers ? [1008] : [1006, 1008]);
        if (view == null) state.NativeParams[1002] = new TfBlockDeserializer.NativeParams();
        if (sheetRefers) info.Elements.Single(e => e.Id == 1006).References = [1002];
        viewport.SerializedOwnerDbViewId = owner;
        viewport.Parameters.Add(BipHelpers.MakeBipParam(-1005201, "VIEWPORT_DETAIL_NUMBER", StorageType.String, "1"));
        info.Elements.AddRange([viewport, ViewElement(1007, -2000279, "DBViewSection"), ViewElement(1008, -2000279, "DBViewSection")]);

        ElementBuilder.PostProcess(info, state);

        Assert.Equal([sheet, viewSheet], new[] { 1002, 1008 }.Select(id => SheetNumberOf(info, id)));
        if (sheetRefers && owner == null) return; // the catalog reads the references of the viewport alone
        var catalog = RvtIO.Sheets.SheetCatalog.Extract(info);
        Assert.Equal(sheet, catalog.Sheets.SingleOrDefault(s => s.ViewportIds.Contains(1002))?.Number);
    }

    /// <summary>The viewport of a sheet itself does not stand on it. The catalog knows it by the link to the view, whether or not the placement
    /// of the view is valid, and leaves that sheet out of the references as well.</summary>
    [Theory]
    [InlineData(1005, null)]
    [InlineData(null, "A102")]
    public void TheCatalogDoesNotPlaceTheViewportOfASheetOnThatSheet(int? owner, string? sheet)
    {
        var (info, state) = Sheets(("A101", 1005), ("A102", 1006));
        foreach (var e in info.Elements)
            e.Parameters.Add(BipHelpers.MakeBipParam(-1007401, "SHEET_NUMBER", StorageType.String, state.SheetInfo[(uint)e.Id].Number));
        var viewport = Viewport(1002, -2000510, view: 1005, state, 1005, 1006);
        viewport.SerializedOwnerDbViewId = owner;
        viewport.Parameters.Add(BipHelpers.MakeBipParam(-1005201, "VIEWPORT_DETAIL_NUMBER", StorageType.String, "1"));
        info.Elements.Add(viewport);

        ElementBuilder.PostProcess(info, state);

        Assert.Null(viewport.ViewportViewId);
        Assert.Equal(sheet, SheetNumberOf(info, 1002));
        Assert.Equal(sheet, RvtIO.Sheets.SheetCatalog.Extract(info).Sheets.SingleOrDefault(s => s.ViewportIds.Contains(1002))?.Number);
    }

    /// <summary>A viewport whose view was not read gives its sheet to the views it refers to, but not to another viewport that stores its own
    /// owner.</summary>
    [Theory]
    [InlineData(-1, null)]
    [InlineData(1005, "A101")]
    [InlineData(null, "A102")]
    public void AViewportDoesNotPlaceAnotherOneThatStoresItsOwner(int? owner, string? sheet)
    {
        var (info, state) = Sheets(("A101", 1005), ("A102", 1006));
        var other = Viewport(1003, -2000515, view: -1, state);
        other.SerializedOwnerDbViewId = owner;
        info.Elements.AddRange([Viewport(1002, -2000515, view: 0, state, 1006, 1003), other]);
        state.NativeParams[1002] = new TfBlockDeserializer.NativeParams();

        ElementBuilder.PostProcess(info, state);

        Assert.Equal(["A102", sheet], new[] { 1002, 1003 }.Select(id => SheetNumberOf(info, id)));
    }

    /// <summary>A view on two sheets has two viewports. Each reports its own sheet, and the view the first of them.</summary>
    [Fact]
    public void AViewOnTwoSheetsReportsTheFirst()
    {
        var (info, state) = Sheets(("A101", 1005), ("A102", 1006));
        info.Elements.AddRange([Viewport(1002, -2000510, view: 1008, state, 1008, 1005), Viewport(1003, -2000510, view: 1008, state, 1008, 1006),
            ViewElement(1008, -2000279, "DBViewSection")]);

        ElementBuilder.PostProcess(info, state);

        Assert.Equal(["A101", "A102", "A101"], new[] { 1002, 1003, 1008 }.Select(id => SheetNumberOf(info, id)));
    }

    /// <summary>The number a sheet stores counts, not the string found in its block, which misses a number that is not ASCII.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("12")]
    public void ThePlacementTakesTheStoredNumberOfTheSheet(string? found)
    {
        var (info, state) = Sheets(("АР-1", 1006));
        state.SheetInfo.Clear();
        if (found != null) state.SheetInfo[1006] = (found, null);
        info.Elements[0].Parameters.Add(BipHelpers.MakeBipParam(-1007401, "SHEET_NUMBER", StorageType.String, "АР-1"));
        info.Elements.AddRange([Viewport(1002, -2000510, view: 1008, state, 1008, 1006), ViewElement(1008, -2000279, "DBViewSection")]);

        ElementBuilder.PostProcess(info, state);

        Assert.Equal(["АР-1", "АР-1", "АР-1"], new[] { 1006, 1002, 1008 }.Select(id => SheetNumberOf(info, id)));
    }

    private static string? SheetNumberOf(RevitFileInfo info, int id) => info.Elements.Single(e => e.Id == id).ParameterById(-1006601)?.Value as string;

    private static Element ViewElement(int id, int category, string className, string parent = "DBView") => new()
    {
        Id = id, TypeId = -1, CategoryId = category, NativeRootClassName = className, NativeRootClassChain = [className, parent], NativeIsSymbol = false,
        ReadByOwnSchema = true,
    };

    private static (RevitFileInfo Info, ParsingState State) Sheets(params (string Number, int Id)[] sheets)
    {
        var (info, state) = (new RevitFileInfo(), OwnState());
        foreach (var (number, id) in sheets)
        {
            info.Elements.Add(ViewElement(id, -2003100, "DBViewDrafting"));
            state.SheetInfo[(uint)id] = (number, null);
        }
        return (info, state);
    }

    private static TfBlockDeserializer.NativeParams ViewportRecord(int view)
    {
        var record = new TfBlockDeserializer.NativeParams();
        record.Fields["1990:m_dbViewId"] = view;
        return record;
    }

    private static Element Viewport(int id, int category, int view, ParsingState state, params int[] references)
    {
        state.NativeParams[(uint)id] = ViewportRecord(view);
        return new Element
        {
            Id = id, TypeId = -1, CategoryId = category, NativeRootClassName = "Viewport", NativeRootClassChain = ["Viewport"], NativeIsSymbol = false,
            ReadByOwnSchema = true, References = [.. references],
        };
    }

    /// <summary>The record of a view with this name, as the reader of a file with its own schema builds it from the block.</summary>
    private static TfBlockDeserializer.NativeParams ReadView(string name)
    {
        var schema = new SchemaDocument
        {
            Classes = [new SchemaClass(1, "DBView", 0, 1, [new("m_viewName", 8, 0, 0, null, null, null, null)], []), new SchemaClass(2, "DBViewDrafting", 1, 1, [], [])],
        };
        byte[] block = [2, 0, .. BitConverter.GetBytes(name.Length), .. System.Text.Encoding.Unicode.GetBytes(name)];
        var reader = new WideNativeParams(schema);
        var walk = reader.Walker.Run(block, 0, block.Length, 2);
        Assert.True(walk.Exact, walk.Error);
        return reader.Build(walk, 2)!;
    }

    /// <summary>A view whose record stores a blank name has none: neither a string found in its block nor the name of its type is one.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AViewThatStoresABlankNameHasNone(bool blockName)
    {
        var type = new Element { Id = 1005, TypeId = -1, CategoryId = -2003100, Name = "Sheet", NativeRootClassName = "DBViewType", NativeIsSymbol = true, ReadByOwnSchema = true };
        var sheet = new Element
        {
            Id = 1006, TypeId = 1005, CategoryId = -2003100, Name = "Drawn by", NativeRootClassName = "DBViewDrafting",
            NativeRootClassChain = ["DBViewDrafting", "DBView"], NativeIsSymbol = false, ReadByOwnSchema = true, References = [1005],
        };
        var info = new RevitFileInfo();
        info.Elements.AddRange([type, sheet]);
        var state = OwnState();
        state.WideNames[1006] = "";
        var record = ReadView("");
        record.Fields["m_dbViewTypeId"] = 1005;
        state.NativeParams[1006] = record;
        if (blockName) state.ViewNames[1006] = "Scan Alias";

        ElementBuilder.PostProcess(info, state);

        foreach (var element in new[] { sheet, RvtDocument.FromInfo(info).Elements.Single(e => e.Id == 1006) })
            Assert.Equal((1005, null), (element.TypeElementId, element.Name));
    }

    /// <summary>A drawing whose view has no name keeps its type, and the JSON does not give it the name of the type.</summary>
    [Fact]
    public void ADrawingOfAViewWithoutANameIsNotNamedByItsType()
    {
        var type = new Element { Id = 1005, Name = "Detail Group", ValidatedIfcTypeOwnName = "Detail Group", NativeRootClassName = "GroupType", ReadByOwnSchema = true };
        var drawing = new Element
        {
            Id = 1006, TypeId = 1005, NativeRootClassName = "DBDrawing", ReadByOwnSchema = true, StandsForAView = true,
            Parameters = [new() { Id = -1002050, Definition = new Definition { Id = -1002050, Name = "ELEM_TYPE_PARAM" }, StorageType = StorageType.ElementId, Value = 1005 }],
        };
        Assert.Equal(1005, drawing.FamilyTypeId);
        var byId = new Dictionary<int, Element> { [1005] = type, [1006] = drawing };
        var counts = byId.Keys.ToDictionary(id => id, _ => 1);
        Assert.Empty(RvtIO.Export.ValidatedElementNames.Candidates(drawing, byId, counts, OwnState()));

        drawing.StandsForAView = false;
        Assert.Contains(RvtIO.Export.ValidatedElementNames.Candidates(drawing, byId, counts, OwnState()), name => name.Name == "Detail Group");
    }

    /// <summary>The viewport of a drawing is found without reading the records of other elements from scratch storage.</summary>
    [Fact]
    public void TheViewportOfADrawingIsFoundWithoutReadingOtherRecords()
    {
        using var scratch = new MemoryStream();
        var state = new ParsingState
        {
            WideSchema = new FileSchema(new SchemaDocument()), R22View = true,
            NativeParams = new RvtIO.Internal.NativeParameterStore(new PartitionChunks.Backing(scratch)),
        };
        for (uint id = 1; id <= 1200; id++)
        {
            var record = new TfBlockDeserializer.NativeParams();
            for (int field = 0; field < 20; field++) record.Fields[$"field{field}"] = field;
            state.NativeParams[id] = record;
        }
        var viewport = new TfBlockDeserializer.NativeParams();
        (viewport.Fields["1990:m_dbDrawingId"], viewport.Fields["1990:m_dbViewId"]) = (2006, 2008);
        state.NativeParams[2002] = viewport;
        var drawing = new Element { Id = 2006, NativeRootClassName = "DBDrawing" };
        // the first record read takes the buffer all others use
        Assert.Equal(20, state.NativeParams[1].Fields.Count);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(2008u, ElementBuilder.ViewOf(drawing, state));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1200 * 40);
    }

    /// <summary>A state whose schema has the classes of a view and of its viewer.</summary>
    private static ParsingState StateWithViews() => new()
    {
        WideSchema = new FileSchema(new SchemaDocument
        {
            Classes = [new SchemaClass(20, "Viewer", 0, 1, [], []), new SchemaClass(21, "Section", 20, 1, [], []),
                new SchemaClass(22, "DBView", 0, 1, [], []), new SchemaClass(23, "DBViewSection", 22, 1, [], []),
                new SchemaClass(24, "DBDrawing", 0, 1, [], [])],
        }),
        R22View = true,
    };

    /// <summary>The records of elements that are no viewer, view or drawing are not read again for a view: in scratch storage each read decodes the
    /// whole record.</summary>
    [Fact]
    public void AnElementWithoutAViewIsNotReadForOne()
    {
        using var scratch = new MemoryStream();
        var state = new ParsingState
        {
            WideSchema = new FileSchema(new SchemaDocument()), R22View = true,
            NativeParams = new RvtIO.Internal.NativeParameterStore(new PartitionChunks.Backing(scratch)),
        };
        var byId = new Dictionary<int, Element>();
        for (int id = 1; id <= 200; id++)
        {
            var record = new TfBlockDeserializer.NativeParams();
            for (int field = 0; field < 20; field++) record.Fields[$"field{field}"] = field;
            state.NativeParams[(uint)id] = record;
            byId[id] = new Element { Id = id, NativeRootClassName = "FamilyInstance", NativeRootClassChain = ["FamilyInstance", "Element"] };
        }
        Ask();
        long before = GC.GetAllocatedBytesForCurrentThread();
        Ask();
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 200 * 40);

        void Ask()
        {
            foreach (var element in byId.Values)
            {
                Assert.Null(ElementBuilder.ViewOf(element, state));
                Assert.Null(ElementBuilder.StoredType(element, byId, state));
            }
        }
    }

    /// <summary>A view keeps the name it has when it takes the view type it stores, whether it refers to nothing of its category or to a graphic
    /// style, which is no type.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AViewWithItsStoredTypeIsNotNamedByTheType(bool refersToStyle)
    {
        static Element Of(int id, string name, int category, bool symbol, params int[] references) => new()
        {
            Id = id, TypeId = -1, CategoryId = category, NativeRootClassName = name, NativeIsSymbol = symbol, References = [.. references],
            NativeHeaderCategoryId = category, ReadByOwnSchema = true,
        };
        var type = Of(1005, "DBViewType", -2000279, true);
        var (style, drafting) = (Of(1002, "GStyleElem", -2003100, false), Of(1006, "DBViewDrafting", -2003100, false, refersToStyle ? [1002, 1005] : [1005]));
        style.NativeIsSymbol = null;
        drafting.NativeRootClassChain = ["DBViewDrafting", "DBView"];
        (type.Name, drafting.Name) = ("Drafting View", "Roof Details");
        var info = new RevitFileInfo();
        info.Elements.AddRange([style, type, drafting]);
        var state = OwnState();
        state.ElemClassIdx[1002] = 2050;
        var own = new TfBlockDeserializer.NativeParams();
        own.Fields["m_dbViewTypeId"] = 1005;
        state.NativeParams[1006] = own;

        ElementBuilder.PostProcess(info, state);

        foreach (var element in new[] { drafting, RvtDocument.FromInfo(info).Elements.Single(e => e.Id == 1006) })
        {
            Assert.Equal((1005, "Roof Details"), (element.TypeElementId, element.Name));
            Assert.Equal(1005, element.ParameterById(-1002050)?.Value);
        }
    }

    /// <summary>A picked type the vote does not confirm gives an element without a header category no parameters in the reader. The document
    /// adds the parameter, and names the type the element is known by there, not another symbol it refers to first.</summary>
    [Fact]
    public void TheDocumentTakesTheTypeTheReaderKnowsNotASecondGuess()
    {
        static Element Of(int id, string name, bool symbol, params int[] references) => new()
        {
            Id = id, TypeId = -1, CategoryId = -2000920, NativeRootClassName = name, NativeIsSymbol = symbol, References = [.. references],
            ReadByOwnSchema = true, Name = symbol ? $"Type {id}" : null,
        };
        var run = Of(1006, "StairsRun", false, 1005, 1004);
        var info = new RevitFileInfo();
        info.Elements.AddRange([Of(1004, "StairsRunType", true), Of(1005, "StairsRunType", true), run]);

        ElementBuilder.PostProcess(info, OwnState());
        var copy = RvtDocument.FromInfo(info).Elements.Single(e => e.Id == 1006);

        Assert.Equal(1004, run.TypeElementId);
        Assert.Null(run.ParameterById(-1002050));
        Assert.Equal((1004, 1004, "Type 1004"), (copy.TypeElementId, copy.ParameterById(-1002050)?.Value as int?, copy.Name));
    }

    /// <summary>The type of a bar is a bar type, also where its type was picked among its references and several bars refer to the hook, one of
    /// which has it as its type parameter: the vote finds the bar type, and the hook has no part in it.</summary>
    [Theory]
    [InlineData("Rebar", 1004)]
    [InlineData("RebarInSystem", 1004)]
    [InlineData("Wall", 1005)]
    public void TheHookOfABarIsNotItsType(string rootClass, int expected)
    {
        static Element Of(int id, string name, bool symbol, params int[] references) => new()
        {
            Id = id, TypeId = -1, CategoryId = -2009000, NativeRootClassName = name, NativeIsSymbol = symbol, References = [.. references],
        };
        var bar = Of(1006, rootClass, false, 1005, 1004);
        bar.NativeHeaderCategoryId = -2009000;
        var hooked = Of(1007, rootClass, false, 1005);
        hooked.Parameters.Add(BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, 1005));
        var info = new RevitFileInfo();
        info.Elements.AddRange([Of(1004, "RebarBarType", true), Of(1005, "RebarHookType", true), bar, hooked, Of(1008, rootClass, false, 1005)]);

        ElementBuilder.PostProcess(info, OwnState());

        Assert.Equal(expected, bar.TypeElementId);
        foreach (int id in new[] { -1002050, -1002052, -1002000 }) Assert.Equal(expected, bar.ParameterById(id)?.Value);
    }

    /// <summary>A division refers to its sketch and to the division next to it, both of its category: in a file read by its own schema
    /// neither becomes its type, in the parameters and in the document, and a symbol it refers to as well does.</summary>
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, 1002)]
    public void ASketchIsNoTypeOfTheElementItOutlines(bool own, int? withoutSymbol)
    {
        Assert.Equal(withoutSymbol, Resolve(false));
        if (own) Assert.Equal(1004, Resolve(true));

        int? Resolve(bool withSymbol)
        {
            Element Of(int id, string name, bool symbol, params int[] references) => new()
            {
                Id = id, TypeId = -1, CategoryId = -2000126, NativeRootClassName = name, NativeIsSymbol = own ? symbol : null,
                ReadByOwnSchema = own, References = [.. references],
            };
            var sketch = Of(1002, "VarSketch", false);
            var symbol = Of(1004, "DivisionRule", true);
            int[] references = withSymbol ? [1002, 1005, 1004] : [1002, 1005];
            var next = Of(1005, "Division", false, 1002);
            var division = Of(1006, "Division", false, references);
            var info = new RevitFileInfo();
            info.Elements.AddRange([sketch, symbol, next, division, Of(1007, "Division", false, references)]);
            ElementBuilder.ResolveTypeParams(info, info.Elements.ToDictionary(e => e.Id),
                new ParsingState { WideSchema = own ? new FileSchema(new SchemaDocument()) : null, R22View = true });
            int? stored = division.ParameterById(-1002050)?.Value as int?;
            Assert.Equal(stored, RvtDocument.FromInfo(info).Elements.Single(e => e.Id == 1006).ParameterById(-1002050)?.Value as int?);
            return stored;
        }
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
    [InlineData("Viewport", true, false, null)]
    [InlineData("Viewport", false, true, 1002)]
    [InlineData("FamilySurrogate", true, true, 1003)]
    public void Vote_TakesASymbolBeforeAViewport(string rootClass, bool own, bool symbol, int? expected)
    {
        static Element Typed(int id, int type)
        {
            var element = new Element { Id = id };
            element.Parameters.Add(BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, type));
            return element;
        }
        var viewport = Typed(1002, 1003);
        viewport.NativeRootClassName = rootClass;
        viewport.NativeIsSymbol = own ? false : null;
        var viewType = new Element { Id = 1003, NativeRootClassName = "DBViewType", NativeIsSymbol = own ? symbol : null };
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
    [InlineData("SketchPlane", true, false, null)]
    [InlineData("Viewport", false, false, 1004)]
    public void AViewportAndItsDrawingAreNoTypesOfEachOther(string rootClass, bool own, bool symbol, int? expected)
    {
        static Element Of(int id, bool own, params int[] references) =>
            new() { Id = id, TypeId = -1, CategoryId = -2000510, References = [.. references], ReadByOwnSchema = own };
        var other = Of(1004, own);
        other.NativeIsSymbol = own ? symbol : null;
        var user = Of(1005, own);
        user.Parameters.Add(BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, 1004));
        var element = Of(1006, own, 1004);
        element.NativeRootClassName = rootClass;
        element.NativeIsSymbol = own ? false : null;
        var info = new RevitFileInfo();
        info.Elements.AddRange([other, user, element]);

        ElementBuilder.ResolveTypeParams(info, info.Elements.ToDictionary(e => e.Id),
            new ParsingState { WideSchema = own ? new FileSchema(new SchemaDocument()) : null, R22View = true });

        Assert.Equal(expected, element.ParameterById(-1002050)?.Value as int?);
        Assert.Equal(expected, RvtDocument.FromInfo(info).Elements.Single(e => e.Id == 1006).ParameterById(-1002050)?.Value as int?);
    }

    /// <summary>A drawing refers to the types of its texts too. Neither one of another category nor one that is no view type stands before
    /// the view type, wherever the references put it; a view type without a category still counts, and another symbol does where the drawing
    /// refers to no view type.</summary>
    [Theory]
    [InlineData("DBViewType", -2000279, -2000300, true, 1005)]
    [InlineData("DBViewType", -2000279, -2000300, false, 1005)]
    [InlineData("DBViewType", -2000279, -2000279, true, 1005)]
    [InlineData("DBViewType", null, -2000300, true, 1005)]
    [InlineData("ViewportType", -2000279, -2000300, true, 1005)]
    [InlineData("DBViewType", -2000300, -2000300, true, 1002)]
    public void ADrawingTakesNoTypeOfAnotherCategoryForItsViewport(string typeClass, int? typeCategory, int textCategory, bool textFirst, int expected)
    {
        const int category = -2000279;
        var viewport = new Element { Id = 1002, CategoryId = category, NativeRootClassName = "Viewport", NativeIsSymbol = false };
        var text = new Element { Id = 1004, CategoryId = textCategory, NativeRootClassName = "TextNoteType", NativeIsSymbol = true };
        var type = new Element { Id = 1005, CategoryId = typeCategory, NativeRootClassName = typeClass, NativeIsSymbol = true };
        var drawing = new Element { Id = 1006, CategoryId = category, NativeRootClassName = "DBDrawing", NativeIsSymbol = false,
            References = textFirst ? [1002, 1004, 1005] : [1002, 1005, 1004] };

        Assert.Equal(expected, ElementBuilder.SymbolBeforeViewport(drawing, viewport.Id,
            new[] { viewport, text, type, drawing }.ToDictionary(e => e.Id), OwnState()));
    }

    /// <summary>The view type the file stores for a view, or for the view of a viewer, stands before the first one among the references.</summary>
    [Theory]
    [InlineData(true, 1005, 1005)]
    [InlineData(false, 1005, 1005)]
    [InlineData(true, -1, 1004)]
    [InlineData(false, 1003, 1004)]
    public void TheStoredViewTypeStandsBeforeAReferencedOne(bool ofViewer, int stored, int expected)
    {
        static Element Of(int id, string rootClass, bool symbol) =>
            new() { Id = id, CategoryId = -2000279, NativeRootClassName = rootClass, NativeIsSymbol = symbol };
        var element = Of(1006, ofViewer ? "Viewer" : "DBView", false);
        element.References = [1002, 1004, 1003, 1005];
        var state = OwnState();
        var native = new TfBlockDeserializer.NativeParams();
        state.NativeParams[1006] = native;
        if (ofViewer)
        {
            native.Fields[WideNativeParams.ViewerViewKey] = 1007;
            state.NativeParams[1007] = native = new TfBlockDeserializer.NativeParams();
        }
        native.Fields["m_dbViewTypeId"] = stored;
        Element[] elements = [Of(1002, "Viewport", false), Of(1003, "TextNoteType", true), Of(1004, "DBViewType", true),
            Of(1005, "DBViewType", true), element];

        Assert.Equal(expected, ElementBuilder.SymbolBeforeViewport(element, 1002, elements.ToDictionary(e => e.Id), state));
    }

    private static ParsingState OwnState() => new() { WideSchema = new FileSchema(new SchemaDocument()), R22View = true };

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
