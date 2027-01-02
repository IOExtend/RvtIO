using System.Buffers.Binary;
using OpenMcdf;
using RvtIO.BuiltIns;
using RvtIO.Lookup;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Writing;

namespace RvtIO.Families;

/// <summary>Reads the <see cref="FamilyData"/> of a family document from the records of its elements and the model read from
/// it.</summary>
internal static class FamilyRecordReader
{
    internal sealed record ElementRecord(string ClassName, bool IsForm, bool IsCombination, bool Exact, long? FamilyId,
        bool Cutting, long? VisibilityFlags, bool VisibilityDriven, long? GroupId, bool IsMember, bool MemberShownAlways,
        bool CutByOwnStep, long[] Members, long? VisibilityParameter = null, long[]? Cutters = null, int CutSteps = 0,
        IReadOnlyDictionary<long, long[]>? VoidsOfSolids = null);

    /// <summary>How many levels of families loaded into one another are read: the family of the file, a family loaded into it and
    /// the families loaded into that.</summary>
    internal const int MaxNestedDepth = 2;

    /// <summary>The facts of the elements of the family <paramref name="ownerId"/> (its id in the file).
    /// <paramref name="currentCopies"/> names the partition of the current record of every element that several partitions hold.
    /// <paramref name="block"/> is the block of the partitions that holds the records: 0 for the family of the file, another for
    /// the document of a family loaded into it.
    /// With <paramref name="catalog"/> the family is read for those types instead of the stored ones: what no type shows, or no
    /// type gives a text, is then told over all of them.
    /// A file whose records cannot be read gives facts without settings, which leaves the shape incomplete and says so.</summary>
    internal static FamilyData Read(RootStorage root, RevitFileInfo info, ElementIdMap? ids, long ownerId,
        IReadOnlyDictionary<ulong, int>? currentCopies, int block = 0, int depth = 0, RvtFamilyTypes? catalog = null,
        bool raw = false)
    {
        // Keep inventory entries until the record scan can compare eligible copies and establish unplaced ownership.
        var elements = new Dictionary<int, Element>();
        foreach (var element in info.ElementsWithLoadedFamilies)
            if (!element.IsBlockOnly && !(info.ElemTableIsExact && element.IsDiscovered && block == 0))
                elements.TryAdd(element.Id, element);

        var records = new Dictionary<int, ElementRecord?>();
        bool recordsRead = false, formsListed = false;
        var drawingFaces = new Dictionary<int, IReadOnlyList<GeoFace>>();
        int? standIn = null;
        try { (recordsRead, formsListed, standIn) = ReadRecords(root, elements, ids, ownerId, currentCopies, records, block, drawingFaces); }
        // What was read before the failure stands; every other element is reported as unrecognised below.
        catch (Exception ex) when (ex is RvtWriteRefusedException || MalformedInput.Is(ex)) { }

        var own = records.Where(pair => pair.Value is { Exact: true } record && record.FamilyId == ownerId)
            .ToDictionary(pair => pair.Key, pair => pair.Value!);
        var memberships = Memberships(own, ids);
        var combined = memberships.Select(pair => pair.Member).ToHashSet();
        var membersOf = memberships.ToLookup(pair => pair.Combination, pair => pair.Member);

        var facts = new List<FamilyElementFacts>();
        foreach (var element in elements.Values)
        {
            // An element belongs to the document of a block when that block holds its record; the others are the documents of
            // other families. When the records could not be read, nothing says which they are, and all stay to be reported.
            if (block != 0 && recordsRead && !records.ContainsKey(element.Id)) continue;
            bool hasGeometry = HasGeometry(element);
            if (own.TryGetValue(element.Id, out var record))
            {
                var (shown, hidden) = record.IsCombination
                    ? Combined(element.Id, own, membersOf, elements, [])
                    : Settings(element, record.VisibilityFlags, record.VisibilityDriven);
                bool member = combined.Contains(element.Id);
                // A member whose combination was not read would be left out without the shape that replaces it.
                if (record.IsMember && !member) shown = null;
                // A combination that lists a member this file has no element for joins more than its members say.
                if (record.IsCombination && record.Members.Any(id => Key(ids, id) is null)) shown = null;
                // Which void cuts which solid is not known where a combination with voids does not say so for each solid.
                var spared = record.IsCombination ? Spared(record, membersOf[element.Id].ToList(), own, ids) : [];
                if (spared == null && shown == true) shown = null;
                var (cutBy, standsIn) = CutOutBy(record, element.Id, own, ids, member, standIn, block);
                facts.Add(new(element.Id, record.ClassName, record.IsForm, hasGeometry, record.Cutting, shown, hidden,
                    member, member && record.MemberShownAlways, record.CutByOwnStep && cutBy == null && !standsIn,
                    FamilyRules.IsDrawnInViewsOnly(record.ClassName, element.Category, element.OwnerViewId),
                    FamilyRules.PlacesOnlyForms(element.Id, Body(element),
                        id => own.TryGetValue(id, out var placed) && placed.IsForm),
                    record.IsCombination ? membersOf[element.Id].ToArray() : null, standsIn, cutBy, Spared: spared));
                continue;
            }
            // The content of a nested family names that family: it is not content of this one.
            var other = records.GetValueOrDefault(element.Id);
            if (other != null ? other.FamilyId is > 0 && other.FamilyId != ownerId
                : element.SerializedFamilyId is > 0 && element.SerializedFamilyId != ownerId) continue;
            // Its record was not read exactly: reported when it has geometry or is a form that names this family.
            string className = other?.ClassName ?? element.RootClassName ?? "?";
            bool form = other?.IsForm ?? FamilyRules.FormClasses.Any(name => TfClassNames.IsSubclassOf(className, name));
            if (hasGeometry || form && (other != null || element.SerializedFamilyId == ownerId))
                facts.Add(new(element.Id, className, form, hasGeometry, false, null, null,
                    DrawnInViewsOnly: FamilyRules.IsDrawnInViewsOnly(className, element.Category, element.OwnerViewId)));
        }
        var (types, typesError) = catalog != null ? (catalog, null) : ReadTypes(root, ownerId, ids, currentCopies, block);
        var relations = types is { Types.Count: > 0 }
            ? FamilyRelationReader.Read(root, elements, ids, ownerId, currentCopies, facts, block) : null;
        bool elementsRead = recordsRead && formsListed && drawingFaces.Count == 0;
        // An instance that no type shows is none of the shape; the relations that only place it are left out where nothing else
        // stands on it (see FamilyEmptyContent.HideInstances).
        if (types is { Types.Count: > 0 } && relations?.Instances != null
            && FamilyEmptyContent.NeverShown(relations, types, facts.SelectMany(fact => fact.CutBy ?? []), depth) is { Count: > 0 } never)
        {
            var (hiding, hidden) = FamilyEmptyContent.HideInstances(relations, never);
            if (hidden.Count > 0)
            {
                relations = hiding;
                facts = facts.Select(fact => hidden.Contains(fact.ElementId) ? fact with { DrawsNothing = true } : fact).ToList();
            }
        }
        // A loaded document read for the emptiness of its host is raw: the host's pass follows its instances into it, sharing
        // one cache and one depth, so the document does not run a pass of its own.
        if (!raw && relations?.Instances != null)
        {
            var host = new FamilyData { Elements = facts, ElementRecordsRead = elementsRead, Types = types, Records = relations };
            var empty = EmptyInstances(Documents(root, info, ids, currentCopies, host, ownerId, block, []), block != 0);
            if (empty.Count > 0)
            {
                facts = facts.Select(fact => empty.Contains(fact.ElementId) ? fact with { DrawsNothing = true } : fact).ToList();
                relations = relations with
                {
                    Instances = relations.Instances.Select(instance => empty.Contains(instance.Id)
                        ? instance with { Shown = false, DrawsNothing = true } : instance).ToList(),
                };
            }
        }
        // A loaded family reads the families loaded into it too, down to MaxNestedDepth: deeper ones are refused where they are used.
        var (nested, nestedError) = depth < MaxNestedDepth && relations?.Instances?.Any(instance => instance.Shown) == true
            ? ReadNested(root, info, ids, ownerId, currentCopies, relations, block, depth, types) : (null, null);
        // An instance of a family that holds voids and the stand-in of its face and nothing else draws nothing: it cuts.
        if (nested != null && relations?.Symbols != null)
        {
            var cutting = nested.Where(item => IsCutterFamily(item.Data)).Select(item => item.Link.HostFamilyId).ToHashSet();
            var symbolFamilies = relations.Symbols.ToDictionary(symbol => symbol.Id, symbol => symbol.FamilyId);
            var onlyCut = relations.Instances!.Where(instance => instance.Shown
                    && symbolFamilies.TryGetValue(instance.SymbolId, out long family) && cutting.Contains(family)
                    && symbolFamilies.TryGetValue(instance.MasterSymbolId, out long master) && cutting.Contains(master))
                .Select(instance => instance.Id).ToHashSet();
            if (onlyCut.Count > 0)
                facts = facts.Select(fact => onlyCut.Contains(fact.ElementId) ? fact with { OnlyCuts = true } : fact).ToList();
        }
        var unshown = block == 0 && relations?.Instances != null
            ? ReadUnshown(root, info, ids, ownerId, currentCopies, relations, nested) : null;
        if (types != null && (nested != null || unshown != null))
        {
            relations = FamilyNested.WithoutIdleTexts(relations!, nested, types, unshown);
            relations = relations with { ShapelessBindings = FamilyNested.ShapelessBindings(relations, [.. nested ?? [], .. unshown ?? []]) };
        }
        return new FamilyData
        {
            Elements = facts, ElementRecordsRead = elementsRead, Types = types, TypesError = typesError, Records = relations,
            Nested = nested, NestedError = nestedError, Unshown = unshown, HostStandIn = standIn,
            DrawingFaces = recordsRead && formsListed ? drawingFaces : new Dictionary<int, IReadOnlyList<GeoFace>>(),
        };
    }

