namespace RvtIO.Parsing;

internal static partial class TfBlockDeserializer
{
    internal sealed record WallHistoryEntry(int Id, IReadOnlyList<int> Keys, int Start, int End);
    internal sealed record WallHistoryTable(string Name, uint Count, int Start, int End,
        IReadOnlyList<WallHistoryEntry> Entries);
    internal sealed record WallGeometryStepPrefix(int QueueIndex, ushort ClassId, uint Handle,
        int Start, int End, IReadOnlyList<WallHistoryTable> Tables,
        int Id, int Version, int Flags, uint OwnerReference);
    internal sealed record OwnWallGeometryHistories(OwnWallGeometryPhases List,
        IReadOnlyList<WallPhaseDeferredObject> PriorObjects,
        IReadOnlyList<WallGeometryStepPrefix> Steps, int TargetQueueIndex,
        int End, bool Complete, string? Failure, IReadOnlyList<WallSimpleOwnTail> SimpleOwnTails,
        IReadOnlyList<WallLayerExtensionOwnTail> LayerExtensionOwnTails,
        IReadOnlyList<WallSweepIdentityOwnTail> SweepIdentityOwnTails,
        IReadOnlyList<WallMemberGeometryOwnTail> MemberGeometryOwnTails,
        WallPhasePointer GeometryTablePointer, IReadOnlyList<WallOwnGeometryTable> GeometryTables);

    /// <summary>Own FIFO through the GeomStep base prefixes in phases 1..5. Keeps the counted GeomGenerator tables,
    /// including all rows, order, duplicates and null sentinels. A later unconfirmed body stops the walk and leaves an
    /// explicit incomplete result. The own tail of the last step, snapshots, phase 6, post-read canonicalization,
    /// active-face resolution and the extrusion predicate are outside this scope.</summary>
    internal static OwnWallGeometryHistories? ExtractOwnWallGeometryHistories(
        byte[] data, int start, uint size, ushort classId, out string? failure)
        => ExtractOwnWallGeometryHistoriesCore(data, start, size, classId, false,
            out failure, out _, out _, out _, out _, out _);

    private enum WallHistoryTables { All, Faces, None }

    private static readonly (string Name, int Keys)[] WallHistoryLayouts =
    [
        ("m_faceHistTable", 3), ("m_curveHistTableSet", 5),
        ("m_edgeHistTable", 4), ("m_edgeHistTableReverse", 4)
    ];

