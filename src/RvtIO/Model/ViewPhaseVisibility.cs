using RvtIO.BuiltIns;

namespace RvtIO.Model;

/// <summary>
/// What a view does not draw because of its phase, its phase filter, its design options, its filters and its switch for
/// analytical model categories.
/// Phase: an element's status in the view's phase (Revit's ElementOnPhaseStatus) picks a slot of the filter's stored table
/// (PhaseFilterElem.m_phaseStatusPresentation), where 0 is "Not Displayed". No filter draws an element built after the
/// view's phase or demolished before it. Rooms and spaces are drawn only in their own phase. A part of a stair or railing
/// stores no phase and takes its owner's, and is left out with an owner the view leaves out.
/// Design options: an option's element is drawn only in the option the view shows for the set - the one the view picks,
/// else the set's primary.
/// Filters: an element that a filter of the view selects (its category is one of the filter's and its rules hold) is not drawn
/// when the view switches the filter on and does not show what it selects. The graphic overrides of a filter are not applied.
/// Without the evidence (no stored view phase, no filter or "None", an undecoded table, an unresolved option, a filter rule
/// that does not decide) nothing is left out.
/// </summary>
// shortcut: the "overridden" presentation prints as by category, until the print applies graphic overrides.
internal static class ViewPhaseVisibility
{
    private const int NotDisplayed = 0;
    // The table's slots are ElementOnPhaseStatus: None, Past, Existing, Demolished, New, Temporary, Future.
    private const int Existing = 2, Demolished = 3, New = 4, Temporary = 5, Slots = 7;

    /// <summary>The elements the view does not draw: the ones it hides itself and the ones its phase or design options leave
    /// out; null when there are none.</summary>
    internal static IReadOnlySet<int>? HiddenInView(RevitFileInfo info, int viewId)
    {
        var hidden = info.ViewHiddenElements?.GetValueOrDefault(viewId);
        var leftOut = LeftOut(info, viewId);
        if (hidden == null) return leftOut.Count == 0 ? null : leftOut;
        var all = new HashSet<int>(leftOut.Concat(hidden));
        AddParts(info, all);
        return all;
    }

    // A stair or railing the view leaves out takes its runs, supports and rails with it.
    private static void AddParts(RevitFileInfo info, HashSet<int> hidden)
    {
        var parts = (info.PhaseGroups ??= ElementGroups.Of(info)).PartsByOwner;
        var owners = new Stack<int>(hidden.Where(parts.ContainsKey));
        while (owners.TryPop(out int owner))
            foreach (int part in parts[owner])
                if (hidden.Add(part) && parts.ContainsKey(part)) owners.Push(part);
    }

    /// <summary>Whether the view leaves the element out. For a check per element: no combined set is built.</summary>
    internal static bool Hides(RevitFileInfo info, int viewId, int elementId) =>
        info.ViewHiddenElements?.GetValueOrDefault(viewId)?.Contains(elementId) == true
        || LeftOut(info, viewId).Contains(elementId);

    /// <summary>The elements the view's phase and design options leave out. Without a view: the ones that do not exist in the
    /// last project phase or belong to a non-primary option, as the meshes are filtered.</summary>
    internal static IReadOnlySet<int> LeftOut(RevitFileInfo info, int? viewId) =>
        info.LeftOutByView.GetOrAdd(viewId ?? -1, _ => viewId is int id ? Of(info, id) : WithoutView(info));

    private static HashSet<int> WithoutView(RevitFileInfo info)
    {
        var options = DesignOptions.Of(info.Elements);
        var lastPhase = ProductRules.BuildExportPhaseFilter(info, exportPhaseId: null, lastPhaseByDefault: true);
        var phased = PhaseSources(info);
        var leftOut = info.Elements.Where(e => options.InNonPrimaryOption(e) == true || lastPhase?.Excludes(phased(e)) == true)
            .Select(e => e.Id).ToHashSet();
        if (leftOut.Count > 0) AddParts(info, leftOut);
        return leftOut;
    }

    private static HashSet<int> Of(RevitFileInfo info, int viewId)
    {
        var leftOut = OfPhaseAndOptions(info, viewId);
        leftOut.UnionWith(FilteredOut(info, viewId));
        if (info.ViewsWithoutAnalyticalModels?.Contains(viewId) == true)
            leftOut.UnionWith((info.PhaseGroups ??= ElementGroups.Of(info)).Analytical);
        if (leftOut.Count > 0) AddParts(info, leftOut);
        return leftOut;
    }