    internal static SortedSet<long> UnshownFamilies(FamilyRecords relations)
    {
        var instances = relations.Instances ?? [];
        // Sketch planes and instance origins can follow a nested plane without a dimension naming it.
        var hosts = relations.Extrusions.Select(form => form.PlaneHost)
            .Concat((relations.Revolutions ?? []).Select(form => form.PlaneHost))
            .Concat((relations.Sweeps ?? []).Select(form => form.PathHost))
            .Concat(instances.Where(instance => instance.HostId > 0).Select(instance => instance.Host));
        var measured = relations.Dimensions.SelectMany(dimension => dimension.References)
            .Concat(hosts.OfType<FamilyReference>()).Select(reference => reference.ElementId).ToHashSet();
        var symbols = (relations.Symbols ?? []).ToDictionary(symbol => symbol.Id);
        return new SortedSet<long>(instances
            .Where(instance => !instance.Shown && measured.Contains(instance.Id) && symbols.ContainsKey(instance.SymbolId))
            .Select(instance => symbols[instance.SymbolId].FamilyId));
    }

    /// <summary>Readable documents of unshown instances referenced by dimensions or work planes, or null if none.</summary>
    private static IReadOnlyList<NestedFamilyData>? ReadUnshown(RootStorage root, RevitFileInfo info, ElementIdMap? ids,
        long ownerId, IReadOnlyDictionary<ulong, int>? currentCopies, FamilyRecords relations,
        IReadOnlyList<NestedFamilyData>? shown)
    {
        var wanted = UnshownFamilies(relations);
        wanted.ExceptWith(shown?.Select(data => data.Link.HostFamilyId) ?? []);
        if (wanted.Count == 0 || NestedFamilies.Read(root, currentCopies, ownerId) is not ({ } loaded, null)) return null;
        var documents = new List<NestedFamilyData>();
        foreach (var link in wanted.Select(family => loaded.Where(item => item.HostFamilyId == family).ToList())
                     .Where(links => links.Count == 1).Select(links => links[0]))
        {
            var data = Read(root, info, ids, link.OwnerId, currentCopies, link.Block, MaxNestedDepth);
            var (formulas, _) = FamilyFormulas.Read(root, link.OwnerId, ids, currentCopies, link.Block);
            if (formulas != null) documents.Add(new(link, data, formulas));
        }
        return documents;
    }

    /// <summary>The instances that cut a form out, by element key, when every cut-out step of the form names one that is an element of
    /// the document; and whether the form is the stand-in of the face a loaded family is placed on, cut by voids of its own.
    /// Only an extrusion, a blend or a sweep that is a solid and belongs to no combination takes its cut from instances: its faces are
    /// stored cut and the model builds it whole and cuts it. The stand-in is read only in the document of a loaded family: the root
    /// document draws the form that stands for its face, and it holds the voids that cut it.</summary>
    internal static (int[]? CutBy, bool StandsIn) CutOutBy(ElementRecord record, int element, Dictionary<int, ElementRecord> own,
        ElementIdMap? ids, bool member, int? standIn, int block)
    {
        var cutters = (record.Cutters ?? []).Select(id => Key(ids, id) is int key && own.TryGetValue(key, out var cutter)
            ? ((int Key, ElementRecord Record)?)(key, cutter) : null).ToList();
        if (!record.CutByOwnStep || cutters.Count == 0 || cutters.Count != record.CutSteps || cutters.Any(cutter => cutter == null))
            return (null, false);
        // Any other element, a loaded family's instance among them, keeps the cut gap it has: its cut is not computed.
        if (record.ClassName is not ("ExtrusionElem" or "BlendElem" or "SweepElem") || record.IsMember || member) return (null, false);
        var keys = cutters.Select(cutter => cutter!.Value.Key).Distinct().ToArray();
        // The stand-in names the voids that cut it, so that they are read.
        if (block != 0 && standIn == element && cutters.All(cutter => cutter!.Value.Record.Cutting)) return (keys, true);
        return !record.Cutting && cutters.All(cutter => TfClassNames.IsSubclassOf(cutter!.Value.Record.ClassName, "FamilyInstance"))
            ? (keys, false) : (null, false);
    }

    /// <summary>Whether a document holds voids, the stand-in of the face it is placed on (cut by them) and nothing that draws (but views).</summary>
    internal static bool IsCutterFamily(FamilyData data) =>
        data is { ElementRecordsRead: true, HostStandIn: int standIn, Records: { } records }
        // An instance only a view draws (an annotation symbol) adds no solid and cuts nothing.
        && (records.Instances ?? []).All(instance => data.Elements.Any(fact => fact.ElementId == instance.Id && fact.DrawnInViewsOnly))
        && data.Elements.Any(fact => fact.ElementId == standIn && fact.DrawsNothing)
        && data.Elements.Any(fact => fact is { IsForm: true, Cutting: true })
        && data.Elements.All(fact => fact.Cutting || FamilyContent.Classify(fact).Kind == FamilyContentKind.Excluded);

