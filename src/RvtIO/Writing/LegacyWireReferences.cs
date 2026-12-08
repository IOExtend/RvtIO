using System.Buffers.Binary;
using RvtIO.Parsing;

namespace RvtIO.Writing;

internal static class LegacyWireReferences
{
    private static readonly (string Field, string Modern, string Legacy)[] Definitions =
    [
        ("m_idMaterial", "RbsConductorMaterial", "RbsWireMaterialType"),
        ("m_idTempratureRating", "RbsConductorTemperatureRating", "RbsWireTemperatureRatingType"),
        ("m_idInsulation", "RbsConductorInsulationMaterial", "RbsWireInsulationType"),
    ];

    internal static Dictionary<(ulong, int), byte[]> Prepare(
        SchemaDocument source, SchemaDocument target, PartitionFraming.Tags tags, int width,
        Stream partition, R22Transcoder transcoder, IReadOnlySet<ulong> dropped)
    {
        var edits = new Dictionary<(ulong, int), byte[]>();
        var sourceWire = source.Classes.FirstOrDefault(c => c.Name == "RbsWireType");
        var targetWire = target.Classes.FirstOrDefault(c => c.Name == "RbsWireType");
        if (width != sizeof(long) ||
            sourceWire?.Fields.Any(f => f.Name == "m_idMaxConductorSize") != true ||
            targetWire?.Fields.Any(f => f.Name == "m_strMaxConductorSize") != true ||
            ElemTableLayout.IdWidth(new FormatsSchema(target)) != sizeof(int))
            return edits;

        var reader = new WideBlockWalker(source, Capture, []);
        var targetReader = new WideBlockWalker(target, Capture, []);
        var modern = new Dictionary<long, (string Class, string Name)>();
        var legacy = new Dictionary<long, (string Class, string Name)>();
        var wires = new Dictionary<ulong, byte[]>();
        var catalogues = new Dictionary<ulong, WideBlockWalker.Walk>();
        if (!PartitionFraming.WalkStream(partition, tags, width, record =>
            {
                if (record.Block != 0 || record.Channel != 102 || record.Body.Length < sizeof(ushort)) return;
                int tag = BinaryPrimitives.ReadUInt16LittleEndian(record.Body.Span);
                var name = reader.Class(tag)?.Name;
                bool isLegacy = Definitions.Any(d => d.Legacy == name);
                if (name is not ("RbsWireType" or "RbsWireSizesElem" or "CustomElement") && !isLegacy) return;

                long id = unchecked((long)record.Owner);
                bool omitted = dropped.Contains(record.Owner);
                if (id <= 0 || (name == "CustomElement") != omitted) return;
                byte[] body = record.Body.ToArray();
                if (name == "RbsWireType")
                {
                    wires[record.Owner] = body;
                    return;
                }

                var walk = reader.Run(body, 0, body.Length, tag);
                if (!walk.Exact) return;
                if (name == "RbsWireSizesElem") catalogues[record.Owner] = walk;
                else if (isLegacy && Text(walk, "SymbolInfo", "m_name") is { Length: > 0 } legacyName)
                    legacy[id] = (name!, legacyName);
                else if (name == "CustomElement" && walk.Queue.Select(t => reader.Class(t)?.Name).ToArray()
                    is ["CellList", string kind, "NamingCell"] && Definitions.Any(d => d.Modern == kind) &&
                    Text(walk, "NamingCell", "m_name") is { Length: > 0 } modernName)
                    modern[id] = (kind, modernName);
            }, out var error, out _))
            throw new InvalidDataException(error);
        if (catalogues.Count != 1 || modern.Count == 0) return edits;

        var registered = catalogues.Values.Single().Captures
            .Where(c => c.IsElementId && c.Integer > 0).Select(c => c.Integer).ToHashSet();
        foreach (var (owner, body) in wires)
        {
            var input = reader.Run(body, 0, body.Length, sourceWire.Id);
            // shortcut: a separate conductor-size reference needs conversion to an inline size before rebinding it.
            if (!input.Exact || WireId(input, "m_idMaxConductorSize") is not { Integer: <= 0 }) continue;
            long[] ids = Definitions.Select(d => WireId(input, d.Field)?.Integer ?? -1).ToArray();
            if (!ids.Any(modern.ContainsKey)) continue;
            long[] resolved = Definitions.Select((definition, i) => Resolve(ids[i], definition)).ToArray();
            if (resolved.Contains(0) || transcoder.Payload(body, 0, body.Length, out _) is not { } converted) continue;

            var output = targetReader.Run(converted, 0, converted.Length, targetWire.Id);
            if (!output.Exact) continue;
            var slots = Definitions.Select(d => WireId(output, d.Field)).ToArray();
            if (slots.Any(c => c is not { Offset: >= 0 }) ||
                Enumerable.Range(0, Definitions.Length).Any(i => slots[i]!.Value.Integer != (modern.ContainsKey(ids[i]) ? -1 : ids[i])))
                continue;
            for (int i = 0; i < Definitions.Length; i++)
                BinaryPrimitives.WriteInt32LittleEndian(converted.AsSpan(slots[i]!.Value.Offset), checked((int)resolved[i]));
            edits.Add((owner, 102), converted);
        }
        return edits;

        long Resolve(long id, (string Field, string Modern, string Legacy) definition)
        {
            if (id <= 0 || legacy.GetValueOrDefault(id).Class == definition.Legacy) return id;
            if (!modern.TryGetValue(id, out var entry) || entry.Class != definition.Modern) return 0;
            var matches = legacy.Where(row => row.Value == (definition.Legacy, entry.Name) && registered.Contains(row.Key))
                .Select(row => row.Key).Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : 0;
        }
    }

    private static string? Capture(SchemaClass c, SchemaField f) => c.Name switch
    {
        "RbsWireType" when f.Name == "m_idMaxConductorSize" || Definitions.Any(d => d.Field == f.Name) => f.Name,
        "NamingCell" or "SymbolInfo" when f.Name == "m_name" => f.Name,
        "std::pair< ElementId, RbsWireMaterialInfo >" when f.Name == "first" => "material",
        "std::pair< ElementId, RbsWireTemperatureRatingInfo >" when f.Name == "first" => "rating",
        "RbsWireTemperatureRatingInfo" when f.Name == "m_setInsulationIds" => WideBlockWalker.AllItemsKeyPrefix + f.Name,
        _ => null,
    };

    private static string? Text(WideBlockWalker.Walk walk, string kind, string field) =>
        walk.Captures.FirstOrDefault(c => c.DeclaringClass == kind && c.Field == field &&
            c.Kind == WideBlockWalker.CaptureKind.Text).Text;

    private static WideBlockWalker.Capture? WireId(WideBlockWalker.Walk walk, string field) =>
        walk.Captures.Where(c => c.AtRoot && c.IsElementId && c.Key == field)
            .Select(c => (WideBlockWalker.Capture?)c).FirstOrDefault();

}
