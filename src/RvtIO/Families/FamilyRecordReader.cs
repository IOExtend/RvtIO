using System.Buffers.Binary;
using OpenMcdf;
using RvtIO.BuiltIns;
using RvtIO.Lookup;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Writing;

namespace RvtIO.Families;

/// <summary>Reads the <see cref="FamilyData"/> of a family document from the records of its elements and the model read from
/// it.</summary>
internal static class FamilyRecordReader
{
    internal sealed record ElementRecord(string ClassName, bool IsForm, bool IsCombination, bool Exact, long? FamilyId,
        bool Cutting, long? VisibilityFlags, bool VisibilityDriven, long? GroupId, bool IsMember, bool MemberShownAlways,
        bool CutByOwnStep, long[] Members);

    /// <summary>The facts of the elements of the family <paramref name="ownerId"/> (its id in the file).
    /// <paramref name="currentCopies"/> names the partition of the current record of every element that several partitions hold.
    /// <paramref name="block"/> is the block of the partitions that holds the records: 0 for the family of the file, another for
    /// the document of a family loaded into it.
    /// A file whose records cannot be read gives facts without settings, which leaves the shape incomplete and says so.</summary>
    internal static FamilyData Read(RootStorage root, RevitFileInfo info, ElementIdMap? ids, long ownerId,
        IReadOnlyDictionary<ulong, int>? currentCopies, int block = 0)
    {
        var elements = new Dictionary<int, Element>();
        foreach (var element in info.Elements)
            if (!element.IsBlockOnly && !(info.ElemTableIsExact && element.IsDiscovered && block == 0))
                elements.TryAdd(element.Id, element);

        var records = new Dictionary<int, ElementRecord?>();
        bool recordsRead = true;
        try { ReadRecords(root, elements, ids, currentCopies, records, block); }
        // What was read before the failure stands; every other element is reported as unrecognised below.
        catch (Exception ex) when (ex is RvtWriteRefusedException || MalformedInput.Is(ex)) { recordsRead = false; }

        var own = records.Where(pair => pair.Value is { Exact: true } record && record.FamilyId == ownerId)
            .ToDictionary(pair => pair.Key, pair => pair.Value!);
        var memberships = Memberships(own, ids);
        var membersOf = memberships.ToLookup(pair => pair.Value, pair => pair.Key);

        var facts = new List<FamilyElementFacts>();
        foreach (var element in elements.Values)
        {
            // An element belongs to the document of a block when that block holds its record; the others are the documents of
            // other families. When the records could not be read, nothing says which they are, and all stay to be reported.
            if (block != 0 && recordsRead && !records.ContainsKey(element.Id)) continue;
            bool hasGeometry = HasGeometry(element);
            if (own.TryGetValue(element.Id, out var record))
            {
                var (shown, hidden) = record.IsCombination
                    ? Combined(element.Id, own, membersOf, elements, [])
                    : Settings(element, record);
                bool combined = memberships.ContainsKey(element.Id);
                // A member whose combination was not read would be left out without the shape that replaces it.
                if (record.IsMember && !combined) shown = null;
                // A combination that lists a member this file has no element for joins more than its members say.
                if (record.IsCombination && record.Members.Any(id => Key(ids, id) is null)) shown = null;
                facts.Add(new(element.Id, record.ClassName, record.IsForm, hasGeometry, record.Cutting, shown, hidden,
                    combined, combined && record.MemberShownAlways, record.CutByOwnStep,
                    FamilyRules.IsDrawnInViewsOnly(record.ClassName, element.Category),
                    FamilyRules.PlacesOnlyForms(element.Id, Body(element),
                        id => own.TryGetValue(id, out var placed) && placed.IsForm),
                    record.IsCombination ? membersOf[element.Id].ToArray() : null));
                continue;
            }
            // The content of a nested family names that family: it is not content of this one.
            var other = records.GetValueOrDefault(element.Id);
            if (other != null ? other.FamilyId is > 0 && other.FamilyId != ownerId
                : element.SerializedFamilyId is > 0 && element.SerializedFamilyId != ownerId) continue;
            // Its record was not read exactly: reported when it has geometry or is a form that names this family.
            string className = other?.ClassName ?? element.RootClassName ?? "?";
            bool form = other?.IsForm ?? FamilyRules.FormClasses.Any(name => TfClassNames.IsSubclassOf(className, name));
            if (hasGeometry || form && (other != null || element.SerializedFamilyId == ownerId))
                facts.Add(new(element.Id, className, form, hasGeometry, false, null, null,
                    DrawnInViewsOnly: FamilyRules.IsDrawnInViewsOnly(className, element.Category)));
        }
        var (types, typesError) = ReadTypes(root, ownerId, ids, currentCopies, block);
        var relations = types is { Types.Count: > 0 }
            ? FamilyRelationReader.Read(root, elements, ids, ownerId, currentCopies, facts, block) : null;
        var (nested, nestedError) = block == 0 && relations?.Instances?.Any(instance => instance.Shown) == true
            ? ReadNested(root, info, ids, ownerId, currentCopies, relations) : (null, null);
        return new FamilyData
        {
            Elements = facts, Types = types, TypesError = typesError, Records = relations, Nested = nested, NestedError = nestedError,
        };
    }

