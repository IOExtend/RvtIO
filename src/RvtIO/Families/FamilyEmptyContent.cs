using RvtIO.BuiltIns;

namespace RvtIO.Families;

/// <summary>A family document and the documents of the families loaded into it, by the id of the family in it (null for one
/// that has no document of its own).</summary>
internal sealed record FamilyDocumentTree(FamilyData Data, Func<long, FamilyDocumentTree?> Loaded);

/// <summary>Content that draws nothing in any type, such as the parts of an assembly that only schedules list: instances of
/// loaded families with no form of their own, and what only places them.</summary>
internal static class FamilyEmptyContent
{
    // Families nest a few levels; a deeper chain is not established.
    private const int MaxDepth = 32;

    // The field of a group that names a member of it.
    internal const string GroupMemberField = "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId";

    /// <summary>Whether nothing of the family can be drawn in any type: every element of it is no part of its shape, or is an
    /// instance without geometry of a family that draws nothing. A void counts as drawn: it can cut what the family is placed
    /// in.</summary>
    internal static bool DrawsNothing(FamilyDocumentTree family) => DrawsNothing(family, 0);

    private static bool DrawsNothing(FamilyDocumentTree family, int depth) =>
        depth < MaxDepth && family.Data.ElementRecordsRead && family.Data.Elements.All(fact =>
            !fact.Cutting && (FamilyContent.Classify(fact).Kind == FamilyContentKind.Excluded
                || !fact.HasGeometry && InstanceDrawsNothing(family, fact.ElementId, depth)));

    /// <summary>Whether the instance <paramref name="instanceId"/> of the family is of loaded families that draw nothing,
    /// whichever of its types a type of the family gives it.</summary>
    internal static bool InstanceDrawsNothing(FamilyDocumentTree family, int instanceId, int depth = 0)
    {
        if (family.Data.Records is not { } records || records.Instances?.FirstOrDefault(i => i.Id == instanceId) is not { } instance)
            return false;
        var symbols = (records.Symbols ?? []).ToDictionary(symbol => symbol.Id);
        var wanted = new HashSet<int> { instance.SymbolId, instance.MasterSymbolId };
        // A parameter that chooses the type of the instance (property -1) can give it any symbol a type of the family holds.
        var own = records.Associations.Where(a => a.ElementId == instanceId);
        foreach (var association in FamilyNested.TypeSelectors(own, symbols.GetValueOrDefault(instance.SymbolId),
                     symbols.GetValueOrDefault(instance.MasterSymbolId)))
        {
            if (family.Data.Types is not { Types.Count: > 0 } types) return false;
            foreach (var type in types.Types)
            {
                if (type.Parameters.FirstOrDefault(p => p.Id == association.FamilyParameterId)?.Value is not int chosen) return false;
                wanted.Add(chosen);
            }
        }
        // What the instance hands to its family can there choose the type of an instance, one that draws.
        bool hands = own.Any(a => a.ElementPropertyId is not -1 and not (long)BuiltInParameter.IS_VISIBLE_PARAM)
            || wanted.Any(id => symbols.TryGetValue(id, out var symbol) && symbol.Associations.Any(a => a.ElementPropertyId != -1));
        return wanted.All(id => symbols.TryGetValue(id, out var symbol) && family.Loaded(symbol.FamilyId) is { } loaded
            && !(hands && loaded.Data.Records is { } child && (child.Associations.Any(a => a.ElementPropertyId == -1)
                || (child.Symbols ?? []).Any(s => s.Associations.Any(a => a.ElementPropertyId == -1))))
            && DrawsNothing(loaded, depth + 1));
    }

