using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Families;

/// <summary>What the file of a family records about what is visible, as checked against Revit 2022.</summary>
internal static class FamilyRules
{
    /// <summary>The bit of FamElemVisibility.m_flags of the Fine detail level. The bits of the view directions do not affect a
    /// 3D view.</summary>
    internal const long ShownInFineFlag = 0x8000;

    /// <summary>The classes whose geometry is never part of the shape of a family: the hosts of a family template, lines and
    /// sketches, reference and work planes, openings (they cut a host), dimensions and constraints, parameters, styles and
    /// type definitions.</summary>
    internal static bool IsNeverShown(string className) =>
        className is "CurveElem" or "NonPlanarSketch" or "RefPlane" or "Opening" or "FamilySymbol" or ImportSymbolClass
            or "SketchPlane" or "SketchGrid" or "GStyleElem" or "DimensionStyle" or "ParamElemFamily"
        || TfClassNames.IsSubclassOf(className, "HostObj") || TfClassNames.IsSubclassOf(className, "Dimension");

    /// <summary>The class of a drawing imported into a family: geometry of its own that places its drawing, an element of
    /// <see cref="ImportSymbolClass"/>.</summary>
    internal const string ImportClass = "ImportInstance";

    /// <summary>The class of the element that holds an imported drawing.</summary>
    internal const string ImportSymbolClass = "MasterImportSymbol";

    /// <summary>A form imported or converted to a solid: it has no sketch and no parameter of its own shape.</summary>
    internal const string FreeFormClass = "FreeFormElement";

    /// <summary>The fields of the record of an imported drawing that tie it to no place: its own id, its family, the level it
    /// is listed at, its subcategory, the drawing it places and the parameter that drives it.</summary>
    internal static bool TiesNoImport(string field) => field is "Element.m_id" or "Element.m_famId" or "Element.m_assocLevelId"
        or "ImportInstance.m_subcategoryId" or "InstanceInfo.InstInfoBase.m_symbolId" or "FamilyParametrizedElemParamsCell.ParamIdPair.m_famParamId";

    /// <summary>Whether an imported drawing draws curves only: its own stored geometry places one symbol and does nothing else,
    /// and every node of the symbol's geometry is a group or a curve.</summary>
    internal static bool IsLineDrawing(IReadOnlyList<string> placement, IReadOnlyList<string> symbol) =>
        placement is ["GInstance", "InstanceInfo"]
        && symbol.All(node => node is "GGroup" or "GFilter" or "GArc" or "GLine" or "GEllipse" or "GNurbSpline" or "GPolyLine");

    /// <summary>Whether an imported drawing draws curves and filled faces only: as <see cref="IsLineDrawing"/>, with the nodes
    /// of the faces and of their fill.</summary>
    internal static bool IsFilledDrawing(IReadOnlyList<string> placement, IReadOnlyList<string> symbol) =>
        IsLineDrawing(placement, [.. symbol.Where(node => node is not ("Geometry" or "Face" or "Edge" or "EdgeLoop" or "GFilling"
            or "Plane"))]);

    /// <summary>A nested instance of a category that is not a physical object (annotations, detail items), or a drawing
    /// imported into one view: a 3D view does not draw it.</summary>
    internal static bool IsDrawnInViewsOnly(string className, string? category, int? ownerViewId = null) =>
        className == ImportClass && ownerViewId > 0
        || TfClassNames.IsSubclassOf(className, "FamilyInstance") && ProductRules.IsNonPhysicalCategory(category);

    /// <summary>All the geometry of the element places other elements that are forms, as a model group places its members. A
    /// placed type does not count: nothing else draws it.</summary>
    internal static bool PlacesOnlyForms(int elementId, GeometryData? body, Func<int, bool> isForm) =>
        body?.ExactMappedInstances is { Count: > 0 } mapped
        && mapped.All(instance => instance.SymbolId != elementId && isForm(instance.SymbolId));

    /// <summary>The classes that make the shape of a family. Sweeps of every kind derive from GenSweep.</summary>
    internal static readonly string[] FormClasses = ["GenSweep", "GeomCombination", "FamilyInstance"];

