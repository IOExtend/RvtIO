using OpenMcdf;
using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO;

public partial class RvtFileReader
{
    private sealed record SpanLegendCurve(TfBlockDeserializer.TitleBlockLine Line, int Sketch, int VisibilityParameter);
    private sealed record SpanLegendRegion(IReadOnlyList<(double X, double Y)> Ring,
        IReadOnlyList<TfBlockDeserializer.TitleBlockLine> Edges, int Color, int VisibilityParameter);
    private sealed record SpanLegendFamily(Dictionary<int, int> ProjectParameters,
        IReadOnlyList<SpanLegendCurve> Curves, IReadOnlyList<SpanLegendRegion> Regions);

    private static void ReadSpanDirectionLegends(RevitFileInfo info, ParsingState state,
        IReadOnlyList<PartitionFraming.Framed?> frames, RootStorage root)
    {
        var instances = info.Elements.Where(e => e.CategoryId == (int)BuiltInCategory.OST_SpanDirectionSymbol
            && e.RootClassName == "FamilyInstance" && !e.IsDiscovered && e.OwnerViewId is > 0 && e.TypeId > 0).ToList();
        if (instances.Count == 0) return;
        var legends = info.Elements.Where(e => e.RootClassName == "DBViewLegend").Select(e => e.Id).ToHashSet();
        instances.RemoveAll(e => !legends.Contains(e.OwnerViewId!.Value));
        if (instances.Count == 0 || TfSchemaReader.Read(root) is not { } schema) return;

        var walker = new WideBlockWalker(schema, (declaring, field) => (declaring.Name, field.Name) switch
        {
            ("FamilyDocument", "m_big2SmallMap2") or ("std::pair< ElementId, ForeignElemRef >", "first")
                or ("ForeignElemRef", "m_id") => field.Name,
            ("ParamIdPair", _) or ("ParamValueInt", _) => field.Name,
            _ => null,
        }, ["ParamIdPair", "ParamValueInt"]);
        var families = new Dictionary<int, SpanLegendFamily?>();
        Dictionary<int, List<RevitFileInfo.LegendSymbol>> result = info.LegendSymbols is { } saved ? new(saved) : new();
        foreach (var instance in instances)
        {
            int owner = instance.OwnerViewId!.Value;
            if (ViewPhaseVisibility.Hides(info, owner, instance.Id)
                || state.ComputedFamilySymbols.GetValueOrDefault((uint)instance.Id)
                    is not { BlockCount: 1, Symbol: { Transform.Length: 12 } placement }
                || placement.SymbolId != instance.TypeId
                || state.NativeParams.GetValueOrDefault((uint)instance.TypeId) is not { } type
                || type.Fields.GetValueOrDefault("1829:m_familyId") is not (> 0 and int familyId))
                continue;
            if (!families.TryGetValue(familyId, out var family))
            {
                string? key = state.NativeParams.GetValueOrDefault((uint)familyId)
                    ?.StringFields.GetValueOrDefault("1740:contentDoc");
                family = key == null ? null : ReadSpanLegendFamily(info, frames, walker, familyId, key);
                families.Add(familyId, family);
            }
            if (family == null || LayoutSpanLegend(family, type, state.NativeParams.GetValueOrDefault((uint)instance.Id))
                is not { } graphics) continue;
            if (!result.TryGetValue(owner, out var symbols)) result.Add(owner, symbols = []);
            var symbol = new RevitFileInfo.LegendSymbol(instance.Id, placement.Transform, graphics.Lines, [], [], graphics.Fills);
            int existing = symbols.FindIndex(item => item.ElementId == instance.Id);
            if (existing < 0) symbols.Add(symbol);
            else symbols[existing] = symbol;
        }
        if (result.Count > 0) info.LegendSymbols = result;
    }

