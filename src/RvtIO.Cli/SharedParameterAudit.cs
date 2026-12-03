using System.Globalization;
using System.Text;
using RvtIO.BuiltIns;
using RvtIO.Diagnostics;

namespace RvtIO.Cli;

internal static class SharedParameterAudit
{
    internal sealed record FopParameter(int Line, Guid Guid, string Name, string DataType, long? DataCategory, string? Description);
    internal sealed record Comparison(Guid Guid, SharedParameterInventory.Definition[] Model, FopParameter[] Fop, string[] Findings);
    internal sealed record NameCollision(string Name, Guid[] Guids);
    internal sealed record Report(string Schema, Comparison[] Parameters, NameCollision[] NameCollisions,
        IReadOnlyList<SharedParameterInventory.Issue> UnreadableDefinitions);

    internal static List<FopParameter> ReadFop(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        using var reader = new StringReader(DecodeFop(bytes));
        return ParseFop(reader);
    }

    private static string DecodeFop(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 0xff, 0xfe }))
            return new UnicodeEncoding(false, false, true).GetString(bytes[2..]);
        if (bytes.StartsWith(new byte[] { 0xfe, 0xff }))
            return new UnicodeEncoding(true, false, true).GetString(bytes[2..]);
        if (bytes.StartsWith(new byte[] { 0xef, 0xbb, 0xbf }))
            bytes = bytes[3..];
        return new UTF8Encoding(false, true).GetString(bytes);
    }

    internal static List<FopParameter> ParseFop(TextReader reader)
    {
        var parameters = new List<FopParameter>();
        var columns = new Dictionary<string, int>(StringComparer.Ordinal);
        bool header = false;
        int number = 0;
        while (reader.ReadLine() is { } line)
        {
            number++;
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#')) continue;

            string[] cells = line.Split('\t');
            string kind = cells[0].Trim();
            if (kind is "*META" or "META" or "*GROUP" or "GROUP") continue;
            if (kind == "*PARAM")
            {
                if (header)
                    throw Invalid(number, "duplicate *PARAM header.");
                for (int column = 1; column < cells.Length; column++)
                    if (!columns.TryAdd(cells[column].Trim(), column))
                        throw Invalid(number, $"duplicate *PARAM column '{cells[column]}'.");
                if (!columns.ContainsKey("GUID") || !columns.ContainsKey("NAME") ||
                    !columns.ContainsKey("DATATYPE") || !columns.ContainsKey("DATACATEGORY"))
                    throw Invalid(number, "the *PARAM header must declare GUID, NAME, DATATYPE, and DATACATEGORY.");
                header = true;
                continue;
            }
            if (kind != "PARAM" || !header)
                throw Invalid(number, "expected a *PARAM header or a tab-delimited PARAM row.");

            string? Cell(string column) => columns.TryGetValue(column, out int index) && index < cells.Length
                ? cells[index] : null;

            if (!Guid.TryParse(Cell("GUID")?.Trim(), out var guid) || guid == Guid.Empty)
                throw Invalid(number, "invalid shared parameter GUID.");
            string? name = Cell("NAME");
            string? type = Cell("DATATYPE")?.Trim();
            string? dataCategory = Cell("DATACATEGORY")?.Trim();
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrEmpty(type) || dataCategory == null)
                throw Invalid(number, "the name, data type, or data category column is missing.");

            long? category = null;
            if (type.Equals("FAMILYTYPE", StringComparison.OrdinalIgnoreCase))
            {
                if (!long.TryParse(dataCategory, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long id) || id >= 0)
                    throw Invalid(number, "FAMILYTYPE requires a negative DATACATEGORY ID.");
                category = id;
            }
            parameters.Add(new FopParameter(number, guid, name, type, category, Cell("DESCRIPTION")));
        }
        if (!header)
            throw Invalid(number, "missing *PARAM header.");
        return parameters;
    }

    private static InvalidDataException Invalid(int line, string message) =>
        new($"Invalid shared parameter file at line {line}: {message}");

    internal static Report Compare(SharedParameterInventory.Result inventory, IReadOnlyList<FopParameter> parameters)
    {
        var model = inventory.Definitions.ToLookup(p => p.Guid);
        var fop = parameters.ToLookup(p => p.Guid);
        var comparisons = new List<Comparison>();
        foreach (Guid guid in model.Select(group => group.Key).Union(fop.Select(group => group.Key)).Order())
        {
            var existing = model[guid].OrderBy(p => p.ElementId).ToArray();
            var standard = fop[guid].OrderBy(p => p.Line).ToArray();
            var findings = new List<string>();
            if (existing.Length == 0)
                findings.Add(inventory.Issues.Count == 0 ? "fop-only" : "not-confirmed-in-model");
            if (standard.Length == 0)
                findings.Add("model-only");
            if (existing.Length > 1)
                findings.Add("duplicate-model-guid");
            if (standard.Length > 1)
                findings.Add("duplicate-fop-guid");
            if (existing is [var left] && standard is [var right])
                ComparePair(left, right, findings);
            comparisons.Add(new(guid, existing, standard, [.. findings]));
        }

        var names = inventory.Definitions.Select(p => (p.Name, p.Guid)).Concat(parameters.Select(p => (p.Name, p.Guid)));
        var collisions = names.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => new NameCollision(group.Select(p => p.Name).Order(StringComparer.Ordinal).First(),
                group.Select(p => p.Guid).Distinct().Order().ToArray()))
            .Where(group => group.Guids.Length > 1).OrderBy(group => group.Name, StringComparer.Ordinal).ToArray();
        return new("rvtio-shared-parameter-audit/1", [.. comparisons], collisions, inventory.Issues);
    }

    private static void ComparePair(SharedParameterInventory.Definition model, FopParameter fop, List<string> findings)
    {
        if (!string.Equals(model.Name, fop.Name, StringComparison.Ordinal)) findings.Add("name-mismatch");
        if (fop.Description != null)
        {
            if (model.Description == null) findings.Add("description-unverified");
            else if (!string.Equals(model.Description, fop.Description, StringComparison.Ordinal)) findings.Add("description-mismatch");
        }

        string type = fop.DataType.ToUpperInvariant();
        if (type == "TIME") type = "TIMEINTERVAL";
        if (model.DataType == null || (type.FromSharedDataType() == ParameterType.Invalid && type is not ("SPEED" or "TIMEINTERVAL")))
            findings.Add("type-unverified");
        else if (model.DataType != type)
            findings.Add("incompatible-type");
        else if (type == "FAMILYTYPE")
        {
            if (model.DataCategory == null) findings.Add("type-unverified");
            else if (model.DataCategory != fop.DataCategory) findings.Add("incompatible-type");
        }
    }
}
