using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using RvtIO.Parsing;

namespace RvtIO.Writing;

/// <summary>Preserves source energy-analysis values in an Extensible Storage entity on ProjectInfo.</summary>
internal static class EnergyAnalysisArchive
{
    internal static readonly Guid SchemaId = new("9af961bd-f232-4587-ae0f-4b783cb724c1");
    internal const string SchemaName = "RvtIOEnergyAnalysisArchive";
    internal const string FieldName = "Payload";

    internal sealed record Record(ulong ElementId, string Class, byte[] Payload);
    internal sealed record Content(int Version, int Release, int IdentifierWidth, byte[] ClassTable, Record[] Records)
    {
        internal string Encode()
        {
            using var bytes = new MemoryStream();
            using (var gzip = new GZipStream(bytes, CompressionLevel.Optimal, leaveOpen: true))
                JsonSerializer.Serialize(gzip, this);
            return Convert.ToBase64String(bytes.ToArray());
        }
    }

    internal sealed record Attachment(string Partition, ulong Owner, byte[] Body);

    internal static Content? Capture(SchemaDocument doc, byte[] classTable, int release, int width,
        PartitionFraming.Tags tags, IReadOnlyList<(string Path, Func<Stream> Open)> partitions)
    {
        // shortcut: one partition supplies an unambiguous current record for each element.
        if (partitions.Count != 1) return null;

        var classes = doc.Classes.Where(c => c.Name is "EnergyAnalysisConstruction" or "EnergyAnalysisLayer"
            or "EnergyAnalysisMaterial" or "EnergyAnalysisWindowType").ToDictionary(c => c.Id, c => c.Name);
        if (classes.Count == 0) return null;

        var records = new Dictionary<ulong, Record>();
        foreach (var (_, open) in partitions)
            Walk(open, tags, width, r =>
            {
                if (r.Block == 0 && r.Channel == 102 && r.Body.Length >= 2
                    && classes.TryGetValue(BinaryPrimitives.ReadUInt16LittleEndian(r.Body.Span), out string? name))
                    records[r.Owner] = new Record(r.Owner, name, r.Body.ToArray());
            });
        return records.Count == 0 ? null : new Content(1, release, width, classTable, [.. records.Values.OrderBy(r => r.ElementId)]);
    }

    internal static Attachment? Prepare(Content content, SchemaDocument sourceDoc, SchemaDocument targetDoc,
        PartitionFraming.Tags sourceTags, int sourceWidth, IReadOnlyList<(string Path, Func<Stream> Open)> partitions,
        R22Transcoder transcoder, Dictionary<string, byte[]> replacements, IReadOnlySet<ulong>? dropped = null)
    {
        const string latestPath = "Global/Latest";
        if (!replacements.TryGetValue(latestPath, out byte[]? storedLatest)
            || PagedGzipStream.Decompress(storedLatest) is not { } latest
            || EntitySchemaReader.Read(latest, targetDoc) is not { } schemas
            || schemas.ContainsKey(SchemaId)
            || new FormatsSchema(sourceDoc).IdOf("ProjectInfo") is not int projectInfo
            || LegacyElectricalStyle.QueuedField(latest, targetDoc, "ESSchemaStorage", "m_storedSchemas", readEntities: true) is not { } registry
            || EncodeSchema(targetDoc) is not { } entry)
            return null;

        var candidates = new Dictionary<ulong, (string Partition, byte[] Body)>();
        foreach (var (path, open) in partitions)
            Walk(open, sourceTags, sourceWidth, r =>
            {
                if (r.Block == 0 && r.Channel == 102 && r.Body.Length >= 2
                    && BinaryPrimitives.ReadUInt16LittleEndian(r.Body.Span) == projectInfo)
                    candidates[r.Owner] = (path, r.Body.ToArray());
            });
        if (candidates.Count != 1) return null;
        var (owner, (partition, sourceBody)) = candidates.Single();
        if (dropped?.Contains(owner) == true) return null;
        byte[]? body = transcoder.Payload(sourceBody, 0, sourceBody.Length, out _);
        return body is null ? null : Attach(content, targetDoc, latest, schemas, registry, entry,
            partition, owner, body, replacements, storedLatest);
    }

    private static Attachment? Attach(Content content, SchemaDocument doc, byte[] latest,
        Dictionary<Guid, SchemaField[]?> schemas, (int Start, int End) registry, byte[] entry,
        string partition, ulong owner, byte[] body, Dictionary<string, byte[]> replacements, byte[] storedLatest)
    {
        var walker = new WideBlockWalker(doc, (c, f) => (c.Name, f.Name) switch
        {
            ("ESEntityCell", "m_entityMap") => f.Name,
            ("Element", "m_cellList") => f.Name,
            ("ESBlob", FieldName) => f.Name,
            _ => null,
        }, []);
        walker.UseEntitySchemas(schemas, passUnknown: true);
        int tag = BinaryPrimitives.ReadUInt16LittleEndian(body);
        var walk = walker.Run(body, 0, body.Length, tag);
        if (!walk.Exact) return null;
        string payload = content.Encode();
        byte[]? attached = PutEntity(body, doc, walk, tag, payload);
        if (attached is null) return null;

        int count = BinaryPrimitives.ReadInt32LittleEndian(latest.AsSpan(registry.Start, 4));
        if (count < 0) throw new InvalidDataException("Invalid Extensible Storage schema count.");
        byte[] registered = [.. latest.AsSpan(0, registry.End), .. entry, .. latest.AsSpan(registry.End)];
        BinaryPrimitives.WriteInt32LittleEndian(registered.AsSpan(registry.Start, 4), checked(count + 1));
        var extended = EntitySchemaReader.Read(registered, doc);
        if (extended?.Count != schemas.Count + 1 || extended.GetValueOrDefault(SchemaId) is not [{ Name: FieldName, Type: 8, Mods: 0x60 }])
            throw new InvalidDataException("The energy archive schema could not be registered.");
        walker.UseEntitySchemas(extended, passUnknown: true);
        var verified = walker.Run(attached, 0, attached.Length, tag);
        if (!verified.Exact || !verified.Captures.Any(c => c.DeclaringClass == "ESBlob" && c.Field == FieldName && c.Text == payload))
            throw new InvalidDataException("The embedded energy archive could not be read back.");
        replacements["Global/Latest"] = PagedStreamCodec.Reencode(storedLatest, registered);
        return new Attachment(partition, owner, attached);
    }

