using System.Buffers.Binary;
using OpenMcdf;
using RvtIO.Parsing;
using RvtIO.Writing;

namespace RvtIO.Families;

/// <summary>A family loaded into a family file: the record of the host that stands for it, the block of the partitions that holds
/// its document, the id of that document's own family, and how ids of the host are paired with ids of the document (a shared
/// parameter with itself).</summary>
internal sealed record LoadedFamily(long HostFamilyId, int Block, long OwnerId, IReadOnlyDictionary<long, long> HostToNested);

internal static class NestedFamilies
{
    private const string PairCount = "pairs", PairHost = "pair-host", PairNested = "pair-nested", OwnerOfElement = "owner";

    internal static string? CaptureKey(SchemaClass declaring, SchemaField field) => (declaring.Name, field.Name) switch
    {
        ("FamilyDocument", "m_big2SmallMap2") => PairCount,
        ("std::pair< ElementId, ForeignElemRef >", "first") => PairHost,
        ("ForeignElemRef", "m_id" or "m_id64") => PairNested, // files with 64-bit ids name the field for its width
        ("Element", "m_famId") => OwnerOfElement,
        _ => null,
    };

    /// <summary>The families loaded into the family document of the family <paramref name="hostOwnerId"/>, held by the block
    /// <paramref name="hostBlock"/>, with their documents. A loaded family is linked to the one other block whose records hold
    /// every id its pairs name, and to the family that block's records say they belong to; one that is not linked that way has
    /// no entry. Or why the records cannot be read.</summary>
    internal static (IReadOnlyList<LoadedFamily> Families, string? Error) Read(RootStorage root,
        IReadOnlyDictionary<ulong, int>? currentCopies, long hostOwnerId, int hostBlock = 0)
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

            // The ids each block holds, the records of the families of the host and the shared parameters.
            var held = new Dictionary<int, HashSet<ulong>>();
            var families = new Dictionary<ulong, byte[]?>();
            var shared = new HashSet<long>();
            ParameterWriter.ScanPartitions(root, tags, idWidth, (partition, record) =>
            {
                if (currentCopies != null && currentCopies.TryGetValue(record.Owner, out int current) && current != partition) return;
                if (record.Channel != 102 || record.Body.Length < 2) return;
                if (!held.TryGetValue(record.Block, out var ids)) held[record.Block] = ids = [];
                ids.Add(record.Owner);
                if (record.Block == 0 && record.Owner <= long.MaxValue
                    && walker.IsA(BinaryPrimitives.ReadUInt16LittleEndian(record.Body.Span), "ParamElemExternal"))
                    shared.Add((long)record.Owner);
                if (record.Block != hostBlock || record.Owner == (ulong)hostOwnerId
                    || walker.Class(BinaryPrimitives.ReadUInt16LittleEndian(record.Body.Span))?.Name != "Family") return;
                byte[] data = record.Body.ToArray();
                if (!families.TryAdd(record.Owner, data) && families[record.Owner] is { } first && !data.AsSpan().SequenceEqual(first))
                    families[record.Owner] = null;
            }, new ParameterWriter.Pending());

            var candidates = new List<(long Family, int Block, Dictionary<long, long> Pairs)>();
            foreach (var (id, body) in families)
            {
                if (body == null || PairsOf(walker, body) is not { Count: > 0 } pairs) continue;
                var blocks = held.Where(block => block.Key != 0 && block.Key != hostBlock
                        && pairs.Values.All(nested => block.Value.Contains((ulong)nested)))
                    .Select(block => block.Key).ToArray();
                if (blocks is [var only]) candidates.Add(((long)id, only, pairs));
            }

            // The families a block's records say they belong to, among those of the ids the pairs name; and the families
            // loaded into the document of the block, each a family record of it with pairs of its own.
            var owners = candidates.ToDictionary(candidate => candidate.Family, _ => new HashSet<long>());
            var wanted = candidates.ToLookup(candidate => candidate.Block);
            var loadedInto = candidates.Select(candidate => candidate.Block).Distinct().ToDictionary(block => block, _ => new HashSet<long>());
            ParameterWriter.ScanPartitions(root, tags, idWidth, (partition, record) =>
            {
                if (record.Channel != 102 || record.Body.Length < 2 || !wanted[record.Block].Any()) return;
                if (currentCopies != null && currentCopies.TryGetValue(record.Owner, out int current) && current != partition) return;
                int cls = BinaryPrimitives.ReadUInt16LittleEndian(record.Body.Span);
                if (walker.Class(cls)?.Name == "Family" && PairsOf(walker, record.Body.ToArray()) is { Count: > 0 })
                    loadedInto[record.Block].Add((long)record.Owner);
                foreach (var candidate in wanted[record.Block].Where(c => c.Pairs.ContainsValue((long)record.Owner)))
                {
                    var walk = walker.Run(record.Body.ToArray(), 0, record.Body.Length, cls);
                    // An element that belongs to no family stores -1.
                    if (walk.Captures.Where(c => c.Key == OwnerOfElement).ToArray() is [{ Integer: > 0 } owner])
                        owners[candidate.Family].Add(owner.Integer);
                }
            }, new ParameterWriter.Pending());

            return ([.. candidates.Select(candidate => (candidate, Own: OwnFamily(owners[candidate.Family], loadedInto[candidate.Block])))
                .Where(item => item.Own != null)
                .Select(item => new LoadedFamily(item.candidate.Family, item.candidate.Block, item.Own!.Value,
                    WithShared(item.candidate.Pairs, shared)))], null);
        }
        catch (Exception ex) when (ex is RvtWriteRefusedException || MalformedInput.Is(ex)) { return ([], ex.Message); }
    }

    /// <summary>The pairs of a loaded family with the shared parameters added. A shared parameter is defined once, in the
    /// first block, and is one element for the host and every family loaded into it, so no family record pairs it.</summary>
    internal static Dictionary<long, long> WithShared(Dictionary<long, long> pairs, IEnumerable<long> shared)
    {
        var all = new Dictionary<long, long>(pairs);
        foreach (long id in shared) all.TryAdd(id, id);
        return all;
    }

    /// <summary>The family a document belongs to, among those its records name: the others are families loaded into it,
    /// whose records the document holds too. Null when that leaves none or several.</summary>
    internal static long? OwnFamily(IEnumerable<long> owners, IReadOnlySet<long> loadedIntoIt) =>
        owners.Where(owner => !loadedIntoIt.Contains(owner)).ToArray() is [var own] ? own : null;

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
