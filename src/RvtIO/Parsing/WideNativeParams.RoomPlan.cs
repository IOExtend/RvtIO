using System.Globalization;

namespace RvtIO.Parsing;

internal sealed partial class WideNativeParams
{
    private const string RoomPlanKeyPrefix = "rplan:";
    private const string RoomPlanId = RoomPlanKeyPrefix + "planId";
    private const string RoomPlanCircuit = RoomPlanKeyPrefix + "circuit";
    private const string RoomPlanSegments = RoomPlanKeyPrefix + "segments";
    private const string RoomPlanCircuits = RoomPlanKeyPrefix + "circuits";
    private const string RoomPlanComponents = RoomPlanKeyPrefix + "components";
    private const string RoomPlanSides = RoomPlanKeyPrefix + "sides";
    private const string RoomPlanMembers = RoomPlanKeyPrefix + "members";
    private const string RoomPlanKeyItem = RoomPlanKeyPrefix + "item";
    private const string RoomPlanKeyLink = RoomPlanKeyPrefix + "link";
    private const string RoomPlanKeyMajor = RoomPlanKeyPrefix + "major";
    private const string RoomPlanKeySub = RoomPlanKeyPrefix + "sub";
    private const string RoomPlanParam0 = RoomPlanKeyPrefix + "param0";
    private const string RoomPlanParam1 = RoomPlanKeyPrefix + "param1";
    private const string RoomPlanArea = RoomPlanKeyPrefix + "area";
    private const string RoomPlanAreaOnRight = RoomPlanKeyPrefix + "areaOnRight";
    private const string RoomPlanCircuitArea = RoomPlanKeyPrefix + "circuitArea";
    private const string RoomPlanPoints = WideBlockWalker.AllItemsKeyPrefix + "rplan:points";
    private const string RoomPlanRooms = WideBlockWalker.AllItemsKeyPrefix + "rplan:rooms";

    /// <summary>The key of a field of the room topology of a level (PlanTopology and the records it holds); null for any other field. The fields are
    /// named by class and field, so the order they are stored in does not matter, but the topology is read in the order of its
    /// records (<see cref="RoomPlan"/>). Counted containers are keyed to get their element counts.</summary>
    private static string? RoomPlanKeyOf(SchemaClass declaring, SchemaField field) => (declaring.Name, field.Name) switch
    {
        ("PlanTopology", "m_levelRoomPlanId") => RoomPlanId,
        ("PlanTopology", "m_segments") => RoomPlanSegments,
        ("PlanTopology", "m_circuits") => RoomPlanCircuits,
        ("PlanTopology", "m_components") => RoomPlanComponents,
        ("PlanTopology", "m_rooms") => RoomPlanRooms,
        ("CircuitId", "m_id") => RoomPlanCircuit,
        ("PlanCircuit", "m_area") => RoomPlanCircuitArea,
        ("PlanCircuit", "m_sides") => RoomPlanSides,
        ("PlanConnectedComponent", "m_circuits") => RoomPlanMembers,
        ("SegmentKey" or "DirectedSegmentKey", "m_majorIndex") => RoomPlanKeyMajor,
        ("SegmentKey" or "DirectedSegmentKey", "m_subIndex") => RoomPlanKeySub,
        ("RoomBoundingItem", "m_linkInstOrHostId") => RoomPlanKeyItem,
        ("ForeignElemRef", "m_id64") => RoomPlanKeyLink,
        ("PlanSegmentInfo", "m_param0") => RoomPlanParam0,
        ("PlanSegmentInfo", "m_param1") => RoomPlanParam1,
        ("PlanSegmentInfo", "m_area") => RoomPlanArea,
        ("PlanSegmentInfo", "m_areaOnRight") => RoomPlanAreaOnRight,
        ("PlanSegmentInfo", "m_points") => RoomPlanPoints,
        _ => null,
    };

