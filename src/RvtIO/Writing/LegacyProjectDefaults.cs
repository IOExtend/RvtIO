using System.Buffers.Binary;
using OpenMcdf;
using RvtIO.Parsing;

namespace RvtIO.Writing;

/// <summary>Registers the legacy document settings missing from projects created in a newer template.</summary>
internal static class LegacyProjectDefaults
{
    private const string Latest = "Global/Latest", ElemTable = "Global/ElemTable", Increments = "Global/DocumentIncrementTable";
    private static readonly (int Slot, string Class)[] AnalyticalSettings =
    [
        (6, "AnalyticalSupportTracker"), (12, "AnalyticalSetTracker"), (13, "AnalyticalAutofixTracker"),
        (14, "AnalyticalOctreeTracker"),
    ];
    private static readonly (int Slot, string Class) WireSizes = (55, "RbsWireSizesElem");
    private static readonly HashSet<string> OutOfDate = ["m_outOfDate", "m_bOutOfDate"];

    internal sealed record Addition(string PartitionPath, DowngradePartitionRewriter.Addition[] Elements);

    internal static Addition? Restore(string profilePath, SchemaDocument doc,
        Dictionary<string, byte[]> replacements, IReadOnlySet<string> partitionPaths, int targetRelease)
    {
        (int Slot, string Class)[] settings = targetRelease switch
        {
            2020 => [.. AnalyticalSettings, WireSizes, (76, "LynxTracker")],
            2021 or 2022 or 2023 => [.. AnalyticalSettings, WireSizes, (80, "ForgeConnectionTracker")],
            _ => [WireSizes],
        };
        var added = RestoreSettings(profilePath, doc, replacements, partitionPaths, settings);
        return added ?? (targetRelease is >= 2021 and <= 2023
            ? RestoreSettings(profilePath, doc, replacements, partitionPaths, [WireSizes])
            : null);
    }