    private static byte[]? PutEntity(byte[] body, SchemaDocument doc, WideBlockWalker.Walk walk, int tag, string payload)
    {
        byte[] guid = SchemaId.ToByteArray();
        byte[] pair = [.. guid, .. BitConverter.GetBytes(uint.MaxValue), .. guid];
        byte[] blob = Text(payload);
        var maps = walk.Captures.Where(c => c.Key == "m_entityMap#").ToArray();
        if (maps is [{ QueueIndex: >= 0 } map])
        {
            int cell = map.QueueIndex, count = checked((int)map.Integer);
            int start = map.Offset + sizeof(int), end = cell + 1 < walk.Queue.Count ? walk.QueueStart[cell + 1] : walk.Position;
            if (map.Offset < 0 || end - (long)start != (long)count * pair.Length
                || walk.QueueEnd[cell] - walk.QueueCountAtStart[cell] != count)
                return null;
            int insert = 0;
            while (insert < count && body.AsSpan(start + insert * pair.Length, guid.Length).SequenceCompareTo(guid) < 0)
                insert++;
            int at = start + insert * pair.Length;
            int child = walk.QueueCountAtStart[cell] + insert;
            int blobAt = child < walk.Queue.Count ? walk.QueueStart[child] : walk.Position;
            if (blobAt < end) return null;
            byte[] result = [.. body.AsSpan(0, at), .. pair, .. body.AsSpan(at, blobAt - at), .. blob, .. body.AsSpan(blobAt)];
            BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(map.Offset, sizeof(int)), checked(count + 1));
            return result;
        }

        // shortcut: create a cell list only when the holder has no queued objects. Extend queue insertion for other holder layouts.
        var format = new FormatsSchema(doc);
        if (maps.Length != 0 || walk.Queue.Count != 0 || format.IdOf("CellList") is not int listTag
            || format.IdOf("ESEntityCell") is not int entityTag
            || PayloadSpan.Find(body, sizeof(ushort), body.Length, doc, tag, "m_cellList") is not { } cellList
            || cellList.End - cellList.Start != sizeof(uint) || BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(cellList.Start)) != 0)
            return null;
        return [.. body.AsSpan(0, cellList.Start), .. Pointer(listTag), .. body.AsSpan(cellList.End),
            .. BitConverter.GetBytes(1), .. Pointer(entityTag), .. BitConverter.GetBytes(1), .. pair, .. blob];
    }

    internal static byte[]? EncodeSchema(SchemaDocument doc)
    {
        if (doc.Classes.FirstOrDefault(c => c.Name == "ESSchema") is not { } schema
            || doc.Classes.FirstOrDefault(c => c.Name == "ESField") is not { } field
            || !schema.Fields.Where(f => f.Stored).Select(f => f.Name).SequenceEqual(
                ["m_documentation", "m_fields", "m_schemaName", "m_vendorId", "m_applicationGUID", "m_guid",
                    "m_readAccessLevel", "m_writeAccessLevel"]))
            return null;
        string[] fieldNames = [.. field.Fields.Where(f => f.Stored).Select(f => f.Name)];
        bool spec = fieldNames.SequenceEqual(["m_documentation", "m_fieldName", "m_fieldTypeName", "m_specTypeId",
            "m_containerType", "m_entryIndex", "m_subSchemaGUID"]);
        if (!spec && !fieldNames.SequenceEqual(["m_documentation", "m_fieldName", "m_fieldTypeName",
                "m_containerType", "m_entryIndex", "m_subSchemaGUID", "m_unitType"]))
            return null;

        byte[] emptyInt = new byte[sizeof(int)], emptyGuid = Guid.Empty.ToByteArray();
        byte[] access = BitConverter.GetBytes(1); // AccessLevel.Public.
        byte[] guid = SchemaId.ToByteArray();
        return [.. guid, .. emptyInt, .. BitConverter.GetBytes(1), .. emptyInt, .. Text(FieldName), .. Text("TCHAR"),
            .. (spec ? emptyInt : []), .. emptyInt, .. emptyInt, .. emptyGuid, .. (spec ? [] : BitConverter.GetBytes(-2)),
            .. Text(SchemaName), .. emptyInt, .. emptyGuid, .. guid, .. access, .. access];
    }

    private static byte[] Text(string value) => [.. BitConverter.GetBytes(value.Length), .. Encoding.Unicode.GetBytes(value)];
    private static byte[] Pointer(int tag) => [.. BitConverter.GetBytes(uint.MaxValue), .. BitConverter.GetBytes(checked((ushort)tag))];

    private static void Walk(Func<Stream> open, PartitionFraming.Tags tags, int width, Action<PartitionFraming.Record> visit)
    {
        using var stored = open();
        if (!PartitionFraming.WalkStream(stored, tags, width, visit, out var failure, out _))
            throw new InvalidDataException($"Cannot read the energy archive source partition: {failure}.");
    }
}