    /// <summary>The other classes whose elements have a shape of their own: imported drawings, model text, free forms and
    /// direct shapes. A record of one that no element is listed for keeps its document from being taken to draw nothing.</summary>
    internal static readonly string[] OtherShapeClasses = [ImportClass, TextClass, FreeFormClass, "DirectShape"];

    /// <summary>The class of model text: letters cut from a solid, standing on a work plane.</summary>
    internal const string TextClass = "Text3dElem";

    /// <summary>The values of Dimension.m_flags, of a linear dimension or of an alignment, that occur in families whose
    /// relations were checked against Revit 2022; any other value is not recognised.</summary>
    internal static bool IsKnownDimensionFlags(bool isAlignment, long flags) =>
        isAlignment ? flags is 10 or 14 or 26 or 30 : flags is 0 or 8 or 12 or 24 or 28 or 136 or 140;

    /// <summary>The flags of an angle between two lines that agrees with the shape of the others in files, the dimension flags of
    /// an angle less the one bit that Revit 2022 shows no difference for: it only checks a shape, it places nothing.</summary>
    internal static bool IsCheckedAngleFlags(long flags) => flags == 13;

    /// <summary>How many radii the number of a radial dimension measures, by the kind of its dimension style
    /// (DimensionStyle.m_dimensionStyleType): 1 for a radius (kinds 0 and 2), 2 for a diameter (kind 9), null for another
    /// kind. The kinds were read from the files, and the stored state of each family confirms the choice.</summary>
    internal static int? RadialStyleFactor(long styleType) => styleType switch { 0 or 2 => 1, 9 => 2, _ => null };

    /// <summary>The bit of Dimension.m_flags of an equality dimension, whose segments keep equal lengths.</summary>
    internal const long EqualityDimensionFlag = 0x80;

    /// <summary>Dimension.m_flags of the dimensions that keep the members of an array equally spaced (Pattern.m_dimIds): those of
    /// a length (12) with the bit 0x40. A dimension no array lists may have the bit too: it is not read as such.</summary>
    internal const long ArraySpacingFlags = 76;

    /// <summary>The flags of the length of a beam or of a line-based family, labelled with the built-in length of the instance:
    /// those of a length (8 or 12) with the bit 0x20. Only these were found in files.</summary>
    internal static bool IsInstanceLengthFlags(long flags) => flags is 40 or 44;

    /// <summary>Whether a parameter is the built-in length of an instance (INSTANCE_LENGTH_PARAM, FAMILY_LINE_LENGTH_PARAM).</summary>
    internal static bool IsInstanceLength(long parameter) => parameter is -1001375 or -1001306;

    /// <summary>The field of the record of a shared part of an instance that names the instance it is part of.</summary>
    internal const string SuperInstanceField = "FamilyInstance.m_superInstanceId";

    /// <summary>The values of DimSegInfo.m_flags. A segment holds when it is locked, an equality or labelled with a family
    /// parameter. An unlocked one holds only what those leave free, unless the family's dimension manager lists it as driven
    /// (FamDimConstrMgrImpl.m_drivenDimSegs): then its value follows from others and it holds nothing. It never moves an end
    /// of an extrusion. 3 is both bits: read only on an equality whose every segment has it (<see cref="FamilyDimensionRecord.IsLockedEquality"/>).</summary>
    internal const long UnlockedSegmentFlag = 0, LockedSegmentFlag = 1, EqualSegmentFlag = 2, EqualLockedSegmentFlag = 3;

    /// <summary>RefPlaneBase.m_refName of Center (Left/Right), Center (Front/Back) and Center (Elevation), the numbers of the
    /// "Is Reference" setting. A level or a pinned reference plane (Element.m_locked) stays where it is. This setting, or
    /// "Defines Origin", does not hold a plane against an older element, so such a plane holds its group only when nothing in
    /// the group is older.</summary>
    internal static bool IsCentreReferenceName(long referenceName) => referenceName is 1 or 4 or 7;
}
