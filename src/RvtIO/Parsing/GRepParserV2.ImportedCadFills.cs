using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static partial class GRepParserV2
{
    private static void CaptureImportedCadFill(Cur c, int index, int start)
    {
        if (c.QueueLinks[index] is not (>= 0 and int face, "m_pGFilling")
            || c.Queue[face] is not (GFaceClass, var handle)
            || c.QueueLinks[face] is not (>= 0 and int geometry, "m_pFaces")
            || c.Queue[geometry].Cls != SolidClass) return;

        var data = c.D.AsSpan(start, c.Pos - start);
        if (data.Length is not (94 or 96) || BitConverter.ToInt32(data[16..]) != handle
            || IsHiddenInstanceVariant(BitConverter.ToUInt32(data[12..]))) return;

        // The inline pattern's coordinates use the CAD plane when the saved placer is the identity.
        bool patterned = data.Length == 96;
        int patternOffset = patterned ? 84 : 82;
        if (BitConverter.ToInt32(data[patternOffset..]) != -1
            || BitConverter.ToInt32(data[(patternOffset + 8)..]) != (patterned ? 9 : 5)
            || BitConverter.ToUInt32(data[(patternOffset + 4)..]) is > DetailColorFromStyle)
            return;
        if (patterned)
        {
            if (BitConverter.ToUInt32(data[78..]) != uint.MaxValue || BitConverter.ToUInt16(data[82..]) != 1850
                || data[76] != 0 || data[77] != 0) return;
            ReadOnlySpan<double> identity = [1, 0, 0, 1, 0, 1, 1];
            for (int i = 0; i < identity.Length; i++)
                if (BitConverter.ToDouble(data[(20 + 8 * i)..]) != identity[i]) return;
        }
        else if (BitConverter.ToUInt32(data[78..]) != 0) return;
        (c.ImportedCadFills ??= []).Add(index, (face, BitConverter.ToUInt32(data[(patternOffset + 4)..]), patterned));
    }

    private static void CaptureImportedCadGrid(Cur c, int index, int start)
    {
        if (c.QueueLinks[index] is not (>= 0 and int data, "m_fillGrids") || c.Queue[data].Cls != 1850
            || c.QueueLinks[data] is not (>= 0 and int fill, "m_data")
            || c.ImportedCadFills?.GetValueOrDefault(fill).Patterned != true || c.Pos - start != 44
            || BitConverter.ToInt32(c.D, start + 40) != 0) return;
        double angle = BitConverter.ToDouble(c.D, start);
        double x = BitConverter.ToDouble(c.D, start + 8), y = BitConverter.ToDouble(c.D, start + 16);
        double spacing = Math.Abs(BitConverter.ToDouble(c.D, start + 32));
        if (double.IsFinite(angle) && double.IsFinite(x) && double.IsFinite(y)
            && double.IsFinite(spacing) && spacing > 0)
            (c.ImportedCadGrids ??= []).Add(index, new(angle, x, y, spacing));
    }

    private static void AddImportedCadRegionsAndInstances(Cur c)
    {
        var graphics = c.ImportedCad!;
        foreach (var instance in c.Instances)
        {
            int owner = instance.OwnerQueueIndex;
            if (c.Queue[owner] is (1976, int handle) && c.QueueLinks[owner].Field == "m_subNodes"
                && c.ObjectGInfo.TryGetValue(handle, out var info))
                graphics.TryAdd(owner, new ImportedCadGraphic.Instance(info.Category, instance.SymbolElemId, instance.Transform));
        }
        if (c.ImportedCadFills is not { Count: > 0 } fills) return;

        var loops = CompleteFaceLoops(c);
        var edges = EdgesByHandle(c);
        foreach (var (index, (face, color, patterned)) in fills)
        {
            int handle = c.Queue[face].V;
            if (!c.ObjectGInfo.TryGetValue(handle, out var info) || IsHiddenInstanceVariant(info.Flags)
                || !c.DirectSurfaceByFace.TryGetValue((uint)handle, out var surface) || surface.Kind != SurfKind.Plane
                || Math.Abs(surface.O[2]) > 1e-8 || Math.Abs(surface.X[2]) > 1e-8 || Math.Abs(surface.Y[2]) > 1e-8
                || !loops.TryGetValue((uint)handle, out var indices)
                || TryOrderLoopRings(c, (uint)handle, indices, edges, ToPlane(surface), [], []) is not { Count: > 0 } rings
                || rings.Any(ring => ring.Any(point => !ValidCadVector(point)))) continue;

            List<ImportedCadGraphic.Grid> grids = [];
            if (patterned)
            {
                if (surface.O is not [0, 0, 0] || surface.X is not [1, 0, 0] || surface.Y is not [0, 1, 0]
                    || c.ImportedCadGrids == null
                    || c.QueueChildren.GetValueOrDefault(index) is not [var data]
                    || c.QueueLinks[data].Field != "m_data" || c.QueueChildren.GetValueOrDefault(data) is not { Count: > 0 } items)
                    continue;
                foreach (int item in items)
                    if (c.ImportedCadGrids.TryGetValue(item, out var grid)) grids.Add(grid);
                if (grids.Count != items.Count) continue;
            }
            graphics.TryAdd(face, new ImportedCadGraphic.Region(info.Category, rings, color, grids));
        }
    }
}
