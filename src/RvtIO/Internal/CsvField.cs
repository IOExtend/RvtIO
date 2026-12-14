namespace RvtIO.Internal;

/// <summary>One field of the CSV files the library and the command line write.</summary>
internal static class CsvField
{
    /// <summary>The field as RFC 4180 CSV text: quoted when it holds a comma, a quote or a line break, and prefixed with an
    /// apostrophe when a spreadsheet would read it as a formula. Null and empty fields stay as they are.</summary>
    public static string? Escape(string? value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        var trimmed = value.AsSpan().TrimStart();
        // Quotation alone does not prevent a spreadsheet from evaluating a formula.
        if (value[0] is '\t' or '\r' or '\n' || (!trimmed.IsEmpty && trimmed[0] is '=' or '+' or '-' or '@'))
            value = "'" + value;
        return value.AsSpan().IndexOfAny(",\"\r\n") < 0 ? value : "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
