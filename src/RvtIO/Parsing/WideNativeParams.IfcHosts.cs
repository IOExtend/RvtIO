using RvtIO.Internal;

namespace RvtIO.Parsing;

internal sealed partial class WideNativeParams
{
    private const string HostHistory = "ifc:host-history";
    private const string StepOwner = "ifc:step-owner";
    private const string CutInstance = "ifc:cut-instance";
    private const string JoinedHost = "ifc:joined-host";
    private const string WallFunction = "ifc:wall-function";
    private const string WallCrossSection = "ifc:wall-cross-section";
    private const string VerticalStructure = "ifc:vertical-structure";
    private const string GridSegments = "ifc:wall-grid-segments";
    private const string OwnSymbolInfo = "ifc:own-symbol-info";
    private const string StairType = "ifc:stair-type";
    private const string CutPhase = "m_bRepCutOutGList";
    private const string PostCutPhase = "m_bRepPostCutOutGList";
    private const string CutCount = CutPhase + "#";
    private const string PostCutCount = PostCutPhase + "#";
    private const string AttachEnd = "ifc:attach-end";
    private const string AttachTargets = WideBlockWalker.AllItemsKeyPrefix + "ifc:attach-targets";
    private static readonly string[] WallStepPhases =
        ["m_nonBRepGList", "m_bRepFormGList", "m_bRepAdjustGList", CutPhase, PostCutPhase, "m_bRepTweakGList"];

    internal sealed record HostCuts(List<uint> Cutters, List<(ushort ClassId, int ElementId, bool Cutout)> Steps,
        int[] OwnPrimaryCutters, bool? JoinedToTop, int[]? TopAttachmentTargets, bool? JoinedToBase);

    private static string? IfcHostKey(SchemaClass declaring, SchemaField field) => (declaring.Name, field.Name) switch
    {
        ("Element", "m_geomSteps") => HostHistory,
        ("GeomStepList", _) when WallStepPhases.Contains(field.Name) => field.Name,
        ("GeomStep", "m_pElem") => StepOwner,
        ("JoinToRoofGStep", "m_baseOrTop") => AttachEnd,
        ("JoinToRoofGStep", "m_ids") => AttachTargets,
        ("WallCutoutGStepBase", "m_instId") => CutInstance,
        ("PairBaseGStep", "m_otherId") => JoinedHost,
        ("WallType", "m_function") => WallFunction,
        ("VWall", "m_wallCrossSection") => WallCrossSection,
        ("CompoundStructure", "m_oVertRegStructure") => VerticalStructure,
        ("RectangularGrid", "m_segments") => GridSegments,
        ("Symbol", "m_symbolInfo") => OwnSymbolInfo,
        ("StairsElement", "m_typeId") => StairType,
        _ => null,
    };

    internal int? IfcStairTypeId(WideBlockWalker.Walk walk, int rootClass) =>
        walk.Exact && _walker.Class(rootClass)?.Name == "StairsElement"
            && walk.Captures.Where(c => c.AtRoot && c.Key == StairType).Take(2).ToArray()
                is [{ Kind: WideBlockWalker.CaptureKind.Integer, Integer: > 0 and <= int.MaxValue } id]
            ? (int)id.Integer : null;

    internal string? IfcOwnSymbolName(WideBlockWalker.Walk walk, int rootClass)
    {
        if (!walk.Exact || !_walker.IsA(rootClass, "Symbol")
            || walk.Captures.Where(c => c.AtRoot && c.Key == OwnSymbolInfo).Take(2).ToArray()
                is not [{ Kind: WideBlockWalker.CaptureKind.PointerClass, QueuePosition: >= 0 } pointer]
            || pointer.QueuePosition >= walk.Queue.Count || walk.Queue[pointer.QueuePosition] != pointer.Integer
            || _walker.Class((int)pointer.Integer)?.Name != "SymbolInfo"
            || walk.Captures.Where(c => c.QueueIndex == pointer.QueuePosition && c.DeclaringClass == "SymbolInfo" && c.Field == "m_name")
                .Take(2).ToArray() is not [{ Kind: WideBlockWalker.CaptureKind.Text, Text: { Length: > 0 and <= 10_000 } name }])
            return null;
        return string.IsNullOrWhiteSpace(name) || name.Contains('\0') || name.Contains('\uFFFD')
            || name.StartsWith(InternalNamePrefix, StringComparison.Ordinal) ? null : name;
    }

