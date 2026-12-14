using System.Buffers.Binary;
using System.Text;
using OpenMcdf;
using RvtIO.Diagnostics;
using RvtIO.Parsing;

namespace RvtIO.Writing;

/// <summary>
/// Replaces the identity (GUID, name and description) of shared parameters that a model already holds.
/// Every location is found through the file's own class schema: the definition element, the type identifier of its
/// definition, the document's GUID-to-element table, and the name copies that other elements keep for the same
/// parameter element. A copy is renamed only when it is bound to the parameter's element ID and holds the old name exactly.
/// Anything that still holds the old GUID after planning, wherever it is, refuses the write.
/// </summary>
internal static class SharedParameterSwapWriter
{
    internal sealed record Swap(Guid OldGuid, Guid NewGuid, string Name, string? Description, string? DataType, long? DataCategory);

    internal const string ProhibitedNameCharacters = "\\:{}[]|;<>?`~\t\r\n\f\v";

    // Name copies kept with an element ID that says which parameter they name.
    private static readonly (string Class, string Text, string Id)[] NameCopies =
    [
        ("ParamDef", "m_caption", "m_paramElemId"),
        ("NamedParam", "m_str", "m_paramId"),
        ("ScheduleField", "m_columnHeading", "m_paramElemId"),
        ("TableCellData", "m_text", "m_paramId"),
        ("TableCellCombinedParameterData", "m_name", "m_paramId"),
        ("SharedParameterApplicableRule", "m_parameterName", "m_parameter"),
        ("RbsSystemNavigatorColumn", "m_strCaption", "m_idParam"),
    ];

    private const string KeyField = "swap:externalKey";
    private const string TypeIdField = "swap:typeId";
    private const string DescriptionField = "swap:description";
    private const string TextPrefix = "swap:text:";
    private const string IdPrefix = "swap:id:";

    private sealed record Target(Swap Swap, SharedParameterInventory.Definition Definition, int Partition);

    private readonly record struct Splice(int Offset, int Length, byte[] Bytes);

    internal static void Validate(IReadOnlyList<Swap> swaps)
    {
        if (swaps.Count == 0)
            throw new ArgumentException("At least one shared parameter swap is required.", nameof(swaps));
        foreach (var swap in swaps)
        {
            if (swap.OldGuid == Guid.Empty || swap.NewGuid == Guid.Empty)
                throw new RvtWriteRefusedException("invalid-parameter-value", "A shared parameter GUID cannot be empty.");
            if (string.IsNullOrWhiteSpace(swap.Name) || swap.Name != swap.Name.Trim()
                || swap.Name.AsSpan().IndexOfAny(ProhibitedNameCharacters) >= 0)
                throw new RvtWriteRefusedException("invalid-parameter-value",
                    $"The name for {swap.NewGuid} must not be empty, must not start or end with a space, and must not contain {ProhibitedNameCharacters[..^5]} or a control character.");
            if (swap.Description is { } description && description.IndexOf('\0') >= 0)
                throw new RvtWriteRefusedException("invalid-parameter-value", $"The description for {swap.NewGuid} contains a null character.");
        }
        if (swaps.Select(s => s.OldGuid).Distinct().Count() != swaps.Count)
            throw new RvtWriteRefusedException("invalid-parameter-value", "A shared parameter is listed more than once.");
        if (swaps.Select(s => s.NewGuid).Distinct().Count() != swaps.Count)
            throw new RvtWriteRefusedException("parameter-merge",
                "Two shared parameters would get the same GUID; parameters are never merged under one GUID.");
    }

