using RvtIO.Parsing;

namespace RvtIO.Internal;

/// <summary>Decoded sources of validated element names and stored JSON parameter values.</summary>
internal class JsonReadFacts
{
    /// <summary>First block class ID (low 16 bits) seen per element in the continuous walk.</summary>
    public FastMap<uint, ushort> ElemClassIdx { get; } = new();
    /// <summary>The element is a GStyleElem (class 2050). Its schema chain stores no name and no type, so a name found in its
    /// blocks, near its id or behind a type link belongs to something else.</summary>
    internal bool IsGraphicStyle(uint eid) => ElemClassIdx.GetValueOrDefault(eid) == 2050;
    /// <summary>The element is a GStyleElem or a CategoryElem (class 632). Neither stores a type, so a type link on it is a
    /// guess and a name or family behind it is not its own.</summary>
    internal bool StoresNoType(uint eid) => IsGraphicStyle(eid) || IsCategoryElement(eid);
    /// <summary>The element is a CategoryElem (class 632). Its name is the one its Category stores.</summary>
    internal bool IsCategoryElement(uint eid) => ElemClassIdx.GetValueOrDefault(eid) == 632;
    /// <summary>The element is a duct or piping system type (RbsSystemType, class 3190).</summary>
    internal bool IsSystemType(uint eid) => TfBlockDeserializer.IsSubclassOf(ElemClassIdx.GetValueOrDefault(eid), 3190);
    /// <summary>The element has no type: what <see cref="StoresNoType"/> covers, a system type, which is a type
    /// itself, and a line or a sketch of a file read by its own schema. A type link guessed for a system type names another one, and its name
    /// would replace its own.</summary>
    internal bool HasNoType(uint eid) => StoresNoType(eid) || IsSystemType(eid)
        || ReadsOwnLayout && IsLineOrSketch(ElemClassIdx.GetValueOrDefault(eid));
    /// <summary>The class is that of a model, detail or sketch line (CurveElem, 838, or one that derives from it), which stores no type.
    /// The lines of one outline refer to each other, so a type guessed from the references of a line is its neighbour; a sketch and its
    /// plane refer to each other the same way.</summary>
    internal static bool IsLineOrSketch(int elementClass) => IsSketchClass(elementClass) || TfBlockDeserializer.IsSubclassOf(elementClass, 838);
    private static bool IsSketchClass(int elementClass) => elementClass is 2571 or 3607 or 4065;
    /// <summary>The element is a NonPlanarSketch (class 2571), a SketchPlane (3607) or a VarSketch (4065) of a file read by its own
    /// schema. No class chain down to Element has a type, a symbol or a name field, so a type, a category or a name found for such an
    /// element through a reference is another one's.</summary>
    internal bool IsSketch(uint eid) => ReadsOwnLayout && IsSketchClass(ElemClassIdx.GetValueOrDefault(eid));
    /// <summary>The file's own schema, or null for the shipped 2022 layout.</summary>
    public FileSchema? WideSchema { get; set; }
    /// <summary>The partition chunks of this <see cref="WideSchema"/> file are read by the layout the file stores
    /// (<see cref="Parsing.FileLayout"/>): the 2022 record, block and geometry readers see the classes and fields of the file through it.</summary>
    public bool R22View { get; set; }
    /// <summary>The file has its own schema and its records, blocks and geometry are read by it. False for a Revit 2022 file and for the
    /// scene read that takes the elements from the partitions alone (<see cref="RvtReaderOptions.ReadSourceSceneGeometry"/>).</summary>
    internal bool ReadsOwnLayout => WideSchema != null && R22View;
    /// <summary>The element's own name from its root in the file's schema.</summary>
    public Dictionary<uint, string> WideNames { get; } = new();
    /// <summary>Authoritative name-table entries, indexed by named element (not holder).</summary>
    public Dictionary<uint, string> ElementNameTable { get; set; } = new();
    /// <summary>Own FamilySymbol SymbolInfo name; every Symbol subclass root counts.</summary>
    public Dictionary<uint, (int BlockCount, string? Name)> FamilySymbolNames { get; } = new();
    /// <summary>Own RoofAttributes/StairsRailingAttr names; all Symbol roots count.</summary>
    public Dictionary<uint, (int BlockCount, ushort ClassId, string? Name)> RoofOrRailingTypeNames { get; } = new();
    /// <summary>Every Symbol root counts; duplicates invalidate the class and discriminator.</summary>
    public Dictionary<uint, (int BlockCount, ushort ClassId, int? Discriminator)> SystemTypeRoots { get; } = new();
    /// <summary>Own CompoundStructure fields and SymbolInfo name; all HostObjAttr roots count.</summary>
    public Dictionary<uint, (int BlockCount, ushort ClassId, RawCompoundStructureLayer[]? Layers, string? TypeName)>
        HostTypeCompoundStructures { get; } = new();
    /// <summary>Native m_pParamValueSet stores and captured fields by element.</summary>
    public NativeParameterStore NativeParams { get; init; } = new(null);

    internal readonly record struct JsonStores(
        TfBlockDeserializer.NativeRows<(int ParamId, double Value)> Doubles,
        TfBlockDeserializer.NativeRows<TfBlockDeserializer.NamedParamRecord> NamedParams, string? LevelName);
    private readonly Dictionary<uint, JsonStores>? _stores;

    internal JsonStores StoresOf(uint id) => _stores != null ? _stores.GetValueOrDefault(id)
        : NativeParams.TryGetValue(id, out var native) ? Stores(native, true, ReadsOwnLayout) : default;

    private static JsonStores Stores(TfBlockDeserializer.NativeParams native, bool withValues, bool ownSchema) =>
        new(withValues ? native.Doubles : default, withValues ? native.NamedParams : default,
            native.Fields.ContainsKey("__isLevel") ? StoredLevelName(native.StringFields, ownSchema) : null);

    /// <summary>The name a Level stores (DatumPlane.m_text). A file read by its own schema has it under the class's own key; the
    /// text scanned from the block is not always the stored one (a Japanese name read as another release's string).</summary>
    internal static string? StoredLevelName(IReadOnlyDictionary<string, string> stringFields, bool ownSchema) =>
        ownSchema && stringFields.TryGetValue("1052:m_text", out var stored) && !string.IsNullOrWhiteSpace(stored)
            ? stored : stringFields.GetValueOrDefault("m_text");

    protected JsonReadFacts() { }

    // Keep these maps, but not the partition buffers, the record index or the geometry decoder.
    internal JsonReadFacts(JsonReadFacts facts, bool withValues, bool debugNative = false)
    {
        ElemClassIdx = facts.ElemClassIdx;
        WideSchema = facts.WideSchema;
        R22View = facts.R22View;
        WideNames = facts.WideNames;
        ElementNameTable = facts.ElementNameTable;
        FamilySymbolNames = facts.FamilySymbolNames;
        RoofOrRailingTypeNames = facts.RoofOrRailingTypeNames;
        SystemTypeRoots = facts.SystemTypeRoots;
        HostTypeCompoundStructures = facts.HostTypeCompoundStructures;
        if (debugNative)
            NativeParams = facts.NativeParams;
        else
        {
            _stores = new();
            foreach (var (id, native) in facts.NativeParams)
            {
                var held = Stores(native, withValues, facts.ReadsOwnLayout);
                if (held.Doubles.Count != 0 || held.NamedParams.Count != 0 || held.LevelName != null)
                    _stores.Add(id, held);
            }
        }
    }
}