    /// <summary>The documents of the families that the shown instances of the family are of, read as families themselves; or why
    /// one of them cannot be. A family loaded into a nested one is not read: it is refused when the nested one is computed.</summary>
    private static (IReadOnlyList<NestedFamilyData>? Nested, string? Error) ReadNested(RootStorage root, RevitFileInfo info,
        ElementIdMap? ids, long ownerId, IReadOnlyDictionary<ulong, int>? currentCopies, FamilyRecords relations)
    {
        var symbols = (relations.Symbols ?? []).ToDictionary(symbol => symbol.Id);
        var wanted = new SortedSet<long>();
        foreach (var instance in relations.Instances!.Where(instance => instance.Shown))
            foreach (int id in new[] { instance.SymbolId, instance.MasterSymbolId }.Distinct())
            {
                if (!symbols.TryGetValue(id, out var symbol)) return (null, $"symbol {id} of the instance {instance.Id} is not read");
                wanted.Add(symbol.FamilyId);
            }
        var (loaded, error) = NestedFamilies.Read(root, currentCopies, ownerId);
        if (error != null) return (null, "the families loaded into the family are not read: " + error);

        var nested = new List<NestedFamilyData>();
        foreach (long family in wanted)
        {
            var links = loaded.Where(link => link.HostFamilyId == family).ToList();
            if (links.Count != 1) return (null, $"the family {family} has no document of its own in the file");
            var link = links[0];
            var data = Read(root, info, ids, link.OwnerId, currentCopies, link.Block);
            var (formulas, formulaError) = FamilyFormulas.Read(root, link.OwnerId, ids, currentCopies, link.Block);
            if (formulas == null) return (null, $"the formulas of the family {family} are not read: {formulaError}");
            nested.Add(new(link, data, formulas));
        }
        return (nested, null);
    }

    /// <summary>The record of a family walked, and the records of the parameter definitions of the document (null for an element
    /// with copies that differ).</summary>
    internal sealed record FamilyRecordWalk(WideBlockWalker Walker, WideBlockWalker.Walk Family, Dictionary<long, byte[]?> Bodies);

    /// <summary>The record of the family <paramref name="ownerId"/> in the partitions of <paramref name="block"/>. Throws
    /// <see cref="RvtWriteRefusedException"/> for a record that is not found, has copies that differ or is not read exactly.</summary>
    internal static FamilyRecordWalk WalkFamilyRecord(RootStorage root, long ownerId,
        IReadOnlyDictionary<ulong, int>? currentCopies, int block, Func<SchemaClass, SchemaField, string?> captureKey)
    {
        if (TfSchemaReader.Read(root) is not { } schema)
            throw ParameterWriter.Unverified("The family schema could not be read exactly.");
        var formats = new FormatsSchema(schema);
        if (PartitionFraming.TagsOf(formats) is not { } tags || ElemTableLayout.IdWidth(formats) is not int idWidth)
            throw ParameterWriter.Unverified("The partition layout of the family could not be read.");
        var walker = new WideBlockWalker(schema, captureKey, ["ForgeTypeId", "FormatOptions", "AUnits"]);
        walker.UseEntitySchemas(EntitySchemaReader.Read(root, schema));

        // The family record and the records of the parameter definitions; null for an element with copies that differ.
        var bodies = new Dictionary<long, byte[]?>();
        ParameterWriter.ScanPartitions(root, tags, idWidth, (partition, record) =>
        {
            if (currentCopies != null && currentCopies.TryGetValue(record.Owner, out int current) && current != partition) return;
            if (record.Channel != 102 || record.Body.Length < 2 || record.Owner > long.MaxValue) return;
            long owner = (long)record.Owner;
            int cls = BinaryPrimitives.ReadUInt16LittleEndian(record.Body.Span);
            // A shared parameter is defined once in the first block, for the family of the file and for every family loaded into it.
            bool shared = block != 0 && record.Block == 0 && walker.IsA(cls, "ParamElemExternal");
            if (record.Block != block && !shared) return;
            if (owner != ownerId && !walker.IsA(cls, "ParamElem")) return;
            byte[] data = record.Body.ToArray();
            if (!bodies.TryAdd(owner, data) && bodies[owner] is { } first && !data.AsSpan().SequenceEqual(first))
                bodies[owner] = null;
        }, new ParameterWriter.Pending());

        if (bodies.GetValueOrDefault(ownerId) is not { } body)
            throw ParameterWriter.Unverified("The record of the family was not found or has copies that differ.");
        int familyClass = BinaryPrimitives.ReadUInt16LittleEndian(body);
        var family = walker.Run(body, 0, body.Length, familyClass);
        if (walker.Class(familyClass)?.Name != "Family" || UserParameterWriter.Integer(family, "m_id") != ownerId)
            throw ParameterWriter.Unverified("The record of the family could not be read exactly.");
        return new(walker, family, bodies);
    }

