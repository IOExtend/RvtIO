using System.Buffers.Binary;
using OpenMcdf;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Writing;

namespace RvtIO.Families;

/// <summary>Reads the <see cref="FamilyRecords"/> of a family document: what places its forms, as the records of its
/// elements and of the family say it. A record that is not read as expected is named in
/// <see cref="FamilyRecords.UnsupportedContent"/>.</summary>
internal static class FamilyRelationReader
{
    /// <summary>The records of the family <paramref name="ownerId"/> (its id in the file) among
    /// <paramref name="elements"/>; null when the records of the file cannot be read.</summary>
    internal static FamilyRecords? Read(RootStorage root, IReadOnlyDictionary<int, Element> elements, ElementIdMap? ids,
        long ownerId, IReadOnlyDictionary<ulong, int>? currentCopies, IReadOnlyList<FamilyElementFacts> facts)
    {
        try { return new Reader(root, elements, ids, ownerId, currentCopies).Read(facts); }
        catch (Exception ex) when (ex is RvtWriteRefusedException or Unread || MalformedInput.Is(ex)) { return null; }
    }

    private sealed class Unread(string detail) : Exception(detail);

    /// <summary>A field the reader needs that a class of the schema lacks: another version of Revit may name it otherwise,
    /// and then nothing would be read without a sign of it, so no association would refuse a form. Null when there is
    /// none; a class the schema lacks has no records.</summary>
    internal static string? MissingField(SchemaDocument schema)
    {
        var declared = schema.Classes.ToLookup(c => c.Name);
        return Fields.Concat(WholeArrays)
            .Append("FamDimConstrMgrImpl.m_drivenDimSegs").Append("ElementIdIntPair.m_elementId")
            .Append("ElementIdIntPair." + string.Join('|', PairNumberFields))
            .FirstOrDefault(needed =>
            {
                var (name, fields) = (needed[..needed.IndexOf('.')], needed[(needed.IndexOf('.') + 1)..].Split('|'));
                return declared[name].Any() && !declared[name].Any(c => c.Fields.Any(f => fields.Contains(f.Name)));
            });
    }

    /// <summary>The number of an element and number pair: newer files hold it as <c>m_int64</c>.</summary>
    private static readonly string[] PairNumberFields = ["m_int", "m_int64"];

    /// <summary>The fields read besides the references to elements.</summary>
    private static readonly HashSet<string> Fields =
    [
        "Element.m_famId", "Element.m_locked", "Element.m_pParamValueSetDouble",
        "Dimension.m_flags", "Dimension.m_ArrSegInfo", "DimSegInfo.m_pDimSegInfoBase", "DimSegInfo.m_paramId",
        "DimSegInfo.m_flags", "DimSegValue.m_value", "WitnessRefInfo.m_pWitnessRef", "GeomRef.m_elemId",
        "GeomRef.m_geomTag", "GeomRef.m_subTag", "Alignment.m_constrDir", "LinearConstraint.m_pDimLine",
        "GLine.m_origin", "GLine.m_dirVec", "GCurve.m_endParams", "GInfo.m_tag",
        "CurveElem.m_pCurveDriver", "CurveDriver.m_pCrv", "GroupMembership.m_groupId", "EndInfo.m_elemId",
        "EndInfo.m_joinedEnd", "IndexJoinPair.m_index",
        "DatumPlane.m_pSurface", "Plane.m_origin", "Plane.m_xVec", "Plane.m_yVec", "RefPlaneBase.m_refName",
        "RefPlaneBase.m_definesOrigin",
        "Sketch.m_pPlane", "Sketch.m_sketchPlaneId", "Sketch.m_elemIdsPairSet", "ElementIdPlusIndex.m_elementId",
        "ElementIdPlusIndex.m_index", "CurveHistEntry.m_id", "CurveHist.m_keys",
        "SketchPlane.m_oPlaneRef", "OneElementMovablePlaneRef.m_datumPlaneId",
        "ExtrusionHelper.m_sketchId", "ParamValueDouble.m_paramId", "ParamValueDouble.m_value", "FaceHistEntry.m_id",
        "FaceHist.m_keys", "EdgeHistEntry.m_id", "EdgeHist.m_keys",
        "ParamIdPair.m_famParamId", "ParamIdPair.m_elemPropId",
    ];

