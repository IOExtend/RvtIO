using OpenMcdf;
using RvtIO.Parsing;

namespace RvtIO.Writing;

internal static class LegacyUnitFormats
{
    internal sealed record Edit(string Partition, ulong Owner, byte[] Body);

    internal static Edit? Prepare(string profilePath, SchemaDocument source, SchemaDocument profile,
        PartitionFraming.Tags sourceTags, int sourceWidth, PartitionFraming.Tags profileTags,
        IReadOnlyList<(string Path, byte[] Stored)> sourcePartitions, R22Transcoder transcoder,
        IReadOnlySet<ulong> dropped)
    {
        if (sourcePartitions.Count != 1 ||
            source.Classes.FirstOrDefault(c => c.Name == "AUnits")?.Fields.Any(f => f.Name == "m_formatOptionsMap") != true ||
            profile.Classes.FirstOrDefault(c => c.Name == "AUnits")?.Fields.Any(f => f is { Name: "m_formatOptionsArr", Type: 14, Mods: 81 }) != true ||
            source.Classes.FirstOrDefault(c => c.Name == "UnitsElem") is not { } sourceClass ||
            profile.Classes.FirstOrDefault(c => c.Name == "UnitsElem") is not { } profileClass)
            return null;

        var (path, raw) = sourcePartitions[0];
        var element = FindUnits(raw, sourceTags, sourceWidth, sourceClass.Id);
        if (element is not { } current || dropped.Contains(current.Owner) ||
            transcoder.Payload(current.Body, 0, current.Body.Length, out _) is not { } projected)
            return null;

        using var storage = RootStorage.OpenRead(profilePath);
        if (!storage.TryOpenStorage("Partitions", out var partitions)) return null;
        var entries = partitions.EnumerateEntries().Where(e => e.Type == EntryType.Stream &&
            int.TryParse(e.Name, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _)).ToArray();
        if (entries.Length != 1) return null;
        using var stream = partitions.OpenStream(entries[0].Name);
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        var savedFormats = FindUnits(bytes, profileTags, sizeof(int), profileClass.Id);
        return savedFormats is { } saved && Fill(profile, projected, saved.Body) is { } body
            ? new(path, current.Owner, body) : null;
    }

    private static (ulong Owner, byte[] Body)? FindUnits(byte[] partition, PartitionFraming.Tags tags, int width, int classId)
    {
        (ulong Owner, byte[] Body)? result = null;
        bool repeated = false;
        if (!PartitionFraming.Walk(partition, tags, width, record =>
            {
                if (record.Block != 0 || record.Channel != 102 || record.Body.Length < sizeof(ushort) ||
                    BitConverter.ToUInt16(record.Body.Span) != classId) return;
                if (result is not null) repeated = true;
                else result = (record.Owner, record.Body.ToArray());
            }, out var error, out _))
            throw new InvalidDataException(error);
        return repeated ? null : result;
    }

    // Revit 2020 indexes the array even when the document is opened without Audit.
    // The profile supplies only the display options, while the source retains its own UnitsElem and separators.
    internal static byte[]? Fill(SchemaDocument schema, byte[] projected, byte[] saved)
    {
        var walker = new WideBlockWalker(schema, (c, f) => WideBlockWalker.AllItemsKeyPrefix + c.Name + "." + f.Name, []);
        var current = walker.Run(projected, 0, projected.Length, BitConverter.ToUInt16(projected));
        var profile = walker.Run(saved, 0, saved.Length, BitConverter.ToUInt16(saved));
        if (!current.Exact || !profile.Exact || walker.Class(BitConverter.ToUInt16(projected))?.Name != "UnitsElem" ||
            BitConverter.ToUInt16(projected) != BitConverter.ToUInt16(saved)) return null;
        var currentCount = Root(current, "m_formatOptionsArr#");
        var currentSystem = Root(current, "m_universalUnitSystem");
        var profileCount = Root(profile, "m_formatOptionsArr#");
        var profileSystem = Root(profile, "m_universalUnitSystem");
        if (currentCount is not { Integer: 0, Offset: >= 0 } empty ||
            currentSystem is not { } system || system.Offset != empty.Offset + sizeof(int) ||
            profileCount is not { Integer: > 0, Offset: >= 0 } populated ||
            profileSystem is not { } other || other.Integer != system.Integer)
            return null;

        var entries = profile.Captures.Where(c => c.QueueIndex == -1 && c.DeclaringClass == "AUnits" &&
            c.Field == "m_formatOptionsArr" && c.TargetQueueIndex.HasValue).ToArray();
        if (entries.Length != populated.Integer ||
            other.Offset - populated.Offset != sizeof(int) + entries.Length * (sizeof(uint) + sizeof(ushort)))
            return null;
        int from = entries[0].TargetQueueIndex!.Value, end = from + entries.Length;
        for (int i = from; i < end; i++)
        {
            var pointer = entries[i - from];
            if (pointer.TargetQueueIndex != i || walker.Class(profile.Queue[i])?.Name != "FormatOptions" ||
                profile.QueueCountAtStart[i] != profile.QueueEnd[i] ||
                BitConverter.ToUInt32(saved, pointer.Offset - sizeof(uint)) != uint.MaxValue) return null;
        }

        int prefixQueueCount = current.Queue.Count == 0 ? 0 : current.QueueCountAtStart[0];
        var rootPointers = current.Captures.Where(c => c is { QueueIndex: -1, TargetQueueIndex: not null }).ToArray();
        if (!rootPointers.Select(p => p.TargetQueueIndex!.Value).SequenceEqual(Enumerable.Range(0, prefixQueueCount)))
            return null;
        int before = rootPointers.Count(p => p.Offset < empty.Offset);
        int insertAt = before < current.Queue.Count ? current.QueueStart[before] : projected.Length;
        int profileEnd = end < profile.Queue.Count ? profile.QueueStart[end] : saved.Length;
        byte[] restored = [.. projected.AsSpan(0, empty.Offset), .. saved.AsSpan(populated.Offset, other.Offset - populated.Offset),
            .. projected.AsSpan(system.Offset, insertAt - system.Offset),
            .. saved.AsSpan(profile.QueueStart[from], profileEnd - profile.QueueStart[from]), .. projected.AsSpan(insertAt)];
        var check = walker.Run(restored, 0, restored.Length, BitConverter.ToUInt16(restored));
        return check.Exact && Root(check, "m_formatOptionsArr#")?.Integer == entries.Length ? restored : null;
    }

    private static WideBlockWalker.Capture? Root(WideBlockWalker.Walk walk, string name)
    {
        var fields = walk.Captures.Where(c => c.QueueIndex == -1 &&
            c.Key == WideBlockWalker.AllItemsKeyPrefix + "AUnits." + name).ToArray();
        return fields.Length == 1 ? fields[0] : null;
    }
}