    private static OwnWallGeometryHistories? ExtractOwnWallGeometryHistoriesCore(
        byte[] data, int start, uint size, ushort classId, bool sixPhases, out string? failure,
        out List<WallTweakOwnTail> tweakTails, out List<WallGridOwnTail> gridTails,
        out List<WallCutoutSketchOwnTail> cutoutTails,
        out Cursor? continuation, out List<(ushort Cls, uint Id)>? deferred,
        WallHistoryTables retain = WallHistoryTables.All)
    {
        continuation = null; deferred = null;
        tweakTails = new(); gridTails = new(); cutoutTails = new();
        var list = ExtractOwnWallGeometryPhasesCore(data, start, size, classId,
            out failure, out var cursor, out var queue, out var geometryTablePointer);
        if (list == null) return null;
        var prior = new List<WallPhaseDeferredObject>();
        var steps = new List<WallGeometryStepPrefix>();
        var simpleTails = new List<WallSimpleOwnTail>();
        var layerTails = new List<WallLayerExtensionOwnTail>();
        var sweepTails = new List<WallSweepIdentityOwnTail>();
        var memberTails = new List<WallMemberGeometryOwnTail>();
        var geometryTables = new List<WallOwnGeometryTable>();
        int target = list.ListPointer.QueueIndex!.Value;
        if (!HasCountedWallHistorySchema())
        { failure = "history-schema"; return Result(failure); }
        foreach (var phase in list.Phases.Take(sixPhases ? 6 : 5))
            foreach (var pointer in phase.Members)
            {
                if (pointer is not { Handle: uint.MaxValue, QueueIndex: int index, ClassId: ushort cls }
                    || !IsSubclassOf(cls, 96))
                { failure = $"phase-pointer:{phase.Name}:{pointer.Start}"; return Result(failure); }
                target = Math.Max(target, index);
            }
        try
        {
            for (int index = list.ListPointer.QueueIndex.Value + 1; index <= target; index++)
            {
                var (cls, handle) = queue![index];
                int objectStart = cursor!.Pos;
                failure = $"fifo:{index}:{cls}";
                if (IsSubclassOf(cls, 96))
                {
                    WallHistoryTable[] tables = retain switch
                    {
                        WallHistoryTables.None => [],
                        WallHistoryTables.Faces => new WallHistoryTable[1],
                        _ => new WallHistoryTable[WallHistoryLayouts.Length]
                    };
                    for (int table = 0; table < WallHistoryLayouts.Length; table++)
                    {
                        var (name, keys) = WallHistoryLayouts[table];
                        failure = $"fifo:{index}:{cls}:{name}";
                        int tableStart = cursor.Pos;
                        uint count = ReadU32(cursor);
                        uint rows = count == uint.MaxValue ? 0 : count;
                        int width = (keys + 1) * 4;
                        if (rows > 100_000 || rows > (cursor.End - cursor.Pos) / width) throw Fail;
                        // The schema fixes every row to an id and integer keys, with no deferred objects.
                        if (table >= tables.Length)
                        {
                            cursor.Pos += (int)rows * width;
                            continue;
                        }
                        WallHistoryEntry[] entries = rows == 0 ? [] : new WallHistoryEntry[(int)rows];
                        for (int row = 0; row < entries.Length; row++)
                        {
                            int entryStart = cursor.Pos;
                            int id = ReadI32(cursor);
                            var values = new int[keys];
                            for (int key = 0; key < values.Length; key++) values[key] = ReadI32(cursor);
                            entries[row] = new(id, values, entryStart - start, cursor.Pos - start);
                        }
                        tables[table] = new(name, count, tableStart - start, cursor.Pos - start, entries);
                    }
                    failure = $"fifo:{index}:{cls}:GeomStep-base";
                    int generatorId = ReadI32(cursor), version = ReadI32(cursor), flags = ReadI32(cursor);
                    uint ownerReference = ReadU32(cursor);
                    var fields = SerializationFields(cls) ?? throw Fail;
                    // The own layout adds one owned pointer to the step base; the prefix ends behind it.
                    int baseCount = 8;
                    if (FileViewActive && fields.Count > 8 && IsOwnExtraDataField(fields[8]))
                    {
                        baseCount = 9;
                        ReadField(cursor, fields[8], queue, 1, null);
                    }
                    steps.Add(new(index, cls, handle, objectStart - start, cursor.Pos - start,
                        tables, generatorId, version, flags, ownerReference));
                    // A prefix needs no guess about the versioned fields of the last class.
                    if (index == target && !sixPhases) break;
                    failure = $"step-tail:{index}:{cls}";
                    if (fields.Count == baseCount) continue; // no own persisted fields in this concrete schema
                    if (sixPhases && (cls is 4147 or 677 or 590 or 982))
                    {
                        if (!(cls == 590 ? HasWallGridOwnTailSchema()
                            : cls == 982 ? HasWallCutoutSketchOwnTailSchema() : HasWallTweakOwnTailSchema(cls)))
                        { failure += ":own-schema"; return Result(failure); }
                        var own = new Cursor { D = data, Pos = cursor.Pos, End = cursor.End };
                        if (cls == 590) gridTails.Add(ReadWallGridOwnTail(own, start, index));
                        else if (cls == 982) cutoutTails.Add(ReadWallCutoutSketchOwnTail(own, start, index));
                        else tweakTails.Add(ReadWallTweakOwnTail(own, cls, start, index));
                        cursor.Pos = own.Pos;
                        continue;
                    }
                    if (cls is 500 or 4165)
                    {
                        if (!HasSimpleWallOwnTailSchema(cls))
                        { failure += ":own-schema"; return Result(failure); }
                        // Atomic continuation: malformed own fields leave the completed
                        // base prefix boundary intact, with no partial tail promoted.
                        var own = new Cursor { D = data, Pos = cursor.Pos, End = cursor.End };
                        var value = ReadSimpleWallOwnTail(own, cls, queue, start, index);
                        simpleTails.Add(value);
                        cursor.Pos = own.Pos;
                        continue;
                    }
                    if (cls is 150 or 4098 or 4166 or 4167)
                    {
                        if (!HasDerivedWallOwnTailSchema(cls))
                        { failure += ":own-schema"; return Result(failure); }
                        var own = new Cursor { D = data, Pos = cursor.Pos, End = cursor.End };
                        if (cls == 150) memberTails.Add(ReadMemberGeometryOwnTail(own, start, index));
                        else if (cls == 4098) layerTails.Add(ReadLayerExtensionOwnTail(own, start, index));
                        else sweepTails.Add(ReadSweepIdentityOwnTail(own, cls, start, index));
                        cursor.Pos = own.Pos;
                        continue;
                    }
                    var tail = new Cursor { D = data, Pos = objectStart, End = cursor.End };
                    if (!TryReadExactWallGeomStep(tail, cls, out _, out _, out string? why, out _, out _))
                    { failure += $":{why}"; return Result(failure); }
                    if (tail.Pos < cursor.Pos) throw Fail;
                    cursor.Pos = tail.Pos;
                }
                else
                {
                    if (cls == 2087)
                    {
                        failure = $"geom-table:{index}:schema";
                        if (!HasOwnWallGeometryTableSchema()) return Result(failure);
                        var own = new Cursor { D = data, Pos = cursor.Pos, End = cursor.End };
                        var ownQueue = new List<(ushort, uint)>(queue);
                        failure = $"geom-table:{index}:fields";
                        var table = ReadOwnWallGeometryTable(own, ownQueue, start, index, handle);
                        geometryTables.Add(table);
                        cursor.Pos = own.Pos;
                        queue.AddRange(ownQueue.Skip(queue.Count));
                        prior.Add(new(index, cls, handle, objectStart - start, cursor.Pos - start));
                        continue;
                    }
                    // The Graphics GNode descriptor uses an inline GInfo (four 32-bit fields),
                    // not a polymorphic pointer. This correction stays local to this walk.
                    foreach (var field in SerializationFields(cls) ?? throw Fail)
                        if (field is { Declaring: 1246, Name: "m_GInfo", Type: 14, Mods: 0, Ref: null })
                        { if (!cursor.Take(GInfoLayout.Size)) throw Fail; }
                        else ReadField(cursor, field, queue, 1, null);
                    prior.Add(new(index, cls, handle, objectStart - start, cursor.Pos - start));
                }
                if (queue.Count > 100_000) throw Fail;
            }
            failure = null;
        }
        catch (DecodeFail) { failure ??= "fifo"; }
        if (failure == null) { continuation = cursor; deferred = queue; }
        return Result(failure);

        OwnWallGeometryHistories Result(string? why) => new(list, prior, steps, target,
            cursor!.Pos - start, why == null, why, simpleTails, layerTails, sweepTails, memberTails,
            geometryTablePointer!, geometryTables);
    }

