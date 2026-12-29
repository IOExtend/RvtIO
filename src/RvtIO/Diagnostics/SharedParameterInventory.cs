using System.Buffers.Binary;
using System.Globalization;
using OpenMcdf;
using RvtIO.BuiltIns;
using RvtIO.Parsing;
using RvtIO.Writing;

namespace RvtIO.Diagnostics;

internal static class SharedParameterInventory
{
    internal sealed record Definition(long ElementId, Guid Guid, string Name, string? Description,
        string? DataType, long? DataCategory, string DefinitionClass, string? SpecTypeId);

    internal sealed record Issue(long ElementId, string Code);

    internal sealed record Result(IReadOnlyList<Definition> Definitions, IReadOnlyList<Issue> Issues);

    private static readonly Dictionary<string, UnitType> EngineeringSpecs = new(StringComparer.Ordinal)
    {
        ["autodesk.spec.aec.electrical:apparentPower"] = UnitType.UT_Electrical_Apparent_Power,
        ["autodesk.spec.aec.electrical:current"] = UnitType.UT_Electrical_Current,
        ["autodesk.spec.aec.electrical:potential"] = UnitType.UT_Electrical_Potential,
        ["autodesk.spec.aec.electrical:power"] = UnitType.UT_Electrical_Power,
        ["autodesk.spec.aec.electrical:wattage"] = UnitType.UT_Electrical_Wattage,
        ["autodesk.spec.aec.hvac:pressure"] = UnitType.UT_HVAC_Pressure,
        ["autodesk.spec.aec.piping:flow"] = UnitType.UT_Piping_Flow,
        ["autodesk.spec.aec.piping:pipeSize"] = UnitType.UT_PipeSize,
        ["autodesk.spec.aec.piping:pressure"] = UnitType.UT_Piping_Pressure,
        ["autodesk.spec.aec.structural:moment"] = UnitType.UT_Moment,
        ["autodesk.spec.aec.structural:reinforcementLength"] = UnitType.UT_Reinforcement_Length,
    };

