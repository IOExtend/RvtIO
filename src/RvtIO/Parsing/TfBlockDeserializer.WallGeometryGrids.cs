namespace RvtIO.Parsing;

internal static partial class TfBlockDeserializer
{
    internal sealed record WallGridCell(int U, int V, WallRawIntList EdgeTags, int FaceTag,
        int UGridline, int UGridline2, int VGridline, int VGridline2, int PanelId, int Start, int End);
    internal sealed record WallGridCellMap(uint Count, int Start, int End, IReadOnlyList<WallGridCell> Entries);
    internal sealed record WallGridEdgePair(int First, int Second, int Start, int End);
    internal sealed record WallGridEdgeMap(uint Count, int Start, int End, IReadOnlyList<WallGridEdgePair> Entries);
    internal sealed record WallGridEdgeSegment(long StartParameterBits, long EndParameterBits,
        int EdgeTag, int Start, int End);
    internal sealed record WallGridOriginalEdge(int OriginalEdge, uint SegmentCount,
        int SegmentsStart, int SegmentsEnd, IReadOnlyList<WallGridEdgeSegment> Segments, int Start, int End);
    internal sealed record WallGridEdgeSegments(uint Count, int Start, int End, IReadOnlyList<WallGridOriginalEdge> Entries);
    internal sealed record WallGridOwnTail(int QueueIndex, int Start, int End, int DriverId,
        WallGridCellMap Cells, WallGridEdgeMap EdgeMap, WallGridEdgeSegments EdgeSegments);

    private static bool HasWallGridOwnTailSchema()
    {
        var fields = SerializationFields(590);
        var inherited = SerializationFields(96);
        int skip = WallStepBaseCount(inherited);
        if (skip == 0 || fields?.Count != 4 + skip
            || !fields.Take(skip).SequenceEqual(inherited!)
            || fields[skip] is not { Declaring: 590, Name: "m_driverId", Type: 4, Mods: 0, Ref: null, Cnt: null }
            || fields[skip + 1] is not { Declaring: 590, Name: "m_cellMap", Type: 14, Mods: 80, Ref: null, Cnt: null }
            || fields[skip + 2] is not { Declaring: 590, Name: "m_edgeToOriginalEdgeMap", Type: 14, Mods: 80, Ref: 221, Cnt: null }
            || fields[skip + 3] is not { Declaring: 590, Name: "m_originalToEdgeSegs", Type: 14, Mods: 80, Ref: null, Cnt: null })
            return false;
        var coords = SerializationFields(584);
        var contents = SerializationFields(583);
        var pair = SerializationFields(221);
        if (coords is not { Count: 2 } || contents is not { Count: 7 } || pair is not { Count: 2 }
            || coords[0] is not { Declaring: 584, Name: "m_u", Type: 4, Mods: 0, Ref: null, Cnt: null }
            || coords[1] is not { Declaring: 584, Name: "m_v", Type: 4, Mods: 0, Ref: null, Cnt: null }
            || pair[0] is not { Declaring: 221, Name: "first", Type: 4, Mods: 0, Ref: null, Cnt: null }
            || pair[1] is not { Declaring: 221, Name: "second", Type: 4, Mods: 0, Ref: 221, Cnt: null }) return false;
        // The cells are read in the order of the file: Revit 2022 stores the tags first, a release of 64-bit identifiers the identifiers.
        string[] names = ["m_edgeTags", "m_faceTag", "m_uGridline", "m_uGridline2", "m_vGridline", "m_vGridline2", "m_panelId"];
        if (!FileViewActive && !contents.Select(field => field.Name).SequenceEqual(names)) return false;
        foreach (var field in contents)
            if (field.Declaring != 583 || field.Cnt != null || !names.Contains(field.Name)
                || !(field.Name switch
                {
                    "m_edgeTags" => field is { Type: 4, Mods: 80, Ref: null },
                    "m_faceTag" => field is { Type: 4, Mods: 0, Ref: null },
                    _ => field is { Type: 14, Mods: 0, Ref: 20 },
                })) return false;
        return contents.Select(field => field.Name).Distinct().Count() == names.Length;
    }

