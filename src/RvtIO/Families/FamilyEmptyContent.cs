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
        var wanted = new HashSet<int> { instance.SymbolId, instance.MasterSymbolId };
        // A parameter that chooses the type of the instance (property -1) can give it any symbol a type of the family holds.
        foreach (var association in records.Associations.Where(a => a.ElementId == instanceId && a.ElementPropertyId == -1))
        {
            if (family.Data.Types is not { } types) return false;
            foreach (var type in types.Types)
            {
                if (type.Parameters.FirstOrDefault(p => p.Id == association.FamilyParameterId)?.Value is not int chosen) return false;
                wanted.Add(chosen);
            }
        }
        var symbols = (records.Symbols ?? []).ToDictionary(symbol => symbol.Id);
        // What the instance hands to its family can there choose the type of an instance, one that draws.
        bool hands = records.Associations.Any(a => a.ElementId == instanceId
                && a.ElementPropertyId is not -1 and not (long)BuiltInParameter.IS_VISIBLE_PARAM)
            || wanted.Any(id => symbols.TryGetValue(id, out var symbol) && symbol.Associations.Count > 0);
        return wanted.All(id => symbols.TryGetValue(id, out var symbol) && family.Loaded(symbol.FamilyId) is { } loaded
            && !(hands && loaded.Data.Records?.Associations.Any(a => a.ElementPropertyId == -1) == true)
            && DrawsNothing(loaded, depth + 1));
    }

    /// <summary>The records without the dimensions that only concern content no type shows, and without the forms no type
    /// draws that no relation names.</summary>
    internal static FamilyRecords Prune(FamilyRecords records)
    {
        // Taken from all the dimensions: one of those left out can be what ties a plane to a pinned one.
        var standing = Standing(records);
        var placed = PruneInstances(records, standing);
        if (records.UndrawnForms is not { Count: > 0 } forms) return placed;
        // A form no type draws that a dimension names carries what that ties: it is computed with its sketches.
        var named = placed.Dimensions.Where(d => !d.OnlyShows).SelectMany(d => d.References).Select(r => r.ElementId).ToHashSet();
        var computed = placed.Extrusions.Select(form => form.Id).Concat((placed.Revolutions ?? []).Select(form => form.Id))
            .Concat((placed.Sweeps ?? []).Select(form => form.Id)).Where(id => forms.Contains(id) && named.Contains(id)).ToHashSet();
        bool Kept(int id) => !forms.Contains(id) || computed.Contains(id);
        return PruneForms(placed with
        {
            Extrusions = [.. placed.Extrusions.Where(form => Kept(form.Id))],
            Revolutions = placed.Revolutions?.Where(form => Kept(form.Id)).ToList(),
            Sweeps = placed.Sweeps?.Where(form => Kept(form.Id)).ToList(),
        }, forms.Where(id => !computed.Contains(id)), standing);
    }

    /// <summary>The planes that stand where they are whatever the parameters are: those that stay
    /// (<see cref="FamilyPlaneRecord.Stays"/>), but for a centre plane or one that defines the origin that dimensions along its
    /// normal tie to a level or a pinned plane, which then holds it.</summary>
    private static HashSet<int> Standing(FamilyRecords records)
    {
        static bool Holds(FamilyPlaneRecord plane) => plane.ClassName == "Level" || plane.Pinned;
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
            var inside = records.Dimensions.Where(d => own.Contains(d.Id) || d.References.Any(r => own.Contains(r.ElementId))).ToList();
            var known = own.Concat(inside.Select(d => d.Id)).Append(form).ToHashSet();
            if (inside.All(d => d.References.All(r => own.Contains(r.ElementId) || standing.Contains(r.ElementId)))
                && records.Referrers.All(r => !own.Contains(r.TargetId) || known.Contains(r.RecordId)))
                dropped.UnionWith(inside);
        }
        return dropped.Count == 0 ? records : records with { Dimensions = records.Dimensions.Where(d => !dropped.Contains(d)).ToList() };
    }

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

    /// <summary>The records without the dimensions that only place instances no type shows, and the groups of such: those that
    /// only show a distance, and the locks along an axis in which what the instances hold together is held only to planes that
    /// stand, or to one thing: a plane held from one that stands, or anything while nothing changes the instances. The others
    /// stay: what they tie together stays tied, or the family is refused.</summary>
    private static FamilyRecords PruneInstances(FamilyRecords records, HashSet<int> standing)
    {
        var instances = (records.Instances ?? []).Where(instance => !instance.Shown).ToList();
        if (instances.Count == 0) return records;
        var unseen = instances.Select(instance => instance.Id).ToHashSet();
        var groups = records.Referrers
            .Where(r => r is { ClassName: "ElementGroup", Field: "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId" })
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