    /// <summary>The shown instances without geometry whose loaded families draw nothing in any type. The family that holds a
    /// <paramref name="loaded"/> one can give it a type its own types do not list, so there an instance whose type a parameter
    /// chooses is not taken.</summary>
    internal static HashSet<int> EmptyInstances(FamilyDocumentTree host, bool loaded)
    {
        var records = host.Data.Records!;
        var bare = host.Data.Elements.Where(fact => !fact.HasGeometry).Select(fact => fact.ElementId).ToHashSet();
        var symbols = (records.Symbols ?? []).ToDictionary(symbol => symbol.Id);
        bool Chosen(FamilyInstanceRecord instance) => FamilyNested.TypeSelectors(records.Associations.Where(a => a.ElementId == instance.Id),
            symbols.GetValueOrDefault(instance.SymbolId), symbols.GetValueOrDefault(instance.MasterSymbolId)).Any();
        return records.Instances!.Where(instance => instance.Shown && bare.Contains(instance.Id) && !(loaded && Chosen(instance))
            && FamilyEmptyContent.InstanceDrawsNothing(host, instance.Id)).Select(instance => instance.Id).ToHashSet();
    }

    /// <summary>The document of a family read from the file. The families loaded into it are read raw (see <see cref="Read"/>).</summary>
    internal static FamilyDocumentTree Documents(RootStorage root, RevitFileInfo info, ElementIdMap? ids,
        IReadOnlyDictionary<ulong, int>? currentCopies, FamilyData data, long ownerId, int block,
        Dictionary<(int Block, long OwnerId), FamilyData> read) =>
        Documents((owner, loadBlock) => NestedFamilies.Read(root, currentCopies, owner, loadBlock).Families,
            link => Read(root, info, ids, link.OwnerId, currentCopies, link.Block, MaxNestedDepth, raw: true),
            data, ownerId, block, read);

    /// <summary>The document of a family and, as they are asked for, those of the families loaded into it. The links of a family
    /// come from <paramref name="linksOf"/> and the raw read of a loaded document from <paramref name="loadRaw"/>, called once per
    /// document: <paramref name="read"/> keeps the data of the documents read already. Two documents can have the same block
    /// number.</summary>
    internal static FamilyDocumentTree Documents(Func<long, int, IReadOnlyList<LoadedFamily>> linksOf,
        Func<LoadedFamily, FamilyData> loadRaw, FamilyData data, long ownerId, int block,
        Dictionary<(int Block, long OwnerId), FamilyData> read)
    {
        IReadOnlyList<LoadedFamily>? links = null;
        return new(data, family =>
        {
            links ??= linksOf(ownerId, block);
            if (links.Where(link => link.HostFamilyId == family).ToList() is not [var link]) return null;
            if (!read.TryGetValue((link.Block, link.OwnerId), out var loaded))
                read.Add((link.Block, link.OwnerId), loaded = loadRaw(link));
            return Documents(linksOf, loadRaw, loaded, link.OwnerId, link.Block, read);
        });
    }

    /// <summary>The documents of the families that the shown instances of the family are of, read as families themselves; or why
    /// one of them cannot be. A family loaded into a nested one is not read: it is refused when the nested one is computed.</summary>
    private static (IReadOnlyList<NestedFamilyData>? Nested, string? Error) ReadNested(RootStorage root, RevitFileInfo info,
        ElementIdMap? ids, long ownerId, IReadOnlyDictionary<ulong, int>? currentCopies, FamilyRecords relations, int block, int depth,
        RvtFamilyTypes? types)
    {
        var symbols = (relations.Symbols ?? []).ToDictionary(symbol => symbol.Id);
        var wanted = new SortedSet<long>();
        var shown = relations.Instances!.Where(instance => instance.Shown).ToList();
        foreach (var instance in shown)
            foreach (int id in new[] { instance.SymbolId, instance.MasterSymbolId }.Distinct())
            {
                if (!symbols.TryGetValue(id, out var symbol)) return (null, $"symbol {id} of the instance {instance.Id} is not read");
                wanted.Add(symbol.FamilyId);
            }
        // A parameter that chooses the type of an instance can give it a symbol of another family: that family is read too, where it
        // can be, and an instance that is given it in a type the family is not read for is refused there.
        var chosen = new SortedSet<long>();
        var selectors = relations.Associations.Where(a => a.ElementPropertyId == -1).ToLookup(a => a.ElementId);
        foreach (var instance in shown)
            foreach (var association in FamilyNested.TypeSelectors(selectors[instance.Id], symbols[instance.SymbolId], symbols[instance.MasterSymbolId]))
                foreach (var type in types?.Types ?? [])
                    if (type.Parameters.FirstOrDefault(p => p.Id == association.FamilyParameterId)?.Value is int symbolId
                            && symbols.TryGetValue(symbolId, out var other) && !wanted.Contains(other.FamilyId))
                        chosen.Add(other.FamilyId);
        var (loaded, error) = NestedFamilies.Read(root, currentCopies, ownerId, block);
        if (error != null) return (null, "the families loaded into the family are not read: " + error);

        var nested = new List<NestedFamilyData>();
        foreach (long family in wanted.Concat(chosen))
        {
            var links = loaded.Where(link => link.HostFamilyId == family).ToList();
            if (links.Count != 1)
            {
                if (chosen.Contains(family)) continue;
                return (null, $"the family {family} has no document of its own in the file");
            }
            var link = links[0];
            var data = Read(root, info, ids, link.OwnerId, currentCopies, link.Block, depth + 1);
            var (formulas, formulaError) = FamilyFormulas.Read(root, link.OwnerId, ids, currentCopies, link.Block);
            if (formulas == null)
            {
                if (chosen.Contains(family)) continue;
                return (null, $"the formulas of the family {family} are not read: {formulaError}");
            }
            nested.Add(new(link, data, formulas));
        }
        return (nested, null);
    }

    /// <summary>The record of a family walked, and the records of the parameter definitions of the document (null for an element
    /// with copies that differ).</summary>
    internal sealed record FamilyRecordWalk(WideBlockWalker Walker, WideBlockWalker.Walk Family, Dictionary<long, byte[]?> Bodies);

    /// <summary>The record of the family <paramref name="ownerId"/> in the partitions of <paramref name="block"/>. Throws
    /// <see cref="RvtWriteRefusedException"/> for a record that is not found, has copies that differ or is not read exactly.</summary>
    internal static FamilyRecordWalk WalkFamilyRecord(RootStorage root, long ownerId,
        IReadOnlyDictionary<ulong, int>? currentCopies, int block, Func<SchemaClass, SchemaField, string?> captureKey)
    {
        if (TfSchemaReader.Read(root) is not { } schema)
            throw ParameterWriter.Unverified("The family schema could not be read exactly.");
        var formats = new FormatsSchema(schema);
        if (PartitionFraming.TagsOf(formats) is not { } tags || ElemTableLayout.IdWidth(formats) is not int idWidth)
            throw ParameterWriter.Unverified("The partition layout of the family could not be read.");
        var walker = new WideBlockWalker(schema, captureKey, ["ForgeTypeId", "FormatOptions", "AUnits"]);
        walker.UseEntitySchemas(EntitySchemaReader.Read(root, schema));

        // The family record and the records of the parameter definitions; null for an element with copies that differ.
        var bodies = new Dictionary<long, byte[]?>();
        ParameterWriter.ScanPartitions(root, tags, idWidth, (partition, record) =>
        {
            if (currentCopies != null && currentCopies.TryGetValue(record.Owner, out int current) && current != partition) return;
            if (record.Channel != 102 || record.Body.Length < 2 || record.Owner > long.MaxValue) return;
            long owner = (long)record.Owner;
            int cls = BinaryPrimitives.ReadUInt16LittleEndian(record.Body.Span);
            // A shared parameter is defined once in the first block, for the family of the file and for every family loaded into it.
            bool shared = block != 0 && record.Block == 0 && walker.IsA(cls, "ParamElemExternal");
            if (record.Block != block && !shared) return;
            if (owner != ownerId && !walker.IsA(cls, "ParamElem")) return;
            byte[] data = record.Body.ToArray();
            if (!bodies.TryAdd(owner, data) && bodies[owner] is { } first && !data.AsSpan().SequenceEqual(first))
                bodies[owner] = null;
        }, new ParameterWriter.Pending());

        if (bodies.GetValueOrDefault(ownerId) is not { } body)
            throw ParameterWriter.Unverified("The record of the family was not found or has copies that differ.");
        int familyClass = BinaryPrimitives.ReadUInt16LittleEndian(body);
        var family = walker.Run(body, 0, body.Length, familyClass);
        if (walker.Class(familyClass)?.Name != "Family" || UserParameterWriter.Integer(family, "m_id") != ownerId)
            throw ParameterWriter.Unverified("The record of the family could not be read exactly.");
        return new(walker, family, bodies);
    }