    internal static ParameterWriter.PlanResult? Plan(RootStorage root, PartitionFraming.Tags tags, int idWidth,
        IReadOnlyList<Swap> swaps, ParameterWriter.Pending pending)
    {
        Validate(swaps);
        var document = TfSchemaReader.Read(root) ?? throw ParameterWriter.Unverified("The source schema could not be read exactly.");
        var schema = new FormatsSchema(document);
        if (schema.IdOf("ParamElemExternal") is null || schema.IdOf("ExternalParamTracking") is null || schema.IdOf("ADocument") is null)
            throw ParameterWriter.Unverified("The class schema has no shared parameter storage.");
        var walker = CreateWalker(document, out var copies);

        // Pass 1: the shared parameter definitions of the document.
        var definitions = new Dictionary<long, (SharedParameterInventory.Definition? Definition, int Partition, int Copies)>();
        ParameterWriter.ScanPartitions(root, tags, idWidth, (partition, record) =>
        {
            if (record.Block != 0 || record.Channel != 102 || record.Body.Length < sizeof(ushort) || record.Owner > long.MaxValue)
                return;
            int tag = BinaryPrimitives.ReadUInt16LittleEndian(record.Body.Span);
            if (!walker.IsA(tag, "ParamElemExternal"))
                return;
            long id = (long)record.Owner;
            var definition = SharedParameterInventory.ReadDefinition(walker, id, tag, record.Body.ToArray());
            definitions[id] = definitions.TryGetValue(id, out var known)
                ? (known.Definition, known.Partition, known.Copies + 1)
                : (definition, partition, 1);
        }, pending);
        if (definitions.Values.Any(d => d.Copies != 1 || d.Definition is null))
            throw ParameterWriter.Unverified("A shared parameter definition is stored more than once or could not be read exactly.");
        var byGuid = definitions.Values.Select(d => d.Definition!).GroupBy(d => d.Guid).ToDictionary(g => g.Key, g => g.ToArray());

        var targets = new List<Target>();
        foreach (var swap in swaps)
        {
            if (!byGuid.TryGetValue(swap.OldGuid, out var found))
                throw new RvtWriteRefusedException("parameter-not-found", $"The model has no shared parameter {swap.OldGuid}.");
            if (found.Length != 1)
                throw ParameterWriter.Unverified($"More than one parameter element carries {swap.OldGuid}.");
            var definition = found[0];
            if (swap.DataType is { } expected && !string.Equals(definition.DataType, expected, StringComparison.OrdinalIgnoreCase))
                throw new RvtWriteRefusedException("parameter-type-mismatch",
                    $"{swap.OldGuid} ({definition.Name}) is {definition.DataType ?? "of an unrecognised type"}, not {expected}.");
            if (swap.DataType is not null && swap.DataCategory != definition.DataCategory
                && (swap.DataCategory is not null || definition.DataCategory is not null))
                throw new RvtWriteRefusedException("parameter-type-mismatch",
                    $"{swap.OldGuid} ({definition.Name}) belongs to another family type category.");
            if (swap.NewGuid != swap.OldGuid && byGuid.ContainsKey(swap.NewGuid) && swaps.All(s => s.OldGuid != swap.NewGuid))
                throw new RvtWriteRefusedException("parameter-merge",
                    $"The model already has a shared parameter {swap.NewGuid}; parameters are never merged under one GUID.");
            targets.Add(new(swap, definition, definitions[definition.ElementId].Partition));
        }
        // Only a parameter whose name changes can make a new clash; a clash the model already has is left as it is.
        var renamed = targets.Where(t => t.Swap.Name != t.Definition.Name).ToDictionary(t => t.Definition.ElementId);
        foreach (var name in definitions.Values.Select(d => d.Definition!)
                     .Select(d => renamed.TryGetValue(d.ElementId, out var t) ? (d.ElementId, t.Swap.Name) : (d.ElementId, d.Name))
                     .GroupBy(pair => pair.Item2, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            if (name.Any(pair => renamed.ContainsKey(pair.ElementId)))
                throw new RvtWriteRefusedException("parameter-name-collision",
                    $"After the swap more than one shared parameter would be named \"{name.Key}\".");
        }

        var changes = targets.Where(t => t.Swap.NewGuid != t.Swap.OldGuid || t.Swap.Name != t.Definition.Name
            || t.Swap.Description is { } d && d != (t.Definition.Description ?? "")).ToArray();
        if (changes.Length == 0)
            return null;

        var guidNeedles = changes.Where(t => t.Swap.NewGuid != t.Swap.OldGuid).SelectMany(t => GuidNeedles(t.Swap.OldGuid)).ToArray();
        var nameNeedles = changes.Where(t => t.Swap.Name != t.Definition.Name)
            .Select(t => (t, Bytes: ParameterWriter.EncodeText(t.Definition.Name))).ToArray();
        var byElement = changes.ToDictionary(t => t.Definition.ElementId);

        // Pass 2: every record that holds an old GUID or an old name.
        var edits = new List<RvtPartitionRecordEdit>();
        int definitionsWritten = 0;
        ParameterWriter.ScanPartitions(root, tags, idWidth, (partition, record) =>
        {
            var memory = record.Body;
            bool guidHit = guidNeedles.Any(n => memory.Span.IndexOf(n) >= 0);
            var names = nameNeedles.Where(n => memory.Span.IndexOf(n.Bytes) >= 0).Select(n => n.t).ToArray();
            var span = memory.Span;
            bool owned = record.Block == 0 && record.Channel == 102 && record.Owner <= long.MaxValue
                && byElement.ContainsKey((long)record.Owner) && span.Length >= sizeof(ushort)
                && walker.IsA(BinaryPrimitives.ReadUInt16LittleEndian(span), "ParamElemExternal");
            if (!guidHit && names.Length == 0 && !owned)
                return;
            if (record.Block != 0)
            {
                if (guidHit)
                    throw ParameterWriter.Unverified("A loaded family or other nested document holds the shared parameter GUID.");
                return; // a name in another document belongs to that document's own parameters
            }
            if (span.Length < sizeof(ushort))
                throw ParameterWriter.Unverified("A record that holds a shared parameter could not be read.");

            byte[] body = record.Body.ToArray();
            int tag = BinaryPrimitives.ReadUInt16LittleEndian(span);
            var walk = walker.Run(body, 0, body.Length, tag);
            if (!walk.Exact)
                throw ParameterWriter.Unverified($"A record of {walker.Class(tag)?.Name ?? "an unknown class"} that holds a shared parameter could not be read exactly.");

            var splices = new List<Splice>();
            Target? root = owned ? byElement[(long)record.Owner] : null;
            foreach (var capture in walk.Captures)
            {
                if (capture.Key is KeyField or "ParamElemExternal.m_externalParamKey" && capture.Text is { } keyText && Guid.TryParse(keyText, out var key)
                    && changes.FirstOrDefault(t => t.Swap.OldGuid == key && t.Swap.NewGuid != key) is { } keyed)
                {
                    if (capture.ValueOffset < 0)
                        throw ParameterWriter.Unverified("A shared parameter key has no verified position.");
                    splices.Add(new(capture.ValueOffset, 16, keyed.Swap.NewGuid.ToByteArray()));
                }
                else if (capture.Key == TypeIdField && capture.Text is { } typeId && capture.ValueOffset >= 0)
                {
                    string updated = typeId;
                    foreach (var t in changes.Where(t => t.Swap.NewGuid != t.Swap.OldGuid))
                        updated = ReplaceHex(updated, t.Swap.OldGuid, t.Swap.NewGuid);
                    if (updated != typeId)
                        splices.Add(new(capture.ValueOffset, sizeof(uint) + 2 * typeId.Length, ParameterWriter.EncodeText(updated)));
                }
            }
            if (root is not null)
            {
                var description = walk.Captures.Where(c => c.AtRoot && c.Key == "ParamElem.m_description").ToArray();
                if (description is not [{ Kind: WideBlockWalker.CaptureKind.Text, ValueOffset: >= 0 } current])
                    throw ParameterWriter.Unverified("A shared parameter description has no verified position.");
                if (root.Swap.Description is { } wanted && wanted != current.Text)
                    splices.Add(new(current.ValueOffset, sizeof(uint) + 2 * current.Text!.Length, ParameterWriter.EncodeText(wanted)));
            }
            splices.AddRange(RenameCopies(walk, copies, byElement));

            if (splices.Count == 0)
            {
                if (guidHit)
                    throw ParameterWriter.Unverified($"A record of {walker.Class(tag)?.Name} holds a shared parameter GUID outside a verified field.");
                return;
            }
            byte[] updatedBody = Apply(body, splices);
            if (guidNeedles.Any(n => updatedBody.AsSpan().IndexOf(n) >= 0))
                throw ParameterWriter.Unverified($"A record of {walker.Class(tag)?.Name} holds a shared parameter GUID outside a verified field.");
            var rewalk = walker.Run(updatedBody, 0, updatedBody.Length, tag);
            if (!rewalk.Exact || rewalk.Queue.Count != walk.Queue.Count)
                throw ParameterWriter.Unverified("The revised record could not be read back.");
            if (root is not null)
            {
                var read = SharedParameterInventory.ReadDefinition(walker, root.Definition.ElementId, tag, updatedBody);
                var expected = root.Definition with
                {
                    Guid = root.Swap.NewGuid,
                    Name = root.Swap.Name,
                    Description = root.Swap.Description ?? root.Definition.Description,
                };
                if (read != expected)
                    throw ParameterWriter.Unverified("The revised shared parameter definition could not be read back.");
                definitionsWritten++;
            }
            if (RenameCopies(rewalk, copies, byElement).Count != 0)
                throw ParameterWriter.Unverified("A renamed parameter copy could not be read back.");
            edits.Add(new RvtPartitionRecordEdit(partition, record.Channel, record.Owner, updatedBody));
        }, pending);
        if (definitionsWritten != changes.Length)
            throw ParameterWriter.Unverified("A shared parameter definition was not found where it was read.");

        (string Path, byte[] Bytes)? metadata = null;
        var moved = changes.Where(t => t.Swap.NewGuid != t.Swap.OldGuid).ToArray();
        if (moved.Length > 0)
            metadata = ("Global/Latest", RewriteTracking(root, pending, document, schema, idWidth, moved, guidNeedles));
        RequireNoOtherCopies(root, guidNeedles);
        return new(edits, metadata);
    }

    private static WideBlockWalker CreateWalker(SchemaDocument document, out (string Class, string Text, string Id)[] copies)
    {
        var classes = document.Classes.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First());
        var present = NameCopies.Where(copy => document.Classes.Any(c => c.Name == copy.Class
            && c.Fields.Any(f => f.Name == copy.Text && f.Type == 8) && c.Fields.Any(f => f.Name == copy.Id))).ToArray();
        copies = present;
        return new WideBlockWalker(document, (declaring, field) =>
            SharedParameterInventory.CaptureKey(declaring, field) is { } known ? known
            : field.Ref is int reference && classes.TryGetValue(reference, out var type) && type.Name == "ExternalParamKey" ? KeyField
            : (declaring.Name, field.Name) is ("ForgeTypeId", "m_typeId") ? TypeIdField
            : present.FirstOrDefault(c => c.Class == declaring.Name && c.Text == field.Name) is { Class: not null } text ? TextPrefix + text.Class
            : present.FirstOrDefault(c => c.Class == declaring.Name && c.Id == field.Name) is { Class: not null } id ? IdPrefix + id.Class
            : null, ["ForgeTypeId"]);
    }