    internal double? IfcBasicWallWidth(WideBlockWalker.Walk walk, int rootClass, List<CompoundLayer>? layers)
    {
        if (!walk.Exact || _walker.Class(rootClass)?.Name != "BasicWallType" || layers is not { Count: > 0 }
            || walk.Captures.Where(c => c.AtRoot && c.Key == HostLayerPointer).Take(2).ToArray()
                is not [{ Kind: WideBlockWalker.CaptureKind.PointerClass, QueuePosition: >= 0 } pointer]
            || walk.Captures.Where(c => c.QueueIndex == pointer.QueuePosition && c.Key == VerticalStructure)
                .Take(2).ToArray() is not [{ Kind: WideBlockWalker.CaptureKind.PointerClass } vertical])
            return null;
        double width = 0;
        if (vertical.Integer == 0)
        {
            foreach (var layer in layers) width += layer.ThicknessFt;
        }
        else
        {
            int node = vertical.QueuePosition;
            if ((uint)node >= (uint)walk.Queue.Count || walk.Queue[node] != vertical.Integer
                || _walker.Class(walk.Queue[node])?.Name != "VerticalRegionsStructure"
                || walk.Captures.Where(c => c.QueueIndex == node && c.Key == GridSegments + "#")
                    .Take(2).ToArray() is not [{ Kind: WideBlockWalker.CaptureKind.Integer, Integer: > 0 } count])
                return null;
            int segments = 0;
            double low = 1e30, high = -1e30;
            foreach (var segment in walk.Records)
            {
                if (segment.QueueIndex != node || _walker.Class(segment.ClassId)?.Name != "GridSegment") continue;
                segments++;
                if (segment.Values.GetValueOrDefault("m_orientation") is not long orientation
                    || segment.Values.GetValueOrDefault("m_coordinate") is not double coordinate
                    || !double.IsFinite(coordinate)) return null;
                if (orientation != 0) continue;
                if (low > coordinate) low = coordinate;
                if (coordinate > high) high = coordinate;
            }
            if (segments != count.Integer) return null;
            width = high - low;
        }
        return double.IsFinite(width) && width > 0 ? width : null;
    }

    internal int? IfcWallCrossSection(WideBlockWalker.Walk walk, int rootClass) =>
        walk.Exact && _walker.IsA(rootClass, "VWall")
            && walk.Captures.Where(c => c.AtRoot && c.Key == WallCrossSection).Take(2).ToArray()
                is [{ Kind: WideBlockWalker.CaptureKind.Integer, Integer: >= 0 and <= int.MaxValue } section]
            ? (int)section.Integer : null;

    internal int? IfcWallFunction(WideBlockWalker.Walk walk, int rootClass)
    {
        if (!walk.Exact || _walker.Class(rootClass)?.Name is not ("NewCurtainWallType" or "BasicWallType"))
            return null;
        return walk.Captures.Where(c => c.AtRoot && c.Kind == WideBlockWalker.CaptureKind.Integer && c.Key == WallFunction)
            .Take(2).ToArray() is [{ Integer: >= 0 and <= 5 } function] ? (int)function.Integer : null;
    }

    internal CurveDriverData? IfcWallLine(WideBlockWalker.Walk walk,
        TfBlockDeserializer.NativeParams parameters, int rootClass)
    {
        if (!walk.Exact || !_walker.IsA(rootClass, "VWall") || parameters.CapturedDoubleFields is not { } fields)
            return null;
        // AddDriveLine stores these only when the wall's own VWallDriver owns one complete straight curve.
        if (ReadParts("origin", 3) is not { } origin || ReadParts("dirVec", 3) is not { } direction
            || ReadParts("endParams", 2) is not { } ends)
            return null;
        return new() { OriginPoint = origin, DirectionVector = direction, EndParams = ends };

        double[]? ReadParts(string name, int count)
        {
            var values = new double[count];
            for (int i = 0; i < count; i++)
                if (!fields.TryGetValue($"87:m_pCrv.{name}@{i}", out values[i])) return null;
            return values;
        }
    }