    /// <summary>The owned pointer a step of a file with its own layout stores behind <c>m_pElem</c> (m_oExtraData, later m_oExtraDatas).</summary>
    private static bool IsOwnExtraDataField(TfField field)
        => field is { Declaring: 96, Type: 14, Mods: 1, Ref: null, Cnt: null } && field.Name is "~m_oExtraData" or "~m_oExtraDatas";

    /// <summary>The number of fields of the GeomStep base (class 96): eight, or nine with the owned extra-data pointer of a file with its
    /// own layout; zero for any other list.</summary>
    private static int WallStepBaseCount(List<TfField>? inherited)
        => inherited is { Count: 8 } ? 8
            : FileViewActive && inherited is { Count: 9 } && IsOwnExtraDataField(inherited[8]) ? 9 : 0;

    private static bool HasCountedWallHistorySchema()
    {
        var fields = SerializationFields(96);
        // A file with its own layout stores an owned pointer to extra data behind the owner reference.
        if (fields is not { Count: 8 } && !(FileViewActive && fields is { Count: 9 } && IsOwnExtraDataField(fields[8]))) return false;
        for (int index = 0; index < WallHistoryLayouts.Length; index++)
            if (fields[index] is not { Declaring: 97, Type: 14, Mods: 80, Cnt: null }
                || fields[index].Name != WallHistoryLayouts[index].Name || fields[index].Ref != (index == 3 ? 102 : null))
                return false;
        if (fields[4] is not { Declaring: 97, Name: "m_id", Type: 4, Mods: 0, Ref: null, Cnt: null }
            || fields[5] is not { Declaring: 96, Name: "m_version", Type: 4, Mods: 0, Ref: null, Cnt: null }
            || fields[6] is not { Declaring: 96, Name: "m_flags", Type: 4, Mods: 0, Ref: null, Cnt: null }
            || fields[7] is not { Declaring: 96, Name: "m_pElem", Type: 14, Mods: 3, Ref: null, Cnt: null })
            return false;
        foreach (var (entry, history, name, count) in new[]
            { (98, 99, "m_faceHist", 3), (100, 101, "m_curveHist", 5), (102, 103, "m_edgeHist", 4) })
        {
            var row = SerializationFields(entry);
            var values = SerializationFields(history);
            if (row is not { Count: 2 } || row[0] is not { Name: "m_id", Type: 4, Mods: 0, Ref: null, Cnt: null }
                || row[0].Declaring != entry || row[1] is not { Type: 14, Mods: 0, Ref: null, Cnt: null }
                || row[1].Declaring != entry || row[1].Name != name || values is not { Count: 1 }
                || values[0] is not { Name: "m_keys", Type: 4, Mods: 16 }
                || values[0].Declaring != history || values[0].Cnt != count || values[0].Ref != entry)
                return false;
        }
        return true;
    }
}