    /// <summary>The parameter name copies of the project document that are bound to a parameter element ID, for checks
    /// and tests: the class that keeps the copy, the text and the ID it is bound to.</summary>
    internal static List<(string Class, string Text, long ParameterId)> ReadNameCopies(RootStorage root, PartitionFraming.Tags tags, int idWidth)
    {
        var document = TfSchemaReader.Read(root) ?? throw ParameterWriter.Unverified("The source schema could not be read exactly.");
        var walker = CreateWalker(document, out var copies);
        var found = new List<(string, string, long)>();
        ParameterWriter.ScanPartitions(root, tags, idWidth, (_, record) =>
        {
            if (record.Block != 0 || record.Body.Length < sizeof(ushort))
                return;
            byte[] body = record.Body.ToArray();
            var walk = walker.Run(body, 0, body.Length, BinaryPrimitives.ReadUInt16LittleEndian(body));
            if (!walk.Exact)
                return;
            foreach (var (copy, text, id) in PairCopies(walk, copies))
                if (id is { Kind: WideBlockWalker.CaptureKind.Integer } bound && text.Text is { } value)
                    found.Add((copy.Class, value, bound.Integer));
        }, new ParameterWriter.Pending());
        return found;
    }

    // Pairs each name with the ID of the same object: the nearest ID capture of that class in the same queue object,
    // with no other name of that class between them.
    private static IEnumerable<((string Class, string Text, string Id) Copy, WideBlockWalker.Capture Text, WideBlockWalker.Capture? Id)>
        PairCopies(WideBlockWalker.Walk walk, (string Class, string Text, string Id)[] copies)
    {
        var captures = walk.Captures;
        foreach (var copy in copies)
        {
            // ParamDef's fields keep the keys of the shared parameter inventory, which reads the definition back.
            string textKey = copy.Class == "ParamDef" ? "ParamDef.m_caption" : TextPrefix + copy.Class;
            string idKey = copy.Class == "ParamDef" ? "ParamDef.m_paramElemId" : IdPrefix + copy.Class;
            for (int i = 0; i < captures.Count; i++)
            {
                if (captures[i].Key != textKey)
                    continue;
                var text = captures[i];
                WideBlockWalker.Capture? id = null;
                for (int j = i + 1; j < captures.Count; j++)
                {
                    if (captures[j].QueueIndex != text.QueueIndex) continue;
                    if (captures[j].Key == textKey) break;
                    if (captures[j].Key == idKey) { id = captures[j]; break; }
                }
                if (id is null)
                {
                    for (int j = i - 1; j >= 0; j--)
                    {
                        if (captures[j].QueueIndex != text.QueueIndex) continue;
                        if (captures[j].Key == textKey) break;
                        if (captures[j].Key == idKey) { id = captures[j]; break; }
                    }
                }
                yield return (copy, text, id);
            }
        }
    }