    /// <summary>The instances whose visibility parameter holds a no in every type of the family: no type shows them. Not one that cuts
    /// a form (<paramref name="cutters"/>: a void is not hidden by its visibility here), nor one with a type that has no number for
    /// the parameter. Only for the family that is read itself (<paramref name="depth"/> 0): the family that holds a loaded one can hand
    /// it a value for the parameter, so that its own types do not say what the instance shows there.</summary>
    internal static HashSet<int> NeverShown(FamilyRecords records, RvtFamilyTypes types, IEnumerable<int> cutters, int depth = 0)
    {
        var shown = new HashSet<int>();
        if (depth > 0 || types.Types.Count == 0 || records.Instances is not { Count: > 0 } instances) return shown;
        var values = types.Types.Select(Meshes.ElementMeshes.ValuesOf).ToList();
        var cutting = cutters.ToHashSet();
        foreach (var instance in instances.Where(instance => instance.Shown && !cutting.Contains(instance.Id)))
        {
            var bound = records.Associations.Where(a => a.ElementId == instance.Id && a.ElementPropertyId == (long)BuiltInParameter.IS_VISIBLE_PARAM)
                .Select(a => a.FamilyParameterId).Distinct().ToList();
            if (bound is [var parameter] && values.All(type => type.TryGetValue(parameter, out double value) && value == 0))
                shown.Add(instance.Id);
        }
        return shown;
    }

    /// <summary>The records without the dimensions that only concern content no type shows, and without the forms no type
    /// draws that no relation names.</summary>
    internal static FamilyRecords Prune(FamilyRecords records)
    {
        // Taken from all the dimensions: one of those left out can be what ties a plane to a pinned one.
        var standing = Standing(records);
        var placed = PruneStretched(PruneGroups(PruneInstances(records, standing)), standing);
        if (records.UndrawnForms is not { Count: > 0 } forms) return placed;
        // A form no type draws that a dimension names carries what that ties: it is computed with its sketches.
        var named = placed.Dimensions.Where(d => !d.OnlyShows).SelectMany(d => d.References).Select(r => r.ElementId)
            .Concat((placed.Instances ?? []).Where(instance => instance.Shown && instance.Host != null).Select(instance => instance.Host!.Value.ElementId)).ToHashSet();
        var computed = placed.Extrusions.Select(form => form.Id).Concat((placed.Revolutions ?? []).Select(form => form.Id))
            .Concat((placed.Sweeps ?? []).Select(form => form.Id)).Where(id => forms.Contains(id) && (named.Contains(id) || placed.StandInVoids.Contains(id))).ToHashSet();
        bool Kept(int id) => !forms.Contains(id) || computed.Contains(id);
        // So is one that holds the sketch plane of a form that is kept (see FamilyRelationReader.Read).
        var hosts = placed.Extrusions.Select(form => (form.Id, Host: form.PlaneHost))
            .Concat((placed.Revolutions ?? []).Select(form => (form.Id, Host: form.PlaneHost)))
            .Concat((placed.Sweeps ?? []).Select(form => (form.Id, Host: form.PathHost))).ToList();
        for (bool more = true; more;)
        {
            more = false;
            foreach (var (_, host) in hosts.Where(form => Kept(form.Id)))
                if (host is { } held && forms.Contains(held.ElementId) && hosts.Any(form => form.Id == held.ElementId) && computed.Add(held.ElementId))
                    more = true;
        }
        return PruneForms(placed with
        {
            Extrusions = [.. placed.Extrusions.Where(form => Kept(form.Id))],
            Revolutions = placed.Revolutions?.Where(form => Kept(form.Id)).ToList(),
            Sweeps = placed.Sweeps?.Where(form => Kept(form.Id)).ToList(),
        }, forms.Where(id => !computed.Contains(id)), standing);
    }