    /// <summary>The types of the family <paramref name="ownerId"/> from its record, with their parameters. A family that stores
    /// no types gives neither types nor a reason; a table that is not read exactly gives no types and the reason.</summary>
    internal static (RvtFamilyTypes? Types, string? Error) ReadTypes(RootStorage root, long ownerId, ElementIdMap? ids,
        IReadOnlyDictionary<ulong, int>? currentCopies, int block = 0)
    {
        try
        {
            var (walker, family, bodies) = WalkFamilyRecord(root, ownerId, currentCopies, block, StandaloneFamilyParameterWriter.CaptureKey);

            var (stored, saved) = FamilyTypeTable.Read(walker, family);
            if (stored.Length == 0) return (null, null);
            var definitions = new Dictionary<long, TypeParameter>();
            var types = stored.Select(type =>
            {
                if (type.Values.Rows.Select(row => row.Id).Distinct().Count() != type.Values.Rows.Length)
                    throw ParameterWriter.Unverified($"The family type \"{type.Name}\" stores a parameter twice.");
                return new RvtFamilyType(type.Name, type.Values.Rows.Select(row =>
                {
                    if (!definitions.TryGetValue(row.Id, out var definition))
                        definitions.Add(row.Id, definition = Describe(walker, bodies, ids, row.Id));
                    return ToParameter(definition, row, ids);
                }).ToArray());
            }).ToArray();
            return (new RvtFamilyTypes(saved, types), null);
        }
        catch (Exception ex) when (ex is RvtWriteRefusedException || MalformedInput.Is(ex))
        {
            return (null, ex.Message);
        }
    }

    /// <summary>The kind of value a parameter of the document holds (none when its definition is not read exactly).</summary>
    internal static StorageType StorageOf(WideBlockWalker walker, Dictionary<long, byte[]?> bodies, ElementIdMap? ids, long id) =>
        Describe(walker, bodies, ids, id).Storage;

    /// <summary>What every type says alike about one parameter.</summary>
    private sealed record TypeParameter(int Key, Definition Definition, StorageType Storage, Parameter.Metadata? Units);

