using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using RvtIO.Parsing;

namespace RvtIO.Writing;

/// <summary>Copies contextual analytical data omitted from a legacy RVT into its downgrade report.</summary>
internal static class DowngradeAnalytics
{
    internal sealed record Curve(string Class, IReadOnlyDictionary<string, object[]> Fields);
    internal sealed record Element(
        ulong ElementId,
        string Class,
        IReadOnlyList<long> PhysicalElementIds,
        IReadOnlyList<long> AnalyticalHostIds,
        IReadOnlyList<Curve> Curves,
        IReadOnlyList<IReadOnlyList<Curve>> Contours,
        double[]? PointFeet,
        IReadOnlyDictionary<string, object[]> Fields,
        IReadOnlyDictionary<int, byte[]> SourceRecords,
        IReadOnlyDictionary<int, byte[]>? DependentInstanceRecords,
        string? DecodeError);

    internal static IReadOnlyList<Element> Read(
        SchemaDocument schema, byte[]? latest, int width, PartitionFraming.Tags tags,
        IEnumerable<(string Path, Func<Stream> Open)> partitions, IReadOnlySet<ulong> omitted,
        IReadOnlyDictionary<Guid, SchemaField[]?>? entitySchemas)
    {
        var records = new Dictionary<ulong, Dictionary<int, byte[]>>();
        foreach (var (_, open) in partitions.OrderBy(p => int.Parse(p.Path.AsSpan("Partitions/".Length), CultureInfo.InvariantCulture)))
        {
            using var partition = open();
            bool success = PartitionFraming.WalkStream(partition, tags, width, record =>
            {
                if (record.Block != 0 || !omitted.Contains(record.Owner)) return;
                if (!records.TryGetValue(record.Owner, out var owner))
                    records[record.Owner] = owner = new();
                owner[record.Channel] = record.Body.ToArray();
            }, out var error, out _);
            if (!success) throw new InvalidDataException($"Cannot read omitted analytical records: {error}.");
        }

        var associations = latest is null ? [] : ReadAssociations(schema, latest, entitySchemas);
        var walker = new WideBlockWalker(schema,
            (cls, field) => WideBlockWalker.AllItemsKeyPrefix + cls.Name + "." + field.Name, []);
        if (entitySchemas is not null) walker.UseEntitySchemas(entitySchemas);
        var analysis = new List<Element>();
        foreach (var (owner, source) in records.OrderBy(pair => pair.Key))
        {
            if (!source.TryGetValue(102, out var body) || body.Length < sizeof(ushort)) continue;
            ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(body);
            var cls = walker.Class(tag);
            if (cls is null || !walker.IsA(tag, "AnalyticalElement") && !walker.IsA(tag, "LoadBCBase")) continue;
            walker.StepBudget = 16L * body.Length + 65536;
            var walk = walker.Run(body, 0, body.Length, tag);
            var captures = walk.Exact ? walk.Captures : [];
            long[] hosts = captures.Any(c => c is { DeclaringClass: "ForeignElemRef", Field: "m_id", Integer: not -1 })
                ? []
                : captures.Where(c => c is { DeclaringClass: "ElemPick", Field: "m_elemId", Integer: > 0 })
                    .Select(c => c.Integer).Distinct().ToArray();
            var physical = hosts.Append(unchecked((long)owner)).Where(associations.ContainsKey)
                .SelectMany(id => associations[id]).Distinct().Order().ToArray();
            var curves = Curves(captures, -1, "AnalyticalMember", "m_oCurve");
            var contours = captures.Where(c => c is
                { QueueIndex: -1, DeclaringClass: "AnalyticalSurfaceBase", Field: "m_contourLoops", TargetQueueIndex: not null })
                .Select(c => Curves(captures, c.TargetQueueIndex!.Value, "CurveLoop", "m_curves")).ToArray();
            double[]? point = null;
            IReadOnlyDictionary<int, byte[]>? instance = null;
            if (cls.Name == "BoundaryConditions")
            {
                if (captures.Any(c => c is { DeclaringClass: "BoundaryConditions", Field: "m_type", Integer: 0 }) &&
                    source.TryGetValue(101, out var header) && header.Length >= sizeof(ushort))
                    point = ReadPoint(walker, header);
                var instanceId = captures.FirstOrDefault(c => c is
                    { DeclaringClass: "BoundaryConditions", Field: "m_instanceId", Integer: > 0 }).Integer;
                if (instanceId > 0 && records.TryGetValue((ulong)instanceId, out var related)) instance = related;
            }

            analysis.Add(new Element(owner, cls.Name, physical, hosts, curves, contours, point,
                Fields(captures.Where(c => c.DeclaringClass.StartsWith("Analytical", StringComparison.Ordinal)
                    || c.DeclaringClass is "Pick" or "ElemPick" or "LinearSubPick" or "ForeignElemRef"
                        or "BoundaryConditions" or "LoadBCBase" or "ParamValueInt" or "ParamValueDouble")),
                source, instance, walk.Exact ? null : walk.Error ?? "The source record did not decode to its end."));

            IReadOnlyList<Curve> Curves(IReadOnlyList<WideBlockWalker.Capture> values, int parent, string declaring, string field) =>
                values.Where(c => c.QueueIndex == parent && c.DeclaringClass == declaring && c.Field == field && c.TargetQueueIndex != null)
                    .Select(c =>
                    {
                        int child = c.TargetQueueIndex!.Value;
                        string name = walker.Class(walk.Queue[child])!.Name;
                        return new Curve(name, Fields(values.Where(v => v.QueueIndex == child)));
                    }).ToArray();
        }
        var byId = analysis.ToDictionary(element => element.ElementId);
        for (int i = 0; i < analysis.Count; i++)
        {
            var support = analysis[i];
            if (support.Class != "BoundaryConditions" ||
                support.Fields.GetValueOrDefault("BoundaryConditions.m_type") is not [1L] ||
                support.Fields.GetValueOrDefault("Pick.m_elemPicks#") is not [1L] ||
                support.Fields.GetValueOrDefault("ElemPick.m_tags") is not [long edgeTag] ||
                support.Fields.GetValueOrDefault("LinearSubPick.m_subTag") is not [-1L] ||
                support.AnalyticalHostIds is not [long hostId] ||
                !byId.TryGetValue((ulong)hostId, out var host)) continue;

            var edges = host.Contours.SelectMany(loop => loop)
                .Where(curve => curve.Fields.GetValueOrDefault("GInfo.m_tag") is [long tag] && tag == edgeTag)
                .Take(2).ToArray();
            if (edges.Length == 1) analysis[i] = support with { Curves = edges };
        }
        return analysis;
    }

