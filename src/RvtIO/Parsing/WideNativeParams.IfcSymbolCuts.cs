using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Parsing;

internal sealed partial class WideNativeParams
{
    private const string SymbolLoops = "ifc:family-cut-loops";
    private const string CutDirections = WideBlockWalker.AllItemsKeyPrefix + "ifc:family-cut-directions";
    private const string CutIndices = WideBlockWalker.AllItemsKeyPrefix + "ifc:family-cut-indices";
    private const string LoopOpen = "ifc:curve-loop-open";
    private const string LoopCurves = "ifc:curve-loop-curves";
    private const string InstanceInfo = "ifc:instance-info";
    private const string InstanceSymbol = "2237:m_symbolId";
    private const string InstanceBasis = "ifc:instance-basis";
    private const string InstanceOrigin = "ifc:instance-origin";
    private const string InstanceOrientation = "ifc:instance-orientation";
    private const string SubInstanceTable = "ifc:sub-instance-table";
    private const string ActiveSymbol = "ifc:active-symbol";

    internal sealed record SymbolCuts(int Count, List<FamilyCutLoopData>? Loops);

    private static string? IfcSymbolKey(SchemaClass declaring, SchemaField field) => (declaring.Name, field.Name) switch
    {
        ("InsertableObj", "m_pCutLoops") => SymbolLoops,
        ("InsertableObj", "m_cutDirs") => CutDirections,
        ("InsertableObj", "m_cutIndices") => CutIndices,
        ("CurveLoop", "m_open") => LoopOpen,
        ("CurveLoop", "m_curves") => LoopCurves,
        ("Instance", "m_pInstanceInfo") => InstanceInfo,
        ("InstInfoBase", "m_symbolId") => InstanceSymbol,
        ("Trf", "m_3x3") => InstanceBasis,
        ("Trf", "m_or") => InstanceOrigin,
        ("FamilyInstance", "m_insertOrientation") => InstanceOrientation,
        ("FamilyInstance", "m_subInstTable") => SubInstanceTable,
        ("FamilySymbol", "m_active") => ActiveSymbol,
        _ => null,
    };

    internal TfBlockDeserializer.ComputedFamilySymbol? IfcComputedSymbol(WideBlockWalker.Walk walk,
        FamilyInstanceData placement, int offset)
    {
        if (!walk.Exact) return null;
        var root = walk.Captures.Where(c => c.AtRoot).ToLookup(c => c.Key, StringComparer.Ordinal);
        if (root[InstanceInfo].Take(2).ToArray() is not [{ QueuePosition: >= 0 } pointer]
            || pointer.QueuePosition >= walk.QueueStart.Count)
            return null;
        int node = pointer.QueuePosition;
        return new(placement.SymbolId, node, walk.QueueStart[node] - offset,
            (node + 1 < walk.QueueStart.Count ? walk.QueueStart[node + 1] : walk.Position) - offset)
        {
            Transform = placement.Trf,
            SubInstanceCount = OwnInteger(root, SubInstanceTable + "#") is >= 0 and <= uint.MaxValue and long count
                ? (uint)count : null,
            HostId = AsElementId(OwnInteger(root, "1795:m_hostId")),
            InsertOrientation = AsElementId(OwnInteger(root, InstanceOrientation)),
            FlippedX = AsBool(OwnInteger(root, "1794:m_flippedX")),
            FlippedY = AsBool(OwnInteger(root, "1794:m_flippedY")),
        };
    }

    internal TfBlockDeserializer.OwnFamilyCutSymbol? IfcFamilyCutSymbol(WideBlockWalker.Walk walk, int rootClass)
    {
        if (!walk.Exact || _walker.Class(rootClass)?.Name != "FamilySymbol") return null;
        var root = walk.Captures.Where(c => c.AtRoot).ToLookup(c => c.Key, StringComparer.Ordinal);
        return AsElementId(OwnInteger(root, "1829:m_familyId")) is > 0 and int familyId
            && AsBool(OwnInteger(root, ActiveSymbol)) is bool active ? new(familyId, active) : null;
    }

    internal bool? IfcFamilyInPlace(WideBlockWalker.Walk walk, int rootClass) =>
        walk.Exact && _walker.Class(rootClass)?.Name == "Family"
            ? AsBool(OwnInteger(walk.Captures.Where(c => c.AtRoot).ToLookup(c => c.Key), "1773:m_inPlace")) : null;

    private static long? OwnInteger(ILookup<string, WideBlockWalker.Capture> fields, string key) =>
        fields[key].Take(2).ToArray() is [{ Kind: WideBlockWalker.CaptureKind.Integer } value] ? value.Integer : null;

    private static int? AsElementId(long? value) =>
        value is >= int.MinValue and <= uint.MaxValue and long stored ? unchecked((int)stored) : null;

    private static bool? AsBool(long? value) => value switch { 0 => false, 1 => true, _ => null };