    /// <summary>A parameter of the family is described by its definition record; one that is not read exactly keeps only its
    /// id. A built-in parameter has a kind of value only when that kind is established.</summary>
    private static TypeParameter Describe(WideBlockWalker walker, Dictionary<long, byte[]?> bodies, ElementIdMap? ids, long id)
    {
        if (id < 0)
        {
            if (id < int.MinValue) throw ParameterWriter.Unverified($"A family type refers to the unknown parameter {id}.");
            string? builtIn = BipNames.Lookup.GetValueOrDefault((int)id);
            var storage = (BuiltInParameter)(int)id is BuiltInParameter.FAMILY_WIDTH_PARAM or BuiltInParameter.FAMILY_HEIGHT_PARAM
                ? StorageType.Double : StandaloneFamilyParameterWriter.VerifiedStorage(id) ?? StorageType.None;
            return new((int)id, new Definition { Id = (int)id, Name = builtIn, BuiltInParameter = builtIn }, storage,
                storage == StorageType.Double ? RvtFileReader.DisplayUnits(null, builtIn) : null);
        }

        int key = Key(ids, id) ?? throw ParameterWriter.Unverified($"A family type refers to parameter {id}, which has no element key.");
        var unknown = new TypeParameter(key, new Definition { Id = key }, StorageType.None, null);
        if (bodies.GetValueOrDefault(id) is not { Length: >= 2 } data) return unknown;
        var walk = walker.Run(data, 0, data.Length, BinaryPrimitives.ReadUInt16LittleEndian(data));
        if (!walk.Exact || UserParameterWriter.Integer(walk, "m_id") != id
            || UserParameterWriter.Integer(walk, "ParamElem.m_pParamDef") is not long tag
            || walk.Queue.Select((cls, index) => (cls, index)).Where(p => p.cls == tag).ToArray() is not [{ index: var slot }]
            || UserParameterWriter.Integer(walk, "ParamDef.m_paramElemId", slot) != id
            || walk.Captures.Where(c => c.QueueIndex == slot && c.Key == "ParamDef.m_caption").ToArray() is not [{ Text: { } caption }])
            return unknown;

        var specField = walk.Captures.FirstOrDefault(c => c.QueueIndex == slot && c.Key == "ParamDefValue.m_specTypeId");
        string? spec = specField.Text is { Length: > 0 } text ? text
            // Releases before the spec ids number the quantity.
            : ParameterMeasurement.Spec(walk, slot) switch
            {
                UnitType.UT_Length => "autodesk.spec.aec:length",
                UnitType.UT_Area => "autodesk.spec.aec:area",
                UnitType.UT_Volume => "autodesk.spec.aec:volume",
                UnitType.UT_Angle => "autodesk.spec.aec:angle",
                UnitType.UT_Number => "autodesk.spec.aec:number",
                _ => null,
            };
        var kind = TfClassNames.TryIdOf(walker.Class((int)tag)?.Name ?? "", out int definitionClass)
            ? UserParameterDefinition.StorageOf(definitionClass, spec != null || LegacyQuantity(walk, slot))
            : StorageType.None;
        return new(key, new Definition { Id = key, Name = caption }, kind,
            kind == StorageType.Double && spec != null ? RvtFileReader.DisplayUnits(spec, null) : null);
    }

    private static bool LegacyQuantity(WideBlockWalker.Walk walk, int slot) =>
        walk.Captures.Any(c => c.QueueIndex == slot && c.Key == "ParamDefValue.m_unitType");

    private static Parameter ToParameter(TypeParameter parameter, LoadedFamilyParameterWriter.NamedValue row, ElementIdMap? ids)
    {
        var result = new Parameter(parameter.Definition) { Id = parameter.Key, StorageType = parameter.Storage };
        switch (parameter.Storage)
        {
            case StorageType.String: result.Value = row.Value(StorageType.String).Text; break;
            case StorageType.Double: result.Value = Parameter.BoxParsedValue(row.Value(StorageType.Double).Real); break;
            case StorageType.Integer: result.Value = Parameter.BoxParsedValue(checked((int)row.Value(StorageType.Integer).Integer)); break;
            case StorageType.ElementId:
                long source = row.Value(StorageType.ElementId).Integer;
                int? reference = source <= 0 ? source >= int.MinValue ? (int)source : null : Key(ids, source);
                result.Value = reference;
                if (reference != source) result.NativeElementId = source;
                break;
        }
        if (parameter.Units is { } units) result.SetDisplayUnits(units);
        return result;
    }

    /// <summary>The combination of every member, by the lists of the combinations and by the records of the members.</summary>
    private static Dictionary<int, int> Memberships(Dictionary<int, ElementRecord> own, ElementIdMap? ids)
    {
        var memberships = new Dictionary<int, int>();
        foreach (var (key, record) in own)
        {
            foreach (long id in record.Members)
                if (Key(ids, id) is int member) memberships.TryAdd(member, key);
            if (record.IsMember && record.GroupId is long group && Key(ids, group) is int combination
                && own.TryGetValue(combination, out var holder) && holder.IsCombination)
                memberships.TryAdd(key, combination);
        }
        return memberships;
    }

    private const int MaxCombinationDepth = 64;

    /// <summary>A combination has no settings of its own: it shows the forms it combines. What Revit shows of it is
    /// established only when every solid member is shown.</summary>
    internal static (bool? Shown, bool? Hidden) Combined(int key, Dictionary<int, ElementRecord> own,
        ILookup<int, int> membersOf, Dictionary<int, Element> elements, HashSet<int> visited, int depth = 0)
    {
        // A family nests a few levels of combinations; a file with more is not established, rather than followed to the end.
        if (depth > MaxCombinationDepth || !visited.Add(key)) return (null, null);
        foreach (int member in membersOf[key])
        {
            if (!own.TryGetValue(member, out var record)) return (null, null);
            if (record.Cutting) continue;
            var settings = record.IsCombination ? Combined(member, own, membersOf, elements, visited, depth + 1)
                : Settings(elements[member], record);
            if (settings != (true, false)) return (null, null);
        }
        return (true, false);
    }

