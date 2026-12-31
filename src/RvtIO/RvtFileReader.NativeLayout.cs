using OpenMcdf;
using RvtIO.Parsing;

namespace RvtIO;

public partial class RvtFileReader
{
    /// <summary>The layout of a file that a read takes as it is stored: a file of another release than 2022, with the 4-byte or the
    /// 8-byte identifiers, that has its own class numbers and fields. Null when the file has no class schema of its own or the schema
    /// cannot be read; such a file is read as it is, without the layout.</summary>
    private static FileLayout? NativeLayoutOf(RootStorage root, FileSchema? schema)
    {
        if (schema == null || WideElementRecords.IdWidth(schema) is not int width
            || PagedGzipStream.Read(root, "Formats", "Latest") is not { } schemaBytes)
            return null;
        SchemaDocument source;
        try { source = TfSchemaReader.Parse(schemaBytes); }
        catch (FormatException) { return null; }
        using var shipped = typeof(RvtFileReader).Assembly.GetManifestResourceStream("RvtIO.Resources.r22_schemas.json");
        return shipped == null ? null : new FileLayout(source, TfSchemaReader.ReadShipped2022(shipped), width);
    }
}