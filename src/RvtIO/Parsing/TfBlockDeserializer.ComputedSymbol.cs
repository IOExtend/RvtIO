namespace RvtIO.Parsing;

internal static partial class TfBlockDeserializer
{
    internal sealed record ComputedFamilySymbol(int SymbolId, int QueueIndex, int Start, int End)
    {
        public double[]? Transform { get; init; }
        public uint? SubInstanceCount { get; init; }
        public int? HostId { get; init; }
        public int? InsertOrientation { get; init; }
        /// <summary>FamilyInstance.m_flippedX and m_flippedY (hand and facing flip) of the same root.</summary>
        public bool? FlippedX { get; init; }
        public bool? FlippedY { get; init; }
    }

    private static (List<TfField> Root, List<TfField> Info, TfField? Master, TfField? References)? ComputedFamilySymbolFields() => OfTable<(List<TfField> Root, List<TfField> Info, TfField? Master, TfField? References)?>("ComputedFamilySymbolFields", () =>
    {
        var root = SerializationFields(1794);
        var info = SerializationFields(2238);
        var transform = SerializationFields(78);
        if (root == null
            || !HasExactSchemaField(root, 37, "m_id", 14, 0, 20)
            || !HasExactSchemaField(root, 37, "m_docAccess", 14, 0, null)
            || !HasExactSchemaField(root, 1796, "m_pInstanceInfo", 14, 2, null)
            // A later release adds fields between m_symbolId and m_cda; they are read and left.
            || info is not { Count: >= 3 }
            || !HasExactSchemaField(info, 2237, "m_Trf", 14, 0, 78)
            || !HasExactSchemaField(info, 2237, "m_symbolId", 14, 0, 20)
            || !HasExactSchemaField(info, 2238, "m_cda", 14, 0, 413)
            || info[0].Name != "m_Trf" || info[1].Name != "m_symbolId"
            || info[^1].Name != "m_cda" || transform is not { Count: 2 }
            || transform[0] is not { Declaring: 78, Name: "m_3x3", Type: 13, Mods: 16, Cnt: 3, Ref: null }
            || transform[1] is not { Declaring: 78, Name: "m_or", Type: 7, Mods: 16, Cnt: 3, Ref: 77 })
            return null;
        var masters = root.Where(f => f.Name == "m_masterSymbolId").ToArray();
        var references = root.Where(f => f.Declaring == 1794 && f.Name == "m_refs").ToArray();
        return (root, info,
            masters is [{ Declaring: 1794, Type: 14, Mods: 0, Ref: 20, Cnt: null }] ? masters[0] : null,
            references is [{ Type: 14, Mods: 81, Ref: null, Cnt: null }] ? references[0] : null);
    });

    /// <summary>FamilyInstance's own Instance.m_pInstanceInfo -> InstInfoBase.m_symbolId.
    /// getOriginalSymbol_ delegates to FamilyInstance.getComputedSymbol, which reads this member, not
    /// FamilyInstance.m_masterSymbolId. Only the complete root and the owned deferred prefix through InstanceInfo
    /// are covered; its finite raw Trf is kept with that symbol. Later objects, placement normalization and
    /// DoorWindowInfo.FlippedSymbol are not covered.</summary>
    internal static ComputedFamilySymbol? ExtractComputedFamilySymbol(
        byte[] data, int start, uint size, ushort classId) =>
        ExtractComputedFamilySymbol(data, start, size, classId, out _, shareRoot: false);