    /// <summary>The elements a filter of the view hides: those a filter that is switched on and set not to show selects.
    /// A filter whose rules cannot decide an element (<see cref="ParameterFilter.Matches"/>) hides nothing of it.</summary>
    private static IEnumerable<int> FilteredOut(RevitFileInfo info, int viewId)
    {
        var hiding = new List<ParameterFilter>();
        foreach (var setting in info.ViewFilters?.GetValueOrDefault(viewId) ?? [])
            if (setting is { Visible: false, Enabled: true } && info.ParameterFilters?.GetValueOrDefault(setting.FilterId) is { } filter)
                hiding.Add(filter);
        if (hiding.Count == 0) return [];
        return info.Elements.Where(element => hiding.Any(filter => filter.Matches(element) == true)).Select(element => element.Id);
    }

    private static HashSet<int> OfPhaseAndOptions(RevitFileInfo info, int viewId)
    {
        var groups = info.PhaseGroups ??= ElementGroups.Of(info);
        var options = groups.Options;
        // A stored pair names a set and the option the view shows for it; the option tells which is which.
        var picked = new Dictionary<int, int>();
        foreach (var (first, second) in info.ViewDesignOptionOverrides?.GetValueOrDefault(viewId) ?? [])
            if (options.SetOf(second) == first) picked[first] = second;
            else if (options.SetOf(first) == second) picked[second] = first;

        var view = groups.ById.GetValueOrDefault(viewId);
        var order = info.SerializedProjectPhaseIds ?? [];
        int viewPhase = Stored(view, BuiltInParameter.VIEW_PHASE) ?? -1;
        int at = viewPhase >= 0 ? Array.IndexOf(order, viewPhase) : -1;
        int[]? table = at >= 0 && Stored(view, BuiltInParameter.VIEW_PHASE_FILTER) is int filterId and > 0
            ? groups.ById.GetValueOrDefault(filterId)?.SerializedPhaseStatusPresentation
            : null;

        var leftOut = new HashSet<int>();
        foreach (var (option, ids) in groups.ByOption)
            if (OtherOption(option))
                leftOut.UnionWith(ids);
        if (at < 0) return leftOut;
        foreach (var (room, ids) in groups.RoomsByPhase)
            if (room != viewPhase && Array.IndexOf(order, room) >= 0)
                leftOut.UnionWith(ids);
        if (table is not { Length: Slots }) return leftOut;
        foreach (var (phases, ids) in groups.ByPhases)
            if (NotDrawn(phases.Created, phases.Demolished))
                leftOut.UnionWith(ids);
        return leftOut;

        bool OtherOption(int option)
        {
            if (options.SetOf(option) is not int set) return false;
            int? shown = picked.TryGetValue(set, out int own) ? own : options.PrimaryOf(set);
            return shown != null && shown != option;
        }

        bool NotDrawn(int createdId, int demolishedId)
        {
            int created = Array.IndexOf(order, createdId);
            if (created < 0) return false;
            int demolished = Array.IndexOf(order, demolishedId);
            if (created > at || demolished >= 0 && demolished < at) return true;
            int status = demolished == at
                ? created == at ? Temporary : Demolished
                : created == at ? New : Existing;
            return table[status] == NotDisplayed;
        }
    }

