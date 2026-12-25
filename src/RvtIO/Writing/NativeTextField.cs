using System.Globalization;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Writing;

/// <summary>Text parameters that the reader takes from a schema field of the element (<see cref="NativeFieldParameters"/>) and not
/// from a parameter store, such as the Mark of a door in FamInstDoor.m_doorNumber.</summary>
internal static class NativeTextField
{
    private sealed record Row(string Class, string Field, string[] Domains);

    // Keys with an index ("#0", "@0") name one item of several and are not single text fields.
    private static readonly ILookup<long, Row> Rows = NativeFieldParameters.All
        .Where(entry => entry.Storage == StorageType.String && entry.Key.IndexOfAny(['#', '@']) < 0)
        .ToLookup(entry => (long)entry.ParamId, entry =>
        {
            int colon = entry.Key.IndexOf(':');
            return new Row(ClassName(entry.Key[..colon]), entry.Key[(colon + 1)..], entry.Domains);
        });

    internal static string? CaptureKey(long parameterId, SchemaClass declaring, SchemaField field) =>
        Rows[parameterId].Any(row => row.Class == declaring.Name && row.Field == field.Name) ? declaring.Name + "." + field.Name : null;

    /// <summary>The field that holds the parameter in this record. Null when the record has no such field, so the value belongs in a
    /// parameter store.</summary>
    internal static WideBlockWalker.Capture? Find(WideBlockWalker walker, WideBlockWalker.Walk walk, long parameterId,
        string? ownerClass, int? category)
    {
        var rows = Rows[parameterId].Where(row => row.Domains.Any(domain => InDomain(domain, ownerClass, category))).ToArray();
        var fields = walk.Captures.Where(c => rows.Any(row => row.Class == c.DeclaringClass && row.Field == c.Field)).ToArray();
        // An object of the class whose field was not reached must not pass for an element without the field.
        if (fields.Length == 0 && !walk.Queue.Any(tag => rows.Any(row => walker.IsA(tag, row.Class))))
            return null;
        if (!walk.Exact || walk.EmptyEntityAt >= 0
            || fields is not [{ Kind: WideBlockWalker.CaptureKind.Text, Text: not null, ValueOffset: >= 0 } field])
            throw ParameterWriter.Unverified("The field that holds this value could not be read exactly.");
        return field;
    }

    // "<root class>" or "<root class>/<category id>"; the classes are numbered as in Revit 2022.
    private static bool InDomain(string domain, string? ownerClass, int? category)
    {
        int slash = domain.IndexOf('/');
        return ClassName(slash < 0 ? domain : domain[..slash]) == ownerClass
            && (slash < 0 || domain[(slash + 1)..] == (category?.ToString(CultureInfo.InvariantCulture) ?? "None"));
    }

    private static string ClassName(string id) => R22ClassDefs.Names[ushort.Parse(id, CultureInfo.InvariantCulture)];
}