    internal static Result Read(string path)
    {
        RvtContainerCheck.Verify(path);
        using var root = RootStorage.OpenRead(path);
        var document = TfSchemaReader.Read(root) ?? throw Unreadable("Formats/Latest could not be read.");
        var schema = new FormatsSchema(document);
        if (schema.IdOf("ParamElemExternal") is null)
            throw Unreadable("The class table has no shared parameter definition class.");
        var census = RecordRouting.Begin(schema, out string? failure)
            ?? throw Unreadable($"The partition layout could not be identified ({failure}).");
        if (PagedGzipStream.Read(root, "Global", "ElemTable") is not { } table
            || ElemTableLayout.TryParse(table, schema) is not { } elements)
            throw Unreadable("Global/ElemTable could not be read.");
        if (!root.TryOpenStorage("Partitions", out var partitions))
            throw Unreadable("The file has no Partitions storage.");
        var streams = partitions.EnumerateEntries()
            .Where(e => e.Type == EntryType.Stream && int.TryParse(e.Name, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            .OrderBy(e => int.Parse(e.Name, CultureInfo.InvariantCulture)).ToArray();
        if (streams.Length == 0)
            throw Unreadable("The file has no numbered partition streams.");

        var active = elements.Select(row => row.Id).ToHashSet();
        var walker = new WideBlockWalker(document, CaptureKey, ["ForgeTypeId"]);
        walker.UseEntitySchemas(EntitySchemaReader.Read(root, document));
        var candidates = new Dictionary<long, List<(int Partition, Definition? Definition)>>();
        foreach (var entry in streams)
        {
            int number = int.Parse(entry.Name, CultureInfo.InvariantCulture);
            if (entry.Length > Array.MaxLength)
                throw new RvtLimitException(new($"Partitions/{entry.Name}", "array-length", entry.Length, false,
                    $"Partition {entry.Name} exceeds the maximum array length."));
            using var stream = partitions.OpenStream(entry.Name);
            var raw = new byte[entry.Length];
            stream.ReadExactly(raw);

            void Visit(PartitionFraming.Record record)
            {
                if (record.Block != 0 || record.Channel != 102 || record.Owner > long.MaxValue
                    || record.Body.Length < sizeof(ushort) || !active.Contains((long)record.Owner))
                    return;
                int classId = BinaryPrimitives.ReadUInt16LittleEndian(record.Body.Span);
                if (!walker.IsA(classId, "ParamElemExternal"))
                    return;
                long id = (long)record.Owner;
                if (!candidates.TryGetValue(id, out var copies))
                    candidates[id] = copies = [];
                copies.Add((number, ReadDefinition(walker, id, classId, record.Body.ToArray())));
            }

            bool exact = streams.Length == 1
                ? PartitionFraming.Walk(raw, census.Tags, census.IdWidth, Visit, out failure, out _)
                : RecordRouting.Collect(census, number, raw, out failure, Visit);
            if (!exact)
                throw Unreadable($"Partition {entry.Name} could not be read ({failure}).");
        }

        var current = new Dictionary<ulong, int>();
        if (streams.Length > 1 && candidates.Keys.Any(id => census.Holders[(ulong)id].Count > 1) &&
            PagedGzipStream.Read(root, "Global", "DocumentIncrementTable") is { } increments &&
            DocumentIncrementTable.TryParse(increments, schema, out _) is { } routes)
            current = RecordRouting.Current(census, elements, routes);

        var definitions = new List<Definition>();
        var issues = new List<Issue>();
        foreach (var (id, copies) in candidates.OrderBy(pair => pair.Key))
        {
            bool missingCopy = false;
            if (current.TryGetValue((ulong)id, out int number))
                copies.RemoveAll(copy => copy.Partition != number);
            else if (census.Holders.TryGetValue((ulong)id, out var holders))
                missingCopy = holders.Any(holder => copies.All(copy => copy.Partition != holder.Partition));
            if (copies.Count == 0) continue;
            if (missingCopy || copies.Any(copy => copy.Definition != copies[0].Definition))
            {
                issues.Add(new(id, "ambiguous-record"));
                continue;
            }
            if (copies[0].Definition is { } definition)
                definitions.Add(definition);
            else
                issues.Add(new(id, "unreadable-definition"));
        }
        return new(definitions, issues);
    }

    private static RvtInputException Unreadable(string message) => new("truncated-or-damaged", message);

    internal static string? CaptureKey(SchemaClass declaring, SchemaField field) => (declaring.Name, field.Name) switch
    {
        ("Element", "m_id") or
        ("ParamElem", "m_pParamDef" or "m_description") or
        ("ParamElemExternal", "m_externalParamKey") or
        ("ParamDef", "m_caption" or "m_paramElemId") or
        ("ParamDefValue", "m_unitType" or "m_specTypeId") or
        ("ParamDefFamType", "m_categoryId") => declaring.Name + "." + field.Name,
        _ => null,
    };

    /// <param name="allowEmptyGuid">Some models hold a definition whose external key is the empty GUID; no swap can name it.</param>
    internal static Definition? ReadDefinition(WideBlockWalker walker, long id, int classId, byte[] body, bool allowEmptyGuid = false)
    {
        var walked = walker.Run(body, 0, body.Length, classId);
        if (!walked.Exact || walked.EmptyEntityAt >= 0 && !walker.ReadsEntities ||
            Capture(walked, "Element.m_id")?.Integer != id ||
            Capture(walked, "ParamElemExternal.m_externalParamKey")?.Text is not string key ||
            !Guid.TryParseExact(key, "D", out Guid guid) || guid == Guid.Empty && !allowEmptyGuid ||
            Capture(walked, "ParamElem.m_pParamDef") is not { Integer: > 0, QueuePosition: >= 0 } pointer ||
            pointer.QueuePosition >= walked.Queue.Count)
            return null;
        int slot = pointer.QueuePosition;
        int defClass = walked.Queue[slot];
        if (!walker.IsA(defClass, "ParamDef") ||
            Capture(walked, "ParamDef.m_paramElemId", slot)?.Integer != id ||
            Capture(walked, "ParamDef.m_caption", slot)?.Text is not { Length: > 0 } name)
            return null;

        string className = walker.Class(defClass)!.Name;
        string? spec = Capture(walked, "ParamDefValue.m_specTypeId", slot)?.Text;
        string? dataType = className switch
        {
            "ParamDefString" => "TEXT",
            "ParamDefTextBrowseEdit" => "MULTILINETEXT",
            "ParamDefURL" => "URL",
            "ParamDefYesNo" or "RbsParamDefBool" => "YESNO",
            "ParamDefInt" => "INTEGER",
            "ParamDefNoOfPoles" => "NOOFPOLES",
            "ParamDefMaterialBrowse" => "MATERIAL",
            "ParamDefImageSymbolBrowseEdit" => "IMAGE",
            "ParamDefFixtureUnit" => "FIXTUREUNIT",
            "ElectricalLoadClassificationParamDef" => "LOADCLASSIFICATION",
            "ParamDefFamType" or "ParamDefFamTypeFamParm" => "FAMILYTYPE",
            "ParamDefValue" => MeasuredDataType(walked, slot, spec),
            _ => null,
        };
        long? category = Capture(walked, "ParamDefFamType.m_categoryId", slot)?.Integer;
        return new(id, guid, name, Capture(walked, "ParamElem.m_description")?.Text,
            dataType, category is < 0 ? category : null, className, spec);
    }

    private static string? MeasuredDataType(WideBlockWalker.Walk walked, int slot, string? spec)
    {
        UnitType? unit = ParameterMeasurement.Spec(walked, slot, includeCurrency: true, includeAdditional: true);
        if (unit == null && spec != null && EngineeringSpecs.TryGetValue(UnitSchemaEvaluator.DisplayNameKey(spec), out var engineering))
            unit = engineering;
        if (unit == null && Capture(walked, "ParamDefValue.m_unitType", slot) is { Integer: >= 0 and <= int.MaxValue } legacy &&
            EngineeringSpecs.ContainsValue((UnitType)legacy.Integer))
            unit = (UnitType)legacy.Integer;

        return unit switch
        {
            UnitType.UT_Speed => "SPEED",
            UnitType.UT_TimeInterval => "TIMEINTERVAL",
            UnitType known when known.TryGetParameterType(out var parameter) => parameter.ToSharedDataType(),
            _ => null,
        };
    }

    private static WideBlockWalker.Capture? Capture(WideBlockWalker.Walk walked, string key, int slot = -1) =>
        walked.Captures.Where(c => c.Key == key && (slot < 0 ? c.AtRoot : c.QueueIndex == slot)).ToArray()
            is [var value] ? value : null;
}
