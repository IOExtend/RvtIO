using RvtIO.Parsing;

namespace RvtIO.Tests;

/// <summary>A layout of a file that numbers some classes differently from Revit 2022: each class keeps its name, so the reader finds the
/// 2022 class of an own tag by name.</summary>
internal static class OwnLayoutScaffold
{
    // The Revit 2022 numbers the record, block and parent-list scans work with.
    internal const int ElementHeader = 1340, ElementParents = 1352, CurrentGeometry = 2007, EarlierGeometry = 2006, SketchCurve = 838;

    internal static SchemaDocument Shipped()
    {
        using var stream = typeof(RvtFileReader).Assembly.GetManifestResourceStream("RvtIO.Resources.r22_schemas.json")!;
        return TfSchemaReader.ReadShipped2022(stream);
    }

    /// <summary>The layout of a file of the given identifier width whose classes <paramref name="renumbered"/> (2022 number, own tag) carry
    /// the own tag.</summary>
    internal static FileLayout Layout(int idWidth, params (int Canonical, ushort Tag)[] renumbered)
    {
        var shipped = Shipped();
        var own = new SchemaDocument
        {
            Classes = [.. renumbered.Select(pair => new SchemaClass(pair.Tag, shipped.Classes.First(c => c.Id == pair.Canonical).Name, 0, 1, [], []))],
        };
        return new FileLayout(own, shipped, idWidth);
    }

    /// <summary>A layout of the file that has every class of Revit 2022 under its own number (a file of an older release).</summary>
    internal static FileLayout Same(int idWidth)
    {
        var shipped = Shipped();
        return new FileLayout(shipped, shipped, idWidth);
    }
}