    private static List<Splice> RenameCopies(WideBlockWalker.Walk walk, (string Class, string Text, string Id)[] copies,
        IReadOnlyDictionary<long, Target> byElement)
    {
        var splices = new List<Splice>();
        foreach (var (copy, text, id) in PairCopies(walk, copies))
        {
            if (id is not { Kind: WideBlockWalker.CaptureKind.Integer } bound || !byElement.TryGetValue(bound.Integer, out var target)
                || text.Text != target.Definition.Name || target.Swap.Name == target.Definition.Name)
                continue;
            if (text.ValueOffset < 0)
                throw ParameterWriter.Unverified($"A {copy.Class} name has no verified position.");
            splices.Add(new(text.ValueOffset, sizeof(uint) + 2 * text.Text!.Length, ParameterWriter.EncodeText(target.Swap.Name)));
        }
        return splices;
    }

    private static byte[] Apply(byte[] body, List<Splice> splices)
    {
        var ordered = splices.Distinct().OrderByDescending(s => s.Offset).ToArray();
        for (int i = 1; i < ordered.Length; i++)
            if (ordered[i].Offset + ordered[i].Length > ordered[i - 1].Offset)
                throw ParameterWriter.Unverified("Two revised values of one record overlap.");
        byte[] result = body;
        foreach (var splice in ordered)
        {
            if (splice.Offset < 0 || splice.Offset + splice.Length > result.Length)
                throw ParameterWriter.Unverified("A revised value lies outside its record.");
            result = ParameterWriter.ReplaceValue(result, splice.Offset, splice.Length, splice.Bytes);
        }
        return result;
    }

