using RvtIO.Model;
using static RvtIO.Parsing.WideBlockWalker;

namespace RvtIO.Parsing;

internal static class ViewProjectionStyleReader
{
    private const string CategoryProjection = "GraphicOverrides.m_gStylesProj";
    private const string CategoryCut = "GraphicOverrides.m_gStylesCut";
    private const string CategoryId = "std::pair< ElementId, GStyle >.first";
    private const string Pen = "GStyle.m_penNumber";
    private const string Color = "GStyle.m_color";
    private const string Pattern = "GStyle.m_linePatternId";
    private const int SolidLinePattern = -3000010;

    internal static string? Key(SchemaClass declaring, SchemaField field) => (declaring.Name, field.Name) switch
    {
        ("GraphicOverrides", "m_gStylesProj" or "m_gStylesCut")
        or ("std::pair< ElementId, GStyle >", "first")
        or ("GStyle", "m_penNumber" or "m_color" or "m_linePatternId")
        or ("OverrideGraphicSettings", "m_oProjPenNumber" or "m_oProjPenColor" or "m_oProjLinePattern")
        or ("GPenNumberOverrider", "m_penNumber")
        or ("GStyleColorOverrider", "m_color")
        or ("GLinePatternOverrider", "m_linePatternId") => declaring.Name + "." + field.Name,
        _ => null,
    };

    internal static ProjectionLineStyle Category(WideBlockWalker walker, Walk walk, int categoryId)
    {
        if (!walk.Exact || ViewTransparencyReader.Root(walker, walk, "m_oGraphicOverrides", "GraphicOverrides") is not int graphic)
            return default;

        var start = walk.Captures.FirstOrDefault(c => c.QueueIndex == graphic && c.Key == CategoryProjection + "#");
        var end = walk.Captures.FirstOrDefault(c => c.QueueIndex == graphic && c.Key == CategoryCut + "#");
        if (start is not { Kind: CaptureKind.Integer, Integer: > 0, ValueOffset: >= 0 }
            || end.Key == null || end.ValueOffset <= start.ValueOffset)
            return default;

        var fields = walk.Captures.Where(c => c.QueueIndex == graphic && c.Kind == CaptureKind.Integer
            && c.ValueOffset > start.ValueOffset && c.ValueOffset < end.ValueOffset
            && c.Key is CategoryId or Pen or Color or Pattern).ToArray();
        if (fields.Length % 4 != 0 || fields.Length / 4 != start.Integer) return default;

        ProjectionLineStyle? found = null;
        for (int i = 0; i < fields.Length; i += 4)
        {
            if (fields[i].Key != CategoryId || fields[i + 1].Key != Pen
                || fields[i + 2].Key != Color || fields[i + 3].Key != Pattern)
                return default;
            if (fields[i].Integer != categoryId) continue;
            if (found != null) return default;
            found = Style(fields[i + 1].Integer, fields[i + 2].Integer, fields[i + 3].Integer);
        }
        return found ?? default;
    }

    internal static IReadOnlyDictionary<int, ProjectionLineStyle>? Elements(WideBlockWalker walker, Walk walk)
    {
        return walk.Exact ? ViewTransparencyReader.ElementOverrides<ProjectionLineStyle>(walker, walk, Read) : null;

        ProjectionLineStyle? Read(int settings)
        {
            var style = Style(
                Value(settings, "m_oProjPenNumber", "GPenNumberOverrider", "m_penNumber"),
                Value(settings, "m_oProjPenColor", "GStyleColorOverrider", "m_color"),
                Value(settings, "m_oProjLinePattern", "GLinePatternOverrider", "m_linePatternId"));
            return style == default ? null : style;
        }

        long? Value(int settings, string field, string declaringClass, string member)
        {
            if (ViewTransparencyReader.Child(walker, walk, settings, "OverrideGraphicSettings." + field, declaringClass) is not int child)
                return null;
            string key = declaringClass + "." + member;
            foreach (var capture in walk.Captures)
                if (capture.QueueIndex == child && capture.Key == key && capture.Kind == CaptureKind.Integer)
                    return capture.Integer;
            return null;
        }
    }

    private static ProjectionLineStyle Style(long? pen, long? color, long? pattern) => new(
        pen is > 0 and <= int.MaxValue ? (int)pen.Value : null,
        color is >= 0 and <= 0xffffff ? (int)color.Value : null,
        pattern is SolidLinePattern or (> 0 and <= int.MaxValue) ? (int)pattern.Value : null);
}