    internal FamilyInstanceData? IfcInstancePlacement(WideBlockWalker.Walk walk, int rootClass)
    {
        if (!walk.Exact || _walker.Class(rootClass)?.Name != "FamilyInstance" || walk.QueueLinks is not { } links
            || walk.Captures.Where(c => c.AtRoot && c.Key == InstanceInfo).Take(2).ToArray()
                is not [{ Kind: WideBlockWalker.CaptureKind.PointerClass, QueuePosition: >= 0 } pointer]
            || pointer.QueuePosition >= links.Count
            || links[pointer.QueuePosition] is not { Parent: -1, Field: "m_pInstanceInfo" }
            || walk.Queue[pointer.QueuePosition] != pointer.Integer
            || _walker.Class((int)pointer.Integer)?.Name != "InstanceInfo")
            return null;

        var fields = walk.Captures.Where(c => c.QueueIndex == pointer.QueuePosition)
            .ToLookup(c => c.Key, StringComparer.Ordinal);
        if (fields[InstanceSymbol].Take(2).ToArray()
            is not [{ Kind: WideBlockWalker.CaptureKind.Integer, Integer: > 0 and <= int.MaxValue } symbol])
            return null;
        var matrix = new double[12];
        for (int i = 0; i < matrix.Length; i++)
        {
            string key = i < 9 ? $"{InstanceBasis}@{i / 3}/{i % 3}" : $"{InstanceOrigin}@{i - 9}";
            if (fields[key].Take(2).ToArray() is not [{ Kind: WideBlockWalker.CaptureKind.Real } coordinate]
                || !double.IsFinite(coordinate.Real)) return null;
            matrix[i] = coordinate.Real;
        }
        return new() { SymbolId = (int)symbol.Integer, Trf = matrix };
    }

    internal SymbolCuts? IfcSymbolCuts(WideBlockWalker.Walk walk, int rootClass)
    {
        if (!walk.Exact || !_walker.IsA(rootClass, "FamilySymbol") || walk.QueueLinks is not { } links
            || walk.Captures.Where(c => c.AtRoot && c.Key == SymbolLoops + "#")
                .Take(2).ToArray() is not [{ Integer: >= 0 and <= int.MaxValue } count])
            return null;

        int loopCount = (int)count.Integer;
        if (loopCount == 0) return new(0, null);
        var loops = ReadLoops();
        return new(loopCount, loops);

        List<FamilyCutLoopData>? ReadLoops()
        {
            int[] loopNodes = Enumerable.Range(0, links.Count)
                .Where(i => links[i] is { Parent: -1, Field: "m_pCutLoops" }).ToArray();
            if (loopNodes.Length != loopCount) return null;

            var rootFields = walk.Captures.Where(c => c.AtRoot).ToLookup(c => c.Key, StringComparer.Ordinal);
            if (!ReadInt(rootFields, CutDirections + "#", out int directionCount) || directionCount != loopCount
                || !ReadInt(rootFields, CutIndices + "#", out int indexCount) || indexCount != loopCount)
                return null;

            var loopFields = walk.Captures.Where(c => c.Key == LoopOpen || c.Key == LoopCurves + "#")
                .ToLookup(c => c.QueueIndex);
            var lineFields = walk.Captures.Where(c => c.Kind == WideBlockWalker.CaptureKind.Real
                && c.Key.StartsWith(LineKeyPrefix, StringComparison.Ordinal)).ToLookup(c => c.QueueIndex);
            var curvesByLoop = Enumerable.Range(0, links.Count).Where(i => links[i].Field == "m_curves")
                .ToLookup(i => links[i].Parent);
            var result = new List<FamilyCutLoopData>(loopCount);
            for (int ordinal = 0; ordinal < loopCount; ordinal++)
            {
                int node = loopNodes[ordinal];
                if (_walker.Class(walk.Queue[node])?.Name != "CurveLoop"
                    || !ReadInt(rootFields, $"{CutIndices}@{ordinal}", out int index) || index < 0)
                    return null;

                var direction = new double[3];
                for (int component = 0; component < direction.Length; component++)
                {
                    if (rootFields[$"{CutDirections}@{ordinal}/{component}"].Take(2).ToArray()
                        is not [{ Kind: WideBlockWalker.CaptureKind.Real } capture] || !double.IsFinite(capture.Real))
                        return null;
                    direction[component] = capture.Real;
                }

                var fields = loopFields[node].ToLookup(c => c.Key, StringComparer.Ordinal);
                int[] curves = curvesByLoop[node].ToArray();
                if (!ReadInt(fields, LoopOpen, out int open) || open != 0
                    || !ReadInt(fields, LoopCurves + "#", out int curveCount)
                    || curveCount != curves.Length || curveCount < 3)
                    return null;
                var lines = new List<(double[] Start, double[] End)>(curveCount);
                foreach (int curve in curves)
                {
                    if (_walker.Class(walk.Queue[curve])?.Name != "GLine"
                        || ReadLine(lineFields[curve]) is not { } line
                        || line.Start.Any(value => !double.IsFinite(value))
                        || line.End.Any(value => !double.IsFinite(value)))
                        return null;
                    lines.Add(line);
                }
                if (!TfBlockDeserializer.TryOrderClosedLineLoop(lines, out var vertices)) return null;
                result.Add(new(vertices, direction, index));
            }
            return result;
        }

        static bool ReadInt(ILookup<string, WideBlockWalker.Capture> fields, string key, out int value)
        {
            value = default;
            if (fields[key].Take(2).ToArray()
                is not [{ Kind: WideBlockWalker.CaptureKind.Integer, Integer: >= int.MinValue and <= int.MaxValue } capture])
                return false;
            value = (int)capture.Integer;
            return true;
        }
    }
}