    /// <summary>The elements of a file by what decides whether a view draws them, gathered once: a view then judges each
    /// design option and each pair of phases, not each element.</summary>
    internal sealed record ElementGroups(DesignOptions Options, Dictionary<int, Element> ById,
        Dictionary<int, List<int>> ByOption, Dictionary<(int Created, int Demolished), List<int>> ByPhases,
        Dictionary<int, List<int>> RoomsByPhase, Dictionary<int, List<int>> PartsByOwner, List<int> Analytical)
    {
        internal static ElementGroups Of(RevitFileInfo info)
        {
            var groups = new ElementGroups(DesignOptions.Of(info.Elements), [], [], [], [], [], []);
            var elements = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(info.Elements);
            groups.ById.EnsureCapacity(elements.Length);
            foreach (var element in elements) groups.ById.TryAdd(element.Id, element);
            var phased = PhaseSources(info);
            foreach (var element in elements)
            {
                if (element.NativeHeaderDesignOptionId is int option and > 0) Add(groups.ByOption, option, element.Id);
                if (IsAnalyticalModel(element.CategoryId)) groups.Analytical.Add(element.Id);
                if (IsPartWithOwner(element)) Add(groups.PartsByOwner, element.SerializedOwningElementId!.Value, element.Id);
                if (element.CategoryId is (int)BuiltInCategory.OST_Rooms or (int)BuiltInCategory.OST_MEPSpaces)
                {
                    if (element.SerializedRoomPhaseId is int room) Add(groups.RoomsByPhase, room, element.Id);
                    continue;
                }
                var source = phased(element);
                if (source.SerializedCreatedPhaseId is int created)
                    Add(groups.ByPhases, (created, source.SerializedDemolishedPhaseId ?? -1), element.Id);
            }
            return groups;

            static void Add<TKey>(Dictionary<TKey, List<int>> map, TKey key, int id) where TKey : notnull
            {
                if (!map.TryGetValue(key, out var ids)) map.Add(key, ids = []);
                ids.Add(id);
            }
        }
    }

    /// <summary>Whether the element is a part of a stair or railing whose owner is known. A railing on a stair is not: it is an element of its own.</summary>
    internal static bool IsPartWithOwner(Element element) => element.CategoryId != (int)BuiltInCategory.OST_StairsRailing
        && IsStairOrRailingPart(element.CategoryId) && element.SerializedOwningElementId is > 0;

    /// <summary>The element whose phases decide: itself, or for a part of a stair or railing that stores none, the nearest
    /// owner (SerializedOwningElementId) that does.</summary>
    private static Func<Element, Element> PhaseSources(RevitFileInfo info)
    {
        Dictionary<int, Element>? byId = null;
        return element =>
        {
            var at = element;
            // A baluster is two owners away from its railing; the limit also ends a chain that loops.
            for (int step = 0; step < 4 && at.SerializedCreatedPhaseId is null or -1 && IsStairOrRailingPart(at.CategoryId)
                && at.SerializedOwningElementId is int ownerId; step++)
            {
                byId ??= info.Elements.GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First());
                if (!byId.TryGetValue(ownerId, out var owner)) break;
                at = owner;
            }
            return at;
        };
    }

    // The categories of Revit's Analytical Model Categories tab.
    private static bool IsAnalyticalModel(int? categoryId) => (BuiltInCategory?)categoryId is
        BuiltInCategory.OST_BoundaryConditions or BuiltInCategory.OST_AnalyticalNodes
        or BuiltInCategory.OST_BeamAnalytical or BuiltInCategory.OST_BraceAnalytical or BuiltInCategory.OST_ColumnAnalytical
        or BuiltInCategory.OST_FloorAnalytical or BuiltInCategory.OST_WallAnalytical
        or BuiltInCategory.OST_FoundationSlabAnalytical or BuiltInCategory.OST_IsolatedFoundationAnalytical
        or BuiltInCategory.OST_WallFoundationAnalytical or BuiltInCategory.OST_LinksAnalytical
        or BuiltInCategory.OST_PointLoads or BuiltInCategory.OST_LineLoads or BuiltInCategory.OST_AreaLoads
        or BuiltInCategory.OST_InternalPointLoads or BuiltInCategory.OST_InternalLineLoads
        or BuiltInCategory.OST_InternalAreaLoads;

    private static bool IsStairOrRailingPart(int? categoryId) => (BuiltInCategory?)categoryId is
        BuiltInCategory.OST_StairsRuns or BuiltInCategory.OST_StairsLandings or BuiltInCategory.OST_StairsTrisers
        or BuiltInCategory.OST_StairsSupports or BuiltInCategory.OST_StairsStringerCarriage
        or BuiltInCategory.OST_StairsRailing or BuiltInCategory.OST_StairsRailingBaluster
        or BuiltInCategory.OST_RailingTopRail or BuiltInCategory.OST_RailingHandRail;

    // The reader fills a view without a stored value with a default; only the view's own value counts.
    private static int? Stored(Element? view, BuiltInParameter parameter) =>
        view?.NativeStoredParameterIds?.Contains((int)parameter) == true
            ? view.ParameterById((int)parameter)?.Value as int?
            : null;
}

