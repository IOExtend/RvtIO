using System.Globalization;
using System.Text;
using RvtIO.BuiltIns;
using RvtIO.Ifc;
using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Csv;

/// <summary>Exports one CSV record per decoded Revit element, with GLB-compatible identifiers.</summary>
public static class ElementCsvExporter
{
    private const double MetresPerFoot = 0.3048;
    private const double SquareMetresPerSquareFoot = MetresPerFoot * MetresPerFoot;
    private const double CubicMetresPerCubicFoot = SquareMetresPerSquareFoot * MetresPerFoot;

    /// <summary>Writes a UTF-8 CSV file, replacing an existing destination atomically, and returns the number of data rows.</summary>
    public static int Export(RvtDocument document, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        if (document.SourcePath is { } source && FileIdentity.SameFile(source, outputPath))
            throw new ArgumentException("The CSV destination must not name the source model.", nameof(outputPath));

        string destination = Path.GetFullPath(outputPath);
        if (Path.GetDirectoryName(destination) is { Length: > 0 } directory)
            Directory.CreateDirectory(directory);

        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var stream = File.Open(temporary, FileMode.CreateNew, FileAccess.Write);
        try
        {
            int count;
            using (stream)
            using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)) { NewLine = "\r\n" })
                count = WriteRows(document, writer);
            File.Move(temporary, destination, overwrite: true);
            return count;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static int WriteRows(RvtDocument document, TextWriter writer)
    {
        writer.WriteLine("elementId,uniqueId,ifcGuid,categoryId,category,name,typeId,typeName,length_m,area_m2,volume_m3");
        int count = 0;
        foreach (var element in document.Elements.DistinctBy(e => e.Id).OrderBy(e => e.Id))
        {
            if (element.IsBlockOnly || (document.RawData.ElemTableIsExact && element.IsDiscovered))
                continue;

            string? category = element.CategoryId is int id && ((BuiltInCategory)id).TryGetCategoryName(out string? name)
                ? name : element.Category;
            int? categoryId = element.CategoryId is 0 or int.MinValue ? null : element.CategoryId;
            int? typeId = element.TypeId > 0 ? element.TypeId : null;
            bool room = element.CategoryId is (int)BuiltInCategory.OST_Rooms or (int)BuiltInCategory.OST_MEPSpaces;
            double? length = Quantity(element, BuiltInParameter.CURVE_ELEM_LENGTH);
            double? area = Quantity(element, room ? BuiltInParameter.ROOM_AREA : BuiltInParameter.HOST_AREA_COMPUTED);
            double? volume = Quantity(element, room ? BuiltInParameter.ROOM_VOLUME : BuiltInParameter.HOST_VOLUME_COMPUTED);

            writer.WriteLine(string.Join(",",
                element.Id.ToString(CultureInfo.InvariantCulture),
                Escape(element.UniqueId),
                IfcGuid.FromElement(element),
                categoryId?.ToString(CultureInfo.InvariantCulture),
                Escape(category),
                Escape(element.Name),
                typeId?.ToString(CultureInfo.InvariantCulture),
                Escape(document.GetTypeElement(element)?.Name),
                FormatQuantity(length, MetresPerFoot),
                FormatQuantity(area, SquareMetresPerSquareFoot),
                FormatQuantity(volume, CubicMetresPerCubicFoot)));
            count++;
        }
        return count;
    }

    private static double? Quantity(Element element, BuiltInParameter id)
    {
        foreach (var parameter in element.Parameters)
        {
            if (parameter.Id == (int)id && parameter is { StorageType: StorageType.Double, HasRevitValue: true, Value: double value })
                return value;
        }
        return null;
    }

    private static string? FormatQuantity(double? value, double factor) =>
        (value * factor)?.ToString("R", CultureInfo.InvariantCulture);

    private static string? Escape(string? value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        var trimmed = value.AsSpan().TrimStart();
        // Quotation alone does not prevent a spreadsheet from evaluating a formula.
        if (value[0] is '\t' or '\r' or '\n' || (!trimmed.IsEmpty && trimmed[0] is '=' or '+' or '-' or '@'))
            value = "'" + value;
        return value.AsSpan().IndexOfAny(",\"\r\n") < 0 ? value : "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