    /// <summary>The room topology of a level (LevelRoomPlan.m_planTopology) as <see cref="TfBlockDeserializer.TryExtractExactRoomPlan"/> reads it
    /// from a block of the Revit 2022 layout: the rooms, the signed area of every circuit, the connected components and, for every circuit, the
    /// keys of its sides with the segments they name. Read from the captures of an exact walk, in the order the records are stored; null when the
    /// walk is not exact, the block holds not exactly one topology, the topology does not name its own plan or does not have the shape.</summary>
    internal TfBlockDeserializer.RoomPlanTopology? RoomPlan(WideBlockWalker.Walk walk, int rootClassId, int owner)
    {
        if (!walk.Exact || !_walker.IsA(rootClassId, "LevelRoomPlan")
            || !walk.Captures.Any(c => c.AtRoot && c.DeclaringClass == "Element" && c.Field == "m_id"
                && c.Kind == WideBlockWalker.CaptureKind.Integer && c.Integer == owner)) return null;
        int topology = -1;
        for (int slot = 0; slot < walk.Queue.Count; slot++)
        {
            if (_walker.Class(walk.Queue[slot])?.Name != "PlanTopology") continue;
            if (topology >= 0) return null;
            topology = slot;
        }
        if (topology < 0) return null;
        var tokens = walk.Captures.Where(c => c.QueueIndex == topology && (c.Key.StartsWith(RoomPlanKeyPrefix, StringComparison.Ordinal)
            || c.Key.StartsWith(RoomPlanPoints, StringComparison.Ordinal) || c.Key.StartsWith(RoomPlanRooms, StringComparison.Ordinal))).ToArray();
        int at = 0;

        bool Next(string key, out WideBlockWalker.Capture capture)
        {
            capture = default;
            if (at >= tokens.Length || tokens[at].Key != key) return false;
            capture = tokens[at++];
            return true;
        }
        bool TakeCount(string key, out int count)
        {
            count = 0;
            if (!Next(key + "#", out var capture) || capture.Integer is < 0 or > int.MaxValue) return false;
            count = (int)capture.Integer;
            return true;
        }
        bool TakeInt(string key, out int value)
        {
            value = 0;
            if (!Next(key, out var capture) || capture.Integer is < int.MinValue or > int.MaxValue) return false;
            value = (int)capture.Integer;
            return true;
        }
        bool TakeReal(string key, out double value)
        {
            value = 0;
            return Next(key, out var capture) && double.IsFinite(value = capture.Real);
        }
        // a SegmentKey (the item, the link reference and the two indices); the link reference of a linked element is not a key of this document
        bool TakeKey(out TfBlockDeserializer.SegmentKey result)
        {
            result = default;
            if (!TakeInt(RoomPlanKeyItem, out int item) || !Next(RoomPlanKeyLink, out var link) || link.Integer is < int.MinValue or > int.MaxValue
                || !TakeInt(RoomPlanKeyMajor, out int major) || !TakeInt(RoomPlanKeySub, out int sub)) return false;
            result = new(item, (int)link.Integer, major, sub);
            return true;
        }

        if (!TakeInt(RoomPlanId, out int planId) || planId != owner || !TakeInt(RoomPlanCircuit, out _)) return null;

        if (!TakeCount(RoomPlanSegments, out int segmentCount)) return null;
        var segments = new List<TfBlockDeserializer.PlanSegment>(segmentCount);
        for (int i = 0; i < segmentCount; i++)
        {
            if (!TakeKey(out var key) || !TakeReal(RoomPlanParam0, out double param0) || !TakeReal(RoomPlanParam1, out double param1)
                || !TakeReal(RoomPlanArea, out double area) || !TakeReal(RoomPlanAreaOnRight, out double areaOnRight)
                || !TakeCount(RoomPlanPoints, out int pointCount)) return null;
            var points = new (double X, double Y)[pointCount];
            for (int k = 0; k < pointCount; k++)
            {
                string prefix = RoomPlanPoints + "@" + k.ToString(CultureInfo.InvariantCulture) + "/";
                if (!Next(prefix + "0", out var x) || !Next(prefix + "1", out var y)) return null;
                points[k] = (x.Real, y.Real);
            }
            segments.Add(new(key, param0, param1, area, areaOnRight, points));
        }

        if (!TakeCount(RoomPlanCircuits, out int circuitCount)) return null;
        var areas = new Dictionary<int, double>(circuitCount);
        var circuitSides = new Dictionary<int, IReadOnlyList<TfBlockDeserializer.SegmentKey>>(circuitCount);
        for (int i = 0; i < circuitCount; i++)
        {
            if (!TakeReal(RoomPlanCircuitArea, out double area) || !TakeInt(RoomPlanCircuit, out int id) || id < 0 || !areas.TryAdd(id, area)
                || !TakeCount(RoomPlanSides, out int sideCount)) return null;
            var sides = new TfBlockDeserializer.SegmentKey[sideCount];
            for (int k = 0; k < sideCount; k++)
                if (!TakeKey(out sides[k])) return null;
            circuitSides[id] = sides;
        }

        if (!TakeCount(RoomPlanComponents, out int componentCount)) return null;
        var components = new List<(int Outer, int Enclosing)>(componentCount);
        for (int i = 0; i < componentCount; i++)
        {
            if (!TakeCount(RoomPlanMembers, out int memberCount)) return null;
            for (int k = 0; k < memberCount; k++)
                if (!TakeInt(RoomPlanCircuit, out int member) || !areas.ContainsKey(member)) return null;
            if (!TakeInt(RoomPlanCircuit, out int outer) || !TakeInt(RoomPlanCircuit, out int enclosing)
                || !areas.ContainsKey(outer) || (enclosing != -1 && !areas.ContainsKey(enclosing))) return null;
            components.Add((outer, enclosing));
        }

        if (!TakeCount(RoomPlanRooms, out int roomCount)) return null;
        var rooms = new List<int>(roomCount);
        for (int i = 0; i < roomCount; i++)
        {
            if (!Next(RoomPlanRooms + "@" + i.ToString(CultureInfo.InvariantCulture), out var room) || room.Integer is <= 0 or > int.MaxValue) return null;
            rooms.Add((int)room.Integer);
        }
        if (rooms.Distinct().Count() != rooms.Count) return null;
        return new TfBlockDeserializer.RoomPlanTopology(rooms, areas, components, segments, circuitSides);
    }
}