    // The document keeps its shared parameters in a map from GUID to element ID, ordered by the GUID's sixteen stored bytes.
    private static byte[] RewriteTracking(RootStorage root, ParameterWriter.Pending pending, SchemaDocument document,
        FormatsSchema schema, int idWidth, Target[] moved, byte[][] guidNeedles)
    {
        byte[] stored = pending.Metadata.TryGetValue("Global/Latest", out var staged) ? staged
            : root.TryOpenStorage("Global", out var global) && global.TryOpenStream("Latest", out var stream) ? ReadAll(stream)
            : throw ParameterWriter.Unverified("The file has no Global/Latest stream.");
        byte[] latest = PagedGzipStream.Decompress(stored) ?? throw ParameterWriter.Unverified("Global/Latest could not be read.");
        int entryLength = 16 + idWidth;
        var entries = ReadTracking(latest, document, schema, idWidth, out int first);

        var updated = entries.Select(e => moved.FirstOrDefault(t => t.Swap.OldGuid == e.Guid) is { } t
            ? (t.Definition.ElementId == e.Id ? (Guid: t.Swap.NewGuid, e.Id)
                : throw ParameterWriter.Unverified($"The document table maps {e.Guid} to another element."))
            : e).ToList();
        foreach (var t in moved)
            if (entries.Count(e => e.Guid == t.Swap.OldGuid) != 1)
                throw ParameterWriter.Unverified($"The document table does not list {t.Swap.OldGuid} exactly once.");
        updated.Sort((a, b) => a.Guid.ToByteArray().AsSpan().SequenceCompareTo(b.Guid.ToByteArray()));
        for (int i = 1; i < updated.Count; i++)
            if (updated[i - 1].Guid == updated[i].Guid)
                throw new RvtWriteRefusedException("parameter-merge", $"The document table already lists {updated[i].Guid}.");

        byte[] table = new byte[entryLength * updated.Count];
        for (int i = 0; i < updated.Count; i++)
        {
            updated[i].Guid.ToByteArray().CopyTo(table, i * entryLength);
            if (idWidth == sizeof(int)) BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(i * entryLength + 16), checked((int)updated[i].Id));
            else BinaryPrimitives.WriteInt64LittleEndian(table.AsSpan(i * entryLength + 16), updated[i].Id);
        }
        byte[] revised = ParameterWriter.ReplaceValue(latest, first, table.Length, table);
        if (!ReadTracking(revised, document, schema, idWidth, out _).SequenceEqual(updated))
            throw ParameterWriter.Unverified("The revised document table could not be read back.");
        if (guidNeedles.Any(n => revised.AsSpan().IndexOf(n) >= 0))
            throw ParameterWriter.Unverified("Global/Latest holds a shared parameter GUID outside the document table.");
        return PagedStreamCodec.Reencode(stored, revised);
    }

    private static List<(Guid Guid, long Id)> ReadTracking(byte[] latest, SchemaDocument document, FormatsSchema schema, int idWidth, out int first)
    {
        int documentTag = schema.IdOf("ADocument")!.Value;
        if (latest.Length < sizeof(ushort) + sizeof(int) || BinaryPrimitives.ReadUInt16LittleEndian(latest) != documentTag)
            throw ParameterWriter.Unverified("Global/Latest does not hold the document.");
        var walker = new WideBlockWalker(document, (declaring, field) => (declaring.Name, field.Name) switch
        {
            ("ExternalParamTracking", "m_keyDataMap") => WideBlockWalker.AllItemsKeyPrefix + "map",
            ("ExternalParamKeyData", "m_paramId") => WideBlockWalker.AllItemsKeyPrefix + "id",
            ("std::pair< ExternalParamKey, ExternalParamKeyData >", "first") => WideBlockWalker.AllItemsKeyPrefix + "key",
            _ => null,
        }, []);
        // Global/Latest ends with a four-byte trailer outside the object archive.
        var walk = walker.Run(latest, 0, latest.Length - sizeof(int), documentTag);
        var counts = walk.Captures.Where(c => c.Key == WideBlockWalker.AllItemsKeyPrefix + "map#").ToArray();
        if (!walk.Exact || counts is not [{ ValueOffset: >= 0 } count])
            throw ParameterWriter.Unverified("The document's shared parameter table could not be read exactly.");
        first = count.ValueOffset + sizeof(int);
        var keys = walk.Captures.Where(c => c.Key == WideBlockWalker.AllItemsKeyPrefix + "key").ToArray();
        var ids = walk.Captures.Where(c => c.Key == WideBlockWalker.AllItemsKeyPrefix + "id").ToArray();
        int entryLength = 16 + idWidth;
        if (keys.Length != count.Integer || ids.Length != keys.Length)
            throw ParameterWriter.Unverified("The document's shared parameter table could not be read exactly.");
        var entries = new List<(Guid, long)>(keys.Length);
        for (int i = 0; i < keys.Length; i++)
        {
            int at = first + i * entryLength;
            if (keys[i].ValueOffset != at || ids[i].ValueOffset != at + 16 || ids[i].Integer <= 0
                || !Guid.TryParse(keys[i].Text, out var guid) || guid != new Guid(latest.AsSpan(at, 16)))
                throw ParameterWriter.Unverified("The document's shared parameter table is not laid out as expected.");
            if (i > 0 && latest.AsSpan(at - entryLength, 16).SequenceCompareTo(latest.AsSpan(at, 16)) >= 0)
                throw ParameterWriter.Unverified("The document's shared parameter table is not in the expected order.");
            entries.Add((guid, ids[i].Integer));
        }
        return entries;
    }

    // The old GUID may be kept by storage this writer does not revise; a write that left such a copy would disconnect it.
    private static void RequireNoOtherCopies(RootStorage root, byte[][] guidNeedles)
    {
        if (guidNeedles.Length == 0)
            return;
        foreach (var (storageName, storage) in Storages(root))
        {
            foreach (var entry in storage.EnumerateEntries())
            {
                if (entry.Type != EntryType.Stream || storageName == "Partitions"
                    || storageName == "Global" && entry.Name == "Latest" || storageName == "Formats" && entry.Name == "Latest")
                    continue;
                using var stream = storage.OpenStream(entry.Name);
                byte[] raw = ReadAll(stream);
                byte[] payload = storageName.Length > 0 && PagedGzipStream.Decompress(raw) is { } inflated ? inflated : raw;
                if (guidNeedles.Any(n => payload.AsSpan().IndexOf(n) >= 0 || raw.AsSpan().IndexOf(n) >= 0))
                    throw ParameterWriter.Unverified($"{(storageName.Length > 0 ? storageName + "/" : "")}{entry.Name} holds a shared parameter GUID this writer does not revise.");
            }
        }
    }

    private static IEnumerable<(string Name, Storage Storage)> Storages(RootStorage root)
    {
        yield return ("", root);
        foreach (var entry in root.EnumerateEntries())
            if (entry.Type == EntryType.Storage)
                yield return (entry.Name, root.OpenStorage(entry.Name));
    }

    private static byte[] ReadAll(Stream stream)
    {
        using (stream)
        {
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }
    }

    internal static byte[][] GuidNeedles(Guid guid)
    {
        var needles = new List<byte[]> { guid.ToByteArray() };
        foreach (string format in new[] { "D", "N" })
        {
            foreach (string text in new[] { guid.ToString(format), guid.ToString(format).ToUpperInvariant() })
            {
                needles.Add(Encoding.Unicode.GetBytes(text));
                needles.Add(Encoding.ASCII.GetBytes(text));
            }
        }
        return needles.ToArray();
    }

    // A type identifier names an external parameter by its GUID as 32 hexadecimal digits.
    private static string ReplaceHex(string text, Guid from, Guid to)
    {
        string lower = from.ToString("N"), upper = lower.ToUpperInvariant();
        return text.Replace(lower, to.ToString("N"), StringComparison.Ordinal)
            .Replace(upper, to.ToString("N").ToUpperInvariant(), StringComparison.Ordinal);
    }
}