    /// <summary>The records with the instances no type shows (<paramref name="never"/>, see <see cref="NeverShown"/>) taken out of
    /// the shape, and without the relations that place them, for an instance that stands on nothing, is not pinned and is named
    /// by nothing but lengths along no axis (no reader places an instance by one) or angles, each with at most two witnesses,
    /// and those instances. Such an instance has only itself to move: what the relations name besides it
    /// (<see cref="FamilyRecords.LeftOut"/>) has to stand where it does without them, which the model builder checks. An
    /// instance with any other relation is left as it is.</summary>
    internal static (FamilyRecords Records, HashSet<int> Hidden) HideInstances(FamilyRecords records, HashSet<int> never)
    {
        var hidden = new HashSet<int>();
        if (never.Count == 0 || records.Instances is not { } instances) return (records, hidden);
        var dimensions = new HashSet<int>();
        var angles = new HashSet<int>();
        var left = new List<FamilyLeftOut>();
        foreach (var instance in instances.Where(instance => instance.Shown && never.Contains(instance.Id)))
        {
            var lengths = records.Dimensions.Where(d => d.References.Any(r => r.ElementId == instance.Id)).ToList();
            var turns = (records.AngularDimensions ?? []).Where(a => a.References.Any(r => r.ElementId == instance.Id)).ToList();
            var named = lengths.Select(d => d.Id).Concat(turns.Select(a => a.Id)).ToHashSet();
            // Nothing stands on it, it is no member of a group or a shared part, and no form is cut by it.
            if (named.Count == 0 || instance.Pinned || instance.HostId > 0 || instance.Host != null
                || records.CutForms.Values.Any(cutters => cutters.Contains(instance.Id))
                || instances.Any(other => other.Id != instance.Id && (other.HostId == instance.Id || other.Host?.ElementId == instance.Id))
                || records.Referrers.Any(r => r.RecordId == instance.Id && (r.Field == FamilyRules.SuperInstanceField
                    || r.Field == "ElementGroupMembership.GroupMembership.m_groupId"))
                || records.Referrers.Any(r => r.TargetId == instance.Id && r.RecordId != instance.Id && !named.Contains(r.RecordId))
                || records.Extrusions.Any(form => form.PlaneHost?.ElementId == instance.Id)
                || (records.Revolutions ?? []).Any(form => form.PlaneHost?.ElementId == instance.Id)
                || (records.Sweeps ?? []).Any(form => form.PathHost?.ElementId == instance.Id)
                // Only what no reader places an instance by: a length along no axis, and an angle, each of known flags.
                // A chain with more than two witnesses can hold two visible elements to each other; leaving it out would
                // lose that relation with the instance.
                || lengths.Any(d => FamilyModelBuilder.AxisOf(d.Axis) != null || !d.HasKnownFlags || d.IsEquality
                    || !FamilyModelBuilder.KnownSegments(d) || d.References.Count > 2)
                || turns.Any(a => !FamilyRules.IsKnownDimensionFlags(false, a.Flags)
                    || a.SegmentFlags is not (FamilyRules.UnlockedSegmentFlag or FamilyRules.LockedSegmentFlag)
                    || a.References.Count > 2))
                continue;
            hidden.Add(instance.Id);
            dimensions.UnionWith(lengths.Select(d => d.Id));
            angles.UnionWith(turns.Select(a => a.Id));
            left.AddRange(lengths.SelectMany(d => d.References.Where(r => r.ElementId != instance.Id).Select(r => new FamilyLeftOut(d.Id, r))));
            left.AddRange(turns.SelectMany(a => a.References.Where(r => r.ElementId != instance.Id).Select(r => new FamilyLeftOut(a.Id, r))));
        }
        if (hidden.Count == 0) return (records, hidden);
        return (records with
        {
            Instances = [.. instances.Select(instance => hidden.Contains(instance.Id) ? instance with { Shown = false } : instance)],
            Dimensions = [.. records.Dimensions.Where(d => !dimensions.Contains(d.Id))],
            AngularDimensions = records.AngularDimensions?.Where(a => !angles.Contains(a.Id)).ToList(),
            Referrers = [.. records.Referrers.Where(r => !dimensions.Contains(r.RecordId) && !angles.Contains(r.RecordId))],
            LeftOut = [.. records.LeftOut, .. left],
        }, hidden);
    }

    // A level or a pinned plane stays where it is against anything.
    private static bool Holds(FamilyPlaneRecord plane) => plane.ClassName == "Level" || plane.Pinned;