    internal static ComputedFamilySymbol? ExtractComputedFamilySymbol(
        byte[] data, int start, uint size, ushort classId,
        out (int? MasterId, CurtainFamilyHost? CurtainHost)? instanceRoot, bool shareRoot = true)
    {
        instanceRoot = null;
        var header = BlockHeader.Narrow;
        if (classId != 1794 || size > int.MaxValue
            || !header.IsBlock(data, start, size, classId, out int fieldsEnd))
            return null;
        if (ComputedFamilySymbolFields() is not { } layout) return null;
        var (rootFields, infoFields, masterField, referencesField) = layout;
        // Keep the ordinary ReadField path for standalone reads and full diagnostic traces.
        if (!shareRoot || CaptureAllFields) masterField = referencesField = null;
        int master = 0, referenceIndex = -1;
        var cursor = new Cursor { D = data, Pos = start + header.FieldsOffset,
            End = fieldsEnd, RootClassId = classId };
        var queue = new List<(ushort Cls, uint Id)>();
        int owner = 0, target = -1;
        uint? subInstanceCount = null;
        int? hostId = null, insertOrientation = null;
        bool? flippedX = null, flippedY = null;
        // A file saved before the field exists has the value Revit gives it on opening, as an upgrade of the file does.
        int? defaultInsertOrientation = rootFields.Any(f => f is { Declaring: 1794, Name: "m_insertOrientation" }) ? null : 0;
        try
        {
            foreach (var field in rootFields)
            {
                if (field.Declaring == 37 && field.Name == "m_id") owner = ReadElementId(cursor);
                else if (field.Declaring == 37 && field.Name == "m_docAccess")
                {
                    if (ReadU32(cursor) != 1) return null;
                }
                else if (field.Declaring == 1796 && field.Name == "m_pInstanceInfo")
                {
                    int pointerStart = cursor.Pos, before = queue.Count;
                    ReadPtr(cursor, queue);
                    if (BitConverter.ToUInt32(data, pointerStart) != uint.MaxValue
                        || queue.Count != before + 1 || queue[before].Cls != 2238)
                        return null;
                    target = before;
                }
                else if (ReferenceEquals(field, masterField))
                    master = ReadElementId(cursor);
                else if (ReferenceEquals(field, referencesField))
                {
                    int pos = cursor.Pos, before = queue.Count;
                    ReadField(cursor, field, queue, 0, null);
                    if (BitConverter.ToUInt32(data, pos) == 1 && queue.Count == before + 1
                        && queue[before].Cls is 897 or 2518)
                        referenceIndex = before;
                }
                else if (field is { Declaring: 1795, Name: "m_hostId", Type: 14, Mods: 0, Ref: 20, Cnt: null })
                    hostId = ReadElementId(cursor);
                else if (field is { Declaring: 1794, Name: "m_insertOrientation", Type: 4, Mods: 0, Ref: null, Cnt: null })
                    insertOrientation = ReadI32(cursor);
                else
                {
                    if (field is { Declaring: 1794, Name: "m_flippedX" or "m_flippedY", Type: 1, Mods: 0, Ref: null, Cnt: null }
                        && cursor.Pos < cursor.End && data[cursor.Pos] <= 1)
                    {
                        if (field.Name == "m_flippedX") flippedX = data[cursor.Pos] == 1;
                        else flippedY = data[cursor.Pos] == 1;
                    }
                    if (field is { Declaring: 1794, Name: "m_subInstTable", Type: 14, Mods: 80, Ref: 19, Cnt: null }
                        && cursor.Pos <= cursor.End - 4)
                        subInstanceCount = BitConverter.ToUInt32(data, cursor.Pos);
                    ReadField(cursor, field, queue, 0, null);
                }
            }
            if (owner <= 0 || owner != BitConverter.ToInt32(data, start) || target < 0)
                return null;
            if (masterField != null && referencesField != null)
            {
                // Both tails can append to the queue or fail independently. Keep the root's
                // master even when the instance info or the curtain reference is incomplete.
                var host = referenceIndex < 0 ? null : ReadCurtainReference(
                    new Cursor { D = data, Pos = cursor.Pos, End = cursor.End, RootClassId = classId },
                    new List<(ushort, uint)>(queue), referenceIndex, owner);
                instanceRoot = (master > 0 && master != owner ? master : null, host);
            }
            for (int index = 0; index < target; index++)
                ReadDeferredObject(cursor, queue[index].Cls, queue);
            int infoStart = cursor.Pos - start;
            ReadField(cursor, infoFields[0], queue, 1, null);
            double[]? transform = null;
            if (cursor.Pos - start - infoStart == 96)
            {
                var values = new double[12];
                for (int index = 0; index < values.Length; index++)
                    values[index] = BitConverter.ToDouble(data, start + infoStart + index * 8);
                if (values.All(double.IsFinite)) transform = values;
            }
            int symbol = ReadElementId(cursor);
            for (int index = 2; index < infoFields.Count; index++) ReadField(cursor, infoFields[index], queue, 1, null);
            return symbol > 0 && symbol != owner
                ? new ComputedFamilySymbol(symbol, target, infoStart, cursor.Pos - start)
                    { Transform = transform, SubInstanceCount = subInstanceCount,
                        HostId = hostId, InsertOrientation = insertOrientation ?? defaultInsertOrientation,
                        FlippedX = flippedX, FlippedY = flippedY } : null;
        }
        catch (DecodeFail) { return null; }
    }
}
