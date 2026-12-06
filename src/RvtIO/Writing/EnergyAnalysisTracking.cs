using System.Buffers.Binary;
using RvtIO.BuiltIns;
using RvtIO.Parsing;

namespace RvtIO.Writing;

internal static class EnergyAnalysisTracking
{
    private const string Latest = "Global/Latest";

    internal static void Restore(SchemaDocument source, SchemaDocument target, PartitionFraming.Tags tags, int width,
        IReadOnlyList<(string Path, Func<Stream> Open)> partitions, IReadOnlyList<(long Id, long Owning)> rows,
        IReadOnlySet<ulong> dropped, Dictionary<string, byte[]> replacements)
    {
        if (!replacements.TryGetValue(Latest, out var stored)
            || PagedGzipStream.Decompress(stored) is not { } latest
            || LegacyElectricalStyle.QueuedField(latest, target, "EnergyAnalysisModelTracker", "m_mainModelId", true)
                is not { } modelField || modelField.End - modelField.Start != sizeof(int))
            return;
        int modelId = BinaryPrimitives.ReadInt32LittleEndian(latest.AsSpan(modelField.Start));
        if (modelId <= 0 || dropped.Contains((ulong)modelId)) return;

        var members = rows.Where(row => row.Owning == modelId && row.Id > 0 && !dropped.Contains((ulong)row.Id))
            .Select(row => (ulong)row.Id).ToHashSet();
        if (members.Count == 0) return;
        var categories = source.Classes.Where(c => c.Name is "EnergyAnalysisSurface" or "EnergyAnalysisOpening" or "EnergyAnalysisSpace")
            .ToDictionary(c => c.Id, c => c.Name == "EnergyAnalysisSpace"
                ? BuiltInCategory.OST_AnalyticSpaces : BuiltInCategory.OST_AnalyticSurfaces);
        if (categories.Count == 0) return;

        var ids = new Dictionary<int, HashSet<int>>();
        foreach (var (_, open) in partitions)
        {
            using var partition = open();
            if (!PartitionFraming.WalkStream(partition, tags, width, record =>
                {
                    if (record.Block != 0 || record.Channel != 102 || !members.Contains(record.Owner)
                        || record.Body.Length < sizeof(ushort)
                        || !categories.TryGetValue(BinaryPrimitives.ReadUInt16LittleEndian(record.Body.Span), out var category))
                        return;
                    if (!ids.TryGetValue((int)category, out var group)) ids.Add((int)category, group = []);
                    group.Add(checked((int)record.Owner));
                }, out string? error, out _))
                throw new InvalidDataException(error);
        }
        if (ids.Count == 0) return;

        var schema = new FormatsSchema(target);
        if (schema.Get("ElementTrackingDataItem") is not { Fields: [
                { Name: "m_categoryId", Type: 14, Mods: 0, Ref: int categoryRef },
                { Name: "m_elemIdSet", Type: 14, Mods: 80, Ref: int memberRef }] }
            || schema.Get("ElementId")?.Id != categoryRef || categoryRef != memberRef
            || LegacyElectricalStyle.QueuedField(latest, target, "ElementTrackingData", "m_elems", true)
                is not { } tracked)
            throw new InvalidDataException("Unexpected element tracking layout.");

        // Revit enumerates the tracked categories when exporting a saved energy model.
        ReadOnlySpan<byte> current = latest.AsSpan(tracked.Start, tracked.End - tracked.Start);
        byte[] updated = Register(current, ids);
        if (!current.SequenceEqual(updated))
        {
            byte[] body = [.. latest.AsSpan(0, tracked.Start), .. updated, .. latest.AsSpan(tracked.End)];
            replacements[Latest] = PagedStreamCodec.Reencode(stored, body);
        }
    }

    internal static byte[] Register(ReadOnlySpan<byte> data, IReadOnlyDictionary<int, HashSet<int>> additions)
    {
        if (data.Length < sizeof(int)) throw new InvalidDataException("Missing tracked category count.");
        int count = BinaryPrimitives.ReadInt32LittleEndian(data);
        int at = sizeof(int);
        if (count < 0 || count > (data.Length - at) / (2 * sizeof(int)))
            throw new InvalidDataException("Invalid tracked category count.");

        var groups = new SortedDictionary<int, int[]>();
        int previous = int.MinValue;
        for (int i = 0; i < count; i++)
        {
            if (at > data.Length - 2 * sizeof(int)) throw new InvalidDataException("Incomplete tracked category.");
            int category = BinaryPrimitives.ReadInt32LittleEndian(data[at..]);
            int size = BinaryPrimitives.ReadInt32LittleEndian(data[(at + sizeof(int))..]);
            at += 2 * sizeof(int);
            if (category <= previous || size < 0 || size > (data.Length - at) / sizeof(int))
                throw new InvalidDataException("Invalid tracked category entry.");
            var items = new int[size];
            for (int j = 0; j < items.Length; j++, at += sizeof(int))
                items[j] = BinaryPrimitives.ReadInt32LittleEndian(data[at..]);
            groups.Add(category, items);
            previous = category;
        }
        if (at != data.Length) throw new InvalidDataException("Unexpected data after tracked categories.");

        foreach (var (category, members) in additions)
            groups[category] = (groups.GetValueOrDefault(category) ?? []).Union(members).Order().ToArray();

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(groups.Count);
        foreach (var (category, members) in groups)
        {
            writer.Write(category);
            writer.Write(members.Length);
            foreach (int id in members) writer.Write(id);
        }
        return stream.ToArray();
    }
}