    private static SpanLegendFamily? ReadSpanLegendFamily(RevitFileInfo info, IReadOnlyList<PartitionFraming.Framed?> frames,
        WideBlockWalker walker, int familyId, string key)
    {
        WideBlockWalker.Walk? root = null;
        var curves = new List<SpanLegendCurve>();
        var regions = new LegendRegions();
        var visibility = new Dictionary<int, int>();
        var seen = new HashSet<ulong>();
        foreach (var frame in frames)
        {
            if (frame?.FamilyAnnotationItems is not { } items || frame.IdWidth != 4) continue;
            foreach (var item in frame.Items)
            {
                if (item.Channel != 102 || item.Owner != (ulong)familyId) continue;
                if (root != null) return null;
                var (bytes, start, _) = frame.Bytes(item);
                root = walker.Run(bytes, start + 12, item.Length - 16, BlockHeader.Narrow.ClassTag(bytes, start));
            }
            foreach (var (content, item) in items)
            {
                if (content != key || !seen.Add(item.Owner)) continue;
                var (bytes, start, _) = frame.Bytes(item);
                int size = item.Length - 16;
                ushort tag = BlockHeader.Narrow.ClassTag(bytes, start);
                ReadLegendRegionRecord(regions, bytes, start, (uint)size, tag, item.Owner, allowDefaultColor: true);
                if (tag is not (838 or 1860)) continue;
                var walk = walker.Run(bytes, start + 12, size, tag);
                if (!walk.Exact) return null;

                // Reference lines in the family editor carry SkeletonCurveData. Their axes constrain
                // the symbol geometry but do not leave ink in a project legend.
                if (tag == 838 && walk.Queue.Any(id => walker.Class(id)?.Name == "SkeletonCurveData")) continue;
                if (ReadSpanVisibility(walk) is not int control) return null;
                if (tag == 1860)
                {
                    if (!visibility.TryAdd(regions.Regions[^1].Sketch, control)) return null;
                    continue;
                }
                if (TfBlockDeserializer.ReadFamilyAnnotationCurve(bytes, start, (uint)size)
                    is not { Line: { } line, SketchId: > 0 } curve || curve.TypeDependent != (control > 0))
                    return null;
                curves.Add(new(line, curve.SketchId, control));
            }
        }

        if (root is not { Exact: true } || SpanProjectParameterMap(root) is not { } parameters
            || curves.Count == 0 || regions.Regions.Count == 0) return null;
        var fills = new List<SpanLegendRegion>();
        foreach (var region in regions.Regions)
        {
            if (!regions.Attributes.TryGetValue(region.Attribute, out var attributes)
                || info.FillPatterns?.GetValueOrDefault(attributes.Pattern).Grids is not { Count: 0 }
                || regions.Colors.GetValueOrDefault(attributes.Category) is not [int color])
                return null;
            var boundaries = curves.Where(curve => curve.Sketch == region.Sketch).ToArray();
            if (boundaries is not [_, _, _] || boundaries.Any(edge => edge.VisibilityParameter != 0))
                return null;
            var segments = boundaries.Select(c =>
                (new[] { c.Line.X0, c.Line.Y0, 0 }, new[] { c.Line.X1, c.Line.Y1, 0 })).ToList();
            if (GRepParserV2.OrderRingsW(segments) is not [[var a, var b, var c]]) return null;
            var edges = boundaries.Select(edge => edge.Line).Where(line =>
                info.GraphicsStylePens?.GetValueOrDefault(line.StyleId).CategoryId != (int)BuiltInCategory.OST_InvisibleLines)
                .ToArray();
            fills.Add(new([(a[0], a[1]), (b[0], b[1]), (c[0], c[1])], edges, Math.Max(0, color), visibility[region.Sketch]));
        }

        return new(parameters, curves.Where(curve => !visibility.ContainsKey(curve.Sketch)).ToList(), fills);
    }

    private static int? ReadSpanVisibility(WideBlockWalker.Walk walk)
    {
        int visibility = (int)BuiltInParameter.IS_VISIBLE_PARAM;
        var controls = walk.Records.Where(r => r.Values.GetValueOrDefault("m_famParamId") is long).ToArray();
        if (controls is [var control] && control.Values.GetValueOrDefault("m_elemPropId") is long property
            && property == visibility && control.Values.GetValueOrDefault("m_geomTag") is -1L
            && control.Values.GetValueOrDefault("m_bIsSymbol") is 0L
            && control.Values.GetValueOrDefault("m_famParamId") is long id && id is > 0 and <= int.MaxValue)
            return (int)id;
        if (controls.Length != 0) return null;
        var local = walk.Records.Where(r => r.Values.GetValueOrDefault("m_paramId") is long parameter
            && parameter == visibility).ToArray();
        return local.Length == 0 || local is [var value] && value.Values.GetValueOrDefault("m_value") is 1L ? 0 : null;
    }

    private static Dictionary<int, int>? SpanProjectParameterMap(WideBlockWalker.Walk walk)
    {
        var countFields = walk.Captures.Where(c => c.DeclaringClass == "FamilyDocument" && c.Field == "m_big2SmallMap2")
            .ToArray();
        if (countFields is not [var count] || count.Integer is < 1 or > 100_000) return null;
        var rows = walk.Captures.Where(c => c.QueueIndex == count.QueueIndex && c.ValueOffset > count.ValueOffset
            && (c.DeclaringClass, c.Field) is ("std::pair< ElementId, ForeignElemRef >", "first") or ("ForeignElemRef", "m_id"))
            .ToArray();
        if (rows.Length != 2 * count.Integer) return null;

        var parameters = new Dictionary<int, int>();
        foreach (var pair in rows.Chunk(2))
        {
            if (pair[0].DeclaringClass != "std::pair< ElementId, ForeignElemRef >"
                || pair[1].DeclaringClass != "ForeignElemRef" || pair[1].ValueOffset != pair[0].ValueOffset + 4)
                return null;
            if (pair[0].Integer is > 0 and <= int.MaxValue && pair[1].Integer is > 0 and <= int.MaxValue
                && !parameters.TryAdd((int)pair[1].Integer, (int)pair[0].Integer)) return null;
        }
        return parameters;
    }