    /// <summary>The types of the family <paramref name="ownerId"/> from its record, with their parameters. A family that stores
    /// no types gives neither types nor a reason, or with <paramref name="nameless"/> one type without a name, with the values its
    /// parameters have; a table that is not read exactly gives no types and the reason.</summary>
    internal static (RvtFamilyTypes? Types, string? Error) ReadTypes(RootStorage root, long ownerId, ElementIdMap? ids,
        IReadOnlyDictionary<ulong, int>? currentCopies, int block = 0, bool nameless = false)
    {
        try
        {
            var (walker, family, bodies) = WalkFamilyRecord(root, ownerId, currentCopies, block, StandaloneFamilyParameterWriter.CaptureKey);

            var (stored, saved) = FamilyTypeTable.Read(walker, family);
            (stored, saved) = FamilyTypeTable.OfLoaded(stored, saved, block != 0 || nameless,
                () => LoadedFamilyParameterWriter.ReadStore(walker, family, "FamilyBase.m_familyParams"));
            if (stored.Length == 0) return (null, null);
            var definitions = new Dictionary<long, TypeParameter>();
            var types = stored.Select(type =>
            {
                if (type.Values.Rows.Select(row => row.Id).Distinct().Count() != type.Values.Rows.Length)
                    throw ParameterWriter.Unverified($"The family type \"{type.Name}\" stores a parameter twice.");
                return new RvtFamilyType(type.Name, type.Values.Rows.Select(row =>
                {
                    if (!definitions.TryGetValue(row.Id, out var definition))
                        definitions.Add(row.Id, definition = Describe(walker, bodies, ids, row.Id));
                    return ToParameter(definition, row, ids);
                }).ToArray());
            }).ToArray();
            HashSet<long> Keys(IReadOnlyList<FamilyTypeTable.StoredType> of) =>
                StoredAlike(of).Select(id => (long)definitions[id].Key).ToHashSet();
            return (new RvtFamilyTypes(saved, types)
            {
                SourceParameterIds = definitions.Where(pair => pair.Key != pair.Value.Key)
                    .ToDictionary(pair => (long)pair.Value.Key, pair => pair.Key),
                StoredAlike = Keys(stored), AlikeSaved = [.. stored.Select(type => Keys([stored[saved], type]))],
            }, null);
        }
        catch (Exception ex) when (ex is RvtWriteRefusedException || MalformedInput.Is(ex))
        {
            return (null, ex.Message);
        }
    }

    /// <summary>The ids of the parameters that every one of the types has with the same value slots. A value of a kind that is
    /// not established is not read, but one stored alike differs in no type. Numbers that a formula gives differ in their last
    /// digits from type to type, so they are alike within a billionth.</summary>
    internal static HashSet<long> StoredAlike(IReadOnlyList<FamilyTypeTable.StoredType> types) =>
        types.SelectMany(type => type.Values.Rows).GroupBy(row => row.Id)
            .Where(rows => rows.Count() == types.Count && rows.All(row => Alike(row, rows.First())))
            .Select(rows => rows.Key).ToHashSet();

    private static bool Alike(LoadedFamilyParameterWriter.NamedValue value, LoadedFamilyParameterWriter.NamedValue other)
    {
        double real = value.Value(StorageType.Double).Real, held = other.Value(StorageType.Double).Real;
        return value.Value(StorageType.String).Text == other.Value(StorageType.String).Text
            && (real.Equals(held) || Math.Abs(real - held) <= 1e-9 * Math.Max(1, Math.Abs(held)))
            && value.Value(StorageType.ElementId).Integer == other.Value(StorageType.ElementId).Integer
            && value.Value(StorageType.Integer).Integer == other.Value(StorageType.Integer).Integer;
    }

    /// <summary>What every type says alike about one parameter.</summary>
    internal sealed record TypeParameter(int Key, Definition Definition, StorageType Storage, Parameter.Metadata? Units,
        bool YesNo = false);

    /// <summary>A parameter of the family is described by its definition record; one that is not read exactly keeps only its
    /// id. A built-in parameter has a kind of value only when that kind is established.</summary>
    internal static TypeParameter Describe(WideBlockWalker walker, Dictionary<long, byte[]?> bodies, ElementIdMap? ids, long id)
    {
        if (id < 0)
        {
            if (id < int.MinValue) throw ParameterWriter.Unverified($"A family type refers to the unknown parameter {id}.");
            string? builtIn = BipNames.Lookup.GetValueOrDefault((int)id);
            var storage = BuiltInKind((int)id);
            return new((int)id, new Definition { Id = (int)id, Name = builtIn, BuiltInParameter = builtIn }, storage,
                storage == StorageType.Double ? BuiltInUnits((int)id) : null);
        }

        int key = Key(ids, id) ?? throw ParameterWriter.Unverified($"A family type refers to parameter {id}, which has no element key.");
        var unknown = new TypeParameter(key, new Definition { Id = key }, StorageType.None, null);
        if (bodies.GetValueOrDefault(id) is not { Length: >= 2 } data) return unknown;
        var walk = walker.Run(data, 0, data.Length, BinaryPrimitives.ReadUInt16LittleEndian(data));
        if (!walk.Exact || UserParameterWriter.Integer(walk, "m_id") != id
            || UserParameterWriter.Integer(walk, "ParamElem.m_pParamDef") is not long tag
            || walk.Queue.Select((cls, index) => (cls, index)).Where(p => p.cls == tag).ToArray() is not [{ index: var slot }]
            || UserParameterWriter.Integer(walk, "ParamDef.m_paramElemId", slot) != id
            || walk.Captures.Where(c => c.QueueIndex == slot && c.Key == "ParamDef.m_caption").ToArray() is not [{ Text: { } caption }])
            return unknown;

        var specField = walk.Captures.FirstOrDefault(c => c.QueueIndex == slot && c.Key == "ParamDefValue.m_specTypeId");
        string? spec = specField.Text is { Length: > 0 } text ? text
            // Releases before the spec ids number the quantity.
            : ParameterMeasurement.Spec(walk, slot) switch
            {
                UnitType.UT_Length => "autodesk.spec.aec:length",
                UnitType.UT_Area => "autodesk.spec.aec:area",
                UnitType.UT_Volume => "autodesk.spec.aec:volume",
                UnitType.UT_Angle => "autodesk.spec.aec:angle",
                UnitType.UT_Number => "autodesk.spec.aec:number",
                _ => null,
            };
        string named = walker.Class((int)tag)?.Name ?? "";
        var kind = TfClassNames.TryIdOf(named, out int definitionClass)
            ? UserParameterDefinition.StorageOf(definitionClass, spec != null || LegacyQuantity(walk, slot))
            : StorageType.None;
        return new(key, new Definition { Id = key, Name = caption }, kind,
            kind == StorageType.Double && spec != null ? RvtFileReader.DisplayUnits(spec, null) : null, named == "ParamDefYesNo");
    }

