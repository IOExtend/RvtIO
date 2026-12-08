using System.Buffers.Binary;
using OpenMcdf;
using RvtIO.Parsing;
using RvtIO.Writing;

namespace RvtIO.Families;

/// <summary>What makes a file a family document: the family its document header names as the owner of the document.</summary>
internal static class FamilyDocument
{
    private static readonly string[] OwnerFields = ["m_ownerFamilyId", "m_ownerFamilyContainingGroupId"];

    /// <summary>The id of the owner family of a family document; null for a project, for a family inside a group and for a header
    /// that cannot be read exactly.</summary>
    public static long? OwnerId(RootStorage root)
    {
        try
        {
            if (TfSchemaReader.Read(root) is not { } schema) return null;
            var walker = new WideBlockWalker(schema,
                (declaring, field) => declaring.Name == "ADocument" && OwnerFields.Contains(field.Name) ? "ADocument." + field.Name : null,
                ["ForgeTypeId", "FormatOptions", "AUnits"]);
            return PagedGzipStream.Read(root, "Global", "Latest") is { } latest
                && Header(latest, new FormatsSchema(schema), walker) is { } header ? OwnerOf(header) : null;
        }
        // A damaged stream does not make the file a family document; the read of its elements reports the damage.
        catch (Exception ex) when (MalformedInput.Is(ex)) { return null; }
    }

    /// <summary>The root object of <paramref name="latest"/>, the bytes of Global/Latest, walked alone; null when they do not
    /// start with the document.</summary>
    internal static WideBlockWalker.Walk? Header(byte[] latest, FormatsSchema formats, WideBlockWalker walker) =>
        latest.Length >= 2 && BinaryPrimitives.ReadUInt16LittleEndian(latest) == formats.IdOf("ADocument")
            ? walker.Run(latest, 0, latest.Length, BinaryPrimitives.ReadUInt16LittleEndian(latest), rootOnly: true)
            : null;

    /// <summary>The owner family the walked header names, outside any group; the walker must capture both owner fields.</summary>
    internal static long? OwnerOf(WideBlockWalker.Walk header) =>
        header.RootRead && UserParameterWriter.Integer(header, "ADocument.m_ownerFamilyId") is long id and > 0
        && UserParameterWriter.Integer(header, "ADocument.m_ownerFamilyContainingGroupId") == -1
            ? id
            : null;
}