    private static (List<TfBlockDeserializer.TitleBlockLine> Lines, List<RevitFileInfo.LegendFill> Fills)? LayoutSpanLegend(
        SpanLegendFamily family, TfBlockDeserializer.NativeParams type, TfBlockDeserializer.NativeParams? instance)
    {
        const double tolerance = 1e-8;
        var origin = (X: 0d, Y: 0d);
        var axes = new Dictionary<BuiltInParameter, ((double X, double Y) Saved, (double X, double Y) Placed)>();
        var offsets = new (BuiltInParameter Parameter, int X, int Y)[]
        {
            (BuiltInParameter.SPAN_DIR_SYM_PARAM_TOP, 0, 1),
            (BuiltInParameter.SPAN_DIR_SYM_PARAM_BOTTOM, 0, -1),
            (BuiltInParameter.SPAN_DIR_SYM_PARAM_LEFT, -1, 0),
            (BuiltInParameter.SPAN_DIR_SYM_PARAM_RIGHT, 1, 0),
        };
        var lines = new List<TfBlockDeserializer.TitleBlockLine>();
        var fills = new List<RevitFileInfo.LegendFill>();
        var decorations = new List<SpanLegendCurve>();
        foreach (var curve in family.Curves)
        {
            var line = curve.Line;
            var a = (X: line.X0, Y: line.Y0);
            var b = (X: line.X1, Y: line.Y1);
            if (!Same(a, origin) && !Same(b, origin))
            {
                decorations.Add(curve);
                continue;
            }
            var tip = Same(a, origin) ? b : a;
            var directions = offsets.Where(offset => (offset.X == 0 ? Math.Abs(tip.X) < tolerance && tip.Y * offset.Y > tolerance
                : Math.Abs(tip.Y) < tolerance && tip.X * offset.X > tolerance)).ToArray();
            if (curve.VisibilityParameter != 0 || directions is not [var direction]) return null;

            var values = instance?.NamedParams.Where(p => p.ParamId == (int)direction.Parameter && p.Instance).ToArray();
            if (values is null or { Length: 0 })
                values = type.NamedParams.Where(p => p.ParamId == (int)direction.Parameter).ToArray();
            if (values is not [{ Value: > 0 and < 1 } dimension]) return null;
            var placed = (X: direction.X * dimension.Value, Y: direction.Y * dimension.Value);
            if (!axes.TryAdd(direction.Parameter, (tip, placed))) return null;
            lines.Add(new(0, 0, placed.X, placed.Y, line.StyleId));
        }
        if (axes.Count != offsets.Length) return null;

        foreach (var curve in decorations)
        {
            var line = curve.Line;
            bool? visible = Visible(curve.VisibilityParameter);
            if (visible == null || Shift([(line.X0, line.Y0), (line.X1, line.Y1)]) is not { } delta) return null;
            if (visible.Value) lines.Add(Move(line, delta));
        }
        foreach (var region in family.Regions)
        {
            bool? visible = Visible(region.VisibilityParameter);
            if (visible == null || Shift(region.Ring) is not { } delta) return null;
            if (!visible.Value) continue;
            fills.Add(new(region.Ring.Select(p => (p.X + delta.X, p.Y + delta.Y)).ToArray(), region.Color));
            lines.AddRange(region.Edges.Select(edge => Move(edge, delta)));
        }
        return (lines, fills);

        bool? Visible(int parameter)
        {
            if (parameter == 0) return true;
            if (!family.ProjectParameters.TryGetValue(parameter, out int project)) return null;
            var values = type.NamedParams.Where(p => p.ParamId == project && !p.Instance).ToArray();
            return values is [{ Int: 0 or 1 } value] ? value.Int == 1 : null;
        }

        (double X, double Y)? Shift(IReadOnlyList<(double X, double Y)> points)
        {
            var supports = axes.Values.Where(axis => points.Any(point => Same(point, axis.Saved))).ToArray();
            if (supports is not [var axis]) return null;
            return (axis.Placed.X - axis.Saved.X, axis.Placed.Y - axis.Saved.Y);
        }

        static TfBlockDeserializer.TitleBlockLine Move(TfBlockDeserializer.TitleBlockLine line, (double X, double Y) d)
            => new(line.X0 + d.X, line.Y0 + d.Y, line.X1 + d.X, line.Y1 + d.Y, line.StyleId);

        static bool Same((double X, double Y) a, (double X, double Y) b)
            => Math.Abs(a.X - b.X) < tolerance && Math.Abs(a.Y - b.Y) < tolerance;
    }
}