    /// <summary>The kind of value a type holds for a built-in parameter, none where it is not established.</summary>
    internal static StorageType BuiltInKind(int id) => EstablishedKind(id) is var kind and not StorageType.None ? kind
        // A number a dimension of the family may be labelled with, such as the thickness of a cable tray.
        : ApiParameterDefinitions.TryGetStorage(id, out var known) && known == StorageType.Double ? known : StorageType.None;

    /// <summary>The display unit of a built-in number: of the quantity Revit is known to measure with it where that is what tells its
    /// kind, else by the words of its name.</summary>
    internal static Parameter.Metadata? BuiltInUnits(int id) => EstablishedKind(id) != StorageType.None
        ? RvtFileReader.DisplayUnits(null, BipNames.Lookup.GetValueOrDefault(id))
        : ApiParameterDefinitions.TryGet(id, out _, out _, out string quantity) && quantity.Length > 0
            ? RvtFileReader.DisplayUnits(quantity, null) : null;

    private static StorageType EstablishedKind(int id) => (BuiltInParameter)id switch
    {
        BuiltInParameter.FAMILY_WIDTH_PARAM or BuiltInParameter.FAMILY_HEIGHT_PARAM or BuiltInParameter.FAMILY_THICKNESS_PARAM
            or BuiltInParameter.FAMILY_ROUGH_WIDTH_PARAM or BuiltInParameter.FAMILY_ROUGH_HEIGHT_PARAM
            // The length of the instance of a beam or of a line-based family: each type stores one in m_value.
            or BuiltInParameter.INSTANCE_LENGTH_PARAM or BuiltInParameter.FAMILY_LINE_LENGTH_PARAM => StorageType.Double,
        // The material forms may take from the type.
        BuiltInParameter.STRUCTURAL_MATERIAL_PARAM => StorageType.ElementId,
        _ => StandaloneFamilyParameterWriter.VerifiedStorage(id) ?? StorageType.None,
    };

    private static bool LegacyQuantity(WideBlockWalker.Walk walk, int slot) =>
        walk.Captures.Any(c => c.QueueIndex == slot && c.Key == "ParamDefValue.m_unitType");

    private static Parameter ToParameter(TypeParameter parameter, LoadedFamilyParameterWriter.NamedValue row, ElementIdMap? ids)
    {
        var result = new Parameter(parameter.Definition) { Id = parameter.Key, StorageType = parameter.Storage };
        switch (parameter.Storage)
        {
            case StorageType.String: result.Value = row.Value(StorageType.String).Text; break;
            case StorageType.Double: result.Value = Parameter.BoxParsedValue(row.Value(StorageType.Double).Real); break;
            case StorageType.Integer: result.Value = Parameter.BoxParsedValue(checked((int)row.Value(StorageType.Integer).Integer)); break;
            case StorageType.ElementId:
                long source = row.Value(StorageType.ElementId).Integer;
                int? reference = source <= 0 ? source >= int.MinValue ? (int)source : null : Key(ids, source);
                result.Value = reference;
                if (reference != source) result.NativeElementId = source;
                break;
        }
        if (parameter.Units is { } units) result.SetDisplayUnits(units);
        return result;
    }

    /// <summary>The combination of every member, by the lists of the combinations and by the records of the members.</summary>
    internal static List<(int Member, int Combination)> Memberships(Dictionary<int, ElementRecord> own, ElementIdMap? ids)
    {
        var memberships = new List<(int Member, int Combination, bool Listed)>();
        foreach (var (key, record) in own)
        {
            foreach (long id in record.Members)
                if (Key(ids, id) is int member) memberships.Add((member, key, true));
            if (record.IsMember && record.GroupId is long group && Key(ids, group) is int combination
                && own.TryGetValue(combination, out var holder) && holder.IsCombination)
                memberships.Add((key, combination, false));
        }
        // A solid belongs to the first combination that names it. A void cuts the solid of each combination that lists it, or
        // of the one it names as its own when none lists it.
        bool Cuts(int member) => own.TryGetValue(member, out var form) && form.Cutting;
        var listed = memberships.Where(pair => pair.Listed && Cuts(pair.Member)).Select(pair => pair.Member).ToHashSet();
        var held = new HashSet<int>();
        return [.. memberships.Where(pair => Cuts(pair.Member) ? pair.Listed || !listed.Contains(pair.Member) : held.Add(pair.Member))
            .Select(pair => (pair.Member, pair.Combination)).Distinct()];
    }

    /// <summary>The solids of a combination each with a void of it that does not cut them; null where its record does not name the
    /// voids of each solid.</summary>
    internal static List<(int Solid, int Void)>? Spared(ElementRecord combination, List<int> members, Dictionary<int, ElementRecord> own,
        ElementIdMap? ids)
    {
        var voids = members.Where(member => own.TryGetValue(member, out var form) && form.Cutting).ToList();
        if (voids.Count == 0) return [];
        var cutBy = new Dictionary<int, HashSet<int>>();
        foreach (var (solid, cutters) in combination.VoidsOfSolids ?? new Dictionary<long, long[]>())
            if (Key(ids, solid) is int key) cutBy[key] = [.. cutters.Select(id => Key(ids, id)).OfType<int>()];
        var spared = new List<(int Solid, int Void)>();
        foreach (int solid in members.Except(voids))
        {
            if (!cutBy.TryGetValue(solid, out var cutters)) return null;
            spared.AddRange(voids.Where(cutter => !cutters.Contains(cutter)).Select(cutter => (solid, cutter)));
        }
        return spared;
    }

    // The voids that cut each solid of a combination, from the pairs of its map as they follow one another in the record.
    internal static Dictionary<long, long[]> VoidsOfSolids(IReadOnlyList<WideBlockWalker.Capture> captures)
    {
        var pairs = new List<(long Solid, List<long> Voids)>();
        foreach (var capture in captures)
            if (capture.Key == SolidOfPair) pairs.Add((capture.Integer, []));
            else if (capture.Key.StartsWith(VoidOfPair, StringComparison.Ordinal) && pairs.Count > 0) pairs[^1].Voids.Add(capture.Integer);
        return pairs.GroupBy(pair => pair.Solid).ToDictionary(group => group.Key, group => group.SelectMany(pair => pair.Voids).ToArray());
    }

    internal const string SolidOfPair = "std::pair< ElementId, ElementIdSetWrapper >.first",
        VoidOfPair = WideBlockWalker.AllItemsKeyPrefix + "ElementIdSetWrapper.m_set@";

    private const int MaxCombinationDepth = 64;

