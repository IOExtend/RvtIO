using RvtIO.Model;

namespace RvtIO.Ifc;

public partial class IfcExporter
{
    /// <summary>
    /// How far, as a share of the radius, the end of a seam sliver may sit inside the cylinder: the flat strip that the decode
    /// leaves between the two halves of a split cylinder ends a little inside the circle (a share of a percent on a steel pipe
    /// pile), while every other side vertex stays on it.
    /// </summary>
    private const double SeamRadialSlack = 0.01;

    /// <summary>
    /// Recovers an analytic circular extrusion from a closed solid whose cylinder faces are split or triangulated: every
    /// side face carries the same complete analytic cylinder provenance, every side vertex lies on that cylinder, and the
    /// remaining faces are planar caps at the two extreme axis positions that tile the whole end polygon. Side faces may be
    /// stacked in several segments along the axis. A prism without cylinder provenance never qualifies.
    /// </summary>
    private static bool TryGetTessellatedCircularExtrusion(
        GeometryData geometry, out CircularExtrusion extrusion)
    {
        extrusion = default;
        if (geometry.BrepSolids is not { Count: 1 } || !geometry.BrepSolids[0].IsClosed) return false;
        var faceIndices = geometry.BrepSolids[0].FaceIndices.Distinct().Order().ToList();
        if (faceIndices.Count != geometry.Faces.Count
            || faceIndices.Where((faceIndex, index) => faceIndex != index).Any())
            return false;

        static bool HasAnyProvenance(GeoFace face) =>
            face.AnalyticCylinderOrigin != null || face.AnalyticCylinderAxis != null
            || face.AnalyticCylinderReferenceDirection != null || face.AnalyticCylinderRadius != 0;
        static bool HasCompleteProvenance(GeoFace face) =>
            face.AnalyticCylinderOrigin is { Length: >= 3 } && face.AnalyticCylinderAxis is { Length: >= 3 }
            && face.AnalyticCylinderReferenceDirection is { Length: >= 3 }
            && double.IsFinite(face.AnalyticCylinderRadius) && face.AnalyticCylinderRadius > 0;
        if (geometry.Faces.Any(face => HasAnyProvenance(face) && !HasCompleteProvenance(face))) return false;
        var sides = geometry.Faces.Where(HasCompleteProvenance).ToList();
        var caps = geometry.Faces.Where(face => !HasAnyProvenance(face)).ToList();
        if (sides.Count < 3 || caps.Count < 2) return false;
        double toleranceFt = IfcDeclaredPrecisionMetres / FeetToMetres;

        static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        static double[] Sub(double[] a, double[] b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
        static double[] Cross(double[] a, double[] b) =>
            [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
        static double Norm(double[] a) => Math.Sqrt(Dot(a, a));
        static double[] Unit(double[] a)
        {
            double length = Norm(a);
            return [a[0] / length, a[1] / length, a[2] / length];
        }
        static double[] Head(double[] a) => [a[0], a[1], a[2]];

        // A face holds one polygon: no inner loops, and an alternative cycle only when it is the same ring of points.
        bool FaceIsSimpleRing(GeoFace face)
        {
            if (face.OuterVertices is not { Count: >= 3 } ring || face.InnerVertices is { Count: > 0 }
                || ring.Any(point => point.Length < 3 || point.Take(3).Any(value => !double.IsFinite(value))))
                return false;
            if (face.AlternativeOuterVertices is not { Count: > 0 } alternative) return true;
            bool Covers(List<double[]> from, List<double[]> to) => from.All(point =>
                to.Any(other => other.Length >= 3 && Norm(Sub(Head(point), Head(other))) <= toleranceFt));
            return alternative.Count == ring.Count && Covers(ring, alternative) && Covers(alternative, ring);
        }
        if (geometry.Faces.Any(face => !FaceIsSimpleRing(face))) return false;

        var source = sides[0];
        double[] origin = Head(source.AnalyticCylinderOrigin!);
        double[] sourceAxis = Head(source.AnalyticCylinderAxis!);
        double[] sourceRef = Head(source.AnalyticCylinderReferenceDirection!);
        double radiusFt = source.AnalyticCylinderRadius;
        if (origin.Any(value => !double.IsFinite(value)) || sourceAxis.Any(value => !double.IsFinite(value))
            || sourceRef.Any(value => !double.IsFinite(value))
            || Norm(sourceAxis) <= 1e-12 || Norm(sourceRef) <= 1e-12)
            return false;
        double[] axis = Unit(sourceAxis);
        double[] profileX = Unit(sourceRef);
        if (Math.Abs(Dot(axis, profileX)) > 1e-10) return false;
        foreach (var side in sides)
        {
            double[] sideOrigin = Head(side.AnalyticCylinderOrigin!);
            double[] sideAxis = Head(side.AnalyticCylinderAxis!);
            if (sideOrigin.Any(value => !double.IsFinite(value)) || sideAxis.Any(value => !double.IsFinite(value))
                || Norm(sideAxis) <= 1e-12
                || Norm(Sub(Unit(sideAxis), axis)) > 1e-9
                || Math.Abs(side.AnalyticCylinderRadius - radiusFt) > toleranceFt
                || Norm(Cross(Sub(sideOrigin, origin), axis)) > toleranceFt)
                return false;
        }

        double Axial(double[] point) => Dot(Sub(Head(point), origin), axis);
        double Radial(double[] point)
        {
            double[] offset = Sub(Head(point), origin);
            double along = Dot(offset, axis);
            return Norm([offset[0] - along * axis[0], offset[1] - along * axis[1], offset[2] - along * axis[2]]);
        }
        // A vertex off the cylinder is tolerated only at a seam sliver (checked below), and then only slightly.
        var offCylinder = sides.SelectMany(face => face.OuterVertices!)
            .Where(point => Math.Abs(Radial(point) - radiusFt) > toleranceFt).ToList();
        if (offCylinder.Any(point => Math.Abs(Radial(point) - radiusFt) > SeamRadialSlack * radiusFt))
            return false;
        var allPositions = geometry.Faces.SelectMany(face => face.OuterVertices!).Select(Axial).ToList();
        double low = allPositions.Min(), high = allPositions.Max();
        double lengthFt = high - low;
        if (!double.IsFinite(lengthFt) || lengthFt <= toleranceFt) return false;

        // The caps: planar, perpendicular to the axis, at one of the two extreme positions, inside the circle.
        var capEnd = new int[caps.Count];
        for (int index = 0; index < caps.Count; index++)
        {
            var ring = caps[index].OuterVertices!;
            var positions = ring.Select(Axial).ToList();
            bool atLow = positions.All(value => Math.Abs(value - low) <= toleranceFt);
            bool atHigh = positions.All(value => Math.Abs(value - high) <= toleranceFt);
            if (!atLow && !atHigh) return false;
            if (ring.Any(point => Radial(point) > radiusFt + toleranceFt)) return false;
            capEnd[index] = atLow ? 0 : 1;
        }
        if (!capEnd.Contains(0) || !capEnd.Contains(1)) return false;

        // The side faces: their vertices at one end are the ring of that end, and the same ring bounds the other end.
        double[] endPositions = [low, high];
        var rings = new List<double[]>[2];
        for (int end = 0; end < 2; end++)
        {
            var ringPoints = new List<double[]>();
            foreach (var point in sides.SelectMany(face => face.OuterVertices!))
            {
                if (Math.Abs(Axial(point) - endPositions[end]) > toleranceFt) continue;
                if (!ringPoints.Any(other => Norm(Sub(Head(point), Head(other))) <= toleranceFt))
                    ringPoints.Add(Head(point));
            }
            if (ringPoints.Count < 3) return false;
            double Angle(double[] point)
            {
                double[] offset = Sub(point, origin);
                return Math.Atan2(Dot(offset, Cross(axis, profileX)), Dot(offset, profileX));
            }
            ringPoints.Sort((first, second) => Angle(first).CompareTo(Angle(second)));
            // A ring that leaves a gap of half a turn or more does not enclose the axis: a partial surface.
            for (int index = 0; index < ringPoints.Count; index++)
            {
                double gap = Angle(ringPoints[(index + 1) % ringPoints.Count]) - Angle(ringPoints[index]);
                if (gap <= 0) gap += 2 * Math.PI;
                if (gap >= Math.PI - 1e-9) return false;
            }
            rings[end] = ringPoints;
        }
        if (rings[0].Count != rings[1].Count) return false;

        double PolygonArea(IReadOnlyList<double[]> ring)
        {
            double[] sum = [0, 0, 0];
            for (int index = 0; index < ring.Count; index++)
            {
                double[] cross = Cross(Sub(Head(ring[index]), origin), Sub(Head(ring[(index + 1) % ring.Count]), origin));
                sum[0] += cross[0]; sum[1] += cross[1]; sum[2] += cross[2];
            }
            return Norm(sum) / 2;
        }
        double Perimeter(IReadOnlyList<double[]> ring) => Enumerable.Range(0, ring.Count)
            .Sum(index => Norm(Sub(Head(ring[index]), Head(ring[(index + 1) % ring.Count]))));

        // The caps of an end tile its whole polygon, without overlap or gap, and the sides tile the whole lateral surface.
        for (int end = 0; end < 2; end++)
        {
            double ringArea = PolygonArea(rings[end]);
            double capArea = caps.Where((_, index) => capEnd[index] == end).Sum(face => PolygonArea(face.OuterVertices!));
            if (ringArea <= 0 || Math.Abs(capArea - ringArea) > 1e-6 * ringArea + 1e-12) return false;
        }
        // A ring edge that no side face spans is a seam sliver the decode left out (a cylinder split in two halves leaves a
        // narrow strip at each seam). Such a strip is accepted only when it is much narrower than the faces that are there:
        // the strip is part of the same cylinder, so the circle still describes the body.
        var ringChords = Enumerable.Range(0, rings[0].Count)
            .Select(index => (From: rings[0][index], To: rings[0][(index + 1) % rings[0].Count])).ToList();
        bool Spans((double[] From, double[] To) chord) => sides.Any(face =>
            face.OuterVertices!.Any(point => Norm(Sub(Head(point), chord.From)) <= toleranceFt
                && Math.Abs(Axial(point) - Axial(chord.From)) <= toleranceFt)
            && face.OuterVertices!.Any(point => Norm(Sub(Head(point), chord.To)) <= toleranceFt
                && Math.Abs(Axial(point) - Axial(chord.To)) <= toleranceFt));
        double ChordLength((double[] From, double[] To) chord) => Norm(Sub(chord.From, chord.To));
        double sideArea = sides.Sum(face => PolygonArea(face.OuterVertices!));
        bool tilesWholeSurface = Math.Abs(sideArea - Perimeter(rings[0]) * lengthFt)
            <= 1e-6 * Perimeter(rings[0]) * lengthFt + 1e-12;
        var missingChords = tilesWholeSurface ? [] : ringChords.Where(chord => !Spans(chord)).ToList();
        var missingLengths = missingChords.Select(ChordLength).ToList();
        if (missingChords.Count > 0)
        {
            var presentLengths = ringChords.Where(Spans).Select(ChordLength).Order().ToList();
            if (presentLengths.Count < 3 || missingLengths.Any(length => length > presentLengths[presentLengths.Count / 2] / 4))
                return false;
        }
        var seamEnds = missingChords.SelectMany(chord => new[] { chord.From, chord.To }).ToList();
        double[] Across(double[] point)
        {
            double[] offset = Sub(Head(point), origin);
            double along = Dot(offset, axis);
            return [offset[0] - along * axis[0], offset[1] - along * axis[1], offset[2] - along * axis[2]];
        }
        if (offCylinder.Any(point => !seamEnds.Any(end => Norm(Sub(Across(point), Across(end))) <= toleranceFt)))
            return false;
        double lateral = (Perimeter(rings[0]) - missingLengths.Sum()) * lengthFt;
        if (Math.Abs(Perimeter(rings[0]) - Perimeter(rings[1])) > 1e-6 * Perimeter(rings[0])
            || Math.Abs(sideArea - lateral) > 1e-6 * lateral + 1e-12)
            return false;

        extrusion = new CircularExtrusion(
            [origin[0] + low * axis[0], origin[1] + low * axis[1], origin[2] + low * axis[2]],
            axis, profileX, radiusFt, lengthFt);
        return true;
    }
}
