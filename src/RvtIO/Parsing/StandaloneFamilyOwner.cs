using System.Buffers.Binary;
using OpenMcdf;

namespace RvtIO.Parsing;

internal static class StandaloneFamilyOwner
{
    private const string OwnerId = "ADocument.m_ownerFamilyId";
    private const string GroupId = "ADocument.m_ownerFamilyContainingGroupId";

    internal static int? ReadExistingKey(RootStorage root, ElementIdMap? ids, IReadOnlyDictionary<uint, uint> elementTable)
    {
        if (TfSchemaReader.Read(root) is not { } schema
            || PagedGzipStream.Read(root, "Global", "Latest") is not { Length: >= 2 } latest)
            return null;

        ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(latest);
        if (tag != new FormatsSchema(schema).IdOf("ADocument")) return null;

        var walker = new WideBlockWalker(schema, (declaring, field) =>
            declaring.Name == "ADocument" && field is { Type: 14, Mods: 0, Ref: int reference }
                && schema.ById.GetValueOrDefault(reference)?.Name == "ElementId" ? field.Name switch
            {
                "m_ownerFamilyId" => OwnerId,
                "m_ownerFamilyContainingGroupId" => GroupId,
                _ => null,
            } : null, ["ForgeTypeId", "FormatOptions", "AUnits"]);
        var header = walker.Run(latest, 0, latest.Length, tag, rootOnly: true);
        if (!header.RootRead || header.Error != null || ReadSingleId(header, GroupId) != -1
            || ReadSingleId(header, OwnerId) is not long sourceOwner || sourceOwner <= 0)
            return null;

        int key;
        if (ids != null)
        {
            if (!ids.TryGetKey(sourceOwner, out key)) return null;
        }
        else
        {
            if (sourceOwner > int.MaxValue) return null;
            key = (int)sourceOwner;
        }
        return elementTable.ContainsKey((uint)key) ? key : null;
    }

    private static long? ReadSingleId(WideBlockWalker.Walk header, string key)
    {
        var values = header.Captures.Where(field => field.AtRoot && field.Key == key
            && field.Kind == WideBlockWalker.CaptureKind.Integer)
            .Take(2).ToArray();
        return values.Length == 1 ? values[0].Integer : null;
    }
}