    private static double[]? ReadPoint(WideBlockWalker walker, byte[] header)
    {
        walker.StepBudget = 16L * header.Length + 65536;
        var walk = walker.Run(header, 0, header.Length, BinaryPrimitives.ReadUInt16LittleEndian(header));
        return PointFromHeader(walk);
    }

    internal static double[]? PointFromHeader(WideBlockWalker.Walk walk)
    {
        if (!walk.Exact) return null;
        var box = walk.Captures.FirstOrDefault(c => c is
            { QueueIndex: -1, DeclaringClass: "ElementHeader", Field: "m_pBBox" }).TargetQueueIndex;
        if (box is null) return null;
        var values = walk.Captures.Where(c => c.QueueIndex == box && c.Kind == WideBlockWalker.CaptureKind.Real &&
                c.Key.StartsWith(WideBlockWalker.AllItemsKeyPrefix + "Outline.m_minmax@", StringComparison.Ordinal))
            .Select(c => c.Real).ToArray();
        return values.Length == 6 && values.All(double.IsFinite) &&
            values.AsSpan(0, 3).SequenceEqual(values.AsSpan(3, 3)) ? values[..3] : null;
    }

    private static Dictionary<string, object[]> Fields(IEnumerable<WideBlockWalker.Capture> captures) =>
        captures.Where(c => c.Kind != WideBlockWalker.CaptureKind.PointerClass &&
            (c.Kind != WideBlockWalker.CaptureKind.Real || double.IsFinite(c.Real)))
            .GroupBy(c =>
            {
                string field = c.Key[WideBlockWalker.AllItemsKeyPrefix.Length..];
                int item = field.IndexOf('@');
                return item < 0 ? field : field[..item];
            })
            .ToDictionary(group => group.Key, group => group.Select(c => c.Kind switch
            {
                WideBlockWalker.CaptureKind.Integer => (object)c.Integer,
                WideBlockWalker.CaptureKind.Real => c.Real,
                _ => c.Text ?? "",
            }).ToArray(), StringComparer.Ordinal);

