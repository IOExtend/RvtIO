using System.Runtime.InteropServices;
using System.Text.Json;
using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Parsing;

/// <summary>
/// Schema-driven deserializer for Tf class-payload blocks (value-encoding grammar).
///
/// Framing: BLOCK = [eid:u32][hash:u32][dataSize:u32][classId:u16][payload], where
/// payload spans [pos+14, pos+16+dataSize) (len == dataSize+2) and its last 4 bytes
/// are a u32 == dataSize (self-check footer).
///
/// Field order: root base class first, then subclasses, fields in schema order.
/// Scalars: 01/02/03 = u8, 04 i32, 05 u32, 06 f32, 07 f64, 08 [len:u32][UTF-16],
/// 09 GUID, 0A i64, 0D = cnt x f64 POD. Mods high nibble: 0 scalar, 1 fixed array
/// (cnt, no count written), 5 dynamic [count:u32], 6 string. 0E refs: ref==20 is a
/// bare i32 ElementId; ref!=20 (m=0) is an inline struct; pointer flavors are a u32 v
/// (0=null, else u16 classId tag, payload DEFERRED to block tail in queue order;
/// tag 4 = hand-serialized GInfo); poly scalar (m=0, no ref) is a u32 (0 null,
/// FFFFFFFF anonymous+tag, else plain handle).
///
/// The four Element param stores (tags 0xB47 Double / 0xB49 Int / 0xB46 AString /
/// 0xB48 ElementId) are the FIRST deferred objects: [count:u32] then records:
/// Double [f64 value][i32 paramId] (value first!), Int/ElemId [i32 id][i32 val],
/// AString [i32 id][u32 len][UTF-16]. Some Double params are runtime-computed and not stored in the file.
/// </summary>
internal static partial class TfBlockDeserializer
{
    // Block header geometry of the 4-byte identifier layout.
    private static readonly BlockHeader NarrowHeader = BlockHeader.Narrow;

    internal sealed record TfField(string Name, byte Type, byte Mods, int? Ref, int? Cnt, int Declaring = 0)
    {
        private readonly string _name = Name;
        private readonly int _declaring = Declaring;
        private CaptureKeys? _captureKeys;

        public string Name
        {
            get => _name;
            init { _name = value; _captureKeys = null; }
        }

        public int Declaring
        {
            get => _declaring;
            init { _declaring = value; _captureKeys = null; }
        }

        // For name tests that run on every field. The browser build calls string equality out of line (two calls
        // even when the lengths differ), so test the length inline first.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        internal bool NameIs(string expected) => _name is not null && _name.Length == expected.Length && _name == expected;

        /// <summary>The file stores this 32-bit field of the 2022 class as a 64-bit value.</summary>
        public bool Wide { get; init; }
        // These scalar identifiers are stored directly, not through an ElementId wrapper.
        internal bool WideIdentifier => Wide && (Declaring switch
        {
            21 or 141 or 546 or 656 => NameIs("m_id"),
            503 => NameIs("m_nOriginalElemIdAsInt"),
            _ => false,
        });

        /// <summary>The class the file stores this field as when it is not the one the 2022 table gives (-1: no class, a handle).</summary>
        public int? FileRef { get; init; }

        internal string QualifiedKey => Keys.Qualified;
        internal string? ProductionCaptureKey => Keys.Production;
        internal bool CaptureIntegerByName => Keys.IntegerByName;
        internal bool CaptureDoubleByName => Keys.DoubleByName;
        internal bool CaptureStringByName => Keys.StringByName;
        internal string? CountKey => Keys.Count;

        private CaptureKeys Keys => Volatile.Read(ref _captureKeys) ?? BuildCaptureKeys();

        private CaptureKeys BuildCaptureKeys()
        {
            string key = Declaring.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + Name;
            var keys = new CaptureKeys(key, IsCapturedInProduction(key) ? key : null,
                CapturedFields.Contains(Name), CapturedDoubleFields.Contains(Name), CapturedStringFields.Contains(Name),
                CapturedCountFields.Contains(Name) ? Name + "#" : null);
            return Interlocked.CompareExchange(ref _captureKeys, keys, null) ?? keys;
        }

        private sealed record CaptureKeys(string Qualified, string? Production,
            bool IntegerByName, bool DoubleByName, bool StringByName, string? Count);

        // Copying a field can change its declaring class or name. Capture keys are derived, not field identity.
        public bool Equals(TfField? other) => other != null && Name == other.Name && Type == other.Type
            && Mods == other.Mods && Ref == other.Ref && Cnt == other.Cnt && Declaring == other.Declaring;
        public override int GetHashCode() => HashCode.Combine(Name, Type, Mods, Ref, Cnt, Declaring);
    }
    internal sealed record TfClass(string Name, int? Base, List<TfField> Fields);

    // A root often has no rows in several of its parameter stores.
    internal struct NativeRows<T> : IReadOnlyList<T>
    {
        private static readonly List<T> Empty = [];
        private List<T>? _items;

        public readonly int Count => _items?.Count ?? 0;
        public readonly T this[int index] => (_items ?? Empty)[index];
        public void Add(T item) => (_items ??= new()).Add(item);
        public void EnsureAdditionalCapacity(int count)
        {
            if (count > 0) (_items ??= new(count)).EnsureCapacity(Count + count);
        }
        public void AddRange(NativeRows<T> rows)
        {
            if (rows.Count > 0) (_items ??= new(rows.Count)).AddRange(rows._items!);
        }

        public readonly List<T>.Enumerator GetEnumerator() => (_items ?? Empty).GetEnumerator();
        readonly IEnumerator<T> IEnumerable<T>.GetEnumerator() => ((IEnumerable<T>)(_items ?? Empty)).GetEnumerator();
        readonly System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal sealed class NativeParams
    {
        /// <summary>All root-queued native parameter stores were decoded before the
        /// non-parameter deferred tail. False also covers a partially decoded store.</summary>
        public bool RootParameterStoresComplete { get; set; }
        /// <summary>Class tags of the cells of the element's CellList, when the deferred walk reached that object.</summary>
        public int[]? CellClasses { get; set; }
        internal BreakLineProfile? DetailBreak { get; set; }
        internal IReadOnlyList<(double X, double Y)>? SitePropertyCurve { get; set; }
        internal (double X, double Y)? SitePropertyArcCenter { get; set; }
        internal List<RoomColorEntry>? RoomColors { get; set; }
        internal List<double[]>? DimensionReferences { get; set; }
        /// <summary>The elements a part maker divides into parts (PartMaker.m_dividedElementIds), those of this document only.</summary>
        internal List<int>? PartDividedElementIds { get; set; }
        internal List<double>? DimensionValues { get; set; }
        /// <summary>The one point a spot dimension refers to, in model feet.</summary>
        internal double[]? SpotPoint { get; set; }
        /// <summary>The three values a spot dimension keeps for its point, in feet: an elevation, then the east and
        /// the north coordinate a spot coordinate shows.</summary>
        internal List<double>? SpotValues { get; set; }
        internal Dictionary<int, RevitFileInfo.PlanDimensionLabel>? DimensionLabels { get; set; }
        internal Dictionary<int, double>? DimensionWitnessGaps { get; set; }
        internal (double[] Origin, double[] Direction)? DimensionLine { get; set; }
        internal UnitFormatOption? DimensionAlternateFormat { get; set; }
        internal (string Text, double? FontSizePoints)? PlanNoteText { get; set; }
        internal bool PlanNoteUnderlined { get; set; }
        internal List<PlanNoteLeader>? PlanNoteLeaders { get; set; }
        internal HashSet<int>? ViewHiddenElements { get; set; }
        internal HashSet<int>? ViewHiddenCategories { get; set; }
        internal List<int>? ViewDrawOrder { get; set; }
        internal List<ViewFilterSetting>? ViewFilters { get; set; }
        internal ParameterFilter? ParameterFilter { get; set; }
        internal List<(int, int)>? ViewDesignOptions { get; set; }
        internal int[]? PhaseStatusPresentation { get; set; }
        internal ViewModelBounds? ModelClipBox { get; set; }
        internal bool? ModelClipBoxEnabled { get; set; }
        internal double[]? SunStudyOutline { get; set; }
        internal List<SiteContour>? SiteContours { get; set; }
        internal SiteContourLabelData? SiteContourLabels { get; set; }
        public HashSet<int>? RoofExtrusionFaceTags { get; set; }
        /// <summary>The deferred walk consumed every queued object of the record (so the NamedParams and cells are complete).</summary>
        public bool TailWalkComplete { get; set; }
        public IReadOnlyList<ExtensibleStorageEntity>? ExtensibleStorage { get; set; }
        public NativeRows<(int ParamId, double Value)> Doubles;
        public NativeRows<(int ParamId, int Value)> Ints;
        public NativeRows<(int ParamId, string Value)> Strings;
        public NativeRows<(int ParamId, int Value)> ElementIds;

        /// <summary>Named schema fields captured during the walk (interesting ElementId
        /// refs like m_masterSymbolId / m_scheduleOnlyLevelId and small enums).</summary>
        public NativeFieldMap<int> Fields { get; } = new();
        private Dictionary<string, double>? _doubleFields;
        private Dictionary<string, string>? _stringFields;
        public Dictionary<string, double>? CapturedDoubleFields => _doubleFields;
        public Dictionary<string, string>? CapturedStringFields => _stringFields;
        // Not LazyInitializer: its generic path runs in the browser runtime's interpreter.
        public Dictionary<string, double> DoubleFields
            => Volatile.Read(ref _doubleFields) ?? Interlocked.CompareExchange(ref _doubleFields, new(), null) ?? _doubleFields;
        public Dictionary<string, string> StringFields
            => Volatile.Read(ref _stringFields) ?? Interlocked.CompareExchange(ref _stringFields, new(), null) ?? _stringFields;

        /// <summary>FamilyParams.m_params items in stored order (family parameters of the element).</summary>
        public NativeRows<NamedParamRecord> NamedParams;

        /// <summary>The NamedParam items a symbol stores inline in a field of its root (FamilySymbol.m_subInstData: the parameters of the
        /// components nested in the family), read by a file's own schema only. The Revit 2022 layout holds them in the raw block that a scan
        /// of the symbol reads, and they are values of the instances placed from the symbol. A browser worker's answer leaves them out:
        /// workers never read for the reading by the file's own layout, the only one that uses them.</summary>
        public NativeRows<NamedParamRecord> InlineNamedParams;

        /// <summary>A plan view's PlanViewRange2: five offsets in feet and the five level ids they are measured
        /// from, captured from the view's own block (the range is a nested object, not an element block).</summary>
        public double[]? PlanViewRangeOffsets { get; set; }
        public int[]? PlanViewRangeLevelIds { get; set; }

        /// <summary>The record holds something of a view, an annotation, a part or a site element. The layouts of the scratch
        /// store and of a browser worker's answer have no place for these; a member added to this class must be written
        /// by both, or named here and in <see cref="ViewMembers"/>.</summary>
        internal bool HasViewData => DetailBreak != null || SitePropertyCurve != null || SitePropertyArcCenter != null
            || RoomColors != null || DimensionReferences != null || PartDividedElementIds != null || DimensionValues != null
            || SpotPoint != null || SpotValues != null || DimensionLabels != null || DimensionWitnessGaps != null
            || DimensionLine != null || DimensionAlternateFormat != null || PlanNoteText != null || PlanNoteUnderlined
            || PlanNoteLeaders != null || ViewHiddenElements != null || ViewHiddenCategories != null || ViewDrawOrder != null
            || ViewFilters != null || ParameterFilter != null || ViewDesignOptions != null || ModelClipBox != null
            || ModelClipBoxEnabled != null || SunStudyOutline != null || SiteContours != null || SiteContourLabels != null
            || PlanViewRangeOffsets != null || PlanViewRangeLevelIds != null;

        // The members HasViewData names, in a fixed order. A member added there must be added here too.
        private static readonly (Func<NativeParams, object?> Get, Action<NativeParams, object?> Set)[] ViewMembers =
        [
            (p => p.DetailBreak, (p, v) => p.DetailBreak = (BreakLineProfile?)v),
            (p => p.SitePropertyCurve, (p, v) => p.SitePropertyCurve = (IReadOnlyList<(double X, double Y)>?)v),
            (p => p.SitePropertyArcCenter, (p, v) => p.SitePropertyArcCenter = ((double X, double Y)?)v),
            (p => p.RoomColors, (p, v) => p.RoomColors = (List<RoomColorEntry>?)v),
            (p => p.DimensionReferences, (p, v) => p.DimensionReferences = (List<double[]>?)v),
            (p => p.PartDividedElementIds, (p, v) => p.PartDividedElementIds = (List<int>?)v),
            (p => p.DimensionValues, (p, v) => p.DimensionValues = (List<double>?)v),
            (p => p.SpotPoint, (p, v) => p.SpotPoint = (double[]?)v),
            (p => p.SpotValues, (p, v) => p.SpotValues = (List<double>?)v),
            (p => p.DimensionLabels, (p, v) => p.DimensionLabels = (Dictionary<int, RevitFileInfo.PlanDimensionLabel>?)v),
            (p => p.DimensionWitnessGaps, (p, v) => p.DimensionWitnessGaps = (Dictionary<int, double>?)v),
            (p => p.DimensionLine, (p, v) => p.DimensionLine = ((double[] Origin, double[] Direction)?)v),
            (p => p.DimensionAlternateFormat, (p, v) => p.DimensionAlternateFormat = (UnitFormatOption?)v),
            (p => p.PlanNoteText, (p, v) => p.PlanNoteText = ((string Text, double? FontSizePoints)?)v),
            (p => p.PlanNoteUnderlined ? true : null, (p, v) => p.PlanNoteUnderlined = v != null),
            (p => p.PlanNoteLeaders, (p, v) => p.PlanNoteLeaders = (List<PlanNoteLeader>?)v),
            (p => p.ViewHiddenElements, (p, v) => p.ViewHiddenElements = (HashSet<int>?)v),
            (p => p.ViewHiddenCategories, (p, v) => p.ViewHiddenCategories = (HashSet<int>?)v),
            (p => p.ViewDrawOrder, (p, v) => p.ViewDrawOrder = (List<int>?)v),
            (p => p.ViewFilters, (p, v) => p.ViewFilters = (List<ViewFilterSetting>?)v),
            (p => p.ParameterFilter, (p, v) => p.ParameterFilter = (ParameterFilter?)v),
            (p => p.ViewDesignOptions, (p, v) => p.ViewDesignOptions = (List<(int, int)>?)v),
            (p => p.ModelClipBox, (p, v) => p.ModelClipBox = (ViewModelBounds?)v),
            (p => p.ModelClipBoxEnabled, (p, v) => p.ModelClipBoxEnabled = (bool?)v),
            (p => p.SunStudyOutline, (p, v) => p.SunStudyOutline = (double[]?)v),
            (p => p.SiteContours, (p, v) => p.SiteContours = (List<SiteContour>?)v),
            (p => p.SiteContourLabels, (p, v) => p.SiteContourLabels = (SiteContourLabelData?)v),
            (p => p.PlanViewRangeOffsets, (p, v) => p.PlanViewRangeOffsets = (double[]?)v),
            (p => p.PlanViewRangeLevelIds, (p, v) => p.PlanViewRangeLevelIds = (int[]?)v),
        ];

        /// <summary>The view data of a record, without the rest of it: a store that writes the rest of the record elsewhere keeps
        /// this beside it, holding only the members that are set.</summary>
        internal sealed class ViewData
        {
            private readonly uint _present;
            private readonly object[] _values;

            private ViewData(uint present, object[] values)
            {
                _present = present;
                _values = values;
            }

            /// <summary>The view data of <paramref name="record"/>, or null when it has none. The members are shared with the
            /// record, not copied.</summary>
            internal static ViewData? Of(NativeParams record)
            {
                if (!record.HasViewData) return null;
                uint present = 0;
                int count = 0;
                for (int i = 0; i < ViewMembers.Length; i++)
                    if (ViewMembers[i].Get(record) != null)
                    {
                        present |= 1u << i;
                        count++;
                    }
                if (count == 0) return null;
                var values = new object[count];
                for (int i = 0, next = 0; i < ViewMembers.Length; i++)
                    if ((present & (1u << i)) != 0) values[next++] = ViewMembers[i].Get(record)!;
                return new(present, values);
            }

            internal void CopyTo(NativeParams record)
            {
                for (int i = 0, next = 0; i < ViewMembers.Length; i++)
                    if ((_present & (1u << i)) != 0) ViewMembers[i].Set(record, _values[next++]);
            }
        }

        public int Count => Doubles.Count + Ints.Count + Strings.Count + ElementIds.Count
            + Fields.Count + (_doubleFields?.Count ?? 0) + (_stringFields?.Count ?? 0) + (SitePropertyCurve == null ? 0 : 1);

        /// <summary>The record is complete and is stored for the rest of the read, or was stored and has just been given a
        /// field: its named fields give up their dictionary for a layout shared with the records of the same keys.</summary>
        internal NativeParams Stored(NativeFieldLayouts layouts)
        {
            Fields.Compact(layouts);
            return this;
        }
    }

    /// <summary>One NamedParam of FamilyParams.m_params. Which of Value/ElemId/Int/Str is meaningful depends on the
    /// parameter's storage type.</summary>
    internal sealed record NamedParamRecord(int ParamId, string? Str, double Value, int ElemId, int Int,
        bool Instance, bool Reporting);

    /// <param name="LevelInterval">The elevations (feet) between which the grid is shown in plan views: the vertical
    /// extent of the grid plane, null when the plane has no vertical axis.</param>
    internal sealed record GridDatum(string Name, double[] StartPoint,
        double[] EndPoint, double[] CutVector, double[]? LevelInterval = null, double[]? XVector = null,
        double[]? Envelope = null, double[]? Origin = null, double[]? YVector = null);

    /// <summary>The datum plane of a Level (DatumPlane.m_pSurface): its parameter envelope [u0, v0, u1, v1],
    /// world origin and X / Y vectors, feet. An elevation spans the level line across the envelope projected
    /// on the view's right axis, the way Revit draws it past the crop.</summary>
    internal sealed record LevelDatum(double[] Envelope, double[] Origin, double[] XVector, double[] YVector);

    internal sealed record CurtainFamilyHost(int HostId, ushort ReferenceClass, int? ReplacementElementId = null);

    /// <summary>Own FamilyInstance.m_refs containing one complete CurtainCellFamRef or
    /// MullionFamRef. This is curtain membership, NOT InsertableInst's cutting host.
    /// A panel replacement is admitted only through its owned HostPanelRefData object.
    /// Unrelated deferred geometry after the expected export is outside this scope.</summary>
    internal static CurtainFamilyHost? ExtractCurtainFamilyHost(
        byte[] data, int start, uint size, ushort classId)
    {
        long end = (long)start + NarrowHeader.MinimumLength + size;
        if (classId != 1794 || start < 0 || size < 4 || start > data.Length - NarrowHeader.MinimumLength
            || end > data.Length || BitConverter.ToUInt32(data, start + NarrowHeader.SizeOffset) != size
            || NarrowHeader.ClassTag(data, start) != classId
            || BitConverter.ToUInt32(data, (int)end - 4) != size)
            return null;
        var fields = SerializationFields(classId);
        if (fields == null) return null;
        var cursor = new Cursor { D = data, Pos = start + NarrowHeader.FieldsOffset, End = (int)end - 4, RootClassId = classId };
        var queue = new List<(ushort Cls, uint Id)>();
        int referenceIndex = -1;
        var root = new NativeParams();
        try
        {
            foreach (var field in fields)
            {
                if (field.Declaring == 1794 && field.Name == "m_refs")
                {
                    if (field.Type != 14 || field.Mods != 81 || ReadU32(cursor) != 1)
                        return null;
                    int before = queue.Count;
                    ReadPtr(cursor, queue);
                    if (queue.Count != before + 1 || queue[before].Cls is not (897 or 2518))
                        return null;
                    referenceIndex = before;
                }
                else ReadField(cursor, field, queue, 0, root);
            }
            uint owner = BitConverter.ToUInt32(data, start);
            if (referenceIndex < 0 || !root.Fields.TryGetValue("m_id", out int rootOwner)
                || rootOwner <= 0 || owner != (uint)rootOwner)
                return null;
            return ReadCurtainReference(cursor, queue, referenceIndex, rootOwner);
        }
        catch (DecodeFail) { return null; }
    }

    private static CurtainFamilyHost? ReadCurtainReference(Cursor cursor, List<(ushort Cls, uint Id)> queue,
        int referenceIndex, int rootOwner)
    {
        var data = cursor.D;
        try
        {
            for (int index = 0; index < referenceIndex; index++)
                ReadDeferredObject(cursor, queue[index].Cls, queue);

            ushort referenceClass = queue[referenceIndex].Cls;
            var referenceFields = SerializationFields(referenceClass);
            if (referenceFields == null) return null;
            int? host = null, driver = null, replacement = null;
            int replacementIndex = -1;
            foreach (var field in referenceFields)
            {
                if (field.Declaring == referenceClass && field.Name == "m_hostId"
                    && field.Type == 14 && field.Ref == 20 && field.Mods == 0)
                    host = ReadElementId(cursor);
                else if (field.Declaring == referenceClass && field.Name == "m_driverId"
                    && field.Type == 4 && field.Mods == 0)
                    driver = ReadI32(cursor);
                else if (referenceClass == 897 && field.Name == "m_hostPanelRefData")
                {
                    if (field.Type != 14 || field.Mods != 1) return null;
                    int pointerStart = cursor.Pos, before = queue.Count;
                    ReadPtr(cursor, queue);
                    if (BitConverter.ToUInt32(data, pointerStart) == 0) continue;
                    if (queue.Count != before + 1 || queue[before].Cls != 2175)
                        return null;
                    replacementIndex = before;
                }
                else if (referenceClass == 2518 && field.Name == "m_wasSuspendedOnFail")
                {
                    if (field.Type != 1 || field.Mods != 0 || !cursor.Take(1)
                        || data[cursor.Pos - 1] != 0)
                        return null;
                }
                else ReadField(cursor, field, queue, 1, null);
            }
            if (replacementIndex >= 0)
            {
                for (int index = referenceIndex + 1; index < replacementIndex; index++)
                    ReadDeferredObject(cursor, queue[index].Cls, queue);
                var replacementFields = SerializationFields(2175);
                if (replacementFields is not { Count: 1 }) return null;
                var field = replacementFields[0];
                if (field.Declaring != 2175 || field.Name != "m_panelHostObjId"
                    || field.Type != 14 || field.Mods != 0 || field.Ref != 20)
                    return null;
                replacement = ReadElementId(cursor);
                if (replacement <= 0 || replacement == rootOwner || replacement == host) return null;
            }
            return host is > 0 && host != rootOwner && driver == -1
                ? new CurtainFamilyHost(host.Value, referenceClass, replacement) : null;
        }
        catch (DecodeFail) { return null; }
    }

    /// <summary>Schema field names whose values are captured into NativeParams.Fields.</summary>
    /// <summary>Diagnostic (RVTIO_ALL_FIELDS=1): capture every named scalar field of the root object chain as
    /// "Declaring:Name" (output via Element.DebugNativeFields). Used to map API parameters to schema fields.</summary>
    internal static readonly bool CaptureAllFields = Environment.GetEnvironmentVariable("RVTIO_ALL_FIELDS") is "1" or "2";
    internal static readonly bool DeferredAllFields = Environment.GetEnvironmentVariable("RVTIO_ALL_FIELDS") == "2";
    /// <summary>Diagnostic: RVTIO_WALK_HEX="858,746" adds the raw bytes at the start of those queued classes to "walk:".</summary>
    private static readonly HashSet<int> WalkHexClasses = (Environment.GetEnvironmentVariable("RVTIO_WALK_HEX") ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet();

    /// <summary>True when the named scalar field feeds a NativeFieldParameters row (or diagnostic capture is on).</summary>
    [ThreadStatic] private static bool capturingNamedParam;
    [ThreadStatic] private static string? lastReadField;
    [ThreadStatic] private static List<string>? readTrail;
    // Diagnostic (RVTIO_ALL_FIELDS): the field that queued each deferred object of the root queue.
    [ThreadStatic] private static string? diagCurrentField;
    [ThreadStatic] private static List<(ushort, uint)>? diagRootQueue;
    [ThreadStatic] private static List<string>? diagQueueOrigins;
    [ThreadStatic] private static uint? diagLastOwnerReference; // diagnostic: GeomStep.m_pElem of the object just walked

    private static void DiagNoteQueued(List<(ushort, uint)> queue)
    {
        if (!CaptureAllFields || !ReferenceEquals(queue, diagRootQueue) || diagQueueOrigins == null) return;
        while (diagQueueOrigins.Count < queue.Count) diagQueueOrigins.Add(diagCurrentField ?? "");
    }

    /// <summary>Scalar schema fields the parameter-list rules (Compact/CompactParameterLists) read, as Declaring:Name keys: the dimension and its
    /// style first, then the fields of the "field:" facts of <c>CompactParameterListRules.Facts</c>. Kept in
    /// <see cref="Element.NativeListFields"/>.</summary>
    internal static readonly string[] ListFactFieldKeys =
    [
        "160:m_styleSymbolId", "160:m_dimSketchPlaneId", "160:m_showLabelGP", "160:m_flags", "174:m_dimensionStyleType",
        "174:m_linearDimType", "480:m_locationType", "896:m_cGDrivTag", "896:m_cSystemId", "896:m_dividedSurfaceId",
        "2202:m_createdStatus", "3475:m_symbolId", "3669:m_stairsAttrVersion", "3718:m_hasMonolithicSupport",
        "3742:m_constructionMethod", "3928:m_attrId", "3471:m_areaSchemeId", "3471:m_zoneSchemeId",
        // Family names of system types (CompactIdentity): the field that decides which family name a type reports.
        "1016:m_sectionViewType", "743:m_massSurfaceSubCategoryId", "105:m_pCompoundStructure", "3697:m_hasMonolithicSupport",
        "3736:m_topsideSurfaceType", "3703:m_stairsPathDirection", "3130:m_bWithFitting", "3135:m_bWithFitting", "104:m_Profile",
        "560:m_type", "1005:m_planViewType", "108:m_dbViewTypeId", "1333:m_placementHelper", "1990:m_attrId", "1860:m_attrId",
        // Family instance (FamilyInstance.getListParams): the instance, its symbol and its family.
        "37:m_assocLevelId", "37:m_dummy", "1794:m_masterSymbolId", "1794:m_useOffsetPos", "1794:m_workPlaneBased",
        "1794:m_assocSketchPlaneId", "1794:m_scheduleOnlyLevelId", "1794:m_pCurveDriver", "1794:m_pInstParams",
        "1794:m_oFamInstUserData", "1794:m_oFamInstSpec", "1794:m_pDesignPropManager", "1794:m_structType", "1794:m_refs#",
        "1794:m_refs@0", "1829:m_familyId", "1829:m_pParams", "1773:m_is2d", "1773:m_inPlace", "1773:m_isModel",
        "1773:m_isCurtainPanel", "1773:m_isWorkPlaneBased", "1773:m_eStructMaterialType", "1773:m_lightSourceDefBits",
        "1773:m_isCrvDriven", "1773:m_categoryId", "1772:m_elevationFixed", "1772:m_refTypeIds@0", "1772:m_bHasAnyDummyRefs",
        "1773:m_eSymbolicRepType", "1773:m_partType", "877:m_active", "699:present@0", "699:present@1", "699:dormant@0", "699:dormant@1",
        // the reference level of the curve driver of a family instance (no longer read by the framing orientation rule, kept for the fact dumps)
        "1708:m_refLevelId",
        // the curve of the curve driver of a family instance (class of the pointee: GLine, GArc): an arc member lists no Orientation
        "87:m_pCrv",
        // the end attachments of a framing member (FamInstStructuralAttachment, one entry per end)
        "705:m_attachmentType@0", "705:m_attachmentType@1",
        // Rule-less classes: the fields of CurveElem, RbsCurve, IndependentTag and Viewport.
        "838:m_detail", "838:m_showCenterMark", "838:m_useOffsetPos", "838:m_sketchPlaneId", "838:m_referenceType", "838:m_areaSeparation",
        "838:m_bMEPSpaceSeparation", "838:m_bMEPLoadAreaSeparation", "838:m_isAreaMeasurementScheme", "838:m_categoryId",
        "838:m_pCurveDriver", "838:m_oArcCntr", "838:m_oEllipseElemData", "838:m_famElemVisibility", "838:m_data",
        // A footprint roof (ProfileRoof) names its sketch; a sketch line of the roof (ProfileRoofCurveData) says whether it defines the slope.
        "3054:m_sketchId", "1918:m_definingCurve", "1918:m_definesHeight",
        "602:m_idSystemCategory", "602:m_iEndReference", "602:m_idLevelStart", "602:m_pCurveDriver", "602:m_pConnectorManager",
        "527:m_leader", "527:m_leaderEndCondition", "527:m_tagRelOffsetCondition", "527:m_isRelPosValid", "527:m_hideTagIn3DView",
        "527:m_oTagOrientationCell", "527:m_symbolId", "527:m_taggedEntitiesCell", "527:m_multiReferenceAnnotationId",
        "3936:m_isStraightLeader", "3936:m_needReconcile",
        "2277:m_keyValue", "2277:m_keyValueVaries", "2277:m_keynoteText",
        "1990:m_dbViewId", "1990:m_dbDrawingId", "1990:m_viewportOrientation", "1990:m_clipping", "1990:m_detailNumber",
    ];

    /// <summary>Inputs of the room of a family instance (IfcExporter.InstanceRoomsCurrent): the Y flip of the instance, the origin
    /// of its symbol, the room calculation point of the symbol and the flag of its family that turns it on, the level,
    /// vertical extent and phase of a room and the computation offset of a level. Kept in
    /// <see cref="Element.NativeRoomFields"/>.</summary>
    internal static readonly string[] RoomRuleFieldKeys =
    [
        "1794:m_flippedY", "1829:m_origin@0", "1829:m_origin@1", "1829:m_origin@2",
        "3639:m_position@0", "3639:m_position@1", "3639:m_position@2", "1773:m_hasRoomCalculationPoint",
        "3471:m_upperOffset", "3471:m_height", "3471:m_lowerOffset", "3471:m_upperLevelId", "3471:m_levelId", "3471:m_phaseId",
        "2299:m_roomComputationElevationOffset",
    ];

    /// <summary>The fields of HVACLoadTypeElem that hold an energy load, with the built-in parameter each one is.</summary>
    internal static readonly Dictionary<string, int> HvacLoadFieldBips = new(StringComparer.Ordinal)
    {
        ["m_LightingLoadDensity"] = -1114220, ["m_PowerLoadDensity"] = -1114219, ["m_coolingSetPoint"] = -1114709,
        ["m_dAirChangesPerHour"] = -1154671, ["m_dAreaPerPerson"] = -1114175, ["m_dInfiltration"] = -1114348,
        ["m_dLatentHeatGainPerPerson"] = -1114189, ["m_dOutdoorAirPerArea"] = -1154668, ["m_dOutdoorAirPerPerson"] = -1154665,
        ["m_dPlenumLighting"] = -1150188, ["m_dSensibleHeatGainPerPerson"] = -1114239, ["m_dehumidificationSetPoint"] = -1114711,
        ["m_heatingSetPoint"] = -1114708, ["m_humidificationSetPoint"] = -1114710,
    };

    /// <summary>Schema fields read by derived parameter rules (ElementBuilder.ApplyCurveDriverLevelParams).</summary>
    private static readonly string[] DerivedInputRuleKeys =
    [
        "1794:m_assocSketchPlaneId", "2604:m_datumPlaneId", "140:m_elemId",
        "897:m_hostId", "2518:m_hostId", "1829:m_familyId", "1773:m_bIsHostBased",
        "1773:m_categoryId", "1773:m_isCurtainPanel", "1773:m_isCrvDriven",
        "1794:m_instOrigin@0", "1794:m_instOrigin@1", "1794:m_instOrigin@2", "1794:m_bVertical", "1794:m_useOffsetPos",
        "1794:m_pConnectorManager",
        // The SiteSurface produced by a pad retains the pad and the terrain it constrains.
        "3595:m_boundaryElemId", "3595:m_constrainingSurfaceId",
        // VWall orientation flip: sense and offset of IfcMaterialLayerSetUsage follow it.
        "362:m_isFlipped",
        "2237:m_symbolId", "1419:m_buildingTypeId", "1709:m_rotation",
        "3795:m_SetBack", "3795:m_Length", "3795:m_StickSetBack", "3795:m_JoinCutback", "3795:m_Extension", "3795:m_endIdx",
        "369:m_angle", "369:m_origin", "369:m_belt", "369:m_fixedNum", "369:m_justify", "369:m_beltSet",
        // Border mullion types of a curtain wall type: two entries of two ids.
        "513:m_bordMullions@0/0", "513:m_bordMullions@0/1", "513:m_bordMullions@1/0", "513:m_bordMullions@1/1",
        // The mass faces a host was made from: null for any other host.
        "362:m_oDefiningFaceRefs", "1913:m_oDefiningFaceRefs", "1604:m_definingFaceRefs", "1623:m_definingFaceRefs",
        // The analytical model switch of a floor or slab foundation (AnalyticalModel cell).
        "308:m_enableAnalyticalModel",
        // What a wall fills (InfillInfo), and the stair of a railing.
        "2231:m_type", "485:m_stairsId",
        // Rebar cover: the CoverType of each face (CoverSettingsCell.m_stableFaceRefsMap) and the distance of a CoverType.
        "879:m_paramId", "879:m_setting", "880:m_length",
        // The kind of a property set element, which tells a thermal asset from another whether or not its values were read.
        "3073:m_propertySetType",
        // Curtain wall type grids: a null line spec is layout None; the specs that exist follow in this order.
        "513:m_oULineSpec", "513:m_oVLineSpec", "1169:m_layoutType", "1169:m_spacing", "1169:m_adjustBorder",
        "3789:m_connectionType@0", "3789:m_connectionType@1", "3775:m_connectionType@0", "3775:m_connectionType@1",
        // MEP: connector system data (SegmentConnectorCalculation / Position per connector, in stored order), the
        // duct taps' results and the system objects the connectors refer to.
        "3556:m_idSystem", "3556:m_nSection", "3556:m_eSystemType", "3556:m_eDirection", "3558:m_paramOnCurve",
        "3950:m_pressureDrop", "3950:m_coefficient", "3950:m_flow",
        // The same data of family instances (terminals, equipment, fixtures): hvac and piping connector calculations.
        "2381:m_idSystem", "2381:m_nSection", "2381:m_eSystemType", "2381:m_eDirection",
        "2382:m_idSystem", "2382:m_nSection", "2382:m_eSystemType", "2382:m_eDirection",
        // Connector index (port names) of family instances.
        "771:m_nIndex", "2380:m_idDownstreamCircuit",
        // Stair type lengths used by the stair flight properties.
        "3742:m_minTreadWidthOnInsideBoundary", "3718:m_nosingLength",
        // What a stair and its type show.
        "3681:m_stairsHeight", "3681:m_actualNumberOfRisers", "3681:m_actualRiserHeight", "3681:m_actualTreadDepth",
        "3681:m_triserNumberBaseIndex", "3742:m_runTypeId", "3742:m_landingTypeId", "3742:m_cutMarkTypeId",
        "3742:m_leftSupportStyle", "3742:m_rightSupportStyle", "3742:m_leftSideSupportTypeId", "3742:m_rightSideSupportTypeId",
        "3742:m_hasIntermediateSupport",
        // What a stair run or landing type shows.
        "3718:m_structuralDepth", "3718:m_runMaterialId", "3718:m_undersideSurfaceType", "3718:m_nosingPlacement",
        "3718:m_nosingProfileTypeId", "3718:m_treadProfileTypeId", "3718:m_riserProfileTypeId", "3718:m_treadMaterialId",
        "3718:m_riserMaterialId", "3718:m_treadThickness", "3718:m_riserThickness",
        "3697:m_hasMonolithicSupport", "3697:m_thickness", "3697:m_landingMaterialId", "3697:m_useSameTriserAsRun",
        // Group membership of an element (ElementGroupMembership).
        "422:m_groupId",
        // The defining (template) group instance of a group type: neither it nor its members are model elements.
        "1333:m_definingGroupInstId",
        // The room of a family instance (FamInstDesignPropertyManager).
        "1286:m_idRoom",
        // The profile and the material of a gutter, fascia or slab edge type.
        "1262:m_profileId", "106:m_renderStyleId",
        // What electrical equipment shows of its own.
        "1285:m_eCircuitNumberingOption", "1285:m_dApparentLoad", "1285:m_dDemandLoad", "1285:m_dApparentCurrent",
        "1285:m_dDemandCurrent",
        "388:m_areaElemName", "388:m_areaElemDescription",
        // Design options: the primary option of a set, the name of an option or set and the set of an option (DesignOptionSet, DesignOption).
        "1080:m_mainDesignOption", "1080:m_strName", "1074:m_strName", "1074:m_DesignOptionSetId",
        // A room that is not placed in the plan (RoomElem.m_bIsLocationless) is no IfcSpace.
        "3471:m_bIsLocationless",
        "3170:m_strName", "3170:m_typeId", "3190:m_basicSystemType", "3190:m_abbreviation",
        // MEP curve geometry rules (ElementBuilder.ApplyMepCurveGeometry).
        "602:m_dOffsetStart", "602:m_dOffsetEnd", "602:m_dWidthOrDiameter", "602:m_dHeight", "1219:m_dEqDiameter",
        "2964:m_dOuterDiameter", "2964:m_dInnerDiameter", "749:m_dOuterDiameter", "749:m_dInnerDiameter",
        "1219:m_dPressureDrop", "1219:m_dLossCoefficient",
        // Pipe segment (602:m_idSegment): material, schedule/type, roughness, description.
        "602:m_idSegment", "2968:m_materialId", "2967:m_scheduleTypeId", "2968:m_roughness", "2968:m_description",
        // Type of an MEP curve occurrence (RbsCurve.getTypeId_), see ExtractSystemOccurrenceTypeId.
        "602:m_idType",
        // Position of a mullion type (ElementBuilder.MullionPosition); its profile is a row of NativeFieldParameters.
        "3910:m_sysProfile", "3910:m_position",
        // The trim of a mullion end (MullionSymFamRef), which makes its Length differ from its axis (ApplyMullionSymbolLength).
        "2520:m_trimEnd0", "2520:m_trimEnd1",
        // The cell of a curtain panel symbol (CurtainCellSymFamRef): the Width and Height of a rectangular panel.
        "898:m_width", "898:m_height", "898:m_isRect",
        // Coped end of a structural framing member (ElementBuilder.FramingSolidLength).
        "3789:m_copingDistance",
        // Each end of a framing member: its attachment (FamInstStructuralAttachment 705) and, for an independent
        // justification, the justification of the second end.
        "705:m_endOfReferencedElement@0", "705:m_endOfReferencedElement@1", "705:m_levelReferenceId@0", "705:m_levelReferenceId@1",
        "705:m_attachmentDistance@0", "705:m_attachmentDistance@1", "2080:m_yJustification@1", "2080:m_zJustification@1",
        "2080:m_yOffsets@0", "2080:m_yOffsets@1", "2080:m_zOffsets@0", "2080:m_zOffsets@1",
        // Parameter definitions (UserParameterCatalog): the owned ParamDef of every ParamElem, the instance flag of a
        // family parameter and the binding records of project and shared parameters. The two ForgeTypeId strings are
        // captured as "301:m_typeId" / "612:m_specTypeId" by the field override.
        "301:m_caption", "301:m_groupElemId", "301:m_paramElemId", "301:m_readOnly", "301:m_userVisible",
        "301:m_typeId", "612:m_specTypeId", "2874:m_instanceParam", "2632:m_paramId", "2632:m_categoryId", "2632:m_elemOrSymbol",
        // Attachment of a column end (AttachInfo 699): which end, offset, justification (ElementBuilder.ApplyColumnAttachments).
        "699:m_baseOrTop", "699:m_attachOffset", "699:m_justification",
        // Parameter-list facts (Compact/CompactParameterLists): presence / class tag of owned pointers of the element base and
        // of the family instance.
        "37:m_cellList",
        // HVAC zones: the default zone flag of a ZoneElement and the zone of a space (RoomElem).
        "4215:m_bDefault", "3471:m_zoneElementId",
        "2239:m_width", "2239:m_scale", "2239:m_mirrored",
        "2202:m_widthInFeet", "2202:m_heightInFeet", "2197:m_dWidthScale", "2197:m_dHeightScale",
        "2202:m_idImageHolder",
        "689:m_origin@0", "689:m_origin@1", "689:m_idSchemeCategory",
        "697:m_swatchWidth", "697:m_swatchHeight",
        "690:m_categoryId", "690:m_paramId", "690:m_bByRange", "693:m_bBackground",
        "174:m_tickCategoryId", "174:m_dimensionStyleType", "174:m_linearDimType",
        "174:m_textAlignment", "174:m_textLoc", "174:m_alternateUnits", "174:m_dimWitnCntrlExtBelow",
        "174:m_arrowHeadStyleId", "174:m_interiorTickMarkStyleId", "174:m_prefix", "174:m_suffix",
        "174:m_leaderType", "174:m_leaderDisplayCondition", "174:m_leaderTextLocation",
        "2295:m_tickType", "625:m_fontId", "625:m_categoryId", "1923:m_size", "1923:m_name", "84:m_bUseDefault",
        "3702:m_stairsPathOffset", "3703:m_startFromRiser", "3703:m_endAtRiser", "3703:m_startSymbolTypeId",
        "160:m_flags", "160:m_useEqualityFormula", "160:m_showLabelGP", "159:m_multiReferenceAnnotationId",
        // A spot coordinate (RvtFileReader.ReadSpotCoordinates): its leader and shoulder, and the text of its type.
        "3657:m_bendOrPosPtOffset@0", "3657:m_bendOrPosPtOffset@1", "3657:m_bendOrPosPtOffset@2",
        "3657:m_bendOffsetOriented@0", "3657:m_bendOffsetOriented@1", "3657:m_horizLeaderLength",
        "3657:m_leader", "3657:m_leaderLine", "3657:m_bendLeader",
        "173:m_seIndNS", "173:m_seIndEW", "173:m_seHorizOffset", "173:m_seTopValue", "173:m_seBotValue",
        "173:m_seIndType", "173:m_seTextLoc", "173:m_seTextOrientation", "173:m_seIncludeElevation",
        "173:m_seVerticalFlip", "173:m_seRotateWithComponent",
        "3928:m_orig@0", "3928:m_orig@1", "3928:m_orig@2", "3928:m_baseVec@0", "3928:m_baseVec@1", "3928:m_baseVec@2",
        "3928:m_upVec@0", "3928:m_upVec@1", "3928:m_upVec@2", "3928:m_flags", "3928:m_attrId", "3928:m_height",
        "3928:m_lineWidth", "3928:m_bNoWrapping", "3931:m_leaderOffsetSheet", "3931:m_textBoxVisibility",
        "625:m_background", "3971:m_bArcLeaders",
        "625:m_bBold", "625:m_bItalic", "625:m_bUnderline",
        "836:m_baseElevation",
        "1861:m_sketchId", "1860:m_bMasking", "1862:m_fillPatternElemId", "1862:m_backgroundPatternElemId",
        "1862:m_background", "1862:m_backgroundPatternColor",
        "621:m_bAnnotationCropActive", "334:m_leftRightTopBottomOffsets@0", "334:m_leftRightTopBottomOffsets@1",
        "334:m_leftRightTopBottomOffsets@2", "334:m_leftRightTopBottomOffsets@3",
        "2247:m_pos@0", "2247:m_pos@1", "2247:m_symbolId", "2248:m_parentId",
        "621:m_dbViewId", "621:m_projMethodType", "4122:m_modelClipBoxId", "2505:m_viewer3dId",
        "2249:m_coarserScale", "1020:m_elevatnAttrId",
        "2251:m_elevationSymbolId", "2251:m_shape", "2251:m_ahAngleDouble", "2251:m_ahFilled",
        "1763:first", "1724:m_masterSymId",
        "4108:m_surfaces", "4108:m_transparency", "4108:m_edges", "4108:m_bShowSurfacePatterns", "4108:m_showHiddenLinesVal",
        // The MEP hidden-line settings of the document (ElementBuilder, RevitFileInfo.MepHiddenLines).
        "2391:m_drawHiddenLine", "2391:m_lineStyleId", "2391:m_insideGap", "2391:m_outsideGap", "2391:m_singleLineGap",
        "2140:m_halftoneBrightness", "2140:m_bApplyHalftone", "2140:m_penNumber",
        "4107:m_hlr", "4107:m_lighting",
        "4103:m_type", "4103:m_backgroundColor", "4103:m_skyColor", "4103:m_groundColor",
        "4110:m_ambientShadows", "4110:m_castShadows", "4106:m_ambientLightIntensity",
        "4106:m_sunlightIntensity", "4106:m_shadowIntensity", "4106:m_sunAndShadowSettingsId",
        "3878:m_dAzimuth", "3878:m_dAltitude", "3878:m_type", "3878:m_idLevel",
        "3878:m_bGroundPlane", "3878:m_bRelativeToView",
        "3878:m_idAnnotation", "3878:m_sunPathSize", "3878:m_startDateTime", "3878:m_endDateTime",
        "3878:m_activeFrame", "3878:m_eSunStudyTimeInterval", "3878:m_sunriseToSunset",
        "108:m_bCustomScaleName", "108:m_strCustomScaleName",
        // The far clipping of a view (ElementBuilder.ApplyViewCrops).
        "108:m_backClipping",
        "3475:m_symbolId", "3475:m_bLeader", "3475:m_bLeaderIsStraight",
        "3475:m_leaderAnchor@0", "3475:m_leaderAnchor@1",
        "3475:m_tagOffset@0", "3475:m_tagOffset@1",
        "3934:m_headLocation@0", "3934:m_headLocation@1", "3934:m_headLocation@2", "3934:m_rotationAngle",
        "3934:m_orientation", "3934:m_isSpatialElementTag",
        "2479:m_bUseRenderAppearance", "2479:m_transparency", "2479:m_smoothness",
        // A viewport of a file with its own layout: where it puts its view on the sheet (BlockParser.ExtractViewport).
        "1990:m_offset@0", "1990:m_offset@1", "1990:m_offset@2", "1990:m_labelOrigin@0", "1990:m_labelOrigin@1", "1990:m_labelOrigin@2",
        "1990:m_labelLength", "1990:m_scale", "1990:m_dbViewId",
        // The energy loads and schedules of a space or building type of a file with its own layout (BlockParser.ExtractHvacSpaceType).
        .. HvacLoadFieldBips.Keys.Select(name => "2136:" + name), "2136:m_idLightingSchedule", "2136:m_idOccupancySchedule", "2136:m_idPowerSchedule",
        "3546:m_sectionHeadFamilyTagId", "3546:m_sectionTailFamilyTagId",
        // A shaft and its host can both name the shaft sketch; its stored user distinguishes them.
        "1966:m_userId",
        .. RoomRuleFieldKeys,
        .. ListFactFieldKeys,
    ];

    /// <summary>The rule inputs above and the type pointers (<see cref="NativeTypePointers"/>).</summary>
    private static readonly HashSet<string> DerivedInputFieldKeys =
        DerivedInputRuleKeys.Concat(NativeTypePointers.Keys).ToHashSet(StringComparer.Ordinal);

    private static readonly HashSet<int> DerivedInputDeclaringClasses = DerivedInputFieldKeys
        .Select(key => int.Parse(key[..key.IndexOf(':')], System.Globalization.CultureInfo.InvariantCulture)).ToHashSet();

    private static string? CaptureFieldKey(TfField f) =>
        CaptureAllFields || (capturingNamedParam && f.Declaring == 715)
            ? FieldKey(f)
            : f.ProductionCaptureKey;

    /// <summary>Every "Declaring:Name" key a production parse keeps, and the bare field names kept from the root.</summary>
    internal static IEnumerable<string> CapturedKeys => DerivedInputFieldKeys.Concat(NativeFieldParameters.Keys);
    internal static HashSet<string> CapturedFieldNames => CapturedFields;

    /// <summary>Whether a "Declaring:Name" field is kept by a production (not RVTIO_ALL_FIELDS) parse.</summary>
    internal static bool IsCapturedInProduction(string key) =>
        NativeFieldParameters.Keys.Contains(key) || DerivedInputFieldKeys.Contains(key);

    private static string FieldKey(TfField f) => f.QualifiedKey;

    /// <summary>Keyed (Declaring:Name) entries of a scratch capture are the only ones merged into the real result.</summary>
    private static void MergeKeyed(NativeParams from, NativeParams into)
    {
        foreach (var (key, value) in from.Fields) if (key.Contains(':')) into.Fields[key] = value;
        if (from.CapturedDoubleFields is { } doubles)
            foreach (var (key, value) in doubles) if (key.Contains(':')) into.DoubleFields[key] = value;
        if (from.CapturedStringFields is { } strings)
            foreach (var (key, value) in strings) if (key.Contains(':')) into.StringFields[key] = value;
    }

    private static readonly HashSet<string> CapturedFields = new()
    {
        // Material: the shading entry (BlockParser.ExtractMaterialFields)
        "m_surfaceBackgroundPatternId", "m_surfaceBackgroundPatternColor", "m_appearanceAssetId", "m_structuralPropertySetId",
        "m_id", "m_famId", "m_assocLevelId", "m_unplacedOwnerId", "m_ownerDBViewId",
        "m_createdPhaseId", "m_demolishedPhaseId",
        "m_masterSymbolId", "m_ownerElemId", "m_scheduleOnlyLevelId", "m_docAccess",
        // InsertableInst / FamilyInstance host topology
        "m_hostId", "m_superInstanceId",
        "m_structType", "m_structUsage",
        // VWall subclass
        "m_WallAttributesId", "m_upToLevelId", "m_wallStructuralUsage",
        "m_wallKeyRef", "m_wallCrossSection",
        // the fields the width of a wall type is read from a wall that has them in the layout the scan expects
        "m_keyRefOffset", "m_analyticalProjectionSurfaceId", "m_analyticalTopPlane", "m_analyticalBottomPlane", "m_contFootingId",
        // CurveElem subclass: stored category + flags
        "m_categoryId", "m_detail", "m_showCenterMark", "m_sketchPlaneId",
        // Floor / Ceiling / Roof / Level type-attribute ids and flags
        "m_floorAttributesId", "m_ceilingAttributesId", "m_roofAttributesId", "m_attrId", "m_buildingPadTypeId",
        // BaseRailing occurrence -> generated symbol and authored railing attributes.
        "m_baseRailingSymbolId", "m_stairsRailingAttrId",
        // BaseRailingSym and BaseRailingAttr, for the Length and the rails of a railing in a scene
        "m_baseRailingAttrVersion", "m_baseRailingId", "m_topRailTypeId", "m_primaryHandRailTypeId", "m_secondaryHandRailTypeId",
        "m_analyzesAs", "m_isBuildingStory",
        // DBView
        "m_dbViewTypeId", "m_defaultTemplateId", "m_partsVisibility", "m_viewerId",
        // Dimension / DBViewPlan / SpotElevation
        "m_styleSymbolId", "m_dimSketchPlaneId", "m_paramId",
        "m_useEqualityFormula", "m_displayElevation",
        "m_underlayOrientation", "m_idUnderlayLevel", "m_idUnderlayTopLevel",
        "m_fixedSketchPlaneId", "m_bUseTrueNorth",
        // Connector / ConnectorDomain fields (ports): Connector.m_nIndex,
        // ConnectorElem.m_index, Connector.m_mode, ConnectorDomainHvac/Piping.m_eDirection,
        // ConnectorElemDomainHvac/Piping.m_eFlowDirection. Distinct names, no known collision
        // with any other captured class.
        "m_nIndex", "m_index", "m_mode", "m_eDirection", "m_eFlowDirection",
        "m_eSystemType", "m_nSection", "m_idSystem",
        // ActiveGeoLocationTrackingElement: the GeoLocation that is the active project location.
        "m_activeGeoLocationId",
    };

    /// <summary>Container fields whose COUNT is captured (into Fields as name+"#").</summary>
    private static readonly HashSet<string> CapturedCountFields = new() { "m_refPnts", "m_controlJoinsSet", "m_sideJoins", "m_midParams", "m_sideAlignments" };

    /// <summary>ElementId containers whose members describe exact instance host topology.</summary>
    private static readonly HashSet<string> CapturedElementIdContainers = new()
    {
        "m_extraHostIds", "m_explicitHostIds",
    };

    /// <summary>f64 schema fields captured into DoubleFields.</summary>
    private static readonly HashSet<string> CapturedDoubleFields = new()
    {
        "m_scale", "m_topRailHeight", "m_approxLength", "m_keyRefOffset",
        // GeoSite (project location symbol): latitude / longitude in radians.
        "m_dLatitude", "m_dLongitude", "m_dTimeZone",
    };

    /// <summary>String schema fields captured into StringFields.</summary>
    private static readonly HashSet<string> CapturedStringFields = new() { "m_viewName", "m_text", "m_placeName" };

    private static readonly Lazy<Dictionary<int, TfClass>> _schemas = new(LoadSchemas);
    // Only for class ids outside the table, which the shipped schemas do not have.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, List<TfField>> _chainCache = new();
    private static ClassTable? s_classTable;
    private static readonly Lazy<int[]?[]> _ancestors = new(BuildAncestors);

    public static Dictionary<int, TfClass> Schemas => _schemas.Value;

    /// <summary>Derives a value from the fields of the table in use once per table: a reader that keeps what it found in a
    /// static would keep the fields of the first file it saw.</summary>
    internal static T OfTable<T>(string key, Func<T> derive)
    {
        var derived = Table.Derived;
        if (derived.TryGetValue(key, out var known)) return (T)known!;
        T value = derive();
        derived[key] = value;
        return value;
    }

    private static Dictionary<int, TfClass> LoadSchemas()
    {
        var result = new Dictionary<int, TfClass>();
        using var s = typeof(TfBlockDeserializer).Assembly
            .GetManifestResourceStream("RvtIO.Resources.r22_schemas.json");
        if (s == null) return result;
        foreach (var c in TfSchemaReader.ReadShipped2022(s).Classes)
            result[c.Id] = new TfClass(c.Name, c.Base == 0 ? null : c.Base,
                [.. c.Fields.Select(f => new TfField(f.Name, f.Type, f.Mods, f.Ref, f.Fixed))]);
        return result;
    }

    /// <summary>The shipped classes in an array indexed by class id, with a slot per class for its field list.</summary>
    /// <remarks>Class ids are small (the 2022 table ends near 4,300), and the readers look classes up by id for every
    /// pointer, item and block they visit. An array answers those without hashing, which matters most in the browser
    /// runtime, where a dictionary lookup costs about three times what it costs natively.</remarks>
    internal sealed class ClassTable
    {
        internal readonly TfClass?[] Classes;
        internal readonly List<TfField>?[] Chains;
        // Whether every class id is an index of the arrays, so an id outside them names no class.
        internal readonly bool Complete = true;
        /// <summary>What a reader derived from the fields of this table, by name: the fields differ between tables, so the answer does too.</summary>
        internal readonly System.Collections.Concurrent.ConcurrentDictionary<string, object?> Derived = new();
        /// <summary>The fields of the classes only the file has, whose numbers lie beyond <see cref="Chains"/>.</summary>
        internal readonly System.Collections.Concurrent.ConcurrentDictionary<int, List<TfField>> FileOnlyChains = new();
        /// <summary>The fixed byte size of a class at a depth of nesting, null for none.</summary>
        internal readonly System.Collections.Concurrent.ConcurrentDictionary<(int Class, int Depth), int?> FixedSizes = new();
        /// <summary>The file this table stands for; null for the shipped Revit 2022 table.</summary>
        internal FileView? View;

        /// <summary>The table of a file: the classes of Revit 2022, whose field chains are those of the file.</summary>
        internal ClassTable(ClassTable shipped, FileView view)
        {
            Classes = shipped.Classes;
            Chains = new List<TfField>?[shipped.Chains.Length];
            Complete = shipped.Complete;
            View = view;
        }

        internal ClassTable(Dictionary<int, TfClass> schemas)
        {
            int max = -1;
            foreach (int id in schemas.Keys)
            {
                if (id < 0) Complete = false;
                else if (id > max) max = id;
            }
            Classes = new TfClass?[max + 1];
            Chains = new List<TfField>?[max + 1];
            foreach (var (id, schema) in schemas)
                if (id >= 0) Classes[id] = schema;
        }
    }

    private static ClassTable Table
    {
        get
        {
            // The ambient file view is read only once a file has asked for one: a read of Revit 2022 files pays one flag test.
            if (Volatile.Read(ref s_viewsUsed) != 0 && s_view.Value is { } view) return view.Table;
            return ShippedTable;
        }
    }

    private static ClassTable ShippedTable
    {
        get
        {
            var table = Volatile.Read(ref s_classTable);
            if (table != null) return table;
            table = new ClassTable(Schemas);
            return Interlocked.CompareExchange(ref s_classTable, table, null) ?? table;
        }
    }

    /// <summary>The shipped class with this id, as <see cref="Schemas"/> holds it.</summary>
    internal static bool TryGetClass(int classId, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out TfClass? schema)
    {
        var table = Table;
        if ((uint)classId < (uint)table.Classes.Length)
        {
            schema = table.Classes[classId];
            return schema != null;
        }
        if (table.View is { } view)
        {
            schema = view.FileOnlyClass(classId);
            return schema != null;
        }
        if (table.Complete)
        {
            schema = null;
            return false;
        }
        return Schemas.TryGetValue(classId, out schema);
    }

    /// <summary>Whether <see cref="Schemas"/> holds a class with this id.</summary>
    internal static bool HasClass(int classId) => TryGetClass(classId, out _);

    /// <summary>Field list for a class in serialization order (root base first). Cached.</summary>
    public static List<TfField>? SerializationFields(int classId)
    {
        var table = Table;
        bool indexed = (uint)classId < (uint)table.Chains.Length;
        if (indexed)
        {
            if (Volatile.Read(ref table.Chains[classId]) is { } cached) return cached;
        }
        else if ((table.View == null ? _chainCache : table.FileOnlyChains).TryGetValue(classId, out var cached)) return cached;
        if (!TryGetClass(classId, out _)) return null;
        if (table.View is { } view)
        {
            // The fields of the class as the file stores them, in its order.
            var own = view.Chain(classId);
            if (own == null) return null;
            if (!indexed) return table.FileOnlyChains.GetOrAdd(classId, own);
            return Interlocked.CompareExchange(ref table.Chains[classId], own, null) ?? own;
        }
        Span<int> chain = stackalloc int[32];
        int? cur = classId;
        int count = 0, fieldCount = 0;
        while (cur is int id && count < chain.Length && TryGetClass(id, out var c))
        {
            chain[count++] = id;
            fieldCount += c.Fields.Count;
            cur = c.Base;
        }
        var fields = new List<TfField>(fieldCount);
        for (int index = count - 1; index >= 0; index--)
        {
            int declaring = chain[index];
            TryGetClass(declaring, out var declared);
            foreach (var field in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(declared!.Fields)) fields.Add(field with { Declaring = declaring });
        }
        return indexed
            ? Interlocked.CompareExchange(ref table.Chains[classId], fields, null) ?? fields
            : _chainCache.GetOrAdd(classId, fields);
    }

    // The contiguous ElementId and flag fields at the end of Element use fixed offsets.
    // Derive both offsets and names from the same schema and capture rules as ReadScalar.
    private sealed record ElementScalarTail(int LeadingPointers, int Start, int End, int Bytes, int OwnerOffset,
        (string Key, int Offset, bool Byte)[] Writes, bool HasPointerPrefix);
    private static readonly Lazy<ElementScalarTail> ElementScalars = new(() =>
    {
        var fields = SerializationFields(37)!;
        int pointers = 0;
        while (pointers < fields.Count && fields[pointers] is
            { Declaring: 37, Type: 14, Mods: 1, ProductionCaptureKey: null }) pointers++;
        int start = fields.Count;
        while (start > 0 && fields[start - 1] is { Declaring: 37, Mods: 0, Cnt: null } field
            && (field.Type == 1 || field is { Type: 14, Ref: 20 })) start--;
        var writes = new List<(string, int, bool)>();
        int offset = 0, ownerOffset = -1;
        for (int i = start; i < fields.Count; i++)
        {
            var field = fields[i];
            bool isByte = field.Type == 1;
            if (!isByte && field.Name == "m_id") ownerOffset = offset;
            if (field.CaptureIntegerByName) writes.Add((field.Name, offset, isByte));
            if (field.ProductionCaptureKey is { } key) writes.Add((key, offset, isByte));
            offset += isByte ? 1 : sizeof(int);
        }
        bool pointerPrefix = start == pointers + 3 && pointers < 100_000
            && fields[pointers] is { Declaring: 37, Name: "m_constrInfo", Type: 14, Mods: 81, Ref: null, Cnt: null }
            && fields[pointers + 1] is { Declaring: 37, Name: "m_cellList", Type: 14, Mods: 1, Ref: null, Cnt: null }
            && fields[pointers + 2] is { Declaring: 37, Name: "m_docAccess", Type: 14, Mods: 0, Ref: null, Cnt: null };
        return new(pointers, start, fields.Count, offset, ownerOffset, writes.ToArray(), pointerPrefix);
    });

    private static void ReadParameterRoot(Cursor cursor, List<TfField> fields, List<(ushort, uint)> queue, NativeParams result)
    {
        // The fixed tail of Element is the layout of Revit 2022: a file with its own layout walks every field.
        if (CaptureAllFields || fields.Count == 0 || fields[0].Declaring != 37 || Table.View != null)
        {
            foreach (var field in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(fields)) ReadField(cursor, field, queue, 0, result);
            return;
        }
        var tail = ElementScalars.Value;
        for (int i = 0; i < tail.LeadingPointers; i++) ReadPtr(cursor, queue);
        for (int i = tail.LeadingPointers; i < tail.Start; i++) ReadField(cursor, fields[i], queue, 0, result);
        int pos = cursor.Pos;
        if (tail.Bytes > cursor.End - pos) throw Fail;
        cursor.Pos += tail.Bytes;
        result.Fields.EnsureCapacity(result.Fields.Count + tail.Writes.Length);
        foreach (var write in tail.Writes)
            result.Fields[write.Key] = write.Byte ? cursor.D[pos + write.Offset] : BitConverter.ToInt32(cursor.D, pos + write.Offset);
        for (int i = tail.End; i < fields.Count; i++) ReadField(cursor, fields[i], queue, 0, result);
    }

    public static bool IsSubclassOf(int classId, int baseClassId)
    {
        if (classId == baseClassId) return true;
        var ancestors = _ancestors.Value;
        return (uint)classId < (uint)ancestors.Length
            && ancestors[classId].AsSpan().Contains(baseClassId);
    }

    private static int[]?[] BuildAncestors()
    {
        var schemas = Schemas;
        var result = new int[]?[schemas.Keys.DefaultIfEmpty(-1).Max() + 1];
        Span<int> chain = stackalloc int[31];
        foreach (var (classId, schema) in schemas)
        {
            int count = 0;
            for (int? parent = schema.Base; parent is int id && count < chain.Length;
                parent = schemas.GetValueOrDefault(id)?.Base)
                chain[count++] = id;
            if (count > 0) result[classId] = chain[..count].ToArray();
        }
        return result;
    }

    private sealed class Cursor
    {
        public byte[] D = [];
        public int Pos, End;
        public ushort RootClassId;
        public bool ExactRoomNameExtraction;
        public bool ExactFamilySymbolNameExtraction;
        public bool ExactFamilyFunctionExtraction;
        /// <summary>The ExtractParams walk of a FamilySymbol root: its int[2] face-tag records are 8 bytes each (as in
        /// the exact function walk), so a symbol with such records no longer loses every field after them.</summary>
        public bool FamilySymbolParamsWalk;
        public bool ExactWallCompleteInputs;
        // The ExtractParams deferred-tail walk: layouts (and, for GNode.m_GInfo, four inline words)
        // that the other readers' scoped contracts do not take.
        public bool TailWalk;
        public bool ExactFamilyCutInputs;
        /// <summary>The inline items read so far that took no bytes: the bytes of the record do not limit their number, and the
        /// schema of the file can declare them nested many times over.</summary>
        public int EmptyItems;
        public bool Take(int n) { if (Pos + n > End) return false; Pos += n; return true; }

        /// <summary>m_baseOrTop of the ColumnAttachment cell being read (its m_dormant follows in the same record); -1 outside.</summary>
        public int AttachBaseOrTop = -1;

        // Wall-join capture context: end index of the pair<int, CDJoinInfo> currently
        // being walked (-1 outside), so m_wallJoinType lands as "wallJoinType@<end>".
        public int JoinEnd = -1;

        // Exact wall control-join capture (ExtractWallEndJoins): when non-null, every
        // EndInfo of CurveDriver.m_controlJoinsSet lands here with its end and join type.
        public List<WallEndJoin>? ControlJoins;

        // Wall location-line capture (SWall tail): when non-null, GLine field values
        // (m_origin/m_dirVec/m_endParams) are collected here.
        public Dictionary<string, double>? WallLineCapture;

        // ExtractParams tail walk: the root deferred queue, the class of the queued object being
        // walked and the queue index of the FamInstCurveDriver's CurveDriver.m_pCrv curve.
        public List<(ushort, uint)>? RootQueue;
        public ushort TailClassId;
        public int CurveDriverCurveQueueIndex = -1;
        public int MullionReferenceQueueIndex = -1;
        public int MullionCurveQueueIndex = -1;
        /// <summary>The nodes (parameter, point, tangent) of the drive curve when it is a GHermiteSpline (flexible curves).</summary>
        public List<double[]>? HermiteNodes;

        // Curve-geometry accumulation (ExtractCurveGeometry only). GStyle from the first
        // GInfo/famElemVisibility; Curves collects each GArc/GLine/GEllipse's geometry.
        public int GStyle = int.MinValue;
        public double Ep0, Ep1, Radius, XLen, YLen;
        public List<(int Kind, double Ep0, double Ep1, double R, double XL, double YL)>? Curves;

        // FamilySymbol / InsertableObj exact cut-loop extraction.
        public List<int>? FamilyCutLoopQueueIndices;
        public List<double[]>? FamilyCutDirections;
        public List<int>? FamilyCutIndices;
        public Dictionary<string, double[]>? FamilyLineCapture;

        // Exact host cut topology. GeomStepList owns phase-specific step arrays;
        // every GeomStep stores the element that authored it in m_pElem.
        public HashSet<int>? CutOutGeomStepQueueIndices;
        public Dictionary<int, uint>? GeomStepOwnerElementIds;
        public Dictionary<int, int>? GeomStepCuttingElementIds;
        public Dictionary<int, int>? GeomStepPairOtherIds;
        public int CurrentGeomStepQueueIndex = -1;
        /// <summary>The current VerticalExtensionOfLayersGStep persists its two m_otherId members as counted containers.</summary>
        public bool CountedOtherIds;
        /// <summary>A JoinEnd step (2256) reads its history tables with the counted layout, like the other steps.</summary>
        public bool CountedHistory;
        /// <summary>A JoinEnd step (2256) persists m_realJoined and m_exposedFaceMap although its reverse history is empty.</summary>
        public bool JoinEndFullTail;
        /// <summary>The block is read by the layout search (a block the exact reading could not decode): the step layouts that
        /// only that search knows apply.</summary>
        public bool LayoutSearch;
        public int CurrentDeferredQueueIndex = -1;
        public ushort CurrentDeferredClassId;
        public bool CurrentJoinEndHasReverseHistory;
        public bool SawJoinEndReverseHistory;
        public bool CurrentTrackedReverseHistoryPresent;
        public int CurrentTrackedReverseHistoryEnd = -1;
        public int CurrentTrackedCurveRecordSize = 20;
        public List<string>? CutTopologyTrace;
        public Dictionary<int, int>? DimensionTextQueue;

        // BasePoint capture: m_transformedPosition is the point in shared coordinates;
        // the deferred GPoint.m_coord is the same marker in project-internal coordinates.
        public double[]? BasePointShared;
        public double[]? BasePointInternal;

        // GeoLocation (project location) capture: the deferred InstanceInfo owns the Trf
        // (row-major 3x3 + origin) of the location and the id of its GeoSite symbol.
        public bool GeoLocationExtraction;
        public double[]? GeoRotation;
        public double[]? GeoOrigin;
        public int? GeoSymbolId;

        // Grid DatumPlane capture. The root m_pSurface queue index identifies the exact
        // authored datum Plane even when its Face queues another Plane later.
        public bool GridDatumExtraction;
        public int GridSurfaceQueueIndex = -1;
        public bool CaptureGridPlane;
        public double[]? GridEnvelope;
        public double[]? GridOrigin;
        public double[]? GridXVector;
        public double[]? GridYVector;

    }

    private sealed class DecodeFail : Exception { }
    // A new object for every throw. The browser runtime adds the frames of a throw to the trace the object already carries,
    // so an object thrown again costs more with every throw: a read that fails tens of thousands of fields spends most of
    // the parameter pass there.
    private static DecodeFail Fail => new();

    // Param-store deferred tags -> record class ids (record schemas drive field order).
    private static readonly Dictionary<int, (char Kind, int RecordClass)> ParamSetTags = new()
    {
        [0xB47] = ('D', 0xB43), [0xB49] = ('I', 0xB45),
        [0xB46] = ('A', 0xB42), [0xB48] = ('E', 0xB44),
    };

    /// <summary>
    /// Extract the element's native parameter stores from a block. blockStart points at
    /// the [eid] field of the block header. Returns null when the walk fails before
    /// reaching the deferred region or the class has no schema.
    /// </summary>
    public static NativeParams? ExtractParams(byte[] d, int blockStart, uint dataSize, ushort classId)
        => ExtractParams(d, blockStart, dataSize, classId, rootOnly: false);

    // The number of named fields of the last full read of each class. The read of a block of the class makes its map of fields
    // that large at once: grown from empty, the map's dictionary was the largest share of what the reads of the blocks allocate.
    // The threads that read blocks share it, and a count another thread wrote only sizes a map.
    private static readonly int[] s_namedFieldsOfClass = new int[ushort.MaxValue + 1];

    private static NativeParams? ExtractParams(byte[] d, int blockStart, uint dataSize, ushort classId, bool rootOnly)
    {
        if (rootOnly) return ExtractParamsCore(d, blockStart, dataSize, classId, rootOnly, 0);
        var res = ExtractParamsCore(d, blockStart, dataSize, classId, rootOnly, s_namedFieldsOfClass[classId]);
        if (res != null) s_namedFieldsOfClass[classId] = res.Fields.Count;
        return res;
    }

    private static NativeParams? ExtractParamsCore(byte[] d, int blockStart, uint dataSize, ushort classId, bool rootOnly, int namedFields)
    {
        var fields = SerializationFields(classId);
        if (fields == null) return null;
        int payloadStart = blockStart + NarrowHeader.FieldsOffset;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (payloadEnd > d.Length || payloadEnd - payloadStart < 6) return null;
        // Footer self-check: last 4 payload bytes == dataSize.
        if (BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize) return null;

        var cur = new Cursor
        {
            D = d,
            Pos = payloadStart,
            End = payloadEnd - 4,
            RootClassId = classId,
            TailWalk = true,
            CutTopologyTrace = CaptureAllFields ? new List<string>() : null, // diagnostic: candidate selection of the history tables
            FamilySymbolParamsWalk = classId == 1829,
        };
        var queue = new List<(ushort Cls, uint Id)>();
        cur.RootQueue = queue;
        var res = new NativeParams();
        if (namedFields > 0) res.Fields.EnsureCapacity(namedFields);
        // A sheet is a drafting view; neither it nor a legend has model graphics of its own.
        bool modelView = classId is 986 or 1005 or 1016, draftingView = classId is 993 or 995 or 1004;
        int breakFaces = -1, breakPlanes = -1;
        int propertyCurve = -1, dimensionLine = -1, linearFormat = -1, alternateLinearFormat = -1;
        int noteRtf = -1, noteLeaderStart = -1, noteLeaderEnd = -1;
        int viewHiddenElements = -1, viewHiddenCategories = -1, viewDisplay = -1, planRange = -1, viewDesignOptions = -1;
        int viewFilterOverrides = -1, viewDrawOrder = -1;
        HashSet<int>? viewFilterSettings = null;
        var parameterFilter = classId == 2892 ? new ParameterFilterReader() : null;
        int contourLabels = -1;
        if (CaptureAllFields)
        {
            diagRootQueue = queue;
            diagQueueOrigins = new List<string>();
        }
        // In the browser AOT build a method that catches an exception goes on in the interpreter from the handler to its end.
        // Each catch of a failed walk therefore sits in a small local function, and this method stays compiled.
        bool ReadRoot()
        {
            try
            {
                if (modelView || draftingView || classId is 1829 or 3070 or 837 or 2335 or 174 or 173 or 3971 or 3927)
                {
                    foreach (var f in fields)
                    {
                        int next = queue.Count;
                        if ((modelView || draftingView)
                            && f is { Declaring: 108, Name: "m_explicitlyHiddenElements", Type: 14, Mods: 80, Ref: 20 })
                            res.ViewHiddenElements = ReadViewIdSet(cur);
                        else
                        {
                            ReadField(cur, f, queue, 0, res);
                        }
                        if (classId == 1829 && f is { Declaring: 1829, Name: "m_refFaces", Type: 14, Mods: 81 }
                            && queue.Count - next == BreakReferenceCount
                            && queue.Skip(next).All(entry => entry.Cls == 1589))
                            breakFaces = next;
                        if (classId == 3070 && f is { Declaring: 3070, Name: "m_curve", Type: 14, Mods: 1 }
                            && queue.Count == next + 1 && queue[next].Cls is 1736 or 1974)
                            propertyCurve = next;
                        if (classId == 837 && f is { Declaring: 838, Name: "m_data" }
                            && next < queue.Count && queue[next].Cls == 840)
                            contourLabels = next;
                        if (classId == 2335 && f is { Declaring: 158, Name: "m_pDimLine", Type: 14, Mods: 2 }
                            && queue.Count == next + 1 && queue[next].Cls == 1736)
                            dimensionLine = next;
                        // a dimension type, or the type of a spot dimension
                        if (classId is 174 or 173 && f is { Declaring: 174, Type: 14, Mods: 2 }
                            && queue.Count == next + 1 && queue[next].Cls == 84)
                        {
                            if (f.Name == "m_oLinFormatOptions") linearFormat = next;
                            if (f.Name == "m_oLinFormatOptionsAlternate") alternateLinearFormat = next;
                        }
                        if (classId is 3971 or 3927 && f is { Declaring: 3928, Name: "m_oSavedRtfData", Type: 14, Mods: 1 }
                            && queue.Count == next + 1 && queue[next].Cls == 3487)
                            noteRtf = next;
                        if (classId == 3971 && f is { Declaring: 3971, Name: "m_leaders", Type: 14, Mods: 81 }
                            && queue.Count > next && queue.Skip(next).All(entry => entry.Cls == 622))
                        {
                            noteLeaderStart = next;
                            noteLeaderEnd = queue.Count;
                        }
                        if ((modelView || draftingView) && queue.Count == next + 1
                            && f is { Declaring: 108, Name: "m_oHiddenElementsViewSettings" } && queue[next].Cls == 2160)
                            viewHiddenElements = next;
                        if (draftingView && queue.Count == next + 1 && queue[next].Cls == 1216
                            && f is { Declaring: 108, Name: "m_pDetailDrawOrderMgr" or "~m_pDetailDrawOrderMgr" })
                            viewDrawOrder = next;
                        if (modelView && queue.Count == next + 1)
                        {
                            if (f is { Declaring: 108, Name: "m_oDesignOptionViewSettings" } && queue[next].Cls == 1083)
                                viewDesignOptions = next;
                            if (f is { Declaring: 108, Name: "m_oFilterOverrides" } && queue[next].Cls == 1886)
                                viewFilterOverrides = next;
                            if (f is { Declaring: 108, Name: "m_pViewDisplayMgr" } && queue[next].Cls == 4107)
                                viewDisplay = next;
                            if (f is { Declaring: 1005, Name: "m_pPlanViewRange2", Type: 14, Mods: 2 }
                                && queue[next].Cls == 2974)
                                planRange = next;
                        }
                        if ((modelView || draftingView)
                            && f is { Declaring: 108, Name: "m_oaDrawFilters", Type: 14, Mods: 81 })
                        {
                            for (int i = next; i < queue.Count; i++)
                                if (queue[i].Cls == 2190)
                                {
                                    viewHiddenCategories = i;
                                    break;
                                }
                        }
                    }
                }
                else
                {
                    ReadParameterRoot(cur, fields, queue, res);
                    // The leaders of a placed annotation symbol are the only leader objects a family instance queues.
                    if (classId == 1794 && queue.FindIndex(entry => entry.Item1 == 622) is >= 0 and int first)
                    {
                        noteLeaderStart = first;
                        noteLeaderEnd = queue.FindIndex(first, entry => entry.Item1 != 622) is >= 0 and int after
                            ? after : queue.Count;
                    }
                }
                return true;
            }
            catch (DecodeFail) { return false; }
        }
        if (!ReadRoot())
        {
            if (CaptureAllFields && Environment.GetEnvironmentVariable("RVTIO_ROOTFAIL") is { } watched
                && watched.Split(',').Contains(BitConverter.ToUInt32(d, blockStart).ToString(System.Globalization.CultureInfo.InvariantCulture)))
                DiagnosticSink.WriteLine($"rootfail eid={BitConverter.ToUInt32(d, blockStart)} cls={classId} at {lastReadField} trail={string.Join(">", readTrail ?? new())}");
            return null;
        }
        if (rootOnly) return res;

        try
        {
            int qi = 0;
            for (; qi < queue.Count; qi++)
            {
                var (cls, _) = queue[qi];
                // A PropertySetElement (an asset of a material) keeps its stores in m_oParamSet: the ParamSet object
                // has no payload of its own, it queues the four stores in the usual order.
                if (cls == 2880 && classId == 3073 && qi == 0)
                {
                    foreach (var paramSetField in SerializationFields(2880) ?? throw Fail)
                        ReadField(cur, paramSetField, queue, 1, new NativeParams());
                    continue;
                }
                if (!ParamSetTags.TryGetValue(cls, out var tag)) break; // geometry tail begins
                uint n = ReadU32(cur);
                if (n > 100_000) return res;
                int possibleRows = Math.Min((int)n, (cur.End - cur.Pos) / (IdBytes + (tag.Kind == 'D' ? 8 : tag.Kind == 'E' ? IdBytes : 4)));
                // These four layouts are fixed in the shipped 2022 schema. Double stores
                // put the value before the ID, while the other stores put the ID first.
                switch (tag.Kind)
                {
                    case 'D':
                        res.Doubles.EnsureAdditionalCapacity(possibleRows);
                        bool idFirst = DoubleRowStartsWithId();
                        for (int i = 0; i < n; i++)
                        {
                            int id = idFirst ? ReadElementId(cur) : 0;
                            double value = ReadF64(cur);
                            res.Doubles.Add((idFirst ? id : ReadElementId(cur), value));
                        }
                        break;
                    case 'I':
                        res.Ints.EnsureAdditionalCapacity(possibleRows);
                        for (int i = 0; i < n; i++) res.Ints.Add((ReadElementId(cur), ReadI32(cur)));
                        break;
                    case 'A':
                        res.Strings.EnsureAdditionalCapacity(possibleRows);
                        for (int i = 0; i < n; i++) res.Strings.Add((ReadElementId(cur), ReadString(cur)));
                        break;
                    case 'E':
                        res.ElementIds.EnsureAdditionalCapacity(possibleRows);
                        for (int i = 0; i < n; i++) res.ElementIds.Add((ReadElementId(cur), ReadElementId(cur)));
                        break;
                }
            }

            res.RootParameterStoresComplete = true;
            for (int index = qi; index < queue.Count; index++)
                if (ParamSetTags.ContainsKey(queue[index].Cls))
                {
                    res.RootParameterStoresComplete = false;
                    break;
                }

            // Walk the remaining deferred objects in queue order for NativeFieldParameters keys
            // (everything with RVTIO_ALL_FIELDS=2). Name-based captures are kept out via a scratch result.
            if (classId != 3524 && (DeferredAllFields || !CaptureAllFields))
            {
                var tail = new NativeParams();
                var walked = CaptureAllFields ? new System.Text.StringBuilder() : null;
                string lastField = "";
                Dictionary<ushort, int>? refOccurrences = null;
                NativeParams? namedScratch = null;
                bool tailDone = false;
                bool WalkTail()
                {
                    try
                    {
                        for (; qi < queue.Count; qi++)
                        {
                            var qf = SerializationFields(queue[qi].Cls);
                            string origin = walked != null && diagQueueOrigins != null && qi < diagQueueOrigins.Count ? diagQueueOrigins[qi] : "";
                            walked?.Append(queue[qi].Cls).Append("<").Append(origin).Append("@").Append(cur.Pos).Append(qf == null ? "!," : ",");
                            if (walked != null && WalkHexClasses.Contains(queue[qi].Cls)) walked.Append("[").Append(Convert.ToHexString(cur.D, cur.Pos, Math.Min(800, cur.End - cur.Pos))).Append("]");
                            if (qf == null) break;
                            if (qi == breakPlanes)
                                res.DetailBreak = ReadBreakReferencePlanes(cur.D.AsSpan(cur.Pos, cur.End - cur.Pos));
                            if (qi == propertyCurve)
                            {
                                res.SitePropertyCurve = ReadSitePropertyCurve(cur, queue[qi].Cls, out var center);
                                res.SitePropertyArcCenter = center;
                                continue;
                            }
                            if (qi == contourLabels)
                            {
                                res.SiteContourLabels = ReadSiteContourLabels(cur, qf, queue);
                                continue;
                            }
                            if (qi == viewDisplay)
                            {
                                if (!TryReadViewDisplayMgr(cur, queue, out _, tail)) throw Fail;
                                continue;
                            }
                            if (qi == viewHiddenElements)
                            {
                                foreach (var field in qf)
                                {
                                    if (field is { Declaring: 2160, Name: "m_hiddenElements", Type: 14, Mods: 80, Ref: 20 })
                                        (res.ViewHiddenElements ??= []).UnionWith(ReadViewIdSet(cur));
                                    else
                                        ReadField(cur, field, queue, 1, null);
                                }
                                continue;
                            }
                            if (qi == viewDrawOrder)
                            {
                                foreach (var field in qf)
                                {
                                    if (field is { Declaring: 1216, Name: "m_aDrawOrder", Type: 14, Mods: 80, Ref: 20 })
                                        res.ViewDrawOrder = ReadViewIdList(cur);
                                    else
                                        ReadField(cur, field, queue, 1, null);
                                }
                                continue;
                            }
                            if (qi == viewDesignOptions)
                            {
                                foreach (var field in qf)
                                {
                                    if (field is { Declaring: 1083, Name: "m_mOverridingOptions2", Type: 14, Mods: 80, Ref: 24 })
                                        res.ViewDesignOptions = ReadViewIdPairs(cur);
                                    else
                                        ReadField(cur, field, queue, 1, null);
                                }
                                continue;
                            }
                            if (qi == viewHiddenCategories)
                            {
                                foreach (var field in qf)
                                {
                                    if (field is { Declaring: 2190, Name: "m_categoryIds", Type: 14, Mods: 80, Ref: 20 })
                                        res.ViewHiddenCategories = ReadViewIdSet(cur);
                                    else
                                        ReadField(cur, field, queue, 1, null);
                                }
                                continue;
                            }
                            if (qi == viewFilterOverrides)
                            {
                                int firstSetting = queue.Count;
                                foreach (var field in qf) ReadField(cur, field, queue, 1, null);
                                for (int i = firstSetting; i < queue.Count; i++)
                                    if (queue[i].Cls == 1877) (viewFilterSettings ??= []).Add(i);
                                continue;
                            }
                            if (viewFilterSettings?.Contains(qi) == true)
                            {
                                if (ReadViewFilterSetting(cur, qf, queue) is { } setting) (res.ViewFilters ??= []).Add(setting);
                                continue;
                            }
                            if (parameterFilter != null)
                            {
                                // The filter takes what it needs; the walk then reads the object as it reads every other one,
                                // so that the element keeps the fields it has without the filter.
                                int start = cur.Pos, queued = queue.Count;
                                parameterFilter.Read(cur, qf, queue, qi);
                                cur.Pos = start;
                                queue.RemoveRange(queued, queue.Count - queued);
                            }
                            if (qi == noteRtf)
                            {
                                res.PlanNoteText = ReadPlanNoteRtf(cur, qf, out bool underlined);
                                res.PlanNoteUnderlined = underlined;
                                continue;
                            }
                            if (qi >= noteLeaderStart && qi < noteLeaderEnd)
                            {
                                if (ReadPlanNoteLeader(cur, qf, queue) is { } leader)
                                    (res.PlanNoteLeaders ??= new()).Add(leader);
                                continue;
                            }
                            if (qi == dimensionLine)
                            {
                                res.DimensionLine = ReadDimensionLine(cur, qf, queue);
                                continue;
                            }
                            if (cur.DimensionTextQueue?.TryGetValue(qi, out int segment) == true)
                            {
                                ReadDimensionBelowText(cur, qf, queue, res, segment);
                                cur.DimensionTextQueue.Remove(qi);
                                continue;
                            }
                            if (qi == alternateLinearFormat)
                            {
                                int start = cur.Pos;
                                foreach (var field in qf) ReadField(cur, field, queue, 1, null);
                                var option = ReadFormatOptionOfFile(cur.D, ref start, cur.Pos);
                                if (start == cur.Pos) res.DimensionAlternateFormat = option;
                                continue;
                            }
                            if (qi == linearFormat)
                            {
                                var format = new NativeParams();
                                foreach (var field in qf) ReadField(cur, field, queue, 1, format);
                                if (format.Fields.TryGetValue("84:m_bUseDefault", out int useDefault))
                                    res.Fields["174:linearFormatUsesDefault"] = useDefault;
                                continue;
                            }
                            if (qi == planRange)
                            {
                                // PlanViewRange2: two five-element arrays of the view's own block. Keeping its
                                // offsets and level ids lets a plan decide which elements below the level it shows.
                                var offsets = new double[5];
                                var levelIds = new int[5];
                                int offsetCount = 0, levelCount = 0;
                                foreach (var sf in qf)
                                {
                                    // Revit 2023 and later name the arrays m_viewDepthPlaneOffsets and m_viewDepthPlaneLevelIds.
                                    if (sf is { Declaring: 2974, Name: "m_offsets" or "~m_viewDepthPlaneOffsets", Type: 7, Mods: 16 })
                                    {
                                        for (int i = 0; i < 5; i++) offsets[offsetCount++] = ReadF64(cur);
                                    }
                                    else if (sf is { Declaring: 2974, Name: "m_levelIds" or "~m_viewDepthPlaneLevelIds", Type: 14, Mods: 16 })
                                    {
                                        for (int i = 0; i < 5; i++) levelIds[levelCount++] = ReadElementId(cur);
                                    }
                                    else ReadField(cur, sf, queue, 1, tail);
                                }
                                if (offsetCount == 5 && levelCount == 5)
                                {
                                    res.PlanViewRangeOffsets = offsets;
                                    res.PlanViewRangeLevelIds = levelIds;
                                }
                                continue;
                            }
                            if (queue[qi].Cls == 715)
                            {
                                var item = namedScratch ??= new NativeParams();
                                capturingNamedParam = true;
                                try { foreach (var sf in qf) ReadField(cur, sf, queue, 1, item); }
                                finally { capturingNamedParam = false; }
                                tail.NamedParams.Add(NamedParamOf(item));
                                ClearNamedParamFields(item);
                                continue;
                            }
                            cur.TailClassId = queue[qi].Cls;
                            // Geometry steps carry persisted history tables: read them with the tracked layouts of the
                            // host cut-topology walk (count / terminated / prefixed, validated against the step tail).
                            cur.CurrentDeferredClassId = queue[qi].Cls;
                            cur.CurrentDeferredQueueIndex = qi;
                            cur.CurrentGeomStepQueueIndex = IsSubclassOf(queue[qi].Cls, 96) ? qi : -1;
                            // The FamInstCurveDriver drive curve, when it is a GLine: origin, direction, end params.
                            bool mullionLine = qi == cur.MullionCurveQueueIndex && queue[qi].Cls == 1736;
                            bool driveLine = (qi == cur.CurveDriverCurveQueueIndex || mullionLine) && queue[qi].Cls == 1736;
                            // the class of that curve is a list fact (CompactFamilyInstanceFacts, getMemberIndexToTagMap); the root queue only,
                            // as for the capture of the line itself
                            if (qi == cur.CurveDriverCurveQueueIndex && ReferenceEquals(queue, cur.RootQueue)) tail.Fields["87:m_pCrv"] = (int)queue[qi].Cls;
                            if (driveLine)
                            {
                                cur.FamilyLineCapture = new Dictionary<string, double[]>();
                                cur.Ep0 = cur.Ep1 = double.NaN;
                            }
                            diagLastOwnerReference = null;
                            int attachedTopBefore = AttachTopBefore(tail, queue[qi].Cls);
                            // The drive curve of a flexible pipe or duct is a GHermiteSpline: keep its nodes.
                            bool driveSpline = qi == cur.CurveDriverCurveQueueIndex && queue[qi].Cls == 2020;
                            if (driveSpline) cur.HermiteNodes = new List<double[]>();
                            int cellsBefore = queue[qi].Cls == 653 ? queue.Count : -1;
                            int nextObject = queue.Count;
                            foreach (var sf in qf)
                            {
                                if (walked != null) lastField = FieldKey(sf) + "/" + sf.Type + "/" + sf.Mods + "/" + sf.Ref;
                                ReadField(cur, sf, queue, 1, tail);
                            }
                            if (breakFaces >= 0 && qi >= breakFaces && qi < breakFaces + BreakReferenceCount)
                            {
                                if (queue.Count != nextObject + 1 || queue[nextObject].Cls != 522
                                    || (qi != breakFaces && nextObject != breakPlanes + qi - breakFaces))
                                {
                                    breakFaces = -1;
                                    breakPlanes = -1;
                                }
                                else if (qi == breakFaces) breakPlanes = nextObject;
                            }
                            if (cellsBefore >= 0 && ReferenceEquals(queue, cur.RootQueue))
                                tail.CellClasses = ReadQueuedClasses(queue, cellsBefore);
                            KeepAnyAttachTop(tail, queue[qi].Cls, attachedTopBefore);
                            if (driveSpline)
                            {
                                for (int node = 0; node < cur.HermiteNodes!.Count; node++)
                                    for (int k = 0; k < 7; k++)
                                        tail.DoubleFields[$"87:m_pCrv.node{node}@{k}"] = cur.HermiteNodes[node][k];
                                tail.DoubleFields["87:m_pCrv.nodes"] = cur.HermiteNodes.Count;
                                cur.HermiteNodes = null;
                            }
                            if (walked != null && diagLastOwnerReference is { } ownerReference)
                                walked.Append("{pe=").Append(ownerReference)
                                    .Append(",id=").Append(tail.Fields.GetValueOrDefault("97:m_id"))
                                    .Append(",v=").Append(tail.Fields.GetValueOrDefault("96:m_version"))
                                    .Append(",f=").Append(tail.Fields.GetValueOrDefault("96:m_flags")).Append("},");
                            // Repeated reference objects in stored order: FamilyInstance.m_refs FamilyLevelRef (column
                            // base, then top) and FamilySymbol.m_refs StructSetbackSymFamRef (framing start, then end).
                            if (ReferenceEquals(queue, cur.RootQueue)) CopyOccurrence(tail, qf, queue[qi].Cls, ref refOccurrences);
                            if (driveLine)
                            {
                                string curveKey = mullionLine ? "2520:m_pCurve" : "87:m_pCrv";
                                if (cur.FamilyLineCapture!.TryGetValue("m_origin", out var lineOrigin)
                                    && cur.FamilyLineCapture.TryGetValue("m_dirVec", out var lineDirection))
                                {
                                    for (int i = 0; i < 3; i++)
                                    {
                                        tail.DoubleFields[curveKey + ".origin@" + i] = lineOrigin[i];
                                        tail.DoubleFields[curveKey + ".dirVec@" + i] = lineDirection[i];
                                    }
                                    tail.DoubleFields[curveKey + ".endParams@0"] = cur.Ep0;
                                    tail.DoubleFields[curveKey + ".endParams@1"] = cur.Ep1;
                                }
                                cur.FamilyLineCapture = null;
                            }
                        }
                        tailDone = qi >= queue.Count;
                        return true;
                    }
                    catch (DecodeFail) { return false; }
                }
                if (!WalkTail())
                {
                    walked?.Append("FAIL@").Append(lastField).Append(" inner=").Append(lastReadField).Append(" trail=").Append(string.Join(">", readTrail ?? new()));
                    if (walked != null && cur.CutTopologyTrace is { Count: > 0 } trace) walked.Append(" cand=").Append(string.Join("|", trace.TakeLast(6)));
                }
                if (walked != null) tail.StringFields["walk:"] = walked.ToString() + " queue=" + queue.Count + " rest=" + (cur.End - cur.Pos);
                res.TailWalkComplete = tailDone;
                if (parameterFilter != null && tailDone) res.ParameterFilter = parameterFilter.Build(queue);
                MergeKeyed(tail, res);
                res.SiteContours = tail.SiteContours;
                if (res.NamedParams.Count == 0) res.NamedParams = tail.NamedParams;
                else res.NamedParams.AddRange(tail.NamedParams);
                if (tail.CellClasses != null) res.CellClasses = tail.CellClasses;
            }

            // SWall (3524): keep walking the deferred tail; the wall's VWallDriver
            // (0xFC8, base CurveDriver) is deferred after GeomStepList/GeomTable/CellList
            // and carries the wall-join records: m_controlJoinsSet queues
            // pair<int endIdx, CDJoinInfo{.., m_wallJoinType}> objects, and VWallDriver
            // itself has m_noJoinAtEnd[2]. A DecodeFail keeps whatever was captured.
            if (classId == 3524)
            {
                bool sawDriver = false, gotLine = false;
                Dictionary<ushort, int>? wallOccurrences = null;
                var walkedWall = CaptureAllFields ? new System.Text.StringBuilder() : null;
                // The wall's own fields were read from its root; the deferred objects below carry fields of the same
                // names (GeomGenerator.m_id of every step, ...) that must not replace them.
                var rootNamedFields = res.Fields.Where(pair => !pair.Key.Contains(':')).ToList();
                var rootNamedDoubles = res.DoubleFields.Where(pair => !pair.Key.Contains(':')).ToList();
                var rootNamedStrings = res.StringFields.Where(pair => !pair.Key.Contains(':')).ToList();
                try
                {
                for (; qi < queue.Count; qi++)
                {
                    var (cls, _) = queue[qi];
                    if (walkedWall != null)
                    {
                        string origin = diagQueueOrigins != null && qi < diagQueueOrigins.Count ? diagQueueOrigins[qi] : "";
                        walkedWall.Append(cls).Append('<').Append(origin).Append('@').Append(cur.Pos).Append(',');
                    }
                    if (cls == 4293) // pair<int, CDJoinInfo>
                    {
                        cur.JoinEnd = ReadI32(cur);
                        var jf = SerializationFields(89) ?? throw Fail;
                        foreach (var sf in jf) ReadField(cur, sf, queue, 1, res);
                        cur.JoinEnd = -1;
                        continue;
                    }
                    if (cls == 4040) sawDriver = true;
                    // First GLine after VWallDriver = the driver's m_pCrv = the wall's
                    // LOCATION LINE (world coords): capture origin/dir/endParams.
                    bool captureLine = sawDriver && !gotLine && cls == 0x6C8;
                    if (captureLine) cur.WallLineCapture = new Dictionary<string, double>();
                    var qf = SerializationFields(cls);
                    if (qf == null) break;
                    // Same geometry-step context as the generic tail walk: the persisted history tables of steps use
                    // the tracked layouts.
                    cur.TailClassId = cls;
                    cur.CurrentDeferredClassId = cls;
                    cur.CurrentDeferredQueueIndex = qi;
                    cur.CurrentGeomStepQueueIndex = IsSubclassOf(cls, 96) ? qi : -1;
                    int attachedTopBefore = AttachTopBefore(res, cls);
                    int wallCellsBefore = cls == 653 ? queue.Count : -1;
                    foreach (var sf in qf) ReadField(cur, sf, queue, 1, res);
                    if (wallCellsBefore >= 0 && ReferenceEquals(queue, cur.RootQueue))
                        res.CellClasses = ReadQueuedClasses(queue, wallCellsBefore);
                    KeepAnyAttachTop(res, cls, attachedTopBefore);
                    CopyOccurrence(res, qf, cls, ref wallOccurrences);
                    if (captureLine)
                    {
                        if (cur.WallLineCapture!.Count >= 8)
                        {
                            gotLine = true;
                            foreach (var kv in cur.WallLineCapture)
                                res.DoubleFields["wallLn_" + kv.Key] = kv.Value;
                        }
                        cur.WallLineCapture = null;
                    }
                }
                }
                catch (DecodeFail)
                {
                    walkedWall?.Append("FAIL@").Append(lastReadField).Append(" trail=").Append(string.Join(">", readTrail ?? new()));
                    throw;
                }
                finally
                {
                    foreach (var (key, value) in rootNamedFields) res.Fields[key] = value;
                    foreach (var (key, value) in rootNamedDoubles) res.DoubleFields[key] = value;
                    foreach (var (key, value) in rootNamedStrings) res.StringFields[key] = value;
                    if (walkedWall != null) res.StringFields["walk:"] = walkedWall + " queue=" + queue.Count + " rest=" + (cur.End - cur.Pos);
                }
            }
        }
        catch (DecodeFail) { /* keep what we have */ }
        if (cur.DimensionTextQueue is { Count: > 0 }) res.DimensionValues = null;
        return res;
    }

    /// <summary>The attachment steps of a column or wall: CutPairGStep (977) is written once per attachment (base and top)
    /// and tells the end by <c>m_isTop</c>; JoinToRoofGStep (2262) does the same by <c>m_baseOrTop</c> (1 = top).</summary>
    private static string? AttachTopKey(ushort cls) => cls switch { 977 => "977:m_isTop", 2262 => "2262:m_baseOrTop", _ => null };

    private static int AttachTopBefore(NativeParams target, ushort cls)
        => AttachTopKey(cls) is { } key ? target.Fields.GetValueOrDefault(key) : 0;

    /// <summary>"Top is Attached" is the field of any such step, not of the last one read.</summary>
    internal static void KeepAnyAttachTop(NativeParams target, ushort cls, int before)
    {
        if (AttachTopKey(cls) is { } key && target.Fields.TryGetValue(key, out int now))
            target.Fields[key] = Math.Max(before, now);
    }

    internal const string RebarCoverKey = "877:cover@";

    /// <summary>A cover parameter has one CoverType only where all of its faces name the same one; -1 otherwise.</summary>
    internal static void KeepRebarCover(NativeParams target, int parameter, int type)
    {
        string key = RebarCoverKey + parameter.ToString(System.Globalization.CultureInfo.InvariantCulture);
        target.Fields[key] = !target.Fields.TryGetValue(key, out int seen) || seen == type ? type : -1;
    }

    /// <summary>Key of the running count of connector calculations in the occurrence table of one walk.</summary>
    private const ushort CalculationCounterKey = ushort.MaxValue;

    /// <summary>Repeated deferred objects keep their stored order under "Class#k:field" keys: FamilyInstance.m_refs
    /// FamilyLevelRef (column base, then top), FamilySymbol.m_refs StructSetbackSymFamRef (framing start, then end) and
    /// MullionSymFamRef (the first one holds the axis of a mullion),
    /// the queued SpacingRuleInst pair of a curtain wall (horizontal, then vertical grid) and the SpacingRule of each grid of its
    /// type (the U line spec, then the V one). The connector calculations (2380,
    /// 2381, 2382, 3556) are also numbered across the classes, as "calc#n:class" and "calc#n:occurrence".</summary>
    private static void CopyOccurrence(NativeParams target, List<TfField> fields, ushort cls, ref Dictionary<ushort, int>? occurrences)
    {
        if (cls is not (1801 or 3795 or 2520 or 369 or 1169 or 3556 or 3558 or 3950 or 2381 or 2382 or 2380 or 771)) return;
        occurrences ??= new();
        int occurrence = occurrences.TryGetValue(cls, out int seen) ? seen : 0;
        occurrences[cls] = occurrence + 1;
        if (cls is 2380 or 2381 or 2382 or 3556)
        {
            // Each connector owns exactly one calculation among its modifiers, and the modifiers of the connectors are
            // queued in connector order: the n-th calculation of any domain belongs to the n-th connector.
            int calculation = occurrences.TryGetValue(CalculationCounterKey, out int calculations) ? calculations : 0;
            occurrences[CalculationCounterKey] = calculation + 1;
            string order = "calc#" + calculation.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":";
            target.Fields[order + "class"] = cls;
            target.Fields[order + "occurrence"] = occurrence;
        }
        string prefix = cls.ToString(System.Globalization.CultureInfo.InvariantCulture) + "#"
            + occurrence.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":";
        foreach (var field in fields)
        {
            string key = FieldKey(field);
            if (target.CapturedDoubleFields?.TryGetValue(key, out double doubleValue) == true) target.DoubleFields[prefix + field.Name] = doubleValue;
            else if (target.Fields.TryGetValue(key, out int intValue)) target.Fields[prefix + field.Name] = intValue;
        }
        if (cls == 771 && target.Fields.Remove("771:m_arrRefs#", out int refCount))
        {
            target.Fields[prefix + "m_arrRefs#"] = refCount;
            for (int i = 0; i < refCount; i++)
                foreach (string part in new[] { "id", "index", "type" })
                    if (target.Fields.Remove($"771:m_arrRefs@{i}:{part}", out int refValue))
                        target.Fields[$"{prefix}m_arrRefs@{i}:{part}"] = refValue;
        }
    }

    private static int[] ReadQueuedClasses(List<(ushort Cls, uint Id)> queue, int start)
    {
        var classes = new int[queue.Count - start];
        for (int i = 0; i < classes.Length; i++)
            classes[i] = queue[start + i].Cls;
        return classes;
    }

    /// <summary>Reads ROOM_NAME only from an owned RoomElem root and its complete four
    /// parameter stores. Geometry after the stores is outside this scope. The dedicated
    /// cursor keeps the RoomBoundingItem correction out of the legacy partial decoder.</summary>
    internal static bool TryExtractExactRoomName(
        byte[] data, int start, uint size, ushort classId, out string? name)
        => TryExtractExactRoomMetadata(data, start, size, classId, out name, out _);

    internal static bool TryExtractExactRoomMetadata(
        byte[] data, int start, uint size, ushort classId, out string? name, out int? phaseId)
        => TryExtractExactRoomMetadata(data, start, size, classId, out name, out phaseId, out _);

    internal static bool TryExtractExactRoomMetadata(
        byte[] data, int start, uint size, ushort classId, out string? name, out int? phaseId, out bool? isLocationless)
        => TryExtractExactRoomMetadata(data, start, size, classId, out name, out phaseId, out isLocationless, out _);

    /// <param name="cachedCircuitId">RoomElem.m_cachedCircuitId: the circuit of the level room plan the room occupies.</param>
    internal static bool TryExtractExactRoomMetadata(
        byte[] data, int start, uint size, ushort classId, out string? name, out int? phaseId, out bool? isLocationless,
        out int? cachedCircuitId)
    {
        name = null;
        phaseId = null;
        isLocationless = null;
        cachedCircuitId = null;
        long end = (long)start + NarrowHeader.MinimumLength + size;
        if (classId != 3471 || start < 0 || size < 4 || end > data.Length
            || start > data.Length - NarrowHeader.MinimumLength
            || BitConverter.ToUInt32(data, start + NarrowHeader.SizeOffset) != size
            || NarrowHeader.ClassTag(data, start) != classId
            || BitConverter.ToUInt32(data, (int)end - 4) != size)
            return false;
        var fields = SerializationFields(classId);
        if (fields == null || fields.Count < 4) return false;
        string[] storeNames = ["m_pParamValueSetDouble", "m_pParamValueSetInt",
            "m_pParamValueSetAString", "m_pParamValueSetElementId"];
        ushort[] storeTags = [2887, 2889, 2886, 2888];
        var cursor = new Cursor
        {
            D = data, Pos = start + NarrowHeader.FieldsOffset, End = (int)end - 4,
            RootClassId = classId, ExactRoomNameExtraction = true,
        };
        var queue = new List<(ushort Cls, uint Id)>();
        var stores = new List<int>();
        var captured = new NativeParams();
        int? roomPhase = null;
        int? roomCircuit = null;
        try
        {
            for (int i = 0; i < fields.Count; i++)
            {
                var field = fields[i];
                int before = queue.Count;
                if (i < 4 && (field.Declaring != 37 || field.Name != storeNames[i]
                    || field.Type != 14 || field.Mods != 1 || field.Ref != null))
                    return false;
                if (field is { Declaring: 3471, Name: "m_phaseId", Type: 14, Mods: 0, Ref: 20 })
                    roomPhase = ReadElementId(cursor);
                // CircuitId is one inline int (the recovered reference of its m_id is not its layout).
                else if (field is { Declaring: 3471, Name: "m_cachedCircuitId", Type: 14, Mods: 0, Ref: 182 }
                    && SchemaIs(182, "CircuitId", false, ("m_id", 4, 0, AnyReference)))
                    roomCircuit = ReadI32(cursor);
                else
                    ReadField(cursor, field, queue, 0, captured);
                if (i < 4 && queue.Count != before)
                {
                    if (queue.Count != before + 1 || queue[^1].Cls != storeTags[i])
                        return false;
                    stores.Add(i);
                }
            }
            if (!captured.Fields.TryGetValue("m_id", out int owner)
                || owner <= 0 || (uint)owner != BitConverter.ToUInt32(data, start))
                return false;
            // The circuit is a field of the walked root and validated by the owner alone; a room without a stored name keeps it.
            cachedCircuitId = roomCircuit;
            int nameCount = 0;
            string? candidate = null;
            foreach (int store in stores)
            {
                uint count = ReadU32(cursor);
                if (count > 100_000) return false;
                for (uint i = 0; i < count; i++)
                {
                    if (store == 0)
                    {
                        // A row of the double store starts with its parameter id in Revit 2027 (the value first before).
                        bool idFirst = DoubleRowStartsWithId();
                        if (idFirst && ReadElementId(cursor) == -1006900) return false;
                        ReadF64(cursor);
                        if (!idFirst && ReadElementId(cursor) == -1006900) return false;
                    }
                    else
                    {
                        int parameterId = ReadElementId(cursor);
                        if (store == 2)
                        {
                            string value = ReadString(cursor);
                            if (parameterId == -1006900) { nameCount++; candidate = value; }
                        }
                        else
                        {
                            if (parameterId == -1006900) return false;
                            // Store 1 holds an int value, store 3 an element id.
                            if (store == 3) ReadElementId(cursor); else ReadI32(cursor);
                        }
                    }
                }
            }
            if (nameCount != 1 || string.IsNullOrEmpty(candidate)) return false;
            name = candidate;
            phaseId = roomPhase;
            if (captured.Fields.TryGetValue("3471:m_bIsLocationless", out int locationless))
                isLocationless = locationless != 0;
            return true;
        }
        catch (DecodeFail) { return false; }
    }

    /// <summary>Read the authored phase order, never a sorted or voted list of IDs.
    /// The complete AllProjectPhases block, including its deferred tail, must decode.</summary>
    internal static bool TryExtractExactProjectPhaseOrder(
        byte[] data, int start, uint size, ushort classId, out int[]? phaseIds)
    {
        phaseIds = null;
        long end = (long)start + NarrowHeader.MinimumLength + size;
        if (classId != 187 || start < 0 || size < 4 || end > data.Length
            || start > data.Length - NarrowHeader.MinimumLength
            || BitConverter.ToUInt32(data, start + NarrowHeader.SizeOffset) != size
            || NarrowHeader.ClassTag(data, start) != classId
            || BitConverter.ToUInt32(data, (int)end - 4) != size)
            return false;
        var fields = SerializationFields(classId);
        if (fields == null) return false;
        var cursor = new Cursor { D = data, Pos = start + NarrowHeader.FieldsOffset, End = (int)end - 4, RootClassId = classId };
        var queue = new List<(ushort Cls, uint Id)>();
        var captured = new NativeParams();
        int[]? candidate = null;
        try
        {
            foreach (var field in fields)
            {
                if (field is { Declaring: 187, Name: "m_phaseIds", Type: 14, Mods: 80, Ref: 20 })
                {
                    uint count = ReadU32(cursor);
                    if (count == 0 || count > 100_000 || count > (cursor.End - cursor.Pos) / 4)
                        return false;
                    candidate = new int[count];
                    for (int i = 0; i < candidate.Length; i++) candidate[i] = ReadElementId(cursor);
                    // Id 0 is a real phase id in older projects (phases 0 and 2).
                    if (candidate.Any(id => id < 0) || candidate.Distinct().Count() != candidate.Length)
                        return false;
                }
                else ReadField(cursor, field, queue, 0, captured);
            }
            if (candidate == null || !captured.Fields.TryGetValue("m_id", out int owner)
                || owner <= 0 || (uint)owner != BitConverter.ToUInt32(data, start))
                return false;
            for (int i = 0; i < queue.Count; i++)
            {
                if (queue.Count > 100_000) return false;
                ReadDeferredObject(cursor, queue[i].Cls, queue);
            }
            if (cursor.Pos != cursor.End) return false;
            phaseIds = candidate;
            return true;
        }
        catch (DecodeFail) { return false; }
    }

    /// <summary>Decodes only an exact class-3681 StairsElement owner block. The complete
    /// schema root must walk successfully, the four named source fields must retain their
    /// schema root must walk successfully, the four named source fields must retain their
    /// r22 declarations, and the serialized Element.m_id must agree with the block
    /// header. Deferred geometry is intentionally outside this occurrence-value scope.</summary>
    internal static bool TryExtractExactStairElementRoot(
        byte[] data, int blockStart, uint dataSize, ushort classId,
        out NativeParams root)
    {
        const ushort stairElementClassId = 3681;
        root = null!;
        if (classId != stairElementClassId
            || blockStart < 0
            || blockStart > data.Length - NarrowHeader.MinimumLength
            || dataSize > int.MaxValue
            || (long)blockStart + NarrowHeader.MinimumLength + dataSize > data.Length
            || BitConverter.ToUInt32(data, blockStart + NarrowHeader.SizeOffset) != dataSize
            || NarrowHeader.ClassWord(data, blockStart) != stairElementClassId
            || !TryGetClass(stairElementClassId, out TfClass? schema)
            || schema.Name != "StairsElement"
            || schema.Base != 37)
            return false;

        List<TfField>? fields = SerializationFields(stairElementClassId);
        if (fields == null
            || !HasExactSchemaField(fields, 37, "m_id", 0x0E, 0, 20)
            || !HasExactSchemaField(
                fields, stairElementClassId, "m_typeId", 0x0E, 0, 20)
            || !HasExactSchemaField(
                fields, stairElementClassId,
                "m_actualNumberOfRisers", 0x04, 0, null)
            || !HasExactSchemaField(
                fields, stairElementClassId,
                "m_actualRiserHeight", 0x07, 0, null)
            || !HasExactSchemaField(
                fields, stairElementClassId,
                "m_actualTreadDepth", 0x07, 0, null))
            return false;

        NativeParams? decoded = ExtractParams(
            data, blockStart, dataSize, stairElementClassId);
        int headerOwnerId = unchecked((int)BitConverter.ToUInt32(data, blockStart));
        if (decoded == null
            || !decoded.Fields.TryGetValue("m_id", out int serializedOwnerId)
            || serializedOwnerId != headerOwnerId
            || !decoded.Fields.ContainsKey("m_typeId")
            || !decoded.Fields.ContainsKey("m_actualNumberOfRisers")
            || !decoded.DoubleFields.ContainsKey("m_actualRiserHeight")
            || !decoded.DoubleFields.ContainsKey("m_actualTreadDepth"))
            return false;

        root = decoded;
        return true;
    }

    /// <summary>Validates the exact class-3742 StairsType root reached by
    /// StairsElement.m_typeId. Only class, framing, a complete schema-root walk and owner
    /// agreement are carried; no type dimensions are consumed by this slice.</summary>
    internal static bool TryExtractExactStairsTypeRoot(
        byte[] data, int blockStart, uint dataSize, ushort classId,
        out NativeParams root)
    {
        const ushort stairsTypeClassId = 3742;
        root = null!;
        if (classId != stairsTypeClassId
            || blockStart < 0
            || blockStart > data.Length - NarrowHeader.MinimumLength
            || dataSize > int.MaxValue
            || (long)blockStart + NarrowHeader.MinimumLength + dataSize > data.Length
            || BitConverter.ToUInt32(data, blockStart + NarrowHeader.SizeOffset) != dataSize
            || NarrowHeader.ClassWord(data, blockStart) != stairsTypeClassId
            || !TryGetClass(stairsTypeClassId, out TfClass? schema)
            || schema.Name != "StairsType"
            || schema.Base != 106)
            return false;

        NativeParams? decoded = ExtractParams(
            data, blockStart, dataSize, stairsTypeClassId);
        int headerOwnerId = unchecked((int)BitConverter.ToUInt32(data, blockStart));
        if (decoded == null
            || !decoded.Fields.TryGetValue("m_id", out int serializedOwnerId)
            || serializedOwnerId != headerOwnerId)
            return false;

        root = decoded;
        return true;
    }

    private const byte OwnDocAccessField = 1, OwnIdField = 2;

    // The Element prefix fields, with each field's role worked out once from its name, so the per-element
    // read compares no strings (a string comparison is a call in the browser build).
    private static (List<TfField> Fields, byte[] Roles)? OwnElementFields() => OfTable<(List<TfField> Fields, byte[] Roles)?>("OwnElementFields", () =>
    {
        var fields = SerializationFields(37);
        if (fields == null || !HasExactSchemaField(fields, 37, "m_id", 14, 0, 20)
            || !HasExactSchemaField(fields, 37, "m_docAccess", 14, 0, null)) return null;
        var roles = new byte[fields.Count];
        for (int i = 0; i < roles.Length; i++)
            roles[i] = fields[i].Name switch { "m_docAccess" => OwnDocAccessField, "m_id" => OwnIdField, _ => 0 };
        return (fields, roles);
    });

    // The identity check never visits deferred objects. Validate their tags as in ReadPtr
    // without building a cursor and a queue. Leave inline GInfo and populated constraint
    // arrays to the general reader, which also handles other schema layouts and diagnostics.
    private static bool MatchesOwnElementPrefix(byte[] data, int pos, int end, ElementScalarTail tail, uint owner)
    {
        for (int i = 0; i <= tail.LeadingPointers; i++)
        {
            if (i == tail.LeadingPointers)
            {
                // Empty or absent constraints, followed by the cell list pointer.
                if (end - pos < sizeof(uint) || BitConverter.ToUInt32(data, pos) is not (0 or uint.MaxValue))
                    return false;
                pos += sizeof(uint);
            }
            if (end - pos < sizeof(uint)) return false;
            uint handle = BitConverter.ToUInt32(data, pos);
            pos += sizeof(uint);
            if (handle == 0) continue;
            if (end - pos < sizeof(ushort)) return false;
            ushort tag = BitConverter.ToUInt16(data, pos);
            pos += sizeof(ushort);
            if (tag == 4 || (tag != 0 && !HasClass(tag))) return false;
        }
        return end - pos >= sizeof(uint) + tail.Bytes && BitConverter.ToUInt32(data, pos) == 1
            && BitConverter.ToInt32(data, pos + sizeof(uint) + tail.OwnerOffset) == owner;
    }

    /// <summary>Own semantic Element class/identity prefix only, not a complete subtype or
    /// geometry graph. Header, size/footer, project document handle and named Element.m_id
    /// must agree. GElement frames cannot supply an Element's semantic class.</summary>
    internal static bool TryExtractOwnElementClass(
        byte[] data, int start, uint size, ushort classId, out int ownerId)
    {
        ownerId = -1;
        long end = (long)start + NarrowHeader.MinimumLength + size;
        if (start < 0 || start > data.Length - NarrowHeader.MinimumLength || size < 4 || size > int.MaxValue
            || end > data.Length || !IsSubclassOf(classId, 37)
            || BitConverter.ToUInt32(data, start + NarrowHeader.SizeOffset) != size
            || NarrowHeader.ClassTag(data, start) != classId
            || BitConverter.ToUInt32(data, (int)end - 4) != size)
            return false;
        uint headerOwner = BitConverter.ToUInt32(data, start);
        var own = OwnElementFields();
        if (headerOwner == 0 && classId != 3065 || headerOwner > int.MaxValue || own == null)
            return false;
        // The fixed tail is the layout of Revit 2022, and ElementScalars holds that of the first table it is asked under.
        var tail = !CaptureAllFields && Table.View == null && ElementScalars.Value is { OwnerOffset: >= 0 } layout ? layout : null;
        if (tail is { HasPointerPrefix: true } && MatchesOwnElementPrefix(data, start + 14, (int)end - 4, tail, headerOwner))
        {
            ownerId = (int)headerOwner;
            return true;
        }
        var (fields, roles) = own.Value;
        var cursor = new Cursor { D = data, Pos = start + NarrowHeader.FieldsOffset, End = (int)end - 4, RootClassId = classId };
        var queue = new List<(ushort, uint)>();
        int namedOwner = -1;
        try
        {
            // Keep the variable-length prefix and document handle on the same cursor.
            // Only the fixed-width fields at the end can be checked in one step.
            int i = 0;
            if (tail != null)
                for (; i < tail.LeadingPointers; i++)
                {
                    ReadPtr(cursor, queue);
                    if (queue.Count > 100_000) return false;
                }
            int limit = tail?.Start ?? fields.Count;
            for (; i < limit; i++)
            {
                if (roles[i] == OwnDocAccessField)
                {
                    // Only the explicit project document handle, not an anonymous or foreign document.
                    if (ReadU32(cursor) != 1) return false;
                }
                else if (roles[i] == OwnIdField) namedOwner = ReadElementId(cursor);
                else ReadField(cursor, fields[i], queue, 0, null);
                if (queue.Count > 100_000) return false;
            }
            if (tail != null)
            {
                if (tail.Bytes > cursor.End - cursor.Pos) return false;
                namedOwner = BitConverter.ToInt32(data, cursor.Pos + tail.OwnerOffset);
            }
            if (namedOwner != headerOwner)
                return false;
            ownerId = namedOwner;
            return true;
        }
        catch (DecodeFail) { return false; }
    }

    internal sealed record StairComponentIds(int OwnerId, int[] RunsAndLandings,
        int[] Supports, int[] RegisteredRailings, int MultistoryUpToLevelId,
        int[]? MultistoryCopyLevelIds = null);

    /// <summary>Own BaseRailing prefix through its named stair host. Later flags,
    /// parameter stores and geometry are outside this host-field scope.</summary>
    internal static bool TryExtractRailingStairHost(byte[] data, int start, uint size,
        ushort classId, out int stairId)
    {
        stairId = -1;
        if (classId != 485 || !TryExtractOwnElementClass(data, start, size, classId, out _)) return false;
        var fields = SerializationFields(485);
        if (fields == null || !HasExactSchemaField(fields, 485, "m_stairsId", 14, 0, 20)) return false;
        var cursor = new Cursor { D = data, Pos = start + NarrowHeader.FieldsOffset, End = checked(start + NarrowHeader.ClassOffset + (int)size), RootClassId = classId };
        // A railing of the legacy format (m_version 1) keeps its stair in m_stairsComponentId and has no m_stairsId (0).
        bool hasComponentField = HasExactSchemaField(fields, 485, "m_stairsComponentId", 14, 0, 20);
        bool idRead = false;
        var queue = new List<(ushort, uint)>();
        try
        {
            foreach (var field in fields)
            {
                if (field.Declaring == 485 && field.Name == "m_stairsId")
                {
                    stairId = ReadElementId(cursor);
                    if (stairId > 0 || !hasComponentField) return true;
                    idRead = true;
                    continue;
                }
                if (idRead && field.Declaring == 485 && field.Name == "m_stairsComponentId")
                {
                    int component = ReadElementId(cursor);
                    if (component > 0) stairId = component;
                    return true;
                }
                ReadField(cursor, field, queue, 0, null);
                if (queue.Count > 100_000) return false;
            }
        }
        // a prefix that ends after m_stairsId keeps the id
        catch (DecodeFail) { return idRead; }
        return false;
    }

    /// <summary>Own StairsElement.m_cellList -> CellList.m_cells -> one
    /// StairsElementGroupHelper. Reads the complete root and FIFO prefix through that
    /// helper, not later unrelated geometry/cells. Native list order is retained but
    /// is NOT claimed to be GetStairsRuns/GetStairsLandings API enumeration order.
    /// When the same cell list owns a MultistoryStairsDataCell, the walk continues to it
    /// for the levels the stair is repeated on, in stored order; a failure there keeps
    /// the helper result without levels.</summary>
    internal static StairComponentIds? ExtractStairComponentIds(
        byte[] data, int start, uint size, ushort classId)
    {
        long end = (long)start + NarrowHeader.MinimumLength + size;
        if (classId != 3681 || start < 0 || size < 4 || start > data.Length - NarrowHeader.MinimumLength
            || end > data.Length || BitConverter.ToUInt32(data, start + NarrowHeader.SizeOffset) != size
            || NarrowHeader.ClassTag(data, start) != classId
            || BitConverter.ToUInt32(data, (int)end - 4) != size
            || !TryGetClass(3681, out var stair) || stair.Name != "StairsElement" || stair.Base != 37
            || !TryGetClass(653, out var cells) || cells.Name != "CellList" || cells.Base != null
            || !TryGetClass(3682, out var helper) || helper.Name != "StairsElementGroupHelper" || helper.Base != 348
            || !TryGetClass(348, out var group) || group.Name != "GroupHelper" || group.Base != 70)
            return null;
        if (!TryExtractOwnElementClass(data, start, size, classId, out _)) return null;
        var fields = SerializationFields(3681);
        var cellFields = SerializationFields(653);
        var helperFields = SerializationFields(3682);
        if (fields == null || cellFields is not { Count: 1 }
            || cellFields[0] is not { Declaring: 653, Name: "m_cells", Type: 14, Mods: 81, Ref: null }
            || helperFields is not { Count: 4 }
            || helperFields[0] is not { Declaring: 348, Name: "m_pElemIdsPairSet", Type: 14, Mods: 1, Ref: null }
            || helperFields[1] is not { Declaring: 348, Name: "m_nextIndex", Type: 4, Mods: 0, Ref: null }
            || helperFields[2] is not { Declaring: 3682, Name: "m_runAndLandings", Type: 14, Mods: 80, Ref: 20 }
            || helperFields[3] is not { Declaring: 3682, Name: "m_supports", Type: 14, Mods: 80, Ref: 20 }
            || !HasExactSchemaField(fields, 37, "m_id", 14, 0, 20)
            || !HasExactSchemaField(fields, 37, "m_cellList", 14, 1, null)
            || !HasExactSchemaField(fields, 3681, "m_runsAndLandings", 14, 80, 20)
            || !HasExactSchemaField(fields, 3681, "m_supports", 14, 80, 20)
            || !HasExactSchemaField(fields, 3681, "m_registeredRailings", 14, 80, 20)
            || !HasExactSchemaField(fields, 3681, "m_multistoryUpToLevelId", 14, 0, 20))
            return null;
        var cursor = new Cursor { D = data, Pos = start + NarrowHeader.FieldsOffset, End = (int)end - 4, RootClassId = classId };
        var queue = new List<(ushort Cls, uint Id)>();
        var root = new NativeParams();
        int cellIndex = -1, helperIndex = -1, dataCellIndex = -1, multistoryLevel = 0;
        int[]? registeredRailings = null;
        StairComponentIds? result = null;
        bool dataCellSchema = TryGetClass(2536, out var dataCell) && dataCell.Name == "MultistoryStairsDataCell"
            && SerializationFields(2536) is { Count: 3 } dataFields
            && dataFields[0] is { Declaring: 2536, Name: "m_levelIdIndexPairSet", Type: 14, Mods: 0, Ref: 90 }
            && dataFields[1] is { Declaring: 2536, Name: "m_instancesUpToLevelId", Type: 14, Mods: 0, Ref: 20 }
            && dataFields[2] is { Declaring: 2536, Name: "m_nextIndex", Type: 4, Mods: 0, Ref: null };
        try
        {
            foreach (var field in fields)
            {
                if (field.Declaring == 3681 && field.Name is "m_runsAndLandings" or "m_supports")
                {
                    // The current layout stores these in the owned helper.
                    // Do not reconcile two potentially different authorities here.
                    if (ReadIds(cursor).Length != 0) return null;
                }
                else if (field.Declaring == 3681 && field.Name == "m_registeredRailings")
                    registeredRailings = ReadIds(cursor);
                else if (field.Declaring == 3681 && field.Name == "m_multistoryUpToLevelId")
                    multistoryLevel = ReadElementId(cursor);
                else
                {
                    int before = queue.Count;
                    ReadField(cursor, field, queue, 0, root);
                    if (field.Declaring == 37 && field.Name == "m_cellList")
                    {
                        if (queue.Count != before + 1 || queue[before].Cls != 653) return null;
                        cellIndex = before;
                    }
                }
            }
            uint headerOwner = BitConverter.ToUInt32(data, start);
            if (cellIndex < 0 || registeredRailings == null
                || !root.Fields.TryGetValue("m_id", out int owner) || owner <= 0 || headerOwner != (uint)owner)
                return null;
            for (int index = 0; index < queue.Count; index++)
            {
                if (queue.Count > 100_000) return result;
                if (index == cellIndex)
                {
                    uint count = ReadU32(cursor);
                    if (count == uint.MaxValue) count = 0;
                    if (count > 100_000 || count * 4L > cursor.End - cursor.Pos) return null;
                    for (uint item = 0; item < count; item++)
                    {
                        int before = queue.Count;
                        ReadPtr(cursor, queue);
                        if (queue.Count == before + 1 && queue[before].Cls == 3682)
                        {
                            if (helperIndex >= 0) return null;
                            helperIndex = before;
                        }
                        else if (queue.Count == before + 1 && queue[before].Cls == 2536)
                            dataCellIndex = helperIndex >= 0 && dataCellIndex < 0 && dataCellSchema ? before : int.MaxValue;
                    }
                    if (helperIndex < 0) return null;
                }
                else if (index == helperIndex)
                {
                    ReadField(cursor, helperFields[0], queue, 1, null);
                    ReadField(cursor, helperFields[1], queue, 1, null);
                    int[] runs = ReadIds(cursor), supports = ReadIds(cursor);
                    result = new(owner, runs, supports, registeredRailings, multistoryLevel);
                    if (dataCellIndex < index || dataCellIndex == int.MaxValue) return result;
                }
                else if (index == dataCellIndex)
                {
                    // Inline pair set: count, then (level id, index) per repeated level.
                    uint count = ReadU32(cursor);
                    if (count == uint.MaxValue) count = 0;
                    if (count > 100_000 || count * 8L + 8 > cursor.End - cursor.Pos) return result;
                    var levels = new int[(int)count];
                    for (int item = 0; item < levels.Length; item++)
                    {
                        levels[item] = ReadElementId(cursor);
                        ReadI32(cursor);
                    }
                    return levels.Any(level => level <= 0) || levels.Distinct().Count() != levels.Length
                        ? result : result! with { MultistoryCopyLevelIds = levels };
                }
                else if (queue[index].Cls is 3678 or 3685 or 677)
                {
                    // Current native StairsCopyGeomGStep / StairsElementRefGStep
                    // before the owned helper. Select the exact counted-history
                    // grammar explicitly, not the generic earliest legacy layout.
                    ushort step = queue[index].Cls;
                    string name = step switch { 3678 => "StairsCopyGeomGStep", 3685 => "StairsElementRefGStep", _ => "CleanPairGStep" };
                    var stepFields = SerializationFields(step);
                    // a file with 8-byte identifiers stores the four history tables with its own records: they are read as fields
                    bool fileHistory = s_view.Value is { IdWidth: 8 };
                    int finish = -1;
                    if (!TryGetClass(step, out var schema) || schema.Name != name
                        || (step == 677 ? schema.Base != 678 : schema.Base != 96 || schema.Fields.Count != 0)
                        || !HasExactCurrentStepFields(step, stepFields)
                        || !fileHistory && !StairGraphLayout.TryCurrentHistoryEnd(data, cursor.Pos, cursor.End, out finish)) return result;
                    if (!fileHistory) cursor.Pos = finish;
                    foreach (var field in stepFields!)
                    {
                        if (!fileHistory && field.Declaring == 97 && field.Name is "m_faceHistTable"
                            or "m_curveHistTableSet" or "m_edgeHistTable" or "m_edgeHistTableReverse") continue;
                        if (!fileHistory && field is { Declaring: 677, Name: "m_affectedEdgesTags", Type: 14, Mods: 80, Ref: null })
                        {
                            if (!StairGraphLayout.TryAffectedTags(data, cursor.Pos, cursor.End, out int tagsEnd, out _)) return result;
                            cursor.Pos = tagsEnd;
                        }
                        else ReadField(cursor, field, queue, 1, null);
                    }
                }
                else ReadDeferredObject(cursor, queue[index].Cls, queue);
            }
        }
        catch (DecodeFail) { return result; }
        return result;

        static int[] ReadIds(Cursor cursor)
        {
            uint count = ReadU32(cursor);
            if (count == uint.MaxValue) count = 0;
            if (count > 100_000 || count * 4L > cursor.End - cursor.Pos) throw Fail;
            var ids = new int[(int)count];
            for (int index = 0; index < ids.Length; index++) ids[index] = ReadElementId(cursor);
            return ids;
        }

        static bool HasExactCurrentStepFields(ushort step, IReadOnlyList<TfField>? fields)
        {
            // fields only the file has (named "~") stand after the 2022 ones in the read; the shape check is of the shared ones
            if (fields != null && fields.Any(f => f.Name.StartsWith("~", StringComparison.Ordinal)))
                fields = fields.Where(f => !f.Name.StartsWith("~", StringComparison.Ordinal)).ToList();
            if (fields == null || fields.Count != (step == 677 ? 16 : 8)
                || fields[0] is not { Declaring: 97, Name: "m_faceHistTable", Type: 14, Mods: 80, Ref: null }
                || fields[1] is not { Declaring: 97, Name: "m_curveHistTableSet", Type: 14, Mods: 80, Ref: null }
                || fields[2] is not { Declaring: 97, Name: "m_edgeHistTable", Type: 14, Mods: 80, Ref: null }
                || fields[3] is not { Declaring: 97, Name: "m_edgeHistTableReverse", Type: 14, Mods: 80, Ref: 102 }
                || fields[4] is not { Declaring: 97, Name: "m_id", Type: 4, Mods: 0, Ref: null }
                || fields[5] is not { Declaring: 96, Name: "m_version", Type: 4, Mods: 0, Ref: null }
                || fields[6] is not { Declaring: 96, Name: "m_flags", Type: 4, Mods: 0, Ref: null }
                || fields[7] is not { Declaring: 96, Name: "m_pElem", Type: 14, Mods: 3, Ref: null }) return false;
            if (step != 677) return true;
            return TryGetClass(678, out var pair) && pair.Name == "PairBaseGStep" && pair.Base == 96
                && fields[8] is { Declaring: 678, Name: "m_otherId", Type: 14, Mods: 0, Ref: 20 }
                && fields[9] is { Declaring: 678, Name: "m_userSet", Type: 1, Mods: 0, Ref: null }
                && fields[10] is { Declaring: 678, Name: "m_allowUserUnjoin", Type: 1, Mods: 0, Ref: null }
                && fields[11] is { Declaring: 678, Name: "m_isAssociatedWithColJoinStep", Type: 1, Mods: 0, Ref: null }
                && fields[12] is { Declaring: 677, Name: "m_affectedEdgesTags", Type: 14, Mods: 80, Ref: null }
                && fields[13] is { Declaring: 677, Name: "m_healingParents", Type: 4, Mods: 80, Ref: null }
                && fields[14] is { Declaring: 677, Name: "m_hasCoincFaces", Type: 1, Mods: 0, Ref: null }
                && fields[15] is { Declaring: 677, Name: "m_doNothing", Type: 1, Mods: 0, Ref: null };
        }
    }

    private static bool HasExactSchemaField(
        IReadOnlyList<TfField> fields, int declaring, string name,
        byte type, byte mods, int? reference)
    {
        bool found = false;
        for (int i = 0; i < fields.Count; i++)
        {
            var field = fields[i];
            if (field.Declaring != declaring || field.Name != name || field.Type != type
                || field.Mods != mods || field.Ref != reference) continue;
            if (found) return false;
            found = true;
        }
        return found;
    }

    /// <summary>Decode the exact named layer vector owned by a CompoundCeilingType.
    /// The HostObjAttr.m_pCompoundStructure queue position is recorded while walking
    /// the root schema; no class-tag or byte-marker search is used. Every deferred
    /// object is then consumed in FIFO order and the complete payload must end exactly
    /// at the footer.</summary>
    internal static bool TryExtractCompoundCeilingLayers(
        byte[] d, int blockStart, uint dataSize, ushort classId,
        out RawCompoundStructureLayer[] layers)
    {
        layers = [];
        return classId == 646 && TryExtractHostTypeLayersCore(d, blockStart, dataSize, classId,
            requireCompleteDeferredGraph: true, out layers, out _, out _, out _);
    }

    /// <summary>Own HostObjAttr/CompoundStructure field records for BasicWallType,
    /// FloorAttributes, CompoundCeilingType, RoofAttributes and BuildingPadType (the last two add nothing to
    /// HostObjAttr, so they read like the first three). The complete root and FIFO prefix through
    /// its own CompoundStructure are decoded. Later deferred geometry/cells are outside
    /// this layer-field scope; no public layer normalization is applied.</summary>
    internal static bool TryExtractHostTypeLayers(
        byte[] d, int blockStart, uint dataSize, ushort classId,
        out RawCompoundStructureLayer[] layers)
        => TryExtractHostTypeLayers(d, blockStart, dataSize, classId, out layers, out _);

    internal static bool TryExtractHostTypeLayers(
        byte[] d, int blockStart, uint dataSize, ushort classId,
        out RawCompoundStructureLayer[] layers, out int? variableLayerIndex)
        => TryExtractHostTypeLayers(d, blockStart, dataSize, classId, out layers, out variableLayerIndex, out _);

    internal static bool TryExtractHostTypeLayers(
        byte[] d, int blockStart, uint dataSize, ushort classId,
        out RawCompoundStructureLayer[] layers, out int? variableLayerIndex, out (int Exterior, int Interior)? shellLayers)
        => TryExtractHostTypeLayers(d, blockStart, dataSize, classId, out layers, out variableLayerIndex,
            out shellLayers, out _);

    /// <summary>As above, also returning the other fields of the type that its parameters show.</summary>
    internal static bool TryExtractHostTypeLayers(
        byte[] d, int blockStart, uint dataSize, ushort classId,
        out RawCompoundStructureLayer[] layers, out int? variableLayerIndex, out (int Exterior, int Interior)? shellLayers,
        out HostTypeFields? typeFields)
        => TryExtractHostTypeLayersCore(d, blockStart, dataSize, classId,
            requireCompleteDeferredGraph: false, out layers, out variableLayerIndex, out shellLayers, out typeFields);

    private static bool TryExtractHostTypeLayersCore(
        byte[] d, int blockStart, uint dataSize, ushort classId,
        bool requireCompleteDeferredGraph, out RawCompoundStructureLayer[] layers, out int? variableLayerIndex,
        out (int Exterior, int Interior)? shellLayers, out HostTypeFields? typeFields)
    {
        const ushort compoundStructureClassId = 737;
        layers = [];
        variableLayerIndex = null;
        shellLayers = null;
        typeFields = null;
        if (classId is not (512 or 1915 or 646 or 3452 or 571)
            || blockStart < 0
            || blockStart > d.Length - 14
            || (long)blockStart + NarrowHeader.MinimumLength + dataSize > d.Length
            || BitConverter.ToUInt32(d, blockStart + NarrowHeader.SizeOffset) != dataSize
            || NarrowHeader.ClassTag(d, blockStart) != classId)
            return false;

        int payloadStart = blockStart + NarrowHeader.FieldsOffset;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + checked((int)dataSize);
        if (payloadEnd - payloadStart < 6
            || BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize)
            return false;

        var rootFields = SerializationFields(classId);
        if (rootFields == null) return false;
        var cur = new Cursor
        {
            D = d,
            Pos = payloadStart,
            End = payloadEnd - 4,
            RootClassId = classId,
        };
        var queue = new List<(ushort Cls, uint Id)>();
        var capture = new NativeParams();
        int compoundPointerCount = 0;
        int compoundQueueIndex = -1;
        try
        {
            foreach (var field in rootFields)
            {
                int queueCount = queue.Count;
                ReadField(cur, field, queue, 0, capture);
                if (field.Declaring != 105
                    || field.Name != "m_pCompoundStructure")
                    continue;

                compoundPointerCount++;
                if (field.Type != 0x0E || field.Mods != 1
                    || queue.Count != queueCount + 1
                    || queue[queueCount].Cls != compoundStructureClassId)
                    return false;
                compoundQueueIndex = queueCount;
            }

            uint headerElementId = BitConverter.ToUInt32(d, blockStart);
            if (compoundPointerCount != 1 || compoundQueueIndex < 0
                || !capture.Fields.TryGetValue("m_id", out int serializedOwnerId)
                || serializedOwnerId <= 0 || unchecked((uint)serializedOwnerId) != headerElementId)
                return false;

            RawCompoundStructureLayer[]? decodedLayers = null;
            int? decodedVariableIndex = null;
            (int Exterior, int Interior)? decodedShellLayers = null;
            HostTypeFields? decodedFields = null;
            for (int queueIndex = 0; queueIndex < queue.Count; queueIndex++)
            {
                var (queuedClass, _) = queue[queueIndex];
                if (queueIndex == compoundQueueIndex)
                {
                    if (queuedClass != compoundStructureClassId
                        || !TryReadNamedCompoundStructure(
                            cur, queue, out decodedLayers, out _, out _, out decodedVariableIndex, out decodedShellLayers,
                            out decodedFields))
                        return false;
                    if (!requireCompleteDeferredGraph && queueIndex + 1 < queue.Count)
                    {
                        layers = decodedLayers!;
                        variableLayerIndex = decodedVariableIndex;
                        shellLayers = decodedShellLayers;
                        typeFields = WithAnalyticalProperties(cur, queue, queueIndex + 1, decodedFields);
                        return true;
                    }
                }
                else
                {
                    ReadDeferredObject(cur, queuedClass, queue);
                }
            }

            if (decodedLayers == null || cur.Pos != cur.End)
                return false;
            layers = decodedLayers;
            variableLayerIndex = decodedVariableIndex;
            shellLayers = decodedShellLayers;
            typeFields = decodedFields;
            return true;
        }
        catch (DecodeFail)
        {
            return false;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    /// <summary>The roughness and absorptance of the AnalyticalPropertiesCell queued after the compound structure; a queue that cannot
    /// be walked to it leaves both unknown.</summary>
    private static HostTypeFields? WithAnalyticalProperties(Cursor cur, List<(ushort Cls, uint Id)> queue, int from, HostTypeFields? fields)
    {
        var cell = SerializationFields(303);
        if (fields is not { } known || cell == null || !HasExactSchemaField(cell, 303, "m_absorptance", 7, 0, null)
            || !HasExactSchemaField(cell, 303, "m_roughness", 4, 0, null)) return fields;
        try
        {
            for (int index = from; index < queue.Count; index++)
            {
                if (queue[index].Cls != 303)
                {
                    ReadDeferredObject(cur, queue[index].Cls, queue);
                    continue;
                }
                double absorptance = double.NaN;
                int roughness = 0;
                foreach (var field in cell)
                {
                    int position = cur.Pos;
                    ReadField(cur, field, queue, 1, null);
                    if (field.Name == "m_absorptance" && cur.Pos - position == 8) absorptance = BitConverter.ToDouble(cur.D, position);
                    if (field.Name == "m_roughness" && cur.Pos - position == 4) roughness = BitConverter.ToInt32(cur.D, position);
                }
                // Revit's roughness runs from 1 (very rough) to 6 (very smooth).
                return double.IsFinite(absorptance) && absorptance is >= 0 and <= 1 && roughness is >= 1 and <= 6
                    ? known with { Absorptance = absorptance, Roughness = roughness } : fields;
            }
        }
        catch (DecodeFail) { }
        catch (OverflowException) { }
        return fields;
    }

    internal static string? ExtractHostTypeOwnName(byte[] data, int start, uint size, ushort classId)
        => classId is 512 or 1915 or 646 or 3452 or 571 && HasExactOwnElementRoot(data, start, size, classId)
            ? ExtractOwnSymbolInfoName(data, start, size, classId) : null;

    private static bool TryReadNamedCompoundStructure(
        Cursor cur, List<(ushort Cls, uint Id)> queue,
        out RawCompoundStructureLayer[]? layers)
        => TryReadNamedCompoundStructure(cur, queue, out layers, out _);

    private static bool TryReadNamedCompoundStructure(
        Cursor cur, List<(ushort Cls, uint Id)> queue,
        out RawCompoundStructureLayer[]? layers, out int verticalQueueIndex)
        => TryReadNamedCompoundStructure(cur, queue, out layers, out verticalQueueIndex, out _);

    private static bool TryReadNamedCompoundStructure(
        Cursor cur, List<(ushort Cls, uint Id)> queue,
        out RawCompoundStructureLayer[]? layers, out int verticalQueueIndex,
        out bool? verticalStructureIsNull, bool allowNullLayerContainer = false)
        => TryReadNamedCompoundStructure(cur, queue, out layers, out verticalQueueIndex,
            out verticalStructureIsNull, out _, allowNullLayerContainer);

    private static bool TryReadNamedCompoundStructure(
        Cursor cur, List<(ushort Cls, uint Id)> queue,
        out RawCompoundStructureLayer[]? layers, out int verticalQueueIndex,
        out bool? verticalStructureIsNull, out int? variableLayerIndex, bool allowNullLayerContainer = false)
        => TryReadNamedCompoundStructure(cur, queue, out layers, out verticalQueueIndex,
            out verticalStructureIsNull, out variableLayerIndex, out _, out _, allowNullLayerContainer);

    private static bool TryReadNamedCompoundStructure(
        Cursor cur, List<(ushort Cls, uint Id)> queue,
        out RawCompoundStructureLayer[]? layers, out int verticalQueueIndex,
        out bool? verticalStructureIsNull, out int? variableLayerIndex, out (int Exterior, int Interior)? shellLayers,
        out HostTypeFields? typeFields, bool allowNullLayerContainer = false)
    {
        layers = null;
        variableLayerIndex = null;
        shellLayers = null;
        typeFields = null;
        verticalQueueIndex = -1;
        verticalStructureIsNull = null;
        var fields = SerializationFields(737);
        var layerFields = SerializationFields(738);
        int layerSize;
        if (fields == null || layerFields == null
            || (layerSize = CompoundLayerSize(layerFields)) == 0)
            return false;

        int namedLayerFieldCount = 0;
        int verticalFieldCount = 0;
        int variableFieldCount = 0;
        int variableIndex = -1;
        int exteriorCount = -1, interiorCount = -1;
        int? coarsePatternId = null, coarseColor = null, endCap = null, openingWrapping = null, structuralIndex = null;
        foreach (var field in fields)
        {
            if (field.Declaring != 737 || field.Name != "m_layers")
            {
                int before = queue.Count;
                int position = cur.Pos;
                ReadField(cur, field, queue, 1, null);
                if (field is { Declaring: 737, Name: "m_coarseScaleFillPatternElemId", Type: 0x0E, Mods: 0, Ref: 20 }
                    && cur.Pos - position == IdWidthOfFile)
                    coarsePatternId = ReadIdAt(cur.D, position);
                if (field is { Declaring: 737, Name: "m_coarseScaleFillColor", Type: 5, Mods: 0, Ref: null }
                    && cur.Pos - position == 4)
                    coarseColor = BitConverter.ToInt32(cur.D, position);
                if (field.Declaring == 737 && field.Name == "m_variableLayerIdx")
                {
                    variableFieldCount++;
                    if (field.Type == 0x04 && field.Mods == 0 && field.Ref == null)
                        variableIndex = BitConverter.ToInt32(cur.D, position);
                }
                if (field is { Declaring: 737, Type: 4, Mods: 0, Ref: null })
                {
                    if (field.Name == "m_numShellLayersExt") exteriorCount = BitConverter.ToInt32(cur.D, position);
                    if (field.Name == "m_numShellLayersInt") interiorCount = BitConverter.ToInt32(cur.D, position);
                    if (field.Name == "m_endCap" && cur.Pos - position == 4) endCap = BitConverter.ToInt32(cur.D, position);
                    if (field.Name == "m_openingWrapping" && cur.Pos - position == 4) openingWrapping = BitConverter.ToInt32(cur.D, position);
                    if (field.Name == "m_structuralMaterialLayerIndex" && cur.Pos - position == 4) structuralIndex = BitConverter.ToInt32(cur.D, position);
                }
                // Preserve the existing layer/vertical-region reader's queue-index contract.
                if (field.Declaring == 737 && field.Name == "m_oVertRegStructure"
                    && field.Type == 0x0E && field.Mods == 1
                    && queue.Count == before + 1 && queue[before].Cls == 4099)
                    verticalQueueIndex = before;
                if (field.Declaring == 737 && field.Name == "m_oVertRegStructure")
                {
                    verticalFieldCount++;
                    if (verticalFieldCount == 1 && field.Type == 0x0E && field.Mods == 1 && field.Ref == null)
                    {
                        verticalStructureIsNull = BitConverter.ToUInt32(cur.D, position) == 0;
                    }
                    else verticalStructureIsNull = null;
                }
                continue;
            }

            namedLayerFieldCount++;
            if (field.Type != 0x0E || field.Mods != 0x50
                || namedLayerFieldCount != 1)
                return false;
            uint count = ReadU32(cur);
            if (count == uint.MaxValue && allowNullLayerContainer) count = 0;
            if (count > int.MaxValue
                || (long)count * layerSize > cur.End - cur.Pos)
                return false;

            var decoded = new RawCompoundStructureLayer[checked((int)count)];
            for (int index = 0; index < decoded.Length; index++)
            {
                if (cur.Pos + layerSize > cur.End) throw Fail;
                long widthBits = 0;
                int function = 0, embeddingType = 0, materialId = 0, profileId = 0, layerId = 0;
                byte capFlag = 0;
                // The fields of a layer in the order of the file; the guard has checked that each one has a fixed width.
                foreach (var layerField in layerFields)
                {
                    switch (layerField.Name)
                    {
                        case "m_layerWidth": widthBits = BitConverter.ToInt64(cur.D, cur.Pos); cur.Pos += 8; break;
                        case "m_layerFunction": function = ReadI32(cur); break;
                        case "m_embeddingType": embeddingType = ReadI32(cur); break;
                        case "m_materialId": materialId = ReadElementId(cur); break;
                        case "m_profileId": profileId = ReadElementId(cur); break;
                        case "m_layerId": layerId = ReadI32(cur); break;
                        case "m_layerCapFlag": capFlag = cur.D[cur.Pos++]; break;
                        default: cur.Pos += FixedFieldSize(layerField, 0)!.Value; break;
                    }
                }
                decoded[index] = new RawCompoundStructureLayer(
                    widthBits, function, embeddingType, materialId,
                    profileId, layerId, capFlag);
            }
            layers = decoded;
        }
        if (namedLayerFieldCount != 1 || layers == null) return false;
        if (variableFieldCount == 1 && variableIndex >= 0 && variableIndex < layers.Length)
            variableLayerIndex = variableIndex;
        if (exteriorCount >= 0 && interiorCount >= 0 && (long)exteriorCount + interiorCount < layers.Length)
            shellLayers = (exteriorCount, interiorCount);
        if (coarsePatternId is int patternId && coarseColor is int color)
            typeFields = new(patternId, color, endCap, openingWrapping, structuralIndex);
        return true;
    }

    // The byte size of a compound layer record, 0 unless its fields are the seven the reader knows, each once, with only fixed-width
    // fields of the file besides (the file stores them in its own order).
    private static int CompoundLayerSize(List<TfField> layerFields)
    {
        int known = 0, size = 0;
        foreach (var field in layerFields)
        {
            int bit = CompoundLayerFieldBit(field);
            if (bit == 0 ? !field.Name.StartsWith("~", StringComparison.Ordinal) : (known & bit) != 0) return 0;
            known |= bit;
            if (FixedFieldSize(field, 0) is not int bytes || !AddFixedSize(ref size, bytes)) return 0;
            // The file may declare the material or the profile as another class; the reader takes an identifier there.
            if (bit is 8 or 16 && bytes != IdBytes) return 0;
        }
        return known == 127 ? size : 0;
    }

    private static int CompoundLayerFieldBit(TfField f) => f.Declaring != 738 || f.Mods != 0 || f.Wide ? 0 : f.Name switch
    {
        "m_layerWidth" when f.Type == 0x07 => 1,
        "m_layerFunction" when f.Type == 0x04 => 2,
        "m_embeddingType" when f.Type == 0x04 => 4,
        "m_materialId" when f.Type == 0x0E && f.Ref == 20 => 8,
        "m_profileId" when f.Type == 0x0E && f.Ref == 20 => 16,
        "m_layerId" when f.Type == 0x04 => 32,
        "m_layerCapFlag" when f.Type == 0x01 => 64,
        _ => 0,
    };

    /// <summary>Read the grid reached by the own HostObjAttr -> CompoundStructure ->
    /// m_oVertRegStructure pointer chain. Full FIFO/footer validation is mandatory;
    /// this does not classify homogeneity or compute API layer widths. Not yet consumed
    /// by RvtFileReader/ElementBuilder/IfcExporter.</summary>
    internal static bool TryExtractHostTypeVerticalRegions(
        byte[] data, int start, uint size, ushort classId,
        out RawHostVerticalRegions regions)
    {
        regions = null!;
        // Reuse the existing exact root/frame/owner/layer-prefix checks. A separate
        // complete walk avoids changing the established ceiling Finish contract.
        if (!TryExtractHostTypeLayers(data, start, size, classId, out var ownLayers)
            || !HasExactSchemaField(SerializationFields(737)!, 737,
                "m_oVertRegStructure", 0x0E, 1, null)
            || !HasVerticalRegionSchemas()) return false;
        var cur = new Cursor
        {
            D = data, Pos = start + NarrowHeader.FieldsOffset, End = start + NarrowHeader.ClassOffset + checked((int)size),
            RootClassId = classId,
        };
        var queue = new List<(ushort Cls, uint Id)>();
        int compoundIndex = -1, verticalIndex = -1;
        RawHostVerticalRegions? decoded = null;
        try
        {
            foreach (var field in SerializationFields(classId)!)
            {
                int before = queue.Count;
                ReadField(cur, field, queue, 0, null);
                if (field.Declaring == 105 && field.Name == "m_pCompoundStructure")
                {
                    if (compoundIndex >= 0 || queue.Count != before + 1
                        || queue[before].Cls != 737) return false;
                    compoundIndex = before;
                }
            }
            for (int index = 0; index < queue.Count; index++)
            {
                ushort cls = queue[index].Cls;
                cur.CurrentDeferredClassId = cls;
                cur.CurrentDeferredQueueIndex = index;
                cur.CurrentGeomStepQueueIndex = IsSubclassOf(cls, 96) ? index : -1;
                if (index == compoundIndex)
                {
                    if (!TryReadNamedCompoundStructure(cur, queue, out var layers, out verticalIndex)
                        || verticalIndex < 0 || !ownLayers.SequenceEqual(layers!)) return false;
                }
                else if (index == verticalIndex)
                {
                    if (cls != 4099 || decoded != null) return false;
                    decoded = ReadNamedVerticalRegions(cur, queue);
                }
                else ReadDeferredObject(cur, cls, queue);
            }
            if (decoded == null || cur.Pos != cur.End) return false;
            regions = decoded;
            return true;
        }
        catch (DecodeFail) { return false; }
        catch (OverflowException) { return false; }
    }

    private static bool HasVerticalRegionSchemas()
    {
        bool Matches(int cls, string name, params (string Name, byte Type, byte Mods, int? Ref)[] expected)
        {
            var fields = SerializationFields(cls);
            return TryGetClass(cls, out var schema) && schema.Name == name
                && fields != null && fields.Count == expected.Length
                && fields.Select((field, index) => field.Declaring == cls
                    && field.Name == expected[index].Name && field.Type == expected[index].Type
                    && field.Mods == expected[index].Mods && field.Ref == expected[index].Ref).All(value => value);
        }
        return Matches(4099, "VerticalRegionsStructure",
                ("m_extendableRegionIdsTop", 4, 80, null),
                ("m_extendableRegionIdsBottom", 4, 80, null),
                ("m_regionToLayerMap", 14, 80, 221), ("m_grid", 14, 0, 3394),
                ("m_sampleHeight", 7, 0, null), ("m_cutOffHeight", 7, 0, null),
                ("m_bPreviewDimsAreValid", 1, 0, null),
                ("m_wallSweeps", 14, 80, null), ("m_reveals", 14, 80, 4100))
            && Matches(221, "std::pair< int, int >", ("first", 4, 0, null), ("second", 4, 0, 221))
            && Matches(3394, "RectangularGrid", ("m_segments", 14, 80, 2118),
                ("m_regions", 14, 80, 3388), ("m_tol", 7, 0, null))
            && Matches(2118, "GridSegment", ("m_coordinate", 7, 0, null),
                ("m_id", 4, 0, null), ("m_orientation", 4, 0, null), ("m_regionId", 4, 16, null))
            && SerializationFields(2118)!.Single(field => field.Name == "m_regionId").Cnt == 2
            && Matches(3388, "RectGridRegion", ("m_id", 4, 0, null), ("m_segmentIds", 4, 80, null));
    }

    private static RawHostVerticalRegions ReadNamedVerticalRegions(
        Cursor cur, List<(ushort Cls, uint Id)> queue)
    {
        int[] top = [], bottom = [];
        RawRegionLayerPair[] map = [];
        RawGridSegment[] segments = [];
        RawGridRegion[] regions = [];
        double tolerance = 0, sampleHeight = 0, cutOffHeight = 0;
        byte preview = 0;
        foreach (var field in SerializationFields(4099)!)
        {
            switch (field.Name)
            {
                case "m_extendableRegionIdsTop": top = IntArray(); break;
                case "m_extendableRegionIdsBottom": bottom = IntArray(); break;
                case "m_regionToLayerMap":
                    map = new RawRegionLayerPair[Count(8)];
                    for (int i = 0; i < map.Length; i++) map[i] = new(ReadI32(cur), ReadI32(cur));
                    break;
                case "m_grid":
                    foreach (var gridField in SerializationFields(3394)!)
                    {
                        switch (gridField.Name)
                        {
                            case "m_segments":
                                segments = new RawGridSegment[Count(24)];
                                for (int i = 0; i < segments.Length; i++)
                                    segments[i] = new(Finite(), ReadI32(cur), ReadI32(cur), ReadI32(cur), ReadI32(cur));
                                break;
                            case "m_regions":
                                regions = new RawGridRegion[Count(8)];
                                for (int i = 0; i < regions.Length; i++) regions[i] = new(ReadI32(cur), IntArray());
                                break;
                            case "m_tol": tolerance = Finite(); if (tolerance < 0) throw Fail; break;
                        }
                    }
                    break;
                case "m_sampleHeight": sampleHeight = Finite(); break;
                case "m_cutOffHeight": cutOffHeight = Finite(); break;
                case "m_bPreviewDimsAreValid":
                    if (cur.Pos >= cur.End) throw Fail;
                    preview = cur.D[cur.Pos++];
                    if (preview > 1) throw Fail;
                    break;
                default: ReadField(cur, field, queue, 1, null); break;
            }
        }
        return new(top, bottom, map, segments, regions, tolerance, sampleHeight, cutOffHeight, preview);

        int Count(int minimumRecordSize)
        {
            uint count = ReadU32(cur);
            if (count == uint.MaxValue) return 0;
            if (count > 100_000 || count * (long)minimumRecordSize > cur.End - cur.Pos) throw Fail;
            return (int)count;
        }
        int[] IntArray()
        {
            var values = new int[Count(4)];
            for (int i = 0; i < values.Length; i++) values[i] = ReadI32(cur);
            return values;
        }
        double Finite()
        {
            double value = ReadF64(cur);
            if (!double.IsFinite(value)) throw Fail;
            return value;
        }
    }

    private static void ReadDeferredObject(
        Cursor cur, ushort queuedClass, List<(ushort Cls, uint Id)> queue)
    {
        if (queuedClass == 737)
        {
            if (!TryReadNamedCompoundStructure(cur, queue, out _)) throw Fail;
            return;
        }
        if (ParamSetTags.TryGetValue(queuedClass, out var parameterStore))
        {
            uint count = ReadU32(cur);
            if (count > 100_000) throw Fail;
            if (!CaptureAllFields)
            {
                SkipParameterStoreRows(cur, parameterStore.Kind, count);
                return;
            }
            var recordFields = SerializationFields(parameterStore.RecordClass)
                ?? throw Fail;
            for (uint index = 0; index < count; index++)
                foreach (var recordField in recordFields)
                    ReadField(cur, recordField, queue, 1, null);
            return;
        }

        var fields = SerializationFields(queuedClass) ?? throw Fail;
        foreach (var field in fields)
            ReadField(cur, field, queue, 1, null);
    }

    /// <summary>Whether a row of the double parameter store starts with its parameter id: it does in the file view of a release that stores
    /// ParamValueDouble that way (Revit 2022 stores the value first).</summary>
    private static bool DoubleRowStartsWithId()
    {
        if (!FileViewActive || SerializationFields(0xB43) is not { } fields) return false;
        foreach (var field in fields)
        {
            string name = field.Name.TrimStart('~');
            if (name == "m_paramId") return true;
            if (name == "m_value") return false;
        }
        return false;
    }

    // Same four layouts as ExtractParams. These callers only need the deferred queue position.
    private static void SkipParameterStoreRows(Cursor c, char kind, uint count)
    {
        if (kind == 'A')
        {
            for (uint index = 0; index < count; index++)
            {
                ReadElementId(c);
                uint length = ReadU32(c);
                if (length > 10_000 || length * 2 > c.End - c.Pos) throw Fail;
                c.Pos += (int)length * 2;
            }
            return;
        }
        // A row is the parameter id, then a double, an int or another id.
        int idBytes = IdBytes;
        long bytes = (long)count * (idBytes + (kind == 'D' ? 8 : kind == 'E' ? idBytes : 4));
        if (bytes > c.End - c.Pos) throw Fail;
        c.Pos += (int)bytes;
    }

    /// <summary>Diagnostic-only: full deferred-queue trace of an owner block.
    /// Walks the owner's root schema fields (queuing every owned/polymorphic
    /// pointer), then resumes the FIFO, generically decoding every queued item via
    /// <see cref="ReadDeferredObject"/> (which itself queues that item's own nested
    /// pointers), until the queue is exhausted or a DecodeFail stops the walk. Returns the
    /// full ordered list of (classId, handle) pairs actually queued.
    /// Not used by production decode paths.</summary>
    internal static List<(ushort Cls, uint Id)> TraceQueue(
        byte[] d, int blockStart, uint dataSize, ushort classId)
    {
        var rootFields = SerializationFields(classId) ?? throw Fail;
        int payloadStart = blockStart + NarrowHeader.FieldsOffset;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        var cur = new Cursor { D = d, Pos = payloadStart, End = payloadEnd - 4, RootClassId = classId };
        var queue = new List<(ushort Cls, uint Id)>();
        try
        {
            foreach (var f in rootFields) ReadField(cur, f, queue, 0, null);
            for (int qi = 0; qi < queue.Count; qi++)
                ReadDeferredObject(cur, queue[qi].Cls, queue);
        }
        catch (DecodeFail) { /* keep whatever was captured */ }
        return queue;
    }

    /// <summary>Record for one Connector-family object reached through an
    /// owner's FamilyInstance.m_pConnectorManager / RbsCurve.m_pConnectorManager chain.
    /// <see cref="Index"/> is Connector.m_nIndex or ConnectorElem.m_index
    /// (whichever the resolved class declares). <see cref="FlowDirection"/> is read off
    /// whichever reachable object actually carries m_eDirection/m_eFlowDirection: either the
    /// FamilyConnector(1775)-subclass's own m_pDomain (ConnectorDomainHvac/Piping), or, for plumbing-fixture
    /// connectors that serialize as the PLAIN Connector(771) base with no m_pDomain field at all,
    /// one of the per-connector m_modifiers entries (MEPFamilyConnectorCalculationHvac/Piping).
    /// Both paths funnel into the same capture bucket since the field names are shared.</summary>
    internal sealed record ConnectorRecord(
        ushort ConnectorClassId, uint Handle, int? Index, int? Mode, int? FlowDirection);

    /// <summary>Decodes the exact ConnectorManager.m_connPtrArray population reached through
    /// a single owner block's m_pConnectorManager pointer.
    /// Walks the owner's OWN root schema fields to find and queue m_pConnectorManager, then
    /// resumes the deferred FIFO: every other queued item is consumed generically
    /// (<see cref="ReadDeferredObject"/>) to keep cursor alignment; the connector manager's
    /// own fields, each connector's own fields (m_nIndex/m_mode, m_pDomain, every m_modifiers entry)
    /// and each such auxiliary object's fields are walked directly into the SAME per-connector
    /// capture bucket, so m_eDirection/m_eFlowDirection lands regardless of which specific object
    /// carries it. Returns null when the owner has no schema, its footer doesn't validate, or
    /// m_pConnectorManager never resolves to a non-null connector manager (no connectors on
    /// this element). A <see cref="DecodeFail"/> mid-walk stops the walk and returns whatever
    /// was captured so far (same discipline as ExtractParams).</summary>
    internal static List<ConnectorRecord>? TryExtractConnectors(
        byte[] d, int blockStart, uint dataSize, ushort classId,
        List<NativeParams>? rawCapturesOut = null)
    {
        var rootFields = SerializationFields(classId);
        if (rootFields == null) return null;
        int payloadStart = blockStart + NarrowHeader.FieldsOffset;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (payloadEnd > d.Length || payloadEnd - payloadStart < 6) return null;
        if (BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize) return null;

        var cur = new Cursor { D = d, Pos = payloadStart, End = payloadEnd - 4, RootClassId = classId };
        var queue = new List<(ushort Cls, uint Id)>();
        int connectorManagerQueueIndex = -1;
        try
        {
            foreach (var f in rootFields)
            {
                int before = queue.Count;
                ReadField(cur, f, queue, 0, null);
                if (f.Name == "m_pConnectorManager" && queue.Count == before + 1)
                    connectorManagerQueueIndex = before;
            }
        }
        catch (DecodeFail) { return null; }
        if (connectorManagerQueueIndex < 0) return null;

        var connectorQueueIndices = new HashSet<int>();
        var auxQueueIndexToResultIndex = new Dictionary<int, int>();
        var connectorClassIds = new List<ushort>();
        var connectorHandles = new List<uint>();
        var resultCaptures = new List<NativeParams>();
        try
        {
            for (int qi = 0; qi < queue.Count; qi++)
            {
                var (cls, id) = queue[qi];
                if (qi == connectorManagerQueueIndex)
                {
                    var cmFields = SerializationFields(cls) ?? throw Fail;
                    foreach (var f in cmFields)
                    {
                        if (f.Name != "m_connPtrArray") { ReadField(cur, f, queue, 1, null); continue; }
                        int before = queue.Count;
                        ReadField(cur, f, queue, 1, null);
                        for (int k = before; k < queue.Count; k++) connectorQueueIndices.Add(k);
                    }
                    continue;
                }
                if (connectorQueueIndices.Contains(qi))
                {
                    var connFields = SerializationFields(cls) ?? throw Fail;
                    var capture = new NativeParams();
                    int resultIndex = resultCaptures.Count;
                    resultCaptures.Add(capture);
                    connectorClassIds.Add(cls);
                    connectorHandles.Add(id);
                    foreach (var f in connFields)
                    {
                        if (f.Name is "m_pDomain" or "m_modifiers")
                        {
                            int before = queue.Count;
                            ReadField(cur, f, queue, 1, capture);
                            for (int k = before; k < queue.Count; k++)
                                auxQueueIndexToResultIndex[k] = resultIndex;
                            continue;
                        }
                        ReadField(cur, f, queue, 1, capture);
                    }
                    continue;
                }
                if (auxQueueIndexToResultIndex.TryGetValue(qi, out int owningResultIndex))
                {
                    var auxFields = SerializationFields(cls) ?? throw Fail;
                    var capture = resultCaptures[owningResultIndex];
                    foreach (var f in auxFields) ReadField(cur, f, queue, 1, capture);
                    continue;
                }
                ReadDeferredObject(cur, cls, queue);
            }
        }
        catch (DecodeFail) { /* keep whatever was captured */ }

        if (rawCapturesOut != null) rawCapturesOut.AddRange(resultCaptures);
        var results = new List<ConnectorRecord>(resultCaptures.Count);
        for (int i = 0; i < resultCaptures.Count; i++)
        {
            var capture = resultCaptures[i];
            results.Add(new ConnectorRecord(
                connectorClassIds[i], connectorHandles[i],
                capture.Fields.TryGetValue("m_nIndex", out int nIdx) ? nIdx
                    : capture.Fields.TryGetValue("m_index", out int idx) ? idx : null,
                capture.Fields.TryGetValue("m_mode", out int mode) ? mode : null,
                capture.Fields.TryGetValue("m_eDirection", out int dir) ? dir
                    : capture.Fields.TryGetValue("m_eFlowDirection", out int fdir) ? fdir : null));
        }
        return results;
    }

    /// <summary>Reads the own BasicWallType root and WallType.m_function. The complete
    /// root schema, header/footer and serialized owner must agree. Deferred geometry is
    /// does not determine either the native type class or its root-level function.</summary>
    internal static bool TryExtractBasicWallTypeFunction(
        byte[] data, int start, uint size, ushort classId, out int function)
    {
        function = default;
        if (classId != 512 || start < 0 || start > data.Length - NarrowHeader.MinimumLength
            || size > int.MaxValue || (long)start + NarrowHeader.MinimumLength + size > data.Length
            || BitConverter.ToUInt32(data, start + NarrowHeader.SizeOffset) != size
            || NarrowHeader.ClassTag(data, start) != classId
            || !TryGetClass(512, out TfClass? schema)
            || schema.Name != "BasicWallType" || schema.Base != 513)
            return false;
        var fields = SerializationFields(512);
        if (fields == null || !HasExactSchemaField(fields, 513, "m_function", 4, 0, null))
            return false;
        var root = ExtractParams(data, start, size, classId);
        if (root == null || !root.Fields.TryGetValue("m_id", out int owner)
            || owner <= 0 || (uint)owner != BitConverter.ToUInt32(data, start)
            || !root.Fields.TryGetValue("m_function", out int value) || value is < 0 or > 5)
            return false;
        function = value;
        return true;
    }

    /// <summary>Confirms a StackedWallType from its complete own schema root and owner,
    /// not from a category, type name, child reference, or inferred function.</summary>
    internal static bool IsExactStackedWallTypeRoot(byte[] data, int start, uint size, ushort classId)
    {
        if (classId != 3666 || start < 0 || start > data.Length - NarrowHeader.MinimumLength
            || size > int.MaxValue || (long)start + NarrowHeader.MinimumLength + size > data.Length
            || BitConverter.ToUInt32(data, start + NarrowHeader.SizeOffset) != size
            || NarrowHeader.ClassTag(data, start) != classId
            || !TryGetClass(classId, out TfClass? schema)
            || schema.Name != "StackedWallType" || schema.Base != 513)
            return false;
        var root = ExtractParams(data, start, size, classId);
        return root != null && root.Fields.TryGetValue("m_id", out int owner)
            && owner > 0 && (uint)owner == BitConverter.ToUInt32(data, start);
    }

    /// <summary>Extracts the authored WallType.m_function only from an exact
    /// NewCurtainWallType root block. Other WallType subclasses deliberately fail closed:
    /// their persisted function does not establish this type relation.</summary>
    public static bool TryExtractNewCurtainWallTypeFunction(
        byte[] d, int blockStart, uint dataSize, ushort classId, out int function)
    {
        const ushort NewCurtainWallTypeClassId = 2559;
        function = default;
        if (classId != NewCurtainWallTypeClassId
            || blockStart < 0
            || blockStart > d.Length - 14
            || (long)blockStart + NarrowHeader.MinimumLength + dataSize > d.Length
            || BitConverter.ToUInt32(d, blockStart + NarrowHeader.SizeOffset) != dataSize
            || NarrowHeader.ClassTag(d, blockStart) != classId)
            return false;

        NativeParams? decoded = ExtractParams(d, blockStart, dataSize, classId);
        if (decoded == null
            || !decoded.Fields.TryGetValue("m_id", out int serializedOwnerId)
            || serializedOwnerId != unchecked((int)BitConverter.ToUInt32(d, blockStart))
            || !decoded.Fields.TryGetValue("m_function", out int value)
            || value is < 0 or > 5)
            return false;

        function = value;
        return true;
    }

    /// <summary>Own NewCurtainWallType name through Symbol.m_symbolInfo -> SymbolInfo.m_name.
    /// Parameter strings (including type marks), other symbols and later geometry cannot
    /// provide this name. The root and all deferred objects preceding SymbolInfo must decode.</summary>
    internal static string? ExtractNewCurtainWallTypeName(
        byte[] data, int start, uint size, ushort classId)
    {
        if (!TryExtractNewCurtainWallTypeFunction(data, start, size, classId, out _)
            || BitConverter.ToInt32(data, start) <= 0)
            return null;
        return ExtractOwnSymbolInfoName(data, start, size, classId);
    }

    /// <summary>Member element ids of a group instance (ElementGroup root, class 1322). The block ends with the
    /// array of its member pairs (element id, running index; 8 bytes each) preceded by their u32 count and followed
    /// by the block footer; the longest pair array that agrees with its count, with positive ids and strictly
    /// increasing indices, is the member list. Null when the block is not a group root or no array agrees.</summary>
    internal static int[]? ExtractGroupMembers(byte[] data, int start, uint size, ushort classId)
    {
        if (classId != 1322 || start < 0 || size < 8) return null;
        long end = (long)start + NarrowHeader.MinimumLength + size;
        if (end > data.Length || BitConverter.ToUInt32(data, (int)end - 4) != size) return null;
        int payloadStart = start + NarrowHeader.FieldsOffset, tail = (int)end - 4;
        // A file of 8-byte identifiers stores (ElementId, int) pairs of 12 bytes.
        int idBytes = IdBytes, pairSize = idBytes + 4;
        for (int count = (tail - payloadStart - 4) / pairSize; count >= 1; count--)
        {
            int first = tail - pairSize * count;
            if (first - 4 < payloadStart || BitConverter.ToInt32(data, first - 4) != count) continue;
            var ids = new int[count];
            bool valid = true;
            int previousIndex = int.MinValue;
            for (int pair = 0; pair < count && valid; pair++)
            {
                ids[pair] = ReadIdAt(data, first + pairSize * pair);
                int index = BitConverter.ToInt32(data, first + pairSize * pair + idBytes);
                valid = ids[pair] > 0 && index > previousIndex;
                previousIndex = index;
            }
            if (valid) return ids;
        }
        return [];
    }

    /// <summary>Same owned SymbolInfo path, independently gated by an exact BasicWallType root.</summary>
    internal static string? ExtractBasicWallTypeName(byte[] data, int start, uint size, ushort classId)
    {
        if (!TryExtractBasicWallTypeFunction(data, start, size, classId, out _)) return null;
        return ExtractOwnSymbolInfoName(data, start, size, classId);
    }

    internal static string? ExtractCorniceTypeName(byte[] data, int start, uint size, ushort classId)
    {
        if (classId != 873 || !HasExactOwnElementRoot(data, start, size, classId)) return null;
        return ExtractOwnSymbolInfoName(data, start, size, classId);
    }

    internal static int? ExtractWallSweepTypeId(byte[] data, int start, uint size, ushort classId)
    {
        if (classId != 4157 || !HasExactOwnElementRoot(data, start, size, classId)) return null;
        var fields = SerializationFields(classId);
        if (fields == null || !HasExactSchemaField(fields, 4157, "m_typeId", 14, 0, 20)) return null;
        var cursor = new Cursor { D = data, Pos = start + NarrowHeader.FieldsOffset, End = start + NarrowHeader.ClassOffset + (int)size, RootClassId = classId };
        var queue = new List<(ushort Cls, uint Id)>();
        int? typeId = null;
        try
        {
            foreach (var field in fields)
            {
                if (field.Declaring == 4157 && field.Name == "m_typeId") typeId = ReadElementId(cursor);
                else ReadField(cursor, field, queue, 0, null);
            }
        }
        catch (DecodeFail) { return null; }
        return typeId > 0 && typeId != BitConverter.ToInt32(data, start) ? typeId : null;
    }

    private static bool HasExactOwnElementRoot(byte[] data, int start, uint size, ushort classId)
        => ReadExactOwnElementRoot(data, start, size, classId) != null;

    private static NativeParams? ReadExactOwnElementRoot(
        byte[] data, int start, uint size, ushort classId, bool includeDeferredFields = false,
        NativeParams? decodedBlock = null)
    {
        if (start < 0 || start > data.Length - NarrowHeader.MinimumLength || size > int.MaxValue
            || (long)start + NarrowHeader.MinimumLength + size > data.Length
            || BitConverter.ToUInt32(data, start + NarrowHeader.SizeOffset) != size
            || NarrowHeader.ClassTag(data, start) != classId)
            return null;
        // ExtractParams returns a result only after the whole root and footer pass.
        // Even a partial tail keeps the root's bare names (MergeKeyed, or the SWall finally).
        var root = decodedBlock ?? ExtractParams(data, start, size, classId, rootOnly: !includeDeferredFields && !CaptureAllFields);
        return root != null && root.Fields.TryGetValue("m_id", out int owner)
            && owner > 0 && (uint)owner == BitConverter.ToUInt32(data, start) ? root : null;
    }

    /// <summary>The field that names the type of a system occurrence (declaring class and field name), null for another class.</summary>
    internal static (int Declaring, string Name)? SystemOccurrenceTypeField(ushort classId) => classId switch
    {
        3524 or 361 => (362, "m_WallAttributesId"),
        1913 => (1913, "m_floorAttributesId"),
        642 => (642, "m_ceilingAttributesId"),
        // Roof (footprint), ProfileRoof (extrusion), FaceRoof and BuildingPad name their type the same way.
        3451 or 3054 or 1604 => (1605, "m_roofAttributesId"),
        565 => (565, "m_buildingPadTypeId"),
        // Pipes, ducts, cable trays, conduits and their insulation/lining: RbsCurve.getTypeId_.
        _ when IsSubclassOf(classId, 602) => (602, "m_idType"),
        _ => null,
    };

    /// <summary>Own GetTypeId source for SWall/ArcWall, Floor, Ceiling, Roof and BuildingPad. Validate
    /// the complete root and exact ElementId field, not a reference-voting type guess.</summary>
    internal static int? ExtractSystemOccurrenceTypeId(byte[] data, int start, uint size, ushort classId,
        NativeParams? decodedBlock = null)
    {
        var field = SystemOccurrenceTypeField(classId);
        if (field is not var (declaring, name)) return null;
        var fields = SerializationFields(classId);
        if (fields == null || !HasExactSchemaField(fields, declaring, name, 14, 0, 20)) return null;
        // RbsCurve.m_idType is captured under its declaring-class key, as a name shared with other classes would be ambiguous.
        var root = ReadExactOwnElementRoot(data, start, size, classId, includeDeferredFields: declaring == 602,
            decodedBlock: decodedBlock);
        return root != null && root.Fields.TryGetValue(declaring == 602 ? "602:m_idType" : name, out int typeId)
            && typeId > 0 && typeId != BitConverter.ToInt32(data, start) ? typeId : null;
    }

    internal static int? ExtractFamilyInstanceSymbolId(byte[] data, int start, uint size, ushort classId)
    {
        if (classId != 1794) return null;
        var fields = SerializationFields(classId);
        if (fields == null || !HasExactSchemaField(fields, 1794, "m_masterSymbolId", 14, 0, 20)) return null;
        var root = ReadExactOwnElementRoot(data, start, size, classId);
        return root != null && root.Fields.TryGetValue("m_masterSymbolId", out int symbolId)
            && symbolId > 0 && symbolId != BitConverter.ToInt32(data, start) ? symbolId : null;
    }

    /// <summary>Own FamilySymbol name only. The pair descriptor correction is confined to
    /// this read; ordinary parameter, geometry and type-identity decoding is unchanged.</summary>
    internal static string? ExtractFamilySymbolName(byte[] data, int start, uint size, ushort classId)
        => classId == 1829 ? ExtractOwnSymbolInfoName(data, start, size, classId, true) : null;

    /// <summary>An exact own Symbol-subclass root (header, m_id and complete root fields agree).
    /// Classes whose system family depends on one own field also yield that discriminator:
    /// FloorAttributes.m_footingType (Floor / Foundation Slab) and StairsType.m_constructionMethod
    /// (Cast-In-Place / Precast / Assembled Stair), and StairsRunType/StairsLandingType's
    /// own m_hasMonolithicSupport boolean, and StairsSupportType.m_topsideSurfaceType int.
    /// An undecodable discriminator rejects the root.</summary>
    internal static bool TryExtractSystemTypeRoot(
        byte[] data, int start, uint size, ushort classId, out int? discriminator, NativeParams? decodedBlock = null)
    {
        discriminator = null;
        if (!IsSubclassOf(classId, 106)
            || ReadExactOwnElementRoot(data, start, size, classId, decodedBlock: decodedBlock) == null) return false;
        if (classId is 110 or 114) return TryReadOwnDuctProfileClass(data, start, size, classId, out discriminator);
        (int Declaring, string Name, byte Type)? field = classId switch
        {
            1915 => (1915, "m_footingType", 4),
            3742 => (3742, "m_constructionMethod", 4),
            3718 => (3718, "m_hasMonolithicSupport", 1),
            3697 => (3697, "m_hasMonolithicSupport", 1),
            3736 => (3736, "m_topsideSurfaceType", 4),
            // Cable Tray with / without Fittings.
            3130 => (3130, "m_bWithFitting", 1),
            // Conduit with / without Fittings.
            3135 => (3135, "m_bWithFitting", 1),
            _ => null,
        };
        if (field is not var (declaring, name, type)) return true;
        if (!TryReadOwnRootDiscriminator(data, start, size, classId, declaring, name, type, out int value))
            return false;
        discriminator = value;
        return true;
    }

    /// <summary>Own stored FUNCTION_PARAM input, not a public parameter/default-absence
    /// reading. Walk the root and its deferred FIFO to m_pParams; never search/resync bytes.
    /// Later unrelated geometry is outside this bounded FamilyParams prefix.</summary>
    internal sealed record FamilyFunctionInput(int OwnerId, int Value, int RecordIndex, int RecordCount,
        int ParamsStart, int ParamsEnd);

    internal static FamilyFunctionInput? ExtractFamilySymbolFunctionInput(
        byte[] data, int start, uint size, ushort classId)
    {
        if (classId != 1829 || start < 0 || size < 4 || size > int.MaxValue
            || start > data.Length - NarrowHeader.MinimumLength || (long)start + NarrowHeader.MinimumLength + size > data.Length
            || BitConverter.ToUInt32(data, start + NarrowHeader.SizeOffset) != size
            || NarrowHeader.ClassTag(data, start) != classId
            || BitConverter.ToUInt32(data, start + NarrowHeader.ClassOffset + (int)size) != size)
            return null;
        var fields = SerializationFields(classId);
        var paramsFields = SerializationFields(714);
        var namedFields = SerializationFields(715);
        if (fields == null || !HasExactSchemaField(fields, 37, "m_id", 14, 0, 20)
            || !HasExactSchemaField(fields, 1829, "m_pParams", 14, 2, null)
            || paramsFields is not { Count: 2 }
            || !HasExactSchemaField(paramsFields, 714, "m_params", 14, 80, null)
            || !HasExactSchemaField(paramsFields, 714, "m_geomRefHandles", 14, 0, null)
            || paramsFields[0].Name != "m_params" || paramsFields[1].Name != "m_geomRefHandles"
            || namedFields is not { Count: 8 }) return null;
        (string Name, int Type, int Mods, int? Ref)[] expected =
        [ ("m_str", 8, 96, null), ("m_oExpression", 14, 1, null),
          ("m_value", 7, 0, null), ("m_elemId", 14, 0, 20),
          ("m_paramId", 14, 0, 20), ("m_int", 4, 0, null),
          ("m_instance", 1, 0, null), ("m_reporting", 1, 0, 715) ];
        for (int i = 0; i < expected.Length; i++)
        {
            var field = namedFields[i]; var wanted = expected[i];
            if (field.Declaring != 715 || field.Name != wanted.Name || field.Type != wanted.Type
                || field.Mods != wanted.Mods || field.Ref != wanted.Ref || field.Cnt != null)
                return null;
        }
        var cursor = new Cursor { D = data, Pos = start + NarrowHeader.FieldsOffset, End = start + NarrowHeader.ClassOffset + (int)size,
            RootClassId = classId, ExactFamilyFunctionExtraction = true };
        var queue = new List<(ushort Cls, uint Id)>();
        int target = -1, owner = 0;
        try
        {
            foreach (var field in fields)
            {
                if (field.Declaring == 37 && field.Name == "m_id")
                { owner = ReadElementId(cursor); continue; }
                if (field.Declaring == 1829 && field.Name == "m_pParams")
                {
                    int before = queue.Count, pointerStart = cursor.Pos;
                    ReadPtr(cursor, queue);
                    if (BitConverter.ToUInt32(data, pointerStart) != uint.MaxValue
                        || queue.Count != before + 1 || queue[before].Cls != 714) return null;
                    target = before;
                }
                else ReadField(cursor, field, queue, 0, null);
            }
            if (owner <= 0 || owner != BitConverter.ToInt32(data, start) || target < 0) return null;
            for (int i = 0; i < target; i++) ReadDeferredObject(cursor, queue[i].Cls, queue);
            int paramsStart = cursor.Pos - start;
            uint count = ReadU32(cursor);
            if (count == uint.MaxValue || count > 100_000) return null;
            FamilyFunctionInput? result = null;
            bool found = false;
            for (int i = 0; i < count; i++)
            {
                ReadStringBytes(cursor);
                int expressionStart = cursor.Pos;
                ReadPtr(cursor, queue);
                bool expression = BitConverter.ToUInt32(data, expressionStart) != 0;
                ReadF64(cursor); ReadElementId(cursor);
                int pid = ReadElementId(cursor), value = ReadI32(cursor);
                if (!cursor.Take(2)) throw Fail;
                byte instance = data[cursor.Pos - 2], reporting = data[cursor.Pos - 1];
                // The native getter selects the FIRST PID and the distinct +20 integer
                // member. A blocked first record is never replaced by a later duplicate.
                if (pid == -1001006 && !found)
                {
                    found = true;
                    if (!expression && instance == 0 && reporting == 0)
                        result = new(owner, value, i, (int)count, paramsStart, 0);
                }
            }
            // This bounded input currently accepts the exact empty own geometry map only.
            // Nonempty geometry/expressions are not fabricated as a complete API scope.
            return ReadU32(cursor) == 0 && result != null
                ? result with { ParamsEnd = cursor.Pos - start } : null;
        }
        catch (DecodeFail) { return null; }
    }

    /// <summary>AbsDuctType's family depends on AbsCurveType.m_Profile, not dimensions.
    /// Require the own project root and complete deferred graph. Only the circular, oval
    /// and rectangular sweep profile classes are supported here; other runtime shapes cannot borrow their label.</summary>
    private static bool TryReadOwnDuctProfileClass(byte[] data, int start, uint size, ushort classId, out int? profileClass)
    {
        profileClass = null;
        if (!TryExtractOwnElementClass(data, start, size, classId, out _)) return false;
        var fields = SerializationFields(classId);
        if (fields == null || !HasExactSchemaField(fields, 104, "m_Profile", 14, 1, null)) return false;
        var cursor = new Cursor { D = data, Pos = start + NarrowHeader.FieldsOffset, End = checked((int)((long)start + NarrowHeader.ClassOffset + size)), RootClassId = classId };
        var queue = new List<(ushort Cls, uint Id)>();
        int profile = -1;
        try
        {
            foreach (var field in fields)
            {
                int before = queue.Count;
                ReadField(cursor, field, queue, 0, null);
                if (field is { Declaring: 104, Name: "m_Profile" })
                {
                    // A null or external persistent pointer establishes no own profile class.
                    if (queue.Count != before + 1 || queue[before].Cls is not (124 or 126 or 127)) throw Fail;
                    profile = before;
                }
                if (queue.Count > 100_000) throw Fail;
            }
            if (profile < 0) throw Fail;
            for (int index = 0; index < queue.Count; index++)
            {
                if (queue.Count > 100_000) throw Fail;
                ReadDeferredObject(cursor, queue[index].Cls, queue);
            }
            if (cursor.Pos != cursor.End) throw Fail;
            profileClass = queue[profile].Cls;
            return true;
        }
        catch (DecodeFail) { return false; }
        catch (OverflowException) { return false; }
    }

    /// <summary>Reads one named int32/boolean field of a root by walking every root field in schema
    /// order; any decode failure or schema mismatch yields false.</summary>
    private static bool TryReadOwnRootDiscriminator(byte[] data, int start, uint size, ushort classId,
        int declaring, string name, byte type, out int value)
    {
        value = 0;
        var fields = SerializationFields(classId);
        if (type is not (1 or 4) || fields == null
            || !HasExactSchemaField(fields, declaring, name, type, 0, null)) return false;
        var cursor = new Cursor { D = data, Pos = start + NarrowHeader.FieldsOffset, End = start + NarrowHeader.ClassOffset + (int)size, RootClassId = classId };
        var queue = new List<(ushort Cls, uint Id)>();
        bool found = false;
        try
        {
            foreach (var field in fields)
            {
                if (field.Declaring == declaring && field.Name == name)
                {
                    if (type == 1)
                    {
                        if (!cursor.Take(1)) throw Fail;
                        value = data[cursor.Pos - 1];
                        if (value is not (0 or 1)) return false;
                    }
                    else value = ReadI32(cursor);
                    found = true;
                }
                else ReadField(cursor, field, queue, 0, null);
            }
        }
        catch (DecodeFail) { return false; }
        return found;
    }

    internal static string? ExtractRoofOrRailingTypeName(byte[] data, int start, uint size, ushort classId)
        => classId is 908 or 3452 or 3705 && HasExactOwnElementRoot(data, start, size, classId)
            ? ExtractOwnSymbolInfoName(data, start, size, classId) : null;

    internal static string? ExtractStairComponentTypeName(byte[] data, int start, uint size, ushort classId)
        => classId is 3718 or 3697 or 3736 && HasExactOwnElementRoot(data, start, size, classId)
            ? ExtractOwnSymbolInfoName(data, start, size, classId) : null;

    /// <summary>Own SymbolInfo name of a pipe, flex pipe, pipe insulation or cable tray type: the type name Revit reads
    /// with getElementName, where the name table can hold another string.</summary>
    internal static string? ExtractMepTypeName(byte[] data, int start, uint size, ushort classId)
        => classId is 3227 or 3181 or 3217 or 3130 or 3135 && HasExactOwnElementRoot(data, start, size, classId)
            ? ExtractOwnSymbolInfoName(data, start, size, classId) : null;

    internal static string? ExtractDuctTypeName(byte[] data, int start, uint size, ushort classId)
        => classId == 110 && TryExtractSystemTypeRoot(data, start, size, classId, out int? profile)
            && profile is 124 or 126 or 127 ? ExtractOwnSymbolInfoName(data, start, size, classId) : null;

    internal static int? ExtractRoofOrRailingTypeId(byte[] data, int start, uint size, ushort classId)
    {
        if (classId is not (3451 or 3054 or 485)) return null;
        int declaring = classId == 485 ? 485 : 1605;
        string name = classId == 485 ? "m_stairsRailingAttrId" : "m_roofAttributesId";
        var fields = SerializationFields(classId);
        if (fields == null || !HasExactSchemaField(fields, declaring, name, 14, 0, 20)) return null;
        var root = ReadExactOwnElementRoot(data, start, size, classId);
        return root != null && root.Fields.TryGetValue(name, out int typeId)
            && typeId > 0 && typeId != BitConverter.ToInt32(data, start) ? typeId : null;
    }

    private static string? ExtractOwnSymbolInfoName(byte[] data, int start, uint size, ushort classId,
        bool exactFamilySymbol = false)
    {
        if (start < 0 || start > data.Length - NarrowHeader.MinimumLength || size > int.MaxValue
            || (long)start + NarrowHeader.MinimumLength + size > data.Length
            || BitConverter.ToUInt32(data, start + NarrowHeader.SizeOffset) != size
            || NarrowHeader.ClassTag(data, start) != classId
            || BitConverter.ToUInt32(data, start + NarrowHeader.ClassOffset + (int)size) != size)
            return null;
        var fields = SerializationFields(classId);
        if (fields == null || !HasExactSchemaField(fields, 37, "m_id", 14, 0, 20)) return null;
        var cursor = new Cursor { D = data, Pos = start + NarrowHeader.FieldsOffset, End = start + NarrowHeader.ClassOffset + (int)size,
            RootClassId = classId, ExactFamilySymbolNameExtraction = exactFamilySymbol };
        var queue = new List<(ushort Cls, uint Id)>();
        int symbolIndex = -1;
        int? owner = null;
        try
        {
            foreach (var field in fields)
            {
                if (field.Declaring == 37 && field.Name == "m_id")
                {
                    owner = ReadElementId(cursor);
                    continue;
                }
                int before = queue.Count;
                ReadField(cursor, field, queue, 0, null);
                if (field.Declaring == 106 && field.Name == "m_symbolInfo"
                    && field.Type == 14 && field.Mods == 2
                    && queue.Count == before + 1 && queue[before].Cls == 3905)
                    symbolIndex = before;
            }
            if (symbolIndex < 0 || owner is not > 0 || owner != BitConverter.ToInt32(data, start)) return null;
            for (int index = 0; index < symbolIndex; index++)
                ReadDeferredObject(cursor, queue[index].Cls, queue);
            var symbolFields = SerializationFields(3905);
            if (symbolFields is not { Count: 1 }) return null;
            var nameField = symbolFields[0];
            if (nameField.Declaring != 3905 || nameField.Name != "m_name"
                || nameField.Type != 8 || nameField.Mods != 96)
                return null;
            uint length = ReadU32(cursor);
            if (length == 0 || length > 10_000 || cursor.Pos + length * 2 > cursor.End)
                return null;
            string name = new System.Text.UnicodeEncoding(false, false, true)
                .GetString(data, cursor.Pos, (int)length * 2);
            return string.IsNullOrWhiteSpace(name) || name.Contains('\0') ? null : name;
        }
        catch (DecodeFail) { return null; }
        catch (System.Text.DecoderFallbackException) { return null; }
    }

    /// <summary>Decode the exact planar cut profiles stored by InsertableObj.m_pCutLoops.
    /// The corresponding m_cutDirs and m_cutIndices fields are read from the same root
    /// object; only fully decoded line loops are returned. Curved or incomplete profiles
    /// deliberately stay on the existing BRep/reveal path.</summary>
    public static List<FamilyCutLoopData>? ExtractFamilySymbolCutLoops(
        byte[] d, int blockStart, uint dataSize, ushort classId)
        => ExtractFamilySymbolCutLoops(d, blockStart, dataSize, classId, out _);

    /// <summary>As <see cref="ExtractFamilySymbolCutLoops(byte[], int, uint, ushort)"/>, and
    /// also the number of InsertableObj.m_pCutLoops entries, read with InsertableObj's own
    /// fields whether or not the loops' curves or the later FamilySymbol fields decode (null
    /// when InsertableObj's fields do not read exactly).</summary>
    public static List<FamilyCutLoopData>? ExtractFamilySymbolCutLoops(
        byte[] d, int blockStart, uint dataSize, ushort classId, out int? rootCutLoopCount)
        => ExtractFamilySymbolCutLoopsCore(d, blockStart, dataSize, classId, false, out rootCutLoopCount);

    // Diagnostic input only: activating legacy IFC loop consumers regresses void/fill relations.
    internal static List<FamilyCutLoopData>? ExtractOwnFamilySymbolCutLoops(
        byte[] d, int blockStart, uint dataSize, ushort classId, out int? rootCutLoopCount)
        => ExtractFamilySymbolCutLoopsCore(d, blockStart, dataSize, classId, true, out rootCutLoopCount);

    private static List<FamilyCutLoopData>? ExtractFamilySymbolCutLoopsCore(
        byte[] d, int blockStart, uint dataSize, ushort classId, bool exact, out int? rootCutLoopCount)
    {
        rootCutLoopCount = null;
        if (classId != 1829) return null;
        if (exact && !TryExtractOwnElementClass(d, blockStart, dataSize, classId, out _)) return null;
        var fields = SerializationFields(classId);
        if (fields == null) return null;
        int payloadStart = blockStart + NarrowHeader.FieldsOffset;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (payloadEnd > d.Length || payloadEnd - payloadStart < 6
            || BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize)
            return null;

        var cur = new Cursor
        {
            D = d,
            Pos = payloadStart,
            End = payloadEnd - 4,
            ExactFamilyCutInputs = exact,
            FamilyCutLoopQueueIndices = new(),
            FamilyCutDirections = new(),
            FamilyCutIndices = new(),
        };
        var queue = new List<(ushort Cls, uint Id)>();
        var curveOwnerByQueueIndex = new Dictionary<int, int>();
        var lineCountByLoop = new Dictionary<int, int>();
        var curvesProcessedByLoop = new Dictionary<int, int>();
        var linesByLoop = new Dictionary<int, List<(double[] Start, double[] End)>>();
        var unsupportedLoops = new HashSet<int>();
        bool rootComplete = false;
        int deferredPayloadStart = 0;

        try
        {
            foreach (var field in fields)
            {
                ReadField(cur, field, queue, 0, null);
                if (exact && queue.Count > 100_000) throw Fail;
                // InsertableObj's fields come first; the count stays exact when a later
                // FamilySymbol field (m_pretaggingGNodes) does not decode.
                if (field.Declaring == 1830 && field.Name == "m_cutIndices")
                    rootCutLoopCount = cur.FamilyCutLoopQueueIndices.Count;
            }
            if (cur.FamilyCutLoopQueueIndices.Count == 0
                || cur.FamilyCutDirections.Count == 0
                || cur.FamilyCutDirections.Count != cur.FamilyCutIndices.Count)
                return null;
            rootComplete = true;
            deferredPayloadStart = cur.Pos;

            var loopOrdinalByQueueIndex = cur.FamilyCutLoopQueueIndices
                .Select((queueIndex, ordinal) => (queueIndex, ordinal))
                .ToDictionary(pair => pair.queueIndex, pair => pair.ordinal);

            for (int queueIndex = 0; queueIndex < queue.Count; queueIndex++)
            {
                if (exact && queue.Count > 100_000) throw Fail;
                var (queuedClass, _) = queue[queueIndex];
                if (ParamSetTags.TryGetValue(queuedClass, out var parameterStore))
                {
                    uint count = ReadU32(cur);
                    if (count > 100_000) throw Fail;
                    var recordFields = SerializationFields(parameterStore.RecordClass)
                        ?? throw Fail;
                    for (uint index = 0; index < count; index++)
                        foreach (var recordField in recordFields)
                            ReadField(cur, recordField, new List<(ushort, uint)>(), 0, null);
                    continue;
                }

                if (loopOrdinalByQueueIndex.TryGetValue(queueIndex, out int loopOrdinal))
                {
                    if (queuedClass != 938 || cur.Pos >= cur.End) throw Fail;
                    bool open = cur.D[cur.Pos++] != 0;
                    uint curveCount = ReadU32(cur);
                    if (open || curveCount < 3 || curveCount > 100_000) throw Fail;
                    lineCountByLoop[loopOrdinal] = (int)curveCount;
                    for (uint curveIndex = 0; curveIndex < curveCount; curveIndex++)
                    {
                        int before = queue.Count;
                        ReadPtr(cur, queue);
                        if (queue.Count != before + 1) throw Fail;
                        curveOwnerByQueueIndex[before] = loopOrdinal;
                        if (queue[before].Cls != 1736 && queue[before].Cls != 1974)
                            unsupportedLoops.Add(loopOrdinal);
                    }
                    continue;
                }

                var queuedFields = SerializationFields(queuedClass) ?? throw Fail;
                bool ownedCurve = curveOwnerByQueueIndex.TryGetValue(
                    queueIndex, out int ownerLoop);
                bool line = ownedCurve && queuedClass == 1736;
                bool arc = ownedCurve && queuedClass == 1974;
                if (ownedCurve && !line && !arc) unsupportedLoops.Add(ownerLoop);
                if (line || arc)
                {
                    cur.Ep0 = cur.Ep1 = 0;
                    cur.Radius = 0;
                    cur.FamilyLineCapture = new Dictionary<string, double[]>();
                }
                foreach (var queuedField in queuedFields)
                    ReadField(cur, queuedField, queue, 1, null);
                if (!line && !arc) continue;

                if (line)
                {
                    if (!cur.FamilyLineCapture!.TryGetValue("m_origin", out var origin)
                        || !cur.FamilyLineCapture.TryGetValue("m_dirVec", out var direction)
                        || origin.Length != 3 || direction.Length != 3
                        || origin.Concat(direction).Any(value => !double.IsFinite(value))
                        || !double.IsFinite(cur.Ep0) || !double.IsFinite(cur.Ep1))
                        throw Fail;
                    double[] start =
                    [
                        origin[0] + direction[0] * cur.Ep0,
                        origin[1] + direction[1] * cur.Ep0,
                        origin[2] + direction[2] * cur.Ep0,
                    ];
                    double[] end =
                    [
                        origin[0] + direction[0] * cur.Ep1,
                        origin[1] + direction[1] * cur.Ep1,
                        origin[2] + direction[2] * cur.Ep1,
                    ];
                    if (exact && start.Concat(end).Any(value => !double.IsFinite(value))) throw Fail;
                    if (!linesByLoop.TryGetValue(ownerLoop, out var lines))
                        linesByLoop[ownerLoop] = lines = new();
                    lines.Add((start, end));
                    curvesProcessedByLoop[ownerLoop] = curvesProcessedByLoop.GetValueOrDefault(ownerLoop) + 1;
                    cur.FamilyLineCapture = null;
                }
                else if (arc)
                {
                    if (!cur.FamilyLineCapture!.TryGetValue("m_center", out var center)
                        || !cur.FamilyLineCapture.TryGetValue("m_xVec", out var xVec)
                        || !cur.FamilyLineCapture.TryGetValue("m_yVec", out var yVec)
                        || center.Length != 3 || xVec.Length != 3 || yVec.Length != 3
                        || center.Concat(xVec).Concat(yVec).Any(value => !double.IsFinite(value))
                        || !double.IsFinite(cur.Radius) || cur.Radius <= 0
                        || !double.IsFinite(cur.Ep0) || !double.IsFinite(cur.Ep1))
                        throw Fail;

                    double xLen = Math.Sqrt(xVec[0] * xVec[0] + xVec[1] * xVec[1] + xVec[2] * xVec[2]);
                    double yLen = Math.Sqrt(yVec[0] * yVec[0] + yVec[1] * yVec[1] + yVec[2] * yVec[2]);
                    if (xLen > 1e-12) xVec = [xVec[0] / xLen, xVec[1] / xLen, xVec[2] / xLen];
                    if (yLen > 1e-12) yVec = [yVec[0] / yLen, yVec[1] / yLen, yVec[2] / yLen];

                    double sweep = cur.Ep1 - cur.Ep0;
                    double span = Math.Abs(sweep);
                    if (span < 1e-12) span = 2 * Math.PI;
                    int n = Math.Max(1, (int)Math.Ceiling(span / (Math.PI / 16.0) - 1e-9));

                    double[] PtAt(double t)
                    {
                        double c = Math.Cos(t), s = Math.Sin(t);
                        return
                        [
                            center[0] + cur.Radius * (c * xVec[0] + s * yVec[0]),
                            center[1] + cur.Radius * (c * xVec[1] + s * yVec[1]),
                            center[2] + cur.Radius * (c * xVec[2] + s * yVec[2]),
                        ];
                    }

                    if (!linesByLoop.TryGetValue(ownerLoop, out var lines))
                        linesByLoop[ownerLoop] = lines = new();

                    double[] prev = PtAt(cur.Ep0);
                    for (int k = 1; k <= n; k++)
                    {
                        double t = cur.Ep0 + sweep * k / n;
                        double[] next = PtAt(t);
                        if (exact && prev.Concat(next).Any(value => !double.IsFinite(value))) throw Fail;
                        lines.Add((prev, next));
                        prev = next;
                    }
                    curvesProcessedByLoop[ownerLoop] = curvesProcessedByLoop.GetValueOrDefault(ownerLoop) + 1;
                    cur.FamilyLineCapture = null;
                }
            }
            if (exact && cur.Pos != cur.End) return null;
        }
        catch (DecodeFail)
        {
            if (exact || !rootComplete || lineCountByLoop.Count == 0
                || unsupportedLoops.Count > 0
                || !TryRecoverSerializedLineLoops(cur.D, deferredPayloadStart, cur.End,
                    lineCountByLoop, out linesByLoop))
                return null;
        }

        if (cur.FamilyCutIndices.Count != cur.FamilyCutLoopQueueIndices.Count)
            return null;
        var result = new List<FamilyCutLoopData>();
        var usedLoopIndices = new HashSet<int>();
        for (int directionIndex = 0; directionIndex < cur.FamilyCutDirections.Count;
             directionIndex++)
        {
            // Native InsertableObj.getCut indexes all three arrays by the requested
            // ordinal; m_cutIndices is a host-reference index, not a loop permutation.
            int loopIndex = exact ? directionIndex : cur.FamilyCutIndices[directionIndex];
            if (loopIndex < 0 || loopIndex >= cur.FamilyCutLoopQueueIndices.Count
                || !usedLoopIndices.Add(loopIndex) || unsupportedLoops.Contains(loopIndex)
                || !linesByLoop.TryGetValue(loopIndex, out var lines)
                || !lineCountByLoop.TryGetValue(loopIndex, out int expectedLineCount)
                || !curvesProcessedByLoop.TryGetValue(loopIndex, out int processedCount)
                || processedCount != expectedLineCount
                || lines.Count < expectedLineCount
                || !TryOrderClosedLineLoop(lines, out var vertices))
                return null;
            result.Add(new FamilyCutLoopData(
                vertices, cur.FamilyCutDirections[directionIndex],
                exact ? cur.FamilyCutIndices[directionIndex] : loopIndex));
        }
        return result.Count > 0 ? result : null;
    }

    /// <summary>Decode the exact elements recorded as owners of a host's cut-out
    /// geometry steps. The result comes exclusively from GeomStepList phase arrays and
    /// GeomStep.m_pElem back-references; a null result means that the serialized queue
    /// could not be decoded completely up to the relevant steps.</summary>
    public static List<uint>? ExtractCuttingElementIds(
        byte[] d, int blockStart, uint dataSize, ushort classId)
        => ExtractCuttingElementIdsCore(
            d, blockStart, dataSize, classId, collectDiagnostic: false, out _);

    internal static List<uint>? ExtractCuttingElementIds(
        byte[] d, int blockStart, uint dataSize, ushort classId,
        out string? diagnostic)
        => ExtractCuttingElementIdsCore(
            d, blockStart, dataSize, classId, collectDiagnostic: true, out diagnostic);

    /// <summary>The cutters of <see cref="ExtractCuttingElementIds(byte[], int, uint, ushort)"/> plus every
    /// element the cut-out phases name, in step order: the cutter of each WallCutoutGStepBase
    /// (<c>Cutout</c>, m_instId) and the other host of each PairBaseGStep (CutPairGStep, CleanPairGStep, ...,
    /// m_otherId). Every tracked step must decode; otherwise null.</summary>
    public static List<uint>? ExtractCuttingElementIdsAndSteps(
        byte[] d, int blockStart, uint dataSize, ushort classId,
        out List<(ushort ClassId, int ElementId, bool Cutout)>? steps)
    {
        var listed = new HostCutSteps();
        var cutters = ExtractCuttingElementIdsCore(
            d, blockStart, dataSize, classId, collectDiagnostic: false, out _, listed);
        steps = cutters == null ? null : listed;
        return cutters;
    }

    /// <summary>The steps of <see cref="ExtractCuttingElementIdsAndSteps"/> for a block it cannot decode. A step that is
    /// not a cut-out one is first read with the counted history layout; the cut-out steps are read with the exact
    /// layouts (counted, compact or zero-id terminated), and the older steps of a wall persist either. When a reading
    /// fails, the steps before the failure are read again, one at a time and then in combinations, with the exact
    /// layouts (breadth first, a bounded number of attempts); the first reading that decodes every cut-out step wins.
    /// The caller validates the result against the host's references.</summary>
    public static List<(ushort ClassId, int ElementId, bool Cutout)>? ExtractCutOutStepsWithLayoutSearch(
        byte[] d, int blockStart, uint dataSize, ushort classId)
    {
        var pending = new Queue<(int[] Mode, int LastFlipped)>();
        pending.Enqueue(([], -1));
        for (int attempt = 0; attempt < MaxStepLayoutAttempts && pending.Count > 0; attempt++)
        {
            var (mode, lastFlipped) = pending.Dequeue();
            var search = new StepLayoutSearch { Mode = mode };
            var steps = new HostCutSteps();
            if (ExtractCuttingElementIdsCore(
                    d, blockStart, dataSize, classId, collectDiagnostic: false, out _, steps, search) != null)
                return steps;
            for (int step = lastFlipped + 1; step <= search.FailedOrdinal; step++)
            {
                // VerticalExtensionOfLayersGStep (4098) has a second tail layout; the other steps only the history one.
                foreach (int flip in StepLayoutFlips(search.ClassAt[step]))
                {
                    var next = new int[step + 1];
                    Array.Copy(mode, next, Math.Min(mode.Length, next.Length));
                    next[step] = flip;
                    pending.Enqueue((next, step));
                }
            }
        }
        return null;
    }

    /// <summary>The layouts a step of this class is tried with after the default: exact history tables (bit 0), counted
    /// m_otherId containers of a VerticalExtensionOfLayersGStep (bit 1), counted history of a JoinEndGStep (bit 2).</summary>
    private static int[] StepLayoutFlips(ushort stepClass) => stepClass switch
    {
        4098 => [1, 2, 3],
        2256 => [4, 8, 12],
        _ => [1],
    };

    private const int MaxStepLayoutAttempts = 96;

    /// <summary>Which of the not cut-out steps of the GeomStepList (in queue order) read their history tables with the
    /// exact layouts, and where the reading failed.</summary>
    private sealed class StepLayoutSearch
    {
        /// <summary>Per step: bit 0 = history tables in the exact layouts, bit 1 = counted m_otherId containers (4098).</summary>
        public int[] Mode = [];
        public int Ordinal;
        public int Current = -1;
        public int FailedOrdinal = -1;
        public List<ushort> ClassAt = new();
    }

    private static List<uint>? ExtractCuttingElementIdsCore(
        byte[] d, int blockStart, uint dataSize, ushort classId,
        bool collectDiagnostic, out string? diagnostic,
        HostCutSteps? steps = null,
        StepLayoutSearch? search = null)
    {
        diagnostic = null;
        if (!IsSubclassOf(classId, 363))
        {
            diagnostic = $"class {classId} is not a HostObj";
            return null;
        }
        var fields = SerializationFields(classId);
        if (fields == null)
        {
            diagnostic = $"schema {classId} is unavailable";
            return null;
        }
        int payloadStart = blockStart + NarrowHeader.FieldsOffset;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (payloadEnd > d.Length || payloadEnd - payloadStart < 6
            || BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize)
        {
            diagnostic = "invalid block bounds or footer";
            return null;
        }

        var cur = new Cursor
        {
            D = d,
            Pos = payloadStart,
            End = payloadEnd - 4,
            CutOutGeomStepQueueIndices = new(),
            GeomStepOwnerElementIds = new(),
            GeomStepCuttingElementIds = new(),
            GeomStepPairOtherIds = steps != null ? new() : null,
            CutTopologyTrace = collectDiagnostic ? new() : null,
            LayoutSearch = search != null,
        };
        var queue = new List<(ushort Cls, uint Id)>();
        bool sawGeomStepList = false;
        int lastRequiredStep = -1;
        string context = "root";
        int diagnosticQueueIndex = -1;

        try
        {
            foreach (var field in fields)
            {
                if (collectDiagnostic)
                    context = $"root {field.Declaring}.{field.Name}";
                ReadField(cur, field, queue, 0, null);
            }

            for (int queueIndex = 0; queueIndex < queue.Count; queueIndex++)
            {
                diagnosticQueueIndex = queueIndex;
                var (queuedClass, queuedId) = queue[queueIndex];
                cur.CurrentDeferredQueueIndex = queueIndex;
                cur.CurrentDeferredClassId = queuedClass;
                cur.CurrentJoinEndHasReverseHistory = false;
                cur.CurrentTrackedReverseHistoryPresent = false;
                cur.CurrentTrackedReverseHistoryEnd = -1;
                cur.CurrentTrackedCurveRecordSize = 20;
                if (collectDiagnostic)
                    context = $"queue[{queueIndex}] class {queuedClass}";
                if (ParamSetTags.TryGetValue(queuedClass, out var parameterStore))
                {
                    uint count = ReadU32(cur);
                    if (count > 100_000) throw Fail;
                    if (!collectDiagnostic && !CaptureAllFields)
                    {
                        SkipParameterStoreRows(cur, parameterStore.Kind, count);
                        continue;
                    }
                    var recordFields = SerializationFields(parameterStore.RecordClass)
                        ?? throw Fail;
                    for (uint index = 0; index < count; index++)
                        foreach (var recordField in recordFields)
                        {
                            if (collectDiagnostic)
                                context = $"queue[{queueIndex}] param[{index}] "
                                    + $"{recordField.Declaring}.{recordField.Name}";
                            ReadField(cur, recordField, new List<(ushort, uint)>(), 0, null);
                        }
                    continue;
                }

                var queuedFields = SerializationFields(queuedClass) ?? throw Fail;
                if (queuedClass == 2086)
                {
                    sawGeomStepList = true;
                    foreach (var queuedField in queuedFields)
                    {
                        if (collectDiagnostic)
                            context = $"queue[{queueIndex}] class {queuedClass} "
                                + $"{queuedField.Declaring}.{queuedField.Name}";
                        int phaseQueueStart = queue.Count;
                        if (queuedField.Declaring == 2086
                            && queuedField.Name is "m_bRepCutOutGList"
                                or "m_bRepPostCutOutGList")
                        {
                            ReadTrackedPointerContainer(cur, queue,
                                cur.CutOutGeomStepQueueIndices);
                            // Every pointer adds a new FIFO entry. The ID-only reader can
                            // finish before a trailing pair, but the step reader needs both.
                            for (int i = queue.Count - 1; i >= phaseQueueStart; i--)
                            {
                                if (steps == null && !IsSubclassOf(queue[i].Cls, 1793)) continue;
                                lastRequiredStep = i;
                                break;
                            }
                        }
                        else
                        {
                            ReadField(cur, queuedField, queue, 1, null);
                        }
                        if (queuedField.Declaring == 2086 && queue.Count > phaseQueueStart)
                            cur.CutTopologyTrace?.Add($"phase={queuedField.Name}:"
                                + string.Join(",", Enumerable.Range(phaseQueueStart,
                                        queue.Count - phaseQueueStart)
                                    .Select(index =>
                                        $"{index}:{queue[index].Cls}:{queue[index].Id}")));
                    }

                    // A cut-out phase containing only PairBase operations represents
                    // host-to-host joins. It is authoritative for opening topology too:
                    // without a WallCutoutGStepBase there is no inserted-element cutter,
                    // so falling back to the host's broad dependency list would invent
                    // void relationships for unrelated references.
                    if (lastRequiredStep < 0)
                    {
                        if (collectDiagnostic)
                            diagnostic = string.Join(" | ", cur.CutTopologyTrace ?? []);
                        return new List<uint>();
                    }
                    cur.CutTopologyTrace?.Add("cut-indices="
                        + string.Join(",", cur.CutOutGeomStepQueueIndices.OrderBy(index => index)
                            .Select(index => $"{index}:{queue[index].Cls}:{queue[index].Id}")));
                    continue;
                }

                bool trackedStep = cur.CutOutGeomStepQueueIndices.Contains(queueIndex);
                cur.CutTopologyTrace?.Add($"q{queueIndex}:{queuedClass}:{queuedId}:"
                    + $"tracked={trackedStep}");
                bool isGeomStep = sawGeomStepList && IsSubclassOf(queuedClass, 96);
                bool exactHistory = false;
                cur.CountedOtherIds = false;
                cur.CountedHistory = false;
                cur.JoinEndFullTail = false;
                if (search != null)
                {
                    search.Current = -1;
                    if (isGeomStep && !trackedStep)
                    {
                        search.Current = search.Ordinal++;
                        search.ClassAt.Add(queuedClass);
                        int mode = search.Current < search.Mode.Length ? search.Mode[search.Current] : 0;
                        exactHistory = (mode & 1) != 0;
                        cur.CountedOtherIds = (mode & 2) != 0;
                        cur.CountedHistory = (mode & 4) != 0;
                        cur.JoinEndFullTail = (mode & 8) != 0;
                    }
                }
                cur.CurrentGeomStepQueueIndex = trackedStep || exactHistory ? queueIndex : -1;
                foreach (var queuedField in queuedFields)
                {
                    if (collectDiagnostic)
                        context = $"queue[{queueIndex}] class {queuedClass} "
                            + $"{queuedField.Declaring}.{queuedField.Name}";
                    int fieldStart = cur.Pos;
                    ReadField(cur, queuedField, queue, 1, null);
                    if (queuedClass is 2256 or 4098)
                        cur.CutTopologyTrace?.Add($"q{queueIndex}:{queuedClass}:"
                            + $"{queuedField.Declaring}.{queuedField.Name}"
                            + $"@{fieldStart:X}->{cur.Pos:X}");
                }
                cur.CurrentGeomStepQueueIndex = -1;
                cur.CutTopologyTrace?.Add($"decoded={cur.GeomStepOwnerElementIds.Count}/"
                    + $"{cur.CutOutGeomStepQueueIndices.Count};cutters="
                    + cur.GeomStepCuttingElementIds.Count);

                // The owner and cutter maps are populated at the current queue index only.
                if (queueIndex != lastRequiredStep) continue;
                if (steps != null)
                {
                    // Step mode: every tracked step is decoded, then the steps are listed.
                    var tracked = cur.CutOutGeomStepQueueIndices.OrderBy(index => index).ToList();
                    if (sawGeomStepList && tracked.All(index =>
                            cur.GeomStepOwnerElementIds.ContainsKey(index)
                            && (!IsSubclassOf(queue[index].Cls, 1793)
                                || cur.GeomStepCuttingElementIds.ContainsKey(index))
                            && (!IsSubclassOf(queue[index].Cls, 678)
                                || cur.GeomStepPairOtherIds!.ContainsKey(index))))
                    {
                        foreach (int index in tracked)
                        {
                            steps.Classify(queue[index].Cls);
                            bool cutout = IsSubclassOf(queue[index].Cls, 1793);
                            if (cutout || IsSubclassOf(queue[index].Cls, 678))
                                steps.Add((queue[index].Cls, cutout
                                    ? cur.GeomStepCuttingElementIds[index] : cur.GeomStepPairOtherIds![index], cutout));
                        }
                        return tracked.Where(index => IsSubclassOf(queue[index].Cls, 1793))
                            .Select(index => cur.GeomStepCuttingElementIds[index])
                            .Where(elementId => elementId > 0)
                            .Select(elementId => (uint)elementId)
                            .Distinct()
                            .ToList();
                    }
                    continue;
                }

                // Only WallCutoutGStepBase.m_instId identifies an inserted element that
                // authors an opening. CutPairGStep is also stored in the cut-out phase,
                // but PairBaseGStep.m_otherId is the other host participating in a
                // wall/solid join and must not be indexed as a hosted cutter.
                var cutOperationIndices = cur.CutOutGeomStepQueueIndices
                    .Where(index => IsSubclassOf(queue[index].Cls, 1793))
                    .OrderBy(index => index)
                    .ToList();
                if (sawGeomStepList && cutOperationIndices.Count > 0
                    && cutOperationIndices.All(index =>
                        cur.GeomStepOwnerElementIds.ContainsKey(index)
                        && cur.GeomStepCuttingElementIds.ContainsKey(index)))
                {
                    var result = cutOperationIndices
                        .Select(index => cur.GeomStepCuttingElementIds[index])
                        .Where(elementId => elementId > 0)
                        .Select(elementId => (uint)elementId)
                        .Distinct()
                        .ToList();
                    if (collectDiagnostic)
                        diagnostic = string.Join(" | ", cur.CutTopologyTrace ?? []);
                    return result;
                }
            }
        }
        catch (DecodeFail)
        {
            // A failure inside a cut-out step (read with the exact layouts anyway) points at the steps read before it.
            if (search != null) search.FailedOrdinal = search.Current >= 0 ? search.Current : search.Ordinal - 1;
            if (!collectDiagnostic) return null;
            int byteStart = Math.Max(payloadStart, cur.Pos - 16);
            int byteCount = Math.Min(32, Math.Max(0, cur.End - byteStart));
            string bytes = Convert.ToHexString(d, byteStart, byteCount);
            string queueTail = string.Join(",",
                queue.TakeWhile((_, index) => index <= diagnosticQueueIndex)
                    .TakeLast(6).Select(item => item.Cls));
            string trace = string.Join(" | ", cur.CutTopologyTrace?.TakeLast(120)
                ?? Enumerable.Empty<string>());
            diagnostic = $"{context} at payload offset 0x{cur.Pos - payloadStart:X} "
                + $"of 0x{cur.End - payloadStart:X}; queue tail [{queueTail}]; "
                + $"bytes@0x{byteStart - payloadStart:X}={bytes}; trace {trace}";
            return null;
        }

        if (sawGeomStepList && cur.CutOutGeomStepQueueIndices.Count == 0)
            return new List<uint>();
        diagnostic = sawGeomStepList
            ? "deferred queue ended before every cut-out step was decoded"
            : "GeomStepList was not present in the deferred queue";
        return null;
    }

    /// <summary>One joined neighbour of a wall end: a record of the wall driver's
    /// m_controlJoinsSet, <c>pair&lt;int end, CDJoinInfo&gt;</c>, whose m_info lists
    /// <c>EndInfo(m_elemId, m_joinedEnd, m_bTangent)</c>.</summary>
    internal readonly record struct WallEndJoin(int End, int ElementId, int JoinedEnd, int JoinType);

    /// <summary>The control joins of a wall's own driver, read from the wall block. The root
    /// and the deferred queue are walked in order as in <c>ExtractWallJoinedToTop</c>:
    /// the single VWallDriver (class 4040) records CurveDriver.m_controlJoinsSet - per entry
    /// the EndInfo records of the inline CDJoinInfo, its m_wallJoinType and the wall end it
    /// belongs to. Every object queued after it up to the first geometry step must decode,
    /// and that step must be read with its exact layout (<see cref="TryReadExactWallGeomStep"/>):
    /// its history tables, version and back-reference land in place only if the driver was
    /// read in alignment. Null otherwise.</summary>
    internal static List<WallEndJoin>? ExtractWallEndJoins(
        byte[] d, int blockStart, uint dataSize, ushort classId, out string? failure)
    {
        failure = "framing";
        if (classId is not (3524 or 361)
            || blockStart < 0
            || dataSize > int.MaxValue
            || (long)blockStart + NarrowHeader.MinimumLength + dataSize > d.Length
            || dataSize < 6
            || BitConverter.ToUInt32(d, blockStart + NarrowHeader.SizeOffset) != dataSize
            || NarrowHeader.ClassTag(d, blockStart) != classId)
            return null;
        var fields = SerializationFields(classId);
        if (fields == null) return null;
        int payloadStart = blockStart + NarrowHeader.FieldsOffset;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize) return null;

        var cur = new Cursor
        {
            D = d,
            Pos = payloadStart,
            End = payloadEnd - 4,
            CutOutGeomStepQueueIndices = new(),
        };
        var queue = new List<(ushort Cls, uint Id)>();
        HashSet<int>? stepIndices = null;
        var decodedSteps = new HashSet<int>();
        uint? owner = null;
        List<WallEndJoin>? joins = null;
        try
        {
            failure = "root";
            foreach (var field in fields)
                ReadField(cur, field, queue, 0, null);

            for (int queueIndex = 0; queueIndex < queue.Count; queueIndex++)
            {
                ushort queuedClass = queue[queueIndex].Cls;
                cur.CurrentDeferredQueueIndex = queueIndex;
                cur.CurrentDeferredClassId = queuedClass;
                cur.CurrentJoinEndHasReverseHistory = false;
                cur.CurrentTrackedReverseHistoryPresent = false;
                cur.CurrentTrackedReverseHistoryEnd = -1;
                cur.CurrentTrackedCurveRecordSize = 20;
                if (ParamSetTags.TryGetValue(queuedClass, out var parameterStore))
                {
                    failure = "parameters";
                    uint count = ReadU32(cur);
                    if (count > 100_000) return null;
                    if (!CaptureAllFields)
                    {
                        SkipParameterStoreRows(cur, parameterStore.Kind, count);
                        continue;
                    }
                    var recordFields = SerializationFields(parameterStore.RecordClass);
                    if (recordFields == null) return null;
                    for (uint index = 0; index < count; index++)
                        foreach (var recordField in recordFields)
                            ReadField(cur, recordField, new List<(ushort, uint)>(), 0, null);
                    continue;
                }

                if (queuedClass == 2086)
                {
                    failure = "step list";
                    if (stepIndices != null) return null;
                    stepIndices = new HashSet<int>();
                    foreach (var listField in SerializationFields(2086) ?? throw Fail)
                    {
                        int before = queue.Count;
                        ReadField(cur, listField, queue, 1, null);
                        if (listField.Declaring != 2086
                            || listField.Name is not ("m_nonBRepGList" or "m_bRepFormGList"
                                or "m_bRepAdjustGList" or "m_bRepCutOutGList"
                                or "m_bRepPostCutOutGList" or "m_bRepTweakGList"))
                            continue;
                        for (int index = before; index < queue.Count; index++)
                        {
                            if (!IsSubclassOf(queue[index].Cls, 96)) return null;
                            stepIndices.Add(index);
                        }
                    }
                    continue;
                }

                if (IsSubclassOf(queuedClass, 96))
                {
                    failure = $"step {queuedClass}";
                    if (!TryReadExactWallGeomStep(cur, queuedClass,
                            out uint stepOwner, out _, out string? stepFailure, out _, out _))
                    {
                        failure = $"step {queuedClass} {stepFailure}";
                        return null;
                    }
                    if (owner is uint expected && expected != stepOwner)
                    {
                        failure = "owner";
                        return null;
                    }
                    owner = stepOwner;
                    decodedSteps.Add(queueIndex);
                }
                else
                {
                    failure = $"object {queuedClass}";
                    if (queuedClass == 4040)
                    {
                        if (joins != null) return null;
                        joins = cur.ControlJoins = new List<WallEndJoin>();
                    }
                    foreach (var queuedField in SerializationFields(queuedClass) ?? throw Fail)
                        ReadField(cur, queuedField, queue, 1, null);
                    cur.ControlJoins = null;
                }

                if (joins != null && decodedSteps.Count > 0)
                {
                    failure = null;
                    return joins;
                }
            }
            failure = joins == null ? "driver not reached" : "no step after the driver";
        }
        catch (DecodeFail) { return null; }
        return null;
    }

    /// <summary>Decides from a wall's own block whether it carries a top attachment, the
    /// serialized form of Revit's "Attach Top": a JoinToRoofGStep (class 2262) with
    /// <c>m_baseOrTop = 1</c> and at least one target id. The deferred queue is walked in
    /// order; every geometry step listed by the wall's GeomStepList is read with the exact
    /// per-class layout of <see cref="TryReadExactWallGeomStep"/> (any m_version of a class it reads), and all of them must share
    /// the wall's own back-reference. Returns null when the block, a step class or version,
    /// or any earlier deferred object cannot be read exactly; true/false otherwise.</summary>
    internal static bool? ExtractWallJoinedToTop(
        byte[] d, int blockStart, uint dataSize, ushort classId)
        => ExtractWallJoinedToTop(d, blockStart, dataSize, classId, out _);

    /// <inheritdoc cref="ExtractWallJoinedToTop(byte[], int, uint, ushort)"/>
    /// <param name="failure">Why no value was produced, for diagnostics.</param>
    internal static bool? ExtractWallJoinedToTop(
        byte[] d, int blockStart, uint dataSize, ushort classId, out string? failure)
        => ExtractWallJoinedToTop(d, blockStart, dataSize, classId, out failure, out _, out _);

    internal static bool? ExtractWallJoinedToTop(byte[] d, int blockStart, uint dataSize, ushort classId,
        out string? failure, out int[]? topTargetIds, out bool? joinedToBase)
    {
        topTargetIds = null;
        joinedToBase = null;
        failure = "framing";
        if (classId is not (3524 or 361)
            || blockStart < 0
            || dataSize > int.MaxValue
            || (long)blockStart + NarrowHeader.MinimumLength + dataSize > d.Length
            || dataSize < 6
            || BitConverter.ToUInt32(d, blockStart + NarrowHeader.SizeOffset) != dataSize
            || NarrowHeader.ClassTag(d, blockStart) != classId)
            return null;
        var fields = SerializationFields(classId);
        if (fields == null) return null;
        int payloadStart = blockStart + NarrowHeader.FieldsOffset;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize) return null;

        var cur = new Cursor
        {
            D = d,
            Pos = payloadStart,
            End = payloadEnd - 4,
            CutOutGeomStepQueueIndices = new(),
        };
        var queue = new List<(ushort Cls, uint Id)>();
        HashSet<int>? stepIndices = null;
        var decodedSteps = new HashSet<int>();
        uint? owner = null;
        bool joinedToTop = false;
        bool? attachedBelow = false; // null: a base attachment whose target is not valid
        List<int>? topTargets = null;
        try
        {
            failure = "root";
            foreach (var field in fields)
                ReadField(cur, field, queue, 0, null);

            for (int queueIndex = 0; queueIndex < queue.Count; queueIndex++)
            {
                ushort queuedClass = queue[queueIndex].Cls;
                cur.CurrentDeferredQueueIndex = queueIndex;
                cur.CurrentDeferredClassId = queuedClass;
                cur.CurrentJoinEndHasReverseHistory = false;
                cur.CurrentTrackedReverseHistoryPresent = false;
                cur.CurrentTrackedReverseHistoryEnd = -1;
                cur.CurrentTrackedCurveRecordSize = 20;
                if (ParamSetTags.TryGetValue(queuedClass, out var parameterStore))
                {
                    failure = "parameters";
                    uint count = ReadU32(cur);
                    if (count > 100_000) return null;
                    if (!CaptureAllFields)
                    {
                        SkipParameterStoreRows(cur, parameterStore.Kind, count);
                        continue;
                    }
                    var recordFields = SerializationFields(parameterStore.RecordClass);
                    if (recordFields == null) return null;
                    for (uint index = 0; index < count; index++)
                        foreach (var recordField in recordFields)
                            ReadField(cur, recordField, new List<(ushort, uint)>(), 0, null);
                    continue;
                }

                if (queuedClass == 2086)
                {
                    failure = "step list";
                    if (stepIndices != null) return null;
                    stepIndices = new HashSet<int>();
                    foreach (var listField in SerializationFields(2086) ?? throw Fail)
                    {
                        int before = queue.Count;
                        ReadField(cur, listField, queue, 1, null);
                        if (listField.Declaring != 2086
                            || listField.Name is not ("m_nonBRepGList" or "m_bRepFormGList"
                                or "m_bRepAdjustGList" or "m_bRepCutOutGList"
                                or "m_bRepPostCutOutGList" or "m_bRepTweakGList"))
                            continue;
                        for (int index = before; index < queue.Count; index++)
                        {
                            if (!IsSubclassOf(queue[index].Cls, 96)) return null;
                            stepIndices.Add(index);
                        }
                    }
                    if (stepIndices.Count == 0) { failure = null; joinedToBase = false; return false; }
                    continue;
                }

                if (IsSubclassOf(queuedClass, 96))
                {
                    int stepStart = cur.Pos - blockStart;
                    failure = $"step {queuedClass} @{stepStart}";
                    // The field walk of a file by its own layout reads the history tables of a step as the file stores them.
                    cur.CurrentGeomStepQueueIndex = queueIndex;
                    if (!TryReadExactWallGeomStep(cur, queuedClass,
                            out uint stepOwner, out bool stepJoinsTop, out string? stepFailure, out var targets,
                            out bool? stepJoinsBase, anyVersion: true))
                    {
                        failure = $"step {queuedClass} {stepFailure} @{stepStart}";
                        return null;
                    }
                    if (owner is uint expected && expected != stepOwner)
                    {
                        failure = "owner";
                        return null;
                    }
                    owner = stepOwner;
                    joinedToTop |= stepJoinsTop;
                    attachedBelow |= stepJoinsBase;
                    if (stepJoinsTop && stepIndices?.Contains(queueIndex) == true)
                    {
                        topTargets ??= [];
                        for (int i = 0; i < targets.Count; i++)
                            topTargets.Add(ReadIdAt(d, targets.Offset + IdBytes * i));
                    }
                    decodedSteps.Add(queueIndex);
                    if (stepIndices != null && stepIndices.IsSubsetOf(decodedSteps))
                    {
                        if (topTargets?.All(id => id > 0) == true)
                            topTargetIds = topTargets.Distinct().ToArray();
                        failure = null;
                        joinedToBase = attachedBelow;
                        return joinedToTop;
                    }
                    continue;
                }

                failure = $"object {queuedClass}";
                foreach (var queuedField in SerializationFields(queuedClass) ?? throw Fail)
                    ReadField(cur, queuedField, queue, 1, null);
            }
            failure = "steps not reached";
        }
        catch (DecodeFail) { return null; }
        return null;
    }

    /// <summary>Reads a material's own name: the MaterialElem root (class 2486) owns exactly
    /// one deferred Material (class 2479) through m_pMaterial, and Material.m_name is that
    /// object's first serialized field. The root and every deferred object queued before the
    /// Material are walked in order; the root's m_materialPathMap is read as its persisted
    /// map&lt;int, pair&lt;AString, int&gt;&gt;. Any failure yields null.</summary>
    internal static string? ExtractMaterialName(
        byte[] d, int blockStart, uint dataSize, ushort classId)
        => ExtractMaterialName(d, blockStart, dataSize, classId, out _);

    /// <inheritdoc cref="ExtractMaterialName(byte[], int, uint, ushort)"/>
    /// <param name="failure">Why no name was produced, for diagnostics.</param>
    internal static string? ExtractMaterialName(
        byte[] d, int blockStart, uint dataSize, ushort classId, out string? failure)
    {
        failure = "framing";
        if (classId != 2486
            || blockStart < 0
            || dataSize > int.MaxValue
            || (long)blockStart + NarrowHeader.MinimumLength + dataSize > d.Length
            || dataSize < 6
            || BitConverter.ToUInt32(d, blockStart + NarrowHeader.SizeOffset) != dataSize
            || NarrowHeader.ClassTag(d, blockStart) != classId)
            return null;
        var fields = SerializationFields(classId);
        var materialFields = SerializationFields(2479);
        if (fields == null || materialFields == null || materialFields.Count == 0
            || materialFields[0] is not { Declaring: 2479, Name: "m_name", Type: 8, Mods: 96 })
            return null;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize) return null;

        var cur = new Cursor { D = d, Pos = blockStart + NarrowHeader.FieldsOffset, End = payloadEnd - 4 };
        var queue = new List<(ushort Cls, uint Id)>();
        int materialIndex = -1;
        bool ownOwnerRead = false;
        try
        {
            foreach (var field in fields)
            {
                failure = $"root {field.Declaring}.{field.Name}";
                if (field is { Declaring: 37, Name: "m_id" })
                {
                    if (ownOwnerRead || field is not { Type: 14, Mods: 0, Ref: 20 }) return null;
                    int owner = ReadElementId(cur);
                    if (owner <= 0 || (uint)owner != BitConverter.ToUInt32(d, blockStart)) return null;
                    ownOwnerRead = true;
                    continue;
                }
                // MaterialElem.m_materialPathMap is a map<int, pair<AString, int>>
                // (classes 345/346); the field carries no item class, so read it here.
                if (field is { Declaring: 2486, Name: "m_materialPathMap", Type: 14, Mods: 80 })
                {
                    uint entries = ReadU32(cur);
                    if (entries == 0xFFFFFFFF) continue;
                    if (entries > 10_000) return null;
                    for (uint index = 0; index < entries; index++)
                    {
                        ReadI32(cur);
                        ReadStringBytes(cur);
                        ReadI32(cur);
                    }
                    continue;
                }
                int before = queue.Count;
                ReadField(cur, field, queue, 0, null);
                if (field is not { Declaring: 2486, Name: "m_pMaterial" }) continue;
                if (queue.Count != before + 1 || queue[before].Cls != 2479) return null;
                materialIndex = before;
            }
            if (materialIndex < 0 || !ownOwnerRead) return null;

            for (int queueIndex = 0; queueIndex < materialIndex; queueIndex++)
            {
                ushort queuedClass = queue[queueIndex].Cls;
                failure = $"object {queuedClass} @{cur.Pos - blockStart}";
                if (ParamSetTags.TryGetValue(queuedClass, out var parameterStore))
                {
                    uint count = ReadU32(cur);
                    if (count > 100_000) return null;
                    var recordFields = SerializationFields(parameterStore.RecordClass);
                    if (recordFields == null) return null;
                    for (uint index = 0; index < count; index++)
                        foreach (var recordField in recordFields)
                            ReadField(cur, recordField, new List<(ushort, uint)>(), 0, null);
                    continue;
                }
                foreach (var queuedField in SerializationFields(queuedClass) ?? throw Fail)
                    ReadField(cur, queuedField, queue, 1, null);
            }
            failure = "name";
            string name = ReadString(cur);
            if (string.IsNullOrEmpty(name)) return null;
            failure = null;
            return name;
        }
        catch (DecodeFail) { return null; }
    }

    internal static (double BaseFeet, int MaterialId)? ExtractSiteCutGraphics(
        byte[] data, int start, uint size, ushort classId, out (int Method, int Units)? bearing)
    {
        bearing = null;
        const ushort trueNorth = 4007;
        if (classId != trueNorth || !HasExactOwnElementRoot(data, start, size, classId)) return null;
        var fields = SerializationFields(classId)!;
        if (!HasExactSchemaField(fields, 37, "m_famId", 14, 0, 20)
            || !HasExactSchemaField(fields, trueNorth, "m_pocheDepth", 7, 0, null)
            || !HasExactSchemaField(fields, trueNorth, "m_siteCutMaterialId", 14, 0, 20)) return null;

        var cursor = new Cursor { D = data, Pos = start + NarrowHeader.FieldsOffset, End = start + NarrowHeader.ClassOffset + (int)size };
        var queue = new List<(ushort Cls, uint Id)>();
        double baseFeet = double.NaN;
        int materialId = -1, method = -1, units = -1;
        try
        {
            foreach (var field in fields)
            {
                if (field is { Declaring: 37, Name: "m_famId" })
                {
                    // Embedded families have their own TrueNorth settings.
                    if (ReadElementId(cursor) != -1) return null;
                }
                else if (field is { Declaring: trueNorth, Name: "m_pocheDepth" })
                    baseFeet = ReadF64(cursor);
                else if (field is { Declaring: trueNorth, Name: "m_siteCutMaterialId" })
                    materialId = ReadElementId(cursor);
                else if (field is { Declaring: trueNorth, Name: "m_propertyBearingMethod", Type: 4, Mods: 0 })
                    method = ReadI32(cursor);
                else if (field is { Declaring: trueNorth, Name: "m_propertyBearingUnits", Type: 4, Mods: 0 })
                    units = ReadI32(cursor);
                else
                    ReadField(cursor, field, queue, 0, null);
            }
        }
        catch (DecodeFail) { return null; }
        if (method >= 0 && units >= 0) bearing = (method, units);
        return double.IsFinite(baseFeet) && materialId > 0 ? (baseFeet, materialId) : null;
    }

    /// <summary>One line family of a fill pattern: its angle (radians), origin, shift (along the line) and
    /// offset (between lines) in the pattern's own feet, and its repeating dash list (dash, gap, ...; a zero
    /// dash is a dot).</summary>
    internal sealed record PatternGrid(double Angle, double OriginX, double OriginY, double Shift, double Offset,
        double[] Segments, int Target = -1, int Orientation = -1);

    /// <summary>Reads a material's cut and surface fill patterns: the MaterialElem root (class 2486) owns one
    /// deferred Material (class 2479) through m_pMaterial, whose m_cutPatternId and m_surfacePatternId name the
    /// pattern elements. Both ids are -1 when the material has no pattern of that kind. False when anything
    /// fails to decode.</summary>
    internal static bool TryExtractMaterialPatterns(
        byte[] d, int blockStart, uint dataSize, ushort classId, out int cutPatternId, out int surfacePatternId,
        out int? surfacePatternColor, out int? cutPatternColor)
    {
        cutPatternId = surfacePatternId = -1;
        surfacePatternColor = cutPatternColor = null;
        if (classId != 2486
            || blockStart < 0
            || dataSize > int.MaxValue
            || (long)blockStart + NarrowHeader.MinimumLength + dataSize > d.Length
            || dataSize < 6
            || BitConverter.ToUInt32(d, blockStart + NarrowHeader.SizeOffset) != dataSize
            || NarrowHeader.ClassTag(d, blockStart) != classId)
            return false;
        var fields = SerializationFields(classId);
        var materialFields = SerializationFields(2479);
        if (fields == null || materialFields == null) return false;
        if (!materialFields.Any(f => f is { Declaring: 2479, Name: "m_surfacePatternId" })) return false;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize) return false;

        var cur = new Cursor { D = d, Pos = blockStart + NarrowHeader.FieldsOffset, End = payloadEnd - 4 };
        var queue = new List<(ushort Cls, uint Id)>();
        int materialIndex = -1;
        bool ownOwnerRead = false;
        try
        {
            foreach (var field in fields)
            {
                if (field is { Declaring: 37, Name: "m_id" })
                {
                    if (ownOwnerRead || field is not { Type: 14, Mods: 0, Ref: 20 }) return false;
                    int owner = ReadElementId(cur);
                    if (owner <= 0 || (uint)owner != BitConverter.ToUInt32(d, blockStart)) return false;
                    ownOwnerRead = true;
                    continue;
                }
                if (field is { Declaring: 2486, Name: "m_materialPathMap", Type: 14, Mods: 80 })
                {
                    SkipMaterialPathMap(cur);
                    continue;
                }
                int before = queue.Count;
                ReadField(cur, field, queue, 0, null);
                if (field is not { Declaring: 2486, Name: "m_pMaterial" }) continue;
                if (queue.Count != before + 1 || queue[before].Cls != 2479) return false;
                materialIndex = before;
            }
            if (materialIndex < 0 || !ownOwnerRead) return false;
            SkipQueuedObjects(cur, queue, materialIndex);
            foreach (var field in materialFields)
            {
                if (field is { Declaring: 2479, Name: "m_cutPatternId", Type: 14, Mods: 0, Ref: 20 })
                {
                    cutPatternId = ReadElementId(cur);
                    continue;
                }
                if (field is { Declaring: 2479, Name: "m_cutPatternColor", Type: 5, Mods: 0 })
                {
                    cutPatternColor = ReadI32(cur);
                    continue;
                }
                if (field is { Declaring: 2479, Name: "m_surfacePatternId", Type: 14, Mods: 0, Ref: 20 })
                {
                    surfacePatternId = ReadElementId(cur);
                    continue;
                }
                if (field is { Declaring: 2479, Name: "m_surfacePatternColor", Type: 5, Mods: 0 })
                {
                    surfacePatternColor = ReadI32(cur);
                    return true;
                }
                ReadField(cur, field, queue, 1, null);
            }
            return false;
        }
        catch (DecodeFail) { return false; }
    }

    /// <summary>The m_materialPathMap of a MaterialElem (map&lt;int, pair&lt;AString, int&gt;&gt;): read as its
    /// stored entries, the field carries no item class.</summary>
    private static void SkipMaterialPathMap(Cursor cur)
    {
        uint entries = ReadU32(cur);
        if (entries == 0xFFFFFFFF) return;
        if (entries > 10_000) throw Fail;
        for (uint index = 0; index < entries; index++)
        {
            ReadI32(cur);
            ReadString(cur);
            ReadI32(cur);
        }
    }

    /// <summary>Walks the deferred objects queued before <paramref name="stopIndex"/>, so the cursor reaches the
    /// object whose fields the caller wants to read next. Parameter-set stores are read as their own records.</summary>
    private static void SkipQueuedObjects(Cursor cur, List<(ushort Cls, uint Id)> queue, int stopIndex, int startIndex = 0)
    {
        for (int queueIndex = startIndex; queueIndex < stopIndex; queueIndex++)
        {
            ushort queuedClass = queue[queueIndex].Cls;
            if (ParamSetTags.TryGetValue(queuedClass, out var parameterStore))
            {
                uint count = ReadU32(cur);
                if (count > 100_000) throw Fail;
                var recordFields = SerializationFields(parameterStore.RecordClass);
                if (recordFields == null) throw Fail;
                for (uint index = 0; index < count; index++)
                    foreach (var recordField in recordFields)
                        ReadField(cur, recordField, new List<(ushort, uint)>(), 0, null);
                continue;
            }
            foreach (var queuedField in SerializationFields(queuedClass) ?? throw Fail)
                ReadField(cur, queuedField, queue, 1, null);
        }
    }

    /// <summary>Reads a fill pattern: the FillPatternElem root (class 1851) owns one deferred FillPattern
    /// (class 1849) through m_pFillPattern, whose m_gridsArr queues the FillGrid objects (class 1848) that carry
    /// each line family's angle, origin, shift/offset and dash list. False when anything fails to decode.</summary>
    internal static bool TryExtractFillPattern(
        byte[] d, int blockStart, uint dataSize, ushort classId,
        out string? name, out List<PatternGrid>? grids)
    {
        name = null;
        grids = null;
        if (classId != 1851
            || blockStart < 0
            || dataSize > int.MaxValue
            || (long)blockStart + NarrowHeader.MinimumLength + dataSize > d.Length
            || dataSize < 6
            || BitConverter.ToUInt32(d, blockStart + NarrowHeader.SizeOffset) != dataSize
            || NarrowHeader.ClassTag(d, blockStart) != classId)
            return false;
        var rootFields = SerializationFields(classId);
        var patternFields = SerializationFields(1849);
        var gridFields = SerializationFields(1848);
        if (rootFields == null || patternFields == null || gridFields == null) return false;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize) return false;

        var cur = new Cursor { D = d, Pos = blockStart + NarrowHeader.FieldsOffset, End = payloadEnd - 4 };
        var queue = new List<(ushort Cls, uint Id)>();
        int patternIndex = -1;
        bool ownOwnerRead = false;
        try
        {
            foreach (var field in rootFields)
            {
                if (field is { Declaring: 37, Name: "m_id" })
                {
                    if (ownOwnerRead || field is not { Type: 14, Mods: 0, Ref: 20 }) return false;
                    int owner = ReadElementId(cur);
                    if (owner <= 0 || (uint)owner != BitConverter.ToUInt32(d, blockStart)) return false;
                    ownOwnerRead = true;
                    continue;
                }
                int before = queue.Count;
                ReadField(cur, field, queue, 0, null);
                if (field is not { Declaring: 1851, Name: "m_pFillPattern" }) continue;
                if (queue.Count != before + 1 || queue[before].Cls != 1849) return false;
                patternIndex = before;
            }
            if (patternIndex < 0 || !ownOwnerRead) return false;
            SkipQueuedObjects(cur, queue, patternIndex);

            int gridCount = -1, target = -1, orientation = -1;
            foreach (var field in patternFields)
            {
                if (field is { Declaring: 1849, Name: "m_gridsArr", Type: 14, Mods: 81 })
                {
                    int start = cur.Pos, before = queue.Count;
                    ReadField(cur, field, queue, 1, null);
                    gridCount = queue.Count - before;
                    if (cur.Pos - start < 4 || BitConverter.ToUInt32(d, start) != (uint)gridCount)
                        return false;
                }
                else if (field is { Declaring: 1849, Name: "m_name", Type: 8, Mods: 96 })
                    name = ReadString(cur);
                else if (field is { Declaring: 1849, Name: "m_scale", Type: 7, Mods: 0 })
                    ReadF64(cur);
                else if (field is { Declaring: 1849, Name: "m_windowSize", Type: 7, Mods: 0 })
                    ReadF64(cur);
                else if (field is { Declaring: 1849, Name: "m_fpTarget", Type: 4, Mods: 0 })
                    target = ReadI32(cur);
                else if (field is { Declaring: 1849, Name: "m_fpOrientation", Type: 4, Mods: 0 })
                    orientation = ReadI32(cur);
                else
                    ReadField(cur, field, queue, 1, null);
            }
            if (gridCount < 0) return false;

            // The queued children are read in the stream order the pointers were seen: a CellList may have
            // queued a PatternHelper before the grids, so skip every non-FillGrid object up to the last grid.
            var result = new List<PatternGrid>(gridCount);
            for (int queueIndex = patternIndex + 1; queueIndex < queue.Count && result.Count < gridCount; queueIndex++)
            {
                if (queue[queueIndex].Cls != 1848)
                {
                    foreach (var queuedField in SerializationFields(queue[queueIndex].Cls) ?? throw Fail)
                        ReadField(cur, queuedField, queue, 1, null);
                    continue;
                }
                double angle = 0, ox = 0, oy = 0, shift = 0, offset = 0;
                double[] segments = [];
                foreach (var field in gridFields)
                {
                    if (field is { Declaring: 1848, Name: "m_angle", Type: 7, Mods: 0 })
                        angle = ReadF64(cur);
                    else if (field is { Declaring: 1848, Name: "m_origin", Type: 7, Mods: 16 })
                    {
                        ox = ReadF64(cur);
                        oy = ReadF64(cur);
                    }
                    else if (field is { Declaring: 1848, Name: "m_deltas", Type: 7, Mods: 16 })
                    {
                        shift = ReadF64(cur);
                        offset = ReadF64(cur);
                    }
                    else if (field is { Declaring: 1848, Name: "m_segs", Type: 7, Mods: 80 })
                    {
                        uint count = ReadU32(cur);
                        if (count == 0xFFFFFFFF) { segments = []; }
                        else if (count > 1000) return false;
                        else
                        {
                            segments = new double[count];
                            for (uint segIndex = 0; segIndex < count; segIndex++)
                                segments[segIndex] = ReadF64(cur);
                        }
                    }
                    else
                        ReadField(cur, field, queue, 1, null);
                }
                result.Add(new PatternGrid(angle, ox, oy, shift, offset, segments, target, orientation));
            }
            if (result.Count != gridCount) return false;
            grids = result;
            return name != null;
        }
        catch (DecodeFail) { return false; }
    }

    /// <summary>Reads a plan view's view range: PlanViewRange2 (class 2974) stores five offsets in feet (the cut
    /// plane, the top clip, the bottom clip, the view depth, and one reserved) and five level ids they are
    /// measured from. The level ids are read as the plain ElementIds Revit stores; a missing (-1) level means the
    /// plane follows the view's own level.</summary>
    internal static bool TryExtractPlanViewRange(
        byte[] d, int blockStart, uint dataSize, ushort classId, out double[] offsets, out int[] levelIds)
    {
        offsets = [];
        levelIds = [];
        if (classId != 2974
            || blockStart < 0
            || dataSize > int.MaxValue
            || (long)blockStart + NarrowHeader.MinimumLength + dataSize > d.Length
            || dataSize < 6
            || BitConverter.ToUInt32(d, blockStart + NarrowHeader.SizeOffset) != dataSize
            || NarrowHeader.ClassTag(d, blockStart) != classId)
            return false;
        var fields = SerializationFields(classId);
        if (fields == null) return false;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize) return false;
        var cur = new Cursor { D = d, Pos = blockStart + NarrowHeader.FieldsOffset, End = payloadEnd - 4 };
        var queue = new List<(ushort Cls, uint Id)>();
        var readOffsets = new double[5];
        var readLevels = new int[5];
        int offsetIndex = 0, levelIndex = 0;
        try
        {
            foreach (var field in fields)
            {
                // Releases from 2023 store the same five positions under the view-depth names (sch: 2974 has only these two fields).
                if (field is { Declaring: 2974, Name: "m_offsets" or "~m_viewDepthPlaneOffsets", Type: 7, Mods: 16 })
                {
                    for (int i = 0; i < 5; i++)
                        readOffsets[offsetIndex++] = ReadF64(cur);
                }
                else if (field is { Declaring: 2974, Name: "m_levelIds" or "~m_viewDepthPlaneLevelIds", Type: 14, Mods: 16 })
                {
                    for (int i = 0; i < 5; i++)
                        readLevels[levelIndex++] = ReadElementId(cur);
                }
                else
                    ReadField(cur, field, queue, 1, null);
            }
            if (offsetIndex != 5 || levelIndex != 5) return false;
            offsets = readOffsets;
            levelIds = readLevels;
            return true;
        }
        catch (DecodeFail) { return false; }
    }

    /// <summary>Scans a view's block for its PlanViewRange2 record when the generic deferred walk stops at a
    /// class it cannot decode (the view's display settings). The record is five doubles (feet) followed by five
    /// level ids; the ids are validated as -1 or plausible element ids with at least three equal, and every
    /// offset as finite and bounded, so a random byte pattern does not pass. A view whose cut and top planes are
    /// measured from one level and its bottom and depth from another stores two pairs of equal ids
    /// ([a, a, b, b, -1], both levels real); that shape matches far more byte patterns, so it is accepted only
    /// when no record of the first shape is in the block. shortcut: the record is found by its shape, not by
    /// decoding the display-settings class that precedes it; decode that class to replace both passes.</summary>
    internal static bool TryScanPlanViewRange(
        byte[] d, int blockStart, uint dataSize, out double[] offsets, out int[] levelIds)
    {
        offsets = [];
        levelIds = [];
        if (blockStart < 0 || dataSize > int.MaxValue || (long)blockStart + NarrowHeader.MinimumLength + dataSize > d.Length) return false;
        int start = blockStart + NarrowHeader.FieldsOffset;
        int end = blockStart + NarrowHeader.MinimumLength + (int)dataSize - 4;
        int idBytes = IdBytes;
        bool ownLayout = FileViewActive;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int pos = start + 40; pos + 5 * idBytes <= end; pos++)
            {
                var ids = new int[5];
                int equalRun = 1, bestRun = 1;
                bool valid = true;
                for (int i = 0; i < 5; i++)
                {
                    // A file of 8-byte identifiers stores each level id in eight bytes (the scan must not allocate keys).
                    if (!TryPeekIdAt(d, pos + i * idBytes, out int id) || id != -1 && !IsElementKey(id)) { valid = false; break; }
                    ids[i] = id;
                    if (i > 0)
                    {
                        equalRun = id == ids[i - 1] ? equalRun + 1 : 1;
                        if (equalRun > bestRun) bestRun = equalRun;
                    }
                }
                if (!valid) continue;
                bool shape = pass == 0 ? bestRun >= 3
                    : ids[0] > 0 && ids[0] == ids[1] && ids[2] > 0 && ids[2] == ids[3] && ids[4] == -1;
                if (!shape) continue;
                var readOffsets = new double[5];
                for (int i = 0; i < 5; i++)
                {
                    double value = BitConverter.ToDouble(d, pos - 40 + i * 8);
                    if (double.IsNaN(value) || double.IsInfinity(value) || Math.Abs(value) > 1000) { valid = false; break; }
                    // Bytes of other fields read as a double are mostly a number no plane has, below a millionth of a foot.
                    if (ownLayout && value != 0 && Math.Abs(value) < 1e-6) { valid = false; break; }
                    readOffsets[i] = value;
                }
                if (!valid) continue;
                offsets = readOffsets;
                levelIds = ids;
                return true;
            }
        }
        return false;
    }

    /// <summary>Reads a graphics style: the GStyleElem root (class 2050) owns exactly one deferred GStyle (class 2046)
    /// through m_pGStyle, and GStyle.m_materialElemId is one of its serialized fields;
    /// the root names the category of the style in m_categoryId. The root and
    /// every deferred object queued before the GStyle are walked in order, as for
    /// <see cref="ExtractMaterialName(byte[], int, uint, ushort)"/>. <paramref name="materialId"/> is the stored
    /// ElementId (-1 or 0 when the style has no material); false when anything fails to decode.</summary>
    internal static bool TryExtractGraphicsStyle(
        byte[] d, int blockStart, uint dataSize, ushort classId, out int categoryId, out int materialId)
    {
        bool ok = TryExtractGraphicsStyleFull(d, blockStart, dataSize, classId,
            out categoryId, out _, out _, out _, out _, out _, out materialId);
        if (!ok) { categoryId = 0; materialId = 0; }
        return ok;
    }

    /// <summary>Reads the full Object Styles row of a graphics style: the category, owner (-1 is the document's own
    /// style for the category), projection/cut type and the pen (number, color 0xBBGGRR, line pattern id) of the
    /// deferred GStyle, plus its material. False when anything fails to decode.</summary>
    internal static bool TryExtractGraphicsStyleFull(
        byte[] d, int blockStart, uint dataSize, ushort classId,
        out int categoryId, out int ownerId, out int gstyleType,
        out int penNumber, out int color, out int linePatternId, out int materialId)
    {
        categoryId = ownerId = gstyleType = penNumber = color = linePatternId = materialId = 0;
        if (classId != 2050
            || blockStart < 0
            || dataSize > int.MaxValue
            || (long)blockStart + NarrowHeader.MinimumLength + dataSize > d.Length
            || dataSize < 6
            || BitConverter.ToUInt32(d, blockStart + NarrowHeader.SizeOffset) != dataSize
            || NarrowHeader.ClassTag(d, blockStart) != classId)
            return false;
        var fields = SerializationFields(classId);
        var styleFields = SerializationFields(2046);
        if (fields == null || styleFields == null
            || !styleFields.Any(field => field is { Declaring: 2046, Name: "m_materialElemId", Type: 14, Mods: 0, Ref: 20 })
            || !styleFields.Any(field => field is { Declaring: 2046, Name: "m_penNumber", Type: 4, Mods: 0 })
            || !styleFields.Any(field => field is { Declaring: 2046, Name: "m_color", Type: 5, Mods: 0 })
            || !styleFields.Any(field => field is { Declaring: 2046, Name: "m_linePatternId", Type: 14, Mods: 0, Ref: 20 })
            || fields.Count(field => field is { Declaring: 2050, Name: "m_pGStyle", Type: 14, Mods: 1 }) != 1)
            return false;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize) return false;

        var cur = new Cursor { D = d, Pos = blockStart + NarrowHeader.FieldsOffset, End = payloadEnd - 4 };
        var queue = new List<(ushort Cls, uint Id)>();
        int styleIndex = -1;
        try
        {
            bool categoryRead = false, ownerRead = false, typeRead = false;
            foreach (var field in fields)
            {
                if (field is { Declaring: 2050, Name: "m_categoryId" })
                {
                    if (field is not { Type: 14, Mods: 0, Ref: 20 }) return false;
                    categoryId = ReadElementId(cur);
                    categoryRead = true;
                    continue;
                }
                if (field is { Declaring: 2050, Name: "m_ownerId" })
                {
                    if (field is not { Type: 14, Mods: 0, Ref: 20 }) return false;
                    ownerId = ReadElementId(cur);
                    ownerRead = true;
                    continue;
                }
                if (field is { Declaring: 2050, Name: "m_gstyleType" })
                {
                    if (field is not { Type: 4, Mods: 0 }) return false;
                    gstyleType = ReadI32(cur);
                    typeRead = true;
                    continue;
                }
                int before = queue.Count;
                ReadField(cur, field, queue, 0, null);
                if (field is not { Declaring: 2050, Name: "m_pGStyle" }) continue;
                if (queue.Count != before + 1 || queue[before].Cls != 2046) return false;
                styleIndex = before;
            }
            if (styleIndex < 0 || !categoryRead || !ownerRead || !typeRead) return false;

            for (int queueIndex = 0; queueIndex < styleIndex; queueIndex++)
            {
                ushort queuedClass = queue[queueIndex].Cls;
                if (ParamSetTags.TryGetValue(queuedClass, out var parameterStore))
                {
                    uint count = ReadU32(cur);
                    if (count > 100_000) return false;
                    var recordFields = SerializationFields(parameterStore.RecordClass);
                    if (recordFields == null) return false;
                    for (uint index = 0; index < count; index++)
                        foreach (var recordField in recordFields)
                            ReadField(cur, recordField, new List<(ushort, uint)>(), 0, null);
                    continue;
                }
                foreach (var queuedField in SerializationFields(queuedClass) ?? throw Fail)
                    ReadField(cur, queuedField, queue, 1, null);
            }

            bool read = false;
            foreach (var styleField in styleFields)
            {
                if (styleField is { Declaring: 2046, Name: "m_penNumber" })
                {
                    if (styleField is not { Type: 4, Mods: 0 }) return false;
                    penNumber = ReadI32(cur);
                }
                else if (styleField is { Declaring: 2046, Name: "m_color" })
                {
                    if (styleField is not { Type: 5, Mods: 0 }) return false;
                    color = unchecked((int)ReadU32(cur));
                }
                else if (styleField is { Declaring: 2046, Name: "m_linePatternId" })
                {
                    if (styleField is not { Type: 14, Mods: 0, Ref: 20 }) return false;
                    linePatternId = ReadElementId(cur);
                }
                else if (styleField is { Declaring: 2046, Name: "m_materialElemId" })
                {
                    materialId = ReadElementId(cur);
                    read = true;
                }
                else ReadField(cur, styleField, queue, 1, null);
            }
            return read;
        }
        catch (DecodeFail) { return false; }
    }

    /// <summary>Reads a Line Weights table: the PenWidthTableElem root (class 2948) owns exactly one deferred
    /// PenWidthTable (class 2947) through m_pPenWidthTable. The model rows map the inverted scale (100 for 1:100)
    /// to the 16 pen widths in feet; the draft pens are the annotation widths. False when anything fails to decode.</summary>
    internal static bool TryExtractPenWidthTable(
        byte[] d, int blockStart, uint dataSize, ushort classId,
        out Dictionary<int, double[]> modelRows, out double[] draftPens)
    {
        modelRows = new();
        draftPens = [];
        if (classId != 2948
            || blockStart < 0
            || dataSize > int.MaxValue
            || (long)blockStart + NarrowHeader.MinimumLength + dataSize > d.Length
            || dataSize < 6
            || BitConverter.ToUInt32(d, blockStart + NarrowHeader.SizeOffset) != dataSize
            || NarrowHeader.ClassTag(d, blockStart) != classId)
            return false;
        var fields = SerializationFields(classId);
        var tableFields = SerializationFields(2947);
        var rowFields = SerializationFields(2946);
        if (fields == null || tableFields == null || rowFields == null
            || fields.Count(field => field is { Declaring: 2948, Name: "m_pPenWidthTable", Type: 14, Mods: 1 }) != 1
            || !tableFields.Any(field => field is { Declaring: 2947, Name: "m_modelPenInfo", Type: 14, Mods: 80, Ref: 2946 })
            || !tableFields.Any(field => field is { Declaring: 2947, Name: "m_draftPenInfo", Type: 14, Mods: 0, Ref: 2946 })
            || !rowFields.Any(field => field is { Declaring: 2946, Name: "m_invertedScale", Type: 4, Mods: 0 })
            || !rowFields.Any(field => field is { Declaring: 2946, Name: "m_pens", Type: 7, Mods: 80 }))
            return false;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize) return false;

        var cur = new Cursor { D = d, Pos = blockStart + NarrowHeader.FieldsOffset, End = payloadEnd - 4 };
        var queue = new List<(ushort Cls, uint Id)>();
        int tableIndex = -1;
        try
        {
            foreach (var field in fields)
            {
                int before = queue.Count;
                ReadField(cur, field, queue, 0, null);
                if (field is not { Declaring: 2948, Name: "m_pPenWidthTable" }) continue;
                if (queue.Count != before + 1 || queue[before].Cls != 2947) return false;
                tableIndex = before;
            }
            if (tableIndex < 0) return false;

            for (int queueIndex = 0; queueIndex < tableIndex; queueIndex++)
            {
                ushort queuedClass = queue[queueIndex].Cls;
                if (ParamSetTags.TryGetValue(queuedClass, out var parameterStore))
                {
                    uint count = ReadU32(cur);
                    if (count > 100_000) return false;
                    var recordFields = SerializationFields(parameterStore.RecordClass);
                    if (recordFields == null) return false;
                    for (uint index = 0; index < count; index++)
                        foreach (var recordField in recordFields)
                            ReadField(cur, recordField, new List<(ushort, uint)>(), 0, null);
                    continue;
                }
                foreach (var queuedField in SerializationFields(queuedClass) ?? throw Fail)
                    ReadField(cur, queuedField, queue, 1, null);
            }

            var rows = new Dictionary<int, double[]>();
            double[] draft = [];
            bool draftRead = false;
            foreach (var tableField in tableFields)
            {
                if (tableField is { Declaring: 2947, Name: "m_modelPenInfo" })
                {
                    uint count = ReadU32(cur);
                    if (count == 0xFFFFFFFF) count = 0;
                    if (count > 1000) return false;
                    for (uint i = 0; i < count; i++)
                    {
                        if (!TryReadPenRow(cur, out int inverted, out double[] pens)) return false;
                        rows[inverted] = pens;
                    }
                }
                else if (tableField is { Declaring: 2947, Name: "m_draftPenInfo" })
                {
                    if (!TryReadPenRow(cur, out _, out double[] pens)) return false;
                    draft = pens;
                    draftRead = true;
                }
                else if (tableField is { Declaring: 2947, Name: "m_perspectiveModelPenInfo" })
                {
                    if (!TryReadPenRow(cur, out _, out _)) return false;
                }
                else ReadField(cur, tableField, queue, 1, null);
            }
            if (rows.Count == 0 || !draftRead) return false;
            modelRows = rows;
            draftPens = draft;
            return true;
        }
        catch (DecodeFail) { return false; }
    }

    private static bool TryReadPenRow(Cursor cur, out int invertedScale, out double[] pens)
    {
        invertedScale = 0;
        pens = [];
        // PenInfoForScale: m_invertedScale (i32) then m_pens (counted f64 array).
        invertedScale = ReadI32(cur);
        uint count = ReadU32(cur);
        if (count == 0xFFFFFFFF) count = 0;
        if (count > 100) return false;
        var widths = new double[count];
        for (uint i = 0; i < count; i++) widths[i] = ReadF64(cur);
        pens = widths;
        return true;
    }

    /// <summary>A line of a title block family symbol, in symbol feet: the segment and the graphics style
    /// element that inks it (Title Blocks Wide/Medium/Narrow Lines).</summary>
    internal sealed record TitleBlockLine(double X0, double Y0, double X1, double Y1, int StyleId);

    /// <summary>A fixed text of a title block family symbol, in symbol feet: the anchor, the box height and width,
    /// the alignment flags, the base direction and the RTF bytes.</summary>
    internal sealed record TitleBlockText(double Ox, double Oy, double Oz, double Hx, double Hy, double Bx, double By,
        double Height, double Width, int AttrId, int Flags, byte[] Rtf);

    /// <summary>A label of a title block family symbol, in symbol feet: the anchor, the box, the flags, the base
    /// direction and the parameter it prints (a BuiltInParameter id) with its prefix, suffix and sample text.</summary>
    internal sealed record TitleBlockLabel(double Ox, double Oy, double Oz, double Hx, double Hy, double Bx, double By,
        double Height, double Width, int AttrId, int Flags, int ParamId, string Prefix, string Suffix,
        UnitFormatOption? SingleParameterFormat = null, bool Wrap = false)
    {
        internal IReadOnlyList<TagLabelParameter>? Parameters { get; init; }
    }

    internal sealed record TagLabelParameter(int ParamId, string Prefix, string Suffix, UnitFormatOption? Format,
        int LeadingSpaces, bool LeadingLineBreak, bool SecondarySource);

    /// <summary>A schedule instance placed on a sheet: the DBViewSchedule it shows and its top-left origin in
    /// sheet feet.</summary>
    internal sealed record ScheduleInstancePlacement(int ScheduleId, double Ox, double Oy);

    /// <summary>Reads the revision ids explicitly present on a sheet from its DBViewDrafting block (class 995):
    /// m_explicitlyPresentRevisionIds, the revisions the sheet's revision schedule lists (rvt-prt views.py).
    /// Only the root fields are walked; the deferred queue is not needed. False when anything fails to decode.</summary>
    internal static bool TryExtractSheetRevisions(
        byte[] d, int blockStart, uint dataSize, ushort classId, out List<int> revisionIds)
    {
        revisionIds = new();
        if (classId != 995
            || blockStart < 0
            || dataSize > int.MaxValue
            || (long)blockStart + NarrowHeader.MinimumLength + dataSize > d.Length
            || dataSize < 6
            || BitConverter.ToUInt32(d, blockStart + NarrowHeader.SizeOffset) != dataSize
            || NarrowHeader.ClassTag(d, blockStart) != classId)
            return false;
        var fields = SerializationFields(classId);
        if (fields == null) return false;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize) return false;

        var cur = new Cursor
        {
            D = d,
            Pos = blockStart + NarrowHeader.FieldsOffset,
            End = payloadEnd - 4,
            RootClassId = classId,
            TailWalk = true,
        };
        var queue = new List<(ushort Cls, uint Id)>();
        cur.RootQueue = queue;
        try
        {
            var found = new List<int>();
            bool seen = false;
            foreach (var field in fields)
            {
                if (field is { Name: "m_explicitlyPresentRevisionIds", Type: 14, Mods: 80, Ref: 20 })
                {
                    uint count = ReadU32(cur);
                    if (count == 0xFFFFFFFF) count = 0;
                    if (count > 100_000) return false;
                    for (uint i = 0; i < count; i++)
                        found.Add(ReadElementId(cur));
                    seen = true;
                }
                else ReadField(cur, field, queue, 0, null);
            }
            if (!seen) return false;
            if (found.Any(id => id <= 0 && id != -1) || found.Count > 100_000) return false;
            revisionIds = found.Where(id => id > 0).ToList();
            return true;
        }
        catch (DecodeFail) { return false; }
    }

    /// <summary>A body section of a schedule table: its stored header texts (one per visible column,
    /// empty when the file stores none), the count of leading all-empty body rows and the total body row count.</summary>
    internal sealed record ScheduleBodySection(List<string> Header, int LeadingEmpty, int BodyRows)
    {
        internal IReadOnlyList<ScheduleTextStyle>? HeaderStyles { get; init; }
        internal IReadOnlyList<int>? BodyAlignment { get; init; }
        internal ScheduleTextStyle? UniformBodyStyle { get; init; }
    }
    internal readonly record struct ScheduleTextStyle(double CapHeightPixels, int HorizontalAlignment,
        int VerticalAlignment, string? FontName = null, int Flags = 0);

    /// <summary>A schedule definition decoded from its DBViewSchedule block: the visible columns (heading and width
    /// in feet, in order), the category id, the show flags, the title height and merged bands of the first shown
    /// section (with their stored texts) and the body sections after it.</summary>
    internal sealed record ScheduleTableDef(List<(string Heading, double WidthFt)> Columns, int CategoryId,
        bool ShowTitle, bool ShowHeaders, bool ShowGridLines, bool ShowOutline,
        int GridStyleId, int OutlineStyleId,
        double TitleHeightFt, List<(double HeightFt, string Text, ScheduleTextStyle Style)> TitleBands,
        List<ScheduleBodySection> BodySections,
        double FixedHeightFt)
    {
        internal ScheduleRowBindings? RowBindings { get; init; }
        internal ScheduleTextStyle TitleStyle { get; init; }
        internal string? TitleText { get; init; }
        internal (int Header, int Body) TextTypeIds { get; init; }
        internal (double Header, double Body)? RevisionCapHeightsFt { get; init; }
    }

    /// <summary>A section annotation (class 3545) boiled down to what places its mark on a plan: the parent view
    /// (a section/elevation view for a callout, -1 for a top-level section), the coarsest scale it shows at,
    /// and the front-cut polyline in model feet (null when undecodable; the trace the reference draws).</summary>
    internal sealed record SectionViewdata(int ParentViewId, double CoarserScale, List<double[]>? FrontCut,
        (double Left, double Right, double Top, double Bottom)? AnnotationCrop = null,
        double[]? CalloutHead = null,
        (double X, double Y)? TraceOrigin = null,
        double[]? CalloutElbow = null,
        int? ReferencedViewId = null,
        ViewCropFrame? ReferenceBoundary = null,
        int? CreationViewId = null);

    internal static bool TryExtractSectionViewdata(
        byte[] d, int blockStart, uint dataSize, ushort classId, out SectionViewdata viewdata)
        => TryExtractSectionViewdata(d, blockStart, dataSize, classId, out viewdata, out _);

    /// <summary>Reads a section annotation (class 3545): the parent view, coarsest scale and, when available,
    /// the front cut and annotation crop offsets. False when the parent or scale cannot be read.</summary>
    internal static bool TryExtractSectionViewdata(
        byte[] d, int blockStart, uint dataSize, ushort classId, out SectionViewdata viewdata, out string failure)
    {
        viewdata = new(0, 0, null);
        failure = "ok";
        if (classId != 3545
            || blockStart < 0
            || dataSize > int.MaxValue
            || (long)blockStart + NarrowHeader.MinimumLength + dataSize > d.Length
            || dataSize < 6
            || BitConverter.ToUInt32(d, blockStart + NarrowHeader.SizeOffset) != dataSize
            || NarrowHeader.ClassTag(d, blockStart) != classId)
            return false;
        var fields = SerializationFields(classId);
        if (fields == null) return false;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize) return false;

        var cur = new Cursor
        {
            D = d,
            Pos = blockStart + NarrowHeader.FieldsOffset,
            End = payloadEnd - 4,
            RootClassId = classId,
            TailWalk = true,
        };
        var queue = new List<(ushort Cls, uint Id)>();
        cur.RootQueue = queue;
        try
        {
            int parentViewId = 0;
            double coarserScale = 0;
            bool parentRead = false, coarserRead = false;
            (double X, double Y)? traceOrigin = null;
            int annotationCropIndex = -1;
            bool annotationCropActive = false;
            bool referenceViewer = false;
            int referencedViewId = 0;
            int boundaryOffset = -1;
            foreach (var field in fields)
            {
                if (field is { Declaring: 2249, Name: "m_frontCut" }) break;
                try
                {
                    if (field is { Declaring: 2249, Name: "m_parentDBViewId" })
                    {
                        if (field is not { Type: 14, Mods: 0, Ref: 20 }) { failure = "parent-type"; return false; }
                        parentViewId = ReadElementId(cur);
                        parentRead = true;
                    }
                    else if (field is { Declaring: 2249, Name: "m_pntForViewData", Type: 7, Mods: 16, Cnt: 3 })
                    {
                        double x = ReadF64(cur), y = ReadF64(cur);
                        ReadF64(cur);
                        if (double.IsFinite(x) && double.IsFinite(y)) traceOrigin = (x, y);
                    }
                    else if (field is { Declaring: 2249, Name: "m_coarserScale" })
                    {
                        if (field is not { Type: 7, Mods: 0 }) { failure = "coarser-type"; return false; }
                        coarserScale = ReadF64(cur);
                        coarserRead = true;
                    }
                    else if (field.Name == "m_boundedSpace")
                    {
                        // BoundedSpace inline struct in its exact measured layout (origin XYZ, basis 3xXYZ,
                        // offsets 3x2 doubles, active flags 3x2 bytes, use flag): the generic walk
                        // under-reads its composite arrays and misaligns every following field of a viewer root.
                        if (field is { Declaring: 621, Type: 14, Mods: 0, Ref: 553 })
                            boundaryOffset = cur.Pos;
                        if (!cur.Take(151)) throw Fail;
                    }
                    else if (field is { Declaring: 621, Name: "m_dbViewId", Type: 14, Mods: 0, Ref: 20 })
                    {
                        referencedViewId = ReadElementId(cur);
                    }
                    else if (field is { Declaring: 621, Name: "m_bIsViewerReference", Type: 1, Mods: 0 })
                    {
                        if (!cur.Take(1)) throw Fail;
                        referenceViewer = cur.D[cur.Pos - 1] == 1;
                    }
                    else if (field is { Declaring: 621, Name: "m_pAnnotationCropOffsets", Type: 14, Mods: 2 })
                    {
                        int index = queue.Count;
                        ReadPtr(cur, queue);
                        if (queue.Count == index + 1 && queue[index].Cls == 334)
                            annotationCropIndex = index;
                    }
                    else if (field is { Declaring: 621, Name: "m_bAnnotationCropActive", Type: 1, Mods: 0 })
                    {
                        if (!cur.Take(1)) throw Fail;
                        annotationCropActive = cur.D[cur.Pos - 1] == 1;
                    }
                    else ReadField(cur, field, queue, 0, null);
                }
                catch (DecodeFail)
                {
                    failure = $"decodefail at {field.Declaring}:{field.Name} t={field.Type} m={field.Mods} pos={cur.Pos}";
                    return false;
                }
            }
            if (!parentRead || !coarserRead) { failure = "missing"; return false; }
            if (parentViewId is not (-1 or 0) && !IsElementKey(parentViewId)) { failure = "bad-parent"; return false; }
            if (!(coarserScale >= 0) || coarserScale > 1) { failure = "bad-coarser"; return false; }
            // The loop stopped at the front-cut polyline: a count-prefixed array of XYZ points in model
            // feet. A failure here never loses the parent/scale facts above; the mark just falls back
            // to its straight-line trace.
            var frontCut = TryReadFrontCut(cur);
            double[]? calloutHead = null;
            double[]? calloutElbow = null;
            int? creationViewId = null;
            var annotationCrop = frontCut != null
                ? ReadSectionDecorations(cur, queue, annotationCropActive ? annotationCropIndex : -1,
                    fields, parentViewId, out calloutHead, out calloutElbow, out creationViewId) : null;
            int? reference = referenceViewer && referencedViewId > 0 ? referencedViewId : null;
            var boundary = reference.HasValue && boundaryOffset >= 0
                ? ReadReferenceCalloutBoundary(d, boundaryOffset) : null;
            viewdata = new(parentViewId, coarserScale, frontCut, annotationCrop, calloutHead, traceOrigin,
                calloutElbow, reference, boundary, creationViewId);
            return true;
        }
        catch (DecodeFail) { failure = $"decodefail pos={cur.Pos}"; return false; }
    }

    /// <summary>Reads the front-cut polyline (class 2249 m_frontCut) at the cursor: a u32 count followed by
    /// that many XYZ points of eight-byte doubles in model feet (a 0xFFFFFFFF count reads as empty).
    /// Null when the payload does not hold a sane polyline; the caller keeps the parent/scale facts.</summary>
    private static List<double[]>? TryReadFrontCut(Cursor cur)
    {
        try
        {
            if (cur.Pos + 4 > cur.End || cur.Pos < 0) return null;
            uint n = BitConverter.ToUInt32(cur.D, cur.Pos);
            if (n is 0 or uint.MaxValue)
            {
                cur.Pos += 4;
                return [];
            }
            if (n > 10000 || cur.Pos + 4L + n * 24 > cur.End) return null;
            cur.Pos += 4;
            var points = new List<double[]>((int)n);
            for (uint i = 0; i < n; i++)
            {
                double x = BitConverter.ToDouble(cur.D, cur.Pos);
                double y = BitConverter.ToDouble(cur.D, cur.Pos + 8);
                double z = BitConverter.ToDouble(cur.D, cur.Pos + 16);
                if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z)) return null;
                if (Math.Abs(x) > 1_000_000 || Math.Abs(y) > 1_000_000 || Math.Abs(z) > 1_000_000) return null;
                points.Add([x, y, z]);
                cur.Pos += 24;
            }
            return points;
        }
        catch
        {
            return null;
        }
    }

    private static ViewCropFrame? ReadReferenceCalloutBoundary(byte[] data, int start)
    {
        if (data[start + 144] != 1 || data[start + 145] != 1 || data[start + 146] != 1
            || data[start + 147] != 1 || data[start + 150] != 1) return null;
        var origin = Point(0);
        var right = Point(3);
        var up = Point(6);
        var look = Point(9);
        double x1 = Number(12), x0 = Number(13), y1 = Number(14), y0 = Number(15);
        if (!origin.All(double.IsFinite) || !right.All(double.IsFinite) || !up.All(double.IsFinite)
            || !look.All(double.IsFinite) || !double.IsFinite(x0) || !double.IsFinite(y0)
            || !double.IsFinite(x1) || !double.IsFinite(y1) || x0 >= x1 || y0 >= y1) return null;
        return new(origin[0], origin[1], origin[2], right, up, look, x0, y0, x1, y1, true);

        double[] Point(int offset) => [Number(offset), Number(offset + 1), Number(offset + 2)];
        double Number(int offset) => BitConverter.ToDouble(data, start + offset * sizeof(double));
    }

    private static (double Left, double Right, double Top, double Bottom)? ReadSectionDecorations(
        Cursor cur, List<(ushort Cls, uint Id)> queue, int index, IReadOnlyList<TfField> fields,
        int parentViewId, out double[]? calloutHead, out double[]? calloutElbow, out int? creationViewId)
    {
        calloutHead = null;
        calloutElbow = null;
        creationViewId = null;
        (double Left, double Right, double Top, double Bottom)? crop = null;
        if (!HasExactSchemaField(fields, 2249, "m_pCreationViewData", 14, 1, null)
            || !HasExactSchemaField(fields, 2249, "m_viewDataMapForCallout", 14, 80, null)) return null;
        try
        {
            int creationIndex = queue.Count;
            ReadPtr(cur, queue);
            if (queue.Count != creationIndex + 1 || queue[creationIndex].Cls != 885
                || SerializationFields(885) is not [{ Name: "m_dbviewId", Type: 14, Mods: 0, Ref: 20 }, _])
                creationIndex = -1;
            uint count = ReadU32(cur);
            if (count == uint.MaxValue) count = 0;
            if (count > 10000) return null;
            // The map serializes an ElementId followed by an inline CalloutGraphicsViewData.
            bool foundParent = false;
            double[]? point = null, bend = null;
            for (uint i = 0; i < count; i++)
            {
                int owner = ReadElementId(cur);
                int start = cur.Pos;
                ReadInlineStruct(cur, 626, queue, 0);
                if (owner != parentViewId || owner <= 0) continue;
                if (foundParent) return null;
                foundParent = true;
                var calloutFields = SerializationFields(626);
                if (cur.Pos - start != 153 || calloutFields is not
                    [{ Name: "m_headPoint", Type: 7, Mods: 16, Cnt: 3 }, _, _]) continue;
                var head = ReadPoint(start);
                if (!head.All(IsModelCoordinate)) continue;
                if (cur.D[cur.Pos - 1] == 1) point = head;
                else if (cur.D[cur.Pos - 1] == 0 && calloutFields is
                    [_, { Name: "m_eyeOffset", Type: 7, Mods: 16, Cnt: 3 }, { Name: "m_leader", Type: 14, Mods: 0, Ref: 622 }]
                    && SerializationFields(622) is
                    [
                        { Name: "m_end", Type: 7, Mods: 16, Cnt: 3 },
                        { Name: "m_elbow", Type: 7, Mods: 16, Cnt: 3 },
                        { Name: "m_anchor", Type: 7, Mods: 16, Cnt: 3 },
                        { Name: "m_sheetLength", Type: 7, Mods: 0 },
                        { Name: "m_sheetElbowOffset", Type: 7, Mods: 0 },
                        { Name: "m_elbowRatio", Type: 7, Mods: 0 },
                        { Name: "m_type", Type: 4, Mods: 0 },
                        { Name: "m_extraData", Type: 4, Mods: 0 },
                        { Name: "m_bStraight", Type: 1, Mods: 0 },
                    ])
                {
                    var elbow = ReadPoint(start + 9 * sizeof(double));
                    var anchor = ReadPoint(start + 12 * sizeof(double));
                    if (BitConverter.ToInt32(cur.D, start + 18 * sizeof(double)) != 0
                        || !anchor.SequenceEqual(head) || !elbow.All(IsModelCoordinate) || elbow.SequenceEqual(head)) continue;
                    point = head;
                    bend = elbow;
                }
            }
            calloutHead = point;
            calloutElbow = bend;
            if (SerializationFields(334) is not [{ Name: "m_leftRightTopBottomOffsets", Type: 7, Mods: 16, Cnt: 4 }])
                index = -1;
            // The map is the last field in Revit 2022; a later release stores its reference label after it.
            foreach (var field in fields.SkipWhile(field => field.Name != "m_viewDataMapForCallout").Skip(1))
                ReadField(cur, field, queue, 0, null);
            // The pointed objects follow in the order of their pointers: the annotation crop of the viewer comes
            // before the data of the view the section was drawn in, which opens with that view's id.
            for (int i = 0; i <= Math.Max(index, creationIndex); i++)
            {
                if (i == index)
                {
                    double left = ReadF64(cur), right = ReadF64(cur), top = ReadF64(cur), bottom = ReadF64(cur);
                    if (Valid(left) && Valid(right) && Valid(top) && Valid(bottom)) crop = (left, right, top, bottom);
                }
                else if (i == creationIndex)
                    creationViewId = ReadElementId(cur) is > 0 and var view ? view : null;
                else if (queue[i].Cls == 4114 && SerializationFields(4114) is
                    [{ Name: "m_arrViewRegions", Type: 14, Mods: 80 }, { Name: "m_iDim", Type: 4, Mods: 0 }])
                {
                    // The view layout: three doubles for each region of a split view, which the generic walk
                    // under-reads, and the dimension of the split.
                    uint regions = ReadU32(cur);
                    if (regions == uint.MaxValue) regions = 0;
                    if (regions > 100 || !cur.Take((int)regions * 3 * sizeof(double) + sizeof(int))) throw Fail;
                }
                else
                    ReadInlineStruct(cur, queue[i].Cls, queue, 0);
            }
            return crop;
        }
        catch (DecodeFail) { return crop; }

        double[] ReadPoint(int offset) =>
            [BitConverter.ToDouble(cur.D, offset), BitConverter.ToDouble(cur.D, offset + sizeof(double)),
                BitConverter.ToDouble(cur.D, offset + 2 * sizeof(double))];
        static bool IsModelCoordinate(double value) => Math.Abs(value) < 1_000_000;
        static bool Valid(double value) => value is >= 0 and < 100;
    }

    /// <summary>Reads a schedule instance (class 3532): the DBViewSchedule it shows and its top-left origin in
    /// sheet feet. False when anything fails to decode.</summary>
    internal static bool TryExtractScheduleInstance(
        byte[] d, int blockStart, uint dataSize, ushort classId, out ScheduleInstancePlacement placement)
    {
        placement = new(0, 0, 0);
        if (classId != 3532
            || blockStart < 0
            || dataSize > int.MaxValue
            || (long)blockStart + NarrowHeader.MinimumLength + dataSize > d.Length
            || dataSize < 6
            || BitConverter.ToUInt32(d, blockStart + NarrowHeader.SizeOffset) != dataSize
            || NarrowHeader.ClassTag(d, blockStart) != classId)
            return false;
        var fields = SerializationFields(classId);
        if (fields == null) return false;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize) return false;

        var cur = new Cursor
        {
            D = d,
            Pos = blockStart + NarrowHeader.FieldsOffset,
            End = payloadEnd - 4,
            RootClassId = classId,
            TailWalk = true,
        };
        var queue = new List<(ushort Cls, uint Id)>();
        cur.RootQueue = queue;
        try
        {
            int scheduleId = 0;
            double ox = 0, oy = 0;
            bool schedRead = false, originRead = false;
            foreach (var field in fields)
            {
                if (field is { Declaring: 3532, Name: "m_scheduleId" })
                {
                    if (field is not { Type: 14, Mods: 0, Ref: 20 }) return false;
                    scheduleId = ReadElementId(cur);
                    schedRead = true;
                }
                else if (field is { Declaring: 3532, Name: "origin_XYZ" })
                {
                    var xyzFields = SerializationFields(171);
                    if (xyzFields == null || xyzFields.Count != 1
                        || xyzFields[0] is not { Name: "m_xyz", Type: 7, Mods: 16 }) return false;
                    ox = ReadF64(cur);
                    oy = ReadF64(cur);
                    ReadF64(cur);
                    originRead = true;
                }
                else ReadField(cur, field, queue, 0, null);
            }
            if (!schedRead || !originRead) return false;
            for (int qi = 0; qi < queue.Count; qi++)
            {
                ushort queuedClass = queue[qi].Cls;
                cur.TailClassId = queuedClass;
                cur.CurrentDeferredClassId = queuedClass;
                cur.CurrentDeferredQueueIndex = qi;
                cur.CurrentGeomStepQueueIndex = IsSubclassOf(queuedClass, 96) ? qi : -1;
                if (ParamSetTags.TryGetValue(queuedClass, out var parameterStore))
                {
                    uint count = ReadU32(cur);
                    if (count == 0xFFFFFFFF) count = 0;
                    if (count > 100_000) return false;
                    var recordFields = SerializationFields(parameterStore.RecordClass);
                    if (recordFields == null) return false;
                    for (uint index = 0; index < count; index++)
                        foreach (var recordField in recordFields)
                            ReadField(cur, recordField, new List<(ushort, uint)>(), 0, null);
                    continue;
                }
                var qf = SerializationFields(queuedClass);
                if (qf == null) return false;
                foreach (var queuedField in qf)
                    ReadField(cur, queuedField, queue, 1, null);
            }
            if (scheduleId <= 0 || !double.IsFinite(ox) || !double.IsFinite(oy)
                || Math.Abs(ox) > 1e6 || Math.Abs(oy) > 1e6) return false;
            placement = new ScheduleInstancePlacement(scheduleId, ox, oy);
            return cur.Pos <= cur.End;
        }
        catch (DecodeFail) { return false; }
    }

    /// <summary>Reads a schedule definition from its DBViewSchedule block (class 1012): the visible columns
    /// (heading and width in feet, in field order), the category id and the show flags. False when anything
    /// fails to decode.</summary>
    internal static bool TryExtractScheduleTable(
        byte[] d, int blockStart, uint dataSize, ushort classId, out ScheduleTableDef table)
        => TryExtractScheduleTable(d, blockStart, dataSize, classId, out table, out _);

    internal static bool TryExtractScheduleTable(
        byte[] d, int blockStart, uint dataSize, ushort classId, out ScheduleTableDef table, out string failure)
    {
        table = new(new(), 0, false, false, false, false, 0, 0, 0, new(), new(), 0);
        failure = "ok";
        if (classId != 1012
            || blockStart < 0
            || dataSize > int.MaxValue
            || (long)blockStart + NarrowHeader.MinimumLength + dataSize > d.Length
            || dataSize < 6
            || BitConverter.ToUInt32(d, blockStart + NarrowHeader.SizeOffset) != dataSize
            || NarrowHeader.ClassTag(d, blockStart) != classId)
            return false;
        var fields = SerializationFields(classId);
        if (fields == null) return false;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize) return false;

        var cur = new Cursor
        {
            D = d,
            Pos = blockStart + NarrowHeader.FieldsOffset,
            End = payloadEnd - 4,
            RootClassId = classId,
            TailWalk = true,
        };
        var queue = new List<(ushort Cls, uint Id)>();
        cur.RootQueue = queue;
        try
        {
            int headerTextTypeId = -1, bodyTextTypeId = -1;
            try
            {
                foreach (var field in fields)
                {
                    try
                    {
                        if (field is { Declaring: 1012, Name: "m_headerTextTypeId", Type: 14, Mods: 0, Ref: 20 })
                            headerTextTypeId = ReadElementId(cur);
                        else if (field is { Declaring: 1012, Name: "m_bodyTextTypeId", Type: 14, Mods: 0, Ref: 20 })
                            bodyTextTypeId = ReadElementId(cur);
                        else ReadField(cur, field, queue, 0, null);
                    }
                    catch (DecodeFail)
                    {
                        failure = $"decodefail-rootfield {field.Declaring}.{field.Name} t={field.Type} mods={field.Mods} pos={cur.Pos}";
                        return false;
                    }
                }
            }
            catch (DecodeFail)
            {
                failure = $"decodefail-root pos={cur.Pos}";
                return false;
            }

            var columns = new List<(string Heading, double WidthFt)>();
            int categoryId = 0;
            bool showTitle = false, showHeaders = false, showGridLines = false, showOutline = false;
            int gridStyleId = 0, outlineStyleId = 0;
            bool schemaRead = false;
            var sectionInfos = new List<(int Index, List<int> RowQis, List<int> CellQis, bool Hide)>();
            var rowHeights = new Dictionary<int, double>();
            var rowCellQis = new Dictionary<int, List<int>>();
            var cellInfos = new Dictionary<int, (string Text, int CellType, int CoverBottom, int CoverRight, int Style)>();
            var cellStyles = new Dictionary<int, ScheduleTextStyle>();
            var rowBindings = new ScheduleRowBindings();
            double fixedHeightFt = 0;
            for (int qi = 0; qi < queue.Count; qi++)
            {
                ushort queuedClass = queue[qi].Cls;
                cur.TailClassId = queuedClass;
                cur.CurrentDeferredClassId = queuedClass;
                cur.CurrentDeferredQueueIndex = qi;
                cur.CurrentGeomStepQueueIndex = IsSubclassOf(queuedClass, 96) ? qi : -1;
                if (ParamSetTags.TryGetValue(queuedClass, out var parameterStore))
                {
                    uint count = ReadU32(cur);
                    if (count == 0xFFFFFFFF) count = 0;
                    if (count > 100_000)
                    {
                        failure = $"paramstore-count qi={qi} cls={queuedClass}";
                        return false;
                    }
                    var recordFields = SerializationFields(parameterStore.RecordClass);
                    if (recordFields == null)
                    {
                        failure = $"no-schema-paramstore qi={qi} cls={queuedClass}";
                        return false;
                    }
                    for (uint index = 0; index < count; index++)
                        foreach (var recordField in recordFields)
                            ReadField(cur, recordField, new List<(ushort, uint)>(), 0, null);
                    continue;
                }
                if (queuedClass == 3528)
                {
                    if (!TryReadScheduleField(cur, queue, out var heading, out var widthFt, out var hidden,
                            out int parameterId, out int source, out string fieldFailure))
                    {
                        failure = $"field qi={qi} pos={cur.Pos} {fieldFailure}";
                        return false;
                    }
                    if (!hidden) columns.Add((heading, widthFt));
                    rowBindings.Fields[qi] = (parameterId, hidden, source);
                    continue;
                }
                if (queuedClass == 3542)
                {
                    rowBindings.Sorts[qi] = (ReadI32(cur), ReadI32(cur), ReadI32(cur));
                    continue;
                }
                if (queuedClass == 3530)
                {
                    int fieldId = ReadI32(cur), type = ReadI32(cur);
                    string text = ReadString(cur);
                    ReadF64(cur);
                    ReadElementId(cur);
                    rowBindings.Filters[qi] = new(fieldId, type, ReadI32(cur), ReadI32(cur), text);
                    continue;
                }
                if (queuedClass == 3535)
                {
                    if (!TryReadScheduleSchemaFlags(cur, queue, rowBindings, out int category, out bool title, out bool headers, out bool grid, out bool outline, out int gridStyle, out int outlineStyle, out string schemaFailure))
                    {
                        failure = $"schema qi={qi} pos={cur.Pos} {schemaFailure}";
                        return false;
                    }
                    categoryId = category;
                    showTitle = title;
                    showHeaders = headers;
                    showGridLines = grid;
                    showOutline = outline;
                    gridStyleId = gridStyle;
                    outlineStyleId = outlineStyle;
                    schemaRead = true;
                    continue;
                }
                if (queuedClass == 4107)
                {
                    if (!TryReadViewDisplayMgr(cur, queue, out string vdmFailure))
                    {
                        failure = $"viewdisplay qi={qi} pos={cur.Pos} {vdmFailure}";
                        return false;
                    }
                    continue;
                }
                if (queuedClass == 3536)
                {
                    if (!TryReadScheduleSection(cur, queue, out int secIndex, out List<int> secRows, out List<int> secCells, out bool secHide, out string secFailure))
                    {
                        failure = $"section qi={qi} pos={cur.Pos} {secFailure}";
                        return false;
                    }
                    sectionInfos.Add((secIndex, secRows, secCells, secHide));
                    continue;
                }
                if (queuedClass == 3926)
                {
                    if (!TryReadScheduleRowHeight(cur, out double rowHeight, out string rowFailure))
                    {
                        failure = $"tablerow qi={qi} pos={cur.Pos} {rowFailure}";
                        return false;
                    }
                    rowHeights[qi] = rowHeight;
                    continue;
                }
                if (queuedClass == 3925)
                {
                    if (!TryReadScheduleRowCells(cur, queue, out List<int> cellQis, out string rcFailure))
                    {
                        failure = $"rowcells qi={qi} pos={cur.Pos} {rcFailure}";
                        return false;
                    }
                    rowCellQis[qi] = cellQis;
                    continue;
                }
                if (queuedClass == 3921)
                {
                    if (!TryReadScheduleCell(cur, queue, out string cellText, out int cellType,
                            out int coverBottom, out int coverRight, out int style, out string cellFailure))
                    {
                        failure = $"tablecell qi={qi} pos={cur.Pos} {cellFailure}";
                        return false;
                    }
                    cellInfos[qi] = (cellText, cellType, coverBottom, coverRight, style);
                    continue;
                }
                if (queuedClass == 3922)
                {
                    double size = 0;
                    int horizontal = -1, vertical = -1, flags = 0;
                    string? fontName = null;
                    foreach (var styleField in SerializationFields(queuedClass) ?? throw Fail)
                    {
                        if (styleField is { Declaring: 3922, Name: "m_textSize", Type: 7, Mods: 0 })
                            size = ReadF64(cur);
                        else if (styleField is { Declaring: 3922, Name: "m_fontName", Type: 8, Mods: 96 })
                            fontName = ReadString(cur);
                        else if (styleField is { Declaring: 3922, Name: "m_flag", Type: 4, Mods: 0 })
                            flags = ReadI32(cur);
                        else if (styleField is { Declaring: 3922, Name: "m_horizontalAlignment", Type: 5, Mods: 0 })
                            horizontal = ReadI32(cur);
                        else if (styleField is { Declaring: 3922, Name: "m_verticalAlignment", Type: 5, Mods: 0 })
                            vertical = ReadI32(cur);
                        else ReadField(cur, styleField, queue, 1, null);
                    }
                    if (size is > 0 and <= 256) cellStyles[qi] = new(size, horizontal, vertical, fontName, flags);
                    continue;
                }
                if (queuedClass == 3539)
                {
                    // A schedule segment record carries the table's fixed height (rvt-prt ScheduleSegmentRec):
                    // read only the known fixed layout, otherwise the generic walk below consumes it unchanged.
                    var segFields = SerializationFields(3539);
                    // Older releases store the segment without the instance id list.
                    bool segIds = segFields is { Count: 3 }
                        && segFields[2] is { Declaring: 3539, Name: "m_scheduleInstanceIds", Type: 14, Mods: 80 };
                    if (segFields != null && (segIds || segFields.Count == 2)
                        && segFields[0] is { Declaring: 3539, Name: "m_offset", Type: 7, Mods: 16, Cnt: 3 }
                        && segFields[1] is { Declaring: 3539, Name: "m_height", Type: 7, Mods: 0 })
                    {
                        ReadF64(cur); ReadF64(cur); ReadF64(cur);
                        double segHeight = ReadF64(cur);
                        uint segCount = segIds ? ReadU32(cur) : 0xFFFFFFFF;
                        if (segCount != 0xFFFFFFFF)
                        {
                            if (segCount > 100_000 || !cur.Take(checked((int)segCount * IdBytes))) throw Fail;
                        }
                        if (segHeight > fixedHeightFt && segHeight <= 1000) fixedHeightFt = segHeight;
                        continue;
                    }
                }
                var qf = SerializationFields(queuedClass);
                if (qf == null)
                {
                    failure = $"no-schema qi={qi} cls={queuedClass} pos={cur.Pos}";
                    return false;
                }
                try
                {
                    foreach (var queuedField in qf)
                    {
                        try
                        {
                            ReadField(cur, queuedField, queue, 1, null);
                        }
                        catch (DecodeFail)
                        {
                            failure = $"decodefail-qi qi={qi} cls={queuedClass} field={queuedField.Declaring}.{queuedField.Name} t={queuedField.Type} mods={queuedField.Mods} pos={cur.Pos}";
                            return false;
                        }
                    }
                }
                catch (DecodeFail)
                {
                    failure = $"decodefail-qi qi={qi} cls={queuedClass} pos={cur.Pos}";
                    return false;
                }
            }
            if (!schemaRead || columns.Count == 0 || columns.Count > 100)
            {
                failure = $"empty schema={schemaRead} cols={columns.Count} queue={queue.Count}";
                return false;
            }
            AssembleScheduleTitleBody(sectionInfos, rowHeights, rowCellQis, cellInfos, cellStyles,
                out double titleHeightFt, out var titleStyle, out var titleText, out var titleBands, out var bodySections);
            table = new ScheduleTableDef(columns, categoryId, showTitle, showHeaders, showGridLines, showOutline,
                gridStyleId, outlineStyleId, titleHeightFt, titleBands, bodySections, fixedHeightFt)
                {
                    RowBindings = rowBindings, TitleStyle = titleStyle, TitleText = titleText,
                    TextTypeIds = (headerTextTypeId, bodyTextTypeId),
                };
            return true;
        }
        catch (DecodeFail)
        {
            failure = $"decodefail qi={cur.CurrentDeferredQueueIndex} cls={cur.CurrentDeferredClassId} pos={cur.Pos}";
            return false;
        }
    }

    /// <summary>Assembles the title area and body sections from the decoded sections: the first shown section
    /// holds the title height (its first row) and the merged bands (its later rows, merged where covers link
    /// them, with their stored texts); each later shown section holds a header row (its first row's stored
    /// texts) and the body rows after it. Sections the file hides are skipped.</summary>
    private static void AssembleScheduleTitleBody(
        List<(int Index, List<int> RowQis, List<int> CellQis, bool Hide)> sectionInfos,
        Dictionary<int, double> rowHeights,
        Dictionary<int, List<int>> rowCellQis,
        Dictionary<int, (string Text, int CellType, int CoverBottom, int CoverRight, int Style)> cellInfos,
        Dictionary<int, ScheduleTextStyle> cellStyles,
        out double titleHeightFt, out ScheduleTextStyle titleStyle, out string? titleText,
        out List<(double HeightFt, string Text, ScheduleTextStyle Style)> titleBands, out List<ScheduleBodySection> bodySections)
    {
        titleHeightFt = 0;
        titleStyle = default;
        titleText = null;
        titleBands = new();
        bodySections = new();
        var shown = sectionInfos.Where(section => !section.Hide).OrderBy(section => section.Index).ToList();
        if (shown.Count == 0) return;
        // A hidden title section still owns index zero. The first visible section can be the column header.
        var first = shown[0].Index == 0 ? shown[0] : (Index: 0, RowQis: new List<int>(), CellQis: new List<int>(), Hide: true);
        if (first.CellQis.Count > 0 && rowCellQis.GetValueOrDefault(first.CellQis[0]) is { Count: > 0 } titleCells
            && cellInfos.TryGetValue(titleCells[0], out var titleCell))
        {
            titleStyle = cellStyles.GetValueOrDefault(titleCell.Style);
            if (!string.IsNullOrEmpty(titleCell.Text))
                titleText = titleCell.Text;
        }
        if (first.RowQis.Count > 0 && rowHeights.TryGetValue(first.RowQis[0], out double titleHeight)
            && titleHeight > 0 && titleHeight <= 10)
            titleHeightFt = titleHeight;
        // Later rows of the first section form merged bands: a band extends while its last row's cells
        // carry a bottom cover into the next row (the How-do-I long-text band spans two stored rows).
        var bands = new List<(double HeightFt, string Text, ScheduleTextStyle Style)>();
        var bandRows = new List<int>();
        string bandText = "";
        double bandHeight = 0;
        ScheduleTextStyle bandStyle = default;
        for (int i = 1; i < first.RowQis.Count; i++)
        {
            int rowQi = first.RowQis[i];
            double height = rowHeights.TryGetValue(rowQi, out double h) ? h : 0;
            int cellGroup = first.CellQis[i];
            var cell = rowCellQis.GetValueOrDefault(cellGroup)?
                .Select(qi => cellInfos.GetValueOrDefault(qi)).FirstOrDefault(item => !string.IsNullOrEmpty(item.Text));
            bool extends = bandRows.Count > 0 && BandExtends(bandRows[^1], first, rowCellQis, cellInfos);
            if (!extends && bandRows.Count > 0 && bandHeight > 0 && bandHeight <= 20)
            {
                bands.Add((bandHeight, bandText, bandStyle));
                bandRows.Clear();
                bandText = "";
                bandHeight = 0;
                bandStyle = default;
            }
            bandRows.Add(rowQi);
            if (height > 0 && height <= 10) bandHeight += height;
            if (bandText.Length == 0 && cell is { Text.Length: > 0 } cellWithText)
            {
                bandText = cellWithText.Text;
                bandStyle = cellStyles.GetValueOrDefault(cellWithText.Style);
            }
        }
        if (bandRows.Count > 0 && bandHeight > 0 && bandHeight <= 20)
            bands.Add((bandHeight, bandText, bandStyle));
        titleBands = bands;
        foreach (var section in shown.Where(section => section.Index != 0))
        {
            var header = SectionRowTexts(section, 0, rowCellQis, cellInfos);
            int bodyRows = Math.Max(0, section.RowQis.Count - 1);
            // Leading body rows with no stored text (the planting schedule's empty row under its header)
            // still draw as grid rows; the evaluated rows follow them.
            int leadingEmpty = 0;
            for (int i = 1; i < section.RowQis.Count; i++)
            {
                if (SectionRowTexts(section, i, rowCellQis, cellInfos).Any(text => text.Length > 0)) break;
                leadingEmpty++;
            }
            ScheduleTextStyle[]? StylesAt(int row) => rowCellQis.TryGetValue(section.CellQis[row], out var cells)
                ? cells.Select(cellQi => cellInfos.TryGetValue(cellQi, out var cell)
                    ? cellStyles.GetValueOrDefault(cell.Style) : default).ToArray()
                : null;
            var headerStyles = section.CellQis.Count > 0 ? StylesAt(0) : null;
            int[]? bodyAlignment = null;
            // Evaluated rows can be reordered, so carry an alignment only when all stored data rows agree.
            for (int row = 1 + leadingEmpty; row < section.CellQis.Count; row++)
            {
                if (StylesAt(row) is not { Length: > 0 } styles || styles.Length != header.Count)
                {
                    bodyAlignment = null;
                    break;
                }
                if (bodyAlignment == null)
                    bodyAlignment = styles.Select(style => style.CapHeightPixels > 0 ? style.HorizontalAlignment : -1).ToArray();
                else
                    for (int col = 0; col < styles.Length; col++)
                        if (styles[col].CapHeightPixels <= 0 || styles[col].HorizontalAlignment != bodyAlignment[col])
                            bodyAlignment[col] = -1;
            }
            // Evaluated rows need the style even when the saved cells have no text.
            ScheduleTextStyle? uniformBodyStyle = null;
            if (header.Count > 0 && section.CellQis.Count > 1
                && StylesAt(1) is { Length: > 0 } firstBodyStyles
                && firstBodyStyles[0] is { CapHeightPixels: > 0 } firstStyle
                && Enumerable.Range(1, section.CellQis.Count - 1).All(row =>
                    StylesAt(row) is { } styles && styles.Length == header.Count
                    && styles.All(style => style == firstStyle)))
                uniformBodyStyle = firstStyle;

            bodySections.Add(new ScheduleBodySection(header, leadingEmpty, bodyRows)
            {
                HeaderStyles = headerStyles,
                BodyAlignment = bodyAlignment,
                UniformBodyStyle = uniformBodyStyle,
            });
        }
    }

    private static List<string> SectionRowTexts((int Index, List<int> RowQis, List<int> CellQis, bool Hide) section, int rowPos,
        Dictionary<int, List<int>> rowCellQis,
        Dictionary<int, (string Text, int CellType, int CoverBottom, int CoverRight, int Style)> cellInfos)
    {
        var texts = new List<string>();
        if (rowPos < 0 || rowPos >= section.CellQis.Count) return texts;
        int rowCellQi = section.CellQis[rowPos];
        if (rowCellQi < 0 || !rowCellQis.TryGetValue(rowCellQi, out var cellQis)) return texts;
        foreach (int cellQi in cellQis)
        {
            if (cellQi >= 0 && cellInfos.TryGetValue(cellQi, out var cell))
                texts.Add(cell.Text);
            else
                texts.Add("");
        }
        return texts;
    }

    private static bool BandExtends(int rowQi, (int Index, List<int> RowQis, List<int> CellQis, bool Hide) section,
        Dictionary<int, List<int>> rowCellQis,
        Dictionary<int, (string Text, int CellType, int CoverBottom, int CoverRight, int Style)> cellInfos)
    {
        int pos = section.RowQis.IndexOf(rowQi);
        if (pos < 0 || pos >= section.CellQis.Count) return false;
        int rowCellQi = section.CellQis[pos];
        if (rowCellQi < 0 || !rowCellQis.TryGetValue(rowCellQi, out var cellQis)) return false;
        return cellQis.Any(cellQi => cellQi >= 0 && cellInfos.TryGetValue(cellQi, out var cell) && cell.CoverBottom > 0);
    }

    private static bool TryReadScheduleField(Cursor cur, List<(ushort, uint)> queue,
        out string heading, out double widthFt, out bool hidden, out int parameterId, out int source, out string failure)
    {
        heading = "";
        widthFt = 0;
        hidden = false;
        parameterId = source = 0;
        failure = "ok";
        var fieldFields = SerializationFields(3528);
        if (fieldFields == null) { failure = "no-schema-3528"; return false; }
        bool headRead = false, widthRead = false, hiddenRead = false;
        foreach (var field in fieldFields)
        {
            if (field is { Declaring: 3528, Name: "m_columnHeading" })
            {
                if (field is not { Type: 8, Mods: 96 }) { failure = "heading-type"; return false; }
                heading = ReadString(cur);
                headRead = true;
            }
            else if (field is { Declaring: 3528, Name: "m_columnWidth" })
            {
                if (field is not { Type: 7, Mods: 0 }) { failure = "width-type"; return false; }
                widthFt = ReadF64(cur);
                widthRead = true;
            }
            else if (field is { Declaring: 3528, Name: "m_hidden" })
            {
                if (field is not { Type: 1, Mods: 0 }) { failure = "hidden-type"; return false; }
                if (cur.Pos + 1 > cur.End) throw Fail;
                hidden = cur.D[cur.Pos] != 0;
                cur.Pos++;
                hiddenRead = true;
            }
            else if (field is { Declaring: 3528, Name: "m_paramElemId" }) parameterId = ReadElementId(cur);
            else if (field is { Declaring: 3528, Name: "m_sourceType" }) source = ReadI32(cur);
            else ReadField(cur, field, queue, 1, null);
        }
        if (!headRead || !widthRead || !hiddenRead) { failure = "missing-schedule-field"; return false; }
        if (!(widthFt > 0) || widthFt > 100 || heading.Length > 200) { failure = "bad-schedule-field"; return false; }
        return true;
    }

    private static bool TryReadScheduleSchemaFlags(Cursor cur, List<(ushort, uint)> queue, ScheduleRowBindings bindings,
        out int categoryId, out bool showTitle, out bool showHeaders, out bool showGridLines, out bool showOutline,
        out int gridStyleId, out int outlineStyleId, out string failure)
    {
        categoryId = 0;
        showTitle = showHeaders = showGridLines = showOutline = false;
        gridStyleId = outlineStyleId = 0;
        failure = "ok";
        var schemaFields = SerializationFields(3535);
        if (schemaFields == null) { failure = "no-schema-3535"; return false; }
        bool catRead = false, titleRead = false, headRead = false, gridRead = false, outlineRead = false;
        foreach (var field in schemaFields)
        {
            if (field.Declaring != 3535) { ReadField(cur, field, queue, 1, null); continue; }
            if (ReadScheduleBindingField(bindings, cur, field, queue)) continue;
            if (field is { Name: "m_categoryId" })
            {
                if (field is not { Type: 14, Mods: 0, Ref: 20 }) { failure = "category-type"; return false; }
                categoryId = ReadElementId(cur);
                catRead = true;
            }
            else if (field is { Name: "m_showTitle" })
            {
                if (!TryReadFlag(cur, field, out bool value)) { failure = "title-type"; return false; }
                showTitle = value; titleRead = true;
            }
            else if (field is { Name: "m_showHeaders" })
            {
                if (!TryReadFlag(cur, field, out bool value)) { failure = "headers-type"; return false; }
                showHeaders = value; headRead = true;
            }
            else if (field is { Name: "m_showGridLines" })
            {
                if (!TryReadFlag(cur, field, out bool value)) { failure = "grid-type"; return false; }
                showGridLines = value; gridRead = true;
            }
            else if (field is { Name: "m_showOutline" })
            {
                if (field is not { Type: 1, Mods: 0 }) { failure = "outline-type"; return false; }
                if (cur.Pos + 1 > cur.End) throw Fail;
                showOutline = cur.D[cur.Pos] != 0;
                cur.Pos++;
                outlineRead = true;
            }
            else if (field is { Name: "m_bodyGridCategoryId" })
            {
                if (field is not { Type: 14, Mods: 0, Ref: 20 }) { failure = "gridstyle-type"; return false; }
                gridStyleId = ReadElementId(cur);
            }
            else if (field is { Name: "m_outlineGridCategoryId" })
            {
                if (field is not { Type: 14, Mods: 0, Ref: 20 }) { failure = "outlinestyle-type"; return false; }
                outlineStyleId = ReadElementId(cur);
            }
            else ReadField(cur, field, queue, 1, null);
        }
        if (!catRead || !titleRead || !headRead || !gridRead || !outlineRead) { failure = "missing-schema-flags"; return false; }
        return true;
    }

    private static bool TryReadFlag(Cursor c, TfField f, out bool value)
    {
        value = false;
        if (f is not { Type: 1, Mods: 0 }) return false;
        if (c.Pos + 1 > c.End) throw Fail;
        value = c.D[c.Pos] != 0;
        c.Pos++;
        return true;
    }

    /// <summary>Reads a schedule section (class 3536): its index, hidden flag and the queue indices of its
    /// row and row-cell objects (-1 for a null pointer). False when anything fails to decode.</summary>
    private static bool TryReadScheduleSection(Cursor cur, List<(ushort, uint)> queue,
        out int index, out List<int> rowQis, out List<int> cellQis, out bool hide, out string failure)
    {
        index = 0;
        rowQis = new();
        cellQis = new();
        hide = false;
        failure = "ok";
        var fields = SerializationFields(3536);
        if (fields == null) { failure = "no-schema-3536"; return false; }
        bool indexRead = false, rowsRead = false, cellsRead = false, hideRead = false;
        foreach (var field in fields)
        {
            if (field is { Declaring: 3537, Name: "m_rows" })
            {
                if (field is not { Type: 14, Mods: 81 }) { failure = "rows-type"; return false; }
                if (!TryReadPtrArray(cur, queue, field with { Mods = 1 }, out rowQis, out string rowsFailure))
                {
                    failure = $"rows {rowsFailure}";
                    return false;
                }
                rowsRead = true;
            }
            else if (field is { Declaring: 3537, Name: "m_tableCells" })
            {
                if (field is not { Type: 14, Mods: 81 }) { failure = "cells-type"; return false; }
                if (!TryReadPtrArray(cur, queue, field with { Mods = 1 }, out cellQis, out string cellsFailure))
                {
                    failure = $"cells {cellsFailure}";
                    return false;
                }
                cellsRead = true;
            }
            else if (field is { Declaring: 3537, Name: "m_index" })
            {
                if (field is not { Type: 4, Mods: 0 }) { failure = "index-type"; return false; }
                index = ReadI32(cur);
                indexRead = true;
            }
            else if (field is { Declaring: 3537, Name: "m_hideSection" })
            {
                if (field is not { Type: 1, Mods: 0 }) { failure = "hide-type"; return false; }
                if (cur.Pos + 1 > cur.End) throw Fail;
                hide = cur.D[cur.Pos] != 0;
                cur.Pos++;
                hideRead = true;
            }
            else ReadField(cur, field, queue, 1, null);
        }
        if (!indexRead || !rowsRead || !cellsRead || !hideRead) { failure = "missing-section"; return false; }
        if (rowQis.Count != cellQis.Count || rowQis.Count > 10000) { failure = "section-mismatch"; return false; }
        return true;
    }

    private static bool TryReadPtrArray(Cursor cur, List<(ushort, uint)> queue, TfField element,
        out List<int> qis, out string failure)
    {
        qis = new();
        failure = "ok";
        uint count = ReadU32(cur);
        if (count == 0xFFFFFFFF) return true;
        if (count > 100_000) { failure = "count"; return false; }
        for (uint i = 0; i < count; i++)
        {
            int before = queue.Count;
            ReadField(cur, element, queue, 1, null);
            qis.Add(queue.Count > before ? queue.Count - 1 : -1);
        }
        return true;
    }

    private static bool TryReadScheduleRowHeight(Cursor cur, out double height, out string failure)
    {
        height = 0;
        failure = "ok";
        var fields = SerializationFields(3926);
        if (fields == null || fields.Count != 1
            || fields[0] is not { Declaring: 3926, Name: "m_dHeight", Type: 7, Mods: 0 })
        {
            failure = "no-schema-3926";
            return false;
        }
        height = ReadF64(cur);
        if (!(height > 0) || height > 10) { failure = "bad-height"; return false; }
        return true;
    }

    private static bool TryReadScheduleRowCells(Cursor cur, List<(ushort, uint)> queue,
        out List<int> cellQis, out string failure)
    {
        cellQis = new();
        failure = "ok";
        var fields = SerializationFields(3925);
        if (fields == null || fields.Count != 1
            || fields[0] is not { Declaring: 3925, Name: "m_arrCells", Type: 14, Mods: 81 })
        {
            failure = "no-schema-3925";
            return false;
        }
        return TryReadPtrArray(cur, queue, fields[0] with { Mods = 1 }, out cellQis, out failure);
    }

    private static bool TryReadScheduleCell(Cursor cur, List<(ushort, uint)> queue,
        out string text, out int cellType, out int coverBottom, out int coverRight, out int style, out string failure)
    {
        text = "";
        cellType = coverBottom = coverRight = 0;
        style = -1;
        failure = "ok";
        var fields = SerializationFields(3921);
        if (fields == null) { failure = "no-schema-3921"; return false; }
        bool textRead = false, typeRead = false, bottomRead = false, rightRead = false;
        foreach (var field in fields)
        {
            if (field is { Declaring: 3921, Name: "m_oTableCellStyle" })
            {
                int before = queue.Count;
                ReadField(cur, field, queue, 1, null);
                if (queue.Count == before + 1 && queue[before].Item1 == 3922) style = before;
            }
            else if (field is { Declaring: 3921, Name: "m_text" })
            {
                if (field is not { Type: 8, Mods: 96 }) { failure = "text-type"; return false; }
                text = ReadString(cur);
                textRead = true;
            }
            else if (field is { Declaring: 3921, Name: "m_cellType" })
            {
                if (field is not { Type: 4, Mods: 0 }) { failure = "type-type"; return false; }
                cellType = ReadI32(cur);
                typeRead = true;
            }
            else if (field is { Declaring: 3921, Name: "m_coverBottom" })
            {
                if (field is not { Type: 4, Mods: 0 }) { failure = "bottom-type"; return false; }
                coverBottom = ReadI32(cur);
                bottomRead = true;
            }
            else if (field is { Declaring: 3921, Name: "m_coverRight" })
            {
                if (field is not { Type: 4, Mods: 0 }) { failure = "right-type"; return false; }
                coverRight = ReadI32(cur);
                rightRead = true;
            }
            else ReadField(cur, field, queue, 1, null);
        }
        if (!textRead || !typeRead || !bottomRead || !rightRead) { failure = "missing-cell"; return false; }
        if (text.Length > 1000) { failure = "bad-text"; return false; }
        return true;
    }

    /// <summary>Reads a ViewDisplayMgr deferred object (class 4107): its display settings are inline structs
    /// (the file's own schema names their classes; the shipped schema leaves them unreferenced, so the generic
    /// walk would read them as polymorphic handles and misalign). The two raytrace settings stay queued owned
    /// pointers. False when anything fails to decode.</summary>
    private static bool TryReadViewDisplayMgr(Cursor cur, List<(ushort, uint)> queue, out string failure,
        NativeParams? capture = null)
    {
        failure = "ok";
        var fields = SerializationFields(4107);
        if (fields == null) { failure = "no-schema-4107"; return false; }
        foreach (var field in fields)
        {
            if (field.Declaring != 4107 || field is not { Type: 14, Mods: 0 })
            {
                ReadField(cur, field, queue, 1, capture);
                continue;
            }
            int inlineClass = field.Name switch
            {
                "m_background" => 4103,
                "m_fog" => 4105,
                "m_model" => 4108,
                "m_sketchyLines" => 4109,
                "m_exposure" => 4104,
                "m_lights" => 4106,
                "m_shadows" => 4110,
                _ => 0,
            };
            if (inlineClass == 0) ReadField(cur, field, queue, 1, null);
            else ReadInlineStruct(cur, inlineClass, queue, 1, inlineClass is 4103 or 4106 or 4108 or 4110 ? capture : null);
        }
        return true;
    }

    /// <summary>Reads the linework of a title block family symbol: the GLine objects of the FamilySymbol root
    /// (class 1829), each as origin + t*dirVec over its end parameters, in symbol feet. Lines whose GInfo carries
    /// GINFO_NOT_PRINTED (0x20, a revision table's cached grid) are left out. False when anything fails to decode.</summary>
    internal static bool TryExtractTitleBlockLines(
        byte[] d, int blockStart, uint dataSize, ushort classId, out List<TitleBlockLine> lines)
        => TryExtractTitleBlockLines(d, blockStart, dataSize, classId, out lines, out _);

    internal static bool TryExtractTitleBlockLines(
        byte[] d, int blockStart, uint dataSize, ushort classId, out List<TitleBlockLine> lines, out string failure)
    {
        bool ok = TryExtractTitleBlockSymbol(d, blockStart, dataSize, classId,
            out lines, out _, out _, out failure);
        return ok;
    }

    /// <summary>Reads a title block family symbol: its GLine linework, fixed texts (TextNoteData + RtfData) and
    /// labels (TagNoteData + parameter formatting). Texts carry the RTF bytes; labels carry the printed parameter
    /// id with its prefix, suffix and sample text. False when anything fails to decode.</summary>
    internal static bool TryExtractTitleBlockSymbol(
        byte[] d, int blockStart, uint dataSize, ushort classId,
        out List<TitleBlockLine> lines, out List<TitleBlockText> texts, out List<TitleBlockLabel> labels)
        => TryExtractTitleBlockSymbol(d, blockStart, dataSize, classId, out lines, out texts, out labels, out _);

    internal static bool TryExtractTitleBlockSymbol(
        byte[] d, int blockStart, uint dataSize, ushort classId,
        out List<TitleBlockLine> lines, out List<TitleBlockText> texts, out List<TitleBlockLabel> labels, out string failure)
    {
        lines = new();
        texts = new();
        labels = new();
        failure = "ok";
        if (classId != 1829
            || blockStart < 0
            || dataSize > int.MaxValue
            || (long)blockStart + NarrowHeader.MinimumLength + dataSize > d.Length
            || dataSize < 6
            || BitConverter.ToUInt32(d, blockStart + NarrowHeader.SizeOffset) != dataSize
            || NarrowHeader.ClassTag(d, blockStart) != classId)
        {
            failure = "header";
            return false;
        }
        var fields = SerializationFields(classId);
        if (fields == null)
        {
            failure = "no-schema-1829";
            return false;
        }
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize)
        {
            failure = "footer";
            return false;
        }

        var cur = new Cursor
        {
            D = d,
            Pos = blockStart + NarrowHeader.FieldsOffset,
            End = payloadEnd - 4,
            RootClassId = classId,
            TailWalk = true,
            FamilySymbolParamsWalk = classId == 1829,
        };
        var queue = new List<(ushort Cls, uint Id)>();
        cur.RootQueue = queue;
        try
        {
            try
            {
                foreach (var field in fields)
                    ReadField(cur, field, queue, 0, null);
            }
            catch (DecodeFail)
            {
                failure = $"decodefail-root pos={cur.Pos}";
                return false;
            }

            // The GLine objects carry their GInfo inline (four words: tag, control, style, flags).
            // TextNoteData queues its RtfData; TagNoteData carries its parameter formatting inline.
            var geoms = new List<(double T0, double T1, double Ox, double Oy, double Oz, double Dx, double Dy, double Dz, int Tag, int Control, int CategoryId, uint Flags)>();
            var rawTexts = new List<(double Ox, double Oy, double Oz, double Hx, double Hy, double Bx, double By, double Height, double Width, int AttrId, int Flags, int RtfQi)>();
            var rawLabels = new List<(double Ox, double Oy, double Oz, double Hx, double Hy, double Bx, double By, double Height, double Width, int AttrId, int Flags, bool Wrap, List<TagLabelParameter> Params)>();
            var rtfBlobs = new Dictionary<int, byte[]>();
            for (int qi = 0; qi < queue.Count; qi++)
            {
                ushort queuedClass = queue[qi].Cls;
                cur.TailClassId = queuedClass;
                cur.CurrentDeferredClassId = queuedClass;
                cur.CurrentDeferredQueueIndex = qi;
                cur.CurrentGeomStepQueueIndex = IsSubclassOf(queuedClass, 96) ? qi : -1;
                if (ParamSetTags.TryGetValue(queuedClass, out var parameterStore))
                {
                    uint count = ReadU32(cur);
                    if (count == 0xFFFFFFFF) count = 0;
                    if (count > 100_000)
                    {
                        failure = $"paramstore-count qi={qi} cls={queuedClass}";
                        return false;
                    }
                    var recordFields = SerializationFields(parameterStore.RecordClass);
                    if (recordFields == null)
                    {
                        failure = $"no-schema-paramstore qi={qi} cls={queuedClass}";
                        return false;
                    }
                    for (uint index = 0; index < count; index++)
                        foreach (var recordField in recordFields)
                            ReadField(cur, recordField, new List<(ushort, uint)>(), 0, null);
                    continue;
                }
                if (queuedClass == 1736)
                {
                    if (!TryReadGLine(cur, queue, qi, out var geom, out string glineFailure))
                    {
                        failure = $"gline qi={qi} pos={cur.Pos} {glineFailure}";
                        return false;
                    }
                    geoms.Add(geom);
                    continue;
                }
                if (queuedClass == 3973)
                {
                    if (!TryReadTextNoteData(cur, queue, out var text, out string textFailure))
                    {
                        failure = $"textnote qi={qi} pos={cur.Pos} {textFailure}";
                        return false;
                    }
                    rawTexts.Add(text);
                    continue;
                }
                if (queuedClass == 3932)
                {
                    if (!TryReadTagNoteData(cur, queue, out var label, out string labelFailure))
                    {
                        failure = $"taggote qi={qi} pos={cur.Pos} {labelFailure}";
                        return false;
                    }
                    rawLabels.Add(label);
                    continue;
                }
                if (queuedClass == 3487)
                {
                    if (!TryReadRtfData(cur, out var rtf, out string rtfFailure))
                    {
                        failure = $"rtf qi={qi} pos={cur.Pos} {rtfFailure}";
                        return false;
                    }
                    rtfBlobs[qi] = rtf;
                    continue;
                }
                var qf = SerializationFields(queuedClass);
                if (qf == null)
                {
                    failure = $"no-schema qi={qi} cls={queuedClass} pos={cur.Pos}";
                    return false;
                }
                try
                {
                    foreach (var queuedField in qf)
                        ReadField(cur, queuedField, queue, 1, null);
                }
                catch (DecodeFail)
                {
                    failure = $"decodefail-qi qi={qi} cls={queuedClass} pos={cur.Pos}";
                    return false;
                }
            }

            foreach (var geom in geoms)
            {
                if ((geom.Flags & 0x20) != 0) continue;
                double x0 = geom.Ox + geom.T0 * geom.Dx, y0 = geom.Oy + geom.T0 * geom.Dy;
                double x1 = geom.Ox + geom.T1 * geom.Dx, y1 = geom.Oy + geom.T1 * geom.Dy;
                if (!double.IsFinite(x0) || !double.IsFinite(y0) || !double.IsFinite(x1) || !double.IsFinite(y1))
                {
                    failure = $"nonfinite";
                    return false;
                }
                if (Math.Abs(x0) > 1e6 || Math.Abs(y0) > 1e6 || Math.Abs(x1) > 1e6 || Math.Abs(y1) > 1e6)
                {
                    failure = $"range";
                    return false;
                }
                lines.Add(new TitleBlockLine(x0, y0, x1, y1, geom.CategoryId));
            }
            foreach (var raw in rawTexts)
            {
                if (!rtfBlobs.TryGetValue(raw.RtfQi, out var rtf))
                {
                    failure = $"missing-rtf rtfQi={raw.RtfQi}";
                    return false;
                }
                texts.Add(new TitleBlockText(raw.Ox, raw.Oy, raw.Oz, raw.Hx, raw.Hy, raw.Bx, raw.By,
                    raw.Height, raw.Width, raw.AttrId, raw.Flags, rtf));
            }
            foreach (var raw in rawLabels)
            {
                int paramId = 0;
                string prefix = "", suffix = "";
                foreach (var p in raw.Params)
                {
                    if (p.ParamId != 0)
                    {
                        paramId = p.ParamId;
                        prefix = p.Prefix;
                        suffix = p.Suffix;
                        break;
                    }
                }
                if (paramId == 0) continue;
                labels.Add(new TitleBlockLabel(raw.Ox, raw.Oy, raw.Oz, raw.Hx, raw.Hy, raw.Bx, raw.By,
                    raw.Height, raw.Width, raw.AttrId, raw.Flags, paramId, prefix, suffix,
                    raw.Params.Count == 1 ? raw.Params[0].Format : null, raw.Wrap)
                    { Parameters = raw.Params.Count > 1 ? raw.Params : null });
            }
            failure = $"ok glines={geoms.Count} kept={lines.Count} texts={texts.Count} labels={labels.Count} queue={queue.Count}";
            return true;
        }
        catch (DecodeFail)
        {
            failure = $"decodefail pos={cur.Pos}";
            return false;
        }
    }

    private static bool TryReadGLine(Cursor cur, List<(ushort Cls, uint Id)> queue, int qi,
        out (double T0, double T1, double Ox, double Oy, double Oz, double Dx, double Dy, double Dz, int Tag, int Control, int CategoryId, uint Flags) geom)
    {
        return TryReadGLine(cur, queue, qi, out geom, out _);
    }

    private static bool TryReadGLine(Cursor cur, List<(ushort Cls, uint Id)> queue, int qi,
        out (double T0, double T1, double Ox, double Oy, double Oz, double Dx, double Dy, double Dz, int Tag, int Control, int CategoryId, uint Flags) geom, out string failure)
    {
        geom = default;
        failure = "ok";
        var glineFields = SerializationFields(1736);
        if (glineFields == null)
        {
            failure = "no-schema-1736";
            return false;
        }
        double t0 = 0, t1 = 0, ox = 0, oy = 0, oz = 0, dx = 0, dy = 0, dz = 0;
        int tag = 0, control = 0, category = 0;
        uint flags = 0;
        bool ginfoRead = false, endsRead = false, originRead = false, dirRead = false;
        foreach (var field in glineFields)
        {
            if (field is { Declaring: 1246, Name: "m_GInfo" })
            {
                // In a FamilySymbol block the GNode layout is four raw32 fields (tag, control, category id,
                // flags), not a queued GInfo object: the deferred-tail walk takes 16 bytes inline. Read them
                // directly instead of ReadField, whose override would discard the values.
                var node = GInfoLayout;
                if (cur.Pos + node.Size > cur.End) throw Fail;
                tag = BitConverter.ToInt32(cur.D, cur.Pos + node.Tag);
                control = BitConverter.ToInt32(cur.D, cur.Pos + node.Control);
                category = ReadIdAt(cur.D, cur.Pos + node.Category);
                flags = BitConverter.ToUInt32(cur.D, cur.Pos + node.Flags);
                cur.Pos += node.Size;
                ginfoRead = true;
            }
            else if (field is { Declaring: 1737, Name: "m_endParams" })
            {
                if (field is not { Type: 7, Mods: 16 })
                {
                    failure = $"ends-type t={field.Type} mods={field.Mods}";
                    return false;
                }
                t0 = ReadF64(cur);
                t1 = ReadF64(cur);
                endsRead = true;
            }
            else if (field is { Declaring: 1736, Name: "m_origin" })
            {
                if (field is not { Type: 7, Mods: 16 })
                {
                    failure = $"origin-type t={field.Type} mods={field.Mods}";
                    return false;
                }
                ox = ReadF64(cur);
                oy = ReadF64(cur);
                oz = ReadF64(cur);
                originRead = true;
            }
            else if (field is { Declaring: 1736, Name: "m_dirVec" })
            {
                if (field is not { Type: 7, Mods: 16 })
                {
                    failure = $"dir-type t={field.Type} mods={field.Mods}";
                    return false;
                }
                dx = ReadF64(cur);
                dy = ReadF64(cur);
                dz = ReadF64(cur);
                dirRead = true;
            }
            else ReadField(cur, field, queue, 1, null);
        }
        if (!ginfoRead || !endsRead || !originRead || !dirRead)
        {
            failure = $"missing g={ginfoRead} e={endsRead} o={originRead} d={dirRead} nfields={glineFields.Count}";
            return false;
        }
        geom = (t0, t1, ox, oy, oz, dx, dy, dz, tag, control, category, flags);
        return true;
    }

    private static bool TryReadTextDataBase(Cursor cur, List<(ushort Cls, uint Id)> queue,
        out double ox, out double oy, out double oz, out double hx, out double hy,
        out double bx, out double by, out double height, out double width,
        out int attrId, out int flags, out bool wrap, out string failure)
    {
        ox = oy = oz = hx = hy = bx = by = height = width = 0;
        attrId = flags = 0;
        wrap = false;
        failure = "ok";
        var baseFields = SerializationFields(3933);
        if (baseFields == null)
        {
            failure = "no-schema-3933";
            return false;
        }
        bool o = false, u = false, b = false, h = false, w = false, a = false, f = false;
        foreach (var field in baseFields)
        {
            if (field is { Declaring: 3933, Name: "m_orig" })
            {
                if (field is not { Type: 7, Mods: 16 }) { failure = "orig-type"; return false; }
                ox = ReadF64(cur); oy = ReadF64(cur); oz = ReadF64(cur); o = true;
            }
            else if (field is { Declaring: 3933, Name: "m_upVec" })
            {
                if (field is not { Type: 7, Mods: 16 }) { failure = "up-type"; return false; }
                hx = ReadF64(cur); hy = ReadF64(cur); ReadF64(cur); u = true;
            }
            else if (field is { Declaring: 3933, Name: "m_baseVec" })
            {
                if (field is not { Type: 7, Mods: 16 }) { failure = "base-type"; return false; }
                bx = ReadF64(cur); by = ReadF64(cur); ReadF64(cur); b = true;
            }
            else if (field is { Declaring: 3933, Name: "m_height" })
            {
                if (field is not { Type: 7, Mods: 0 }) { failure = "height-type"; return false; }
                height = ReadF64(cur); h = true;
            }
            else if (field is { Declaring: 3933, Name: "m_lineWidth" })
            {
                if (field is not { Type: 7, Mods: 0 }) { failure = "width-type"; return false; }
                width = ReadF64(cur); w = true;
            }
            else if (field is { Declaring: 3933, Name: "m_attrId" })
            {
                if (field is not { Type: 14, Mods: 0, Ref: 20 }) { failure = "attr-type"; return false; }
                attrId = ReadElementId(cur); a = true;
            }
            else if (field is { Declaring: 3933, Name: "m_flags" })
            {
                if (field is not { Type: 4, Mods: 0 }) { failure = "flags-type"; return false; }
                flags = ReadI32(cur); f = true;
            }
            else if (field is { Declaring: 3933, Name: "m_bNoWrapping", Type: 1, Mods: 0 })
            {
                if (!cur.Take(1)) throw Fail;
                wrap = cur.D[cur.Pos - 1] == 0;
            }
            else ReadField(cur, field, queue, 1, null);
        }
        if (!o || !u || !b || !h || !w || !a || !f) { failure = "missing-base"; return false; }
        return true;
    }

    private static bool TryReadTextNoteData(Cursor cur, List<(ushort Cls, uint Id)> queue,
        out (double Ox, double Oy, double Oz, double Hx, double Hy, double Bx, double By, double Height, double Width, int AttrId, int Flags, int RtfQi) text, out string failure)
    {
        text = default;
        failure = "ok";
        if (!TryReadTextDataBase(cur, queue, out double ox, out double oy, out double oz,
            out double hx, out double hy, out double bx, out double by, out double height, out double width,
            out int attrId, out int flags, out _, out string baseFailure))
        {
            failure = baseFailure;
            return false;
        }
        var noteFields = SerializationFields(3973);
        if (noteFields == null) { failure = "no-schema-3973"; return false; }
        int rtfQi = -1;
        bool rtfRead = false;
        foreach (var field in noteFields)
        {
            if (field.Declaring != 3973) continue;
            if (field is { Name: "m_oRtfData" })
            {
                int before = queue.Count;
                ReadField(cur, field, queue, 1, null);
                if (queue.Count == before)
                {
                    rtfQi = -1;
                }
                else
                {
                    if (queue.Count != before + 1 || queue[before].Cls != 3487)
                    {
                        failure = $"rtf-queue before={before} after={queue.Count}";
                        return false;
                    }
                    rtfQi = before;
                }
                rtfRead = true;
            }
            else ReadField(cur, field, queue, 1, null);
        }
        if (!rtfRead) { failure = "missing-rtf-field"; return false; }
        text = (ox, oy, oz, hx, hy, bx, by, height, width, attrId, flags, rtfQi);
        return true;
    }

    private static bool TryReadTagNoteData(Cursor cur, List<(ushort Cls, uint Id)> queue,
        out (double Ox, double Oy, double Oz, double Hx, double Hy, double Bx, double By, double Height, double Width, int AttrId, int Flags, bool Wrap, List<TagLabelParameter> Params) label, out string failure)
    {
        label = default;
        failure = "ok";
        if (!TryReadTextDataBase(cur, queue, out double ox, out double oy, out double oz,
            out double hx, out double hy, out double bx, out double by, out double height, out double width,
            out int attrId, out int flags, out bool wrap, out string baseFailure))
        {
            failure = baseFailure;
            return false;
        }
        var tagFields = SerializationFields(3932);
        if (tagFields == null) { failure = "no-schema-3932"; return false; }
        var collected = new List<TagLabelParameter>();
        bool arrRead = false;
        foreach (var field in tagFields)
        {
            if (field.Declaring != 3932) continue;
            if (field is { Name: "m_paramDataFormattingArr" })
            {
                if (field is not { Type: 14, Mods: 80 })
                {
                    failure = $"parr-type t={field.Type} mods={field.Mods}";
                    return false;
                }
                uint count = ReadU32(cur);
                if (count == 0xFFFFFFFF) count = 0;
                if (count > 1000) { failure = "parr-count"; return false; }
                for (uint i = 0; i < count; i++)
                {
                    if (!TryReadTagParam(cur, queue, out var param, out string paramFailure))
                    {
                        failure = $"parr[{i}] {paramFailure}";
                        return false;
                    }
                    collected.Add(param!);
                }
                arrRead = true;
            }
            else ReadField(cur, field, queue, 1, null);
        }
        if (!arrRead) { failure = "missing-parr"; return false; }
        label = (ox, oy, oz, hx, hy, bx, by, height, width, attrId, flags, wrap, collected);
        return true;
    }

    private static bool TryReadTagParam(Cursor cur, List<(ushort Cls, uint Id)> queue,
        out TagLabelParameter? param, out string failure)
    {
        param = default;
        failure = "ok";
        var paramFields = SerializationFields(3929);
        if (paramFields == null) { failure = "no-schema-3929"; return false; }
        int paramId = 0, leadingSpaces = 0;
        string prefix = "", suffix = "";
        int formatStart = -1, formatEnd = -1;
        bool leadingLineBreak = false, secondarySource = false;
        bool idRead = false, preRead = false, samRead = false, sufRead = false;
        foreach (var field in paramFields)
        {
            if (field is { Declaring: 3929, Name: "m_paramId" })
            {
                if (field is not { Type: 14, Mods: 0, Ref: 20 }) { failure = "paramid-type"; return false; }
                paramId = ReadElementId(cur); idRead = true;
            }
            else if (field is { Declaring: 3929, Name: "m_prefix" })
            {
                prefix = ReadString(cur); preRead = true;
            }
            else if (field is { Declaring: 3929, Name: "m_sampleText" })
            {
                ReadString(cur); samRead = true;
            }
            else if (field is { Declaring: 3929, Name: "m_suffix" })
            {
                suffix = ReadString(cur); sufRead = true;
            }
            else if (field is { Declaring: 3929, Name: "m_formatOptions", Type: 14, Mods: 0, Ref: 84 })
            {
                formatStart = cur.Pos;
                ReadField(cur, field, queue, 1, null);
                formatEnd = cur.Pos;
            }
            else if (field is { Declaring: 3929, Name: "m_leadingSpaces", Type: 4, Mods: 0 })
                leadingSpaces = ReadI32(cur);
            else if (field is { Declaring: 3929, Name: "m_bLeadingLineBreak", Type: 1, Mods: 0 })
            {
                if (!cur.Take(1)) throw Fail;
                leadingLineBreak = cur.D[cur.Pos - 1] == 1;
            }
            else if (field is { Declaring: 3929, Name: "m_bIsParamFromSecondarySource", Type: 1, Mods: 0 })
            {
                if (!cur.Take(1)) throw Fail;
                secondarySource = cur.D[cur.Pos - 1] == 1;
            }
            else ReadField(cur, field, queue, 1, null);
        }
        if (!idRead || !preRead || !samRead || !sufRead) { failure = "missing-param"; return false; }
        UnitFormatOption? format = null;
        if (formatStart >= 0 && (BuiltInParameter)paramId is BuiltInParameter.PROPERTY_SEGMENT_N_S
            or BuiltInParameter.PROPERTY_SEGMENT_BEARING or BuiltInParameter.PROPERTY_SEGMENT_E_W
            or BuiltInParameter.PROPERTY_SEGMENT_DISTANCE)
        {
            format = ReadFormatOptionOfFile(cur.D, ref formatStart, formatEnd);
            if (formatStart != formatEnd) format = null;
        }
        param = new(paramId, prefix, suffix, format, leadingSpaces, leadingLineBreak, secondarySource);
        return true;
    }

    private static bool TryReadRtfData(Cursor cur,
        out byte[] rtf, out string failure)
    {
        rtf = [];
        failure = "ok";
        var rtfFields = SerializationFields(3487);
        if (rtfFields == null) { failure = "no-schema-3487"; return false; }
        foreach (var field in rtfFields)
        {
            if (field is { Declaring: 3487, Name: "m_arrRtfStream" })
            {
                if (field is not { Type: 2, Mods: 80 }) { failure = "rtf-type"; return false; }
                uint count = ReadU32(cur);
                if (count == 0xFFFFFFFF) count = 0;
                if (count > 1_000_000) { failure = "rtf-count"; return false; }
                int at = TakeRtfBytes(cur, (int)count);
                if (at < 0) { failure = "rtf-bytes"; return false; }
                rtf = new byte[count];
                System.Buffer.BlockCopy(cur.D, at, rtf, 0, (int)count);
            }
            else { failure = $"rtf-unexpected {field.Declaring}.{field.Name}"; return false; }
        }
        return true;
    }

    private static int TakeRtfBytes(Cursor c, int n)
    {
        if (n < 0 || c.Pos + n > c.End) return -1;
        int p = c.Pos;
        c.Pos += n;
        return p;
    }

    /// <summary>Reads a line pattern: the LinePatternElem root (class 2325) owns exactly one deferred LinePattern
    /// (class 2324) through m_pLinePattern. The segments are (data in feet, type 0 dash / 1 space / 2 dot).
    /// False when anything fails to decode.</summary>
    internal static bool TryExtractLinePattern(
        byte[] d, int blockStart, uint dataSize, ushort classId,
        out string name, out List<(double Data, int Type)> segs)
    {
        name = "";
        segs = new();
        if (classId != 2325
            || blockStart < 0
            || dataSize > int.MaxValue
            || (long)blockStart + NarrowHeader.MinimumLength + dataSize > d.Length
            || dataSize < 6
            || BitConverter.ToUInt32(d, blockStart + NarrowHeader.SizeOffset) != dataSize
            || NarrowHeader.ClassTag(d, blockStart) != classId)
            return false;
        var fields = SerializationFields(classId);
        var patternFields = SerializationFields(2324);
        if (fields == null || patternFields == null
            || fields.Count(field => field is { Declaring: 2325, Name: "m_pLinePattern", Type: 14, Mods: 1 }) != 1
            || !patternFields.Any(field => field is { Declaring: 2324, Name: "m_name", Type: 8, Mods: 96 })
            || !patternFields.Any(field => field is { Declaring: 2324, Name: "m_segs", Type: 14, Mods: 80, Ref: 2319 }))
            return false;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize) return false;

        var cur = new Cursor { D = d, Pos = blockStart + NarrowHeader.FieldsOffset, End = payloadEnd - 4 };
        var queue = new List<(ushort Cls, uint Id)>();
        int patternIndex = -1;
        try
        {
            foreach (var field in fields)
            {
                int before = queue.Count;
                ReadField(cur, field, queue, 0, null);
                if (field is not { Declaring: 2325, Name: "m_pLinePattern" }) continue;
                if (queue.Count != before + 1 || queue[before].Cls != 2324) return false;
                patternIndex = before;
            }
            if (patternIndex < 0) return false;

            for (int queueIndex = 0; queueIndex < patternIndex; queueIndex++)
            {
                ushort queuedClass = queue[queueIndex].Cls;
                if (ParamSetTags.TryGetValue(queuedClass, out var parameterStore))
                {
                    uint count = ReadU32(cur);
                    if (count > 100_000) return false;
                    var recordFields = SerializationFields(parameterStore.RecordClass);
                    if (recordFields == null) return false;
                    for (uint index = 0; index < count; index++)
                        foreach (var recordField in recordFields)
                            ReadField(cur, recordField, new List<(ushort, uint)>(), 0, null);
                    continue;
                }
                foreach (var queuedField in SerializationFields(queuedClass) ?? throw Fail)
                    ReadField(cur, queuedField, queue, 1, null);
            }

            string patternName = "";
            var segments = new List<(double Data, int Type)>();
            bool nameRead = false, segsRead = false;
            foreach (var patternField in patternFields)
            {
                if (patternField is { Declaring: 2324, Name: "m_name" })
                {
                    patternName = ReadString(cur);
                    nameRead = true;
                }
                else if (patternField is { Declaring: 2324, Name: "m_segs" })
                {
                    uint count = ReadU32(cur);
                    if (count == 0xFFFFFFFF) count = 0;
                    if (count > 1000) return false;
                    for (uint i = 0; i < count; i++)
                    {
                        double data = ReadF64(cur);
                        int type = ReadI32(cur);
                        segments.Add((data, type));
                    }
                    segsRead = true;
                }
                else ReadField(cur, patternField, queue, 1, null);
            }
            if (!nameRead || !segsRead) return false;
            name = patternName;
            segs = segments;
            return true;
        }
        catch (DecodeFail) { return false; }
    }

    /// <summary>Reads the name of a category element: the CategoryElem root (class
    /// 632) owns exactly one deferred Category (class 629) through m_pCategory, and Category.m_name is that object's
    /// first serialized field. The root and every deferred object queued before the Category are walked in order, as for
    /// <see cref="ExtractMaterialName(byte[], int, uint, ushort)"/>. Null when anything fails to decode.</summary>
    internal static string? ExtractCategoryName(byte[] d, int blockStart, uint dataSize, ushort classId)
    {
        if (classId != 632
            || blockStart < 0
            || dataSize > int.MaxValue
            || (long)blockStart + NarrowHeader.MinimumLength + dataSize > d.Length
            || dataSize < 6
            || BitConverter.ToUInt32(d, blockStart + NarrowHeader.SizeOffset) != dataSize
            || NarrowHeader.ClassTag(d, blockStart) != classId)
            return null;
        var fields = SerializationFields(classId);
        var categoryFields = SerializationFields(629);
        if (fields == null || categoryFields == null || categoryFields.Count == 0
            || categoryFields[0] is not { Declaring: 629, Name: "m_name", Type: 8, Mods: 96 }
            || fields.Count(field => field is { Declaring: 632, Name: "m_pCategory", Type: 14, Mods: 1 }) != 1)
            return null;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize) return null;

        var cur = new Cursor { D = d, Pos = blockStart + NarrowHeader.FieldsOffset, End = payloadEnd - 4 };
        var queue = new List<(ushort Cls, uint Id)>();
        int categoryIndex = -1;
        try
        {
            foreach (var field in fields)
            {
                int before = queue.Count;
                ReadField(cur, field, queue, 0, null);
                if (field is not { Declaring: 632, Name: "m_pCategory" }) continue;
                if (queue.Count != before + 1 || queue[before].Cls != 629) return null;
                categoryIndex = before;
            }
            if (categoryIndex < 0) return null;

            for (int queueIndex = 0; queueIndex < categoryIndex; queueIndex++)
            {
                ushort queuedClass = queue[queueIndex].Cls;
                if (ParamSetTags.TryGetValue(queuedClass, out var parameterStore))
                {
                    uint count = ReadU32(cur);
                    if (count > 100_000) return null;
                    var recordFields = SerializationFields(parameterStore.RecordClass);
                    if (recordFields == null) return null;
                    for (uint index = 0; index < count; index++)
                        foreach (var recordField in recordFields)
                            ReadField(cur, recordField, new List<(ushort, uint)>(), 0, null);
                    continue;
                }
                foreach (var queuedField in SerializationFields(queuedClass) ?? throw Fail)
                    ReadField(cur, queuedField, queue, 1, null);
            }
            return ReadString(cur);
        }
        catch (DecodeFail) { return null; }
    }

    // (class, m_version) pairs whose persisted own-field layout is read below. A step of any
    // other version is not guessed.
    private static readonly HashSet<(ushort Class, int Version)> ExactWallGeomStepVersions = new()
    {
        (365, 0), (500, 7), (596, 0), (677, 9), (677, 12), (977, 9), (977, 12), (1502, 0),
        (1621, 2), (2256, 7), (2262, 16), (4036, 2), (4098, 3), (4137, 133), (4138, 1),
        (4147, 1), (4151, 3), (4153, 0), (4153, 3), (4153, 4), (4155, 1), (4155, 33),
    };

    // The classes of those pairs. The top-attachment walk accepts any m_version of them: the layout read below follows
    // the class schema, and on Autodesk's samples of Revit 2020 to 2025 every wall the strict pairs read keeps its value,
    // each wall reads the same in every save of its project, and rac_advanced 2020 equals Revit's IFC2X3 export of it
    // on all 146 walls (ExtendToStructure; the strict pairs read none of them).
    private static readonly HashSet<ushort> ExactWallGeomStepClasses =
        ExactWallGeomStepVersions.Select(pair => pair.Class).ToHashSet();

    /// <summary>Reads one wall geometry step. GeomGenerator persists its face, curve and
    /// edge history tables as counted FaceHistEntry (16 bytes), CurveHistEntry (24) and
    /// EdgeHistEntry (20) records, followed by an empty reverse table, m_id, then GeomStep's
    /// m_version, m_flags and m_pElem back-reference. Own fields follow in schema order;
    /// containers are counted: EndInfo 9 bytes, the exposed-face map 12, pair&lt;int,
    /// ElementId&gt; 8, an affected-edge entry an ElementId plus a counted tag set, a merged
    /// face entry an int key plus a counted int set.</summary>
    /// <summary>The same step read by the field list of the file (an older release stores other records and fields than Revit 2022 does).</summary>
    private static bool ReadWallGeomStepByFields(
        Cursor c, ushort classId, out uint owner, out bool joinsTop, out string? failure,
        out (int Offset, uint Count) topTargets, out bool? joinsBase, bool anyVersion)
    {
        joinsBase = false;
        topTargets = default;
        owner = 0;
        joinsTop = false;
        failure = null;
        var fields = SerializationFields(classId);
        if (fields == null || !ExactWallGeomStepClasses.Contains(classId)) { failure = "class"; return false; }
        var scratch = new List<(ushort, uint)>();
        int version = 0, idsAt = -1, baseOrTop = -1;
        uint targets = 0;
        // The history tables of an older release end in runs of empty words that the walk of a stored tail accepts.
        bool tailWalk = c.TailWalk;
        c.TailWalk = true;
        try
        {
        foreach (var field in fields)
        {
            int at = c.Pos;
            if (at + 4 > c.End) throw Fail;
            switch (field.Declaring, field.Name)
            {
                case (97, "m_edgeHistTableReverse"):
                    // A step with a reverse edge history of entries is not one of the plain steps this reads (empty words are the
                    // empty marker).
                    if (c.CurrentTrackedReverseHistoryPresent)
                        for (int word = at; word + 4 <= c.CurrentTrackedReverseHistoryEnd; word += 4)
                            if (BitConverter.ToUInt32(c.D, word) is not (0 or 0xFFFFFFFF)) { failure = "reverse"; return false; }
                    break;
                case (96, "m_version"): version = BitConverter.ToInt32(c.D, at); break;
                case (96, "m_pElem"): owner = BitConverter.ToUInt32(c.D, at); break;
                case (2262, "m_ids"):
                    uint n = BitConverter.ToUInt32(c.D, at);
                    targets = n == 0xFFFFFFFF ? 0 : n;
                    idsAt = at + 4;
                    break;
                case (2262, "m_baseOrTop"): baseOrTop = BitConverter.ToInt32(c.D, at); break;
            }
            ReadField(c, field, scratch, 0, null);
        }
        }
        finally { c.TailWalk = tailWalk; }
        if (!anyVersion && !ExactWallGeomStepVersions.Contains((classId, version))) { failure = $"v{version}"; return false; }
        if (classId == 2262)
        {
            if (targets == 0 || baseOrTop is not (0 or 1)) { failure = "join to roof"; return false; }
            joinsTop = baseOrTop == 1;
            if (joinsTop) topTargets = (idsAt, targets);
            else joinsBase = BaseAttachment(c.D, idsAt, targets);
        }
        return true;
    }

    /// <summary>A base attachment needs a target; without a valid one it is unknown.</summary>
    private static bool? BaseAttachment(byte[] data, int offset, uint count)
    {
        for (int index = 0; index < count; index++)
            if (ReadIdAt(data, offset + IdBytes * index) > 0) return true;
        return null;
    }

    private static bool TryReadExactWallGeomStep(
        Cursor c, ushort classId, out uint owner, out bool joinsTop, out string? failure,
        out (int Offset, uint Count) topTargets, out bool? joinsBase, bool anyVersion = false)
    {
        joinsBase = false;
        topTargets = default;
        owner = 0;
        joinsTop = false;
        failure = null;
        if (FileViewActive) return ReadWallGeomStepByFields(c, classId, out owner, out joinsTop, out failure, out topTargets, out joinsBase, anyVersion);
        uint Count()
        {
            uint n = ReadU32(c);
            if (n == 0xFFFFFFFF) return 0;
            if (n > 100_000) throw Fail;
            return n;
        }
        void Skip(long bytes)
        {
            if (bytes < 0 || c.Pos + bytes > c.End) throw Fail;
            c.Pos += (int)bytes;
        }
        byte U8()
        {
            if (c.Pos + 1 > c.End) throw Fail;
            return c.D[c.Pos++];
        }

        Skip(16L * Count());
        Skip(24L * Count());
        Skip(20L * Count());
        uint reverse = ReadU32(c);
        if (reverse is not (0 or 0xFFFFFFFF)) { failure = "reverse"; return false; }
        ReadI32(c);
        int version = ReadI32(c);
        ReadI32(c);
        owner = ReadU32(c);
        if (anyVersion ? !ExactWallGeomStepClasses.Contains(classId) : !ExactWallGeomStepVersions.Contains((classId, version)))
        {
            failure = $"v{version}";
            return false;
        }

        switch (classId)
        {
            case 365 or 596 or 1502 or 4036 or 4153:
                break;
            case 500:
                ReadI32(c);
                break;
            case 1621:
                ReadI32(c);
                U8();
                break;
            case 2256:
                ReadI32(c);
                ReadI32(c);
                U8();
                Skip(9L * Count());
                Skip(9L * Count());
                Skip(12L * Count());
                break;
            case 2262:
            {
                uint targets = Count();
                int targetsOffset = c.Pos;
                Skip(4L * targets);
                int baseOrTop = ReadI32(c);
                ReadI32(c);
                if (targets == 0 || baseOrTop is not (0 or 1)) { failure = "join to roof"; return false; }
                joinsTop = baseOrTop == 1;
                if (baseOrTop == 0) joinsBase = BaseAttachment(c.D, targetsOffset, targets);
                if (joinsTop) topTargets = (targetsOffset, targets);
                break;
            }
            case 4098:
                Skip(8L * Count());
                Skip(8L * Count());
                break;
            case 4147:
            {
                uint affected = Count();
                for (uint index = 0; index < affected; index++)
                {
                    ReadI32(c);
                    Skip(4L * Count());
                }
                Skip(4L * Count());
                Skip(4L * Count());
                break;
            }
            case 677 or 977:
            {
                ReadI32(c);
                U8();
                U8();
                U8();
                if (classId == 977)
                {
                    uint merged = Count();
                    for (uint index = 0; index < merged; index++)
                    {
                        ReadI32(c);
                        Skip(4L * Count());
                    }
                    for (int index = 0; index < 5; index++) U8();
                }
                else
                {
                    uint affected = Count();
                    for (uint index = 0; index < affected; index++)
                    {
                        ReadI32(c);
                        Skip(4L * Count());
                    }
                    Skip(4L * Count());
                    U8();
                    U8();
                }
                break;
            }
            case 4137 or 4138 or 4151 or 4155:
                ReadI32(c);
                ReadI32(c);
                ReadI32(c);
                ReadI32(c);
                U8();
                U8();
                U8();
                Skip(Count());
                if (classId == 4151)
                {
                    Skip(4L * 2 + 4L * 4);
                    ReadI32(c);
                }
                else if (classId == 4138)
                {
                    ReadI32(c);
                    U8();
                }
                else if (classId == 4155)
                {
                    ReadI32(c);
                    ReadI32(c);
                }
                break;
            default:
                failure = "class";
                return false;
        }
        return true;
    }

    private static void ReadTrackedPointerContainer(Cursor cur,
        List<(ushort Cls, uint Id)> queue, HashSet<int> trackedQueueIndices)
    {
        uint count = ReadU32(cur);
        if (count == 0xFFFFFFFF) return;
        if (count > 1_000_000) throw Fail;
        for (uint index = 0; index < count; index++)
        {
            int queueIndex = queue.Count;
            ReadPtr(cur, queue);
            if (queue.Count != queueIndex + 1) throw Fail;
            trackedQueueIndices.Add(queueIndex);
        }
    }

    private static bool TryRecoverSerializedLineLoops(byte[] data, int start, int end,
        IReadOnlyDictionary<int, int> lineCounts,
        out Dictionary<int, List<(double[] Start, double[] End)>> recovered)
    {
        recovered = new();
        var orderedCounts = lineCounts.OrderBy(pair => pair.Key).ToList();
        if (orderedCounts.Count == 0 || orderedCounts.Any(pair => pair.Value < 3))
            return false;

        Dictionary<int, List<(double[] Start, double[] End)>>? unique = null;
        for (int candidateStart = start; candidateStart < end; candidateStart++)
        {
            int position = candidateStart;
            var candidate = new Dictionary<int, List<(double[] Start, double[] End)>>();
            bool valid = true;
            foreach (var (loopIndex, lineCount) in orderedCounts)
            {
                var lines = new List<(double[] Start, double[] End)>(lineCount);
                for (int lineIndex = 0; lineIndex < lineCount; lineIndex++)
                {
                    if (!TryReadSerializedGLine(data, ref position, end, out var line))
                    {
                        valid = false;
                        break;
                    }
                    lines.Add(line);
                }
                if (!valid || !TryOrderClosedLineLoop(lines, out _))
                {
                    valid = false;
                    break;
                }
                candidate[loopIndex] = lines;
            }
            if (!valid) continue;
            // The serialized pointer classes, line grammar, exact line count and closed
            // topology must identify one and only one deferred sequence. Ambiguity is a
            // hard failure; no nearest-offset or geometric ranking is used.
            if (unique != null) return false;
            unique = candidate;
        }
        if (unique == null) return false;
        recovered = unique;
        return true;
    }

    private static bool TryReadSerializedGLine(byte[] data, ref int position, int end,
        out (double[] Start, double[] End) line)
    {
        line = default;
        if (position + 4 > end) return false;
        var node = GInfoLayout;
        uint inlineFlags = position + node.Size <= end
            ? BitConverter.ToUInt32(data, position + node.Flags) : 0;
        if ((inlineFlags & 0xFF00FF) == 0x080004)
        {
            position += node.Size;
        }
        else if (BitConverter.ToUInt32(data, position) == 0)
            position += 4;
        else return false;
        if (position + 8 * 8 > end) return false;
        double ep0 = BitConverter.ToDouble(data, position);
        double ep1 = BitConverter.ToDouble(data, position + 8);
        var origin = new[]
        {
            BitConverter.ToDouble(data, position + 16),
            BitConverter.ToDouble(data, position + 24),
            BitConverter.ToDouble(data, position + 32),
        };
        var direction = new[]
        {
            BitConverter.ToDouble(data, position + 40),
            BitConverter.ToDouble(data, position + 48),
            BitConverter.ToDouble(data, position + 56),
        };
        position += 64;
        if (!double.IsFinite(ep0) || !double.IsFinite(ep1)
            || origin.Concat(direction).Any(value => !double.IsFinite(value)))
            return false;
        double directionLength = Math.Sqrt(direction.Sum(value => value * value));
        double roundoff = 4096 * 2.2204460492503131e-16
            * Math.Max(1.0, directionLength);
        if (Math.Abs(directionLength - 1) > roundoff || ep0 == ep1) return false;
        line =
        (
            [origin[0] + direction[0] * ep0,
                origin[1] + direction[1] * ep0,
                origin[2] + direction[2] * ep0],
            [origin[0] + direction[0] * ep1,
                origin[1] + direction[1] * ep1,
                origin[2] + direction[2] * ep1]
        );
        return true;
    }

    internal static bool TryOrderClosedLineLoop(
        IReadOnlyList<(double[] Start, double[] End)> lines,
        out IReadOnlyList<double[]> vertices)
    {
        vertices = [];
        if (lines.Count < 3) return false;
        double scale = Math.Max(1.0, lines
            .SelectMany(line => line.Start.Concat(line.End)).Select(Math.Abs).Max());
        double roundoff = 4096 * 2.2204460492503131e-16 * scale;
        static double Distance(double[] first, double[] second)
        {
            double dx = first[0] - second[0];
            double dy = first[1] - second[1];
            double dz = first[2] - second[2];
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        bool TryOrientation(bool reverseFirst, out List<double[]> ordered)
        {
            ordered = new();
            double[] start = reverseFirst ? lines[0].End : lines[0].Start;
            double[] current = reverseFirst ? lines[0].Start : lines[0].End;
            ordered.Add(start);
            for (int index = 1; index < lines.Count; index++)
            {
                var line = lines[index];
                if (Distance(current, line.Start) <= roundoff)
                {
                    ordered.Add(current);
                    current = line.End;
                }
                else if (Distance(current, line.End) <= roundoff)
                {
                    ordered.Add(current);
                    current = line.Start;
                }
                else return false;
            }
            return Distance(current, start) <= roundoff;
        }

        if (!TryOrientation(false, out var result)
            && !TryOrientation(true, out result))
            return false;
        vertices = result;
        return true;
    }

    /// <summary>Decode a CurveElem (0x346) block fully (root + all deferred objects) and
    /// return the curve's line style, length, and the geometry of a closed horizontal circle.
    /// Detail arcs store geometry as deferred GArc/GLine/GEllipse objects the pattern scan
    /// couldn't reach; the full schema walk with rules R1-R7 recovers them.</summary>
    public static (int GStyle, double Length, (double X, double Y, double Radius)? Circle, Model.LocationCurve? Arc)?
        ExtractCurveGeometry(byte[] d, int blockStart, uint dataSize)
    {
        var fields = SerializationFields(0x346);
        if (fields == null) return null;
        int payloadStart = blockStart + NarrowHeader.FieldsOffset;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (payloadEnd > d.Length || payloadEnd - payloadStart < 6) return null;
        if (BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize) return null;

        var cur = new Cursor { D = d, Pos = payloadStart, End = payloadEnd - 4, Curves = new() };
        var queue = new List<(ushort Cls, uint Id)>();
        (double X, double Y, double Radius)? circle = null;
        int driver = -1, driveArc = -1;
        Model.LocationCurve? arc = null;
        try
        {
            foreach (var f in fields)
            {
                int before = queue.Count;
                ReadField(cur, f, queue, 0, null);
                if (f.Declaring == 838 && f.Name == "m_pCurveDriver" && queue.Count == before + 1 && queue[before].Cls == 929)
                    driver = before;
            }
            // Process the FULL deferred queue (not just param stores), capturing each
            // GArc/GLine/GEllipse object's geometry.
            for (int i = 0; i < queue.Count; i++)
            {
                var (cls, _) = queue[i];
                if (ParamSetTags.ContainsKey(cls))
                {
                    // Param store: [count] x record - skip its bytes to stay aligned.
                    uint n = ReadU32(cur);
                    if (n > 100_000) throw Fail;
                    var rf = SerializationFields(ParamSetTags[cls].RecordClass) ?? throw Fail;
                    for (uint k = 0; k < n; k++)
                        foreach (var f2 in rf) ReadField(cur, f2, new List<(ushort, uint)>(), 0, null);
                    continue;
                }
                var qf = SerializationFields(cls);
                if (qf == null) throw Fail;
                bool isCurve = cls is 0x7B6 or 0x7DA or 0x6C8;
                if (isCurve) { cur.Ep0 = cur.Ep1 = cur.Radius = cur.XLen = cur.YLen = 0; }
                if (cls == 0x7B6) cur.FamilyLineCapture = new();
                double[]? center = null, x = null, y = null;
                foreach (var sf in qf)
                {
                    int before = queue.Count, pos = cur.Pos;
                    ReadField(cur, sf, queue, 1, null);
                    if (i == driver && sf.Declaring == 87 && sf.Name == "m_pCrv" && queue.Count == before + 1 && queue[before].Cls == 1974)
                        driveArc = before;
                    if (i != driveArc || sf.Declaring != 1974 || cur.Pos - pos != 24) continue;
                    double[] Vector() => [BitConverter.ToDouble(d, pos), BitConverter.ToDouble(d, pos + 8), BitConverter.ToDouble(d, pos + 16)];
                    switch (sf.Name)
                    {
                        case "m_center": center = Vector(); break;
                        case "m_xVec": x = Vector(); break;
                        case "m_yVec": y = Vector(); break;
                    }
                }
                if (i == driveArc && center != null && x != null && y != null)
                    arc = CreateCurveElementArc(center, x, y, cur.Radius, cur.Ep0, cur.Ep1);
                if (isCurve)
                    cur.Curves!.Add((cls, cur.Ep0, cur.Ep1, cur.Radius, cur.XLen, cur.YLen));
                if (cur.FamilyLineCapture is { } vectors)
                {
                    double sweep = Math.Abs(cur.Ep1 - cur.Ep0);
                    if ((sweep < 1e-12 || Math.Abs(sweep - 2 * Math.PI) < 1e-9)
                        && cur.Radius > 0 && double.IsFinite(cur.Radius)
                        && vectors.GetValueOrDefault("m_center") is [var cx, var cy, var cz]
                        && double.IsFinite(cx) && double.IsFinite(cy) && double.IsFinite(cz)
                        && vectors.GetValueOrDefault("m_xVec") is [var ax, var ay, var az]
                        && vectors.GetValueOrDefault("m_yVec") is [var bx, var by, var bz]
                        && Math.Abs(az) < 1e-8 && Math.Abs(bz) < 1e-8
                        && Math.Abs(ax * ax + ay * ay - 1) < 1e-8
                        && Math.Abs(bx * bx + by * by - 1) < 1e-8
                        && Math.Abs(ax * bx + ay * by) < 1e-8)
                        circle = (cx, cy, cur.Radius);
                    cur.FamilyLineCapture = null;
                }
            }
        }
        catch (DecodeFail) { circle = null; } // Keep metadata from fully traversed objects.

        double? length = null;
        // Prefer a GArc/GEllipse over a GLine (a detail arc may carry a helper line).
        foreach (var pref in new[] { 0x7B6, 0x7DA, 0x6C8 })
        {
            foreach (var g in cur.Curves!)
            {
                if (g.Kind != pref) continue;
                length = g.Kind switch
                {
                    0x7B6 => MeasureCurveArc(g.Ep0, g.Ep1, g.R),
                    0x7DA => MeasureCurveEllipse(g.Ep0, g.Ep1, g.XL, g.YL),
                    _ => Math.Abs(g.Ep1 - g.Ep0), // GLine: parameters are distances.
                };
                break;
            }
            if (length != null) break;
        }

        int gs = cur.GStyle == int.MinValue ? -1 : cur.GStyle;
        if (gs < 0 && length == null) return null;
        // A circle can be accompanied by a straight helper curve.
        return (gs, length ?? 0, cur.Pos == cur.End && cur.Curves!.Count(g => g.Kind != 0x6C8) == 1 ? circle : null, arc);
    }

    internal static double MeasureCurveArc(double start, double end, double radius)
    {
        double sweep = Math.Abs(end - start);
        return (sweep < 1e-12 ? 2 * Math.PI : sweep) * radius;
    }

    internal static double MeasureCurveEllipse(double start, double end, double xRadius, double yRadius)
    {
        if (Math.Abs(end - start) < 1e-12) { start = 0; end = 2 * Math.PI; }
        const int sampleCount = 512;
        double previousX = 0, previousY = 0, length = 0;
        for (int sample = 0; sample < sampleCount; sample++)
        {
            double t = start + (end - start) * sample / (sampleCount - 1);
            double x = xRadius * Math.Cos(t), y = yRadius * Math.Sin(t);
            double dx = x - previousX, dy = y - previousY;
            if (sample != 0) length += Math.Sqrt(dx * dx + dy * dy);
            previousX = x;
            previousY = y;
        }
        return length;
    }

    private static Model.LocationCurve? CreateCurveElementArc(double[] center, double[] x, double[] y, double radius, double start, double end)
    {
        if (!center.Concat(x).Concat(y).All(double.IsFinite) || !(radius > 0 && double.IsFinite(radius))
            || !double.IsFinite(start) || !double.IsFinite(end)) return null;
        const double tolerance = 1e-8;
        static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        if (Math.Abs(Dot(x, x) - 1) > tolerance || Math.Abs(Dot(y, y) - 1) > tolerance || Math.Abs(Dot(x, y)) > tolerance)
            return null;
        if (Math.Abs(end - start) < 1e-12) end = start + 2 * Math.PI;
        double sweep = Math.Abs(end - start);
        double length = sweep * radius;
        if (!(sweep > 0 && sweep <= 2 * Math.PI + tolerance && double.IsFinite(length))) return null;
        var first = Model.GridAxis.PointOnArc(center, radius, x, y, start);
        var last = Model.GridAxis.PointOnArc(center, radius, x, y, end);
        if (!first.Concat(last).All(double.IsFinite)) return null;
        return new Model.LocationCurve
        {
            CurveType = "Arc",
            StartPoint = first,
            EndPoint = last,
            Length = length,
            ArcCenter = center,
            ArcRadius = radius,
            ArcXDirection = x,
            ArcYDirection = y,
            ArcStartParameter = start,
            ArcEndParameter = end,
        };
    }

    /// <summary>Decode the two coordinate representations stored by a BasePoint block.
    /// For the survey point their relation is Shared = ProjectLocation(Internal), which
    /// lets the reader recover the translation part of the active shared transform.</summary>
    public static (double[] Internal, double[] Shared)? ExtractBasePointCoordinates(
        byte[] d, int blockStart, uint dataSize, ushort classId)
    {
        if (classId != 480) return null;
        var fields = SerializationFields(classId);
        if (fields == null) return null;
        int payloadStart = blockStart + NarrowHeader.FieldsOffset;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (payloadEnd > d.Length || payloadEnd - payloadStart < 6) return null;
        if (BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize) return null;

        var cur = new Cursor
        {
            D = d,
            Pos = payloadStart,
            End = payloadEnd - 4,
        };
        var queue = new List<(ushort Cls, uint Id)>();
        try
        {
            foreach (var f in fields) ReadField(cur, f, queue, 0, null);
            for (int i = 0; i < queue.Count; i++)
            {
                var (cls, _) = queue[i];
                if (ParamSetTags.TryGetValue(cls, out var tag))
                {
                    uint n = ReadU32(cur);
                    if (n > 100_000) throw Fail;
                    var rf = SerializationFields(tag.RecordClass) ?? throw Fail;
                    for (uint k = 0; k < n; k++)
                        foreach (var f2 in rf) ReadField(cur, f2, new List<(ushort, uint)>(), 0, null);
                    continue;
                }
                var qf = SerializationFields(cls);
                if (qf == null) throw Fail;
                foreach (var sf in qf) ReadField(cur, sf, queue, 1, null);
                if (cur.BasePointInternal != null && cur.BasePointShared != null)
                    return (cur.BasePointInternal, cur.BasePointShared);
            }
        }
        catch (DecodeFail) { } // Expected: an unsupported or truncated field ends the scan; fall through to the no-value result
        return cur.BasePointInternal != null && cur.BasePointShared != null
            ? (cur.BasePointInternal, cur.BasePointShared)
            : null;
    }

    /// <summary>Decode a GeoLocation (Revit ProjectLocation): the Trf its InstanceInfo stores
    /// (nine row-major matrix doubles and the origin, feet) and the id of its GeoSite symbol.
    /// Null when the block does not reach the InstanceInfo or the Trf is not fully read.</summary>
    public static (double[] Rotation, double[] Origin, int SymbolId)? ExtractGeoLocation(
        byte[] d, int blockStart, uint dataSize, ushort classId)
    {
        if (classId != 2070) return null;
        var fields = SerializationFields(classId);
        if (fields == null) return null;
        int payloadStart = blockStart + NarrowHeader.FieldsOffset;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (payloadEnd > d.Length || payloadEnd - payloadStart < 6) return null;
        if (BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize) return null;

        var cur = new Cursor
        {
            D = d,
            Pos = payloadStart,
            End = payloadEnd - 4,
            GeoLocationExtraction = true,
        };
        var queue = new List<(ushort Cls, uint Id)>();
        try
        {
            foreach (var f in fields) ReadField(cur, f, queue, 0, null);
            for (int i = 0; i < queue.Count; i++)
            {
                var (cls, _) = queue[i];
                if (ParamSetTags.TryGetValue(cls, out var tag))
                {
                    uint n = ReadU32(cur);
                    if (n > 100_000) throw Fail;
                    var rf = SerializationFields(tag.RecordClass) ?? throw Fail;
                    for (uint k = 0; k < n; k++)
                        foreach (var f2 in rf) ReadField(cur, f2, new List<(ushort, uint)>(), 0, null);
                    continue;
                }
                var qf = SerializationFields(cls) ?? throw Fail;
                foreach (var sf in qf) ReadField(cur, sf, queue, 1, null);
                if (cur.GeoRotation != null && cur.GeoOrigin != null && cur.GeoSymbolId != null)
                    return (cur.GeoRotation, cur.GeoOrigin, cur.GeoSymbolId.Value);
            }
        }
        catch (DecodeFail) { } // Expected: an unsupported or truncated field ends the scan; fall through to the no-value result
        return cur.GeoRotation != null && cur.GeoOrigin != null && cur.GeoSymbolId != null
            ? (cur.GeoRotation, cur.GeoOrigin, cur.GeoSymbolId.Value)
            : null;
    }

    /// <summary>Decode the exact finite Grid curve from DatumPlane.m_pSurface. Its Plane
    /// stores the local U interval in Surface.m_Envelope and the world origin/X vector;
    /// the authored endpoints are P(Umin) and P(Umax). No model bounds are involved.</summary>
    public static GridDatum? ExtractGridDatum(byte[] d, int blockStart, uint dataSize,
        ushort classId)
    {
        if (classId != 0x083C) return null;
        var parameters = ExtractParams(d, blockStart, dataSize, classId);
        if (parameters == null
            || !parameters.StringFields.TryGetValue("m_text", out string? name)
            || string.IsNullOrWhiteSpace(name))
            return null;

        var surface = ExtractDatumPlaneSurface(d, blockStart, dataSize, classId);
        if (surface == null) return null;
        var (envelope, origin, xVector, yVector) = surface.Value;

        double[] PointAt(double parameter) =>
        [
            origin[0] + parameter * xVector[0],
            origin[1] + parameter * xVector[1],
            origin[2] + parameter * xVector[2],
        ];
        double[] start = PointAt(envelope[0]);
        double[] end = PointAt(envelope[2]);
        if (!start.Concat(end).All(double.IsFinite) || start.SequenceEqual(end))
            return null;

        double[] cut = new double[3];
        for (int coordinate = 0; coordinate < 3; coordinate++)
            parameters.DoubleFields.TryGetValue($"m_cutVec@{coordinate}",
                out cut[coordinate]);
        // The vertical extent of the finite surface: the height of the four corners of the plane envelope.
        double zMin = double.PositiveInfinity, zMax = double.NegativeInfinity;
        foreach (double u in new[] { envelope[0], envelope[2] })
            foreach (double v in new[] { envelope[1], envelope[3] })
            {
                double z = origin[2] + u * xVector[2] + v * yVector[2];
                zMin = Math.Min(zMin, z);
                zMax = Math.Max(zMax, z);
            }
        double[]? levelInterval = double.IsFinite(zMin) && double.IsFinite(zMax) ? [zMin, zMax] : null;
        return new GridDatum(name, start, end, cut, levelInterval, [xVector[0], xVector[1], xVector[2]], envelope.ToArray(),
            origin.ToArray(), yVector.ToArray());
    }

    /// <summary>Decode a Level's authored finite datum plane.</summary>
    public static Model.GridPlaneData? ExtractLevelPlane(byte[] d, int blockStart, uint dataSize,
        ushort classId)
    {
        if (classId != 2299) return null;
        var surface = ExtractDatumPlaneSurface(d, blockStart, dataSize, classId);
        return surface is { } plane ? new(plane.Envelope, plane.Origin, plane.XVector, plane.YVector) : null;
    }

    /// <summary>Decode the datum plane of a Level block (class 2299): the envelope, origin and axes its
    /// level line spans in an elevation. Null when the surface does not decode.</summary>
    internal static LevelDatum? TryExtractLevelDatum(byte[] d, int blockStart, uint dataSize,
        ushort classId)
    {
        if (classId != 2299) return null;
        var surface = ExtractDatumPlaneSurface(d, blockStart, dataSize, classId);
        if (surface == null) return null;
        var (envelope, origin, xVector, yVector) = surface.Value;
        if (envelope.Length != 4 || origin.Length != 3 || xVector.Length != 3 || yVector.Length != 3)
            return null;
        if (!envelope.Concat(origin).Concat(xVector).Concat(yVector).All(double.IsFinite)) return null;
        return new LevelDatum(envelope.ToArray(), origin.ToArray(), xVector.ToArray(), yVector.ToArray());
    }

    /// <summary>Decode the center-segment category of a GridAttributes block (class 2109): the category id
    /// whose projection graphics style inks the grid's center line (its line pattern). Null when it does
    /// not decode; -1 and other nonpositive ids mean no category.</summary>
    internal static int? TryExtractGridCenterCategory(byte[] d, int blockStart, uint dataSize,
        ushort classId)
    {
        if (classId != 2109) return null;
        var fields = SerializationFields(classId);
        if (fields == null) return null;
        int payloadStart = blockStart + NarrowHeader.FieldsOffset;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (blockStart < 0 || dataSize > int.MaxValue || payloadEnd > d.Length || payloadEnd - payloadStart < 6
            || BitConverter.ToUInt32(d, blockStart + NarrowHeader.SizeOffset) != dataSize
            || NarrowHeader.ClassTag(d, blockStart) != classId
            || BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize)
            return null;
        var cur = new Cursor
        {
            D = d,
            Pos = payloadStart,
            End = payloadEnd - 4,
            RootClassId = classId,
            TailWalk = true,
        };
        var queue = new List<(ushort Cls, uint Id)>();
        cur.RootQueue = queue;
        try
        {
            foreach (var field in fields)
            {
                if (field is { Declaring: 2109, Name: "m_categoryForCenterSegment", Type: 14, Mods: 0, Ref: 20 })
                    return ReadElementId(cur);
                ReadField(cur, field, queue, 0, null);
            }
        }
        catch (DecodeFail) { }
        return null;
    }

    public static double? ExtractLevelElevation(byte[] d, int blockStart, uint dataSize, ushort classId) =>
        ExtractLevelPlane(d, blockStart, dataSize, classId) is { } plane && double.IsFinite(plane.Origin[2])
            ? plane.Origin[2] : null;

    private static (double[] Envelope, double[] Origin, double[] XVector, double[] YVector)?
        ExtractDatumPlaneSurface(byte[] d, int blockStart, uint dataSize, ushort classId)
    {
        if (classId is not (0x083C or 2299)) return null;

        var fields = SerializationFields(classId);
        if (fields == null) return null;
        int payloadStart = blockStart + NarrowHeader.FieldsOffset;
        int payloadEnd = blockStart + NarrowHeader.MinimumLength + (int)dataSize;
        if (payloadEnd > d.Length || payloadEnd - payloadStart < 6
            || BitConverter.ToUInt32(d, payloadEnd - 4) != dataSize)
            return null;

        var cur = new Cursor
        {
            D = d,
            Pos = payloadStart,
            End = payloadEnd - 4,
            GridDatumExtraction = true,
        };
        var queue = new List<(ushort Cls, uint Id)>();
        try
        {
            foreach (var field in fields) ReadField(cur, field, queue, 0, null);
            if (cur.GridSurfaceQueueIndex < 0) return null;

            for (int queueIndex = 0; queueIndex < queue.Count; queueIndex++)
            {
                var (queuedClass, _) = queue[queueIndex];
                if (ParamSetTags.TryGetValue(queuedClass, out var tag))
                {
                    uint count = ReadU32(cur);
                    if (count > 100_000) return null;
                    var recordFields = SerializationFields(tag.RecordClass) ?? throw Fail;
                    for (uint item = 0; item < count; item++)
                        foreach (var recordField in recordFields)
                            ReadField(cur, recordField, new List<(ushort, uint)>(), 0, null);
                    continue;
                }

                var queuedFields = SerializationFields(queuedClass) ?? throw Fail;
                bool targetSurface = queueIndex == cur.GridSurfaceQueueIndex
                    && queuedClass == 522;
                cur.CaptureGridPlane = targetSurface;
                if (targetSurface)
                {
                    cur.GridEnvelope = null;
                    cur.GridOrigin = null;
                    cur.GridXVector = null;
                    cur.GridYVector = null;
                }
                foreach (var field in queuedFields)
                    ReadField(cur, field, queue, 1, null);
                cur.CaptureGridPlane = false;

                if (targetSurface && cur.GridEnvelope is { Length: 4 } envelope
                    && cur.GridOrigin is { Length: 3 } origin
                    && cur.GridXVector is { Length: 3 } xVector
                    && cur.GridYVector is { Length: 3 } yVector)
                {
                    return (envelope, origin, xVector, yVector);
                }
            }
        }
        catch (DecodeFail) { } // Expected: an unsupported or truncated field ends the scan; fall through to the no-value result
        return null;
    }

    /// <summary>Read DatumPlane.m_text from a Level block without depending on the
    /// complete schema walk. Some recovered chunks preserve the small Level block but
    /// not every deferred parameter-store object required by ExtractParams.</summary>
    public static string? ExtractLevelName(byte[] d, int blockStart, uint dataSize, ushort classId)
    {
        if (classId != 2299) return null;
        int start = blockStart + 16;
        int end = Math.Min(d.Length, start + (int)dataSize);
        int scanEnd = Math.Min(end, start + 160);
        for (int p = start; p + 6 <= scanEnd; p++)
        {
            uint len = BitConverter.ToUInt32(d, p);
            if (len is 0 or > 200 || p + 4L + len * 2L > end) continue;
            string value = System.Text.Encoding.Unicode.GetString(d, p + 4, (int)len * 2);
            if (!StringScanner.IsValidElementName(value)
                || value.Any(ch => ch == '\0' || char.IsControl(ch))) continue;
            return value;
        }
        return null;
    }

    private static uint ReadU32(Cursor c)
    {
        if (c.Pos + 4 > c.End) throw Fail;
        uint v = LittleEndianBytes.U32(c.D, c.Pos); c.Pos += 4; return v;
    }
    private static int ReadI32(Cursor c)
    {
        if (c.Pos + 4 > c.End) throw Fail;
        int v = LittleEndianBytes.I32(c.D, c.Pos); c.Pos += 4; return v;
    }
    private static double ReadF64(Cursor c)
    {
        if (c.Pos + 8 > c.End) throw Fail;
        double v = LittleEndianBytes.F64(c.D, c.Pos); c.Pos += 8; return v;
    }
    private static string ReadString(Cursor c) => System.Text.Encoding.Unicode.GetString(ReadStringBytes(c));

    private static ReadOnlySpan<byte> ReadStringBytes(Cursor c)
    {
        uint len = ReadU32(c);
        if (len > 10_000 || c.Pos + len * 2 > c.End) throw Fail;
        var bytes = c.D.AsSpan(c.Pos, (int)len * 2);
        c.Pos += (int)len * 2;
        return bytes;
    }

    private static void ReadField(Cursor c, TfField f, List<(ushort, uint)> queue, int depth,
        NativeParams? capture)
    {
        // In a file whose ids are 8 bytes the decoders written for the 2022 bytes of a structure the file stores otherwise
        // do not apply: the field is read by the file's structure directly.
        if (f.FileRef != null && (f.Mods & 0xFF) == 0 && s_view.Value is { IdWidth: 8 }
            && (f.Declaring, f.Name) is (624, "m_lineAndTextAttr") or (140, "m_foreignElemIdRef") or (20, "m_id"))
        {
            if (depth > 40) throw Fail;
            ReadScalar(c, f, queue, depth, capture);
            return;
        }
        // A collection whose item class the 2022 table lacks is read by the class the file declares for it.
        if (f.FileRef is int declared && f.Ref == null && (f.Mods & 15) != 0 && f.Cnt == null && s_view.Value is { IdWidth: 8 })
            f = f with { Ref = declared, FileRef = null };
        // Every Element-derived record starts with these same fields. They use the
        // ordinary field grammar: no release-specific override is declared on Element.
        if (f.Declaring == 37 && depth == 0 && !CaptureAllFields)
        {
            ReadDeclaredField(c, f, queue, depth, capture);
            return;
        }
        if (CaptureAllFields)
        {
            diagCurrentField = FieldKey(f);
            (readTrail ??= new()).Add(FieldKey(f) + "/" + f.Type + "/" + f.Mods + "/" + f.Ref + "/" + f.Cnt + "@" + c.Pos);
            if (readTrail.Count > 14) readTrail.RemoveAt(0);
            lastReadField = FieldKey(f) + "/" + f.Type + "/" + f.Mods + "/" + f.Ref + "@" + c.Pos + " bytes=" + Convert.ToHexString(c.D, Math.Max(0, c.Pos - 8), Math.Min(48, c.D.Length - Math.Max(0, c.Pos - 8)));
        }
        // Every derived step binds the same inline GeomGenerator history entries.
        if (c.ExactFamilyCutInputs && f.Type == 14 && f.Ref == null && f.Cnt == null)
        {
            int historyTarget = (f.Declaring, f.Name, f.Mods) switch
            {
                (97, "m_faceHistTable", 80) => 98,
                (97, "m_curveHistTableSet", 80) => 100,
                (97, "m_edgeHistTable", 80) => 102,
                (98, "m_faceHist", 0) => 99,
                (100, "m_curveHist", 0) => 101,
                (102, "m_edgeHist", 0) => 103,
                _ => 0
            };
            if (historyTarget != 0)
            {
                if (!HasCountedWallHistorySchema()) throw Fail;
                f = f with { Ref = historyTarget };
            }
        }
        // Matrix.m_rows is inline MatrixRow, missing from the recovered schema.
        if (c.ExactFamilyCutInputs
            && f is { Declaring: 1722, Name: "m_rows", Type: 14, Mods: 80, Ref: null, Cnt: null })
        {
            if (!TryGetClass(1722, out var matrix) || matrix.Name != "Matrix"
                || !TryGetClass(1723, out var row) || row.Name != "MatrixRow"
                || row.Fields.Count != 1
                || row.Fields[0] is not { Name: "m_arr", Type: 7, Mods: 80, Ref: 1721, Cnt: null }) throw Fail;
            f = f with { Ref = 1723 };
        }
        // ElectricalFamInstDesignPropertyManager.m_LargestMotorMap is a pair<ElementId, pair<double, double>>
        // that the recovered schema leaves without a layout: 4 + 8 + 8 bytes (family instance roots only).
        if (c.RootClassId == 1794 && f is { Declaring: 1285, Name: "m_LargestMotorMap", Type: 14, Mods: 0, Ref: null, Cnt: null })
        { if (!c.Take(IdBytes + 16)) throw Fail; return; }
        if (f is { Declaring: 1234, Name: "m_entityMap", Type: 14, Mods: 80, Ref: null, Cnt: null }
            && SkipEmptyExtensibleStorageEntities(c.D, c.Pos, c.End) is int afterEntities)
        { c.Pos = afterEntities; return; }
        if (f is { Declaring: 2367, Name: "m_connectorData", Type: 14, Mods: 81 })
            c.Pos = SkipExtraFittingDataString(c.D, c.Pos, c.End);
        // ConnectorManager.m_setDeletedConnectors is serialized only by some versions: a counted int list that must
        // be followed by a valid pointer array (count, then a pointer with a known class tag). Otherwise the
        // connector pointer array starts here.
        if (f is { Declaring: 793, Name: "m_setDeletedConnectors", Type: 4, Mods: 80 })
        {
            int listStart = c.Pos;
            uint deleted = ReadU32(c);
            if (deleted == 0xFFFFFFFF) deleted = 0;
            if (deleted <= 64 && c.Pos + 4L * deleted <= c.End && LooksLikePointerArray(c, c.Pos + 4 * (int)deleted))
            { c.Pos += 4 * (int)deleted; return; }
            c.Pos = listStart;
            if (!LooksLikePointerArray(c, listStart)) throw Fail;
            return;
        }
        if (c.ExactWallCompleteInputs && TryReadExactCompleteWallField(c, f, queue, depth)) return;
        // The R22 table drops the inline targets of the link display maps and several pair values.
        // Restore the targets declared by the file schema before walking their counted entries.
        if (f.Type == 14 && f.Cnt == null && f.Declaring is >= 3493 and <= 3507)
        {
            int target = (f.Declaring, f.Name, f.Mods, f.Ref) switch
            {
                (3506, "m_displaySettingsMap", 80, null) => 3507,
                (3493, "m_graphicSettingsMap", 80, null) => 3494,
                (3493, "m_designOptionsMap", 80, null) => 3496,
                (3493, "m_nestedLinksMap", 80, null) => 3497,
                (3493, "m_worksetsLinksMap", 80, null) => 3498,
                (3494, "second", 0, null) => 3495,
                (3496, "second", 0, 3496) => 141,
                (3497, "second", 0, 3497) or (3507, "second", 0, 3507) => 3493,
                _ => 0,
            };
            if (target != 0) f = f with { Ref = target };
        }
        if (TryReadOriginalWallAuxiliaryField(c, f, queue, depth, capture)) return;
        if (TryReadOriginalWallBackupField(c, f, queue, depth, capture)) return;
        if (TryReadOriginalCurtainAuxiliaryField(c, f, queue, depth, capture)) return;
        if (TryReadOriginalCornerMullionField(c, f, queue, depth, capture)) return;
        // The native declaration names GraveyardRec/ElementHistory/EpisodeId instead of the recovered missing/self refs.
        if (f is { Declaring: 1312, Name: "m_graveyardRecs", Type: 14, Mods: 80, Ref: null, Cnt: null }
            or { Declaring: 1313, Name: "m_history", Type: 14, Mods: 0, Ref: 1313, Cnt: null }
            or { Declaring: 819, Name: "m_lastUserModificationDate", Type: 14, Mods: 0, Ref: 819, Cnt: null })
        {
            if (!TryGetClass(1312, out var table) || table.Name != "ElemTable" || table.Base != null
                || table.Fields.Count != 4
                || table.Fields[0] is not { Name: "m_elemArr", Type: 14, Mods: 80, Ref: 1308, Cnt: null }
                || table.Fields[1] is not { Name: "m_graveyardRecs", Type: 14, Mods: 80, Ref: null, Cnt: null }
                || table.Fields[2] is not { Name: "m_pSource", Type: 14, Mods: 2, Ref: null, Cnt: null }
                || table.Fields[3] is not { Name: "m_bExpandAllOnLoad", Type: 1, Mods: 0, Ref: null, Cnt: null }
                || !TryGetClass(1313, out var graveyard) || graveyard.Name != "GraveyardRec" || graveyard.Base != null
                || graveyard.Fields.Count != 3
                || graveyard.Fields[0] is not { Name: "m_id", Type: 14, Mods: 0, Ref: 20, Cnt: null }
                || graveyard.Fields[1] is not { Name: "m_partitionId", Type: 14, Mods: 0, Ref: 1270, Cnt: null }
                || graveyard.Fields[2] is not { Name: "m_history", Type: 14, Mods: 0, Ref: 1313, Cnt: null }
                || !TryGetClass(819, out var history) || history.Name != "ElementHistory" || history.Base != null
                || history.Fields.Count != 4
                || history.Fields[0] is not { Name: "m_originalElementId", Type: 14, Mods: 0, Ref: 546, Cnt: null }
                || history.Fields[1] is not { Name: "m_creationDate", Type: 14, Mods: 0, Ref: 504, Cnt: null }
                || history.Fields[2] is not { Name: "m_lastModificationDate", Type: 14, Mods: 0, Ref: 504, Cnt: null }
                || history.Fields[3] is not { Name: "m_lastUserModificationDate", Type: 14, Mods: 0, Ref: 819, Cnt: null }
                || !TryGetClass(504, out var date) || date.Name != "EpisodeId" || date.Base != null
                || date.Fields.Count != 1
                || date.Fields[0] is not { Name: "m_id", Type: 4, Mods: 0, Ref: 504, Cnt: null }) throw Fail;
            f = f with { Ref = f.Declaring == 1312 ? 1313 : f.Declaring == 1313 ? 819 : 504 };
        }
        // The native declaration has two inline int32 pieces, not a polymorphic handle.
        if (f.Declaring == 814 && f.Type == 14 && f.Mods == 0 && f.Cnt == null
            && f.Name is "m_compactElement" or "m_compactGRep" or "m_elemId" or "m_epKingId")
        {
            if (depth > 40 || !TryGetClass(814, out var content) || content.Name != "ContentElemRecPointers"
                || content.Base != null || content.Fields.Count != 5
                || content.Fields[0] is not { Name: "m_oElementHeader", Type: 14, Mods: 1, Ref: null, Cnt: null }
                || content.Fields[1] is not { Name: "m_compactElement", Type: 14, Mods: 0, Ref: null, Cnt: null }
                || content.Fields[2] is not { Name: "m_compactGRep", Type: 14, Mods: 0, Ref: 815, Cnt: null }
                || content.Fields[3] is not { Name: "m_elemId", Type: 14, Mods: 0, Ref: 20, Cnt: null }
                || content.Fields[4] is not { Name: "m_epKingId", Type: 14, Mods: 0, Ref: 504, Cnt: null }
                || !TryGetClass(815, out var compact) || compact.Name != "SerializableCompactMemoryPointer"
                || compact.Base != null || compact.Fields.Count != 2
                || compact.Fields[0] is not { Name: "m_pointerPart1", Type: 4, Mods: 0, Ref: null, Cnt: null }
                || compact.Fields[1] is not { Name: "m_pointerPart2", Type: 4, Mods: 0, Ref: 815, Cnt: null }
                || !TryGetClass(504, out var episode) || episode.Name != "EpisodeId"
                || episode.Base != null || episode.Fields.Count != 1
                || episode.Fields[0] is not { Name: "m_id", Type: 4, Mods: 0, Ref: 504, Cnt: null }) throw Fail;
            bool pointer = f.Name is "m_compactElement" or "m_compactGRep";
            // A file whose pointer class is not two 32-bit parts (the newest release stores a byte array) is read by its own fields.
            if (pointer && FileViewActive && SerializationFields(815) is { } pointerFields
                && pointerFields is not [{ Name: "m_pointerPart1", Type: 4, Mods: 0 }, { Name: "m_pointerPart2", Type: 4, Mods: 0 }])
            {
                foreach (var pointerField in CollectionsMarshal.AsSpan(pointerFields)) ReadField(c, pointerField, queue, depth + 1, null);
                return;
            }
            int first = f.Name == "m_elemId" ? ReadElementId(c) : ReadI32(c);
            int second = pointer ? ReadI32(c) : 0;
            if (capture != null && c.RootClassId == 814)
            {
                capture.Fields[pointer ? f.Name + "@0" : f.Name] = first;
                if (pointer) capture.Fields[f.Name + "@1"] = second;
            }
            return;
        }
        // The native declaration has inline ElementAndGRep; the recovered R22 ref is missing.
        if (f is { Declaring: 1309, Name: "m_eag", Type: 14, Mods: 0, Ref: null, Cnt: null })
        {
            if (!TryGetClass(1309, out var pointers) || pointers.Name != "ElemRecPointers"
                || pointers.Base != null || pointers.Fields.Count != 1
                || !TryGetClass(1310, out var value) || value.Name != "ElementAndGRep"
                || value.Base != null || value.Fields.Count != 3
                || value.Fields[0] is not { Name: "m_id", Type: 14, Mods: 0, Ref: 20, Cnt: null }
                || value.Fields[1] is not { Name: "m_pElement", Type: 14, Mods: 1, Ref: null, Cnt: null }
                || value.Fields[2] is not { Name: "m_pGRep", Type: 14, Mods: 1, Ref: 1310, Cnt: null })
                throw Fail;
            f = f with { Ref = 1310 };
        }
        // The AddInId/UpdaterId ADDEntry managers both name GUIDvalue for
        // m_value. R22 metadata instead points back to the wrapper itself.
        // Correct only these exact inline contracts, without mutating the schema
        // or treating arbitrary self-references as GUIDs/polymorphic pointers.
        if (f.Declaring is 34 or 1229 && f.Name == "m_value"
            && f.Type == 14 && f.Mods == 0 && f.Ref == f.Declaring && f.Cnt == null)
        {
            if (!TryGetClass(f.Declaring, out var wrapper)
                || wrapper.Name != (f.Declaring == 34 ? "AddInId" : "UpdaterId")
                || !TryGetClass(30, out var guid) || guid.Name != "GUIDvalue" || guid.Base != null
                || guid.Fields is not { Count: 1 }
                || guid.Fields[0] is not { Name: "m_guid", Type: 9, Mods: 0, Ref: 30, Cnt: null })
                throw Fail;
            f = f with { Ref = 30 };
        }
        // The R22 schema names this pair's second value FamSubInstDescriptor but its
        // reference points back to the pair itself. The correction applies to every walk (the own-name walk
        // confirmed it; the FamilySymbol parameter walk needs it to reach its stores); the shared schema/cache is
        // never mutated.
        if (f is { Declaring: 1763, Name: "second", Type: 14, Mods: 0, Ref: 1763 })
        {
            if (!TryGetClass(1763, out var pair) || pair.Name != "std::pair< int, FamSubInstDescriptor >"
                || !TryGetClass(1724, out var descriptor) || descriptor.Name != "FamSubInstDescriptor")
                throw Fail;
            f = f with { Ref = 1724 };
        }
        // Connector.m_arrRefs holds ConnectorId entries [element id, connector index, connection type] (12 bytes);
        // the recovered metadata leaves its element type out, and the generic reader takes 4-byte handles. The
        // connection type is an int32 although the metadata makes it a self reference (see TryFieldOverride).
        if (f is { Declaring: 771, Name: "m_arrRefs", Type: 14, Mods: 80, Ref: null, Cnt: null })
        {
            if (!TryGetClass(771, out var connector) || connector.Name != "Connector"
                || !TryGetClass(772, out var connectorId) || connectorId.Name != "ConnectorId"
                || connectorId.Fields.Count != 3
                || connectorId.Fields[0] is not { Name: "m_id", Type: 14, Mods: 0, Ref: 20 }
                || connectorId.Fields[1] is not { Name: "m_nIndex", Type: 4, Mods: 0 }
                || connectorId.Fields[2] is not { Name: "m_connType", Type: 4 })
                throw Fail;
            f = f with { Ref = 772 };
        }
        if (c.GridDatumExtraction && f.Declaring == 1052 && f.Name == "m_pSurface"
            && f.Type == 0x0E && (f.Mods & 0x0F) is 1 or 2)
        {
            int queueCount = queue.Count;
            ReadPtr(c, queue);
            if (queue.Count == queueCount + 1 && queue[^1].Item1 == 522)
                c.GridSurfaceQueueIndex = queue.Count - 1;
            return;
        }
        if (f.Declaring == 480 && f.Name == "m_transformedPosition"
            && f.Type == 0x0E && f.Ref == 171)
        {
            c.BasePointShared = [ReadF64(c), ReadF64(c), ReadF64(c)];
            return;
        }
        if (f.Declaring == 0x07F0 && f.Name == "m_coord"
            && f.Type == 0x07 && (f.Cnt ?? 0) == 3)
        {
            c.BasePointInternal = [ReadF64(c), ReadF64(c), ReadF64(c)];
            return;
        }
        if (c.GeoLocationExtraction)
        {
            if (f is { Declaring: 78, Name: "m_3x3", Type: 0x0D, Mods: 0x10, Cnt: 3 })
            {
                var rows = new double[9];
                for (int i = 0; i < rows.Length; i++) rows[i] = ReadF64(c);
                c.GeoRotation = rows;
                return;
            }
            if (f is { Declaring: 78, Name: "m_or", Type: 0x07, Cnt: 3 })
            {
                c.GeoOrigin = [ReadF64(c), ReadF64(c), ReadF64(c)];
                return;
            }
            if (f is { Declaring: 2237, Name: "m_symbolId", Type: 0x0E, Ref: 20 })
            {
                c.GeoSymbolId = ReadElementId(c);
                return;
            }
        }
        if (depth > 40) throw Fail;
        if (!c.ExactWallCompleteInputs && TryFieldOverride(c, f, queue, depth, capture)) return;
        ReadDeclaredField(c, f, queue, depth, capture);
    }

    private static void ReadDeclaredField(Cursor c, TfField f, List<(ushort, uint)> queue, int depth, NativeParams? capture)
    {
        int hi = f.Mods >> 4;
        if (hi == 6)
        {
            var bytes = ReadStringBytes(c);
            if (capture == null) return;
            bool named = f.CaptureStringByName;
            string? key = CaptureFieldKey(f);
            if (!named && key == null) return;
            string value = System.Text.Encoding.Unicode.GetString(bytes);
            if (named) capture.StringFields[f.Name] = value;
            if (key != null) capture.StringFields[key] = value;
            return;
        }
        if (hi == 1)
        {
            if (c.FamilyLineCapture != null && (f.Declaring == 1736 || f.Declaring == 1974)
                && f.Type == 0x07 && (f.Cnt ?? 0) == 3
                && f.Name is "m_origin" or "m_dirVec" or "m_center" or "m_xVec" or "m_yVec")
            {
                c.FamilyLineCapture[f.Name] =
                    [ReadF64(c), ReadF64(c), ReadF64(c)];
                return;
            }
            if (c.CaptureGridPlane && f.Declaring == 522 && f.Type == 0x07
                && (f.Cnt ?? 0) == 3
                && f.Name is "m_origin" or "m_xVec" or "m_yVec")
            {
                double[] vector = [ReadF64(c), ReadF64(c), ReadF64(c)];
                if (f.Name == "m_origin") c.GridOrigin = vector;
                else if (f.Name == "m_xVec") c.GridXVector = vector;
                else c.GridYVector = vector;
                return;
            }
            // DatumPlane owns the exact authored endpoints of Grid elements. Keep all
            // three vectors distinct; the IFC grid curve uses the span from freeEnd to bubbleEnd while
            // cutVec remains available for datum orientation.
            if (capture != null && f.Declaring == 1052 && f.Type == 0x07
                && (f.Cnt ?? 0) == 3
                && f.Name is "m_freeEnd" or "m_bubbleEnd" or "m_cutVec")
            {
                for (int i = 0; i < 3; i++)
                    capture.DoubleFields[$"{f.Name}@{i}"] = ReadF64(c);
                return;
            }
            // VWallDriver.m_noJoinAtEnd: u8[2] per-end allow-join flags.
            if (f.Type == 0x01 && (f.Cnt ?? 0) == 2 && capture != null && f.Name == "m_noJoinAtEnd")
            {
                if (c.Pos + 2 > c.End) throw Fail;
                capture.Fields["noJoinAtEnd@0"] = c.D[c.Pos];
                capture.Fields["noJoinAtEnd@1"] = c.D[c.Pos + 1];
                c.Pos += 2;
                return;
            }
            // Wall location line (the SWall tail's m_pCrv GLine): origin/direction/params.
            if (c.WallLineCapture != null && f.Type == 0x07
                && f.Name is "m_origin" or "m_dirVec" or "m_endParams")
            {
                int nn = f.Cnt ?? 0;
                for (int i = 0; i < nn; i++) c.WallLineCapture[f.Name + i] = ReadF64(c);
                return;
            }
            // DBView plane: the origin and the three axes of the view. A section, an elevation and a plan all carry
            // them, so the printed view can be oriented from the file instead of its name.
            if (capture != null && f.Declaring == 108 && f.Type == 0x07 && (f.Cnt ?? 0) == 3
                && f.Name is "m_origin" or "m_horzDir" or "m_vertDir" or "m_viewDir")
            {
                for (int i = 0; i < 3; i++)
                    capture.DoubleFields["108:" + f.Name + "@" + i] = ReadF64(c);
                return;
            }
            int n = f.Cnt ?? 0;
            if (capture != null && (f.Type is 0x01 or 0x04 or 0x07 || (f.Type == 0x0E && f.Ref == 20)) && f.Mods == 0x10
                && (CaptureAllFields || NativeFieldParameters.DeclaringClasses.Contains(f.Declaring)
                    || DerivedInputDeclaringClasses.Contains(f.Declaring)))
            {
                for (int i = 0; i < n; i++)
                {
                    int before = c.Pos;
                    ReadScalar(c, f, queue, depth, null);
                    string key = FieldKey(f) + "@" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    if (!CaptureAllFields && !NativeFieldParameters.Keys.Contains(key) && !DerivedInputFieldKeys.Contains(key)) continue;
                    if (f.Type == 0x07 && c.Pos - before == 8) capture.DoubleFields[key] = BitConverter.ToDouble(c.D, before);
                    else if (f.Type == 0x0E && f.Ref == 20 && IdBytes == 8 && c.Pos - before == 8) capture.Fields[key] = NarrowId(BitConverter.ToInt64(c.D, before));
                    else if (f.Type is 0x04 or 0x0E && c.Pos - before == 4) capture.Fields[key] = BitConverter.ToInt32(c.D, before);
                    else if (f.Type == 0x01 && c.Pos - before == 1) capture.Fields[key] = c.D[before];
                }
                return;
            }
            for (int i = 0; i < n; i++) ReadScalar(c, f, queue, depth, null);
            return;
        }
        if (hi == 5)
        {
            uint n = ReadU32(c);
            if (capture != null && n == 4
                && f is { Declaring: 2247, Name: "m_arrowIds", Type: 14, Mods: 80, Ref: 20 }
                    or { Declaring: 2251, Name: "m_orderedSubIndices", Type: 4, Mods: 80 })
            {
                for (int i = 0; i < 4; i++) capture.Fields[$"{FieldKey(f)}@{i}"] = f.Type == 14 ? ReadElementId(c) : ReadI32(c);
                return;
            }
            if (capture != null && n == 4 && c.RootClassId == 1829
                && f is { Declaring: 1829, Name: "m_subInstData", Type: 14, Mods: 80, Ref: 1763 })
            {
                for (int i = 0; i < 4; i++)
                {
                    var item = new NativeParams();
                    ReadInlineStruct(c, 1763, queue, depth, item);
                    if (item.Fields.TryGetValue("1763:first", out int index)
                        && item.Fields.TryGetValue("1724:m_masterSymId", out int symbol))
                    {
                        string key = $"1829:m_subInstData@{index}";
                        if (!capture.Fields.ContainsKey(key)) capture.Fields.Add(key, symbol);
                    }
                }
                return;
            }
            if (capture != null && c.RootClassId == 1772
                && f is { Declaring: 1772, Name: "m_refTypeIds", Type: 4, Mods: 80, Ref: null, Cnt: null })
            {
                // The host type of an empty array is zero.
                if (n != uint.MaxValue && n > 1_000_000) throw Fail;
                int first = 0;
                for (uint index = 0; n != uint.MaxValue && index < n; index++)
                {
                    int value = ReadI32(c);
                    if (index == 0) first = value;
                }
                capture.Fields["1772:m_refTypeIds@0"] = first;
                return;
            }
            if (capture != null && f is { Declaring: 1794, Name: "m_refs", Type: 14, Mods: 81 })
            {
                // Parameter-list facts: the number of references of a family instance and the class tag of the first one.
                if (n != uint.MaxValue && n > 1_000_000) throw Fail;
                capture.Fields["1794:m_refs#"] = n == uint.MaxValue ? 0 : (int)n;
                for (uint i = 0; n != uint.MaxValue && i < n; i++)
                {
                    ReadScalar(c, f, queue, depth, null);
                    if (i == 0) capture.Fields["1794:m_refs@0"] = lastPolyClass;
                }
                return;
            }
            bool connectorRefs = capture != null && f is { Declaring: 771, Name: "m_arrRefs", Ref: 772 };
            if (connectorRefs) capture!.Fields["771:m_arrRefs#"] = 0;
            if (n == 0xFFFFFFFF) return;
            if (n > 1_000_000) throw Fail;
            if (connectorRefs)
            {
                // ConnectorId entries: element id, connector index, connection type (12 bytes each).
                capture!.Fields["771:m_arrRefs#"] = (int)n;
                for (uint i = 0; i < n; i++)
                {
                    capture.Fields[$"771:m_arrRefs@{i}:id"] = ReadElementId(c);
                    capture.Fields[$"771:m_arrRefs@{i}:index"] = ReadI32(c);
                    capture.Fields[$"771:m_arrRefs@{i}:type"] = ReadI32(c);
                }
                return;
            }
            if (capture != null && f.CountKey is { } countKey) capture.Fields[countKey] = (int)n;
            if (capture != null && CapturedElementIdContainers.Contains(f.Name)
                && f.Type == 0x0E && f.Ref == 20 && (f.Mods & 0x0F) == 0)
            {
                for (uint index = 0; index < n; index++)
                    capture.Fields[$"{f.Name}@{index}"] = ReadElementId(c);
                return;
            }
            if (capture != null && f is { Declaring: 877, Name: "m_stableFaceRefsMap", Ref: 878 })
            {
                for (uint i = 0; i < n; i++)
                {
                    var face = new NativeParams();
                    ReadInlineStruct(c, 878, queue, depth, face);
                    if (face.Fields.TryGetValue("879:m_paramId", out int cover) && face.Fields.TryGetValue("879:m_setting", out int type))
                        KeepRebarCover(capture, cover, type);
                }
                return;
            }
            for (uint i = 0; i < n; i++) ReadScalar(c, f, queue, depth, null);
            return;
        }
        ReadScalar(c, f, queue, depth, capture);
    }

    private static void ReadScalar(Cursor c, TfField f, List<(ushort, uint)> queue, int depth,
        NativeParams? capture)
    {
        switch (f.Type)
        {
            case 0x01:
            {
                if (c.Pos + 1 > c.End) throw Fail;
                byte bv = c.D[c.Pos]; c.Pos += 1;
                if (c.CurrentGeomStepQueueIndex >= 0 && f.Declaring == 1793)
                    c.CutTopologyTrace?.Add($"q{c.CurrentDeferredQueueIndex}:"
                        + $"{c.CurrentDeferredClassId}:{f.Name}={bv}");
                if (capture != null && f.CaptureIntegerByName) capture.Fields[f.Name] = bv;
                if (capture != null && CaptureFieldKey(f) is { } flagKey) capture.Fields[flagKey] = bv;
                if (capture != null && f.Declaring == 699 && f.Name == "m_dormant" && c.AttachBaseOrTop is 0 or 1)
                    capture.Fields[$"699:dormant@{c.AttachBaseOrTop}"] = bv;
                return;
            }
            case 0x02: case 0x03:
                if (capture != null && c.Pos < c.End && CaptureFieldKey(f) is { } byteKey) capture.Fields[byteKey] = c.D[c.Pos];
                if (!c.Take(1)) throw Fail;
                return;
            case 0x04:
            {
                int? value = !f.Wide ? ReadI32(c) : f.WideIdentifier ? NarrowId(ReadWideInteger(c)) : NarrowFieldScalar(f, ReadWideInteger(c));
                if (value is not int v) return;
                if (f.Declaring == 699 && f.Name == "m_baseOrTop")
                {
                    // ColumnAttachment cell (one per column end): which end it belongs to, for the parameter-list facts.
                    c.AttachBaseOrTop = v;
                    if (capture != null && v is 0 or 1) capture.Fields[$"699:present@{v}"] = 1;
                }
                if (c.CutOutGeomStepQueueIndices != null
                    && f.Declaring == 96 && f.Name == "m_version")
                {
                    c.CutTopologyTrace?.Add($"q{c.CurrentDeferredQueueIndex}:"
                        + $"{c.CurrentDeferredClassId}:GeomStepVersion={v}");
                }
                if (c.CurrentGeomStepQueueIndex >= 0 && f.Declaring == 1793)
                    c.CutTopologyTrace?.Add($"q{c.CurrentDeferredQueueIndex}:"
                        + $"{c.CurrentDeferredClassId}:{f.Name}={v}");
                bool captureNewCurtainWallFunction = c.RootClassId is 512 or 2559
                    && f.Declaring == 513
                    && f.Name == "m_function"
                    && f.Mods == 0;
                bool captureStairNumberOfRisers = c.RootClassId == 3681
                    && f.Declaring == 3681
                    && f.Name == "m_actualNumberOfRisers"
                    && f.Mods == 0;
                if (capture != null
                    && (f.CaptureIntegerByName
                        || captureNewCurtainWallFunction
                        || captureStairNumberOfRisers))
                {
                    // m_paramId (dim label) repeats per segment: first real value wins.
                    if (f.Name != "m_paramId" || (v != -1 && !capture.Fields.ContainsKey("m_paramId")))
                        capture.Fields[f.Name] = v;
                }
                // Wall-join type: one per joined end, keyed by the pair's end index.
                if (capture != null && c.JoinEnd >= 0 && c.JoinEnd < 64 && f.Name == "m_wallJoinType")
                    capture.Fields[$"wallJoinType@{c.JoinEnd}"] = v;
                if (capture != null && CaptureFieldKey(f) is { } intKey) capture.Fields[intKey] = v;
                return;
            }
            case 0x05 when f.Wide:
                if (NarrowFieldScalar(f, ReadWideInteger(c)) is int wide && capture != null && CaptureFieldKey(f) is { } wideKey)
                    capture.Fields[wideKey] = wide;
                return;
            case 0x05: case 0x06:
                if (capture != null && c.Pos + 4 <= c.End && CaptureFieldKey(f) is { } scalarKey)
                {
                    if (f.Type == 0x05) capture.Fields[scalarKey] = BitConverter.ToInt32(c.D, c.Pos);
                    else capture.DoubleFields[scalarKey] = BitConverter.ToSingle(c.D, c.Pos);
                }
                if (!c.Take(4)) throw Fail;
                return;
            case 0x07:
            {
                double dv = ReadF64(c);
                bool captureStairLength = c.RootClassId == 3681
                    && f.Declaring == 3681
                    && f.Name is "m_actualRiserHeight" or "m_actualTreadDepth"
                    && f.Mods == 0;
                if (capture != null
                    && (f.CaptureDoubleByName
                        || captureStairLength))
                    capture.DoubleFields[f.Name] = dv;
                if (capture != null && CaptureFieldKey(f) is { } doubleKey) capture.DoubleFields[doubleKey] = dv;
                return;
            }
            case 0x0A:
                if (!c.Take(8)) throw Fail;
                return;
            case 0x0B:
                // a 64-bit field the 2022 class does not have (a field of the file that is read and dropped)
                if (!c.Take(8)) throw Fail;
                return;
            case 0x08: ReadStringBytes(c); return;
            case 0x09:
                if (!c.Take(16)) throw Fail;
                return;
            case 0x0D:
            {
                int n = f.Cnt ?? 3;
                if (!c.Take(8 * n)) throw Fail;
                return;
            }
            case 0x0E:
            {
                // Element form by low nibble (orthogonal to the container high nibble):
                //   lo 3 = non-owning back-reference: bare u32, never a tag
                //   lo 1/2 = owned pointer: u32 v; v!=0 -> u16 class tag (deferred payload)
                //   lo 4 = the shared expression pointers of the variational sketch classes (VarFunction.m_args,
                //          VarSketchDimObj.m_dimValue/m_refPts, VarSketchObj.m_params): the same [handle][class tag] form
                //   lo 0: ref==20 -> bare i32 ElementId; concrete ref -> inline struct;
                //         no ref -> polymorphic handle
                int lo = f.Mods & 0x0F;
                if (lo == 3)
                {
                    uint backReference = ReadU32(c);
                    if (CaptureAllFields && f.Declaring == 96 && f.Name == "m_pElem") diagLastOwnerReference = backReference;
                    if (c.CurrentGeomStepQueueIndex >= 0
                        && f.Declaring == 96 && f.Name == "m_pElem"
                        && c.GeomStepOwnerElementIds != null)
                    {
                        c.GeomStepOwnerElementIds[c.CurrentGeomStepQueueIndex]
                            = backReference;
                        c.CutTopologyTrace?.Add($"q{c.CurrentDeferredQueueIndex}:"
                            + $"{c.CurrentDeferredClassId}:owner={backReference}");
                    }
                    return;
                }
                if (lo is 1 or 2 || (lo == 4 && c.TailWalk))
                {
                    ReadPtr(c, queue);
                    // Keyed capture of an owned pointer: 0 null, -1 external/untagged, otherwise the class tag.
                    if (capture != null && CaptureFieldKey(f) is { } ownedKey) capture.Fields[ownedKey] = lastPolyClass;
                    return;
                }
                if (f.FileRef is int fileRef)
                {
                    // The file stores this field with another type reference than the 2022 table gives it: the bytes are those of
                    // the file's, the capture is what the 2022 decoders take of the field (its handle).
                    int start = c.Pos;
                    if (fileRef < 0) ReadPoly(c, queue);
                    else
                    {
                        var sub = SerializationFields(fileRef) ?? throw Fail;
                        foreach (var sf in CollectionsMarshal.AsSpan(sub)) ReadField(c, sf, queue, depth + 1, null);
                        CountEmptyItem(c, start);
                    }
                    if (c.Pos - start >= sizeof(uint))
                    {
                        uint first = BitConverter.ToUInt32(c.D, start);
                        lastPolyClass = first == 0 ? 0 : -1;
                        if (first == 0xFFFFFFFF && c.Pos - start >= 6) lastPolyClass = CanonicalTag(BitConverter.ToUInt16(c.D, start + 4));
                        if (capture != null && f.CaptureIntegerByName) capture.Fields[f.Name] = unchecked((int)first);
                        if (capture != null && CaptureFieldKey(f) is { } fileKey) capture.Fields[fileKey] = lastPolyClass;
                    }
                    return;
                }
                if (f.Ref == 20) // bare ElementId
                {
                    int v = ReadElementId(c);
                    if (c.CurrentGeomStepQueueIndex >= 0
                        && (f.Declaring, f.Name) is (1793, "m_instId")
                        && c.GeomStepCuttingElementIds != null)
                    {
                        c.GeomStepCuttingElementIds[c.CurrentGeomStepQueueIndex] = v;
                        c.CutTopologyTrace?.Add($"q{c.CurrentDeferredQueueIndex}:"
                            + $"{c.CurrentDeferredClassId}:cutter={v}");
                    }
                    if (c.CurrentGeomStepQueueIndex >= 0
                        && (f.Declaring, f.Name) is (678, "m_otherId")
                        && c.GeomStepPairOtherIds != null)
                        c.GeomStepPairOtherIds[c.CurrentGeomStepQueueIndex] = v;
                    bool captureStairTypeId = c.RootClassId == 3681
                        && f.Declaring == 3681
                        && f.Name is "m_typeId" or "m_baseLevelId"
                        && f.Mods == 0;
                    if (capture != null
                        && (f.CaptureIntegerByName
                            || captureStairTypeId))
                        capture.Fields[f.Name] = v;
                    if (capture != null && CaptureFieldKey(f) is { } idKey) capture.Fields[idKey] = v;
                    return;
                }
                if (f.Ref.HasValue) // inline struct
                {
                    var sub = SerializationFields(f.Ref.Value) ?? throw Fail;
                    // FaceRoof and FaceWall keep their mass faces inline: the count of them is the value of the field that holds them.
                    int massFacesAt = f is { Name: "m_definingFaceRefs" } && sub is [{ Name: "m_aFaces", Mods: 80 }] ? c.Pos : -1;
                    // Name-based captures stay off inside inline structs; only keyed fields are merged.
                    var sink = capture != null && (CaptureAllFields || NativeFieldParameters.DeclaringClasses.Contains(f.Ref.Value)
                            || DerivedInputDeclaringClasses.Contains(f.Ref.Value))
                        ? new NativeParams() : null;
                    int itemStart = c.Pos;
                    foreach (var sf in CollectionsMarshal.AsSpan(sub)) ReadField(c, sf, queue, depth + 1, sink);
                    CountEmptyItem(c, itemStart);
                    if (sink != null) MergeKeyed(sink, capture!);
                    if (massFacesAt >= 0 && capture != null && CaptureFieldKey(f) is { } facesKey)
                    {
                        uint faces = BitConverter.ToUInt32(c.D, massFacesAt);
                        capture.Fields[facesKey] = faces == uint.MaxValue ? 0 : (int)faces;
                    }
                    return;
                }
                uint handle = ReadPoly(c, queue);
                if (capture != null && f.CaptureIntegerByName)
                    capture.Fields[f.Name] = unchecked((int)handle);
                // Keyed capture of a pointer field: 0 null, -1 plain handle, otherwise the class tag of the owned object.
                if (capture != null && CaptureFieldKey(f) is { } pointerKey) capture.Fields[pointerKey] = lastPolyClass;
                return;
            }
            default: throw Fail;
        }
    }

    /// <summary>Diagnostic count of BoundedSpace override hits (temporary).</summary>
    internal static int DiagBoundedSpaceHits;

    /// <summary>Dimension-chain field overrides (rules D1-D6):
    /// several Dimension/DimSegInfo fields deviate from the schema-generic encoding.</summary>
    private static bool TryFieldOverride(Cursor c, TfField f, List<(ushort, uint)> queue, int depth,
        NativeParams? capture)
    {
        switch (f.Declaring, f.Name)
        {
            case (690, "m_colorFillArr") when f is { Type: 14, Mods: 80, Ref: 687 } && capture != null:
                capture.RoomColors = ReadRoomColorEntries(c);
                return true;
            // PhaseFilterElem: how the filter presents each element status, in ElementOnPhaseStatus order.
            case (2955, "m_phaseStatusPresentation") when f is { Type: 4, Mods: 80 } && capture != null:
            {
                uint count = ReadU32(c);
                if (count == uint.MaxValue) return true;
                if (count > 16) throw Fail;
                var presentation = new int[count];
                for (int i = 0; i < presentation.Length; i++) presentation[i] = ReadI32(c);
                capture.PhaseStatusPresentation = presentation;
                return true;
            }
            case (693, "m_categoryToSchema") when f is { Type: 14, Mods: 80, Ref: 24 } && capture != null:
            {
                uint count = ReadU32(c);
                if (count == uint.MaxValue) return true;
                if (count > 10_000) throw Fail;
                int roomScheme = -1;
                for (uint i = 0; i < count; i++)
                {
                    int category = ReadElementId(c), scheme = ReadElementId(c);
                    if (category == -2000160)
                        roomScheme = scheme;
                }
                capture.Fields["693:m_roomColorScheme"] = roomScheme;
                return true;
            }
            // An attribute symbol's line-and-text attributes are an inline LineAndTextAttr struct (font id,
            // category id, background, bold/italic/underline flags: 15 bytes), not the polymorphic pointer
            // the typeless field would read (which drifts every later field of a GridAttributes root).
            case (624, "m_lineAndTextAttr") when f.Type == 14 && f.Mods == 0 && f.Ref == null:
                if (c.RootClassId is 3972 or 1862 or 836 or 3930) ReadInlineStruct(c, 625, queue, depth, capture);
                else if (!c.Take(7 + 2 * IdBytes)) throw Fail;
                return true;
            case (838, "m_data") when c.RootClassId == 837 && f is { Type: 14, Mods: 0, Ref: null }:
                ReadInlineStruct(c, 839, queue, depth, capture);
                return true;
            // The R22 table omits the item type: a color and an ElementId, both four bytes.
            case (1013, "m_colorToCategoryIdMap") when c.RootClassId == 1012
                && f is { Type: 14, Mods: 80, Ref: null, Cnt: null }:
            {
                uint count = ReadU32(c);
                if (count == uint.MaxValue) return true;
                // the ElementId of an entry is as wide as the file stores ids
                long bytes = count * (4L + IdBytes);
                if (bytes > c.End - c.Pos) throw Fail;
                c.Pos += (int)bytes;
                return true;
            }
            // A mullion's nominal axis belongs to the first reference of its own symbol, not its trimmed solid.
            case (1829, "m_refs") when IsSubclassOf(c.RootClassId, 1829) && f.Type == 14 && f.Mods == 81
                && ReferenceEquals(queue, c.RootQueue):
            {
                uint count = ReadU32(c);
                if (count > 100_000) throw Fail;
                for (uint i = 0; i < count; i++)
                {
                    int before = queue.Count;
                    ReadPtr(c, queue);
                    if (i == 0 && queue.Count == before + 1 && queue[before].Item1 == 2520)
                        c.MullionReferenceQueueIndex = before;
                }
                return true;
            }
            case (2520, "m_pCurve") when f.Type == 14 && f.Mods == 1
                && c.CurrentDeferredQueueIndex == c.MullionReferenceQueueIndex
                && ReferenceEquals(queue, c.RootQueue):
            {
                int before = queue.Count;
                ReadPtr(c, queue);
                if (queue.Count == before + 1) c.MullionCurveQueueIndex = before;
                return true;
            }
            // FamInstCurveDriver (1708) and RbsCurveDriver (3139, duct/pipe/conduit/cable tray; both base CurveDriver
            // 87): remember which queued object is the drive curve m_pCrv. Consumption is the generic owned-pointer
            // grammar.
            case (87, "m_pCrv") when f.Type == 14 && f.Mods == 1 && c.TailClassId is 1708 or 3139
                && ReferenceEquals(queue, c.RootQueue):
            {
                int before = queue.Count;
                ReadPtr(c, queue);
                if (queue.Count == before + 1) c.CurveDriverCurveQueueIndex = before;
                return true;
            }
            // GRep bounding boxes are two XYZ points (48 bytes), as the GElement graph decoder reads them;
            // the generic type-13 element size (Cnt x 8 per element) under-reads them.
            case (2008, "m_bBox" or "m_tightbBox") when f.Type == 13 && f.Mods == 16 && f.Cnt == 2:
                if (!c.Take(48)) throw Fail;
                return true;
            // The viewer flags occupy two bytes before the annotation crop switch.
            case (621, "m_viewerFlags") when f is { Type: 3, Mods: 0 }:
                if (!c.Take(2)) throw Fail;
                return true;
            case (554, "m_boundedSpace") when c.RootClassId == 2505
                && f is { Type: 14, Mods: 0, Ref: 553 } && capture != null:
            {
                double[] Point() => [ReadF64(c), ReadF64(c), ReadF64(c)];
                double[] origin = Point();
                double[][] axes = [Point(), Point(), Point()];
                var offsets = new double[6];
                for (int i = 0; i < offsets.Length; i++) offsets[i] = ReadF64(c);
                if (!c.Take(7)) throw Fail;
                var flags = c.D.AsSpan(c.Pos - 7, 7);
                if (flags[6] <= 1 && flags[..6].IndexOfAnyExcept((byte)0, (byte)1) < 0
                    && origin.All(double.IsFinite) && axes.All(axis => axis.All(double.IsFinite))
                    && offsets.All(double.IsFinite)
                    && offsets[0] >= offsets[1] && offsets[2] >= offsets[3] && offsets[4] >= offsets[5])
                {
                    capture.ModelClipBoxEnabled = flags[6] == 1;
                    if (flags[6] == 1)
                        capture.ModelClipBox = new(origin, axes, offsets, flags[..6].ToArray().Select(flag => flag == 1).ToArray());
                }
                return true;
            }
            // BoundedSpace (553) composites are wider than Cnt x 8 per element: the basis is 3 x XYZ (72 bytes),
            // the bound offsets 3 pairs of doubles (48 bytes) and the active flags 3 pairs of booleans (6 bytes).
            // The generic stride under-reads them and misaligns every following field of a viewer root.
            case (553, "m_basis") when f.Type == 13 && f.Mods == 16 && f.Cnt == 3:
                if (!c.Take(72)) throw Fail;
                return true;
            case (553, "m_boundOffset") when f.Type == 13 && f.Mods == 16 && f.Cnt == 3:
                if (!c.Take(48)) throw Fail;
                return true;
            case (553, "m_boundActive") when f.Type == 13 && f.Mods == 16 && f.Cnt == 3:
                if (!c.Take(6)) throw Fail;
                return true;
            // BeamMiterGStep.m_miterPlane names no type; the payload is an inline Plane (Surface envelope,
            // orientation flag, origin, x and y vectors). Read as polymorphic handle it misaligned every
            // following cell of mitred beams.
            case (521, "m_miterPlane") when f.Type == 14 && f.Mods == 0 && f.Ref == null && f.Cnt == null:
            {
                if (!TryGetClass(522, out var plane) || plane.Name != "Plane") throw Fail;
                ReadInlineStruct(c, 522, queue, depth, null);
                return true;
            }
            // BeamSystem HeldBeam: the two end points and the two end offsets are XYZ pairs as well.
            case (2147, "m_ends" or "m_offsets") when f.Type == 13 && f.Mods == 16 && f.Cnt == 2:
                if (!c.Take(48)) throw Fail;
                return true;
            // JoinGStep (677).m_affectedEdgesTags: the schema names no item type; the payload is a map of
            // [ElementId key][count][count x int edge tag] entries (the following m_healingParents/bools
            // and the next step then align exactly).
            case (677, "m_affectedEdgesTags") when f.Type == 14 && f.Mods == 80 && f.Ref == null && f.Cnt == null:
            {
                uint entries = ReadU32(c);
                if (entries == 0xFFFFFFFF) return true;
                if (entries > 100_000) throw Fail;
                for (uint entry = 0; entry < entries; entry++)
                {
                    ReadElementId(c);
                    uint tags = ReadU32(c);
                    if (tags > 100_000 || !c.Take(checked((int)tags * 4))) throw Fail;
                }
                return true;
            }
            // TableView (1013).m_colorToCategoryIdMap: the schema names no item type; the payload is a map of
            // [int key][ElementId value] entries (rvt-prt decodes [{first, second.m_id}]). The following m_fontIds
            // and the DBViewSchedule tail then align exactly.
            case (1013, "m_colorToCategoryIdMap") when f.Type == 14 && f.Mods == 80 && f.Ref == null && f.Cnt == null:
            {
                uint entries = ReadU32(c);
                if (entries == 0xFFFFFFFF) return true;
                if (entries > 100_000 || !c.Take(checked((int)entries * (4 + IdBytes)))) throw Fail;
                return true;
            }
            // ParamDef.m_typeId and ParamDefValue.m_specTypeId are ForgeTypeId structs (one string each); kept under
            // their own key so that the generic "45:m_typeId" stays uncaptured and the two cannot overwrite each other.
            case (301, "m_typeId") or (612, "m_specTypeId") when f.Type == 14 && f.Mods == 0 && f.Ref == 45 && capture != null:
            {
                if (SerializationFields(45) is not [{ Name: "m_typeId", Type: 8, Mods: 96 }]) throw Fail;
                string forgeId = ReadString(c);
                if (CaptureFieldKey(f) is { } forgeKey) capture.StringFields[forgeKey] = forgeId;
                return true;
            }
            // SpatialElementCalculationPointRegenData.m_position is an XYZ struct (three doubles); read here so that they are
            // kept under the key of the field (the key of the struct's own field, "171:m_xyz", is not a captured one).
            case (3639, "m_position") or (3702, "m_downTextOffset")
                when f.Type == 14 && f.Mods == 0 && f.Ref == 171 && capture != null:
            {
                if (SerializationFields(171) is not [{ Name: "m_xyz", Type: 7, Mods: 16, Cnt: 3 }]) throw Fail;
                for (int i = 0; i < 3; i++) capture.DoubleFields[FieldKey(f) + "@" + i] = ReadF64(c);
                return true;
            }
            // ParamElem.m_pParamDef: the class of the owned ParamDef object is the parameter's kind
            // (ParamDefYesNo, ParamDefMaterialBrowse, ...). Consumption is the generic owned-pointer grammar.
            case (2870, "m_pParamDef") when f.Type == 14 && (f.Mods & 0x0F) is 1 or 2 && capture != null
                && ReferenceEquals(queue, c.RootQueue):
            {
                int before = queue.Count;
                ReadPtr(c, queue);
                if (queue.Count == before + 1) capture.Fields["2870:m_pParamDef.class"] = queue[before].Item1;
                return true;
            }
            // FamilyDB: Arr<int[2]> outer manager (stride 8), nested
            // fixed-size manager (two 4-byte items), SerialSimple<int>.
            // Type13 here is an opaque POD, not XYZ. The 24-byte generic reading of a non-empty list shifted every
            // later field of the symbol by 16 bytes per entry and failed its whole parameter walk,
            // so it applies to every walk.
            case (1829, "m_dummyHostInsertionFaceTags") when c.RootClassId == 1829 && f.Type == 13 && f.Mods == 80 && f.Ref == null && f.Cnt == null:
            {
                uint count = ReadU32(c);
                if (count == uint.MaxValue) return true;
                if (count > 1_000_000 || count > (c.End - c.Pos) / 8) throw Fail;
                if (!c.Take((int)count * 8)) throw Fail;
                return true;
            }
            case (527, "m_taggedEntitiesCell") when f is { Type: 14, Mods: 0, Ref: null }:
            {
                // A later release stores more fields behind m_taggedEntities in the cell: they follow in the file's order.
                if (SerializationFields(528) is not { Count: > 0 } entries
                    || entries[0] is not { Declaring: 528, Name: "m_taggedEntities", Type: 14, Mods: 81, Ref: 528 }
                    || c.End - c.Pos < 4) throw Fail;
                bool single = BitConverter.ToUInt32(c.D, c.Pos) == 1;
                int first = queue.Count;
                ReadField(c, entries[0], queue, depth + 1, null);
                bool singleTag = single && queue.Count == first + 1 && queue[first].Item1 == 3935;
                for (int next = 1; next < entries.Count; next++) ReadField(c, entries[next], queue, depth + 1, null);
                if (capture != null && singleTag)
                    capture.Fields["527:singleTaggedElement"] = 1;
                return true;
            }
            case (844, "m_contourCache") when c.RootClassId == 3595
                && f is { Type: 14, Mods: 80, Ref: null }:
            {
                var contours = ReadSiteContours(c);
                if (capture != null) capture.SiteContours = contours;
                return true;
            }
            case (3936, "m_elbowOffset" or "m_endOffset") or (3934, "m_relHeadLocation") when c.RootClassId is 527 or 2277
                && f is { Type: 14, Mods: 0, Ref: 171 } && capture != null:
                for (int axis = 0; axis < 3; axis++)
                    capture.DoubleFields[$"{f.Declaring}:{f.Name}@{axis}"] = ReadF64(c);
                return true;
            case (3935, "m_taggedId") when c.RootClassId == 527 && f is { Type: 14, Mods: 0, Ref: 180 }
                && capture != null:
                capture.Fields["3935:elementOrLinkId"] = ReadElementId(c);
                capture.Fields["3935:linkedElementId"] = ReadElementId(c);
                return true;
            case (3475, "m_taggedRoomElemId") when f is { Type: 14, Mods: 0, Ref: 180 } && capture != null:
                capture.Fields["3475:roomOrLinkId"] = ReadElementId(c);
                capture.Fields["3475:linkedRoomId"] = ReadElementId(c);
                return true;
            case (1740, "m_contentDocGUID") when f is { Type: 14, Mods: 0, Ref: 30 }
                && c.RootClassId == 1772 && capture != null:
                if (!c.Take(16)) throw Fail;
                capture.StringFields["1740:contentDoc"] = Convert.ToHexString(c.D.AsSpan(c.Pos - 16, 16));
                return true;
            case (1807, "m_paramDrivenData") when f is { Type: 14, Mods: 80, Ref: null, Cnt: null }:
                ReadInlineContainer(c, 1808, queue, depth);
                return true;
            case (3927, "m_paramDataFormattingArr") when f is { Type: 14, Mods: 80, Ref: null }:
                ReadInlineContainer(c, 3929, queue, depth);
                return true;
            case (3702, "m_stairsLinkElementId") when f is { Type: 14, Mods: 0, Ref: 180 } && c.TailWalk:
            {
                int host = ReadElementId(c), link = ReadElementId(c);
                if (capture != null && host > 0 && link == -1) capture.Fields[FieldKey(f)] = host;
                return true;
            }
            // PartMaker.m_dividedElementIds is a counted array of RoomBoundingItem, each (element or link instance id,
            // linked element id): an item with a linked element divides an element of a linked model, not one of this document.
            case (2899, "m_dividedElementIds") when f is { Type: 14, Mods: 80, Ref: 180 } && capture != null:
            {
                uint count = ReadU32(c);
                if (count == 0xFFFFFFFF) return true;
                if (count > 100_000) throw Fail;
                for (uint i = 0; i < count; i++)
                {
                    int host = ReadElementId(c), link = ReadElementId(c);
                    if (host > 0 && link == -1) (capture.PartDividedElementIds ??= []).Add(host);
                }
                return true;
            }
            // The r22 schema's self-reference is not a recursive inline object:
            // RoomBoundingItem stores (host/link instance ElementId, linked ElementId).
            // Keep this 4-byte leaf local to exact RoomElem name extraction and the ExtractParams walk
            // (spaces, room tags and stair paths stopped on it in their root fields).
            case (180, "m_linkRef") when (c.ExactRoomNameExtraction || c.TailWalk)
                && f.Type == 14 && f.Mods == 0 && f.Ref == 180:
                ReadElementId(c);
                return true;
            // BaseRailing persists an empty override slot as a tagged null
            // [handle:u32=0][classTag:u16=0]. The generic polymorphic-container grammar
            // consumes only the handle for null values, shifting every following field by
            // two bytes. Non-null entries retain the existing ReadPoly grammar exactly.
            case (485, "m_continuousRailOverrides"):
            {
                uint count = ReadU32(c);
                if (count == 0xFFFFFFFF) return true;
                if (count > 100_000) throw Fail;
                for (uint index = 0; index < count; index++)
                {
                    int itemStart = c.Pos;
                    uint handle = ReadU32(c);
                    if (handle == 0)
                    {
                        if (c.Pos + 2 > c.End) throw Fail;
                        ushort classTag = BitConverter.ToUInt16(c.D, c.Pos);
                        c.Pos += 2;
                        if (classTag != 0) throw Fail;
                        continue;
                    }

                    c.Pos = itemStart;
                    ReadPoly(c, queue);
                }
                return true;
            }
            // VerticalExtensionOfLayersGStep persists exactly one (int, ElementId)
            // pair for each side. The R22 Formats metadata marks both members as
            // dynamic containers, but the payload contains the two class-322 records
            // inline and has no count prefix.
            case (4098, "m_otherId0" or "m_otherId1")
                when c.CutOutGeomStepQueueIndices != null:
            {
                // A file read by its own layout stores each side as the schema says: a count and that many (int, ElementId)
                // pairs. The inline reading below only matches the Revit 2022 bytes of an empty side by chance.
                bool counted = c.CountedOtherIds || FileViewActive;
                if (!counted)
                {
                    ReadInlineStruct(c, 322, queue, depth, capture);
                    return true;
                }
                uint pairs = ReadU32(c);
                int pairSize = FileViewActive ? 4 + IdBytes : 8;
                if (pairs != 0xFFFFFFFF && (pairs > 100_000 || !c.Take(checked((int)pairs * pairSize)))) throw Fail;
                return true;
            }
            // JoinEndGStep payloads with an empty reverse history end after
            // m_geomJoined. The current Formats schema also describes m_realJoined and
            // m_exposedFaceMap, but those members are absent from that persisted variant.
            // A non-empty reverse history selects the later payload that includes them.
            case (2256, "m_realJoined" or "m_exposedFaceMap")
                when c.CutOutGeomStepQueueIndices != null
                    && c.CurrentDeferredClassId == 2256
                    && !c.CurrentJoinEndHasReverseHistory
                    && !c.JoinEndFullTail:
                return true;
            // When the exposed face map is persisted it is [count][count x (face key, ElementId, int)]: 12-byte entries
            // that the Formats metadata leaves out (read as 4-byte ones the cursor lands inside the next table).
            case (2256, "m_exposedFaceMap") or (977, "m_mergedFaceInfo")
                when c.LayoutSearch && c.CutOutGeomStepQueueIndices != null && c.CurrentDeferredClassId == f.Declaring:
            {
                uint count = ReadU32(c);
                // the element id of an entry is as wide as the file stores ids
                if (count != 0xFFFFFFFF && (count > 100_000 || !c.Take(checked((int)count * (FileViewActive ? 8 + IdBytes : 12))))) throw Fail;
                return true;
            }
            // RbsCurveGStep (the single non-BRep step of duct/pipe/conduit/cable tray curves) persists the four
            // history tables counted, with the inline entry types the Formats metadata leaves out: face 16 bytes,
            // curve 24, edge 20 and reverse edge 20 (m_id plus the 3/5/4 history ints). The generic reader takes
            // the entries for polymorphic handles and fails on the first FFFFFFFF. RbsFlexCurveGStep (3176), the
            // second non-BRep step of a flexible pipe curve, has the same prefix and no fields of its own.
            case (97, "m_faceHistTable" or "m_curveHistTableSet" or "m_edgeHistTable" or "m_edgeHistTableReverse")
                when c.CurrentDeferredClassId is 3140 or 3176:
            {
                uint count = ReadU32(c);
                if (count == 0xFFFFFFFF) return true;
                int recordSize = f.Name switch
                {
                    "m_faceHistTable" => 16,
                    "m_curveHistTableSet" => 24,
                    _ => 20,
                };
                if (count > 100_000 || !c.Take(checked((int)count * recordSize))) throw Fail;
                return true;
            }
            // GHermiteSpline.m_NodeArray (the drive curve of a flexible pipe): the Formats metadata names no element type;
            // each node is seven doubles - the parameter (the chord length from the first node), the point and the
            // tangent (node 1 parameter = distance between the two points).
            case (2020, "m_NodeArray") when f.Type == 14 && f.Mods == 80 && f.Ref == null && f.Cnt == null:
            {
                uint nodes = ReadU32(c);
                if (nodes == 0xFFFFFFFF) return true;
                if (nodes > 100_000) throw Fail;
                for (uint node = 0; node < nodes; node++)
                {
                    if (c.HermiteNodes == null) { if (!c.Take(56)) throw Fail; continue; }
                    var values = new double[7];
                    for (int k = 0; k < values.Length; k++) values[k] = ReadF64(c);
                    c.HermiteNodes.Add(values);
                }
                return true;
            }
            // Cached JoinEnd regeneration steps store the reverse edge history as
            // [high-water id][reserved=0][entry count][EdgeHistEntry...]. An empty
            // table is the single zero/FFFFFFFF value. Formats exposes only the inner
            // entry type, so treating the high-water id as the count overreads the
            // following GeomStep fields.
            case (97, "m_edgeHistTableReverse")
                when c.CutOutGeomStepQueueIndices != null
                    && c.CurrentDeferredClassId == 2256:
            {
                int fieldStart = c.Pos;
                if (c.CurrentTrackedReverseHistoryEnd >= fieldStart)
                {
                    c.CurrentJoinEndHasReverseHistory =
                        c.CurrentTrackedReverseHistoryEnd > fieldStart;
                    c.SawJoinEndReverseHistory |= c.CurrentJoinEndHasReverseHistory;
                    c.Pos = c.CurrentTrackedReverseHistoryEnd;
                    c.CutTopologyTrace?.Add($"q{c.CurrentDeferredQueueIndex}:"
                        + $"{c.CurrentDeferredClassId}:m_edgeHistTableReverse"
                        + $"@{fieldStart:X}->tracked-{c.Pos:X}");
                    return true;
                }
                uint highWaterId = ReadU32(c);
                c.CutTopologyTrace?.Add($"q{c.CurrentDeferredQueueIndex}:"
                    + $"{c.CurrentDeferredClassId}:m_edgeHistTableReverse"
                    + $"@{fieldStart:X}=id{highWaterId}");
                if (highWaterId is 0 or 0xFFFFFFFF) return true;
                uint reserved = ReadU32(c);
                uint count = ReadU32(c);
                if (reserved != 0 || count > 100_000
                    || !c.Take(checked((int)count * 20)))
                    throw Fail;
                c.CurrentJoinEndHasReverseHistory = true;
                c.SawJoinEndReverseHistory = true;
                return true;
            }
            // Cached cut-phase steps use three exact persisted history layouts. Legacy
            // face tables are zero-id terminated, with or without a leading high-water
            // id, and have 20-byte curve records. Counted FaceHistEntry tables retain
            // the current 24-byte CurveHistEntry records. Edge histories independently
            // use either counted EdgeHistEntry records or the terminated legacy order;
            // the reverse table is either omitted or an explicit empty marker.
            case (97, "m_faceHistTable")
                when c.CurrentGeomStepQueueIndex >= 0
                    || c.CurrentDeferredClassId == 2256 && !c.CountedHistory:
                ReadTrackedFaceHistoryTable(c);
                return true;
            case (97, "m_curveHistTableSet")
                when c.CurrentGeomStepQueueIndex >= 0
                    || c.CurrentDeferredClassId == 2256 && !c.CountedHistory:
            {
                uint count = ReadU32(c);
                if (count == 0xFFFFFFFF) return true;
                if (count > 100_000
                    || !c.Take(checked((int)count * (s_view.Value is { IdWidth: 8 } ? 24 : c.CurrentTrackedCurveRecordSize))))
                    throw Fail;
                return true;
            }
            case (97, "m_edgeHistTable")
                when c.CurrentGeomStepQueueIndex >= 0
                    || c.CurrentDeferredClassId == 2256 && !c.CountedHistory:
                ReadTrackedEdgeHistoryTable(c);
                return true;
            case (97, "m_edgeHistTableReverse")
                when c.CurrentGeomStepQueueIndex >= 0:
                if (c.CurrentTrackedReverseHistoryPresent)
                {
                    if (c.CurrentTrackedReverseHistoryEnd < c.Pos
                        || c.CurrentTrackedReverseHistoryEnd > c.End)
                        throw Fail;
                    c.Pos = c.CurrentTrackedReverseHistoryEnd;
                }
                return true;
            case (97, var historyField) when c.CutOutGeomStepQueueIndices != null
                && historyField is "m_faceHistTable" or "m_curveHistTableSet"
                    or "m_edgeHistTable":
            {
                int fieldStart = c.Pos;
                uint count = ReadU32(c);
                c.CutTopologyTrace?.Add($"q{c.CurrentDeferredQueueIndex}:"
                    + $"{c.CurrentDeferredClassId}:{historyField}"
                    + $"@{fieldStart:X}=n{count}");
                if (count == 0xFFFFFFFF) return true;
                if (count > 100_000) throw Fail;
                int recordSize = historyField switch
                {
                    "m_faceHistTable" => 16,
                    "m_curveHistTableSet" => 24,
                    _ => 20,
                };
                if (!c.Take(recordSize * (int)count)) throw Fail;
                return true;
            }
            case (1830, "m_pCutLoops"):
            {
                uint count = ReadU32(c);
                if (count > 100_000) throw Fail;
                for (uint index = 0; index < count; index++)
                {
                    int before = queue.Count;
                    ReadPtr(c, queue);
                    if (c.FamilyCutLoopQueueIndices != null)
                    {
                        if (queue.Count != before + 1) throw Fail;
                        c.FamilyCutLoopQueueIndices.Add(before);
                    }
                }
                return true;
            }
            case (1830, "m_cutDirs"):
            {
                uint count = ReadU32(c);
                if (count > 100_000) throw Fail;
                for (uint index = 0; index < count; index++)
                {
                    double[] direction = [ReadF64(c), ReadF64(c), ReadF64(c)];
                    if (c.ExactFamilyCutInputs && direction.Any(value => !double.IsFinite(value))) throw Fail;
                    c.FamilyCutDirections?.Add(direction);
                }
                return true;
            }
            case (1830, "m_cutIndices"):
            {
                uint count = ReadU32(c);
                if (count > 100_000) throw Fail;
                for (uint index = 0; index < count; index++)
                {
                    int cutIndex = ReadI32(c);
                    c.FamilyCutIndices?.Add(cutIndex);
                }
                return true;
            }
            // Surface serializes its finite UV envelope inline as Umin,Vmin,Umax,Vmax;
            // retain it when the current operation is extracting the Grid datum Plane.
            case (523, "m_Envelope"):
            {
                double[] envelope = [ReadF64(c), ReadF64(c), ReadF64(c), ReadF64(c)];
                if (c.CaptureGridPlane) c.GridEnvelope = envelope;
                return true;
            }
            // GeomPositioningCell.m_locationLineOffsetData is an inline LocationLineOffsetData the schema does not
            // reference: owner back-reference u32, two XYZ offsets, three int[2], an ElementId[2] and a byte[2]
            // (86 bytes with 4-byte ids, 94 with 8-byte ids).
            case (2080, "m_locationLineOffsetData") when f.Type == 14 && f.Mods == 0 && f.Ref == null && f.Cnt == null:
                if (!HasLocationLineOffsetDataSchema() || !c.Take(78 + 2 * IdBytes)) throw Fail;
                return true;
            // A RetouchTable owns an inline map of RetouchTableKey to RetouchTableRec. The recovered
            // schema omits the item class and the references for the two halves of the pair.
            case (3435, "m_lineworkMap4") when c.TailWalk && f is { Type: 14, Mods: 80, Ref: null, Cnt: null }:
                ReadDeclaredField(c, f with { Ref = 3436 }, queue, depth, null);
                return true;
            case (3436, "first") when c.TailWalk && f is { Type: 14, Mods: 0, Ref: null, Cnt: null }:
                ReadInlineStruct(c, 3437, queue, depth);
                return true;
            case (3436, "second") when c.TailWalk && f is { Type: 14, Mods: 0, Ref: null, Cnt: null }:
                ReadInlineStruct(c, 3438, queue, depth);
                return true;
            // Pick.m_elemPicks stores ElemPick items inline (the schema omits the item reference); ElemPick's
            // m_elemId and m_foreignRef are bare signed ElementIds like GeomRef.m_foreignElemIdRef.
            case (264, "m_elemPicks") when f.Type == 14 && f.Mods == 80 && f.Ref == null && f.Cnt == null:
            {
                if (c.Pos + 4 <= c.End && BitConverter.ToUInt32(c.D, c.Pos) == 0xFFFFFFFF)
                {
                    c.Pos += 4; // empty container
                    return true;
                }
                ReadInlineContainer(c, 265, queue, depth, capture);
                return true;
            }
            case (265, "m_elemId" or "m_foreignRef") when f.Type == 14 && f.Mods == 0 && (f.Ref == null || f.Ref == 265):
                if (!c.Take(IdBytes)) throw Fail;
                return true;
            // Pick.m_ownerDBViewId is a bare signed ElementId; the R22 schema points it back at Pick itself, so the
            // generic reading would recurse into nested Picks.
            case (264, "m_ownerDBViewId") when f.Type == 14 && f.Mods == 0 && (f.Ref == null || f.Ref == 264):
                if (!c.Take(IdBytes)) throw Fail;
                return true;
            // PointElementReference.m_alternateHostGRef is an inline GeomRef the R22 schema leaves untyped. Read as a
            // polymorphic handle it consumed 4 of its 33 bytes (empty tag list) and shifted the rest of PointOnSketchData.
            case (139, "m_alternateHostGRef") when c.TailWalk && f.Type == 14 && f.Mods == 0 && f.Ref == null && f.Cnt == null:
                if (!HasGeomRefSchema()) throw Fail;
                ReadInlineStruct(c, 140, queue, depth, null);
                return true;
            // StairsSupport.m_hostRef is an inline StairsSupportGeomRef: four f64 (extensions and vertical offsets), then the
            // GeomRef its m_geomRef names (the schema points that field back at 3728). 65 bytes with an empty tag list, not a
            // four-byte handle: the deferred objects of every stair stringer started 61 bytes too early.
            case (3727, "m_hostRef") when c.TailWalk && f.Type == 14 && f.Mods == 0 && f.Ref == null && f.Cnt == null:
                if (!HasStairsSupportGeomRefSchema() || !HasGeomRefSchema() || !c.Take(32)) throw Fail;
                ReadInlineStruct(c, 140, queue, depth, null);
                return true;
            // Connector.m_arrRefs holds ConnectorId entries inline (ElementId, index, connector type = 12 bytes, as in
            // MEPAnalyticalNode.m_connectorIds); the schema names no item class.
            case (771, "m_arrRefs") when c.TailWalk && f.Type == 14 && f.Mods == 80 && f.Ref == null && f.Cnt == null:
                if (!HasConnectorIdSchema()) throw Fail;
                if (c.Pos + 4 <= c.End && BitConverter.ToUInt32(c.D, c.Pos) == 0xFFFFFFFF)
                {
                    c.Pos += 4; // empty container
                    return true;
                }
                ReadInlineContainer(c, 772, queue, depth, null);
                return true;
            // CGridDivideFaceGStep.m_cellMap holds pair<CGCellCoords, CGCellContents> entries inline: the cell's two grid
            // coordinates, then edge tags, face tag and five ElementIds; the schema leaves the container untyped and
            // points pair.second back at the pair.
            case (590, "m_cellMap") when c.TailWalk && f.Type == 14 && f.Mods == 80 && f.Ref == null && f.Cnt == null:
                if (!HasCellMapSchema()) throw Fail;
                if (c.Pos + 4 <= c.End && BitConverter.ToUInt32(c.D, c.Pos) == 0xFFFFFFFF)
                {
                    c.Pos += 4; // empty container
                    return true;
                }
                ReadInlineContainer(c, 591, queue, depth, null);
                return true;
            case (591, "second") when c.TailWalk && f.Type == 14 && f.Mods == 0 && f.Ref == 591:
                ReadInlineStruct(c, 583, queue, depth, null);
                return true;
            // The same step's m_originalToEdgeSegs is a pair<int, CEdgeSegSetWrapper> container (an int key and a counted
            // list of CEdgeSeg: start, end, edge tag = 2 f64 + i32).
            case (590, "m_originalToEdgeSegs") when c.TailWalk && f.Type == 14 && f.Mods == 80 && f.Ref == null && f.Cnt == null:
                if (!HasEdgeSegMapSchema()) throw Fail;
                if (c.Pos + 4 <= c.End && BitConverter.ToUInt32(c.D, c.Pos) == 0xFFFFFFFF)
                {
                    c.Pos += 4; // empty container
                    return true;
                }
                ReadInlineContainer(c, 592, queue, depth, null);
                return true;
            case (592, "second") when c.TailWalk && f.Type == 14 && f.Mods == 0 && f.Ref == 592:
                ReadInlineStruct(c, 582, queue, depth, null);
                return true;
            // WallJoinTweakGStep.m_affectedEdgesTags is typed as pair<ElementId, TweakEffectedTagSetWrapper>, whose second half
            // the schema leaves untyped; the wrapper is an int[] (count + ints), the layout JoinGStep's untyped map also has.
            case (679, "second") when c.TailWalk && f.Type == 14 && f.Mods == 0 && f.Ref == null && f.Cnt == null:
                if (!HasTweakEffectedTagSetSchema()) throw Fail;
                ReadInlineStruct(c, 680, queue, depth, null);
                return true;
            // RoomCreate3dGeometryGStep.m_faceOffsetMap holds pair<int, RoomFaceOffsets> entries inline (int + double[4] =
            // 36 bytes); the schema names neither the item class nor the type of pair.second.
            case (3468, "m_faceOffsetMap") when c.TailWalk && f.Type == 14 && f.Mods == 80 && f.Ref == null && f.Cnt == null:
                if (!HasRoomFaceOffsetSchema()) throw Fail;
                if (c.Pos + 4 <= c.End && BitConverter.ToUInt32(c.D, c.Pos) == 0xFFFFFFFF)
                {
                    c.Pos += 4; // empty container
                    return true;
                }
                ReadInlineContainer(c, 3469, queue, depth, null);
                return true;
            case (3469, "second") when c.TailWalk && f.Type == 14 && f.Mods == 0 && f.Ref == null && f.Cnt == null:
                ReadInlineStruct(c, 3470, queue, depth, null);
                return true;
            // ElectricalFamInstDesignPropertyManager.m_LargestMotorMap is an inline pair<ElementId, pair<ElementId, double>>:
            // i32, i32, f64. The schema names no type and 1289.second points
            // back at 1289, so the generic reading takes a polymorphic handle and stops the walk of every electrical instance.
            case (1285, "m_LargestMotorMap") when c.TailWalk && f.Type == 14 && f.Mods == 0 && f.Ref == null && f.Cnt == null:
                if (!HasLargestMotorPairSchema() || !c.Take(8 + 2 * IdBytes)) throw Fail;
                return true;
            // pair<ElementId, ElementId>.second is a bare ElementId; the schema points it back at the pair, which the
            // generic reading would recurse into (DocumentUnitsLink applies the same correction to its own walk).
            case (24, "second") when c.TailWalk && f.Type == 14 && f.Mods == 0 && f.Ref == 24:
                if (!HasElementIdPairSchema() || !c.Take(IdBytes)) throw Fail;
                return true;
            // GeomRef stores the foreign element reference as a bare signed ElementId.
            // The schema lacks its ElementId ref annotation, so treating -1 as the
            // polymorphic-object sentinel would consume the following geom tag.
            case (140, "m_foreignElemIdRef"):
                if (!c.Take(IdBytes)) throw Fail;
                return true;
            // FamSymHandleMgr's map entries are inline pair<GeomRef,
            // FamSymHandleData> records (class 1730); the schema omits that ref.
            case (1729, "m_handleMap"):
                ReadInlineContainer(c, 1730, queue, depth, capture);
                return true;
            case (1730, "second"):
                ReadInlineStruct(c, 1727, queue, depth, capture);
                return true;
            // GTagDirFlagsPair encodes its compact per-axis direction flags as 3*u8.
            case (1758, "m_flags"):
                if (!c.Take(3)) throw Fail;
                return true;
            // pair<int, ElementId>.second is the bare ElementId value.
            case (322, "second"):
                if (!c.Take(IdBytes)) throw Fail;
                return true;
            // FamilyParams stores NamedParam values and its geometry-reference table
            // inline; the schema omits both concrete item references.
            case (714, "m_params"):
                ReadInlineContainer(c, 715, queue, depth, capture);
                return true;
            case (714, "m_geomRefHandles"):
                ReadInlineStruct(c, 716, queue, depth, capture);
                return true;
            case (716, "m_offsetGeomMap"):
                ReadInlineContainer(c, 717, queue, depth, capture);
                return true;
            case (3878, "m_outline") when c.RootClassId == 3878
                && f is { Type: 14, Mods: 0, Ref: 297 } && capture != null:
            {
                var bounds = new double[6];
                for (int i = 0; i < bounds.Length; i++) bounds[i] = ReadF64(c);
                if (bounds.All(double.IsFinite) && bounds[0] <= bounds[3] && bounds[1] <= bounds[4]
                    && bounds[2] <= bounds[5]) capture.SunStudyOutline = bounds;
                return true;
            }
            // Outline.m_minmax is a fixed array of two XYZ POD values.
            case (297, "m_minmax"):
                if (!c.Take(2 * 3 * 8)) throw Fail;
                return true;
            // DatumPlane stores two reference points, each as an XYZ POD (2 x 3 f64).
            // The generic fixed-array path otherwise applies Cnt twice to type 0x0D and
            // consumes only four doubles, desynchronizing every Grid deferred object.
            case (1052, "m_refPointsForNewViews"):
                if (!c.Take(2 * 3 * 8)) throw Fail;
                return true;
            // WallType/CurtainRoofAttributes.m_bordMullions is a t13 POD with Cnt=2 (two ElementIds each: 16 bytes, 32 with 8-byte ids). The generic
            // fixed-array path applies Cnt both as the array length and as the POD width,
            // consuming 32 bytes and skipping past the authored m_function field.
            case (513, "m_bordMullions") when f.Type == 0x0D
                && f.Mods == 0x10 && f.Cnt == 2:
            case (908, "m_bordMullions") when f.Type == 0x0D
                && f.Mods == 0x10 && f.Cnt == 2:
                if (capture != null && f.Declaring == 513)
                {
                    for (int i = 0; i < 4; i++) capture.Fields[$"513:m_bordMullions@{i / 2}/{i % 2}"] = ReadElementId(c);
                    return true;
                }
                if (!c.Take(4 * IdBytes)) throw Fail;
                return true;
            // SectionGraphicsViewDataRec.m_endVisLengths holds pairs of doubles (16 bytes); the generic type-13 stride would read 24
            // and end the object past its data.
            case (886, "m_endVisLengths") when FileViewActive && f.Type == 0x0D && f.Mods == 0x50:
            {
                uint count = ReadU32(c);
                if (count == uint.MaxValue) return true;
                if (count > 10_000 || !c.Take(checked((int)count * 16))) throw Fail;
                return true;
            }
            // R22 leaves the current CompoundStructure segment-reference vector's
            // record type unnamed. It persists the same three i32 fields described
            // by SegmentIdAndRefFaceKey, not polymorphic object handles. Consuming
            // one u32 per entry shifts the following Pre40 vector and deferred FIFO.
            case (737, "m_segRefFaceKeys") when f.Type == 0x0E
                && f.Mods == 0x50 && f.Ref == null:
            {
                var records = SerializationFields(739);
                if (!TryGetClass(739, out var recordClass)
                    || recordClass.Name != "SegmentIdAndRefFaceKey"
                    || records is not { Count: 3 }
                    || !HasExactSchemaField(records, 739, "m_id", 0x04, 0, null)
                    || !HasExactSchemaField(records, 739, "m_key0", 0x04, 0, null)
                    || !HasExactSchemaField(records, 739, "m_key1", 0x04, 0, 739))
                    throw Fail;
                uint count = ReadU32(c);
                if (count == uint.MaxValue) return true;
                if (count > 100_000 || count * 12L > c.End - c.Pos) throw Fail;
                for (uint index = 0; index < count; index++)
                    foreach (var record in CollectionsMarshal.AsSpan(records))
                        ReadField(c, record, queue, depth + 1, null);
                return true;
            }
            case (174, "m_equalityFormattingArr") when f is { Type: 14, Mods: 80, Ref: null }:
                ReadInlineContainer(c, 175, queue, depth);
                return true;
            case (175, "m_formatOptions") when f is { Type: 14, Mods: 0, Ref: 175 }:
                ReadInlineStruct(c, 84, queue, depth);
                return true;
            case (160, "m_refPnts") when c.RootClassId == 2335 && capture != null
                && f is { Type: 13, Mods: 80, Cnt: null }:
            {
                int count = ReadI32(c);
                if (count is < -1 or > 100_000) throw Fail;
                if (count >= 0) capture.Fields["m_refPnts#"] = count;
                if (count is < 2 or > 128)
                {
                    if (!c.Take(Math.Max(0, count) * 24)) throw Fail;
                    return true;
                }
                capture.DimensionReferences = new List<double[]>(count);
                for (int i = 0; i < count; i++) capture.DimensionReferences.Add(ReadStoredPoint(c));
                return true;
            }
            case (160, "m_refPnts") when c.RootClassId == 3657 && capture != null
                && f is { Type: 13, Mods: 80, Cnt: null }:
            {
                // A spot dimension refers to one point.
                int count = ReadI32(c);
                if (count is < -1 or > 100_000) throw Fail;
                if (count >= 0) capture.Fields["m_refPnts#"] = count;
                if (count != 1)
                {
                    if (!c.Take(Math.Max(0, count) * 24)) throw Fail;
                    return true;
                }
                capture.SpotPoint = ReadStoredPoint(c);
                return true;
            }
            case (0xA0, "m_ArrSegInfo"):                      // D1: [count] x inline DimSegInfo
                if (c.RootClassId == 2335 && capture?.DimensionReferences != null)
                    capture.DimensionValues = new List<double>();
                else if (c.RootClassId == 3657 && capture?.SpotPoint != null)
                    capture.SpotValues = [];
                ReadInlineContainer(c, 0xA1, queue, depth, capture);
                return true;
            case (0xA0, "m_ArrEqualityFormulaInfo_DimEqSegInfoArr"): // D3: inline DimEqSegInfoArr
                ReadInlineStruct(c, 0xA5, queue, depth);
                return true;
            case (0x9F, "m_witnessRefs"):                     // D4
                if (capture?.DimensionValues != null) ReadDimensionWitnesses(c, queue, depth, capture);
                else ReadInlineContainer(c, 0xA7, queue, depth);
                return true;
            case (161, "m_offset") when capture?.DimensionValues is { } dimensions
                && f is { Type: 7, Mods: 16, Cnt: 2 }:
            {
                double along = ReadF64(c), across = ReadF64(c);
                if (!(Math.Abs(along) < 1_000_000 && Math.Abs(across) < 1_000_000))
                    capture.DimensionValues = null;
                else if (along != 0 || across != 0)
                    (capture.DimensionLabels ??= [])[dimensions.Count] = new(along, across, null);
                return true;
            }
            case (0x162, "m_witnessRefs"):                    // D4 (radial chain)
                ReadInlineContainer(c, 0x163, queue, depth);
                return true;
            case (0xA1, "m_values"):                          // D2: u32 hdr + 3 x inline DimSegValue
            {
                uint hdr = ReadU32(c);
                // First DimSegValue.m_value = the segment's stored length.
                // Peek before the generic struct walk.
                if (capture != null && hdr != 0xFFFFFFFF && c.Pos + 8 <= c.End)
                {
                    double segVal = BitConverter.ToDouble(c.D, c.Pos);
                    if (!double.IsNaN(segVal) && Math.Abs(segVal) < 1e8)
                    {
                        capture.DoubleFields.TryGetValue("dimSegSum", out double acc);
                        capture.DoubleFields["dimSegSum"] = acc + segVal;
                        capture.Fields.TryGetValue("dimSegN", out int n0);
                        capture.Fields["dimSegN"] = n0 + 1;
                    }
                }
                if (hdr == 0xFFFFFFFF)
                {
                    if (c.Pos + 2 > c.End) throw Fail;
                    ushort tag = CanonicalTag(BitConverter.ToUInt16(c.D, c.Pos)); c.Pos += 2;
                    if (!HasClass(tag)) throw Fail;
                    queue.Add((tag, 0xFFFFFFFF));
                }
                else if (hdr > 1000) throw Fail;
                int first = c.Pos, queued = queue.Count, labelIndex = -1;
                if (capture?.DimensionValues == null) ReadInlineStruct(c, 0xA3, queue, depth);
                else labelIndex = ReadPrimaryDimensionValue(c, queue, depth);
                Span<int> starts = [first, 0, 0];
                for (int i = 1; i < 3; i++)
                {
                    starts[i] = c.Pos;
                    ReadInlineStruct(c, 0xA3, queue, depth);
                }
                // The first segment of a spot dimension keeps its three values, each first in its DimSegValue.
                if (capture?.SpotValues is { Count: 0 } spotValues)
                {
                    if (hdr == uint.MaxValue || queue.Count != queued) capture.SpotValues = null;
                    else
                        foreach (int start in starts)
                            spotValues.Add(BitConverter.ToDouble(c.D, start));
                }
                if (capture?.DimensionValues is { } values)
                {
                    if (hdr == uint.MaxValue || queue.Count != queued + (labelIndex < 0 ? 0 : 1)
                        || hdr != 0 && capture.DimensionLabels?.ContainsKey(values.Count) == true)
                        capture.DimensionValues = null;
                    else
                    {
                        if (labelIndex >= 0)
                            (c.DimensionTextQueue ??= []).Add(labelIndex, values.Count);
                        values.Add(BitConverter.ToDouble(c.D, first));
                    }
                }
                return true;
            }
            case (0xA1, "m_id"):                              // D6: plain i32 (may be -1)
            case (0x9F, "m_lastUsedId"):
                if (!c.Take(4)) throw Fail;
                return true;
            case (0xA7, "m_oldRefSegEnds"):                   // D4: cnt x XYZ (24 bytes)
            case (0x105F, "m_oldRefSegEnds"):
                if (!c.Take(24 * (f.Cnt ?? 2))) throw Fail;
                return true;
            case (_, _) when f.NameIs("m_OwningDimension"):   // D2c: bare u32 self-ref
                if (!c.Take(4)) throw Fail;
                return true;

            // CurveElem / arc geometry (rules R1-R7)
            case (838, "m_referenceType") when c.RootClassId == 837:
                if (!c.Take(4)) throw Fail;
                return true;
            // The file declares CurveElem.m_data as two pointers (class 839) where the 2022 table has one word and a hidden word behind
            // m_referenceType (R1): the read by the file's structure takes the hidden word with m_data. The word the 2022 table calls
            // m_famElemVisibility (the style of the curve, BUILDING_CURVE_GSTYLE) is the file's m_categoryId.
            case (0x346, "m_referenceType") when Table.View != null:
                return false;
            case (0x346, "m_categoryId") when Table.View != null:
                if (c.GStyle == int.MinValue && c.Pos + IdBytes <= c.End) c.GStyle = ReadIdAt(c.D, c.Pos);
                return false;
            case (0x346, "m_referenceType"):                 // R1: field i32 + a hidden extra i32
                if (!c.Take(8)) throw Fail;
                return true;
            case (0x346, "m_famElemVisibility"):             // inline {m_flags} = BUILDING_CURVE_GSTYLE
            {
                int flags = ReadI32(c);
                if (c.GStyle == int.MinValue) c.GStyle = flags;
                return true;
            }
            // A file that has its own layout stores the structure by it (its category id is as wide as its ids).
            case (0x4DE, "m_GInfo") when Table.View != null && f.FileRef != null:
            {
                // The generic read walks the node; the style of a curve is the category the node stores (as for the 2022 layout).
                var shape = GInfoLayout;
                bool styled = c.Pos + shape.Size <= c.End
                    && (BitConverter.ToUInt32(c.D, c.Pos + shape.Flags) & 0xFF00FF) == 0x080004;
                // The cut outlines of a family that also stores other graphics nodes are not taken, as for the 2022 layout: the
                // openings of its instances come from the placed cutter, the same in every release.
                if (!styled && c.FamilyCutLoopQueueIndices != null && !c.ExactFamilyCutInputs) throw Fail;
                if (c.GStyle == int.MinValue && styled)
                    c.GStyle = ReadIdAt(c.D, c.Pos + shape.Category);
                return false;
            }
            case (0x4DE, "m_GInfo"):                          // R2: null or inline GInfo
            {
                // The GNode layout is four raw32 fields, also in the own FamilySymbol FIFO.
                // (a file of 64-bit ids stores the node wider, with its category first: the shape tells where each word is)
                var node = GInfoLayout;
                if (c.ExactFamilyCutInputs || c.TailWalk)
                {
                    if (!c.Take(node.Size)) throw Fail;
                    return true;
                }
                if (c.CutOutGeomStepQueueIndices != null)
                {
                    if (c.Pos + node.Size > c.End) throw Fail;
                    int categoryId = ReadIdAt(c.D, c.Pos + node.Category);
                    if (categoryId < -3_000_000) throw Fail;
                    c.Pos += node.Size;
                    return true;
                }
                if (c.Pos + 4 > c.End) throw Fail;
                uint inlineFlags = c.Pos + node.Size <= c.End
                    ? BitConverter.ToUInt32(c.D, c.Pos + node.Flags) : 0;
                if ((inlineFlags & 0xFF00FF) == 0x080004)
                {
                    int gstyle = ReadIdAt(c.D, c.Pos + node.Category);
                    c.Pos += node.Size;
                    if (c.GStyle == int.MinValue) c.GStyle = gstyle;
                    return true;
                }
                if (BitConverter.ToUInt32(c.D, c.Pos) != 0) throw Fail;
                c.Pos += 4;
                return true;
            }
            case (0x61, "m_curveHistTableSet"):              // R3: [count] x 6 i32
            {
                uint n = ReadU32(c);
                if (n > 4096 || !c.Take((int)n * 24)) throw Fail;
                return true;
            }
            case (0x59, "m_info"):                            // R4: [count] x (id,i32,u8)
            {
                uint n = ReadU32(c);
                if (n > 4096 || !c.Take((int)n * (IdBytes + 5))) throw Fail;
                return true;
            }
            // CDJoinInfo uses inline ElementIdIndexPairSet, not a
            // polymorphic object handle. Its m_data is a counted ElementIdPlusIndex
            // collection; an empty count hides the missing concrete refs.
            case (89, "m_cleanData"):
                ReadCDJoinInfoCleanData(c, queue, depth);
                return true;
            case (0x57, "m_controlJoinsSet"):                // R5: [count] x (inline 0x59 + u32)
            {
                // Inline CDJoinInfo (0x59) = m_cleanData (inline counted id/index pairs) + m_info ([cnt] x EndInfo
                // records (m_elemId:i32, m_joinedEnd:i32, m_bTangent:u8), the JOINED
                // NEIGHBOR ids) + m_wallJoinType (i32); the trailing u32 is the wall-end
                // control index the join belongs to. Captured for wall-join analytics.
                uint n = ReadU32(c);
                if (n > 4096) throw Fail;
                Span<(int Elem, int JEnd)> infoBuffer = stackalloc (int, int)[8];
                for (uint i = 0; i < n; i++)
                {
                    ReadCDJoinInfoCleanData(c, queue, depth);  // m_cleanData: ElementIdIndexPairSet
                    uint ni = ReadU32(c);                     // m_info count (R4 layout)
                    if (ni > 4096) throw Fail;
                    Span<(int Elem, int JEnd)> infos = ni <= 8 ? infoBuffer[..(int)ni] : new (int, int)[(int)ni];
                    for (uint k = 0; k < ni; k++)
                    {
                        int elem = ReadElementId(c);
                        int jend = ReadI32(c);
                        if (!c.Take(1)) throw Fail;           // m_bTangent
                        infos[(int)k] = (elem, jend);
                    }
                    int jt = ReadI32(c);                      // m_wallJoinType
                    int end = ReadI32(c);                     // pair key: wall-end index
                    if (c.ControlJoins != null)
                        foreach (var (elem, jend) in infos)
                            c.ControlJoins.Add(new WallEndJoin(end, elem, jend, jt));
                    if (capture != null && end >= 0 && end < 64)
                    {
                        capture.Fields[$"wallJoinType@{end}"] = jt;
                        for (int k = 0; k < infos.Length && k < 4; k++)
                        {
                            capture.Fields[$"joinElem@{end}_{k}"] = infos[k].Elem;
                            capture.Fields[$"joinEnd@{end}_{k}"] = infos[k].JEnd;
                        }
                    }
                }
                return true;
            }
            case (0x57, "m_sideAlignments"):                 // R6: [count] x 20 bytes (the id of each is wider in a 64-bit file)
            {
                uint n = ReadU32(c);
                if (n > 4096 || !c.Take((int)n * (16 + IdBytes))) throw Fail;
                return true;
            }
            case (0x6C9, "m_endParams"):                      // GCurve: 2 f64 end params
                c.Ep0 = ReadF64(c); c.Ep1 = ReadF64(c);
                return true;
            case (0x7B6, "m_radius"):
                c.Radius = ReadF64(c);
                return true;
            case (0x7DA, "m_xLen"):
                c.XLen = ReadF64(c);
                return true;
            case (0x7DA, "m_yLen"):
                c.YLen = ReadF64(c);
                return true;
        }
        return false;
    }

    private static void ReadTrackedFaceHistoryTable(Cursor c)
    {
        int fieldStart = c.Pos;
        uint value = ReadU32(c);
        if (value == 0 && TrySelectZeroPrefixedFaceTable(c)) return;
        if (value is 0 or 0xFFFFFFFF) return;

        int countEnd = value <= 100_000
            ? checked(c.Pos + (int)value * 16)
            : -1;
        int prefixedTerminatedEnd = FindTerminatedHistoryTableEnd(c, c.Pos, 16);
        int unprefixedTerminatedEnd = FindTerminatedHistoryTableEnd(c, fieldStart, 16);
        var candidates = new Dictionary<(int End, int CurveSize),
            (string Layout, int TailStart)>();
        bool countTailValid = TryGetTrackedHistoryTail(c, countEnd, 24,
            out int countTailStart);
        AddTrackedFaceCandidate(c, candidates, countEnd, 24, "count",
            IsCountHistoryTable(c, c.Pos, value, 16)
                && countTailValid, countTailStart);
        bool prefixedTailValid = TryGetTrackedHistoryTail(c,
            prefixedTerminatedEnd, 20, out int prefixedTailStart);
        AddTrackedFaceCandidate(c, candidates, prefixedTerminatedEnd, 20,
            "prefixed-terminated",
            prefixedTailValid, prefixedTailStart);
        bool unprefixedTailValid = TryGetTrackedHistoryTail(c,
            unprefixedTerminatedEnd, 20, out int unprefixedTailStart);
        AddTrackedFaceCandidate(c, candidates, unprefixedTerminatedEnd, 20,
            "terminated",
            unprefixedTailValid, unprefixedTailStart);
        if (candidates.Count > 1)
        {
            // Loops: LINQ over these value pairs runs interpreted in the browser build.
            int earliestTail = int.MaxValue;
            foreach (var candidate in candidates) earliestTail = Math.Min(earliestTail, candidate.Value.TailStart);
            var later = new List<(int End, int CurveSize)>();
            foreach (var candidate in candidates)
                if (candidate.Value.TailStart != earliestTail) later.Add(candidate.Key);
            foreach (var key in later) candidates.Remove(key);
        }
        // Counted and legacy-terminated carvings that reach the same step tail consume the same bytes; as for the edge
        // table, the current counted format wins.
        if (c.TailWalk && candidates.Count > 1
            && candidates.Count(candidate => candidate.Value.Layout.StartsWith("count", StringComparison.Ordinal)) == 1)
            foreach (var key in candidates
                         .Where(candidate => !candidate.Value.Layout.StartsWith("count", StringComparison.Ordinal))
                         .Select(candidate => candidate.Key).ToList())
                candidates.Remove(key);
        if (candidates.Count > 1 && c.LayoutSearch)
        {
            // Layouts that segment the same bytes differently and reach the same step tail: a counted table is the one
            // written (a terminated 20-byte reading of 16-byte records only coincides with it).
            var counted = candidates.Where(candidate => candidate.Value.Layout.StartsWith("count", StringComparison.Ordinal))
                .Select(candidate => candidate.Key).ToList();
            if (counted.Count == 1)
                foreach (var key in candidates.Keys.Where(key => key != counted[0]).ToList())
                    candidates.Remove(key);
        }
        c.CutTopologyTrace?.Add($"q{c.CurrentDeferredQueueIndex}:"
            + $"{c.CurrentDeferredClassId}:tracked-face-candidates@{fieldStart:X}:"
            + string.Join(",", candidates.Select(candidate =>
                $"{candidate.Value.Layout}@{candidate.Key.End:X}/c{candidate.Key.CurveSize}"
                + $"/tail{candidate.Value.TailStart:X}")));
        if (candidates.Count != 1) throw Fail;
        var selected = candidates.Single();
        c.Pos = selected.Key.End;
        c.CurrentTrackedCurveRecordSize = selected.Key.CurveSize;
        c.CutTopologyTrace?.Add($"q{c.CurrentDeferredQueueIndex}:"
            + $"{c.CurrentDeferredClassId}:tracked-face@{fieldStart:X}="
            + selected.Value.Layout);
    }

    /// <summary>A face history table persisted as [0][count][FaceHistEntry...]: after the zero a count and counted entries
    /// follow where an empty table would be followed by the curve table. It is taken only when the tail after the entries
    /// is a valid step tail and the tail right after the zero is not.</summary>
    private static bool TrySelectZeroPrefixedFaceTable(Cursor c)
    {
        if (c.Pos + 4 > c.End) return false;
        uint count = BitConverter.ToUInt32(c.D, c.Pos);
        if (count is 0 or > 100_000 || !IsCountHistoryTable(c, c.Pos + 4, count, 16)) return false;
        if (TryGetTrackedHistoryTail(c, c.Pos, 20, out _)) return false;
        int end = c.Pos + 4 + (int)count * 16;
        foreach (int curveSize in new[] { 24, 20 })
            if (TryGetTrackedHistoryTail(c, end, curveSize, out _))
            {
                c.Pos = end;
                c.CurrentTrackedCurveRecordSize = curveSize;
                c.CutTopologyTrace?.Add($"q{c.CurrentDeferredQueueIndex}:{c.CurrentDeferredClassId}:tracked-face=zero-prefixed-count/c{curveSize}");
                return true;
            }
        return false;
    }

    private static void AddTrackedFaceCandidate(
        Cursor c,
        Dictionary<(int End, int CurveSize), (string Layout, int TailStart)> candidates,
        int end, int curveSize, string layout, bool valid, int tailStart)
    {
        if (!valid) return;
        // Empty curve histories consume only their count/sentinel, independently
        // of the 20/24-byte record layout. Coincident face ends and step tails
        // therefore represent the same skipped span, not competing boundaries.
        if (BitConverter.ToUInt32(c.D, end) is 0 or 0xFFFFFFFF)
            curveSize = 20;
        var key = (end, curveSize);
        if (candidates.TryGetValue(key, out var existing))
        {
            if (existing.TailStart != tailStart) throw Fail;
            candidates[key] = (existing.Layout + "+" + layout, existing.TailStart);
        }
        else
            candidates[key] = (layout, tailStart);
    }

    private static int FindTerminatedHistoryTableEnd(Cursor c, int start, int recordSize)
    {
        int position = start;
        var ids = new HashSet<int>();
        for (int count = 0; count < 100_000; count++)
        {
            if (position + recordSize > c.End) return -1;
            int resultId = BitConverter.ToInt32(c.D, position + recordSize - 4);
            position += recordSize;
            if (resultId == 0) return position;
            if (resultId < 0 || !ids.Add(resultId)) return -1;
        }
        return -1;
    }

    private static bool IsCountHistoryTable(Cursor c, int start, uint count,
        int recordSize)
    {
        if (count > 100_000) return false;
        long end = (long)start + count * (long)recordSize;
        if (start < 0 || end > c.End) return false;
        var ids = new HashSet<int>();
        for (uint index = 0; index < count; index++)
        {
            int id = BitConverter.ToInt32(c.D,
                checked(start + (int)index * recordSize));
            if (id < 0 || !ids.Add(id)) return false;
        }
        return true;
    }

    private static bool TryGetTrackedHistoryTail(Cursor c, int faceEnd,
        int curveRecordSize, out int tailStart)
    {
        tailStart = -1;
        if (faceEnd < 0 || faceEnd + 4 > c.End) return false;
        uint curveCount = BitConverter.ToUInt32(c.D, faceEnd);
        int curveEnd;
        if (curveCount == 0xFFFFFFFF)
            curveEnd = faceEnd + 4;
        else
        {
            if (curveCount > 100_000) return false;
            long end = (long)faceEnd + 4 + curveCount * (long)curveRecordSize;
            if (end > c.End
                || (curveRecordSize == 24
                    && !IsCountHistoryTable(c, faceEnd + 4, curveCount, 24)))
                return false;
            curveEnd = (int)end;
        }

        if (!TrySelectTrackedEdgeHistoryEnd(c, curveEnd,
                out int edgeEnd, out int reverseEnd, out string edgeLayout))
        {
            c.CutTopologyTrace?.Add($"q{c.CurrentDeferredQueueIndex}:"
                + $"{c.CurrentDeferredClassId}:tracked-tail@{curveEnd:X}=invalid");
            return false;
        }
        c.CutTopologyTrace?.Add($"q{c.CurrentDeferredQueueIndex}:"
            + $"{c.CurrentDeferredClassId}:tracked-tail@{curveEnd:X}="
            + $"{edgeLayout}@{edgeEnd:X}->{reverseEnd:X}");
        tailStart = reverseEnd;
        return true;
    }

    private static void ReadTrackedEdgeHistoryTable(Cursor c)
    {
        int fieldStart = c.Pos;
        if (!TrySelectTrackedEdgeHistoryEnd(c, fieldStart,
                out int selectedEnd, out int reverseEnd, out string layout))
            throw Fail;
        c.Pos = selectedEnd;
        c.CurrentTrackedReverseHistoryPresent = reverseEnd > selectedEnd;
        c.CurrentTrackedReverseHistoryEnd = reverseEnd;
        c.CutTopologyTrace?.Add($"q{c.CurrentDeferredQueueIndex}:"
            + $"{c.CurrentDeferredClassId}:tracked-edge@{fieldStart:X}={layout}"
            + (reverseEnd > selectedEnd ? $"+reverse->{reverseEnd:X}" : ""));
    }

    private static bool TrySelectTrackedEdgeHistoryEnd(Cursor c, int fieldStart,
        out int selectedEnd, out int reverseEnd, out string layout)
    {
        selectedEnd = -1;
        reverseEnd = -1;
        layout = "";
        if (fieldStart < 0 || fieldStart + 4 > c.End) return false;

        uint value = BitConverter.ToUInt32(c.D, fieldStart);
        if (value is 0 or 0xFFFFFFFF)
        {
            selectedEnd = fieldStart + 4;
            layout = "empty";
            return TryValidateTrackedEdgeEnd(c, selectedEnd,
                out reverseEnd, out string reverseLayout)
                && AppendReverseLayout(ref layout, reverseLayout);
        }

        var candidates = new Dictionary<(int End, int ReverseEnd), string>();
        if (value <= 100_000)
        {
            long compactCountEnd64 = (long)fieldStart + 4 + value * 16L;
            if (compactCountEnd64 + 4 <= c.End
                && IsCountHistoryTable(c, fieldStart + 4, value, 16)
                && BitConverter.ToUInt32(c.D, (int)compactCountEnd64) == 0)
            {
                int compactTerminatedEnd = (int)compactCountEnd64 + 4;
                if (TryValidateTrackedEdgeEnd(c, compactTerminatedEnd,
                        out int compactReverseEnd, out string compactReverseLayout))
                    candidates[(compactTerminatedEnd, compactReverseEnd)] =
                        "compact-count-terminated"
                        + ReverseLayoutSuffix(compactReverseLayout);
            }

            long countEnd64 = (long)fieldStart + 4 + value * 20L;
            if (countEnd64 <= c.End
                && IsCountHistoryTable(c, fieldStart + 4, value, 20))
            {
                int countEnd = (int)countEnd64;
                if (TryValidateTrackedEdgeEnd(c, countEnd,
                        out int countReverseEnd, out string countReverseLayout))
                    candidates[(countEnd, countReverseEnd)] = "count"
                        + ReverseLayoutSuffix(countReverseLayout);
            }
        }

        int terminatedEnd = FindTerminatedHistoryTableEnd(c, fieldStart + 4, 20);
        if (TryValidateTrackedEdgeEnd(c, terminatedEnd,
                out int terminatedReverseEnd, out string terminatedReverseLayout))
        {
            var key = (terminatedEnd, terminatedReverseEnd);
            string terminatedName = "terminated"
                + ReverseLayoutSuffix(terminatedReverseLayout);
            if (candidates.TryGetValue(key, out string? existing))
                candidates[key] = existing + "+" + terminatedName;
            else
                candidates[key] = terminatedName;
        }

        if (candidates.Count > 1)
        {
            var compactKeys = candidates
                .Where(candidate => candidate.Value.StartsWith("compact-count",
                    StringComparison.Ordinal))
                .Select(candidate => candidate.Key)
                .ToHashSet();
            var preferredKeys = compactKeys.Count > 0
                ? compactKeys
                : candidates
                    .Where(candidate => candidate.Value.StartsWith("count",
                        StringComparison.Ordinal))
                    .Select(candidate => candidate.Key)
                    .ToHashSet();
            if (preferredKeys.Count > 0)
            {
                foreach (var key in candidates.Keys
                             .Where(key => !preferredKeys.Contains(key)).ToList())
                    candidates.Remove(key);
            }
        }
        if (candidates.Count > 1)
        {
            int earliestTail = candidates.Min(candidate => candidate.Key.ReverseEnd);
            foreach (var key in candidates.Keys
                         .Where(key => key.ReverseEnd != earliestTail)
                         .ToList())
                candidates.Remove(key);
        }
        c.CutTopologyTrace?.Add($"q{c.CurrentDeferredQueueIndex}:"
            + $"{c.CurrentDeferredClassId}:tracked-edge-candidates@{fieldStart:X}:"
            + string.Join(",", candidates.Select(candidate =>
                $"{candidate.Value}@{candidate.Key.End:X}->{candidate.Key.ReverseEnd:X}")));
        if (candidates.Count != 1) return false;
        var selected = candidates.Single();
        selectedEnd = selected.Key.End;
        reverseEnd = selected.Key.ReverseEnd;
        layout = selected.Value;
        return true;
    }

    private static bool TryValidateTrackedEdgeEnd(Cursor c, int edgeEnd,
        out int reverseEnd, out string reverseLayout)
    {
        reverseEnd = -1;
        reverseLayout = "";
        if (edgeEnd < 0 || edgeEnd > c.End) return false;
        var candidates = new Dictionary<int, string>();
        if (IsTrackedStepTail(c, edgeEnd))
            candidates[edgeEnd] = "omitted";
        if (edgeEnd + 4 <= c.End)
        {
            uint value = BitConverter.ToUInt32(c.D, edgeEnd);
            if (value is 0 or 0xFFFFFFFF)
            {
                // An empty reverse table is a run of empty-marker words (0 / FFFFFFFF): steps of the curve,
                // curtain-grid and sketch-regeneration classes write [0][0], [FFFFFFFF][0][0] or longer runs.
                for (int words = 1; words <= (c.TailWalk ? 6 : 1); words++)
                {
                    int emptyEnd = edgeEnd + 4 * words;
                    if (emptyEnd > c.End) break;
                    if (IsTrackedStepTail(c, emptyEnd))
                        candidates[emptyEnd] = words == 1 ? "empty" : "empty" + words;
                    if (words < 6 && (emptyEnd + 4 > c.End || BitConverter.ToUInt32(c.D, emptyEnd) is not (0 or 0xFFFFFFFF))) break;
                }
            }
            else if (value <= 100_000)
            {
                if (edgeEnd + 12 <= c.End
                    && BitConverter.ToUInt32(c.D, edgeEnd + 4) == 0)
                {
                    uint nestedCount = BitConverter.ToUInt32(c.D, edgeEnd + 8);
                    long nestedEnd64 = (long)edgeEnd + 12 + nestedCount * 20L;
                    if (nestedCount <= 100_000 && nestedEnd64 <= c.End
                        && IsCountHistoryTable(c, edgeEnd + 12, nestedCount, 20)
                        && IsTrackedStepTail(c, (int)nestedEnd64))
                        candidates[(int)nestedEnd64] = "high-water-count";
                }

                long countEnd64 = (long)edgeEnd + 4 + value * 20L;
                if (countEnd64 <= c.End
                    && IsCountHistoryTable(c, edgeEnd + 4, value, 20)
                    && IsTrackedStepTail(c, (int)countEnd64))
                    candidates[(int)countEnd64] = "count";

                if (countEnd64 + 4 <= c.End
                    && IsCountHistoryTable(c, edgeEnd + 4, value, 20)
                    && BitConverter.ToUInt32(c.D, (int)countEnd64) == 0
                    && IsTrackedStepTail(c, (int)countEnd64 + 4))
                    candidates[(int)countEnd64 + 4] = "count-terminated";
            }

            int terminatedEnd = FindTerminatedHistoryTableEnd(c, edgeEnd + 4, 20);
            if (IsTrackedStepTail(c, terminatedEnd))
            {
                if (candidates.TryGetValue(terminatedEnd, out string? existing))
                    candidates[terminatedEnd] = existing + "+terminated";
                else
                    candidates[terminatedEnd] = "terminated";
            }
        }
        if (candidates.Count > 1)
        {
            int earliestTail = candidates.Keys.Min();
            foreach (int end in candidates.Keys.Where(end => end != earliestTail).ToList())
                candidates.Remove(end);
        }
        if (candidates.Count != 1) return false;
        var selected = candidates.Single();
        reverseEnd = selected.Key;
        reverseLayout = selected.Value;
        return true;
    }

    private static string ReverseLayoutSuffix(string reverseLayout)
        => reverseLayout == "omitted" ? "" : "+reverse-" + reverseLayout;

    private static bool AppendReverseLayout(ref string layout, string reverseLayout)
    {
        layout += ReverseLayoutSuffix(reverseLayout);
        return true;
    }

    private static bool IsTrackedStepTail(Cursor c, int tailStart)
    {
        bool wallCut = IsSubclassOf(c.CurrentDeferredClassId, 1793);
        bool pairCut = IsSubclassOf(c.CurrentDeferredClassId, 678);
        // A file may store an owned pointer to extra data right behind the owner reference (GeomStep.m_oExtraData in 2025,
        // m_oExtraDatas later); the fields of the step class itself follow it.
        int extra = 0;
        if ((wallCut || pairCut) && SerializationFields(c.CurrentDeferredClassId) is { } stepFields
            && stepFields.Any(field => field.Name is "~m_oExtraData" or "~m_oExtraDatas"))
            extra = tailStart + 16 + 4 <= c.End && BitConverter.ToUInt32(c.D, tailStart + 16) == 0 ? 4 : 6;
        int requiredSize = (wallCut ? 24 : pairCut ? 20 : 16) + extra;
        if (tailStart < 0 || tailStart + requiredSize > c.End) return false;

        uint ownerReference = BitConverter.ToUInt32(c.D, tailStart + 12);
        // Deferred cut steps refer back to the owning root HostObj by queue handle 2. Generator ids start at 1: every
        // step of an exactly consumed block has m_id >= 1, while chance matches of the owner word did not.
        if (ownerReference != 2 || (c.TailWalk && BitConverter.ToInt32(c.D, tailStart) <= 0)) return false;
        return wallCut
            ? WallCutInstanceId(c, tailStart + 16 + extra) > 0
            : !pairCut || BitConverter.ToInt32(c.D, tailStart + 16 + extra) > 0;
    }

    // The m_instId of a wall cut step, whose own fields start at position. A file read by its own layout says what comes first:
    // 2024 and later store the byte array m_bIsTrueBooleanArr before it, so its place moves with the array's count.
    private static int WallCutInstanceId(Cursor c, int position)
    {
        if (!FileViewActive) return BitConverter.ToInt32(c.D, position + 4);
        if (SerializationFields(1793) is not { } fields) return 0;
        foreach (var field in fields)
        {
            if (field.Declaring != 1793) continue;
            if (field.Name == "m_instId") return position + 4 <= c.End ? BitConverter.ToInt32(c.D, position) : 0;
            if (field is { Type: 1, Mods: 80 })
            {
                if (position + 4 > c.End) return 0;
                uint count = BitConverter.ToUInt32(c.D, position);
                position += 4;
                if (count == 0xFFFFFFFF) continue;
                if (count > c.End - position) return 0;
                position += (int)count;
            }
            else if (FixedFieldSize(field, 0) is int size && size <= c.End - position) position += size;
            else return 0;
        }
        return 0;
    }

    private static NamedParamRecord NamedParamOf(NativeParams item) => new(
        item.Fields.GetValueOrDefault("715:m_paramId", -1),
        item.CapturedStringFields?.GetValueOrDefault("715:m_str"),
        item.CapturedDoubleFields?.GetValueOrDefault("715:m_value") ?? 0,
        item.Fields.GetValueOrDefault("715:m_elemId", -1),
        item.Fields.GetValueOrDefault("715:m_int"),
        item.Fields.GetValueOrDefault("715:m_instance") != 0,
        item.Fields.GetValueOrDefault("715:m_reporting") != 0);

    private static void ClearNamedParamFields(NativeParams item)
    {
        item.Fields.Clear();
        item.CapturedDoubleFields?.Clear();
        item.CapturedStringFields?.Clear();
    }

    private static void ReadInlineContainer(Cursor c, int cls, List<(ushort, uint)> queue, int depth,
        NativeParams? capture = null)
    {
        uint n = ReadU32(c);
        if (n > 100_000) throw Fail;
        if (cls == 715 && capture != null)
        {
            NativeParams? scratch = null;
            for (uint i = 0; i < n; i++)
            {
                var item = scratch ??= new NativeParams();
                capturingNamedParam = true;
                try { ReadInlineStruct(c, cls, queue, depth, item); }
                finally { capturingNamedParam = false; }
                capture.NamedParams.Add(NamedParamOf(item));
                ClearNamedParamFields(item);
            }
            return;
        }
        for (uint i = 0; i < n; i++) ReadInlineStruct(c, cls, queue, depth, capture);
    }

    private static void ReadCDJoinInfoCleanData(Cursor c, List<(ushort, uint)> queue, int depth)
    {
        // Correct only this named inline contract; unrelated class90 walks and
        // owner-scoped diagnostic aliases keep their existing behavior/descriptors.
        var set = SerializationFields(90);
        var item = SerializationFields(91);
        if (set is not { Count: 1 } || set[0] is not { Declaring: 90, Name: "m_data", Type: 14,
                Mods: 80, Ref: null, Cnt: null }
            || item is not { Count: 2 }
            || item[0] is not { Declaring: 91, Name: "m_elementId", Type: 14, Mods: 0, Ref: 20 }
            || item[1] is not { Declaring: 91, Name: "m_index", Type: 4, Mods: 0, Ref: 90 })
            throw Fail;
        ReadField(c, set[0] with { Ref = 91 }, queue, depth + 1, null);
    }

    private static bool HasGeomRefSchema() =>
        TryGetClass(140, out var geomRef) && geomRef.Name == "GeomRef" && geomRef.Fields.Count == 9
        && geomRef.Fields[0] is { Name: "m_intermediateTags", Type: 4, Mods: 80, Ref: null }
        && geomRef.Fields[1] is { Name: "m_oNextRef", Type: 14, Mods: 1, Ref: null }
        && geomRef.Fields[2] is { Name: "m_elemId", Type: 14, Mods: 0, Ref: 20 }
        && geomRef.Fields[3] is { Name: "m_foreignElemIdRef", Type: 14, Mods: 0, Ref: null }
        && geomRef.Fields[4] is { Name: "m_geomTag", Type: 4, Mods: 0 }
        && geomRef.Fields[5] is { Name: "m_subTag", Type: 4, Mods: 0 }
        && geomRef.Fields[6] is { Name: "m_flags", Type: 4, Mods: 0 }
        && geomRef.Fields[7] is { Name: "m_ownerDBViewId", Type: 14, Mods: 0, Ref: 20 }
        && geomRef.Fields[8] is { Name: "m_isLazyRef", Type: 1, Mods: 0 };

    private static bool HasStairsSupportGeomRefSchema() =>
        TryGetClass(3728, out var reference) && reference.Name == "StairsSupportGeomRef" && reference.Fields.Count == 5
        && reference.Fields.Take(4).All(field => field is { Type: 7, Mods: 0 })
        && reference.Fields[4] is { Name: "m_geomRef", Type: 14, Mods: 0, Ref: 3728 };

    private static bool HasConnectorIdSchema() =>
        TryGetClass(772, out var id) && id.Name == "ConnectorId" && id.Fields.Count == 3
        && id.Fields[0] is { Name: "m_id", Type: 14, Mods: 0, Ref: 20 }
        && id.Fields[1] is { Name: "m_nIndex", Type: 4, Mods: 0 }
        && id.Fields[2] is { Name: "m_connType", Type: 4, Mods: 0 };

    private static bool HasCellMapSchema() =>
        TryGetClass(591, out var pair) && pair.Name == "std::pair< CGCellCoords, CGCellContents >" && pair.Fields.Count == 2
        && pair.Fields[0] is { Name: "first", Type: 14, Mods: 0, Ref: 584 }
        && pair.Fields[1] is { Name: "second", Type: 14, Mods: 0, Ref: 591 }
        && TryGetClass(584, out var coords) && coords.Fields.Count == 2
        && coords.Fields[0] is { Name: "m_u", Type: 4, Mods: 0 } && coords.Fields[1] is { Name: "m_v", Type: 4, Mods: 0 }
        && TryGetClass(583, out var contents) && contents.Name == "CGCellContents" && contents.Fields.Count == 7
        && contents.Fields[0] is { Name: "m_edgeTags", Type: 4, Mods: 80 }
        && contents.Fields[1] is { Name: "m_faceTag", Type: 4, Mods: 0 }
        && contents.Fields.Skip(2).All(field => field is { Type: 14, Mods: 0, Ref: 20 });

    private static bool HasEdgeSegMapSchema() =>
        TryGetClass(592, out var pair) && pair.Name == "std::pair< int, CEdgeSegSetWrapper >" && pair.Fields.Count == 2
        && pair.Fields[0] is { Name: "first", Type: 4, Mods: 0 }
        && pair.Fields[1] is { Name: "second", Type: 14, Mods: 0, Ref: 592 }
        && TryGetClass(582, out var wrapper) && wrapper.Name == "CEdgeSegSetWrapper" && wrapper.Fields.Count == 1
        && wrapper.Fields[0] is { Name: "m_edgeSegs", Type: 14, Mods: 80, Ref: 581 }
        && TryGetClass(581, out var seg) && seg.Name == "CEdgeSeg" && seg.Fields.Count == 3
        && seg.Fields[0] is { Name: "m_start", Type: 7, Mods: 0 } && seg.Fields[1] is { Name: "m_end", Type: 7, Mods: 0 }
        && seg.Fields[2] is { Name: "m_edgeTag", Type: 4, Mods: 0 };

    private static bool HasTweakEffectedTagSetSchema() =>
        TryGetClass(679, out var pair) && pair.Name == "std::pair< ElementId, TweakEffectedTagSetWrapper >" && pair.Fields.Count == 2
        && pair.Fields[0] is { Name: "first", Type: 14, Mods: 0, Ref: 20 }
        && pair.Fields[1] is { Name: "second", Type: 14, Mods: 0, Ref: null }
        && TryGetClass(680, out var wrapper) && wrapper.Name == "TweakEffectedTagSetWrapper" && wrapper.Fields.Count == 1
        && wrapper.Fields[0] is { Name: "m_tags", Type: 4, Mods: 80 };

    private static bool HasRoomFaceOffsetSchema() =>
        TryGetClass(3469, out var pair) && pair.Name == "std::pair< int, RoomFaceOffsets >" && pair.Fields.Count == 2
        && pair.Fields[0] is { Name: "first", Type: 4, Mods: 0 }
        && pair.Fields[1] is { Name: "second", Type: 14, Mods: 0, Ref: null }
        && TryGetClass(3470, out var offsets) && offsets.Name == "RoomFaceOffsets" && offsets.Fields.Count == 1
        && offsets.Fields[0] is { Name: "m_offsets", Type: 7, Mods: 16, Cnt: 4 };

    private static bool HasLargestMotorPairSchema() =>
        TryGetClass(1289, out var pair) && pair.Fields.Count == 2
        && pair.Fields[0] is { Name: "first", Type: 14, Mods: 0, Ref: 20 }
        && pair.Fields[1] is { Name: "second", Type: 14, Mods: 0, Ref: 1289 }
        && TryGetClass(22, out var scalar) && scalar.Fields.Count == 2
        && scalar.Fields[0] is { Name: "first", Type: 14, Mods: 0, Ref: 20 }
        && scalar.Fields[1] is { Name: "second", Type: 7, Mods: 0 };

    private static bool HasElementIdPairSchema() =>
        TryGetClass(24, out var pair) && pair.Name == "std::pair< ElementId, ElementId >" && pair.Fields.Count == 2
        && pair.Fields[0] is { Name: "first", Type: 14, Mods: 0, Ref: 20 }
        && pair.Fields[1] is { Name: "second", Type: 14, Mods: 0, Ref: 24 };

    private static bool HasLocationLineOffsetDataSchema() =>
        TryGetClass(2081, out var data) && data.Name == "LocationLineOffsetData" && data.Fields.Count == 7
        && data.Fields[0] is { Name: "m_pOwnerCell", Type: 14, Mods: 3 }
        && data.Fields[1] is { Name: "m_offset", Type: 14, Mods: 16 }
        && data.Fields[2] is { Name: "m_offsetType", Type: 4, Mods: 16 }
        && data.Fields[3] is { Name: "m_offsetYRefType", Type: 4, Mods: 16 }
        && data.Fields[4] is { Name: "m_offsetZRefType", Type: 4, Mods: 16 }
        && data.Fields[5] is { Name: "m_refElemId", Type: 14, Mods: 16 }
        && data.Fields[6] is { Name: "m_isOffsettingEnabled", Type: 1, Mods: 16 };

    private static void ReadInlineStruct(Cursor c, int cls, List<(ushort, uint)> queue, int depth,
        NativeParams? capture = null)
    {
        var sub = SerializationFields(cls) ?? throw Fail;
        if (depth > 40) throw Fail;
        int start = c.Pos;
        foreach (var sf in sub) ReadField(c, sf, queue, depth + 1, capture);
        CountEmptyItem(c, start);
    }

    private static void CountEmptyItem(Cursor c, int start)
    {
        if (c.Pos == start && ++c.EmptyItems > MaxEmptyItems) throw Fail;
    }

    /// <summary>How many items without bytes one read may pass (see <see cref="Cursor.EmptyItems"/>).</summary>
    internal const int MaxEmptyItems = 1_000_000;

    private static bool LooksLikePointerArray(Cursor c, int position)
    {
        if (position + 4 > c.End) return false;
        uint count = BitConverter.ToUInt32(c.D, position);
        if (count == 0xFFFFFFFF || count == 0) return true;
        if (count > 4096 || position + 4 + 6 > c.End) return false;
        uint first = BitConverter.ToUInt32(c.D, position + 4);
        if (first == 0) return true;
        return HasClass(CanonicalTag(BitConverter.ToUInt16(c.D, position + 8)));
    }

    private static void ReadPtr(Cursor c, List<(ushort, uint)> queue)
    {
        uint v = ReadU32(c);
        lastPolyClass = 0;
        if (v == 0) return;
        if (c.Pos + 2 > c.End) throw Fail;
        ushort cls = CanonicalTag(BitConverter.ToUInt16(c.D, c.Pos)); c.Pos += 2;
        lastPolyClass = cls == 0 ? -1 : cls;
        // Class tag zero is an unresolved/external persistent pointer. It owns no
        // deferred payload in this block, but the explicit tag is still serialized.
        if (cls == 0) return;
        if (cls == 4) { ReadGInfo(c); return; }
        if (!HasClass(cls)) throw Fail;
        queue.Add((cls, v));
        DiagNoteQueued(queue);
    }

    /// <summary>Class tag of the pointer read last by <see cref="ReadPoly"/>: 0 null, -1 plain handle, else the u16 tag.</summary>
    [ThreadStatic] private static int lastPolyClass;

    private static uint ReadPoly(Cursor c, List<(ushort, uint)> queue)
    {
        uint v = ReadU32(c);
        lastPolyClass = v == 0 ? 0 : -1;
        if (v == 0 || v != 0xFFFFFFFF) return v; // null or plain handle
        if (c.Pos + 2 > c.End) throw Fail;
        ushort cls = CanonicalTag(BitConverter.ToUInt16(c.D, c.Pos)); c.Pos += 2;
        lastPolyClass = cls;
        if (cls == 4) { ReadGInfo(c); return v; }
        if (!HasClass(cls)) throw Fail;
        queue.Add((cls, v));
        DiagNoteQueued(queue);
        return v;
    }

    private static void ReadGInfo(Cursor c)
    {
        if (c.Pos + 2 > c.End) throw Fail;
        ushort tk = BitConverter.ToUInt16(c.D, c.Pos); c.Pos += 2;
        if ((tk & 0xFF) != 8) throw Fail;
        int kind = tk >> 8;
        if (kind == 0) return;
        if (kind == 1) { if (!c.Take(6 * 8 + 2 * 4)) throw Fail; return; }
        throw Fail;
    }
}