    /// <summary>The planes that stand where they are whatever the parameters are: those that stay
    /// (<see cref="FamilyPlaneRecord.Stays"/>), but for a centre plane or one that defines the origin that dimensions along its
    /// normal tie to a level or a pinned plane, which then holds it.</summary>
    private static HashSet<int> Standing(FamilyRecords records)
    {
        var tied = new Dictionary<int, int>[] { [], [], [] };
        foreach (var dimension in records.Dimensions.Where(d => !d.OnlyShows))
            if (FamilyModelBuilder.AxisOf(dimension.Axis) is int along)
                foreach (var reference in dimension.References.Skip(1))
                    tied[along][FamilyModelBuilder.FindGroup(tied[along], reference.ElementId)] =
                        FamilyModelBuilder.FindGroup(tied[along], dimension.References[0].ElementId);
        bool Tied(FamilyPlaneRecord plane) => FamilyModelBuilder.AxisOf(plane.Normal) is int axis && records.Planes.Any(other =>
            Holds(other) && FamilyModelBuilder.AxisOf(other.Normal) == axis
            && FamilyModelBuilder.FindGroup(tied[axis], other.ElementId) == FamilyModelBuilder.FindGroup(tied[axis], plane.ElementId));
        return records.Planes.Where(plane => plane.Stays && (Holds(plane) || !Tied(plane))).Select(plane => plane.ElementId).ToHashSet();
    }

    /// <summary>The records without the dimensions of the sketches of a form no type draws, when nothing else reaches into
    /// them: each dimension in those sketches, or that names something in them, names nothing outside but planes that stand,
    /// and nothing else refers to anything in them.</summary>
    private static FamilyRecords PruneForms(FamilyRecords records, IEnumerable<int> forms, HashSet<int> standing)
    {
        var users = records.Referrers.Where(r => r.Field == "SketchPlane.m_userId").ToLookup(r => r.RecordId, r => r.TargetId);
        var dropped = new HashSet<FamilyDimensionRecord>(ReferenceEqualityComparer.Instance);
        foreach (int form in forms)
        {
            // The sketches and paths of the form, what is in them, and the sketch planes only they use.
            var own = records.Referrers.Where(r => r.Field == "SketchBase.m_userId" && r.TargetId == form)
                .Select(r => r.RecordId).ToHashSet();
            if (own.Count == 0) continue;
            for (bool changed = true; changed;)
            {
                changed = false;
                foreach (var r in records.Referrers.Where(r => own.Contains(r.TargetId)))
                    if (r.Field is "SketchBase.m_userId" or "SketchMembership.GroupMembership.m_groupId"
                            or "Path3dMembership.GroupMembership.m_groupId"
                        || r.Field == "SketchPlane.m_userId" && users[r.RecordId].All(own.Contains))
                        changed |= own.Add(r.RecordId);
            }
            dropped.UnionWith(DimensionsWithin(records, own, form, standing));
        }
        return Without(records, dropped);
    }

    // What a group can hold besides instances: no type draws any of it.
    internal static readonly HashSet<string> Drawings = ["CurveElem", "VarSketch", "SketchPlane", "LinearDimString", "Alignment"];

    /// <summary>The records without the dimensions of the groups of drawings and of instances no type shows, when nothing else
    /// reaches into them and at most one dimension along an axis ties each to a level or a pinned plane. What a group holds
    /// moves together, but such a plane is not carried along.</summary>
    private static FamilyRecords PruneGroups(FamilyRecords records)
    {
        var groups = records.Referrers.Where(r => r is { ClassName: "ElementGroup", Field: GroupMemberField })
            .ToLookup(r => r.RecordId, r => r.TargetId);
        if (groups.Count == 0) return records;
        var classes = records.Referrers.DistinctBy(r => r.RecordId).ToDictionary(r => r.RecordId, r => r.ClassName);
        var unseen = (records.Instances ?? []).Where(instance => !instance.Shown).Select(instance => instance.Id).ToHashSet();
        var held = records.Planes.Where(Holds).Select(plane => plane.ElementId).ToHashSet();
        var dropped = new HashSet<FamilyDimensionRecord>(ReferenceEqualityComparer.Instance);
        foreach (var group in groups)
        {
            var own = group.ToHashSet();
            // A sketch of a form names it, and a sketch plane of the group can be that of a sketch outside it. What names the
            // group itself, such as a group around it or a dimension, can carry it along with more than it holds.
            if (!own.All(id => unseen.Contains(id) || Drawings.Contains(classes.GetValueOrDefault(id, "")))
                || records.Referrers.Any(r => own.Contains(r.RecordId)
                    && (r.Field == "SketchBase.m_userId" || r.Field == "SketchPlane.m_userId" && !own.Contains(r.TargetId)))
                || records.Referrers.Any(r => r.TargetId == group.Key && r.RecordId != group.Key && !own.Contains(r.RecordId)
                    && r.Field != "ElementGroupType.m_definingGroupInstId"))
                continue;
            var inside = DimensionsWithin(records, own, group.Key, held);
            // shortcut: two ties along an axis could ask the group to stretch; allow two that never move once a family has them.
            if (inside.Where(d => !d.OnlyShows && d.References.Any(r => !own.Contains(r.ElementId)))
                    .GroupBy(d => FamilyModelBuilder.AxisOf(d.Axis)).All(ties => ties.Count() == 1))
                dropped.UnionWith(inside);
        }
        return Without(records, dropped);
    }