    /// <summary>A combination has no settings of its own: it shows the forms it combines. What Revit shows of it is
    /// established when every solid member is off at the Fine detail level, or unchecked as visible with no parameter to check
    /// it or to show a combination that holds it, which no type changes: it is not shown (compared with families exported from Revit 2022).
    /// Otherwise when every solid member is shown, or the saved type hides them all,
    /// and no parameter can show one of them without the combination: one that shows the combination shows every solid member,
    /// and only that one hides it.</summary>
    internal static (bool? Shown, bool? Hidden) Combined(int key, Dictionary<int, ElementRecord> own,
        ILookup<int, int> membersOf, Dictionary<int, Element> elements, HashSet<int> visited, int depth = 0, bool underParameter = false)
    {
        // A family nests a few levels of combinations; a file with more is not established, rather than followed to the end.
        if (depth > MaxCombinationDepth || !visited.Add(key)) return (null, null);
        long? parameter = own[key].VisibilityParameter;
        bool? hidden = null;
        bool offAtFine = false;
        foreach (int member in membersOf[key])
        {
            if (!own.TryGetValue(member, out var record)) return (null, null);
            if (record.Cutting) continue;
            var settings = record.IsCombination ? Combined(member, own, membersOf, elements, visited, depth + 1, underParameter || parameter != null)
                : Settings(elements[member], record.VisibilityFlags, record.VisibilityDriven);
            // Only this rule says a combination is not shown; a form says so by its flags, or by a checkbox nothing drives.
            if (record.IsCombination ? settings.Shown == false
                : (record.VisibilityFlags & FamilyRules.ShownInFineFlag) == 0 || settings is (false, false) && parameter == null && !underParameter)
            {
                offAtFine = true;
                continue;
            }
            if (settings is not (true, bool off) || off != (hidden ?? off)
                || (parameter == null ? off : record.VisibilityParameter != parameter)) return (null, null);
            hidden = off;
        }
        if (!offAtFine) return (true, hidden ?? false);
        return hidden == null ? (false, false) : (null, null);
    }

    private static (bool? Shown, bool? Hidden) Settings(Element element, long? visibility, bool driven)
    {
        object? visible = element.Parameters.FirstOrDefault(p => p.Id == (int)BuiltInParameter.IS_VISIBLE_PARAM)?.Value;
        if (visibility is not long flags || visible is not (0 or 1)) return (null, null);
        bool checkedOff = visible is 0;
        return ((flags & FamilyRules.ShownInFineFlag) != 0 && (driven || !checkedOff), driven && checkedOff);
    }

    /// <summary>Whether the saved type shows the faces of an imported drawing: it is on at Fine and checked as visible.</summary>
    internal static bool ShowsFaces(Element element, long? visibility, bool driven) => Settings(element, visibility, driven) is (true, false);

    internal static GeometryData? Body(Element element) => element.SerializedComputedSymbolGeometry ?? element.Geometry;

    private static bool HasGeometry(Element element) =>
        Body(element) is { } body
        && ((body.FacesOnDemand?.Count ?? body.Faces.Count) > 0 || body.ExactMappedInstances is { Count: > 0 });

    private static int? Key(ElementIdMap? ids, long id) =>
        ids != null ? ids.TryGetKey(id, out int key) ? key : null
        : id is > 0 and <= int.MaxValue ? (int)id : null;

    /// <summary>The records of the elements, by element key; null for an element with more than one record. Whether they were
    /// read, whether every record of something with a shape in the block is that of one of the elements (with its geometry,
    /// unless it is a form) or names another family, and the element that the record of the family
    /// <paramref name="ownerId"/> names as standing for its face (<see cref="FaceHost"/>).</summary>
    private static (bool Read, bool FormsListed, int? HostStandIn) ReadRecords(RootStorage root, Dictionary<int, Element> elements,
        ElementIdMap? ids, long ownerId, IReadOnlyDictionary<ulong, int>? currentCopies, Dictionary<int, ElementRecord?> records, int block,
        Dictionary<int, IReadOnlyList<GeoFace>> filled)
    {
        if (TfSchemaReader.Read(root) is not { } schema) return (false, false, null);
        var formats = new FormatsSchema(schema);
        if (PartitionFraming.TagsOf(formats) is not { } tags || ElemTableLayout.IdWidth(formats) is not int idWidth)
            return (false, false, null);
        var walker = new WideBlockWalker(schema, CaptureKey, []);
        walker.UseEntitySchemas(EntitySchemaReader.Read(root, schema));
        var bodies = new Dictionary<int, byte[]>();
        bool formsListed = true;
        // The record of the family itself; copies that differ name no face.
        byte[]? family = null;
        bool familyCopiesDiffer = false;
        // The imported drawings listed without faces, and the stored geometry of each drawing and symbol of one (null where
        // copies differ).
        var drawings = new List<(int Id, bool Shown)>();
        var graphics = new Dictionary<int, byte[]?>();
        // The elements that the first copy of their record says a type keeps.
        var typeCopies = new List<int>();
        // The placement of the first copy of each element; later copies are compared with it.
        var placements = new Dictionary<int, (bool Exact, long Owner)>();
        ParameterWriter.ScanPartitions(root, tags, idWidth, (partition, record) =>
        {
            if (currentCopies != null && currentCopies.TryGetValue(record.Owner, out int current) && current != partition) return;
            if (record.Block != block || record.Body.Length < 2 || record.Owner > long.MaxValue) return;
            if (record.Channel == 103 && Key(ids, (long)record.Owner) is int drawn
                && elements.GetValueOrDefault(drawn)?.RootClassName is FamilyRules.ImportClass or FamilyRules.ImportSymbolClass)
            {
                if (!graphics.TryAdd(drawn, record.Body.ToArray()) && graphics[drawn] is { } held && !record.Body.Span.SequenceEqual(held))
                    graphics[drawn] = null;
                return;
            }
            if (record.Channel != 102) return;
            int cls = BinaryPrimitives.ReadUInt16LittleEndian(record.Body.Span);
            if ((long)record.Owner == ownerId && walker.Class(cls)?.Name == "Family")
            {
                if (family == null) family = record.Body.ToArray();
                else familyCopiesDiffer |= !record.Body.Span.SequenceEqual(family);
            }
            bool form = FamilyRules.FormClasses.Any(name => walker.IsA(cls, name));
            int? listed = Key(ids, (long)record.Owner);
            var element = listed is int at ? elements.GetValueOrDefault(at) : null;
            if (element == null || !form && !HasGeometry(element))
            {
                // Something with a shape that is not listed with it. A record that names another family is of that family's
                // document, which can have the same block number. A drawing imported into one view is no part of the shape.
                if (formsListed && (form || FamilyRules.OtherShapeClasses.Any(name => walker.IsA(cls, name)))
                    && !(element != null
                        && FamilyRules.IsDrawnInViewsOnly(walker.Class(cls)?.Name ?? "?", element.Category, element.OwnerViewId)))
                {
                    var unlisted = walker.Run(record.Body.ToArray(), 0, record.Body.Length, cls);
                    var captures = unlisted.Captures;
                    bool elsewhere = captures.FirstOrDefault(c => c.Key == "Element.m_famId") is { Integer: > 0 } named && named.Integer != ownerId
                        || unlisted.Exact && captures.Any(c => c.AtRoot && c.Key == "Element.m_unplacedOwnerId" && c.Integer > 0);
                    if (!elsewhere && element?.RootClassName == FamilyRules.ImportClass)
                        drawings.Add((element.Id, ShowsFaces(element,
                            captures.Where(c => c.Key == "FamElemVisibility.m_flags").Select(c => (long?)c.Integer).FirstOrDefault(),
                            captures.Any(c => c.Key == "ParamIdPair.m_elemPropId" && c.Integer == (int)BuiltInParameter.IS_VISIBLE_PARAM))));
                    else formsListed = elsewhere;
                }
                return;
            }
            int key = listed!.Value;
            byte[] data = record.Body.ToArray();
            // Equal copies are interchangeable. Copies that differ leave the element unrecognised, unless they agree that a
            // type keeps it: the payload may differ while the placement agrees.
            if (!bodies.TryAdd(key, data))
            {
                if (!data.AsSpan().SequenceEqual(bodies[key])
                    && !(placements[key] is { Exact: true, Owner: > 0 } first
                        && BothUnplaced(first, UnplacedOwner(walker.Run(data, 0, data.Length, cls)))))
                    records[key] = null;
                return;
            }
            var walk = walker.Run(data, 0, data.Length, cls);
            placements.Add(key, UnplacedOwner(walk));
            long? Value(string name) => walk.Captures.Where(c => c.Key == name).Select(c => (long?)c.Integer).FirstOrDefault();
            // A copy a type keeps is no element of the family, whether or not the element list names its owner.
            if (walk.Exact && placements[key].Owner > 0)
            {
                typeCopies.Add(key);
                return;
            }
            records.Add(key, new(walker.Class(cls)?.Name ?? "?", form, walker.IsA(cls, "GeomCombination"), walk.Exact,
                Value("Element.m_famId"), Value("GenSweep.m_cutting") is not (null or 0),
                Value("FamElemVisibility.m_flags"),
                walk.Captures.Any(c => c.Key == "ParamIdPair.m_elemPropId" && c.Integer == (int)BuiltInParameter.IS_VISIBLE_PARAM),
                Value("GroupMembership.m_groupId"), Value("GeomCombinationMembership.m_alwaysVisible") != null,
                Value("GeomCombinationMembership.m_alwaysVisible") is not (null or 0),
                walk.Captures.Any(c => c.Key is "GeomStepList.m_bRepCutOutGList#" or "GeomStepList.m_bRepPostCutOutGList#"
                    && c.Integer > 0),
                walk.Captures.Where(c => c.Key == "AddGeomToCombinationGStep.m_memberId").Select(c => c.Integer).ToArray(),
                VisibilityParameter(walk.Captures),
                walk.Captures.Where(c => c.Key is "WallCutoutGStepBase.m_instId" or "AddGeomToHostInFamEnvGStep.m_memberId")
                    .Select(c => c.Integer).ToArray(),
                walk.Captures.Where(c => c.Key is "GeomStepList.m_bRepCutOutGList#" or "GeomStepList.m_bRepPostCutOutGList#")
                    .Sum(c => (int)c.Integer),
                walker.IsA(cls, "GeomCombination") ? VoidsOfSolids(walk.Captures) : null));
        }, new ParameterWriter.Pending());
        // Left out only once every copy is compared: copies that differ have a record here, and leave the element unrecognised.
        foreach (int key in typeCopies)
            if (!records.ContainsKey(key)) elements.Remove(key);

        // A drawing of curves alone has no shape to list; one with filled faces has those, which are read here.
        // Faces the saved type does not show are not taken: the drawing stays one whose shape is not listed.
        foreach (var (drawing, shown) in drawings)
            if (DrawingFaces(schema, walker, graphics, ids, drawing) is not { } faces || !TakesDrawing(faces, shown)) formsListed = false;
            else if (faces.Count > 0) filled[drawing] = faces;

        int? standIn = null;
        if (family != null && !familyCopiesDiffer
            && walker.Run(family, 0, family.Length, BinaryPrimitives.ReadUInt16LittleEndian(family)) is { Exact: true } walked
            && FaceHost(walked.Captures, tag => walker.IsA(tag, "FamilyElemRef")) is long named)
            standIn = Key(ids, named);
        return (true, formsListed, standIn);
    }

