using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Parsing;

internal static partial class GRepParserV2
{
    internal static IReadOnlyList<ImportedCadGraphic>? ReadImportedCadGraphics(byte[] bytes, int start, uint size)
    {
        IReadOnlyList<ImportedCadGraphic>? result = null;
        ParseCore(bytes, start, size, nativeWallBody: false, requireCompleteWalk: true,
            collectImportedCad: items => result = items);
        return result;
    }

    private static void ReadImportedCadPolyline(Cur c)
    {
        int style = ReadCadStyle(c, out bool visible);
        int count = c.U32();
        if (count < -1 || count > (c.End - c.Pos - 49) / 24) throw Stop;
        var points = new double[Math.Max(count, 0)][];
        for (int i = 0; i < points.Length; i++) points[i] = ReadCadVector(c);
        c.Take(48); // m_bbox
        bool filled = ReadCadBoolean(c);
        if (visible && points.Length >= (filled ? 3 : 2) && points.All(ValidCadVector))
            c.ImportedCad!.Add(c.CurrentQueueIndex, new ImportedCadGraphic.Path(style, points, filled));
    }

    private static void ReadImportedCadText(Cur c)
    {
        int style = ReadCadStyle(c, out bool visible);
        int count = c.U32();
        if (count < -1 || count > 10_000 || count > (c.End - c.Pos) / 24) throw Stop;
        var lines = new string[Math.Max(count, 0)];
        bool plainLines = true;
        for (int i = 0; i < count; i++)
        {
            lines[i] = ReadCadString(c);
            if (!TryReadString(c)) throw Stop; // UniformTextFragment.m_trimmedText
            c.Take(8); // sheet extent
            int tab = c.U32(), fragmentFlags = c.U32();
            plainLines &= tab == 0 && fragmentFlags == 4;
        }
        var baseline = ReadCadVector(c);
        var up = ReadCadVector(c);
        var point = ReadCadVector(c);
        double height = c.F64();
        double width = c.F64();
        c.Take(8); // descent
        double multiLineHeight = c.F64();
        c.Take(40); // maximum width, height minus ascender, line widths and tab size
        double widthScale = c.F64();
        int alignment = 0, fontId = -1, flags = 0, background = 0, fixedScreenSize = 0;
        bool bold = false, italic = false, underline = false;
        // A later release stores the font before the alignment.
        foreach (var field in (TfBlockDeserializer.SerializationFields(2056) ?? throw Stop)
            .SkipWhile(field => field.Name != "m_widthScale").Skip(1))
            switch (field.Name)
            {
                case "m_textAlign": alignment = c.U32(); break;
                case "m_fontId":
                    int at = c.Pos;
                    c.Take(TfBlockDeserializer.IdWidthOfFile);
                    fontId = TfBlockDeserializer.ReadIdAt(c.D, at);
                    break;
                case "m_flags": flags = c.U32(); break;
                case "m_background": background = c.U32(); break;
                case "m_textFixedScreenSize": fixedScreenSize = c.U32(); break;
                case "m_bBold": bold = ReadCadBoolean(c); break;
                case "m_bItalic": italic = ReadCadBoolean(c); break;
                case "m_bUnderline": underline = ReadCadBoolean(c); break;
                default: throw Stop;
            }
        double lineHeight = count > 1 ? multiLineHeight / count : height;
        if (visible && lines.Length > 0 && lines.All(line => line.Length > 0 && !line.Contains('\n'))
            && (count == 1 || plainLines)
            && ValidCadVector(baseline) && ValidCadVector(up) && ValidCadVector(point)
            && height is > 0 and < 1000 && lineHeight is > 0 and < 1000 && double.IsFinite(width) && width >= 0
            && widthScale == 1 && flags == 1 && background == 1 && fixedScreenSize == 0 && !bold && !italic && !underline)
            c.ImportedCad!.Add(c.CurrentQueueIndex,
                new ImportedCadGraphic.Text(style, string.Join('\n', lines), point, baseline, up,
                    height, alignment, fontId, width, lineHeight));
    }

