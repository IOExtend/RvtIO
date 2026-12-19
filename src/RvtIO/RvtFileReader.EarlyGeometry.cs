using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO;

public partial class RvtFileReader
{
    private static bool ShowIndexedPreview(IReadOnlyList<IReadOnlyList<byte[]>> streams,
        IReadOnlyList<PartitionFraming.Framed?> frames, FileSchema schema, ParsingState state, Func<long, bool> wanted, bool includeDetailLevels,
        Func<int, int, GRepData, bool> append, WideElementRecords.Index? prepared = null)
    {
        // The browser's framed reader already knows the owners and class tags. Avoid rebuilding any unframed stream for a preview.
        if (WideElementRecords.IdWidth(schema) is not int width || frames.Any(frame => frame?.IdWidth != width)
            || schema.ByName("Symbol") is not { } symbol
            || (prepared ?? WideElementRecords.BuildIndexWithPartitions(streams, schema, wanted, null, frames)) is not { } index)
            return false;

        const int maxCandidates = 256;
        const int maxPayloadBytes = 1 << 20;
        var previewIds = state.ElementIds?.Copy();
        int RuntimeId(long id) => previewIds?.Key(id) ?? unchecked((int)id);
        var sourceTypes = schema.Document.Classes.Where(type => type.Name is "GElement" or "GRep").Select(type => type.Id).ToHashSet();
        var candidates = new List<(PartitionFraming.Framed Frame, PartitionFraming.ProjectItem Item, uint Key, int Category, double[] Box)>();
        var candidateKeys = new HashSet<uint>();
        foreach (var frame in frames)
        {
            foreach (var item in frame!.Items)
            {
                if (item.Channel != 103 || item.Owner > long.MaxValue || item.Length > maxPayloadBytes
                    || item.Length < width + 3 * sizeof(uint) + sizeof(ushort))
                    continue;
                long owner = (long)item.Owner;
                if (index.HeaderCategories.GetValueOrDefault(owner) is not int category
                    || !ProductRules.IsGeometryPreviewCategory(category)
                    || index.HeaderDesignOptions.GetValueOrDefault(owner) != -1
                    || index.HeaderBoundingBoxes.GetValueOrDefault(owner) is not { Present: true, Box: { Length: 6 } box }
                    || !index.RootClasses.TryGetValue(owner, out int rootClass) || schema.IsSubclassOf(rootClass, symbol.Id)
                    || !sourceTypes.Contains(frame.ReadBodyClass(item)))
                    continue;
                uint ownerKey = (uint)RuntimeId(owner);
                if (!state.ElemTable.ContainsKey(ownerKey) || !candidateKeys.Add(ownerKey)) continue;
                candidates.Add((frame, item, ownerKey, category, box));
                if (candidates.Count == maxCandidates) break;
            }
            if (candidates.Count == maxCandidates) break;
        }
        if (candidates.Count == 0) return false;

        var fields = new WideNativeParams(schema.Document, previewIds);
        var visited = new HashSet<uint>();
        var placed = new HashSet<uint>();
        WideElementRecords.VisitRoots(streams, schema, candidateKeys, static _ => true,
            (owner, data, offset, size, cls) =>
            {
                if (!visited.Add(owner))
                {
                    placed.Remove(owner);
                    return;
                }
                using var rental = fields.Walker.RentWalk();
                var walk = fields.Walker.Run(data, offset, size, cls, reusable: rental.Value);
                if (fields.Build(walk, cls) is { } native && native.Fields.TryGetValue("m_id", out int ownId)
                    && ownId == (int)owner && HasPreviewPlacement(native.Fields))
                    placed.Add(owner);
            }, frames, previewIds);

        var reader = new NativeGRepReader(schema.Document, captureSceneGraph: true, includeDetailLevels,
            fineCircularEdges: state.FineCircularEdges, keepSurfaces: state.KeepSurfaces);
        int header = width + 2 * sizeof(uint);
        foreach (var candidate in candidates)
        {
            if (!placed.Contains(candidate.Key)) continue;
            var item = candidate.Item;
            var payload = item with { Offset = item.Offset + header, Length = item.Length - header - sizeof(uint) };
            var (data, start, _) = candidate.Frame.Bytes(payload, out _, boundUncachedRead: true);
            var geometry = reader.ReadSceneGeometry(data, start, payload.Length, (int)candidate.Key, RuntimeId);
            if (geometry is { Instances.Count: 0, Faces.Count: > 0 }
                && ContainsGeometryBounds(candidate.Box, geometry.BoundingBox) && !append((int)candidate.Key, candidate.Category, geometry))
                return true;
        }
        return false;
    }

    private static bool HasPreviewPlacement(IReadOnlyDictionary<string, int> fields) =>
        fields.TryGetValue("m_createdPhaseId", out int createdPhase) && createdPhase >= 0
        && fields.TryGetValue("m_demolishedPhaseId", out int demolishedPhase) && demolishedPhase == -1
        && fields.GetValueOrDefault("m_famId") <= 0 && fields.GetValueOrDefault("m_unplacedOwnerId") <= 0;

    private static bool ContainsGeometryBounds(double[] header, double[]? geometry)
    {
        if (geometry is not { Length: 6 }) return false;
        // A small tolerance covers the last bits of the two stored coordinate ranges.
        const double toleranceFeet = 1e-6;
        for (int axis = 0; axis < 3; axis++)
            if (!double.IsFinite(header[axis]) || !double.IsFinite(header[axis + 3])
                || !double.IsFinite(geometry[axis]) || !double.IsFinite(geometry[axis + 3])
                || geometry[axis] > geometry[axis + 3]
                || geometry[axis] < header[axis] - toleranceFeet
                || geometry[axis + 3] > header[axis + 3] + toleranceFeet)
                return false;
        return true;
    }
}