    /// <summary>Counted arrays that are read whole besides the arrays of references to elements.</summary>
    private static readonly HashSet<string> WholeArrays = ["ElementExtrusionHelper.m_pCurveLoops", "CurveLoop.m_curves"];

    /// <summary>One walked record, with its captured values by the object (slot) that holds them; -1 is the record
    /// itself.</summary>
    private sealed class Record
    {
        private readonly WideBlockWalker _walker;
        private readonly WideBlockWalker.Walk _walk;
        private readonly ILookup<int, (string Name, WideBlockWalker.Capture Value)> _slots;

        public Record(int key, string className, WideBlockWalker walker, WideBlockWalker.Walk walk)
        {
            (Key, ClassName, _walker, _walk) = (key, className, walker, walk);
            _slots = walk.Captures.ToLookup(c => c.QueueIndex,
                c => (c.Key.StartsWith(WideBlockWalker.AllItemsKeyPrefix, StringComparison.Ordinal)
                    ? c.Key[WideBlockWalker.AllItemsKeyPrefix.Length..] : c.Key, c));
        }

        public int Key { get; }
        public string ClassName { get; }

        public string SlotClass(int slot) =>
            slot < 0 ? ClassName : _walker.Class(_walk.Queue[slot])?.Name ?? "?";

        public IEnumerable<int> Slots => Enumerable.Range(0, _walk.Queue.Count);

        public IEnumerable<(string Name, WideBlockWalker.Capture Value)> In(int slot) => _slots[slot];

        public IEnumerable<(int Slot, string Name, WideBlockWalker.Capture Value)> Values =>
            _slots.SelectMany(group => group.Select(item => (group.Key, item.Name, item.Value)));

        private Unread Missing(string name) => new($"{name} of {ClassName} {Key}");

        public WideBlockWalker.Capture? Find(string name, int slot) =>
            _slots[slot].Where(item => item.Name == name).Select(item => (WideBlockWalker.Capture?)item.Value)
                .FirstOrDefault();

        public long Integer(string name, int slot = -1) => Find(name, slot)?.Integer ?? throw Missing(name);

        public double Real(string name, int slot) => Find(name, slot)?.Real ?? throw Missing(name);

        public double[] Vector(string name, int slot) =>
            [Real(name + "@0", slot), Real(name + "@1", slot), Real(name + "@2", slot)];

        /// <summary>The slot a pointer capture queued.</summary>
        public int Target(WideBlockWalker.Capture pointer) =>
            pointer is { Kind: WideBlockWalker.CaptureKind.PointerClass, Integer: > 0, QueuePosition: >= 0 }
                && pointer.QueuePosition < _walk.Queue.Count && _walk.Queue[pointer.QueuePosition] == pointer.Integer
                ? pointer.QueuePosition : throw Missing(pointer.DeclaringClass + "." + pointer.Field);

        public int Pointer(string name, int slot = -1) => Target(Find(name, slot) ?? throw Missing(name));

        /// <summary>The slots of a counted array of pointers, all of them.</summary>
        public int[] Pointers(string name, int slot)
        {
            var items = _slots[slot].Where(item => item.Name.StartsWith(name + "@", StringComparison.Ordinal))
                .Select(item => Target(item.Value)).ToArray();
            return items.Length == Integer(name + "#", slot) ? items : throw Missing(name);
        }
    }