    private static Addition? RestoreSettings(string profilePath, SchemaDocument doc,
        Dictionary<string, byte[]> replacements, IReadOnlySet<string> partitionPaths, (int Slot, string Class)[] settings)
    {
        var schema = new FormatsSchema(doc);
        if (ElemTableLayout.IdWidth(schema) is not int width) return null;
        var defaultClasses = settings.Select(s => s.Class).ToHashSet(StringComparer.Ordinal);
        defaultClasses.UnionWith(["RbsWireMaterialType", "RbsWireInsulationType", "RbsWireTemperatureRatingType"]);
        int lastSlot = settings.Max(s => s.Slot);
        if (!replacements.TryGetValue(Latest, out var latestStored)
            || PagedGzipStream.Decompress(latestStored) is not { } latest
            || Registry(latest, doc, width, lastSlot) is not int registry)
            return null;

        if (!replacements.TryGetValue(ElemTable, out var stored)
            || PagedGzipStream.Decompress(stored) is not { } elem
            || ElemTableLayout.TryParse(elem, schema) is not { } rows)
            return null;
        var existing = rows.Select(row => row.Id).ToHashSet();
        var missing = settings.Where(s => !existing.Contains(ReadSlot(latest, registry, s.Slot, width))).ToArray();
        if (missing.Length == 0) return null;

        using var profile = RootStorage.OpenRead(profilePath);
        var profileLatest = PagedGzipStream.Read(profile, "Global", "Latest");
        if (profileLatest is null || Registry(profileLatest, doc, width, lastSlot) is not int profileRegistry)
            return null;

        var mapped = new Dictionary<long, long>();
        var pending = new Dictionary<long, string>();
        foreach (var (slot, type) in settings)
        {
            long id = ReadSlot(profileLatest, profileRegistry, slot, width);
            long current = ReadSlot(latest, registry, slot, width);
            if (id <= 0) continue;
            if (existing.Contains(current)) mapped.Add(id, current);
            else pending.Add(id, type);
        }
        if (pending.Count == 0) return null;
        var profileRows = ElemTableLayout.TryParse(PagedGzipStream.Read(profile, "Global", "ElemTable") ?? [], schema);
        if (profileRows is null) return null;
        var independent = profileRows.Where(r => r.OwningId <= 0).Select(r => r.Id).ToHashSet();

        var tags = PartitionFraming.TagsOf(schema) ?? throw new InvalidDataException("Missing legacy partition markers.");
        var records = new Dictionary<long, byte[][]>();
        var ambiguous = new HashSet<long>();
        var partitions = profile.OpenStorage("Partitions");
        foreach (var entry in partitions.EnumerateEntries().Where(e => e.Type == EntryType.Stream))
        {
            using var stream = partitions.OpenStream(entry.Name);
            byte[] raw = new byte[checked((int)stream.Length)];
            stream.ReadExactly(raw);
            if (!PartitionFraming.Walk(raw, tags, width, record =>
            {
                if (record.Block != 0 || record.Body.Length < 2 || record.Owner > long.MaxValue
                    || !independent.Contains((long)record.Owner)) return;
                long id = (long)record.Owner;
                if (!records.TryGetValue(id, out var bodies)) records.Add(id, bodies = new byte[3][]);
                if (bodies[record.Channel - 101] is not null)
                    ambiguous.Add(id);
                else bodies[record.Channel - 101] = record.Body.ToArray();
            }, out var failure, out _))
                throw new InvalidDataException($"Cannot read legacy settings from the target profile: {failure}.");
        }

        var walker = new WideBlockWalker(doc, (c, f) => WideBlockWalker.AllItemsKeyPrefix + c.Name + "." + f.Name, []);
        var prune = new R22Transcoder(doc, doc, width);
        var dependencies = new Dictionary<long, List<(byte[] Payload, WideBlockWalker.Capture Field)>>();
        var queue = pending.Keys.ToList();
        for (int i = 0; i < queue.Count; i++)
        {
            long id = queue[i];
            if (ambiguous.Contains(id) || !records.TryGetValue(id, out var bodies) || bodies.Any(b => b is null)
                || walker.Class(BitConverter.ToUInt16(bodies[1]))?.Name is not { } type
                || !defaultClasses.Contains(type) || (pending.TryGetValue(id, out var expected) && type != expected))
                return null; // The profile contains project data outside the standalone settings group.
            var references = new List<(byte[], WideBlockWalker.Capture)>();
            for (int channel = 0; channel < bodies.Length; channel++)
            {
                var payload = bodies[channel];
                var walk = walker.Run(payload, 0, payload.Length, BitConverter.ToUInt16(payload));
                if (!walk.Exact) return null;
                if (type is "AnalyticalSupportTracker" or "AnalyticalSetTracker" or "AnalyticalAutofixTracker" or "AnalyticalOctreeTracker")
                {
                    // A tracker copied into another document must discard references to the profile's model.
                    var external = ElementReferences(walk, id).Where(f => f.Integer != id &&
                        !pending.ContainsKey(f.Integer) && !mapped.ContainsKey(f.Integer))
                        .Select(f => (ulong)f.Integer).ToHashSet();
                    if (external.Count != 0)
                    {
                        prune.SetDroppedElementIds(external);
                        byte[]? pruned;
                        if (channel == 1 && doc.ById[BitConverter.ToUInt16(payload)] is { } tracker &&
                            tracker.Fields.FirstOrDefault(f => f.Stored) is { } first &&
                            PayloadSpan.Find(payload, 2, payload.Length, doc, tracker.Id, first.Name) is { } field)
                        {
                            pruned = [.. payload.AsSpan(0, field.Start), .. prune.DefaultOwnFields(tracker.Id, OutOfDate)];
                        }
                        else pruned = prune.Payload(payload, 0, payload.Length, out _);
                        if (pruned is null) return null;
                        walk = walker.Run(pruned, 0, pruned.Length, BitConverter.ToUInt16(pruned));
                        if (!walk.Exact || ElementReferences(walk, id).Any(f => external.Contains((ulong)f.Integer))) return null;
                        payload = bodies[channel] = pruned;
                    }
                }
                foreach (var field in ElementReferences(walk, id))
                {
                    references.Add((payload, field));
                    if (!mapped.ContainsKey(field.Integer) && !queue.Contains(field.Integer)) queue.Add(field.Integer);
                }
            }
            dependencies.Add(id, references);
        }

        if (!replacements.TryGetValue(Increments, out var incrementStored)
            || PagedGzipStream.Decompress(incrementStored) is not { } increments
            || DocumentIncrementTable.TryParse(increments, schema, out _, allowUnpairedHistory: true) is not { Local: { Count: > 0 } } table
            || ElemTableLayout.RowLength(schema) is not int rowSize || schema.Get("ElemRec") is not { } record
            || LegacyElectricalStyle.QueuedField(elem, doc, "IdentifierSource", "m_last") is not { } allocator
            || allocator.End - allocator.Start != width)
            throw new InvalidDataException("Cannot register the legacy document settings.");

        string partition = FormattableString.Invariant($"Partitions/{table.Local.Count - 1}");
        if (!partitionPaths.Contains(partition)) throw new InvalidDataException("The active legacy settings partition is missing.");
        long last = Math.Max(ReadId(elem, allocator.Start, width), rows.Count == 0 ? 0 : rows[^1].Id);
        int episode = checked((int)table.Local[^1].Greatest);
        foreach (long id in queue) mapped.Add(id, checked(++last));

        foreach (long id in queue)
            foreach (var (payload, field) in dependencies[id])
                WriteId(payload.AsSpan(field.Offset), mapped[field.Integer], field.IsElementId ? width : sizeof(int));

        foreach (var (slot, _) in missing)
            if (mapped.TryGetValue(ReadSlot(profileLatest, profileRegistry, slot, width), out long replacement))
                WriteId(latest.AsSpan(registry + sizeof(int) + width * slot), replacement, width);

        int idAt = Offset("m_id");
        int originalAt = Offset("m_history", "m_originalElementId");
        int createdAt = Offset("m_history", "m_creationDate");
        int modifiedAt = Offset("m_history", "m_lastModificationDate");
        int userModifiedAt = Offset("m_history", "m_lastUserModificationDate");
        int ownerAt = Offset("m_OwningElementId");
        int rowEnd = ElemTableLayout.HeaderLength + rows.Count * rowSize;
        byte[] newRows = new byte[checked(queue.Count * rowSize)];
        for (int i = 0; i < queue.Count; i++)
        {
            long id = mapped[queue[i]];
            var row = newRows.AsSpan(i * rowSize, rowSize);
            WriteId(row[idAt..], id, width);
            WriteId(row[originalAt..], id, width);
            BinaryPrimitives.WriteInt32LittleEndian(row[createdAt..], episode);
            BinaryPrimitives.WriteInt32LittleEndian(row[modifiedAt..], episode);
            BinaryPrimitives.WriteInt32LittleEndian(row[userModifiedAt..], episode);
            WriteId(row[ownerAt..], -1, width);
        }
        byte[] registered = [.. elem.AsSpan(0, rowEnd), .. newRows, .. elem.AsSpan(rowEnd)];
        BinaryPrimitives.WriteInt32LittleEndian(registered.AsSpan(sizeof(ushort)), checked(rows.Count + queue.Count));
        WriteId(registered.AsSpan(allocator.Start + newRows.Length), last, width);
        replacements[Latest] = PagedStreamCodec.Reencode(latestStored, latest);
        replacements[ElemTable] = PagedStreamCodec.Reencode(stored, registered);
        replacements[Increments] = PagedStreamCodec.Reencode(incrementStored,
            DocumentIncrementFixup.RefreshTotals(increments, doc, checked((uint)(table.Local[^1].TotalElements + queue.Count))));
        return new Addition(partition, queue.Select(id => new DowngradePartitionRewriter.Addition((ulong)mapped[id], records[id])).ToArray());

        int Offset(params string[] path) => ElemTableLayout.Offset(schema, record, path)
            ?? throw new InvalidDataException($"Missing field {string.Join(".", path)} in the element table.");
    }

