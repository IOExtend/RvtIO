using System.Buffers.Binary;
using OpenMcdf;
using RvtIO.BuiltIns;
using RvtIO.Parsing;

namespace RvtIO.Writing;

/// <summary>Restores the verified legacy representation from an earlier revision of the same project.</summary>
internal static class LegacyAnalyticalMembers
{
    internal sealed record Restored(long SourceElementId, long OutputElementId, long PhysicalElementId);
    internal sealed record RestoredNode(long ElementId, long HostElementId);
    internal sealed record RestoredOpening(long SourceElementId, long OutputPanelElementId);
    internal sealed record Result(DowngradePartitionRewriter.ProjectEdits Edits, Restored[] Members, Restored[] Panels,
        RestoredOpening[] Openings, long[] PointSupports, long[] LineSupports,
        long[] Instances, RestoredNode[] AttachedNodes, long[] LineLoads);

    private sealed record AttachedNode(long OldHub, long OldPoint, long Hub, long Point, long Host, byte[][] PointRecords);
    private sealed record NewSlab(long SettingsHost, long Physical, WideBlockWalker.Walk Body, WideBlockWalker.Walk Geometry,
        Dictionary<long, byte[][]> NodeRecords);
    private sealed record Candidate(
        Restored Member, bool Panel, long[] Openings, HashSet<long> Records, HashSet<long> Peers, long[] Supports, long[] Instances,
        byte[] Header, byte[] Body, long MaterialAsset, List<AttachedNode> AttachedNodes);

    private sealed class Snapshot
    {
        internal readonly Dictionary<long, ElemTableLayout.Row> Rows;
        internal readonly Dictionary<long, byte[][]> Records = [];
        internal readonly RvtFileReader.EpisodeTableParseResult History;
        internal readonly WideBlockWalker Walker;
        internal readonly byte[] Table;
        internal readonly int RowWidth;
        private readonly Dictionary<(long Id, int Channel), WideBlockWalker.Walk?> _decoded = new();

        internal Snapshot(SchemaDocument schema, byte[] table, byte[] history, byte[]? latest, byte[] partition, int width)
        {
            var formats = new FormatsSchema(schema);
            Table = table;
            RowWidth = ElemTableLayout.RowLength(formats) ?? throw new InvalidDataException("Missing element row layout.");
            Rows = (ElemTableLayout.TryParse(table, formats) ?? throw new InvalidDataException("Invalid element table.")).ToDictionary(row => row.Id);
            History = RvtFileReader.ParseEpisodeGuids([history], null, new FileSchema(schema));
            if (History.X != History.Guids.Count || History.Guids.Count == 0)
                throw new InvalidDataException("Missing project episode history.");
            Walker = new WideBlockWalker(schema, (c, f) => WideBlockWalker.AllItemsKeyPrefix + c.Name + "." + f.Name, []);
            if (latest is not null && EntitySchemaReader.Read(latest, schema) is { } entities)
                Walker.UseEntitySchemas(entities, passUnknown: true);
            var tags = PartitionFraming.TagsOf(formats) ?? throw new InvalidDataException("Missing partition framing classes.");
            if (!PartitionFraming.Walk(partition, tags, width, record =>
            {
                if (record.Block != 0 || record.Body.Length < 2 || record.Owner > long.MaxValue) return;
                long id = (long)record.Owner;
                if (!Records.TryGetValue(id, out var parts)) Records[id] = parts = new byte[3][];
                int index = record.Channel - 101;
                if (parts[index] is not null) throw new InvalidDataException("Duplicate project partition record.");
                parts[index] = record.Body.ToArray();
            }, out var failure, out _)) throw new InvalidDataException($"Cannot read analytical partition records: {failure}.");
        }

        internal string? Class(long id, int channel = 102)
            => Records.GetValueOrDefault(id)?[channel - 101] is { } bytes
                ? Walker.Class(BinaryPrimitives.ReadUInt16LittleEndian(bytes))?.Name : null;

        internal WideBlockWalker.Walk? Block(long id, int channel = 102)
        {
            if (_decoded.TryGetValue((id, channel), out var decoded)) return decoded;
            return _decoded[(id, channel)] = Records.GetValueOrDefault(id)?[channel - 101] is { } bytes
                ? Decode(bytes) : null;
        }

        internal WideBlockWalker.Walk? Decode(byte[] bytes, bool captureArchiveKeys = false) =>
            LegacyAnalyticalMembers.Decode(Walker, bytes, captureArchiveKeys);
    }

    internal static Dictionary<(ulong Owner, int Channel), byte[]> RestoreOpeningEdgePicks(
        SchemaDocument source, SchemaDocument target, PartitionFraming.Tags tags, int width, byte[] partition,
        IReadOnlyDictionary<Guid, SchemaField[]?>? entitySchemas, IReadOnlySet<ulong> dropped, R22Transcoder transcoder)
    {
        var edits = new Dictionary<(ulong Owner, int Channel), byte[]>();
        var schema = new FormatsSchema(source);
        if (schema.IdOf("AnalyticalOpening") is not int openingClass ||
            schema.IdOf("BoundaryConditions") is not int supportClass) return edits;

        var openings = new Dictionary<ulong, byte[]>();
        var supports = new Dictionary<ulong, byte[]>();
        if (!PartitionFraming.Walk(partition, tags, width, record =>
        {
            if (record.Block != 0 || record.Channel != 102 || record.Body.Length < sizeof(ushort) ||
                dropped.Contains(record.Owner)) return;
            int tag = BinaryPrimitives.ReadUInt16LittleEndian(record.Body.Span);
            if (tag == openingClass) openings.Add(record.Owner, record.Body.ToArray());
            if (tag == supportClass) supports.Add(record.Owner, record.Body.ToArray());
        }, out var failure, out _)) throw new InvalidDataException($"Cannot read analytical opening supports: {failure}.");
        if (openings.Count == 0 || supports.Count == 0) return edits;

        var geometry = new Dictionary<ulong, byte[]>();
        if (!PartitionFraming.Walk(partition, tags, width, record =>
        {
            if (record.Block == 0 && record.Channel == 103 && record.Body.Length >= sizeof(ushort) &&
                (openings.ContainsKey(record.Owner) || supports.ContainsKey(record.Owner)))
                geometry.Add(record.Owner, record.Body.ToArray());
        }, out failure, out _)) throw new InvalidDataException($"Cannot read analytical opening geometry: {failure}.");

        var sourceWalker = Walker(source);
        if (entitySchemas is not null) sourceWalker.UseEntitySchemas(entitySchemas, passUnknown: true);
        var targetWalker = Walker(target);
        var openingEdges = new List<(long Panel, ulong Owner, long Tag, DirectedEdge Curve)>();
        foreach (var (owner, body) in openings)
        {
            if (!geometry.TryGetValue(owner, out var stored) || Decode(sourceWalker, body) is not { } opening ||
                Id(opening, "AnalyticalOpening", "m_panelId") is not (> 0 and var panel) ||
                Decode(sourceWalker, stored) is not { } outline) continue;
            foreach (var tag in GeometryTags(outline).GroupBy(c => c.Integer))
                if (tag.Take(2).ToArray() is [var match] &&
                    ReadEdge(sourceWalker, outline, match.QueueIndex) is { } edge)
                    openingEdges.Add((panel, owner, tag.Key, edge));
        }

        foreach (var (owner, body) in supports)
        {
            if (!geometry.TryGetValue(owner, out var stored) || Decode(sourceWalker, body) is not { } support ||
                Id(support, "BoundaryConditions", "m_type") != 1 || Id(support, "ElemPick", "m_type") != 0 ||
                Ids(support, "ElemPick", "m_tags").Length != 0 || !WholeEdgePick(support) ||
                Ids(support, "ForeignElemRef", "m_id").Any(id => id != -1) ||
                Id(support, "ElemPick", "m_elemId") is not (> 0 and var panel) ||
                Decode(sourceWalker, stored) is not { } curve ||
                GeometryTags(curve).Where(c => c.Integer == 0).Take(2).ToArray() is not [var supportTag] ||
                ReadEdge(sourceWalker, curve, supportTag.QueueIndex) is not { } edge) continue;

            // Revit 2023 needs a tagged edge on the opening where newer releases store a panel-only pick.
            var matches = openingEdges.Where(candidate => candidate.Panel == panel &&
                SketchEdgesAgree(candidate.Curve, edge)).Take(2).ToArray();
            if (matches is not [var match] || match.Owner > int.MaxValue ||
                transcoder.Payload(body, 0, body.Length, out _) is not { } converted ||
                Decode(targetWalker, converted) is not { } pick ||
                pick.Captures.Where(c => c is { DeclaringClass: "ElemPick", Field: "m_elemId", Offset: >= 0 })
                    .Take(2).ToArray() is not [var host] || host.Integer != panel) continue;

            WriteInt(converted, host, (long)match.Owner);
            if (RewriteEdgePick(converted, pick, match.Tag) is not { } rewritten ||
                Decode(targetWalker, rewritten) is not { } bound ||
                Id(bound, "ElemPick", "m_elemId") != (long)match.Owner ||
                Id(bound, "ElemPick", "m_type") != 1 || Id(bound, "ElemPick", "m_tags") != match.Tag)
                throw new InvalidDataException("The analytical opening edge pick could not be rewritten.");
            edits.Add((owner, 102), rewritten);
        }
        return edits;

        static WideBlockWalker Walker(SchemaDocument schema) =>
            new(schema, (c, f) => WideBlockWalker.AllItemsKeyPrefix + c.Name + "." + f.Name, []);
    }

    private static WideBlockWalker.Walk? Decode(WideBlockWalker walker, byte[] bytes, bool captureArchiveKeys = false)
    {
        walker.StepBudget = 16L * bytes.Length + 65536;
        var walk = walker.Run(bytes, 0, bytes.Length, BinaryPrimitives.ReadUInt16LittleEndian(bytes),
            captureArchiveKeys: captureArchiveKeys);
        return walk.Exact ? walk : null;
    }

