using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static partial class GRepParserV2
{
    private const ushort FamilySymbolClass = 1829, GroupClass = 2009, FilterClass = 2015, DirectionConditionClass = 1996,
        IntegerConditionClass = 1999, RichTextClass = 2041;

    /// <summary>The annotations a family type keeps for plan views seen from above, one for each nested annotation
    /// family. Null when the record has none or is not walked to its end.</summary>
    internal static IReadOnlyList<PretaggedSymbol>? ReadPretaggedSymbols(byte[] bytes, int start, uint size)
    {
        var header = BlockHeader.Narrow;
        if (start < 0 || (long)start + header.MinimumLength + size > bytes.Length || size < 4
            || header.ClassTag(bytes, start) != FamilySymbolClass) return null;
        // A node seen from above needs a direction condition, and a record names the class of every object it holds.
        // Most types have none, and this spares them the walk.
        ushort conditionTag = TfBlockDeserializer.SignatureTag(DirectionConditionClass);
        ReadOnlySpan<byte> condition = [unchecked((byte)conditionTag), (byte)(conditionTag >> 8)];
        if (bytes.AsSpan(start, header.MinimumLength + (int)size).IndexOf(condition) < 0) return null;
        IReadOnlyList<PretaggedSymbol>? result = null;
        ParseCore(bytes, start, size, nativeWallBody: false, requireCompleteWalk: true,
            collectPretaggedSymbols: symbols => result = symbols);
        return result;
    }

    private static void CapturePretaggedCurve(Cur c, int qi, ArcRec curve)
    {
        var (style, flags) = GInfoStyle(c.D, c.Pos);
        if (style > 0 && (flags & 0x20u) == 0)
            (c.PretaggedCurves ??= []).Add((qi, style, curve));
    }

    // GRichText: [GInfo][u32 n][n bytes of RTF][u32 m][m characters of the font name][origin, x and y vectors] and
    // the layout fields. The origin is the top left corner of the text. The hidden flag of the text itself is set on
    // labels that Revit prints, so only the flags of the groups above it are read.
    private static void CapturePretaggedLabel(Cur c, int qi, int start)
    {
        int rtf = start + TfBlockDeserializer.GInfoLayout.Size + 4;
        if (rtf > c.Pos) return;
        int length = BitConverter.ToInt32(c.D, rtf - 4);
        if (length <= 0 || length > c.Pos - rtf - 4) return;
        int characters = BitConverter.ToInt32(c.D, rtf + length);
        if (characters < 0 || characters > (c.Pos - rtf - length - 4 - 72) / 2) return;
        int vectors = rtf + length + 4 + 2 * characters;
        if (RtfText.Parse(c.D, rtf, rtf + length) is not { FontSizePoints: > 0 and double points } parsed) return;

        double Value(int index) => BitConverter.ToDouble(c.D, vectors + 8 * index);
        string text = parsed.Text.TrimEnd();
        // A label without a value is stored as a question mark, which Revit does not print. The direction test is written
        // so that a value that is not a number fails it.
        if (text is "" or "?" || !IsFinite(Value(0)) || !IsFinite(Value(1))
            || !(Math.Abs(Value(3) * Value(3) + Value(4) * Value(4) - 1) <= 1e-6)) return;
        (c.PretaggedLabels ??= []).Add((qi, new(text, Value(0), Value(1), Value(3), Value(4), points)));
    }

    private static List<PretaggedSymbol>? BuildPretaggedSymbols(Cur c)
    {
        var roots = Enumerable.Range(0, c.Queue.Count)
            .Where(index => c.QueueLinks[index] == (-1, "m_pretaggingGNodes")).ToList();
        // Each node has its own anchor in the family.
        if (roots.Count == 0 || c.PretaggingTranslations is not { } anchors || anchors.Count != roots.Count) return null;

        var under = PretaggingNodes(c, roots.ToHashSet());
        var curvesUnder = (c.PretaggedCurves ?? []).ToLookup(curve => under[curve.Index]);
        var labelsUnder = (c.PretaggedLabels ?? []).ToLookup(label => under[label.Index]);
        List<PretaggedSymbol>? result = null;
        for (int node = 0; node < roots.Count; node++)
        {
            int root = roots[node];
            var anchor = anchors[node];
            if (c.Queue[root].Cls != FilterClass || !Visible(c, root) || !anchor.All(IsFinite)
                || !IsSeenFromAbove(c, root, out var detail)) continue;

            var curves = new List<DetailSymbolCurve>();
            foreach (var (_, style, curve) in curvesUnder[root])
                if (SymbolPoints(curve) is { } points) curves.Add(new(points, style));
            var labels = labelsUnder[root].Select(label => label.Label).ToList();
            if (curves.Count > 0 || labels.Count > 0) (result ??= []).Add(new(anchor, curves, labels, detail));
        }
        return result;
    }

    // The node is drawn where the view looks straight down, at the detail levels its other condition allows.
    private static bool IsSeenFromAbove(Cur c, int root, out (int Comparison, int Level)? detail)
    {
        detail = null;
        bool above = false;
        foreach (int condition in c.QueueChildren.GetValueOrDefault(root) ?? [])
        {
            if (c.QueueLinks[condition].Field != "m_oConditions") continue;
            var values = c.QueueInts.GetValueOrDefault(condition);
            if (c.Queue[condition].Cls == DirectionConditionClass && !above
                && values?.GetValueOrDefault("m_comp") == 8
                && c.QueueDoubles.GetValueOrDefault(condition)?.GetValueOrDefault("m_dir") is [var x, var y, var z]
                && Math.Abs(x) < 1e-8 && Math.Abs(y) < 1e-8 && Math.Abs(z - 1) < 1e-8
                && c.QueueBytes.GetValueOrDefault(condition)?.GetValueOrDefault("m_negateDirCondition") is [0])
                above = true;
            else if (c.Queue[condition].Cls == IntegerConditionClass && detail == null && values != null
                && values.GetValueOrDefault("m_param") == 3 && values.TryGetValue("m_comp", out int comparison)
                && values.TryGetValue("m_value", out int level))
                detail = (comparison, level);
            else
                return false;
        }
        return above;
    }

    // For each item, the pretagging node it stands under, or -1: every group and filter between the two is visible and
    // none of those filters waits for a condition. An item is queued after its parent, so one pass finds them all,
    // however deep a record nests.
    private static int[] PretaggingNodes(Cur c, HashSet<int> roots)
    {
        var under = new int[c.Queue.Count];
        var open = new bool[c.Queue.Count];
        for (int index = 0; index < c.Queue.Count; index++)
        {
            int parent = c.QueueLinks[index].ParentQueueIndex;
            under[index] = parent < 0 || parent >= index ? -1
                : roots.Contains(parent) ? parent : open[parent] ? under[parent] : -1;
            ushort cls = c.Queue[index].Cls;
            open[index] = cls is GroupClass or FilterClass && Visible(c, index) && !(cls == FilterClass
                && c.QueueChildren.GetValueOrDefault(index)?.Any(child => c.QueueLinks[child].Field == "m_oConditions") == true);
        }
        return under;
    }
}