    // The dimensions in a part of the family, or that name something in it, if they name nothing outside it but planes that
    // stand and nothing else refers to anything in it; none otherwise.
    private static IReadOnlyList<FamilyDimensionRecord> DimensionsWithin(FamilyRecords records, HashSet<int> own, int owner,
        HashSet<int> standing)
    {
        var inside = records.Dimensions.Where(d => own.Contains(d.Id) || d.References.Any(r => own.Contains(r.ElementId))).ToList();
        var known = own.Concat(inside.Select(d => d.Id)).Append(owner).ToHashSet();
        return inside.All(d => d.References.All(r => own.Contains(r.ElementId) || standing.Contains(r.ElementId)))
            && records.Referrers.All(r => !own.Contains(r.TargetId) || known.Contains(r.RecordId))
            ? inside : [];
    }

    private static FamilyRecords Without(FamilyRecords records, HashSet<FamilyDimensionRecord> dropped) =>
        dropped.Count == 0 ? records : records with { Dimensions = records.Dimensions.Where(d => !dropped.Contains(d)).ToList() };

    /// <summary>The planes that lengths from plane to plane, each labelled or locked, hold to one that stands: each goes where
    /// those say, whatever is locked to it.</summary>
    private static HashSet<int> Held(FamilyRecords records, HashSet<int> standing)
    {
        var planes = records.Planes.ToDictionary(plane => plane.ElementId);
        var parents = new Dictionary<int, int>[] { [], [], [] };
        foreach (var dimension in records.Dimensions)
            if (dimension is { References.Count: 2, SegmentFlags: [var flags], ParameterIds: [var parameter] }
                && (parameter != -1 || flags == FamilyRules.LockedSegmentFlag) && !dimension.DrivenSegments.Contains(0)
                && FamilyModelBuilder.AxisOf(dimension.Axis) is int along
                && dimension.References.All(r => planes.ContainsKey(r.ElementId)))
                parents[along][FamilyModelBuilder.FindGroup(parents[along], dimension.References[1].ElementId)] =
                    FamilyModelBuilder.FindGroup(parents[along], dimension.References[0].ElementId);
        return records.Planes.Where(plane => FamilyModelBuilder.AxisOf(plane.Normal) is int axis && standing.Any(other =>
                FamilyModelBuilder.AxisOf(planes[other].Normal) == axis
                && FamilyModelBuilder.FindGroup(parents[axis], other) == FamilyModelBuilder.FindGroup(parents[axis], plane.ElementId)))
            .Select(plane => plane.ElementId).ToHashSet();
    }