    internal static Result? Restore(string profilePath, SchemaDocument sourceSchema, SchemaDocument targetSchema,
        byte[] sourceTable, byte[] sourceHistory, byte[]? sourceLatest, byte[] sourcePartition, int sourceWidth,
        IReadOnlySet<ulong> dropped, IReadOnlyList<DowngradeAnalytics.Element> analysis,
        R22Transcoder transcoder, Dictionary<string, byte[]> replacements)
    {
        using var root = RootStorage.OpenRead(profilePath);
        var partitions = root.OpenStorage("Partitions");
        var streams = partitions.EnumerateEntries().Where(e => e.Type == EntryType.Stream && int.TryParse(e.Name, out _)).ToArray();
        if (streams.Length != 1)
            throw new InvalidDataException("The historical project must have one numbered partition.");
        using var stream = partitions.OpenStream(streams[0].Name);
        var raw = new byte[checked((int)stream.Length)];
        stream.ReadExactly(raw);
        var current = new Snapshot(sourceSchema, sourceTable, sourceHistory, sourceLatest, sourcePartition, sourceWidth);
        var previous = new Snapshot(targetSchema, Read("ElemTable"), Read("History"), Read("Latest"), raw, 4);
        if (!current.History.Guids.AsEnumerable().Reverse().Take(previous.History.Guids.Count)
                .SequenceEqual(previous.History.Guids.AsEnumerable().Reverse(), StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("The target profile is not an earlier revision in the source project history.");

        var oldModels = previous.Rows.Values.Where(row => previous.Class(row.Id) is
                "AnalyticalModelBeam" or "AnalyticalModelColumn" or "AnalyticalModelWall" or "AnalyticalModelSlab")
            .ToLookup(row => row.OwningId);
        var currentModels = analysis.Where(e => e.Class is ("AnalyticalMember" or "AnalyticalPanel") &&
            e.PhysicalElementIds.Count == 1).ToArray();
        var associations = currentModels.ToLookup(e => e.PhysicalElementIds[0]);
        var oldIds = currentModels.Where(e => associations[e.PhysicalElementIds[0]].Count() == 1 &&
                                              oldModels[e.PhysicalElementIds[0]].Count() == 1)
            .ToDictionary(e => (long)e.ElementId, e => oldModels[e.PhysicalElementIds[0]].Single().Id);
        var generatedSlabs = new Dictionary<long, NewSlab>();
        var newElementRecords = new Dictionary<long, byte[][]>();
        foreach (var element in currentModels.Where(e => e.Class == "AnalyticalPanel"))
        {
            long source = (long)element.ElementId, host = element.PhysicalElementIds[0];
            if (associations[host].Count() != 1 || oldModels[host].Any() ||
                TryBuildSlab(source, host, out var records) is not { } slab) continue;
            oldIds.Add(source, source);
            generatedSlabs.Add(source, slab);
            newElementRecords.Add(source, records);
        }
        var openingPanels = new Dictionary<long, long>();
        foreach (var opening in analysis.Where(e => e.Class == "AnalyticalOpening"))
        {
            long id = (long)opening.ElementId;
            if (current.Block(id) is { } body && Id(body, "AnalyticalOpening", "m_panelId") is > 0 and var panel &&
                oldIds.ContainsKey(panel) && current.Class(panel) == "AnalyticalPanel" &&
                current.Block(panel) is { } parent && Ids(parent, "AnalyticalPanel", "m_openingsIds").Contains(id))
                openingPanels.Add(id, panel);
        }
        long PanelOrSelf(long id) => openingPanels.GetValueOrDefault(id, id);
        var oldReferences = oldIds.Concat(openingPanels.Select(pair => KeyValuePair.Create(pair.Key, oldIds[pair.Value])))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        var dependents = analysis.SelectMany(e => e.AnalyticalHostIds.Select(host => (host, e))).ToLookup(x => x.host, x => x.e);
        var sourceClasses = sourceSchema.ById;
        var supportTranscoder = new Lazy<R22Transcoder>(() => new(sourceSchema, targetSchema, sourceWidth,
            sourceLatest is null ? null : EntitySchemaReader.Read(sourceLatest, sourceSchema), downgradeRelease: 2022));

        var candidates = new Dictionary<long, Candidate>();
        foreach (var element in currentModels)
        {
            long source = (long)element.ElementId, host = element.PhysicalElementIds[0];
            var generated = generatedSlabs.GetValueOrDefault(source);
            long settingsHost = generated?.SettingsHost ?? host;
            if (!oldIds.TryGetValue(source, out long old) || generated is null && !SameElement(host) ||
                current.Block(source) is not { } member || (generated?.Body ?? previous.Block(old)) is not { } legacy ||
                current.Block(host) is not { } owner || previous.Block(settingsHost) is not { } oldOwner ||
                Id(legacy, "AnalyticalModel", "m_ownerElementId") != host) continue;

            string? legacyClass = generated is null ? previous.Class(old) : "AnalyticalModelSlab";
            string dataClass = legacyClass switch
            {
                "AnalyticalModelBeam" => "StructFramUserData",
                "AnalyticalModelColumn" => "StructColumnUserData",
                "AnalyticalModelWall" => "StructVWallUserData",
                "AnalyticalModelSlab" => "StructFloorUserData",
                _ => throw new InvalidDataException("Unknown legacy analytical model class."),
            };
            if (generated is null && Id(oldOwner, dataClass, "m_analyticalModelId") != old) continue;
            bool panel = element.Class == "AnalyticalPanel";
            long[] openings = [];
            double[] sourceAxis = [];
            long asset;
            if (generated is not null)
            {
                openings = Ids(member, "AnalyticalPanel", "m_openingsIds");
                asset = Id(legacy, "AnalyticalModel", "m_structuralAssetId");
            }
            else if (panel)
            {
                if (legacyClass is not ("AnalyticalModelWall" or "AnalyticalModelSlab") ||
                    !SamePanel(source, host, member, legacy, owner, oldOwner, legacyClass == "AnalyticalModelWall",
                        out asset, out openings)) continue;
            }
            else
            {
                bool column = legacyClass == "AnalyticalModelColumn";
                if (legacyClass is not ("AnalyticalModelBeam" or "AnalyticalModelColumn") ||
                    current.Class(host) != "FamilyInstance" || previous.Class(host) != "FamilyInstance" ||
                    Id(member, "AnalyticalElement", "m_structuralRole") != (column ? 1 : 0) ||
                    Id(member, "AnalyticalElement", "m_analyzeAs") != Id(legacy, legacyClass, "m_analyzeAs") ||
                    !SameProperties(member, owner, oldOwner, column, out asset) || !SameReleases(member, legacy)) continue;
                var currentEdge = CurveEdge(current, member, "AnalyticalMember", "m_oCurve");
                if (currentEdge is null ||
                    !EdgesAgree(currentEdge, CurveEdge(previous, legacy, "AnalyticalCurveCell", "m_oAdjustCurve"))) continue;
                sourceAxis = [.. currentEdge.Start, .. currentEdge.End];
            }

            var resources = new HashSet<long> { old };
            var peers = new HashSet<long>();
            var attachedNodes = new List<AttachedNode>();
            if (generated is null && !MatchNodes(source, member, old, legacy, panel, openings, resources, peers, attachedNodes))
                continue;

            var supports = new List<long>();
            var instances = new List<long>();
            var supportEdges = new HashSet<long>();
            bool supportsMatch = true;
            foreach (long hostId in openings.Prepend(source))
            foreach (var support in dependents[hostId])
            {
                if (support.Class is "LineLoad" or "AreaLoad") continue;
                long id = (long)support.ElementId;
                if (support.Class != "BoundaryConditions" || support.AnalyticalHostIds is not [var actual] || actual != hostId ||
                    current.Block(id) is not { } modernSupport ||
                    !(previous.Block(id) is { } historicalSupport
                        ? MatchSupport(id, hostId, old, panel, sourceAxis, modernSupport, historicalSupport, out long instance)
                        : panel && TryConvertLineSupport(id, hostId, old, host, modernSupport, legacy, out instance)))
                {
                    supportsMatch = false;
                    break;
                }
                if (panel && !supportEdges.Add(Id(previous.Block(id) ?? previous.Decode(newElementRecords[id][1])!,
                    "ElemPick", "m_tags")))
                {
                    supportsMatch = false;
                    break;
                }
                supports.Add(id);
                instances.Add(instance);
                resources.Add(id);
                resources.Add(instance);
            }
            if (!supportsMatch || !TryBindHost(host, settingsHost, old, dataClass, out var header, out var body)) continue;
            candidates.Add(source, new Candidate(new(source, old, host), panel, openings, resources, peers, [.. supports], [.. instances],
                header, body, asset, attachedNodes));
        }

        // Keep whole connected groups and their archive dependencies. Optional regeneration cache links can be discarded.
        bool changed;
        do
        {
            changed = false;
            var available = candidates.Values.SelectMany(c => c.Records).ToHashSet();
            foreach (var (id, candidate) in candidates.ToArray())
            {
                if (candidate.Peers.All(candidates.ContainsKey) && candidate.Records.All(record => CanRestore(record, available))) continue;
                candidates.Remove(id);
                changed = true;
            }
        } while (changed);
        if (candidates.Count == 0) return null;

        var ordered = candidates.Values.OrderBy(c => c.Member.SourceElementId).ToArray();
        var assets = ordered.ToDictionary(c => c.Member.OutputElementId, c => c.MaterialAsset);
        var relocated = ordered.SelectMany(c => c.AttachedNodes).DistinctBy(n => (n.OldHub, n.OldPoint, n.Hub, n.Point)).ToArray();
        var nodePairs = relocated.SelectMany(n => new[] { (Old: n.OldHub, Current: n.Hub), (Old: n.OldPoint, Current: n.Point) }).ToArray();
        if (nodePairs.Select(n => n.Old).Distinct().Count() != nodePairs.Length ||
            nodePairs.Select(n => n.Current).Distinct().Count() != nodePairs.Length)
            throw new InvalidDataException("The analytical node correspondence is ambiguous.");
        var nodeIds = nodePairs.ToDictionary(n => n.Old, n => n.Current);
        var pointRecords = relocated.ToDictionary(n => n.OldPoint, n => n.PointRecords);
        var retained = ordered.SelectMany(c => c.Records).ToHashSet();
        var loadCandidates = ordered.Where(c => !c.Panel).SelectMany(c => dependents[c.Member.SourceElementId]
            .Where(e => e.Class == "LineLoad" && MatchLineLoad((long)e.ElementId, c.Member))
            .Select(e => (long)e.ElementId)).Distinct().Order();
        var lineLoads = new List<long>();
        foreach (long id in loadCandidates)
        {
            retained.Add(id);
            if (CanRestore(id, retained)) lineLoads.Add(id);
            else retained.Remove(id);
        }
        var added = retained.Order().ToArray();
        var currentRows = added.Where(newElementRecords.ContainsKey).ToHashSet();
        var edits = new Dictionary<(ulong, int), byte[]>();
        foreach (var selected in ordered)
        {
            edits.Add(((ulong)selected.Member.PhysicalElementId, 101), selected.Header);
            edits.Add(((ulong)selected.Member.PhysicalElementId, 102), selected.Body);
            if (generatedSlabs.TryGetValue(selected.Member.SourceElementId, out var slab))
                foreach (var (id, parts) in slab.NodeRecords)
                    for (int c = 0; c < parts.Length; c++) edits.Add(((ulong)id, c + 101), parts[c]);
        }
        var additions = new List<DowngradePartitionRewriter.Addition>();
        foreach (long id in added)
        {
            if (pointRecords.TryGetValue(id, out var modern))
            {
                for (int c = 0; c < modern.Length; c++) edits.Add(((ulong)nodeIds[id], c + 101), modern[c]);
                continue;
            }
            var parts = newElementRecords.GetValueOrDefault(id) ?? previous.Records[id];
            var header = RewriteParents(parts[0], previous.Decode(parts[0])!, "m_regenOnly",
                ids => ids.Where(value => retained.Contains(value) || IsRetained(value)));
            if (header is null || previous.Decode(header) is null)
                throw new InvalidDataException("A restored analytical element has an invalid regeneration list.");
            byte[] body = parts[1];
            if (assets.TryGetValue(id, out long asset) && previous.Block(id) is { } model &&
                Id(model, "AnalyticalModel", "m_structuralAssetId") is long oldAsset && oldAsset != asset)
            {
                var field = PayloadSpan.Find(body, 2, model.QueueStart[0], targetSchema,
                    BinaryPrimitives.ReadUInt16LittleEndian(body), "m_structuralAssetId");
                if (field is not { } range || range.End - range.Start != 4 || previous.Decode(header) is not { } decoded)
                    throw new InvalidDataException("Cannot write the current material asset to a legacy analytical element.");
                body = body.ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(range.Start), checked((int)asset));
                if (oldAsset > 0)
                    header = RewriteParents(header, decoded, "m_deletion",
                        ids => ids.Where(value => value != oldAsset || asset > 0).Select(value => value == oldAsset ? checked((int)asset) : value)
                            .Distinct().Order()) ?? throw new InvalidDataException("Invalid analytical material dependency.");
                if (previous.Decode(body) is null || previous.Decode(header) is null)
                    throw new InvalidDataException("Cannot verify the restored analytical material dependency.");
            }
            byte[][] revised = [header, body, parts[2]];
            if (nodeIds.Count != 0)
            {
                for (int c = 0; c < revised.Length; c++)
                {
                    if (previous.Decode(revised[c]) is not { } decoded)
                        throw new InvalidDataException("Cannot read a restored analytical dependency.");
                    revised[c] = revised[c].ToArray();
                    RemapIds(revised[c], decoded, nodeIds, sizeof(int));
                    if (c == 2 && nodeIds.TryGetValue(id, out long newId))
                    {
                        var tag = decoded.Captures.SingleOrDefault(f => IsGeometryOwner(f, id));
                        if (IsGeometryOwner(tag, id)) WriteInt(revised[c], tag, newId);
                    }
                }
            }
            if (nodeIds.TryGetValue(id, out long replacement))
            {
                for (int c = 0; c < revised.Length; c++) edits.Add(((ulong)replacement, c + 101), revised[c]);
            }
            else additions.Add(new((ulong)id, revised));
        }
        AddRows(previous, targetSchema, replacements, added.Where(id => !nodeIds.ContainsKey(id)).ToArray(), currentRows,
            currentRows.Count == 0 ? null : DowngradeElemTableRewriter.Rewrite(sourceTable, sourceSchema, targetSchema),
            generatedSlabs.Where(pair => retained.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value.Physical));

        return new Result(new(additions, edits),
            ordered.Where(c => !c.Panel).Select(c => c.Member).ToArray(),
            ordered.Where(c => c.Panel).Select(c => c.Member).ToArray(),
            ordered.SelectMany(c => c.Openings.Select(id => new RestoredOpening(id, c.Member.OutputElementId))).ToArray(),
            ordered.Where(c => !c.Panel).SelectMany(c => c.Supports).ToArray(),
            ordered.Where(c => c.Panel).SelectMany(c => c.Supports).ToArray(),
            ordered.SelectMany(c => c.Instances).ToArray(),
            relocated.Select(n => new RestoredNode(n.Point, n.Host)).ToArray(), lineLoads.ToArray());

        byte[] Read(string name) => PagedGzipStream.Read(root, "Global", name)
            ?? throw new InvalidDataException($"The historical project lacks Global/{name}.");

        bool SameElement(long id) => previous.Rows.TryGetValue(id, out var old) && current.Rows.TryGetValue(id, out var now) &&
            old.OriginalId == now.OriginalId && old.CreationDate == now.CreationDate;

        bool IsRetained(long id) => (current.Rows.ContainsKey(id) || current.Records.ContainsKey(id)) && !dropped.Contains((ulong)id);

        bool MatchLineLoad(long id, Restored member)
        {
            if (!SameElement(id) || previous.Class(id) != "LineLoad" ||
                !OwnedBy(current, id, -1) || !OwnedBy(previous, id, -1) ||
                current.Block(id) is not { } now || previous.Block(id) is not { } before ||
                !Ids(now, "ElemPick", "m_elemId").SequenceEqual([member.SourceElementId]) ||
                !Ids(before, "ElemPick", "m_elemId").SequenceEqual([member.OutputElementId]) ||
                Id(now, "ElemPick", "m_type") != 0 || Id(before, "ElemPick", "m_type") != 1 ||
                !Ids(now, "ElemPick", "m_tags").SequenceEqual([0L]) ||
                !Ids(before, "ElemPick", "m_tags").SequenceEqual([1L, 1L]) ||
                !WholeEdgePick(now) || !WholeEdgePick(before) ||
                Ids(now, "ForeignElemRef", "m_id").Any(value => value != -1) ||
                Ids(before, "ForeignElemRef", "m_id").Any(value => value != -1) ||
                Id(now, "LineLoad", "m_sketchPlaneId") != -1 || Id(before, "LineLoad", "m_sketchPlaneId") != -1)
                return false;
            if (Axis(current, now, "LineLoad", "m_oCurve") is { Length: > 0 } curve &&
                !CoordinatesAgree(curve, Axis(current, current.Block(member.SourceElementId)!, "AnalyticalMember", "m_oCurve")))
                return false;

            return new[] { "m_force_1", "m_force_2", "m_moment_1", "m_moment_2" }.All(field =>
                       Reals(now, "LineLoad", field) is { Length: 3 } values &&
                       values.SequenceEqual(Reals(before, "LineLoad", field))) &&
                   new[] { "m_xVec", "m_yVec", "m_zVec" }.All(field =>
                       Reals(now, "LoadBCBase", field).SequenceEqual(Reals(before, "LoadBCBase", field))) &&
                   new[] { "m_loadCaseId", "m_symbolId", "m_isReaction" }.All(field =>
                       Ids(now, "LoadBase", field).SequenceEqual(Ids(before, "LoadBase", field))) &&
                   Parameters(now).SequenceEqual(Parameters(before));
        }

        NewSlab? TryBuildSlab(long id, long physical, out byte[][] panelRecords)
        {
            panelRecords = [];
            if (!dropped.Contains((ulong)id) || previous.Rows.ContainsKey(id) || !OwnedBy(current, id, -1) ||
                !IsRetained(physical) || current.Class(physical) != "Floor" ||
                current.Block(physical) is not { } floor || current.Block(id) is not { } panel ||
                Id(panel, "AnalyticalElement", "m_structuralRole") != 5 ||
                Id(panel, "AnalyticalSurfaceBase", "m_sketchId") != -1 ||
                Contours(current, panel, "AnalyticalSurfaceBase", "m_contourLoops") is not [var outer]) return null;
            var openingIds = Ids(panel, "AnalyticalPanel", "m_openingsIds");
            if (openingIds.Distinct().Count() != openingIds.Length) return null;
            var loops = new List<DirectedEdge[]> { outer };
            foreach (long opening in openingIds)
            {
                if (current.Class(opening) != "AnalyticalOpening" || current.Block(opening) is not { } hole ||
                    Id(hole, "AnalyticalOpening", "m_panelId") != id ||
                    Contours(current, hole, "AnalyticalSurfaceBase", "m_contourLoops") is not [var contour]) return null;
                loops.Add(contour);
            }
            long type = Id(floor, "Floor", "m_floorAttributesId"), sketch = Id(floor, "ExtrusionHelper", "m_sketchId");
            long material = Id(panel, "AnalyticalElement", "m_materialId");
            if (!SameElement(type) || !SameElement(material) || !IsRetained(material) || !IsRetained(sketch) ||
                current.Block(type) is not { } section || previous.Block(type) is not { } historicalSection ||
                !SamePanelSection(panel, section, material) || !SamePanelSection(panel, historicalSection, material)) return null;

            var hubs = Ids(panel, "ConnectorId", "m_id").Select(hub => (Hub: hub, Owner: id))
                .Concat(openingIds.SelectMany(owner => Ids(current.Block(owner)!, "ConnectorId", "m_id")
                    .Select(hub => (Hub: hub, Owner: owner)))).ToArray();
            if (hubs.Select(pair => pair.Hub).Distinct().Count() != hubs.Length) return null;
            var currentNodes = new Dictionary<long, (long Point, double[] Coordinates)>();
            foreach (var (hub, owner) in hubs)
            {
                if (current.Class(hub) != "Hub" || current.Block(hub) is not { } node || !IsRetained(hub) ||
                    !Ids(node, "ConnectorId", "m_id").SequenceEqual([owner])) return null;
                long point = Id(node, "HubByPointCell", "m_pointId");
                if (!OwnedBy(current, point, hub) || !IsRetained(point) || current.Class(point) != "ReferencePoint" ||
                    current.Block(point) is not { } pointBody || Ids(pointBody, "GeomRef", "m_elemId").Any(v => v > 0) ||
                    Point(current, point) is not { } coordinates) return null;
                currentNodes.Add(hub, (point, coordinates));
            }
            long spanDirection = Id(floor, "LineSystemCell", "m_directionId");
            var sketchCurves = current.Rows.Values.Where(row => row.OwningId == sketch && row.Id != spanDirection &&
                    IsRetained(row.Id) &&
                    current.Class(row.Id) == "CurveElem").Select(row => (row.Id, Edge: SketchEdge(current, row.Id))).ToArray();
            if (sketchCurves.Length != loops.Sum(loop => loop.Length) || sketchCurves.Any(curve => curve.Edge is null))
                return null;

            foreach (var candidate in oldModels.SelectMany(group => group).OrderBy(row => row.Id))
            {
                long old = candidate.Id, owner = candidate.OwningId;
                if (previous.Class(old) != "AnalyticalModelSlab" || previous.Block(old) is not { } template ||
                    previous.Block(owner) is not { } oldFloor || Id(oldFloor, "Floor", "m_floorAttributesId") != type ||
                    Id(oldFloor, "Element", "m_createdPhaseId") != Id(floor, "Element", "m_createdPhaseId") ||
                    Id(template, "AnalyticalFloorCell", "m_analyzesAs") != Id(panel, "AnalyticalElement", "m_analyzeAs") ||
                    Id(template, "AnalyticalModel", "m_isAnalyticalGeometryInvalid") != 0 ||
                    Id(template, "AnalyticalModel", "m_structuralAssetId") is not (> 0 and var asset) || !IsRetained(asset) ||
                    Ids(template, "AnalyticalSurfaceCell", "m_excludedOpenings").Length != 0 ||
                    template.Captures.Any(capture => capture.DeclaringClass == "AnalyticalChainRef" ||
                        capture is { DeclaringClass: "AnalyticalModelCell", Field: "m_oTrf", TargetQueueIndex: not null }) ||
                    Reals(template, "std::pair< int, XYZ >", "second").Any(value => value != 0))
                    continue;
                var oldLoops = Contours(previous, template, "AnalyticalSurfaceCell", "m_adjustedLoops");
                if (FindSlabPlacement(oldLoops, loops) is not { } placement) continue;
                var oldSketch = Id(oldFloor, "ExtrusionHelper", "m_sketchId");
                if (oldSketch <= 0) continue;
                var map = new Dictionary<long, long> { [old] = id, [owner] = physical, [oldSketch] = sketch };
                var refs = template.Captures.Where(c => c.IsElementId && c.Integer > 0 &&
                    c.DeclaringClass == "std::pair< int, ElementId >" && c.Field == "second")
                    .Select(c => c.Integer).Distinct().ToArray();
                if (refs.Length != oldLoops.Sum(loop => loop.Length)) continue;
                foreach (long curve in refs)
                {
                    if (!OwnedBy(previous, curve, oldSketch) || SketchEdge(previous, curve) is not { } original) break;
                    var moved = placement.Edge(original);
                    var found = sketchCurves.Where(part => SketchEdgesAgree(moved, part.Edge)).Take(2).ToArray();
                    if (found is not [var match] || map.ContainsValue(match.Id)) break;
                    map.Add(curve, match.Id);
                }
                if (refs.Any(curve => !map.ContainsKey(curve))) continue;

                var nodeIds = new List<long>();
                var originalHubs = Ids(template, "ConnectorId", "m_id");
                if (originalHubs.Length != currentNodes.Count) continue;
                foreach (long hub in originalHubs)
                {
                    if (previous.Block(hub) is not { } body || !Ids(body, "ConnectorId", "m_id").SequenceEqual([old]) ||
                        Point(previous, hub) is not { } position) break;
                    long point = Id(body, "HubByPointCell", "m_pointId");
                    if (!OwnedBy(previous, point, hub) || previous.Block(point) is not { } pointBody ||
                        Ids(pointBody, "GeomRef", "m_elemId").Any(v => v > 0) ||
                        !SamePoint(previous, hub, previous, point)) break;
                    var target = placement.Point(position);
                    var matches = currentNodes.Where(pair => CoordinatesAgree(target, pair.Value.Coordinates)).Take(2).ToArray();
                    if (matches is not [var match] || map.ContainsValue(match.Key)) break;
                    map.Add(hub, match.Key);
                    map.Add(point, match.Value.Point);
                    nodeIds.AddRange([hub, point]);
                }
                if (nodeIds.Count != 2 * currentNodes.Count) continue;

                var allowed = map.Values.ToHashSet();
                var nodeRecords = new Dictionary<long, byte[][]>();
                foreach (long node in nodeIds)
                {
                    if (PlaceRecords(node, false) is not { } placed) break;
                    nodeRecords.Add(map[node], placed);
                }
                if (nodeRecords.Count != nodeIds.Count || PlaceRecords(old, true) is not { } records ||
                    previous.Decode(records[1]) is not { } placedBody || previous.Decode(records[2]) is not { } placedGeometry ||
                    !SlabLoopsAgree(Contours(previous, placedBody, "AnalyticalSurfaceCell", "m_adjustedLoops"), loops))
                    continue;
                panelRecords = records;
                return new(owner, physical, placedBody, placedGeometry, nodeRecords);

                byte[][]? PlaceRecords(long original, bool surface)
                {
                    var result = new byte[3][];
                    for (int c = 0; c < result.Length; c++)
                    {
                        if (previous.Records.GetValueOrDefault(original)?[c] is not { } record ||
                            previous.Decode(record, captureArchiveKeys: true) is not { ArchiveKeys: { } keys } walk)
                            return null;
                        var ownedKeys = keys.Where(key => key.Owned).Select(key => key.Key).ToArray();
                        if (ownedKeys.Distinct().Count() != ownedKeys.Length ||
                            keys.Any(key => !ownedKeys.Contains(key.Key))) return null;
                        var bytes = record.ToArray();
                        RemapIds(bytes, walk, map, sizeof(int));
                        var ownerTag = walk.Captures.SingleOrDefault(field => IsGeometryOwner(field, original));
                        if (IsGeometryOwner(ownerTag, original)) WriteInt(bytes, ownerTag, map[original]);
                        if (!PlaceSlabGeometry(bytes, walk, previous.Walker, placement, surface) ||
                            previous.Decode(bytes) is not { } rewritten ||
                            rewritten.Captures.Any(field => field.IsElementId && field.Integer > 0 &&
                                !allowed.Contains(field.Integer) && !(IsRetained(field.Integer) && SameElement(field.Integer))))
                            return null;
                        if (c == 0)
                        {
                            foreach (string list in new[] { "m_deletion", "m_regenOnly", "m_appearanceParents" })
                            {
                                if (RewriteParents(bytes, rewritten, list, ids => ids.Distinct().Order()) is not { } ordered ||
                                    previous.Decode(ordered) is not { } checkedHeader) return null;
                                bytes = ordered;
                                rewritten = checkedHeader;
                            }
                        }
                        result[c] = bytes;
                    }
                    return result;
                }
            }
            return null;
        }

        bool CanRestore(long id, HashSet<long> available)
        {
            bool fromCurrent = newElementRecords.TryGetValue(id, out var records);
            bool RetainedReference(long reference) => IsRetained(reference) && (fromCurrent || SameElement(reference));
            if (!(fromCurrent ? current.Rows : previous.Rows).TryGetValue(id, out var row) || IsRetained(id) ||
                !fromCurrent && current.Rows.ContainsKey(id) && !SameElement(id) || row.PartitionId != 0 ||
                row.OwningId > 0 && !available.Contains(row.OwningId) && !RetainedReference(row.OwningId))
                return false;
            for (int channel = 101; channel <= 103; channel++)
            {
                var block = records is null ? previous.Block(id, channel) : previous.Decode(records[channel - 101]);
                if (block is null || block.Captures.Any(c =>
                        c.IsElementId && c.Integer > 0 && !(c.DeclaringClass == "ElementParents" && c.Field == "m_regenOnly") &&
                        !available.Contains(c.Integer) && !RetainedReference(c.Integer))) return false;
            }
            return true;
        }

        bool SameProperties(WideBlockWalker.Walk member, WideBlockWalker.Walk owner,
            WideBlockWalker.Walk oldOwner, bool column, out long asset)
        {
            asset = -1;
            long symbol = Id(owner, "InstInfoBase", "m_symbolId");
            long section = Id(member, "AnalyticalMember", "m_sectionType");
            long material = Id(member, "AnalyticalElement", "m_materialId");
            static long PhysicalMaterial(WideBlockWalker.Walk w)
            {
                var values = w.Captures.Zip(w.Captures.Skip(1)).Where(pair =>
                    pair.First is { DeclaringClass: "NamedParam", Field: "m_elemId", IsElementId: true } &&
                    pair.Second is { DeclaringClass: "NamedParam", Field: "m_paramId",
                        Integer: (int)BuiltInParameter.STRUCTURAL_MATERIAL_PARAM } &&
                    pair.First.QueueIndex == pair.Second.QueueIndex).Select(pair => pair.First.Integer).ToArray();
                return values is [var materialId] ? materialId : -1;
            }
            if (symbol <= 0 || Id(oldOwner, "InstInfoBase", "m_symbolId") != symbol ||
                PhysicalMaterial(owner) != material || PhysicalMaterial(oldOwner) != material ||
                !SameElement(symbol) || !SameElement(section) || !SameElement(material) ||
                current.Block(symbol) is not { } currentSymbol || previous.Block(symbol) is not { } oldSymbol ||
                current.Block(material) is not { } currentMaterial || previous.Block(material) is not { } oldMaterial ||
                Id(currentMaterial, "Material", "m_structuralPropertySetId") != Id(oldMaterial, "Material", "m_structuralPropertySetId"))
                return false;
            asset = Id(currentMaterial, "Material", "m_structuralPropertySetId");
            if (asset != -1 && !(asset > 0 && IsRetained(asset) && current.Class(asset) == "PropertySetElement")) return false;

            long Master(WideBlockWalker.Walk b) => Id(b, "FamilySymbol", "m_masterId") is > 0 and long id ? id : symbol;
            if (Master(currentSymbol) != section || Master(oldSymbol) != section) return false;

            return SameTransform(owner, oldOwner) && Reals(member, "AnalyticalMember", "m_crossSectionRotation") is [var roll] &&
                (roll == 0 || column && Math.Abs(Math.Abs(roll) - Math.PI) <= 1e-10 &&
                    HasHalfTurnSymmetry(current, member));
        }

        bool SamePanel(long source, long host, WideBlockWalker.Walk panel, WideBlockWalker.Walk legacy,
            WideBlockWalker.Walk owner, WideBlockWalker.Walk oldOwner, bool wall, out long asset, out long[] openings)
        {
            openings = Ids(panel, "AnalyticalPanel", "m_openingsIds");
            asset = Id(legacy, "AnalyticalModel", "m_structuralAssetId");
            string hostClass = wall ? "SWall" : "Floor";
            string typeClass = wall ? "VWall" : "Floor";
            string typeField = wall ? "m_WallAttributesId" : "m_floorAttributesId";
            long type = Id(owner, typeClass, typeField);
            long material = Id(panel, "AnalyticalElement", "m_materialId");
            if (current.Class(host) != hostClass || previous.Class(host) != hostClass ||
                type <= 0 || type != Id(oldOwner, typeClass, typeField) || !SameElement(type) ||
                material <= 0 || !IsRetained(material) || !SameElement(material) ||
                asset <= 0 || !IsRetained(asset) || !SameElement(asset) || current.Class(asset) != "PropertySetElement" ||
                current.Block(type) is not { } currentType || previous.Block(type) is not { } oldType ||
                Id(panel, "AnalyticalElement", "m_structuralRole") != (wall ? 6 : 5) ||
                Id(panel, "AnalyticalElement", "m_analyzeAs") != (wall
                    ? Id(legacy, "AnalyticalModelWall", "m_analyzeAs")
                    : Id(legacy, "AnalyticalFloorCell", "m_analyzesAs")) ||
                openings.Distinct().Count() != openings.Length ||
                Id(panel, "AnalyticalSurfaceBase", "m_sketchId") != -1 ||
                !SamePanelSection(panel, currentType, material) || !SamePanelSection(panel, oldType, material)) return false;

            var outer = Contours(current, panel, "AnalyticalSurfaceBase", "m_contourLoops");
            var adjusted = Contours(previous, legacy, "AnalyticalSurfaceCell", "m_adjustedLoops");
            if (outer is not [var boundary] || adjusted.Length != openings.Length + 1 ||
                !LoopsAgree(boundary, adjusted[0])) return false;
            var remaining = adjusted.Skip(1).ToList();
            foreach (long id in openings)
            {
                if (openingPanels.GetValueOrDefault(id) != source || current.Block(id) is not { } opening ||
                    Id(opening, "AnalyticalSurfaceBase", "m_sketchId") != -1 ||
                    Contours(current, opening, "AnalyticalSurfaceBase", "m_contourLoops") is not [var hole] ||
                    remaining.Where(loop => LoopsAgree(hole, loop)).Take(2).ToArray() is not [var match]) return false;
                remaining.Remove(match);
            }
            return true;
        }

        bool MatchNodes(long source, WideBlockWalker.Walk member, long old, WideBlockWalker.Walk legacy, bool panel,
            long[] openings, HashSet<long> resources, HashSet<long> peers, List<AttachedNode> attachedNodes)
        {
            var modernLinks = Ids(member, "ConnectorId", "m_id").Select(hub => (hub, source))
                .Concat(openings.SelectMany(id => Ids(current.Block(id)!, "ConnectorId", "m_id").Select(hub => (hub, id))))
                .ToArray();
            long[] from = modernLinks.Select(link => link.hub).ToArray(), to = Ids(legacy, "ConnectorId", "m_id");
            if (from.Length != to.Length || from.Distinct().Count() != from.Length || to.Distinct().Count() != to.Length)
                return false;
            if (panel)
            {
                if (from.Length < 3) return false;
                var ordered = new long[from.Length];
                for (int i = 0; i < ordered.Length; i++)
                {
                    if (to.Where(id => SamePoint(current, from[i], previous, id)).ToArray() is not [var hub]) return false;
                    ordered[i] = hub;
                }
                if (ordered.Distinct().Count() != ordered.Length) return false;
                to = ordered;
            }
            else if (from.Length != 2 ||
                !Ids(member, "AnalyticalMemberEndConnectorPosition", "m_endIndex").SequenceEqual([0L, 1L]) ||
                !Ids(legacy, "AnalyticalEndConnectorPosition", "m_endIndex").SequenceEqual([0L, 1L])) return false;
            for (int end = 0; end < from.Length; end++)
            {
                if (current.Class(from[end]) != "Hub" || previous.Class(to[end]) != "Hub" ||
                    current.Block(from[end]) is not { } modernHub || previous.Block(to[end]) is not { } oldHub) return false;
                long[] modernPeers = Ids(modernHub, "ConnectorId", "m_id"), oldPeers = Ids(oldHub, "ConnectorId", "m_id");
                if (!modernPeers.Contains(modernLinks[end].Item2) || !oldPeers.Contains(old) ||
                    !modernPeers.Select(id => oldReferences.GetValueOrDefault(id, -1)).Order().SequenceEqual(oldPeers.Order())) return false;
                long modernPoint = Id(modernHub, "HubByPointCell", "m_pointId"), oldPoint = Id(oldHub, "HubByPointCell", "m_pointId");
                if (current.Class(modernPoint) != "ReferencePoint" || previous.Class(oldPoint) != "ReferencePoint") return false;
                bool hasPanelAttachment = false;
                if (panel)
                {
                    if (current.Block(modernPoint) is not { } point) return false;
                    hasPanelAttachment = Ids(point, "GeomRef", "m_elemId").Any(id => id > 0);
                }
                if (hasPanelAttachment || !SamePoint(current, modernPoint, previous, oldPoint))
                {
                    var attachment = RestoreAttachment(from[end], modernPoint, to[end], oldPoint, peers);
                    if (attachment is null) return false;
                    attachedNodes.Add(attachment);
                }
                peers.UnionWith(modernPeers.Select(PanelOrSelf));
                resources.Add(to[end]);
                resources.Add(oldPoint);
            }
            return true;
        }

        AttachedNode? RestoreAttachment(long hub, long point, long oldHub, long oldPoint, HashSet<long> peers)
        {
            if (!IsRetained(hub) || !IsRetained(point) ||
                !OwnedBy(current, hub, -1) || !OwnedBy(current, point, hub) ||
                !OwnedBy(previous, oldHub, -1) || !OwnedBy(previous, oldPoint, oldHub) ||
                current.Block(point) is not { } node || Point(current, point) is not { } position ||
                Id(node, "OwnedPointCell", "m_ownerId") != hub ||
                Ids(node, "ForeignElemRef", "m_id").Any(id => id != -1) ||
                Ids(node, "GeomRef", "m_elemId") is not [-1, var host] ||
                Ids(node, "GeomRef", "m_geomTag") is not [-1, var sourceTag] ||
                Ids(node, "GeomRef", "m_subTag") is not [-1, -1] ||
                Ids(node, "GeomRef", "m_ownerDBViewId") is not [-1, -1] ||
                Ids(node, "GeomRef", "m_flags") is not [0, 0] ||
                Ids(node, "GeomRef", "m_isLazyRef") is not [0, 0] ||
                node.Captures.Any(c => c is { DeclaringClass: "GeomRef", Field: "m_intermediateTags" } && c.Integer != 0) ||
                !oldReferences.TryGetValue(host, out long restoredHost)) return null;
            long legacyTag;
            if (FindSlot(node, current, "PointOnCurveElementData", out _) &&
                Id(node, "PointLocationOnCurve", "m_measurementType") == 2 &&
                Id(node, "PointLocationOnCurve", "m_measureFrom") == 1 &&
                Reals(node, "PointLocationOnCurve", "m_measurementValue") is [>= 0 and <= 1 and var fraction])
            {
                var edge = TaggedEdge(current, host, sourceTag);
                if (edge is null || !CoordinatesAgree(position, edge.At(fraction)) ||
                    previous.Block(restoredHost, 103) is not { } geometry ||
                    GeometryTags(geometry).Where(c => EdgesAgree(edge, ReadEdge(previous.Walker, geometry, c.QueueIndex)))
                        .ToArray() is not [var matched]) return null;
                if (current.Class(host) == "AnalyticalMember" &&
                    (edge.Arc is not null || current.Block(host) is not { } modern ||
                     previous.Block(restoredHost) is not { } legacy ||
                     !CoordinatesAgree([.. edge.Start, .. edge.End], Axis(current, modern, "AnalyticalMember", "m_oCurve")) ||
                     !CoordinatesAgree([.. edge.Start, .. edge.End], Axis(previous, legacy, "AnalyticalCurveCell", "m_oAdjustCurve"))))
                    return null;
                legacyTag = matched.Integer;
            }
            else if (current.Class(host) == "AnalyticalPanel" &&
                FindSlot(node, current, "PointOnFaceRef", out _) &&
                current.Block(host, 103) is { } sourceGeometry && previous.Block(restoredHost, 103) is { } targetGeometry &&
                FindSlot(sourceGeometry, current, "Face", out int sourceFace) &&
                FindSlot(targetGeometry, previous, "Face", out int targetFace))
            {
                var from = FacePlane(sourceGeometry, sourceFace);
                var to = FacePlane(targetGeometry, targetFace);
                if (from.Length != 10 || !CoordinatesAgree(from, to) ||
                    !CoordinatesAgree(position, Reals(node, "PointOnFaceRef", "m_xyzPt")) ||
                    Reals(node, "PointOnFaceRef", "m_uv") is not [var u, var v] ||
                    !CoordinatesAgree(position, Enumerable.Range(0, 3).Select(i => from[i] + u * from[i + 3] + v * from[i + 6]).ToArray()) ||
                    GeometryTags(sourceGeometry).SingleOrDefault(c => c.QueueIndex == sourceFace).Integer != sourceTag ||
                    GeometryTags(targetGeometry).Where(c => c.QueueIndex == targetFace).ToArray() is not [var matched])
                    return null;
                legacyTag = matched.Integer;
            }
            else return null;
            var tags = node.Captures.Where(c => c is { DeclaringClass: "GeomRef", Field: "m_geomTag" }).ToArray();
            if (tags is not [_, { Offset: >= 0 } tag]) return null;

            // Keep the current point, its constraint and its cache. Only the IDs and the target curve's tag change.
            var preserved = new byte[3][];
            for (int channel = 101; channel <= 103; channel++)
            {
                if (current.Block(point, channel) is not { } block) return null;
                var data = current.Records[point][channel - 101].ToArray();
                foreach (var reference in block.Captures.Where(c => c.IsElementId && c.Integer > 0))
                {
                    if (oldReferences.ContainsKey(reference.Integer)) peers.Add(PanelOrSelf(reference.Integer));
                    else if (!IsRetained(reference.Integer)) return null;
                }
                RemapIds(data, block, oldReferences, sourceWidth);
                if (channel == 102)
                {
                    WriteInt(data, tag, legacyTag);
                    if (!UseLegacyPointCells(data, block)) return null;
                }
                if (transcoder.Payload(data, 0, data.Length, out _) is not { } payload || previous.Decode(payload) is null) return null;
                preserved[channel - 101] = payload;
            }
            var result = previous.Decode(preserved[1])!;
            if (Ids(result, "GeomRef", "m_elemId") is not [-1, var target] || target != restoredHost ||
                Id(result, "OwnedPointCell", "m_ownerId") != hub ||
                Ids(result, "GeomRef", "m_geomTag") is not [-1, var writtenTag] || writtenTag != legacyTag)
                return null;
            return new(oldHub, oldPoint, hub, point, restoredHost, preserved);
        }

        static bool OwnedBy(Snapshot snapshot, long id, long owner) =>
            snapshot.Rows.TryGetValue(id, out var row) && row.PartitionId == 0 && row.OwningId == owner;

        bool UseLegacyPointCells(byte[] data, WideBlockWalker.Walk block)
        {
            foreach (var cell in block.Captures.Where(c => c is { DeclaringClass: "CellList", Field: "m_cells", TargetQueueIndex: not null }))
            {
                if (!sourceClasses.TryGetValue((int)cell.Integer, out var derived)) return false;
                string? expected = derived.Name switch
                {
                    "HubOwnedPointCellEx" => "HubOwnedPointCell",
                    "AnalyticalLevelAssociationCell" => "LevelAssociationCell",
                    "AnalyticalReferencePointGridNetTrackerCell" => "ReferencePointGridNetTrackerCell",
                    _ => null,
                };
                if (expected is null) continue;
                if (cell.Offset < 0 || derived.Fields.Any(f => f.Stored) ||
                    !sourceClasses.TryGetValue(derived.Base, out var parent) || parent.Name != expected) return false;
                BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(cell.Offset), checked((ushort)parent.Id));
            }
            return true;
        }

        bool MatchSupport(long id, long source, long old, bool line, double[] axis,
            WideBlockWalker.Walk modern, WideBlockWalker.Walk legacy,
            out long instance)
        {
            instance = Id(modern, "BoundaryConditions", "m_instanceId");
            long end = Id(modern, "LinearSubPick", "m_subTag");
            if (!SameElement(id) || !SameElement(instance) || current.Class(instance) != "FamilyInstance" ||
                previous.Class(instance) != "FamilyInstance" || previous.Rows[instance].OwningId != id ||
                !dropped.Contains((ulong)instance) || Id(legacy, "BoundaryConditions", "m_instanceId") != instance ||
                !Ids(modern, "ElemPick", "m_elemId").SequenceEqual([source]) ||
                !Ids(legacy, "ElemPick", "m_elemId").SequenceEqual([old]) ||
                Id(modern, "BoundaryConditions", "m_type") != (line ? 1 : 0) ||
                Ids(modern, "ForeignElemRef", "m_id").Any(value => value != -1) ||
                Ids(legacy, "ForeignElemRef", "m_id").Any(value => value != -1)) return false;
            if (line)
            {
                long tag = Id(legacy, "ElemPick", "m_tags");
                if (!WholeEdgePick(modern) || !WholeEdgePick(legacy) || Id(legacy, "ElemPick", "m_type") != 1 ||
                    TaggedEdge(previous, old, tag) is not { } edge ||
                    !EdgesAgree(edge, TaggedEdge(previous, id, 0)) || !EdgesAgree(edge, TaggedEdge(current, id, 0)))
                    return false;
                long pick = Id(modern, "ElemPick", "m_type");
                if (pick == 1)
                {
                    if (!EdgesAgree(edge, TaggedEdge(current, source, Id(modern, "ElemPick", "m_tags")))) return false;
                }
                else if (pick != 0 || Ids(modern, "ElemPick", "m_tags").Length != 0 ||
                    !MatchesOpeningEdge(source, old, tag, edge)) return false;
            }
            else if (end is not (0 or 1) || Id(legacy, "LinearSubPick", "m_subTag") != end ||
                Point(current, id) is not { } point || !CoordinatesAgree(point, axis.Skip(3 * (int)end).Take(3).ToArray()) ||
                !SamePoint(current, id, previous, id)) return false;
            return CaptureValues(modern, "BoundaryConditions", "m_instanceId")
                       .SequenceEqual(CaptureValues(legacy, "BoundaryConditions", "m_instanceId")) &&
                CaptureValues(modern, "LoadBCBase", "m_oPick").SequenceEqual(CaptureValues(legacy, "LoadBCBase", "m_oPick")) &&
                Parameters(modern).SequenceEqual(Parameters(legacy));
        }

        bool MatchesOpeningEdge(long source, long old, long tag, DirectedEdge edge)
        {
            // Revit upgrades an opening-edge pick to a panel pick with no geometry tag.
            if (current.Class(source) != "AnalyticalPanel" ||
                (generatedSlabs.GetValueOrDefault(old)?.Body ?? previous.Block(old)) is not { } archived) return false;
            var original = Contours(previous, archived, "AnalyticalSurfaceCell", "m_adjustedLoops").Skip(1)
                .SelectMany(loop => loop).Where(e => e.Tag == tag).Take(2).ToArray();
            if (original is not [var restoredEdge] || !EdgesAgree(edge, restoredEdge)) return false;
            return openingPanels.Where(pair => pair.Value == source)
                .SelectMany(pair => Contours(current, current.Block(pair.Key)!, "AnalyticalSurfaceBase", "m_contourLoops"))
                .SelectMany(loop => loop).Where(e => EdgesAgree(edge, e)).Take(2).Count() == 1;
        }

        bool TryConvertLineSupport(long id, long source, long old, long physical, WideBlockWalker.Walk support,
            WideBlockWalker.Walk legacyPanel, out long instance)
        {
            instance = Id(support, "BoundaryConditions", "m_instanceId");
            if (instance <= 0 || previous.Rows.ContainsKey(id) || previous.Rows.ContainsKey(instance) ||
                previous.Records.ContainsKey(id) || previous.Records.ContainsKey(instance) ||
                !dropped.Contains((ulong)id) || !dropped.Contains((ulong)instance) ||
                !OwnedBy(current, id, -1) || !OwnedBy(current, instance, id) ||
                current.Class(instance) != "FamilyInstance" || current.Block(instance) is not { } marker ||
                Id(marker, "InsertableInst", "m_hostId") != id ||
                Id(support, "BoundaryConditions", "m_type") != 1 || !WholeEdgePick(support) ||
                !Ids(support, "ElemPick", "m_elemId").SequenceEqual([source]) ||
                Ids(support, "ForeignElemRef", "m_id").Any(value => value != -1) ||
                TaggedEdge(current, id, 0) is not { } edge) return false;

            long panel = PanelOrSelf(source);
            long pick = Id(support, "ElemPick", "m_type");
            var legacyLoops = Contours(previous, legacyPanel, "AnalyticalSurfaceCell", "m_adjustedLoops");
            bool inner = source != panel || pick == 0;
            var matches = (inner ? legacyLoops.Skip(1) : legacyLoops.Take(1)).SelectMany(loop => loop)
                .Where(candidate => EdgesAgree(edge, candidate)).Take(2).ToArray();
            if (matches is not [{ Tag: >= 0 and var tag }] ||
                !EdgesAgree(edge, TaggedEdge(previous, generatedSlabs.GetValueOrDefault(old)?.Geometry ?? previous.Block(old, 103), tag)))
                return false;
            if (pick == 1)
            {
                if (!EdgesAgree(edge, TaggedEdge(current, source, Id(support, "ElemPick", "m_tags")))) return false;
            }
            else if (pick != 0 || source != panel || Ids(support, "ElemPick", "m_tags").Length != 0 ||
                !MatchesOpeningEdge(panel, old, tag, edge)) return false;

            var map = new Dictionary<long, long> { [source] = old, [panel] = old };
            if (ConvertRecords(id) is not { } supportParts || ConvertRecords(instance) is not { } markerParts ||
                previous.Decode(supportParts[1]) is not { } converted ||
                RewriteEdgePick(supportParts[1], converted, tag) is not { } body ||
                previous.Decode(body) is not { } bound ||
                Id(bound, "ElemPick", "m_elemId") != old || Id(bound, "ElemPick", "m_type") != 1 ||
                Id(bound, "ElemPick", "m_tags") != tag || !WholeEdgePick(bound) ||
                Id(bound, "BoundaryConditions", "m_instanceId") != instance ||
                !SameFields("BoundaryConditions", "m_instanceId") || !SameFields("LoadBCBase", "m_oPick") ||
                !Parameters(bound).SequenceEqual(Parameters(support)) ||
                previous.Decode(supportParts[0]) is not { } decodedHeader ||
                RewriteParents(supportParts[0], decodedHeader, "m_regenOnly",
                    ids => ids.Append(checked((int)physical)).Distinct().Order()) is not { } header) return false;

            newElementRecords.Add(id, [header, body, supportParts[2]]);
            newElementRecords.Add(instance, markerParts);
            return true;

            bool SameFields(string type, string exclude)
            {
                var fields = CaptureValues(bound, type, exclude).ToArray();
                var keys = fields.Select(field => field.Key).ToHashSet(StringComparer.Ordinal);
                return fields.SequenceEqual(CaptureValues(support, type, exclude).Where(field => keys.Contains(field.Key)));
            }

            byte[][]? ConvertRecords(long owner)
            {
                var result = new byte[3][];
                for (int i = 0; i < result.Length; i++)
                {
                    if (current.Block(owner, i + 101) is not { } walk) return null;
                    var bytes = current.Records[owner][i].ToArray();
                    RemapIds(bytes, walk, map, sourceWidth);
                    if (supportTranscoder.Value.Payload(bytes, 0, bytes.Length, out _) is not { } convertedBytes ||
                        previous.Decode(convertedBytes) is null) return null;
                    result[i] = convertedBytes;
                }
                return result;
            }
        }

        bool TryBindHost(long host, long settingsHost, long model, string dataClass, out byte[] header, out byte[] body)
        {
            header = [];
            body = [];
            var oldParts = previous.Records[settingsHost];
            var oldOwner = previous.Block(settingsHost)!;
            if (Id(oldOwner, "AnalyticalSettingsCell", "m_enableAnalyticalModel") != 1 ||
                !FindSlot(oldOwner, previous, "AnalyticalSettingsCell", out int settingsSlot)) return false;
            var sourceParts = current.Records[host];
            if (transcoder.Payload(sourceParts[0], 0, sourceParts[0].Length, out _) is not { } head ||
                transcoder.Payload(sourceParts[1], 0, sourceParts[1].Length, out _) is not { } data ||
                previous.Decode(head) is not { } convertedHeader || previous.Decode(data) is not { } convertedBody ||
                Id(convertedBody, dataClass, "m_analyticalModelId") != -1 ||
                !FindSlot(convertedBody, previous, dataClass, out int userDataSlot) ||
                !FindSlot(convertedBody, previous, "CellList", out int cellListSlot) ||
                Ids(convertedBody, "AnalyticalSettingsCell", "m_enableAnalyticalModel").Length != 0) return false;
            var cell = convertedBody.Captures.FirstOrDefault(c =>
                c.QueueIndex == cellListSlot && c.Field == "m_cells" && c.TargetQueueIndex is not null);
            if (cell.TargetQueueIndex is not int firstSlot ||
                FindField(data, convertedBody, userDataSlot, "m_analyticalModelId") is not { } idField ||
                idField.End - idField.Start != sizeof(int) ||
                FindField(data, convertedBody, cellListSlot, "m_cells") is not { } listField) return false;
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(idField.Start), checked((int)model));
            int start = listField.Start, first = convertedBody.QueueStart[firstSlot];
            int count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(start));
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(start), checked(count + 1));
            int settingsAt = oldOwner.QueueStart[settingsSlot];
            var settings = oldParts[1].AsSpan(settingsAt, End(oldOwner, settingsSlot) - settingsAt);
            body = [.. data.AsSpan(0, start + 4), .. BitConverter.GetBytes(uint.MaxValue),
                .. BitConverter.GetBytes((ushort)oldOwner.Queue[settingsSlot]), .. data.AsSpan(start + 4, first - start - 4),
                .. settings, .. data.AsSpan(first)];
            header = RewriteParents(head, convertedHeader, "m_deletion", ids => ids.Append(checked((int)model)).Distinct().Order()) ?? [];
            return header.Length != 0 && previous.Decode(header) is not null && previous.Decode(body) is { } bound &&
                Id(bound, dataClass, "m_analyticalModelId") == model &&
                Id(bound, "AnalyticalSettingsCell", "m_enableAnalyticalModel") == 1;
        }

        byte[]? RewriteParents(byte[] bytes, WideBlockWalker.Walk walk, string field, Func<IEnumerable<int>, IEnumerable<int>> update)
        {
            if (!FindSlot(walk, previous, "ElementParents", out int slot) ||
                FindField(bytes, walk, slot, field) is not { } range ||
                range.End - range.Start < 4) return null;
            var values = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(bytes.AsSpan(range.Start, range.End - range.Start));
            if (values[0] != values.Length - 1) return null;
            var result = update(values[1..].ToArray()).ToArray();
            return [.. bytes.AsSpan(0, range.Start), .. BitConverter.GetBytes(result.Length),
                .. System.Runtime.InteropServices.MemoryMarshal.AsBytes(result.AsSpan()), .. bytes.AsSpan(range.End)];
        }

        (int Start, int End)? FindField(byte[] bytes, WideBlockWalker.Walk walk, int slot, string field)
            => PayloadSpan.Find(bytes, walk.QueueStart[slot], End(walk, slot), targetSchema, walk.Queue[slot], field);
    }

    private static int End(WideBlockWalker.Walk w, int slot) => slot + 1 < w.QueueStart.Count ? w.QueueStart[slot + 1] : w.Position;

    private static bool FindSlot(WideBlockWalker.Walk walk, Snapshot snapshot, string kind, out int slot)
    {
        slot = -1;
        for (int i = 0; i < walk.Queue.Count; i++)
        {
            if (snapshot.Walker.Class(walk.Queue[i])?.Name != kind) continue;
            if (slot >= 0) return false;
            slot = i;
        }
        return slot >= 0;
    }

    private static long[] Ids(WideBlockWalker.Walk w, string cls, string field) => w.Captures
        .Where(c => c.DeclaringClass == cls && c.Field == field && c.Kind == WideBlockWalker.CaptureKind.Integer && !c.Key.EndsWith('#'))
        .Select(c => c.Integer).ToArray();

    private static long Id(WideBlockWalker.Walk w, string cls, string field) => Ids(w, cls, field) is [var id] ? id : long.MinValue;

    private static bool WholeEdgePick(WideBlockWalker.Walk w) =>
        w.Captures.Where(c => c is { DeclaringClass: "ElemPick", Field: "m_subPick" }).ToArray() switch
        {
            [{ Integer: 0, TargetQueueIndex: null }] => true,
            [{ TargetQueueIndex: int slot }] => w.Captures.Any(c =>
                c.QueueIndex == slot && c is { DeclaringClass: "LinearSubPick", Field: "m_subTag", Integer: -1 }),
            _ => false,
        };

    private static byte[]? RewriteEdgePick(byte[] body, WideBlockWalker.Walk w, long tag)
    {
        var kind = w.Captures.SingleOrDefault(c => c is { DeclaringClass: "ElemPick", Field: "m_type", Offset: >= 0 });
        var tags = w.Captures.Where(c => c is { DeclaringClass: "ElemPick", Field: "m_tags", Offset: >= 0 }).ToArray();
        if (kind.Field is null || tags.Length == 0 ||
            !tags[0].Key.EndsWith('#') || tags[0].Integer != tags.Length - 1) return null;
        WriteInt(body, kind, 1);
        if (tags is [_, var oldTag])
        {
            WriteInt(body, oldTag, tag);
            return body;
        }
        if (tags is not [var count]) return null;
        return [.. body.AsSpan(0, count.Offset), .. BitConverter.GetBytes(1), .. BitConverter.GetBytes(checked((int)tag)),
            .. body.AsSpan(count.Offset + sizeof(int))];
    }

    private static double[] Reals(WideBlockWalker.Walk w, string cls, string field) => w.Captures
        .Where(c => c.DeclaringClass == cls && c.Field == field && c.Kind == WideBlockWalker.CaptureKind.Real).Select(c => c.Real).ToArray();

    private static IEnumerable<(string Key, long Integer, double Real, string? Text)> CaptureValues(
        WideBlockWalker.Walk block, string cls, string exclude)
        => block.Captures.Where(c => c.DeclaringClass == cls && c.Field != exclude && c.Kind != WideBlockWalker.CaptureKind.PointerClass)
            .Select(c => (c.Key, c.Integer, c.Real, c.Text));

    private static IEnumerable<(long Id, double Value)> Parameters(WideBlockWalker.Walk w) =>
        Ids(w, "ParamValueInt", "m_paramId").Zip(Ids(w, "ParamValueInt", "m_value"), (id, v) => (id, (double)v))
            // The legacy generic preset can retain its default; the actual m_preset is checked separately.
            .Where(pair => pair.id != (int)BuiltInParameter.BOUNDARY_PARAM_PRESET
                || Id(w, "BoundaryConditions", "m_preset") == long.MinValue)
            .Concat(Ids(w, "ParamValueDouble", "m_paramId").Zip(Reals(w, "ParamValueDouble", "m_value")))
            .OrderBy(p => p.Item1);

    private static bool SameReleases(WideBlockWalker.Walk member, WideBlockWalker.Walk legacy)
    {
        if (member.Captures.Any(c => c.DeclaringClass == "AnalyticalMemberForcesCell" && c.Kind == WideBlockWalker.CaptureKind.Real && c.Real != 0)
            || legacy.Captures.Any(c => c.DeclaringClass == "MemberForcesCell" && c.Kind == WideBlockWalker.CaptureKind.Real && c.Real != 0))
            return false;
        string[] fields = ["m_releaseType", "m_Fx", "m_Fy", "m_Fz", "m_Mx", "m_My", "m_Mz"];
        var from = Ids(member, "AnalyticalReleaseConditionsCell", "m_start");
        var to = Ids(legacy, "StructRelease", "m_bTopOrStart");
        if (from is not [1L, 0L] || to is not [0L, 1L]) return false;
        return fields.All(f => Ids(member, "AnalyticalReleaseConditionsCell", f) is [var start, var end]
            && Ids(legacy, "StructRelease", f).SequenceEqual([end, start]));
    }

    private static bool SameTransform(WideBlockWalker.Walk a, WideBlockWalker.Walk b)
    {
        static double[] Basis(WideBlockWalker.Walk w)
        {
            int? slot = w.Captures.FirstOrDefault(c => c is { DeclaringClass: "Instance", Field: "m_pInstanceInfo",
                QueueIndex: -1, TargetQueueIndex: not null }).TargetQueueIndex;
            return w.Captures.Where(c => c.QueueIndex == slot && c.Kind == WideBlockWalker.CaptureKind.Real &&
                c.Key.StartsWith(WideBlockWalker.AllItemsKeyPrefix + "Trf.m_3x3@", StringComparison.Ordinal)).Select(c => c.Real).ToArray();
        }
        return Basis(a) is { Length: 9 } x && Basis(b) is { Length: 9 } y && x.SequenceEqual(y);
    }

    private static double[] Axis(Snapshot snapshot, WideBlockWalker.Walk w, string cls, string field)
    {
        int? slot = w.Captures.FirstOrDefault(c => c.DeclaringClass == cls && c.Field == field).TargetQueueIndex;
        return slot is int curve ? Line(snapshot.Walker, w, curve) : [];
    }

    private static DirectedEdge? CurveEdge(Snapshot snapshot, WideBlockWalker.Walk w, string cls, string field) =>
        w.Captures.FirstOrDefault(c => c.DeclaringClass == cls && c.Field == field).TargetQueueIndex is int curve
            ? ReadEdge(snapshot.Walker, w, curve) : null;

    internal sealed record CircularArc(double[] Center, double[] Radial, double[] Tangent, double Radius, double Sweep)
    {
        internal double[] At(double fraction)
        {
            double angle = fraction * Sweep;
            return Enumerable.Range(0, 3).Select(i =>
                Center[i] + Radius * (Radial[i] * Math.Cos(angle) + Tangent[i] * Math.Sin(angle))).ToArray();
        }
    }

    internal sealed record DirectedEdge(double[] Start, double[] End, CircularArc? Arc = null, long Tag = -1)
    {
        internal double[] At(double fraction) => Arc?.At(fraction) ?? Start.Zip(End, (a, b) => a + fraction * (b - a)).ToArray();
    }

    internal static bool LoopsAgree(DirectedEdge[] a, DirectedEdge[] b) =>
        a.Length != 0 && a.Length == b.Length &&
        Enumerable.Range(0, b.Length).Any(start => Enumerable.Range(0, a.Length)
            .All(i => EdgesAgree(a[i], b[(start + i) % b.Length])));

    private static bool EdgesAgree(DirectedEdge a, DirectedEdge? b)
    {
        if (b is null || !CoordinatesAgree(a.Start, b.Start) || !CoordinatesAgree(a.End, b.End)) return false;
        if (a.Arc is not { } x) return b.Arc is null;
        return b.Arc is { } y && CoordinatesAgree(x.Center, y.Center) &&
            Math.Abs(x.Radius - y.Radius) <= 1e-7 &&
            Math.Abs(x.Sweep - y.Sweep) * Math.Max(x.Radius, y.Radius) <= 1e-7 &&
            CoordinatesAgree(x.Tangent.Zip(y.Tangent, (u, v) => (u - v) * x.Radius).ToArray(), [0, 0, 0]);
    }

    internal sealed record SlabPlacement(double Scale, double[] Shift)
    {
        internal double[] Point(double[] point) => point.Zip(Shift, (value, origin) => value * Scale + origin).ToArray();

        internal DirectedEdge Edge(DirectedEdge edge) => edge with
        {
            Start = Point(edge.Start),
            End = Point(edge.End),
            Arc = edge.Arc is { } arc ? arc with { Center = Point(arc.Center), Radius = arc.Radius * Scale } : null,
        };
    }

    internal static SlabPlacement? FindSlabPlacement(DirectedEdge[][] template, List<DirectedEdge[]> current)
    {
        // shortcut: planar slabs with a matching prototype under translation and uniform positive scale.
        if (template.Length == 0 || template.Length != current.Count ||
            current[0].FirstOrDefault(edge => edge.Arc is not null) is not { Arc: { } targetArc } target)
            return null;
        foreach (var edge in template[0].Where(edge => edge.Arc is not null))
        {
            double scale = targetArc.Radius / edge.Arc!.Radius;
            if (!(scale > 0 && double.IsFinite(scale))) continue;
            var placement = new SlabPlacement(scale, target.Start.Zip(edge.Start, (a, b) => a - b * scale).ToArray());
            if (SlabLoopsAgree(template.Select(loop => loop.Select(placement.Edge).ToArray()).ToArray(), current))
                return placement;
        }
        return null;
    }

    private static bool SlabLoopsAgree(DirectedEdge[][] template, List<DirectedEdge[]> current)
    {
        if (template.Length == 0 || template.Length != current.Count || !LoopsAgree(template[0], current[0]))
            return false;
        var holes = template.Skip(1).ToList();
        foreach (var loop in current.Skip(1))
        {
            if (holes.Where(hole => LoopsAgree(hole, loop)).Take(2).ToArray() is not [var match]) return false;
            holes.Remove(match);
        }
        return true;
    }

    private static bool SamePanelSection(WideBlockWalker.Walk panel, WideBlockWalker.Walk type, long material)
    {
        long index = Id(type, "CompoundStructure", "m_structuralMaterialLayerIndex");
        var materials = Ids(type, "CompoundStructureLayer", "m_materialId");
        var widths = Reals(type, "CompoundStructureLayer", "m_layerWidth");
        var functions = Ids(type, "CompoundStructureLayer", "m_layerFunction");
        const long structuralLayer = 1;
        return Id(type, "CompoundStructure", "m_variableLayerIdx") == -1 &&
            index >= 0 && index < materials.Length && materials[index] == material &&
            functions.Length == materials.Length && widths.Length == functions.Length &&
            Reals(panel, "AnalyticalPanel", "m_thickness") is [> 0 and var thickness] &&
            Math.Abs(thickness - widths.Where((_, i) => functions[i] == structuralLayer).Sum()) <= 1e-7;
    }

    private static DirectedEdge? SketchEdge(Snapshot snapshot, long id) =>
        snapshot.Block(id) is { } body &&
        body.Captures.Where(c => c is { DeclaringClass: "CurveDriver", Field: "m_pCrv", TargetQueueIndex: not null })
            .ToArray() is [{ TargetQueueIndex: int curve }]
            ? ReadEdge(snapshot.Walker, body, curve) : null;

    private static bool SketchEdgesAgree(DirectedEdge edge, DirectedEdge? other) =>
        EdgesAgree(edge, other) || other is not null && (edge.Arc is null) == (other.Arc is null) &&
        CoordinatesAgree(edge.Start, other.End) && CoordinatesAgree(edge.End, other.Start) &&
        CoordinatesAgree(edge.At(0.5), other.At(0.5));

    private static bool PlaceSlabGeometry(byte[] bytes, WideBlockWalker.Walk walk, WideBlockWalker walker,
        SlabPlacement placement, bool surface)
    {
        foreach (var capture in walk.Captures.Where(field => field.Kind == WideBlockWalker.CaptureKind.Real))
        {
            double value = capture.Real;
            switch (capture)
            {
                case { DeclaringClass: "GLine", Field: "m_origin" }:
                case { DeclaringClass: "GArc", Field: "m_center" }:
                case { DeclaringClass: "Plane", Field: "m_origin" }:
                case { DeclaringClass: "GPoint", Field: "m_coord" }:
                case { DeclaringClass: "Trf", Field: "m_or" }:
                case { DeclaringClass: "Outline", Key: var key } when key.Contains(".m_minmax@"):
                case { DeclaringClass: "GRep", Field: "", Key: var box } when box.Contains(".m_bBox@") ||
                    box.Contains(".m_tightbBox@"):
                    int axis = capture.Key[^1] - '0';
                    if (axis is < 0 or > 2) return false;
                    value = value * placement.Scale + placement.Shift[axis];
                    break;
                case { DeclaringClass: "GArc", Field: "m_radius" }:
                case { DeclaringClass: "EdgePnt", Field: "" }:
                    value *= placement.Scale;
                    break;
                case { DeclaringClass: "GCurve", Field: "m_endParams", QueueIndex: >= 0 } when
                    walker.Class(walk.Queue[capture.QueueIndex])?.Name == "GLine":
                    value *= placement.Scale;
                    break;
                case { DeclaringClass: "Envelope", Field: "", QueueIndex: >= 0 }
                    when surface && !walk.Captures.Any(field => field.TargetQueueIndex == capture.QueueIndex &&
                        field is { DeclaringClass: "AnalyticalSurfaceCell", Field: "m_oProjectionPlane" }):
                    value *= placement.Scale;
                    break;
                case { DeclaringClass: "Envelope" or "XYZ" or "std::pair< int, XYZ >" or "PointElement" or "Trf" or "Plane" or "GArc" or "GLine" or "GCurve" }:
                    continue;
                default:
                    return false;
            }
            if (capture.Offset < 0 || !double.IsFinite(value)) return false;
            BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(capture.Offset), value);
        }
        return true;
    }

    private static DirectedEdge[][] Contours(Snapshot snapshot, WideBlockWalker.Walk w, string cls, string field)
    {
        var loops = new List<DirectedEdge[]>();
        foreach (var entry in w.Captures.Where(c => c.DeclaringClass == cls && c.Field == field && !c.Key.EndsWith('#')))
        {
            if (entry.TargetQueueIndex is not int slot ||
                !w.Captures.Any(c => c.QueueIndex == slot && c is { DeclaringClass: "CurveLoop", Field: "m_open", Integer: 0 }))
                return [];
            var edges = new List<DirectedEdge>();
            foreach (var curve in w.Captures.Where(c => c.QueueIndex == slot && c is
                         { DeclaringClass: "CurveLoop", Field: "m_curves" } && !c.Key.EndsWith('#')))
            {
                if (curve.TargetQueueIndex is not int index || ReadEdge(snapshot.Walker, w, index) is not { } edge) return [];
                var tags = GeometryTags(w).Where(c => c.QueueIndex == index).Take(2).ToArray();
                edges.Add(edge with { Tag = tags is [var tag] ? tag.Integer : -1 });
            }
            if (edges.Count == 0 || edges.Where((edge, i) => !CoordinatesAgree(edge.End, edges[(i + 1) % edges.Count].Start)).Any())
                return [];
            loops.Add([.. edges]);
        }
        return [.. loops];
    }

    private static IEnumerable<WideBlockWalker.Capture> GeometryTags(WideBlockWalker.Walk w) =>
        w.Captures.Where(c => c is { DeclaringClass: "GInfo", Field: "m_tag", QueueIndex: >= 0, Integer: >= 0 });

    private static DirectedEdge? TaggedEdge(Snapshot snapshot, long id, long tag)
        => TaggedEdge(snapshot, snapshot.Block(id, 103), tag);

    private static DirectedEdge? TaggedEdge(Snapshot snapshot, WideBlockWalker.Walk? block, long tag)
        => block is not null &&
            GeometryTags(block).Where(c => c.Integer == tag).ToArray() is [var matched]
            ? ReadEdge(snapshot.Walker, block, matched.QueueIndex) : null;

    private static DirectedEdge? ReadEdge(WideBlockWalker walker, WideBlockWalker.Walk w, int slot)
    {
        if (Line(walker, w, slot) is { Length: 6 } line)
            return line.All(double.IsFinite) && !line[..3].SequenceEqual(line[3..]) ? new(line[..3], line[3..]) : null;
        // shortcut: straight edges and bounded circular arcs, extend for other curve types.
        if (walker.Class(w.Queue[slot])?.Name != "GArc" ||
            Values("m_endParams") is not [var start, var end] || Values("m_center") is not { Length: 3 } center ||
            Values("m_xVec") is not { Length: 3 } x || Values("m_yVec") is not { Length: 3 } y ||
            Values("m_radius") is not [> 0 and var radius] || !double.IsFinite(radius)) return null;
        double sweep = Math.Abs(end - start);
        if (!(sweep > 0 && sweep <= 2 * Math.PI + 1e-10)) return null;
        double cos = Math.Cos(start), sin = Math.Sin(start), direction = Math.Sign(end - start);
        var arc = new CircularArc(center, x.Zip(y, (a, b) => a * cos + b * sin).ToArray(),
            x.Zip(y, (a, b) => direction * (b * cos - a * sin)).ToArray(), radius, sweep);
        return new(arc.At(0), arc.At(1), arc);

        double[] Values(string name) => w.Captures.Where(c => c.QueueIndex == slot && c.Field == name &&
            c.Kind == WideBlockWalker.CaptureKind.Real).Select(c => c.Real).ToArray();
    }

    private static double[] FacePlane(WideBlockWalker.Walk geometry, int face)
    {
        var surface = geometry.Captures.FirstOrDefault(c => c.QueueIndex == face &&
            c is { DeclaringClass: "Face", Field: "m_pSurf" }).TargetQueueIndex;
        if (surface is not int slot) return [];
        return geometry.Captures.Where(c => c.QueueIndex == slot && c.DeclaringClass == "Plane")
            .Select(c => c.Real).Concat(geometry.Captures.Where(c => c.QueueIndex == slot &&
                c is { DeclaringClass: "Surface", Field: "m_orientFlag" }).Select(c => (double)c.Integer)).ToArray();
    }

    private static double[] Line(WideBlockWalker walker, WideBlockWalker.Walk w, int slot)
    {
        if (walker.Class(w.Queue[slot])?.Name != "GLine") return [];
        double[] Values(string name) => w.Captures.Where(c => c.QueueIndex == slot && c.Field == name &&
            c.Kind == WideBlockWalker.CaptureKind.Real).Select(c => c.Real).ToArray();
        if (Values("m_endParams") is not [var start, var end] || Values("m_origin") is not { Length: 3 } origin ||
            Values("m_dirVec") is not { Length: 3 } direction) return [];
        return [.. origin.Zip(direction, (o, d) => o + start * d), .. origin.Zip(direction, (o, d) => o + end * d)];
    }

    private static bool HasHalfTurnSymmetry(Snapshot snapshot, WideBlockWalker.Walk member)
    {
        int? profile = member.Captures.FirstOrDefault(c =>
            c is { DeclaringClass: "AnalyticalMember", Field: "m_oCrossSectionProfile" }).TargetQueueIndex;
        if (profile is null) return false;
        var edges = member.Captures.Where(c => c.QueueIndex == profile && c.DeclaringClass == "CurveLoop" &&
                c.Field == "m_curves" && c.TargetQueueIndex is not null)
            .Select(c => ReadEdge(snapshot.Walker, member, c.TargetQueueIndex!.Value)).ToArray();
        return IsHalfTurnSymmetric(edges);
    }

    internal static bool IsHalfTurnSymmetric(IReadOnlyList<DirectedEdge?> edges)
    {
        static double[] Flip(double[] p) => [p[0], -p[1], -p[2]];
        return edges.Count >= 2 && edges.All(edge => edge is not null && edges.Any(partner => EdgesAgree(
            new DirectedEdge(Flip(edge.Start), Flip(edge.End), edge.Arc is { } arc
                ? new CircularArc(Flip(arc.Center), Flip(arc.Radial), Flip(arc.Tangent), arc.Radius, arc.Sweep)
                : null), partner)));
    }

    private static void RemapIds(byte[] bytes, WideBlockWalker.Walk block, IReadOnlyDictionary<long, long> map, int width)
    {
        foreach (var id in block.Captures)
        {
            if (!id.IsElementId || !map.TryGetValue(id.Integer, out long replacement)) continue;
            if (width == sizeof(long)) BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(id.Offset), replacement);
            else WriteInt(bytes, id, replacement);
        }
    }

    private static bool IsGeometryOwner(WideBlockWalker.Capture field, long id) =>
        field is { QueueIndex: -1, DeclaringClass: "GInfo", Field: "m_tag", Offset: >= 0 } && field.Integer == id;

    private static void WriteInt(byte[] bytes, WideBlockWalker.Capture field, long value)
        => BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(field.Offset), checked((int)value));

    private static double[]? Point(Snapshot snapshot, long id)
        => snapshot.Block(id, 101) is { } walk ? DowngradeAnalytics.PointFromHeader(walk) : null;

    private static bool SamePoint(Snapshot current, long id, Snapshot previous, long old)
        => Point(current, id) is { } a && Point(previous, old) is { } b && CoordinatesAgree(a, b);

    private static bool CoordinatesAgree(double[] a, double[] b)
        => a.Length == b.Length && a.Zip(b, (x, y) => Math.Abs(x - y) <= 1e-7).All(ok => ok);

    private static void AddRows(Snapshot previous, SchemaDocument targetSchema, Dictionary<string, byte[]> replacements, long[] added,
        IReadOnlySet<long> fromCurrent, byte[]? currentTable, IReadOnlyDictionary<long, long> generatedOwners)
    {
        const string elemPath = "Global/ElemTable", incrementPath = "Global/DocumentIncrementTable";
        var schema = new FormatsSchema(targetSchema);
        if (!replacements.TryGetValue(elemPath, out var stored) ||
            PagedGzipStream.Decompress(stored) is not { } bytes ||
            ElemTableLayout.TryParse(bytes, schema) is not { } rows ||
            !replacements.TryGetValue(incrementPath, out var incrementStored) ||
            PagedGzipStream.Decompress(incrementStored) is not { } increments ||
            DocumentIncrementTable.TryParse(increments, schema, out _) is not { Local: { Count: > 0 } } document ||
            rows.Count == 0 || rows.Any(row => row.PartitionId != 0))
            throw new InvalidDataException("Cannot register legacy analytical elements in the target partition.");

        var selected = added.ToHashSet();
        int width = previous.RowWidth;
        int offset = ElemTableLayout.HeaderLength;
        var current = currentTable is null ? [] : ElemTableLayout.TryParse(currentTable, schema)
            ?? throw new InvalidDataException("Cannot read the current element rows.");
        var merged = rows.Select((r, i) => (r.Id, Bytes: bytes.AsMemory(offset + i * width, width)))
            .Concat(previous.Rows.Keys.Order().Select((id, i) => (Id: id, Index: i))
                .Where(row => selected.Contains(row.Id) && !fromCurrent.Contains(row.Id))
                .Select(row => (row.Id, Bytes: previous.Table.AsMemory(offset + row.Index * width, width))))
            .Concat(current.Select((row, i) => (row.Id, Index: i)).Where(row => fromCurrent.Contains(row.Id))
                .Select(row => (row.Id, Bytes: currentTable!.AsMemory(offset + row.Index * width, width))))
            .OrderBy(row => row.Id).ToArray();
        long maxAllowed = current.Count == 0 ? rows[^1].Id : current[^1].Id;
        if (merged.Length != rows.Count + added.Length || merged[^1].Id > maxAllowed)
            throw new InvalidDataException("Legacy analytical records exceed the current identifier range.");
        var updated = new byte[checked(bytes.Length + added.Length * width)];
        bytes.AsSpan(0, offset).CopyTo(updated);
        BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(sizeof(ushort)), merged.Length);
        foreach (var row in merged)
        {
            row.Bytes.Span.CopyTo(updated.AsSpan(offset));
            if (generatedOwners.TryGetValue(row.Id, out long owner) &&
                !ElemTableLayout.TrySetLegacyOwner(updated.AsSpan(offset, width), schema, owner))
                throw new InvalidDataException("Cannot bind the generated legacy panel to its physical owner.");
            offset += width;
        }
        bytes.AsSpan(ElemTableLayout.HeaderLength + rows.Count * width).CopyTo(updated.AsSpan(offset));
        if (ElemTableLayout.TryParse(updated, schema)?.Count != merged.Length)
            throw new InvalidDataException("The restored element table could not be verified.");
        replacements[elemPath] = PagedStreamCodec.Reencode(stored, updated);
        replacements[incrementPath] = PagedStreamCodec.Reencode(incrementStored, DocumentIncrementFixup.RefreshTotals(
            increments, targetSchema, checked((uint)(document.Local[^1].TotalElements + added.Length))));
    }
}
