using System.Buffers.Binary;
using OpenMcdf;
using RvtIO.Parsing;
using RvtIO.Writing;

namespace RvtIO.Families;

/// <summary>A family loaded into a family file: the record of the host that stands for it, the block of the partitions that holds
/// its document, the id of that document's own family, and how ids of the host are paired with ids of the document.</summary>
internal sealed record LoadedFamily(long HostFamilyId, int Block, long OwnerId, IReadOnlyDictionary<long, long> HostToNested);

internal static class NestedFamilies
{
    private const string PairCount = "pairs", PairHost = "pair-host", PairNested = "pair-nested", OwnerOfElement = "owner";

    private static string? CaptureKey(SchemaClass declaring, SchemaField field) => (declaring.Name, field.Name) switch
    {
        ("FamilyDocument", "m_big2SmallMap2") => PairCount,
        ("std::pair< ElementId, ForeignElemRef >", "first") => PairHost,
        ("ForeignElemRef", "m_id") => PairNested,
        ("Element", "m_famId") => OwnerOfElement,
        _ => null,
    };

    /// <summary>The families loaded into the family document of the family <paramref name="hostOwnerId"/>, with their documents.
    /// A loaded family is linked to the one block whose records hold every id its pairs name, and to the family that block's
    /// records say they belong to; one that is not linked that way has no entry. Or why the records cannot be read.</summary>
    internal static (IReadOnlyList<LoadedFamily> Families, string? Error) Read(RootStorage root,
        IReadOnlyDictionary<ulong, int>? currentCopies, long hostOwnerId)
    {
        try
        {
            if (TfSchemaReader.Read(root) is not { } schema)
                throw ParameterWriter.Unverified("The family schema could not be read exactly.");
            var formats = new FormatsSchema(schema);
            if (PartitionFraming.TagsOf(formats) is not { } tags || ElemTableLayout.IdWidth(formats) is not int idWidth)
                throw ParameterWriter.Unverified("The partition layout of the family could not be read.");
            var walker = new WideBlockWalker(schema, CaptureKey, ["ForgeTypeId", "FormatOptions", "AUnits"]);
            walker.UseEntitySchemas(EntitySchemaReader.Read(root, schema));

            // The ids each block holds, and the records of the families of the host.
            var held = new Dictionary<int, HashSet<ulong>>();
            var families = new Dictionary<ulong, byte[]?>();
            ParameterWriter.ScanPartitions(root, tags, idWidth, (partition, record) =>
            {
                if (currentCopies != null && currentCopies.TryGetValue(record.Owner, out int current) && current != partition) return;
                if (record.Channel != 102 || record.Body.Length < 2) return;
                if (!held.TryGetValue(record.Block, out var ids)) held[record.Block] = ids = [];
                ids.Add(record.Owner);
                if (record.Block != 0 || record.Owner == (ulong)hostOwnerId
                    || walker.Class(BinaryPrimitives.ReadUInt16LittleEndian(record.Body.Span))?.Name != "Family") return;
                byte[] data = record.Body.ToArray();
                if (!families.TryAdd(record.Owner, data) && families[record.Owner] is { } first && !data.AsSpan().SequenceEqual(first))
                    families[record.Owner] = null;
            }, new ParameterWriter.Pending());

            var candidates = new List<(long Family, int Block, Dictionary<long, long> Pairs)>();
            foreach (var (id, body) in families)
            {
                if (body == null || PairsOf(walker, body) is not { Count: > 0 } pairs) continue;
                var blocks = held.Where(block => block.Key != 0 && pairs.Values.All(nested => block.Value.Contains((ulong)nested)))
                    .Select(block => block.Key).ToArray();
                if (blocks is [var only]) candidates.Add(((long)id, only, pairs));
            }

            // The family a block's records say they belong to: that of the ids the pairs name that belong to one.
            var owners = candidates.ToDictionary(candidate => candidate.Family, _ => new HashSet<long>());
            var wanted = candidates.ToLookup(candidate => candidate.Block);
            ParameterWriter.ScanPartitions(root, tags, idWidth, (partition, record) =>
            {
                if (record.Channel != 102 || record.Body.Length < 2 || !wanted[record.Block].Any()) return;
                if (currentCopies != null && currentCopies.TryGetValue(record.Owner, out int current) && current != partition) return;
                foreach (var candidate in wanted[record.Block].Where(c => c.Pairs.ContainsValue((long)record.Owner)))
                {
                    var walk = walker.Run(record.Body.ToArray(), 0, record.Body.Length, BinaryPrimitives.ReadUInt16LittleEndian(record.Body.Span));
                    // An element that belongs to no family stores -1.
                    if (walk.Captures.Where(c => c.Key == OwnerOfElement).ToArray() is [{ Integer: > 0 } owner])
                        owners[candidate.Family].Add(owner.Integer);
                }
            }, new ParameterWriter.Pending());

            return ([.. candidates.Where(candidate => owners[candidate.Family] is { Count: 1 })
                .Select(candidate => new LoadedFamily(candidate.Family, candidate.Block, owners[candidate.Family].Single(), candidate.Pairs))], null);
        }
        catch (Exception ex) when (ex is RvtWriteRefusedException || MalformedInput.Is(ex)) { return ([], ex.Message); }
    }

    /// <summary>The ids of the host that the record of a family pairs with ids of its document; null when the record is not
    /// read exactly.</summary>
    private static Dictionary<long, long>? PairsOf(WideBlockWalker walker, byte[] body)
    {
        var walk = walker.Run(body, 0, body.Length, BinaryPrimitives.ReadUInt16LittleEndian(body));
        if (!walk.Exact || walk.Captures.Where(c => c.Key == PairCount + "#").ToArray() is not [var count]) return null;
        var items = walk.Captures.Where(c => c.QueueIndex == count.QueueIndex).SkipWhile(c => c.Key != PairCount + "#").Skip(1)
            .Where(c => c.Key is PairHost or PairNested).ToArray();
        if (items.Length != 2 * count.Integer) return null;
        var pairs = new Dictionary<long, long>();
        for (int i = 0; i < items.Length; i += 2)
            if (items[i].Key != PairHost || items[i + 1].Key != PairNested || !pairs.TryAdd(items[i].Integer, items[i + 1].Integer))
                return null;
        return pairs;
    }
}
