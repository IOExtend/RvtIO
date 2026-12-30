using RvtIO.Geometry;
using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Parsing;

internal static partial class ElementBuilder
{
    private const int DoorsCategoryId = -2000023, WindowsCategoryId = -2000014, StructuralFramingCategoryId = -2001320,
        CableTrayFittingsCategoryId = (int)BuiltIns.BuiltInCategory.OST_CableTrayFitting;

    /// <summary>Computed door/window area uses Coarse solids including non-visible objects.
    /// This separate view is placed like the visible body and never replaces the element's geometry.</summary>
    internal static void ApplyCoarseDoorWindowSurfaces(RevitFileInfo info, ParsingState state)
    {
        var candidates = new List<Element>();
        foreach (var element in info.Elements)
            if (element.CategoryId is DoorsCategoryId or WindowsCategoryId or StructuralColumnsCategoryId
                or StructuralFramingCategoryId or CableTrayFittingsCategoryId)
                candidates.Add(element);

        // The temporary decoded bodies are large. Bound the number built at the same time.
        if (TfBlockDeserializer.RequiresOrderedIdReads || SymbolDiagPath != null
            || Environment.GetEnvironmentVariable("RVTIO_GREPV2_DBG") == "1"
            || Environment.GetEnvironmentVariable("RVTIO_GREPV2_DBG_ID") is { Length: > 0 }
            || Environment.GetEnvironmentVariable("RVTIO_TOPO") is { Length: > 0 }
            || Environment.GetEnvironmentVariable("RVTIO_MESH_DIAG") is { Length: > 0 })
        {
            foreach (var element in candidates) Apply(element);
        }
        else Parallel.ForEach(candidates, new ParallelOptions { MaxDegreeOfParallelism = 2 }, Apply);

        void Apply(Element element)
        {
            if (element.CategoryId is StructuralColumnsCategoryId or StructuralFramingCategoryId
                or CableTrayFittingsCategoryId)
            {
                if (element.CategoryId == StructuralColumnsCategoryId) ApplyMediumLevelVolume(element, state);
                else ApplyMediumLevelGeometry(element, state);
                return;
            }
            uint id = (uint)element.Id;
            state.FamilyInstanceTransforms.TryGetValue(id, out var transformOnly);
            var visited = new HashSet<uint>();
            const GRepBlockStore.DetailAlternatives alternatives =
                GRepBlockStore.DetailAlternatives.Coarse | GRepBlockStore.DetailAlternatives.CoarseQuantities;
            if (!state.GrepBlocks.HasDetailAlternative(id, alternatives, visited)
                && !(transformOnly != null
                    && state.GrepBlocks.HasDetailAlternative((uint)Math.Max(transformOnly.SymbolId, 0), alternatives, visited)))
                return;

            state.GrepBlocks.TryGetValue(id, out var grep);
            var coarse = BuildQuantityGeometry(element.Id, grep, state, GeometryDetail.CoarseQuantities);
            element.CoarseSurfaceArea = BrepMeasures.SurfaceAreaCurrent(coarse);
        }
    }

    /// <summary>The volume of the taken solids of a column at the Medium detail level, when the element has alternatives for it.
    /// Nothing is decoded for an element without them.</summary>
    private static void ApplyMediumLevelVolume(Element element, ParsingState state)
    {
        uint id = (uint)element.Id;
        state.FamilyInstanceTransforms.TryGetValue(id, out var transformOnly);
        var visited = new HashSet<uint>();
        const GRepBlockStore.DetailAlternatives alternativeLevel = GRepBlockStore.DetailAlternatives.Medium;
        if (!state.GrepBlocks.HasDetailAlternative(id, alternativeLevel, visited)
            && !(transformOnly != null
                && state.GrepBlocks.HasDetailAlternative((uint)Math.Max(transformOnly.SymbolId, 0), alternativeLevel, visited)))
            return;
        state.GrepBlocks.TryGetValue(id, out var grep);
        element.HasMediumAlternatives = true;
        var medium = BuildQuantityGeometry(element.Id, grep, state, GeometryDetail.Medium);
        element.MediumSolidTotals = BrepMeasures.NodeSolidTotalsCurrent(medium);
        element.MediumGeometry = medium ?? new GeometryData();
    }

    /// <summary>Keeps the geometry a structural framing member or cable tray fitting has at the Medium detail level, for a view
    /// drawn at that level, when it has alternatives for it. One with no faces at that level keeps an empty geometry.</summary>
    private static void ApplyMediumLevelGeometry(Element element, ParsingState state)
    {
        var medium = GeometryAtDetailLevel(element, state, 2);
        if (!ReferenceEquals(medium, element.Geometry)) element.MediumGeometry = medium ?? new GeometryData();
    }
}
