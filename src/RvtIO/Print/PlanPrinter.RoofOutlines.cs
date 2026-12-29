using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    /// <summary>An arc of a roof outline in millimetres, counterclockwise in degrees.</summary>
    internal sealed record OutlineArc(double X, double Y, double Radius, double From, double To);

    /// <summary>The boundary of a footprint roof seen from above in millimetres: its straight sketch lines and its arcs.</summary>
    internal sealed record RoofOutline(List<(double X1, double Y1, double X2, double Y2)> Lines, List<OutlineArc> Arcs);

    /// <summary>Grows the extent of a plan by the outlines it draws; an arc by points every 15 degrees along it.</summary>
    private static void GrowOverheadRoofOutlineBounds(List<RoofOutline>? outlines, Action<double, double> grow)
    {
        foreach (var outline in outlines ?? [])
        {
            foreach (var line in outline.Lines)
            {
                grow(line.X1, line.Y1);
                grow(line.X2, line.Y2);
            }
            foreach (var arc in outline.Arcs)
            {
                int steps = Math.Max(1, (int)Math.Ceiling((arc.To - arc.From) / 15));
                for (int step = 0; step <= steps; step++)
                {
                    double angle = (arc.From + (arc.To - arc.From) * step / steps) * Math.PI / 180;
                    grow(arc.X + arc.Radius * Math.Cos(angle), arc.Y + arc.Radius * Math.Sin(angle));
                }
            }
        }
    }

    /// <summary>Whether the curves close into loops, as the sketch of a footprint does: there is at least one, and each
    /// end of each meets exactly one other end. A sketch with a line that is not read does not.</summary>
    private static bool ClosesIntoLoops(List<LocationCurve> curves)
    {
        // The distance within which Revit takes two points for one.
        const double vertexTolerance = 0.0005233832795;
        if (curves.Count == 0 || curves.Any(curve => curve.StartPoint is not { Length: 3 } || curve.EndPoint is not { Length: 3 }))
            return false;
        var ends = curves.SelectMany(curve => new[] { curve.StartPoint, curve.EndPoint }).ToList();
        return ends.All(end => ends.Count(other => Math.Abs(other[0] - end[0]) <= vertexTolerance
            && Math.Abs(other[1] - end[1]) <= vertexTolerance && Math.Abs(other[2] - end[2]) <= vertexTolerance) == 2);
    }

    /// <summary>
    /// The footprint roofs that a floor plan draws with the overhead line style although they stand wholly above its view
    /// range: the roofs of a basic roof type whose sketch has a slope arrow, closed loops and no line that defines the slope. A sketch
    /// line of such a roof keeps the flags of the slope (<c>SlopeOffsetCurveData</c>) clear; the slope arrow is the line
    /// with the data of a <c>SlopeCurveData</c>. A roof with a line that defines the slope, and a roof of the curtain
    /// (sloped glazing) type, draw nothing there.
    /// </summary>
    private static List<RoofOutline> CollectOverheadRoofOutlines(RvtDocument document, double viewTop, Func<Element, bool> isHidden)
    {
        var outlines = new List<RoofOutline>();
        if (!double.IsFinite(viewTop)) return outlines;
        string sketchKey = TfClassNames.Key("ProfileRoof", "m_sketchId");
        string dataKey = TfClassNames.Key("CurveElem", "m_data");
        string definingKey = TfClassNames.Key("SlopeOffsetCurveData", "m_definingCurve");
        string heightKey = TfClassNames.Key("SlopeOffsetCurveData", "m_definesHeight");
        int boundaryData = TfClassNames.IdOf("ProfileRoofCurveData"), arrowData = TfClassNames.IdOf("SlopeCurveData");
        foreach (var roof in document.Elements)
        {
            if (roof is not { CategoryId: (int)BuiltInCategory.OST_Roofs, RootClassName: "ProfileRoof", IsDiscovered: false,
                    BoundingBox: { Length: 6 } box, NativeListFields: { } roofFields }
                || !(box[2] >= viewTop) || isHidden(roof)
                || !roofFields.TryGetValue(sketchKey, out int sketchId)
                || document.GetElement(roof.TypeId) is not { RootClassName: "RoofAttributes" }
                || document.GetElement(sketchId)?.References is not { } references) continue;

            bool arrow = false, rejected = false;
            var curves = new List<LocationCurve>();
            foreach (int reference in references.Distinct())
            {
                if (document.GetElement(reference) is not { RootClassName: "CurveElem" } line) continue;
                // A line of the sketch whose data is not read could be one that defines the slope.
                if (line.NativeListFields?.TryGetValue(dataKey, out int data) != true
                    || data != arrowData && data != boundaryData)
                {
                    rejected = true;
                    break;
                }
                if (data == arrowData)
                {
                    arrow = true;
                    continue;
                }
                // A flag that is missing is not a flag that is clear. The whole arc of a line is its model arc.
                var fields = line.NativeListFields!.Value;
                if (!fields.TryGetValue(definingKey, out int defining) || !fields.TryGetValue(heightKey, out int height)
                    || defining != 0 || height != 0 || (line.NativeModelArc ?? line.Location) is not { } curve)
                {
                    rejected = true;
                    break;
                }
                curves.Add(curve);
            }
            if (!arrow || rejected || !ClosesIntoLoops(curves)) continue;

            var lines = new List<(double X1, double Y1, double X2, double Y2)>();
            var arcs = new List<OutlineArc>();
            bool complete = true;
            foreach (var curve in curves)
            {
                if (curve.CurveType == "Line" && curve.StartPoint.All(double.IsFinite) && curve.EndPoint.All(double.IsFinite))
                {
                    var (x1, y1) = InPlan(curve.StartPoint);
                    var (x2, y2) = InPlan(curve.EndPoint);
                    lines.Add((x1, y1, x2, y2));
                }
                else if (curve is { CurveType: "Arc", ArcCenter.Length: 3, ArcRadius: > 0 and double radius,
                    ArcXDirection.Length: 3, ArcYDirection.Length: 3 } arc
                    && arc.ArcCenter.All(double.IsFinite) && double.IsFinite(radius))
                {
                    var (x, y) = InPlan(arc.ArcCenter);
                    double angle = Math.Atan2(arc.ArcXDirection[1], arc.ArcXDirection[0]);
                    double sign = Math.Sign(arc.ArcXDirection[0] * arc.ArcYDirection[1] - arc.ArcXDirection[1] * arc.ArcYDirection[0]);
                    if (sign == 0) { complete = false; break; }
                    double from = (angle + sign * arc.ArcStartParameter) * 180 / Math.PI;
                    double to = arc.ArcStartParameter == 0 && arc.ArcEndParameter == 0
                        ? from + 360 : (angle + sign * arc.ArcEndParameter) * 180 / Math.PI;
                    if (from > to) (from, to) = (to, from);
                    arcs.Add(new OutlineArc(x, y, radius * FeetToMillimetres, from, to));
                }
                else
                {
                    complete = false;
                    break;
                }
            }
            if (complete) outlines.Add(new RoofOutline(lines, arcs));
        }
        return outlines;
    }

    /// <summary>Draws the roof outlines in the overhead line style: its pen, colour and pattern, fitted to each line and
    /// arc so that it starts and ends with a dash.</summary>
    private static void DrawOverheadRoofOutlines(PdfPage page, RvtDocument document, List<RoofOutline> outlines, double scale,
        Func<double, double> toX, Func<double, double> toY, (double X0, double Y0, double X1, double Y1)? clip)
    {
        const int category = (int)BuiltInCategory.OST_OverheadLines;
        const double pointsPerMillimetre = 72 / 25.4;
        if (outlines.Count == 0 || document.RawData.PenWidthTable is not { } table
            || !PenWidths.TryGetStyle(document, category, false, out int pen, out int rgb)
            || !PenWidths.TryPenWidth(table, pen, (int)Math.Round(scale), out double width)) return;
        var color = new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d);
        double[] dashes = LinePatterns.TryGetDashes(document, category, out var pattern) ? pattern : [];

        if (clip is { } box)
            page.BeginClip(toX(box.X0), toY(box.Y0), toX(box.X1) - toX(box.X0), toY(box.Y1) - toY(box.Y0));
        foreach (var outline in outlines)
        {
            foreach (var (ax, ay, bx, by) in outline.Lines)
            {
                double x1 = toX(ax), y1 = toY(ay), x2 = toX(bx), y2 = toY(by);
                Dash(double.Hypot(x2 - x1, y2 - y1));
                page.DrawLine(x1, y1, x2, y2, width, color);
            }
            foreach (var arc in outline.Arcs)
            {
                double radius = arc.Radius / scale;
                Dash(radius * (arc.To - arc.From) * Math.PI / 180);
                page.DrawArc(toX(arc.X), toY(arc.Y), radius, arc.From, arc.To, width, color);
            }
        }
        if (dashes.Length > 0) page.ResetDash();
        if (clip != null) page.EndClip();

        void Dash(double lengthMillimetres)
        {
            if (dashes.Length > 0)
                page.SetDashPoints(LinePatterns.FitEndpointDashes(lengthMillimetres * pointsPerMillimetre - 1e-6, dashes));
        }
    }
}
