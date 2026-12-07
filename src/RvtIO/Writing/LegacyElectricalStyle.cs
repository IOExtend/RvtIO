using System.Buffers.Binary;
using RvtIO.BuiltIns;
using RvtIO.Parsing;

namespace RvtIO.Writing;

/// <summary>Restores the projection style that Revit 2020 expects for internal electrical circuits.</summary>
internal static class LegacyElectricalStyle
{
    private const int Category = (int)BuiltInCategory.OST_ElectricalInternalCircuits;
    private const int Projection = 1;
    private const int StyleEntrySize = 3 * sizeof(int);

    internal sealed record Addition(string PartitionPath, uint Owner, byte[][] Payloads);

    internal static Addition? Restore(
        SchemaDocument doc, Dictionary<string, byte[]> replacements, IReadOnlySet<string> partitionPaths)
    {
        const string latestPath = "Global/Latest", elemPath = "Global/ElemTable", incrementPath = "Global/DocumentIncrementTable";
        if (!replacements.TryGetValue(latestPath, out var latestStored)
            || PagedGzipStream.Decompress(latestStored) is not { } latest
            || QueuedField(latest, doc, "CategoryTracking", "m_gstyleData", readEntities: true) is not { } styles)
            return null;

        var schema = new FormatsSchema(doc);
        if (schema.Get("GStyleDataItem")?.Fields.Select(f => f.Name).SequenceEqual(
                ["m_categoryId", "m_gstyleType", "m_gstyleId"]) != true
            || styles.End - styles.Start < sizeof(int))
            throw new InvalidDataException("Unexpected graphics style table layout.");

        int count = BinaryPrimitives.ReadInt32LittleEndian(latest.AsSpan(styles.Start));
        int first = styles.Start + sizeof(int), insert = styles.End, existing = -1;
        if (count < 0 || styles.End - first != (long)count * StyleEntrySize)
            throw new InvalidDataException("Invalid graphics style table count.");
        for (int at = first; at < styles.End; at += StyleEntrySize)
        {
            int category = BinaryPrimitives.ReadInt32LittleEndian(latest.AsSpan(at));
            int type = BinaryPrimitives.ReadInt32LittleEndian(latest.AsSpan(at + sizeof(int)));
            if (category == Category && type == Projection)
            {
                if (existing >= 0) throw new InvalidDataException("Duplicate internal electrical circuit projection style.");
                existing = at;
            }
            if (insert == styles.End && (category > Category || (category == Category && type > Projection)))
                insert = at;
        }

        if (!replacements.TryGetValue(elemPath, out var elemStored)
            || PagedGzipStream.Decompress(elemStored) is not { } elem
            || ElemTableLayout.TryParse(elem, schema) is not { } rows)
            throw new InvalidDataException("Missing element table for the internal electrical circuit style.");
        if (existing >= 0 && rows.Any(r => r.Id == BinaryPrimitives.ReadInt32LittleEndian(latest.AsSpan(existing + 2 * sizeof(int)))))
            return null;

        if (!replacements.TryGetValue(incrementPath, out var incrementStored)
            || PagedGzipStream.Decompress(incrementStored) is not { } increments
            || DocumentIncrementTable.TryParse(increments, schema, out _, allowUnpairedHistory: true) is not { Local: { Count: > 0 } } table)
            throw new InvalidDataException("Missing active document increment for the internal electrical circuit style.");
        string partition = FormattableString.Invariant($"Partitions/{table.Local.Count - 1}");
        if (!partitionPaths.Contains(partition))
            throw new InvalidDataException("The active document increment has no partition for the internal electrical circuit style.");

        if (ElemTableLayout.RowLength(schema) != 7 * sizeof(int)
            || schema.Get("ElemRec") is not { Version: 10 }
            || QueuedField(elem, doc, "IdentifierSource", "m_last") is not { } allocator
            || allocator.End - allocator.Start != sizeof(int))
            throw new InvalidDataException("Unexpected element identifier allocation layout.");
        int last = BinaryPrimitives.ReadInt32LittleEndian(elem.AsSpan(allocator.Start));
        int id = checked((int)(Math.Max(last, rows.Count == 0 ? 0 : rows[^1].Id) + 1));
        int episode = checked((int)table.Local[^1].Greatest);

        byte[] styleEntry = Integers(Category, Projection, id);
        byte[] registered = existing >= 0
            ? [.. latest.AsSpan(0, existing), .. styleEntry, .. latest.AsSpan(existing + StyleEntrySize)]
            : [.. latest.AsSpan(0, insert), .. styleEntry, .. latest.AsSpan(insert)];
        if (existing < 0)
            BinaryPrimitives.WriteInt32LittleEndian(registered.AsSpan(styles.Start), checked(count + 1));

        int rowEnd = ElemTableLayout.HeaderLength + rows.Count * 7 * sizeof(int);
        byte[] row = Integers(id, id, episode, episode, episode, 0, -1);
        byte[] withRow = [.. elem.AsSpan(0, rowEnd), .. row, .. elem.AsSpan(rowEnd)];
        BinaryPrimitives.WriteInt32LittleEndian(withRow.AsSpan(sizeof(ushort)), rows.Count + 1);
        BinaryPrimitives.WriteInt32LittleEndian(withRow.AsSpan(allocator.Start + row.Length), id);
        byte[][] payloads = CreatePayloads(doc, schema, id);

        replacements[latestPath] = PagedStreamCodec.Reencode(latestStored, registered);
        replacements[elemPath] = PagedStreamCodec.Reencode(elemStored, withRow);
        replacements[incrementPath] = PagedStreamCodec.Reencode(incrementStored,
            DocumentIncrementFixup.RefreshTotals(increments, doc, checked((uint)(table.Local[^1].TotalElements + 1))));
        return new Addition(partition, (uint)id, payloads);
    }