    private static void CaptureImportedCadNode(Cur c, int qi, int start)
    {
        if (c.Queue[qi].Cls == 2014)
            CaptureImportedCadFill(c, qi, start);
        else if (c.Queue[qi].Cls == 1848)
            CaptureImportedCadGrid(c, qi, start);
        else
            CaptureImportedCadCurve(c, qi, start);
    }

    private static void CaptureImportedCadCurve(Cur c, int qi, int start)
    {
        if (c.QueueLinks[qi].Field != "m_subNodes"
            || c.Queue[qi] is not (1736 or 1974, var handle)
            || !c.Curves.TryGetValue((uint)handle, out var curve)) return;
        var (style, flags) = GInfoStyle(c.D, start);
        if (IsHiddenInstanceVariant(flags)) return;
        if (!double.IsFinite(curve.T0) || !double.IsFinite(curve.T1)) return;
        if (c.Queue[qi].Cls == 1736)
        {
            double[] a = new double[3], b = new double[3];
            for (int axis = 0; axis < 3; axis++)
            {
                a[axis] = curve.C[axis] + curve.T0 * curve.X[axis];
                b[axis] = curve.C[axis] + curve.T1 * curve.X[axis];
            }
            if (ValidCadVector(a) && ValidCadVector(b))
                c.ImportedCad!.Add(qi, new ImportedCadGraphic.Path(style, [a, b], false));
        }
        else if (ValidCadVector(curve.C) && ValidCadVector(curve.X) && ValidCadVector(curve.Y)
            && curve.R > 0 && Math.Abs(curve.T1 - curve.T0) <= 2 * Math.PI + 1e-8)
        {
            c.ImportedCad!.Add(qi, new ImportedCadGraphic.Arc(style, new LocationCurve
            {
                CurveType = "Arc", ArcCenter = curve.C, ArcRadius = curve.R,
                ArcStartParameter = curve.T0, ArcEndParameter = curve.T1,
                ArcXDirection = curve.X, ArcYDirection = curve.Y
            }, c.D[start + 112 + GInfoExtra] != 0));
        }
    }

    private static IReadOnlyList<ImportedCadGraphic> OrderedImportedCadGraphics(Cur c)
    {
        var graphics = c.ImportedCad!;
        var result = new List<ImportedCadGraphic>(graphics.Count);
        var pending = new Stack<int>();
        for (int i = c.QueueLinks.Count - 1; i >= 0; i--)
            if (c.QueueLinks[i] == (-1, "m_subNodes")) pending.Push(i);
        while (pending.TryPop(out int index))
        {
            if (graphics.TryGetValue(index, out var graphic))
            {
                result.Add(graphic);
                continue;
            }
            var (cls, handle) = c.Queue[index];
            if (cls is not (2009 or 2015 or SolidClass) || !c.QueueChildren.TryGetValue(index, out var children)
                || c.ObjectGInfo.TryGetValue(handle, out var info) && IsHiddenInstanceVariant(info.Flags)
                || children.Any(child => c.QueueLinks[child].Field == "m_oConditions")) continue;
            for (int i = children.Count - 1; i >= 0; i--)
                if (c.QueueLinks[children[i]].Field == (cls == SolidClass ? "m_pFaces" : "m_subNodes"))
                    pending.Push(children[i]);
        }
        return result;
    }

    private static int ReadCadStyle(Cur c, out bool visible)
    {
        int start = c.Pos;
        c.Take(TfBlockDeserializer.GInfoLayout.Size);
        var (style, flags) = GInfoStyle(c.D, start);
        visible = !IsHiddenInstanceVariant(flags);
        return style;
    }

    private static bool ReadCadBoolean(Cur c)
    {
        if (!c.CanRead(1) || c.D[c.Pos] > 1) throw Stop;
        return c.D[c.Pos++] != 0;
    }

    private static string ReadCadString(Cur c)
    {
        int start = c.Pos + 4;
        if (!TryReadString(c)) throw Stop;
        return System.Text.Encoding.Unicode.GetString(c.D, start, c.Pos - start);
    }

    private static double[] ReadCadVector(Cur c) => [c.F64(), c.F64(), c.F64()];

    private static bool ValidCadVector(double[] vector) => vector.All(double.IsFinite);
}