    // The faces of an imported drawing whose stored geometry places one symbol of curves and flat filled faces, placed; none for
    // one of curves alone, null for any other drawing.
    private static IReadOnlyList<GeoFace>? DrawingFaces(SchemaDocument schema, WideBlockWalker walker,
        Dictionary<int, byte[]?> graphics, ElementIdMap? ids, int drawing)
    {
        var reader = new NativeGRepReader(schema);
        if (graphics.GetValueOrDefault(drawing) is not { } own
            || reader.Read(own, 0, own.Length) is not { Instances: [var placed] }
            || Key(ids, placed.SymbolId) is not int symbol || graphics.GetValueOrDefault(symbol) is not { } drawn
            || NodeClasses(walker, own) is not { } placement || NodeClasses(walker, drawn) is not { } nodes) return null;
        if (FamilyRules.IsLineDrawing(placement, nodes)) return [];
        if (!FamilyRules.IsFilledDrawing(placement, nodes) || reader.Read(drawn, 0, drawn.Length) is not { } read) return null;
        return FilledFaces(read, nodes.Count(node => node == "Face"), placed.Transform, ids);
    }

    /// <summary>Whether a drawing with these faces counts as listed: one of curves alone has no shape, faces count where the
    /// saved type shows them.</summary>
    internal static bool TakesDrawing(IReadOnlyList<GeoFace> faces, bool shown) => faces.Count == 0 || shown;

    /// <summary>The faces of the symbol of a drawing as polygons of the points of their edges, placed by
    /// <paramref name="transform"/>; null unless the symbol has nothing but the <paramref name="count"/> faces it lists, all read, and
    /// each is bounded by one loop whose edges follow on as stored and close.</summary>
    internal static IReadOnlyList<GeoFace>? FilledFaces(NativeGRepReader.Geometry read, int count, double[] transform, ElementIdMap? ids = null)
    {
        // A face that was not read would be left out of the drawing.
        if (transform.Length < 12 || read is not { Meshes.Count: 0, Instances.Count: 0 } || read.PlanarFaces.Count != count) return null;
        var faces = new List<GeoFace>();
        foreach (var face in read.PlanarFaces)
        {
            if (face.Surface.Orientation != 1 || face.Loops is not [{ Edges: { Count: > 0 } edges }]
                || edges.Any(edge => edge.Points.Count < 2)
                || edges.Where((edge, i) => !Meet(edge.Points[^1], edges[(i + 1) % edges.Count].Points[0])).Any()) return null;
            var (o, x, y) = (face.Surface.Origin, face.Surface.X, face.Surface.Y);
            // Place the plane before adding its UV offsets: a distant symbol origin can cancel with the placement's translation.
            var origin = ElementBuilder.TransformGeometryPoint(o, transform);
            var u = Turn(x, transform);
            var v = Turn(y, transform);
            var loop = edges.SelectMany(edge => edge.Points.SkipLast(1)).ToArray();
            var placed = loop.Select(p => new[] { origin[0] + p.U * u[0] + p.V * v[0],
                origin[1] + p.U * u[1] + p.V * v[1], origin[2] + p.U * u[2] + p.V * v[2] }).ToList();
            if (placed.Count < 3 || placed.Any(p => !double.IsFinite(p[0]) || !double.IsFinite(p[1]) || !double.IsFinite(p[2]))
                || Collapses(loop, placed, origin, u, v)) return null;
            var normal = Turn([x[1] * y[2] - x[2] * y[1], x[2] * y[0] - x[0] * y[2], x[0] * y[1] - x[1] * y[0]], transform);
            faces.Add(new((double[])placed[0].Clone(), normal)
            {
                OuterVertices = placed,
                NestedRenderStyleId = face.RenderStyleId is > 0 and long style ? Key(ids, style) : null,
            });
        }
        return faces.Count == 0 ? null : faces;

        static bool Meet(NativeGRepReader.Uv a, NativeGRepReader.Uv b) => Math.Abs(a.U - b.U) < 1e-9 && Math.Abs(a.V - b.V) < 1e-9;
        static double[] Turn(double[] p, double[] t) =>
        [
            t[0] * p[0] + t[1] * p[1] + t[2] * p[2],
            t[3] * p[0] + t[4] * p[1] + t[5] * p[2],
            t[6] * p[0] + t[7] * p[1] + t[8] * p[2],
        ];

        // Judge the stored area in UV, before either the plane or its placement can round the loop onto a line.
        static bool Collapses(NativeGRepReader.Uv[] loop, IReadOnlyList<double[]> placed, double[] origin, double[] u, double[] v)
        {
            double storedArea = 0;
            for (int i = 1; i + 1 < loop.Length; i++)
                storedArea += (loop[i].U - loop[0].U) * (loop[i + 1].V - loop[0].V)
                    - (loop[i].V - loop[0].V) * (loop[i + 1].U - loop[0].U);
            // A loop with no area in UV is a line, not a face: refuse it so the fill is not certified as complete with nothing drawn.
            if (storedArea == 0) return true;
            // The loop turned and scaled as it is placed, but not moved: the face it should be.
            var turned = new double[loop.Length][];
            bool unchanged = true;
            for (int i = 0; i < turned.Length; i++)
            {
                double a = loop[i].U - loop[0].U, b = loop[i].V - loop[0].V;
                turned[i] = [a * u[0] + b * v[0], a * u[1] + b * v[1], a * u[2] + b * v[2]];
                for (int k = 0; k < 3; k++) unchanged &= placed[i][k] - placed[0][k] == turned[i][k];
            }
            var square = VectorArea(turned);
            double area = Length(square);
            if (!(area > 0) || !double.IsFinite(area)) return true;
            // A loop that matches in the same local frame need not clear a bound for rounding that did not change it.
            if (unchanged) return false;
            for (int k = 0; k < 3; k++) square[k] /= area;
            // A coordinate is rounded as finely as the terms summed into it are large. A point moving changes the area by half
            // the chord of its neighbours turned in the plane of the face, so a coordinate square to the face changes nothing.
            double noise = 0;
            for (int i = 0; i < loop.Length; i++)
            {
                double[] before = turned[(i + loop.Length - 1) % loop.Length], after = turned[(i + 1) % loop.Length];
                for (int k = 0; k < 3; k++)
                {
                    int a = (k + 1) % 3, b = (k + 2) % 3;
                    double change = (square[a] * (after[b] - before[b]) - square[b] * (after[a] - before[a])) / 2;
                    double terms = Math.Abs(origin[k]) + Math.Abs(loop[i].U * u[k]) + Math.Abs(loop[i].V * v[k]);
                    noise += Math.ScaleB(terms, -51) * Math.Abs(change);
                }
            }
            var actual = VectorArea(placed);
            return !(actual[0] * square[0] + actual[1] * square[1] + actual[2] * square[2] > noise);
        }

        // The area of a loop of points as a vector square to it, taken from its first point: zero for a loop on a line.
        static double[] VectorArea(IReadOnlyList<double[]> loop)
        {
            double x = 0, y = 0, z = 0;
            for (int i = 1; i + 1 < loop.Count; i++)
            {
                double ax = loop[i][0] - loop[0][0], ay = loop[i][1] - loop[0][1], az = loop[i][2] - loop[0][2];
                double bx = loop[i + 1][0] - loop[0][0], by = loop[i + 1][1] - loop[0][1], bz = loop[i + 1][2] - loop[0][2];
                x += ay * bz - az * by;
                y += az * bx - ax * bz;
                z += ax * by - ay * bx;
            }
            return [x / 2, y / 2, z / 2];
        }

        static double Length(double[] v) => Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
    }