    private static int? Registry(byte[] latest, SchemaDocument doc, int width, int lastSlot)
    {
        if (LegacyElectricalStyle.QueuedField(latest, doc, "UniqueElementsTracking", "m_elemIds", readEntities: true) is not { } span
            || span.End - span.Start < sizeof(int))
            return null;
        int count = BitConverter.ToInt32(latest, span.Start);
        return count > lastSlot && span.End - span.Start == sizeof(int) + (long)width * count ? span.Start : null;
    }

    private static long ReadSlot(byte[] latest, int registry, int slot, int width)
        => ReadId(latest, registry + sizeof(int) + width * slot, width);

    private static IEnumerable<WideBlockWalker.Capture> ElementReferences(WideBlockWalker.Walk walk, long owner)
        => walk.Captures.Where(f => f.Offset >= 0 && f.Integer > 0 &&
            (f.IsElementId || (f.DeclaringClass == "GInfo" && f.Field == "m_tag" && f.Integer == owner)));

    private static long ReadId(byte[] data, int offset, int width)
        => width == sizeof(long) ? BitConverter.ToInt64(data, offset) : BitConverter.ToInt32(data, offset);

    private static void WriteId(Span<byte> data, long value, int width)
    {
        if (width == sizeof(long)) BinaryPrimitives.WriteInt64LittleEndian(data, value);
        else BinaryPrimitives.WriteInt32LittleEndian(data, checked((int)value));
    }
}