    private static Dictionary<long, HashSet<long>> ReadAssociations(
        SchemaDocument schema, byte[] latest, IReadOnlyDictionary<Guid, SchemaField[]?>? entitySchemas)
    {
        const string repoPair = "std::pair< AString, GenericRepo >", itemPair = "std::pair< AString, AString >";
        if (latest.Length < sizeof(ushort)) return [];
        var walker = new WideBlockWalker(schema, (_, _) => null, [repoPair, itemPair])
            { StepBudget = 16L * latest.Length + 65536 };
        if (entitySchemas is not null) walker.UseEntitySchemas(entitySchemas);
        var walk = walker.Run(latest, 0, latest.Length, BinaryPrimitives.ReadUInt16LittleEndian(latest));
        if (!walk.RootRead || walk.Error is not null) return [];

        var repos = new Dictionary<string, List<(string Key, string Value)>>(StringComparer.Ordinal);
        var items = new List<(string, string)>();
        foreach (var record in walk.Records)
        {
            if (record.QueueIndex < 0 || walker.Class(walk.Queue[record.QueueIndex])?.Name != "AppInfoElementsAssociations" ||
                record.Values.GetValueOrDefault("first") is not string name) continue;
            switch (walker.Class(record.ClassId)?.Name)
            {
                case itemPair when record.Values.GetValueOrDefault("second") is string value:
                    items.Add((name, value));
                    break;
                case repoPair:
                    if (!repos.TryAdd(name, items)) throw new InvalidDataException("Duplicate analytical association repository.");
                    items = new();
                    break;
            }
        }
        return Associations(repos.GetValueOrDefault("LB_Associations"), repos.GetValueOrDefault("LB_References"));
    }

    internal static Dictionary<long, HashSet<long>> Associations(
        IReadOnlyList<(string Key, string Value)>? associations, IReadOnlyList<(string Key, string Value)>? references)
    {
        var localIds = new HashSet<long>();
        foreach (var (key, json) in references ?? [])
        {
            if (key != ".") continue;
            using var record = ParseRelation(json);
            if (Number(record.RootElement, "Id") is long id) localIds.Add(id);
        }
        var result = new Dictionary<long, HashSet<long>>();
        foreach (var (_, json) in associations ?? [])
        {
            using var record = ParseRelation(json);
            var fields = record.RootElement;
            if (Number(fields, "ReferenceId") is not long reference || !localIds.Contains(reference) ||
                !fields.TryGetProperty("IsLocalGroup", out var localGroup) || localGroup.ValueKind != JsonValueKind.False ||
                !fields.TryGetProperty("IsExternalGroup", out var externalGroup) || externalGroup.ValueKind != JsonValueKind.False ||
                Number(fields, "ExternalId") is not long analytical || analytical <= 0 ||
                Number(fields, "LocalId") is not long physical || physical <= 0) continue;
            if (!result.TryGetValue(analytical, out var parents)) result[analytical] = parents = [];
            parents.Add(physical);
        }
        return result;
    }

    private static JsonDocument ParseRelation(string json)
    {
        try { return JsonDocument.Parse(json); }
        catch (JsonException exception) { throw new InvalidDataException("An analytical association record contains invalid JSON.", exception); }
    }

    private static long? Number(JsonElement fields, string name)
    {
        if (fields.ValueKind != JsonValueKind.Object || !fields.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number)) return number;
        return value.ValueKind == JsonValueKind.String &&
            long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out number) ? number : null;
    }
}