    /// <summary>The records without the alignments that lock planes of an instance no type shows to planes of the family, where the
    /// instance has a number of its own that moves two of them apart (its symbol has them another distance apart than the symbol it
    /// was made from): it stretches with those planes and, showing nothing, is none of the shape. Only an instance that nothing else
    /// names or stands on, and that only locks name. One that is bound to a family parameter other than its visibility is left as
    /// it is, unless the binding moves nothing of its loaded family (<see cref="FamilyRecords.ShapelessBindings"/>). So is one
    /// hosted on a work plane, unless the plane can only move it along an axis none of its locks measures: it is square to an axis,
    /// and follows a reference plane of the family square to that axis which no angle turns. What the
    /// locks name has to stand without them (<see cref="FamilyRecords.LeftOut"/>), each plane standing or driven by the planes it
    /// is measured to: whether Revit stretches the instance or carries with it a plane that nothing else drives is not known.</summary>
    private static FamilyRecords PruneStretched(FamilyRecords records, HashSet<int> standing)
    {
        if (records.Instances is not { } instances) return records;
        var planes = records.Planes.Select(plane => plane.ElementId).ToHashSet();
        var symbols = (records.Symbols ?? []).ToDictionary(symbol => symbol.Id);
        var dropped = new HashSet<FamilyDimensionRecord>(ReferenceEqualityComparer.Instance);
        var left = new List<FamilyLeftOut>();
        ILookup<int, FamilyDimensionRecord>? byWitness = null;
        ILookup<int, FamilyReferrer>? outgoing = null, incoming = null;
        foreach (var instance in instances.Where(instance => !instance.Shown && !instance.Pinned))
        {
            if (!symbols.TryGetValue(instance.SymbolId, out var own) || !symbols.TryGetValue(instance.MasterSymbolId, out var master))
                continue;
            // Index each dimension once per witness element; multiple tags of that element still name one dimension.
            byWitness ??= records.Dimensions.SelectMany(d => d.References.Select(r => r.ElementId).Distinct(),
                (dimension, id) => (dimension, id)).ToLookup(entry => entry.id, entry => entry.dimension);
            if (!byWitness.Contains(instance.Id)) continue;
            // Index the referrers once too: each instance reads only its own rows.
            outgoing ??= records.Referrers.ToLookup(r => r.RecordId);
            incoming ??= records.Referrers.ToLookup(r => r.TargetId);
            var named = byWitness[instance.Id];
            var ids = named.Select(d => d.Id).ToHashSet();
            if (!named.All(d => d is { IsAlignment: true, References: [var x, var y], SegmentFlags: [FamilyRules.LockedSegmentFlag],
                        SegmentValues: [var gap], DrivenSegments.Count: 0 } && d.HasKnownFlags && Math.Abs(gap) <= 1e-6
                    && d.ParameterIds.All(parameter => parameter == -1) && FamilyModelBuilder.AxisOf(d.Axis) != null
                    && x.SubTag == -1 && y.SubTag == -1 && (x.ElementId == instance.Id && planes.Contains(y.ElementId)
                        || y.ElementId == instance.Id && planes.Contains(x.ElementId)))
                || (records.AngularDimensions ?? []).Any(a => a.References.Any(r => r.ElementId == instance.Id))
                || own.Associations.Count > 0 || master.Associations.Count > 0
                || records.Associations.Any(a => a.ElementId == instance.Id && a.ElementPropertyId != (long)BuiltInParameter.IS_VISIBLE_PARAM
                    && !records.ShapelessBindings.Contains((a.ElementId, a.ElementPropertyId)))
                || records.CutForms.Values.Any(cutters => cutters.Contains(instance.Id))
                || instances.Any(other => other.Id != instance.Id && (other.HostId == instance.Id || other.Host?.ElementId == instance.Id))
                || outgoing[instance.Id].Any(r => r.Field == FamilyRules.SuperInstanceField
                    || r.Field == "ElementGroupMembership.GroupMembership.m_groupId")
                || incoming[instance.Id].Any(r => r.RecordId != instance.Id && !ids.Contains(r.RecordId))
                || records.Extrusions.Any(form => form.PlaneHost?.ElementId == instance.Id)
                || (records.Revolutions ?? []).Any(form => form.PlaneHost?.ElementId == instance.Id)
                || (records.Sweeps ?? []).Any(form => form.PathHost?.ElementId == instance.Id))
                continue;
            // Each lock: the axis, the tag of the plane of the instance and the plane of the family.
            var locks = named.Select(d => (Axis: FamilyModelBuilder.AxisOf(d.Axis)!.Value,
                Tag: d.References.Single(r => r.ElementId == instance.Id).GeometryTag,
                Plane: d.References.Single(r => r.ElementId != instance.Id).ElementId)).ToList();
            if ((instance.HostId > 0 || instance.Host != null)
                && !(instance is { Host: { } on, HostNormal: { } normal } && FamilyModelBuilder.AxisOf(normal) is int moves
                    && locks.All(held => held.Axis != moves)
                    && records.Planes.Any(plane => plane.ElementId == on.ElementId && FamilyModelBuilder.AxisOf(plane.Normal) == moves)
                    && !(records.AngularDimensions ?? []).Any(a => a.References.Any(r => r.ElementId == on.ElementId))))
                continue;
            // Where the plane of a symbol is along an axis from the point the instance stands at; null when it is not square to it.
            double? At(FamilySymbolRecord symbol, int tag, int axis)
            {
                if (!symbol.Planes.TryGetValue(tag, out var plane)) return null;
                double turned = Enumerable.Range(0, 3).Sum(column => plane.Normal[column] * instance.Basis[column][axis]);
                return Math.Abs(Math.Abs(turned) - 1) > 1e-6 ? null : turned * Enumerable.Range(0, 3).Sum(i => plane.Normal[i] * plane.Origin[i]);
            }
            var apart = locks.SelectMany(first => locks.Where(second => second.Axis == first.Axis && second.Plane > first.Plane)
                .Select(second => (first, second))).ToList();
            if (apart.Count == 0 || !apart.All(pair => At(own, pair.first.Tag, pair.first.Axis) is double a
                    && At(own, pair.second.Tag, pair.first.Axis) is double b && At(master, pair.first.Tag, pair.first.Axis) is double c
                    && At(master, pair.second.Tag, pair.first.Axis) is double d && Math.Abs((a - b) - (c - d)) > 1e-6))
                continue;
            // A label, a lock or an equality between planes drives them; an unlocked length does not.
            if (!locks.All(held => standing.Contains(held.Plane) || byWitness[held.Plane].Any(d => !d.OnlyShows && !ids.Contains(d.Id)
                    && d.References.All(r => planes.Contains(r.ElementId))
                    && (d.IsEquality || d.ParameterIds.Any(parameter => parameter != -1)
                        || d.SegmentFlags.Contains(FamilyRules.LockedSegmentFlag)))))
                continue;
            dropped.UnionWith(named);
            left.AddRange(named.SelectMany(d => d.References.Where(r => r.ElementId != instance.Id).Select(r => new FamilyLeftOut(d.Id, r))));
        }
        if (dropped.Count == 0) return records;
        var droppedIds = dropped.Select(d => d.Id).ToHashSet();
        return Without(records, dropped) with
        {
            Referrers = [.. records.Referrers.Where(r => !droppedIds.Contains(r.RecordId))],
            LeftOut = [.. records.LeftOut, .. left],
        };
    }