    private static (bool? Shown, bool? Hidden) Settings(Element element, ElementRecord record)
    {
        object? visible = element.Parameters.FirstOrDefault(p => p.Id == (int)BuiltInParameter.IS_VISIBLE_PARAM)?.Value;
        if (record.VisibilityFlags is not long flags || visible is not (0 or 1)) return (null, null);
        bool checkedOff = visible is 0;
        return ((flags & FamilyRules.ShownInFineFlag) != 0 && (record.VisibilityDriven || !checkedOff),
            record.VisibilityDriven && checkedOff);
    }

    internal static GeometryData? Body(Element element) => element.SerializedComputedSymbolGeometry ?? element.Geometry;

    private static bool HasGeometry(Element element) =>
        Body(element) is { } body
        && ((body.FacesOnDemand?.Count ?? body.Faces.Count) > 0 || body.ExactMappedInstances is { Count: > 0 });

    private static int? Key(ElementIdMap? ids, long id) =>
        ids != null ? ids.TryGetKey(id, out int key) ? key : null
        : id is > 0 and <= int.MaxValue ? (int)id : null;

    /// <summary>The records of the elements, by element key; null for an element with more than one record.</summary>
    private static void ReadRecords(RootStorage root, Dictionary<int, Element> elements, ElementIdMap? ids,
        IReadOnlyDictionary<ulong, int>? currentCopies, Dictionary<int, ElementRecord?> records, int block)
    {
        if (TfSchemaReader.Read(root) is not { } schema) return;
        var formats = new FormatsSchema(schema);
        if (PartitionFraming.TagsOf(formats) is not { } tags || ElemTableLayout.IdWidth(formats) is not int idWidth) return;
        var walker = new WideBlockWalker(schema, CaptureKey, []);
        walker.UseEntitySchemas(EntitySchemaReader.Read(root, schema));
        var bodies = new Dictionary<int, byte[]>();
        ParameterWriter.ScanPartitions(root, tags, idWidth, (partition, record) =>
        {
            if (currentCopies != null && currentCopies.TryGetValue(record.Owner, out int current) && current != partition) return;
            if (record.Block != block || record.Channel != 102 || record.Body.Length < 2 || record.Owner > long.MaxValue
                || Key(ids, (long)record.Owner) is not int key || !elements.TryGetValue(key, out var element)) return;
            int cls = BinaryPrimitives.ReadUInt16LittleEndian(record.Body.Span);
            bool form = FamilyRules.FormClasses.Any(name => walker.IsA(cls, name));
            if (!form && !HasGeometry(element)) return;
            byte[] data = record.Body.ToArray();
            // Equal copies are interchangeable; copies that differ leave the element unrecognised.
            if (!bodies.TryAdd(key, data))
            {
                if (!data.AsSpan().SequenceEqual(bodies[key])) records[key] = null;
                return;
            }
            var walk = walker.Run(data, 0, data.Length, cls);
            long? Value(string name) => walk.Captures.Where(c => c.Key == name).Select(c => (long?)c.Integer).FirstOrDefault();
            records.Add(key, new(walker.Class(cls)?.Name ?? "?", form, walker.IsA(cls, "GeomCombination"), walk.Exact,
                Value("Element.m_famId"), Value("GenSweep.m_cutting") is not (null or 0),
                Value("FamElemVisibility.m_flags"),
                walk.Captures.Any(c => c.Key == "ParamIdPair.m_elemPropId" && c.Integer == (int)BuiltInParameter.IS_VISIBLE_PARAM),
                Value("GroupMembership.m_groupId"), Value("GeomCombinationMembership.m_alwaysVisible") != null,
                Value("GeomCombinationMembership.m_alwaysVisible") is not (null or 0),
                walk.Captures.Any(c => c.Key is "GeomStepList.m_bRepCutOutGList#" or "GeomStepList.m_bRepPostCutOutGList#"
                    && c.Integer > 0),
                walk.Captures.Where(c => c.Key == "AddGeomToCombinationGStep.m_memberId").Select(c => c.Integer).ToArray()));
        }, new ParameterWriter.Pending());
    }

    private static string? CaptureKey(SchemaClass declaring, SchemaField field) => (declaring.Name, field.Name) switch
    {
        ("Element", "m_famId") or ("GenSweep", "m_cutting") or ("FamElemVisibility", "m_flags") or
        ("ParamIdPair", "m_elemPropId") or ("GroupMembership", "m_groupId") or
        ("GeomCombinationMembership", "m_alwaysVisible") or ("AddGeomToCombinationGStep", "m_memberId") or
        ("GeomStepList", "m_bRepCutOutGList" or "m_bRepPostCutOutGList") => declaring.Name + "." + field.Name,
        _ => null,
    };
}