    internal static (int Start, int End)? QueuedField(byte[] data, SchemaDocument doc, string name, string field, bool readEntities = false)
    {
        if (data.Length < sizeof(ushort) || doc.Classes.FirstOrDefault(c => c.Name == name) is not { } type)
            return null;
        var walker = new WideBlockWalker(doc, (_, _) => null, []) { StepBudget = 16L * data.Length + 65536 };
        if (readEntities && EntitySchemaReader.Read(data, doc) is { } entities)
            walker.UseEntitySchemas(entities, passUnknown: true);
        var walk = walker.Run(data, 0, data.Length, BinaryPrimitives.ReadUInt16LittleEndian(data));
        int slot = walk.Queue.IndexOf(type.Id);
        if (slot < 0 || !walk.RootRead || walk.Error is not null) return null;
        int end = slot + 1 < walk.QueueStart.Count ? walk.QueueStart[slot + 1] : walk.Position;
        return PayloadSpan.Find(data, walk.QueueStart[slot], end, doc, type.Id, field);
    }

    private static byte[][] CreatePayloads(SchemaDocument doc, FormatsSchema schema, int id)
    {
        ushort Tag(string name) => checked((ushort)(schema.IdOf(name)
            ?? throw new InvalidDataException($"Missing class {name} for the internal electrical circuit style.")));
        ushort header = Tag("ElementHeader"), style = Tag("GStyleElem"), dummy = Tag("SerializedDummy");
        // A document-owned style has no view, bounding box, geometry or regeneration history.
        byte[] headerBody = [.. BitConverter.GetBytes(header),
            .. Integers(0, -1, -1, -1, -1, -1, -1, unchecked((int)0xFFFF8000), 0x0400200E),
            .. BitConverter.GetBytes(style), .. Integers(0, -1), .. BitConverter.GetBytes(Tag("ElementParents")),
            .. Integers(1, id, 0, 0, 0, 0, 0, 0, 0), 0];
        byte[] styleBody = [.. BitConverter.GetBytes(style),
            .. Integers(0, 0, 0, 0, 0, 0, 0, 0, 1, id, -1, -1, -1, -1, -1, -1, -1), 0, 0, 0,
            .. Integers(-1), .. BitConverter.GetBytes(Tag("GStyle")), .. Integers(Category, -1, Projection, 1, 0, -1, -1), 0];
        var walker = new WideBlockWalker(doc, (_, _) => null, []);
        if (!walker.Run(headerBody, 0, headerBody.Length, header).Exact || !walker.Run(styleBody, 0, styleBody.Length, style).Exact)
            throw new InvalidDataException("The default internal electrical circuit style does not fit the target schema.");
        return [headerBody, styleBody, BitConverter.GetBytes(dummy)];
    }

    private static byte[] Integers(params int[] values)
    {
        var bytes = new byte[sizeof(int) * values.Length];
        for (int i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * sizeof(int)), values[i]);
        return bytes;
    }
}