    /// <summary>The records without the dimensions that only place instances no type shows, and the groups of such: those that
    /// only show a distance, and the locks along an axis in which what the instances hold together is held only to planes that
    /// stand, or to one thing: a plane held from one that stands, or anything while nothing changes the instances. The others
    /// stay: what they tie together stays tied, or the family is refused.</summary>
    private static FamilyRecords PruneInstances(FamilyRecords records, HashSet<int> standing)
    {
        var instances = (records.Instances ?? []).Where(instance => !instance.Shown).ToList();
        if (instances.Count == 0) return records;
        var unseen = instances.Select(instance => instance.Id).ToHashSet();
        var groups = records.Referrers.Where(r => r is { ClassName: "ElementGroup", Field: GroupMemberField })
            .GroupBy(r => r.RecordId, r => r.TargetId).ToList();
        for (bool changed = true; changed;)
        {
            changed = false;
            foreach (var group in groups)
                if (group.All(unseen.Contains)) changed |= unseen.Add(group.Key);
        }

        // What groups, shared parts and dimensions hold together moves together.
        var parents = new Dictionary<int, int>();
        int Part(int id) => FamilyModelBuilder.FindGroup(parents, id);
        void Together(IEnumerable<int> ids)
        {
            int? first = null;
            foreach (int id in ids.Where(unseen.Contains))
                if (first is int other) parents[Part(id)] = Part(other);
                else first = id;
        }
        foreach (var group in groups.Where(group => unseen.Contains(group.Key))) Together(group.Append(group.Key));
        foreach (var r in records.Referrers.Where(r => r.Field == FamilyRules.SuperInstanceField)) Together([r.RecordId, r.TargetId]);
        foreach (var dimension in records.Dimensions) Together(dimension.References.Select(r => r.ElementId));

        var planes = records.Planes.ToDictionary(plane => plane.ElementId);
        // A plane is one thing whatever a reference names of it.
        FamilyReference Target(FamilyReference r) => planes.ContainsKey(r.ElementId) ? new(r.ElementId, 0, 0) : r;
        // A work plane that follows nothing stands too.
        var still = instances.Where(i => i.HostId > 0 && i.Host == null).Select(i => i.HostId).ToHashSet();
        bool Stays(FamilyReference r) => still.Contains(r.ElementId) || standing.Contains(r.ElementId);
        var held = Held(records, standing);
        // A parameter that reaches an instance can change it in a type.
        var changeable = instances.Where(i => records.Associations.Any(a => a.ElementId == i.Id
                    && a.ElementPropertyId != (long)BuiltInParameter.IS_VISIBLE_PARAM)
                || (records.Symbols ?? []).Any(s => (s.Id == i.SymbolId || s.Id == i.MasterSymbolId) && s.Associations.Count > 0))
            .Select(i => Part(i.Id)).ToHashSet();

        // Whether the dimension can only ever place the instances.
        bool OnlyPlaces(FamilyDimensionRecord dimension) =>
            dimension.ParameterIds.All(parameter => parameter == -1)
            && (dimension.References.All(r => unseen.Contains(r.ElementId))
                || dimension.References.Count == 2 && FamilyRules.IsKnownDimensionFlags(dimension.IsAlignment, dimension.Flags)
                    && (dimension.IsAlignment || (dimension.Flags & FamilyRules.EqualityDimensionFlag) == 0));

        var involved = records.Dimensions.Where(d => !d.OnlyShows && d.References.Any(r => unseen.Contains(r.ElementId))).ToList();
        IEnumerable<(int Part, int Axis)> Along(FamilyDimensionRecord dimension) =>
            dimension.References.Where(r => unseen.Contains(r.ElementId))
                .Select(r => (Part(r.ElementId), FamilyModelBuilder.AxisOf(dimension.Axis) ?? -1));
        var targets = new Dictionary<(int Part, int Axis), HashSet<FamilyReference>>();
        HashSet<FamilyReference> TargetsOf((int, int) key) =>
            targets.TryGetValue(key, out var held) ? held : targets[key] = [];
        var tied = new HashSet<(int Part, int Axis)>();
        foreach (var dimension in involved)
            foreach (var key in Along(dimension))
            {
                if (!OnlyPlaces(dimension)) tied.Add(key);
                TargetsOf(key).UnionWith(dimension.References.Where(r => !unseen.Contains(r.ElementId)).Select(Target));
            }
        // A work plane holds what stands on it, along its normal, to what it follows.
        foreach (var instance in instances.Where(i => i.HostId > 0))
            if (instance.HostNormal is { } normal && FamilyModelBuilder.AxisOf(normal) is int axis)
                TargetsOf((Part(instance.Id), axis)).Add(Target(instance.Host ?? new(instance.HostId, 0, 0)));

        bool Free((int Part, int Axis) key) => !tied.Contains(key)
            && (TargetsOf(key).All(Stays) || TargetsOf(key).Count == 1
                && (!changeable.Contains(key.Part) || TargetsOf(key).All(target => held.Contains(target.ElementId))));
        var dropped = new HashSet<FamilyDimensionRecord>(involved.Where(d => OnlyPlaces(d)
            && FamilyModelBuilder.AxisOf(d.Axis) != null && Along(d).All(Free)), ReferenceEqualityComparer.Instance);
        return records with
        {
            Dimensions = records.Dimensions.Where(d => !dropped.Contains(d)
                && !(d.OnlyShows && d.References.Any(r => unseen.Contains(r.ElementId)))).ToList(),
        };
    }
}