    private sealed class Reader(RootStorage root, IReadOnlyDictionary<int, Element> elements, ElementIdMap? ids,
        long ownerId, IReadOnlyDictionary<ulong, int>? currentCopies)
    {
        private readonly Dictionary<int, Record> _own = [];
        private readonly List<string> _unsupported = [];

        public FamilyRecords? Read(IReadOnlyList<FamilyElementFacts> facts)
        {
            if (TfSchemaReader.Read(root) is not { } schema || MissingField(schema) != null
                || schema.Classes.FirstOrDefault(c => c.Name == "ElementId") is not { Id: var elementId }) return null;
            var formats = new FormatsSchema(schema);
            if (PartitionFraming.TagsOf(formats) is not { } tags || ElemTableLayout.IdWidth(formats) is not int idWidth)
                return null;

            var references = schema.Classes.SelectMany(c => c.Fields
                .Where(f => f.Ref == elementId || Holds(f.Args, elementId)).Select(f => c.Name + "." + f.Name)).ToHashSet();
            var walker = new WideBlockWalker(schema, (c, f) =>
            {
                string name = c.Name + "." + f.Name;
                return references.Contains(name) || WholeArrays.Contains(name) ? WideBlockWalker.AllItemsKeyPrefix + name
                    : Fields.Contains(name) ? name : null;
            }, []);
            var entities = EntitySchemaReader.Read(root, schema);
            walker.UseEntitySchemas(entities);

            var bodies = new Dictionary<int, byte[]>();
            var differing = new HashSet<int>();
            byte[]? familyBody = null;
            ParameterWriter.ScanPartitions(root, tags, idWidth, (partition, record) =>
            {
                if (currentCopies != null && currentCopies.TryGetValue(record.Owner, out int current)
                    && current != partition) return;
                if (record.Block != 0 || record.Channel != 102 || record.Body.Length < 2 || record.Owner > long.MaxValue)
                    return;
                if ((long)record.Owner == ownerId) { familyBody ??= record.Body.ToArray(); return; }
                if (Key((long)record.Owner) is not int key || !elements.ContainsKey(key)) return;
                if (!bodies.TryGetValue(key, out var first)) bodies.Add(key, record.Body.ToArray());
                else if (!record.Body.Span.SequenceEqual(first)) differing.Add(key);
            }, new ParameterWriter.Pending());

            foreach (var (key, body) in bodies.OrderBy(pair => pair.Key))
            {
                int cls = BinaryPrimitives.ReadUInt16LittleEndian(body);
                var walk = walker.Run(body, 0, body.Length, cls);
                var family = walk.Captures.FirstOrDefault(c => c.AtRoot && c.Key.EndsWith("Element.m_famId", StringComparison.Ordinal));
                // The record of another family: the content of a nested one.
                if (family.Key != null && family.Integer != ownerId) continue;
                string className = walker.Class(cls)?.Name ?? "?";
                if (!walk.Exact || differing.Contains(key))
                {
                    if (family.Key != null || elements[key].SerializedFamilyId == ownerId)
                        _unsupported.Add($"record of {className} {key}");
                    continue;
                }
                if (family.Key != null) _own.Add(key, new(key, className, walker, walk));
            }

            if (familyBody == null) return null;
            var (driven, formulas) = Family(schema, entities, familyBody);
            AddShownContent(facts);

            var lines = new List<FamilySketchLine>();
            var joints = new List<FamilySketchJoint>();
            var constraints = new List<FamilySketchConstraint>();
            var planes = new List<FamilyPlaneRecord>();
            var dimensions = new List<FamilyDimensionRecord>();
            var referrers = new HashSet<FamilyReferrer>();
            var associations = new List<FamilyAssociation>();
            foreach (var record in _own.Values)
            {
                References(record, references, referrers);
                try
                {
                    Associations(record, associations);
                    if (record.ClassName == "CurveElem") lines.Add(Line(record, joints));
                    else if (record.ClassName is "LinearDimString" or "Alignment") dimensions.Add(Dimension(record, driven));
                    else if (record.ClassName is "RefPlane" or "Level") planes.Add(Plane(record));
                    else if (TfClassNames.IsSubclassOf(record.ClassName, "HostObj"))
                        planes.Add(new(record.Key, record.ClassName, 0, [], []));
                    else if (TfClassNames.IsSubclassOf(record.ClassName, "Sketch"))
                        constraints.AddRange(record.Slots.Select(record.SlotClass)
                            .Where(name => name.Contains("Constr", StringComparison.Ordinal))
                            .Select(name => new FamilySketchConstraint(record.Key, name)));
                }
                catch (Unread unread) { _unsupported.Add(unread.Message); }
            }

            var byId = lines.ToDictionary(line => line.Id);
            var extrusions = new List<FamilyExtrusionRecord>();
            foreach (var fact in facts.Where(IsRecomputed))
            {
                try { extrusions.Add(Extrusion(fact.ElementId, byId)); }
                catch (Unread unread) { _unsupported.Add(unread.Message); }
            }

            return new(dimensions, lines, joints, constraints, planes, extrusions, [.. referrers], associations,
                formulas, _unsupported);
        }

        private static bool Holds(List<SchemaField>? arguments, int reference) =>
            arguments != null && arguments.Any(a => a.Ref == reference || Holds(a.Args, reference));

        private int? Key(long id) =>
            ids != null ? ids.TryGetKey(id, out int key) ? key : null
            : id is > 0 and <= int.MaxValue ? (int)id : null;

        /// <summary>The key of what a reference names; ids that name nothing stay as stored, and an id without an element
        /// gets a number no element has.</summary>
        private int Referenced(long id) => id <= 0 ? (int)Math.Max(id, int.MinValue) : Key(id) ?? int.MinValue;

        private long ParameterKey(long id) => id <= 0 ? id : Referenced(id);

        /// <summary>The segments the dimension manager computes from others, by dimension, and the parameters a formula
        /// or a measurement sets.</summary>
        private (Dictionary<int, HashSet<int>> Driven, HashSet<long> Formulas) Family(SchemaDocument schema,
            IReadOnlyDictionary<Guid, SchemaField[]?> entities, byte[] body)
        {
            var walker = new WideBlockWalker(schema, (c, f) => c.Name is "FamDimConstrMgrImpl" or "ElementIdIntPair"
                ? c.Name + "." + f.Name : StandaloneFamilyParameterWriter.CaptureKey(c, f),
                ["ForgeTypeId", "FormatOptions", "AUnits"]);
            walker.UseEntitySchemas(entities);
            var walk = walker.Run(body, 0, body.Length, BinaryPrimitives.ReadUInt16LittleEndian(body));
            var (types, _) = FamilyTypeTable.Read(walker, walk);
            var formulas = types.SelectMany(type => type.Values.Rows).Where(row => row.IsDriven)
                .Select(row => ParameterKey(row.Id)).ToHashSet();

            var driven = new Dictionary<int, HashSet<int>>();
            var manager = walk.Captures.Where(c => c.DeclaringClass is "FamDimConstrMgrImpl" or "ElementIdIntPair")
                .SkipWhile(c => c.Key != "FamDimConstrMgrImpl.m_drivenDimSegs#").ToArray();
            if (manager.Length == 0) return (driven, formulas);
            var pairs = manager.Skip(1).TakeWhile(c => c.DeclaringClass == "ElementIdIntPair").ToArray();
            long? element = null;
            int read = 0;
            foreach (var capture in pairs)
            {
                if (read == manager[0].Integer) break;
                if (capture.Field == "m_elementId") element = capture.Integer;
                else if (PairNumberFields.Contains(capture.Field) && element is long id)
                {
                    int dimension = Referenced(id);
                    if (!driven.TryGetValue(dimension, out var segments)) driven.Add(dimension, segments = []);
                    segments.Add((int)capture.Integer);
                    (element, read) = (null, read + 1);
                }
            }
            if (read != manager[0].Integer) throw new Unread("driven dimension segments");
            return (driven, formulas);
        }

        /// <summary>An extrusion whose faces are computed: a solid one the family shows in a 3D view at the Fine detail
        /// level, in some type or in all.</summary>
        private static bool IsRecomputed(FamilyElementFacts fact) =>
            fact is { ClassName: "ExtrusionElem", IsForm: true, Cutting: false, ShownInFine: true, CombinationMember: false,
                DrawnInViewsOnly: false, CutByOwnStep: false };

        // Everything else that is shown, in this type or in another, cannot be computed.
        private void AddShownContent(IReadOnlyList<FamilyElementFacts> facts)
        {
            foreach (var fact in facts)
            {
                if (!(fact.IsForm || fact.HasGeometry) || FamilyRules.IsNeverShown(fact.ClassName)
                    || fact.DrawnInViewsOnly || fact.PlacesOwnFormsOnly || IsRecomputed(fact)) continue;
                if (fact.CutByOwnStep) _unsupported.Add($"cut of {fact.ElementId}");
                // A void is not drawn by itself.
                else if (!fact.Cutting && (fact.ShownInFine != false || fact.CombinationMember))
                    _unsupported.Add($"{fact.ClassName} {fact.ElementId}");
            }
        }

        private void References(Record record, HashSet<string> references, HashSet<FamilyReferrer> referrers)
        {
            foreach (var (slot, name, value) in record.Values)
            {
                if (value.Kind != WideBlockWalker.CaptureKind.Integer || value.Integer <= 0
                    || name.EndsWith('#') || !references.Contains(value.DeclaringClass + "." + value.Field)) continue;
                string field = value.DeclaringClass + "." + value.Field;
                referrers.Add(new(record.Key, record.ClassName, slot < 0 ? field : record.SlotClass(slot) + "." + field,
                    Referenced(value.Integer)));
            }
        }

        private void Associations(Record record, List<FamilyAssociation> associations)
        {
            long? parameter = null;
            foreach (var (_, name, value) in record.Values)
            {
                if (name == "ParamIdPair.m_famParamId") parameter = value.Integer;
                else if (name == "ParamIdPair.m_elemPropId" && parameter is long family)
                {
                    associations.Add(new(record.Key, value.Integer, ParameterKey(family)));
                    parameter = null;
                }
            }
        }

        private FamilySketchLine Line(Record record, List<FamilySketchJoint> joints)
        {
            var membership = record.Values.FirstOrDefault(item => item.Name == "GroupMembership.m_groupId"
                && record.SlotClass(item.Slot) == "SketchMembership");
            int sketch = membership.Name == null ? 0 : Math.Max(0, Referenced(membership.Value.Integer));
            if (record.Find("CurveElem.m_pCurveDriver", -1) is not { Integer: > 0 } driverPointer)
                return new(record.Key, sketch, false, new double[3], new double[3]);
            int driver = record.Target(driverPointer);

            // For each end of this curve the (curve, end) pairs joined there, listed before the number of the end.
            var pending = new List<(long Element, long End)>();
            long? element = null;
            foreach (var (name, value) in record.In(driver))
            {
                if (name == "EndInfo.m_elemId") element = value.Integer;
                else if (name == "EndInfo.m_joinedEnd" && element is long joined) pending.Add((joined, value.Integer));
                else if (name == "IndexJoinPair.m_index")
                {
                    foreach (var (other, otherEnd) in pending)
                    {
                        int id = Referenced(other);
                        if (id == record.Key && otherEnd == value.Integer) continue;
                        // 0 and 1 are the ends of the other curve; 2 and 3 say that this end lies on it.
                        joints.Add(new(record.Key, (int)value.Integer, id,
                            otherEnd is 2 or 3 ? -1 : (int)otherEnd));
                    }
                    pending.Clear();
                }
            }

            var curve = record.Values.Where(item => item.Name == "CurveDriver.m_pCrv")
                .Select(item => (int?)record.Target(item.Value)).FirstOrDefault();
            if (curve is not int slot || record.SlotClass(slot) != "GLine")
                return new(record.Key, sketch, false, new double[3], new double[3]);
            var (start, end) = Ends(record, slot);
            return new(record.Key, sketch, true, start, end);
        }

        private static (double[] Start, double[] End) Ends(Record record, int slot)
        {
            var origin = record.Vector("GLine.m_origin", slot);
            var direction = record.Vector("GLine.m_dirVec", slot);
            double[] At(double parameter) => [.. Enumerable.Range(0, 3).Select(i => origin[i] + direction[i] * parameter)];
            return (At(record.Real("GCurve.m_endParams@0", slot)), At(record.Real("GCurve.m_endParams@1", slot)));
        }

        private FamilyDimensionRecord Dimension(Record record, Dictionary<int, HashSet<int>> driven)
        {
            bool alignment = record.ClassName == "Alignment";
            long count = record.Integer("Dimension.m_ArrSegInfo#");
            var segments = new List<(long? Parameter, long? Flags, double? Value)>();
            var references = new List<FamilyReference>();
            foreach (var (name, value) in record.In(-1))
            {
                int last = segments.Count - 1;
                if (name == "DimSegInfo.m_pDimSegInfoBase") segments.Add(default);
                else if (name == "DimSegInfo.m_paramId" && last >= 0)
                    segments[last] = segments[last] with { Parameter = segments[last].Parameter ?? value.Integer };
                else if (name == "DimSegInfo.m_flags" && last >= 0)
                    segments[last] = segments[last] with { Flags = segments[last].Flags ?? value.Integer };
                else if (name == "DimSegValue.m_value" && last >= 0)
                    segments[last] = segments[last] with { Value = segments[last].Value ?? value.Real };
                else if (name == "WitnessRefInfo.m_pWitnessRef")
                {
                    int witness = record.Target(value);
                    references.Add(new(Referenced(record.Integer("GeomRef.m_elemId", witness)),
                        (int)record.Integer("GeomRef.m_geomTag", witness),
                        (int)record.Integer("GeomRef.m_subTag", witness)));
                }
            }
            if (count < 0 || count > segments.Count) throw new Unread($"segments of dimension {record.Key}");
            var held = segments.Take((int)count).ToList();
            if (held.Any(s => s.Parameter == null || s.Flags == null || s.Value == null))
                throw new Unread($"segments of dimension {record.Key}");
            var axis = alignment ? record.Vector("Alignment.m_constrDir", -1)
                : record.Vector("GLine.m_dirVec", record.Pointer("LinearConstraint.m_pDimLine"));
            return new(record.Key, alignment, axis, record.Integer("Dimension.m_flags"),
                [.. held.Select(s => s.Flags!.Value)], references, [.. held.Select(s => ParameterKey(s.Parameter!.Value))],
                [.. held.Select(s => s.Value!.Value)], driven.GetValueOrDefault(record.Key) ?? []);
        }

        private static (double[] Origin, double[] Normal) Surface(Record record, int slot)
        {
            if (record.SlotClass(slot) != "Plane") throw new Unread($"surface of {record.ClassName} {record.Key}");
            var x = record.Vector("Plane.m_xVec", slot);
            var y = record.Vector("Plane.m_yVec", slot);
            double[] normal = [x[1] * y[2] - x[2] * y[1], x[2] * y[0] - x[0] * y[2], x[0] * y[1] - x[1] * y[0]];
            return (record.Vector("Plane.m_origin", slot), normal);
        }

        private static FamilyPlaneRecord Plane(Record record)
        {
            var (origin, normal) = Surface(record, record.Pointer("DatumPlane.m_pSurface"));
            return new(record.Key, record.ClassName, record.Find("RefPlaneBase.m_refName", -1)?.Integer ?? 0, origin, normal,
                record.Integer("Element.m_locked") != 0,
                record.Find("RefPlaneBase.m_definesOrigin", -1)?.Integer is not (null or 0));
        }

        private Record Own(int key, string what) =>
            _own.GetValueOrDefault(key) ?? throw new Unread($"{what} {key}");

        private FamilyExtrusionRecord Extrusion(int key, Dictionary<int, FamilySketchLine> lines)
        {
            var record = Own(key, "extrusion");
            if (record.Slots.Where(i => record.Find("ExtrusionHelper.m_sketchId", i) != null).ToArray() is not [var helper])
                throw new Unread($"sketch of {key}");
            var sketch = Own(Referenced(record.Integer("ExtrusionHelper.m_sketchId", helper)), "sketch of extrusion " + key);
            if (!TfClassNames.IsSubclassOf(sketch.ClassName, "Sketch")) throw new Unread($"sketch of {key}");
            var (origin, normal) = Surface(sketch, sketch.Pointer("Sketch.m_pPlane"));

            var offsets = new Dictionary<long, double>();
            double? value = null;
            foreach (var (name, item) in record.In(record.Pointer("Element.m_pParamValueSetDouble")))
            {
                if (name == "ParamValueDouble.m_value") value = item.Real;
                else if (name == "ParamValueDouble.m_paramId" && value is double offset)
                    (offsets[item.Integer], value) = (offset, null);
            }
            if (!offsets.TryGetValue((long)BuiltIns.BuiltInParameter.EXTRUSION_START_PARAM, out double start)
                || !offsets.TryGetValue((long)BuiltIns.BuiltInParameter.EXTRUSION_END_PARAM, out double end))
                throw new Unread($"start and end of {key}");

            var (faces, edges) = History(record);
            var numbers = CurveNumbers(sketch);
            var elementsByNumber = SketchElements(sketch);
            var loops = new List<IReadOnlyList<int>>();
            var profile = new Dictionary<int, FamilyProfileCurve>();
            foreach (int loop in record.Pointers("ElementExtrusionHelper.m_pCurveLoops", helper))
            {
                var tags = new List<int>();
                foreach (int curve in record.Pointers("CurveLoop.m_curves", loop))
                {
                    int tag = (int)record.Integer("GInfo.m_tag", curve);
                    tags.Add(tag);
                    if (!numbers.TryGetValue(tag, out long number) || !elementsByNumber.TryGetValue(number, out int lineId)
                        || !lines.TryGetValue(lineId, out var line)) continue;
                    // A curve that is not straight is refused by what builds the model; its direction does not matter.
                    bool reversed = line.IsStraight && record.SlotClass(curve) == "GLine"
                        && Reversed(Ends(record, curve), line, normal, key);
                    if (!profile.TryAdd(tag, new(lineId, reversed))) throw new Unread($"profile of {key}");
                }
                loops.Add(tags);
            }

            var host = Host(sketch);
            return new(key, sketch.Key, start, end, origin, normal, host, loops, profile, faces, edges,
                Materials(elements[key]));
        }

        private static (Dictionary<int, int[]> Faces, Dictionary<int, int[]> Edges) History(Record record)
        {
            if (record.Slots.Where(i => record.SlotClass(i) == "ExtrusionGStep").ToArray() is not [var step])
                throw new Unread($"history of {record.Key}");
            var faces = new Dictionary<int, List<int>>();
            var edges = new Dictionary<int, List<int>>();
            List<int>? current = null;
            foreach (var (name, value) in record.In(step))
            {
                if (name is "FaceHistEntry.m_id" or "EdgeHistEntry.m_id")
                {
                    var table = name == "FaceHistEntry.m_id" ? faces : edges;
                    if (!table.TryAdd((int)value.Integer, current = [])) throw new Unread($"history of {record.Key}");
                }
                else if (name.StartsWith("FaceHist.m_keys", StringComparison.Ordinal)
                    || name.StartsWith("EdgeHist.m_keys", StringComparison.Ordinal))
                {
                    if (!name.EndsWith('#') && value.Integer != -1) current?.Add((int)value.Integer);
                }
            }
            return (faces.ToDictionary(p => p.Key, p => p.Value.ToArray()),
                edges.ToDictionary(p => p.Key, p => p.Value.ToArray()));
        }

        /// <summary>The number of the sketch element of each profile curve tag, by the step that rebuilds the curves.</summary>
        private static Dictionary<int, long> CurveNumbers(Record sketch)
        {
            var keys = new Dictionary<int, List<long>>();
            foreach (int step in sketch.Slots.Where(i => sketch.SlotClass(i) == "RegenSketchCurvesGStep"))
            {
                List<long>? current = null;
                foreach (var (name, value) in sketch.In(step))
                {
                    if (name == "CurveHistEntry.m_id")
                    {
                        if (!keys.TryGetValue((int)value.Integer, out current)) keys.Add((int)value.Integer, current = []);
                    }
                    else if (name.StartsWith("CurveHist.m_keys@", StringComparison.Ordinal) && value.Integer != -1)
                        current?.Add(value.Integer);
                }
            }
            return keys.Where(p => p.Value is [1, _]).ToDictionary(p => p.Key, p => p.Value[1]);
        }

        private Dictionary<long, int> SketchElements(Record sketch)
        {
            int set = sketch.Pointer("Sketch.m_elemIdsPairSet");
            var found = sketch.In(set).Where(i => i.Name == "ElementIdPlusIndex.m_elementId").Select(i => i.Value.Integer).ToList();
            var numbers = sketch.In(set).Where(i => i.Name == "ElementIdPlusIndex.m_index").Select(i => i.Value.Integer).ToList();
            if (found.Count != numbers.Count || numbers.Distinct().Count() != numbers.Count)
                throw new Unread($"elements of sketch {sketch.Key}");
            return numbers.Zip(found).ToDictionary(p => p.First, p => Referenced(p.Second));
        }

        /// <summary>Whether a profile curve runs from the end of its sketch line to the start; their ends differ only along
        /// the normal of the sketch. The link between them is already recorded.</summary>
        private static bool Reversed((double[] Start, double[] End) curve, FamilySketchLine line, double[] normal,
            int extrusion)
        {
            bool Same(double[] a, double[] b)
            {
                double along = Enumerable.Range(0, 3).Sum(i => (a[i] - b[i]) * normal[i]);
                return Enumerable.Range(0, 3).All(i => Math.Abs(a[i] - b[i] - along * normal[i]) <= 1e-6);
            }
            if (Same(curve.Start, line.Start) && Same(curve.End, line.End)) return false;
            if (Same(curve.Start, line.End) && Same(curve.End, line.Start)) return true;
            throw new Unread($"profile curve of {extrusion} off its line {line.Id}");
        }

        /// <summary>What the sketch plane of a sketch follows; null when it follows nothing.</summary>
        private FamilyReference? Host(Record sketch)
        {
            var plane = Own(Referenced(sketch.Integer("Sketch.m_sketchPlaneId")), "sketch plane of sketch " + sketch.Key);
            int reference = plane.Pointer("SketchPlane.m_oPlaneRef");
            switch (plane.SlotClass(reference))
            {
                case "DummyPlaneRef" when plane.Integer("GeomRef.m_elemId", reference) <= 0:
                    return null;
                case "OnDatumPlaneRef":
                    return new(Referenced(plane.Integer("OneElementMovablePlaneRef.m_datumPlaneId", reference)), -1, -1);
                case "GeomOnPlaneRef":
                    return new(Referenced(plane.Integer("GeomRef.m_elemId", reference)),
                        (int)plane.Integer("GeomRef.m_geomTag", reference),
                        (int)plane.Integer("GeomRef.m_subTag", reference));
                default:
                    throw new Unread($"{plane.SlotClass(reference)} of sketch plane {plane.Key}");
            }
        }

        private static Dictionary<int, int> Materials(Element element)
        {
            var materials = new Dictionary<int, int>();
            foreach (var face in FamilyRecordReader.Body(element)?.Faces ?? [])
                if (face.GInfoFlags != null && face.RenderStyleId is int material
                    && !materials.TryAdd(face.GInfoTag, material) && materials[face.GInfoTag] != material)
                    throw new Unread($"materials of {element.Id}");
            return materials;
        }
    }
}