    internal HostCuts? IfcHostCuts(WideBlockWalker.Walk walk, int rootClass)
    {
        if (!walk.Exact || !_walker.IsA(rootClass, "HostObj") || walk.QueueLinks is not { } links
            || links.Count != walk.Queue.Count
            || walk.Captures.Where(c => c.AtRoot && c.Key == HostHistory).Take(2).ToArray()
                is not [{ Kind: WideBlockWalker.CaptureKind.PointerClass, Integer: > 0, QueuePosition: >= 0 } history]
            || history.QueuePosition >= walk.Queue.Count)
            return null;

        int list = history.QueuePosition;
        if (links[list] is not { Parent: -1, Field: "m_geomSteps" }
            || history.Integer != walk.Queue[list] || _walker.Class(walk.Queue[list])?.Name != "GeomStepList")
            return null;

        var fields = walk.Captures.Where(c => c.Kind == WideBlockWalker.CaptureKind.Integer
            && c.Key is StepOwner or CutInstance or JoinedHost or CutCount or PostCutCount)
            .ToLookup(c => c.QueueIndex);
        if (!ReadInteger(list, CutCount, out int cutCount)
            || !ReadInteger(list, PostCutCount, out int postCutCount))
            return null;

        var cutters = new List<uint>();
        var steps = new List<(ushort ClassId, int ElementId, bool Cutout)>();
        var primary = new List<int>();
        var seenCutters = new HashSet<uint>();
        int actualCutCount = 0, actualPostCutCount = 0;
        for (int node = list + 1; node < links.Count; node++)
        {
            var link = links[node];
            if (link.Parent != list || link.Field is not (CutPhase or PostCutPhase)) continue;
            if (link.Field == CutPhase) actualCutCount++;
            else actualPostCutCount++;
            if (!ReadInteger(node, StepOwner, out _)) return null;

            int type = walk.Queue[node];
            bool cutout = _walker.IsA(type, "WallCutoutGStepBase");
            if (!cutout && !_walker.IsA(type, "PairBaseGStep")) continue;
            if (!ReadInteger(node, cutout ? CutInstance : JoinedHost, out int element)) return null;
            int classId = R22Id(type);
            if (classId is > 0 and <= ushort.MaxValue) steps.Add(((ushort)classId, element, cutout));
            if (link.Field == CutPhase && _walker.Class(type)?.Name == "WallCutoutGStep" && element > 0)
                primary.Add(element);
            if (cutout && element > 0 && seenCutters.Add((uint)element)) cutters.Add((uint)element);
        }
        if (actualCutCount != cutCount || actualPostCutCount != postCutCount) return null;
        var (top, topTargets, bottom) = _walker.Class(rootClass)?.Name is "SWall" or "ArcWall" ? ReadTopAttachment() : default;
        return new(cutters, steps, primary.ToArray(), top, topTargets, bottom);

        (bool? Attached, int[]? Targets, bool? Below) ReadTopAttachment()
        {
            var wallFields = walk.Captures.Where(c => c.Kind == WideBlockWalker.CaptureKind.Integer
                && (c.Key is StepOwner or AttachEnd || c.Key.StartsWith(AttachTargets, StringComparison.Ordinal)
                    || c.QueueIndex == list && c.Key.EndsWith('#'))).ToLookup(c => c.QueueIndex);
            var actual = new int[WallStepPhases.Length];
            long? owner = null;
            bool attached = false, below = false;
            List<int>? topIds = null;
            for (int node = list + 1; node < links.Count; node++)
            {
                if (links[node].Parent != list) continue;
                int phase = Array.IndexOf(WallStepPhases, links[node].Field);
                if (phase < 0) continue;
                actual[phase]++;
                int cls = walk.Queue[node];
                if (!_walker.IsA(cls, "GeomStep")
                    || wallFields[node].Where(c => c.Key == StepOwner).Take(2).ToArray()
                        is not [{ Integer: > 0 } backReference]
                    || owner != null && owner != backReference.Integer)
                    return default;
                owner = backReference.Integer;
                if (_walker.Class(cls)?.Name != "JoinToRoofGStep") continue;
                if (wallFields[node].Where(c => c.Key == AttachEnd).Take(2).ToArray()
                        is not [{ Integer: 0 or 1 } end]
                    || wallFields[node].Where(c => c.Key == AttachTargets + "#").Take(2).ToArray()
                        is not [{ Integer: > 0 } targets])
                    return default;
                var targetIds = wallFields[node].Where(c => c.Key.StartsWith(AttachTargets + "@", StringComparison.Ordinal)).ToArray();
                if (targetIds.Length != targets.Integer || !targetIds.Any(c => c.Integer > 0)) return default;
                if (end.Integer == 0) below = true;
                if (end.Integer == 1)
                {
                    attached = true;
                    foreach (var target in targetIds)
                        if (target.Integer is > 0 and <= int.MaxValue) (topIds ??= []).Add((int)target.Integer);
                }
            }
            for (int phase = 0; phase < actual.Length; phase++)
                if (wallFields[list].Where(c => c.Key == WallStepPhases[phase] + "#").Take(2).ToArray()
                    is not [{ } count] || count.Integer != actual[phase])
                    return default;
            return (attached, topIds?.Distinct().ToArray(), below);
        }

        bool ReadInteger(int node, string key, out int number)
        {
            number = default;
            if (fields[node].Where(c => c.Key == key).Take(2).ToArray()
                is not [{ Integer: >= int.MinValue and <= uint.MaxValue } value])
                return false;
            number = unchecked((int)value.Integer);
            return true;
        }
    }
}