    private static WallGridOwnTail ReadWallGridOwnTail(Cursor c, int start, int index)
    {
        int first = c.Pos;
        int driver = ReadI32(c), cellsStart = c.Pos;
        uint cellCount = ReadWallOwnCount(c, 36);
        var cells = new List<WallGridCell>();
        var cellFields = SerializationFields(583) ?? throw Fail;
        if (cellCount != uint.MaxValue)
            for (uint i = 0; i < cellCount; i++)
            {
                int rowStart = c.Pos;
                int u = ReadI32(c), v = ReadI32(c);
                WallRawIntList? tags = null;
                int face = 0, uLine = 0, uLine2 = 0, vLine = 0, vLine2 = 0, panel = 0;
                foreach (var field in cellFields)
                    switch (field.Name)
                    {
                        case "m_edgeTags": tags = ReadWallRawIntList(c, start); break;
                        case "m_faceTag": face = ReadI32(c); break;
                        case "m_uGridline": uLine = ReadElementId(c); break;
                        case "m_uGridline2": uLine2 = ReadElementId(c); break;
                        case "m_vGridline": vLine = ReadElementId(c); break;
                        case "m_vGridline2": vLine2 = ReadElementId(c); break;
                        case "m_panelId": panel = ReadElementId(c); break;
                        default: throw Fail;
                    }
                cells.Add(new(u, v, tags ?? throw Fail, face, uLine, uLine2, vLine, vLine2, panel, rowStart - start, c.Pos - start));
            }
        var cellMap = new WallGridCellMap(cellCount, cellsStart - start, c.Pos - start, cells);
        int edgesStart = c.Pos;
        uint edgeCount = ReadWallOwnCount(c, 8);
        var edges = new List<WallGridEdgePair>();
        if (edgeCount != uint.MaxValue)
            for (uint i = 0; i < edgeCount; i++)
            {
                int rowStart = c.Pos;
                edges.Add(new(ReadI32(c), ReadI32(c), rowStart - start, c.Pos - start));
            }
        var edgeMap = new WallGridEdgeMap(edgeCount, edgesStart - start, c.Pos - start, edges);
        int originalsStart = c.Pos;
        uint originalCount = ReadWallOwnCount(c, 8);
        var originals = new List<WallGridOriginalEdge>();
        if (originalCount != uint.MaxValue)
            for (uint i = 0; i < originalCount; i++)
            {
                int rowStart = c.Pos;
                int edge = ReadI32(c), segmentsStart = c.Pos;
                uint count = ReadWallOwnCount(c, 20);
                var segments = new List<WallGridEdgeSegment>();
                if (count != uint.MaxValue)
                    for (uint j = 0; j < count; j++)
                    {
                        int segmentStart = c.Pos;
                        // The private CEdgeSeg descriptor declares double m_start/m_end,
                        // then signed m_edgeTag: 20 persisted bytes, not the native size 24.
                        // Raw bits keep NaN payloads, infinities and signed zero.
                        if (!c.Take(16)) throw Fail;
                        long a = BitConverter.ToInt64(c.D, c.Pos - 16), b = BitConverter.ToInt64(c.D, c.Pos - 8);
                        segments.Add(new(a, b, ReadI32(c), segmentStart - start, c.Pos - start));
                    }
                originals.Add(new(edge, count, segmentsStart - start, c.Pos - start, segments,
                    rowStart - start, c.Pos - start));
            }
        var originalMap = new WallGridEdgeSegments(originalCount, originalsStart - start, c.Pos - start, originals);
        return new(index, first - start, c.Pos - start, driver, cellMap, edgeMap, originalMap);
    }
}