    // The classes of the nodes of a stored geometry, null when it is not read to its end.
    private static string[]? NodeClasses(WideBlockWalker walker, byte[] body)
    {
        int root = BinaryPrimitives.ReadUInt16LittleEndian(body);
        if (walker.Class(root)?.Name != "GElement") return null;
        var walk = walker.Run(body, 0, body.Length, root);
        return walk.Exact ? [.. walk.Queue.Select(cls => walker.Class(cls)?.Name ?? "?")] : null;
    }

    /// <summary>Where a record places its element: whether the walk of the record is exact, and the positive root
    /// Element.m_unplacedOwnerId it names (0 when it names none). A type keeps the copies that name an owner.</summary>
    internal static (bool Exact, long Owner) UnplacedOwner(WideBlockWalker.Walk walk) =>
        (walk.Exact, walk.Captures.Where(c => c.AtRoot && c.Key.EndsWith("Element.m_unplacedOwnerId", StringComparison.Ordinal) && c.Integer > 0)
            .Select(c => c.Integer).FirstOrDefault());

    /// <summary>Whether both copies are known to be unplaced, regardless of which type keeps each copy.</summary>
    internal static bool BothUnplaced((bool Exact, long Owner) first, (bool Exact, long Owner) other) =>
        first is { Exact: true, Owner: > 0 } && other is { Exact: true, Owner: > 0 };

    // The family parameter paired with the "Visible" property of the element, null when none is.
    internal static long? VisibilityParameter(IReadOnlyList<WideBlockWalker.Capture> captures)
    {
        long? parameter = null;
        foreach (var capture in captures)
            if (capture.Key == "ParamIdPair.m_famParamId") parameter = capture.Integer;
            else if (capture.Key == "ParamIdPair.m_elemPropId")
            {
                if (capture.Integer == (int)BuiltInParameter.IS_VISIBLE_PARAM) return parameter;
                parameter = null;
            }
        return null;
    }

    // Family.m_refTypeIds of a family placed on a face, and of one placed on a work plane.
    private const long FaceReferenceType = 7;

    /// <summary>The element a family record names as standing for the face the family is placed on: that of its one reference,
    /// when its one reference type is that of a face. Null otherwise. <paramref name="isElementReference"/> tells by its class
    /// whether what a reference points to names an element.</summary>
    internal static long? FaceHost(IReadOnlyList<WideBlockWalker.Capture> captures, Func<int, bool> isElementReference)
    {
        WideBlockWalker.Capture? One(string key) => captures.Where(c => c.Key == key).ToArray() is [var only] ? only : null;
        if (One("all:Family.m_refTypeIds#")?.Integer != 1 || One("all:Family.m_refTypeIds@0")?.Integer != FaceReferenceType
            || One("all:Family.m_refs#")?.Integer != 1
            || One("all:Family.m_refs@0") is not { Integer: > 0 } reference || !isElementReference((int)reference.Integer))
            return null;
        return captures.Where(c => c.Key == "FamilyElemRef.m_elemId" && c.QueueIndex == reference.QueuePosition).ToArray()
            is [var named] ? named.Integer : null;
    }

    private static string? CaptureKey(SchemaClass declaring, SchemaField field) => (declaring.Name, field.Name) switch
    {
        // Every item of these: a family record with more than one reference names no face.
        ("Family", "m_refTypeIds" or "m_refs") => WideBlockWalker.AllItemsKeyPrefix + declaring.Name + "." + field.Name,
        ("FamilyElemRef", "m_elemId") => declaring.Name + "." + field.Name,
        // Which voids cut which solid of a combination.
        ("ElementIdSetWrapper", "m_set") => WideBlockWalker.AllItemsKeyPrefix + declaring.Name + "." + field.Name,
        ("std::pair< ElementId, ElementIdSetWrapper >", "first") => declaring.Name + "." + field.Name,
        ("Element", "m_famId" or "m_unplacedOwnerId") or ("GenSweep", "m_cutting") or ("FamElemVisibility", "m_flags") or
        ("ParamIdPair", "m_famParamId") or ("ParamIdPair", "m_elemPropId") or ("GroupMembership", "m_groupId") or
        ("GeomCombinationMembership", "m_alwaysVisible") or ("AddGeomToCombinationGStep", "m_memberId") or
        ("GeomStepList", "m_bRepCutOutGList" or "m_bRepPostCutOutGList") => declaring.Name + "." + field.Name,
        // The cutter of each cut-out step of a form, and the voids a face-hosted family cuts its stand-in with.
        ("WallCutoutGStepBase", "m_instId") or ("AddGeomToHostInFamEnvGStep", "m_memberId") => declaring.Name + "." + field.Name,
        _ => null,
    };
}
