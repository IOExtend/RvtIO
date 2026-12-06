using RvtIO.Model;

namespace RvtIO.Ifc;

public partial class IfcExporter
{
    /// <summary>
    /// Recovers a hollow circular extrusion (a round tube) from a closed solid: its side faces carry the complete analytic
    /// cylinder provenance of two coaxial cylinders (an outer and an inner radius), every side vertex lies on its
    /// cylinder, and the only other faces are the two annular end caps, one at each extreme axis position, each bounded by the
    /// ring of the outer cylinder with exactly one inner loop that is the ring of the inner cylinder. The cylinders' faces
    /// tile their whole lateral surfaces. A tube without cylinder provenance never qualifies.
    /// </summary>
    private static bool TryGetTessellatedHollowCircularExtrusion(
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
        if (sides.Count < 6 || caps.Count != 2) return false;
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
        static bool Finite(IEnumerable<double[]> points) =>
            points.All(point => point.Length >= 3 && point.Take(3).All(double.IsFinite));

        // Each cap is one annulus: an outer ring and exactly one inner loop, with no other cycle.
        foreach (var cap in caps)
            if (cap.OuterVertices is not { Count: >= 3 } outer || !Finite(outer)
                || cap.InnerVertices is not { Count: 1 } inner || inner[0].Count < 3 || !Finite(inner[0])
                || cap.AlternativeOuterVertices is { Count: > 0 } alternative
                    && (alternative.Count != outer.Count || !Finite(alternative)
                        || !outer.All(point => alternative.Any(other => Norm(Sub(Head(point), Head(other))) <= toleranceFt))))
                return false;
        if (sides.Any(face => face.OuterVertices is not { Count: >= 3 } ring || !Finite(ring)
                || face.InnerVertices is { Count: > 0 }))
            return false;

        var radii = sides.Select(face => face.AnalyticCylinderRadius).Distinct().Order().ToList();
        var distinctRadii = new List<double>();
        foreach (double radius in radii)
            if (distinctRadii.Count == 0 || radius - distinctRadii[^1] > toleranceFt) distinctRadii.Add(radius);
        if (distinctRadii.Count != 2) return false;
        double innerRadiusFt = distinctRadii[0], outerRadiusFt = distinctRadii[1];

        var source = sides.First(face => Math.Abs(face.AnalyticCylinderRadius - outerRadiusFt) <= toleranceFt);
        double[] origin = Head(source.AnalyticCylinderOrigin!);
        double[] sourceAxis = Head(source.AnalyticCylinderAxis!);
        double[] sourceRef = Head(source.AnalyticCylinderReferenceDirection!);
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
                // the inner cylinder's surface may be oriented the other way: its axis then runs the other way
                || Norm(Cross(Unit(sideAxis), axis)) > 1e-9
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
        bool OnOuter(GeoFace face) => Math.Abs(face.AnalyticCylinderRadius - outerRadiusFt) <= toleranceFt;
        if (sides.Any(face => face.OuterVertices!.Any(point =>
                Math.Abs(Radial(point) - (OnOuter(face) ? outerRadiusFt : innerRadiusFt)) > toleranceFt)))
            return false;
        var allPositions = geometry.Faces.SelectMany(face => face.OuterVertices!).Select(Axial).ToList();
        double low = allPositions.Min(), high = allPositions.Max();
        double lengthFt = high - low;
        if (!double.IsFinite(lengthFt) || lengthFt <= toleranceFt) return false;

        // One annular cap at each end.
        var capAtEnd = new GeoFace?[2];
        foreach (var cap in caps)
        {
            var points = cap.OuterVertices!.Concat(cap.InnerVertices![0]).ToList();
            bool atLow = points.All(point => Math.Abs(Axial(point) - low) <= toleranceFt);
            bool atHigh = points.All(point => Math.Abs(Axial(point) - high) <= toleranceFt);
            if (atLow == atHigh || capAtEnd[atLow ? 0 : 1] != null) return false;
            capAtEnd[atLow ? 0 : 1] = cap;
        }

        double[] endPositions = [low, high];
        double Angle(double[] point)
        {
            double[] offset = Sub(point, origin);
            return Math.Atan2(Dot(offset, Cross(axis, profileX)), Dot(offset, profileX));
        }
        List<double[]>? Ring(bool outerCylinder, int end)
        {
            var ringPoints = new List<double[]>();
            foreach (var point in sides.Where(face => OnOuter(face) == outerCylinder).SelectMany(face => face.OuterVertices!))
            {
                if (Math.Abs(Axial(point) - endPositions[end]) > toleranceFt) continue;
                if (!ringPoints.Any(other => Norm(Sub(Head(point), Head(other))) <= toleranceFt))
                    ringPoints.Add(Head(point));
            }
            if (ringPoints.Count < 3) return null;
            ringPoints.Sort((first, second) => Angle(first).CompareTo(Angle(second)));
            // A ring that leaves a gap of half a turn or more does not enclose the axis: a partial surface.
            for (int index = 0; index < ringPoints.Count; index++)
            {
                double gap = Angle(ringPoints[(index + 1) % ringPoints.Count]) - Angle(ringPoints[index]);
                if (gap <= 0) gap += 2 * Math.PI;
                if (gap >= Math.PI - 1e-9) return null;
            }
            return ringPoints;
        }
        bool SamePoints(IReadOnlyList<double[]> first, IReadOnlyList<double[]> second) =>
            first.Count == second.Count
            && first.All(point => second.Any(other => Norm(Sub(Head(point), Head(other))) <= toleranceFt));
        double Perimeter(IReadOnlyList<double[]> ring) => Enumerable.Range(0, ring.Count)
            .Sum(index => Norm(Sub(Head(ring[index]), Head(ring[(index + 1) % ring.Count]))));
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

        foreach (bool outerCylinder in new[] { true, false })
        {
            var ends = new[] { Ring(outerCylinder, 0), Ring(outerCylinder, 1) };
            if (ends[0] == null || ends[1] == null || ends[0]!.Count != ends[1]!.Count) return false;
            for (int end = 0; end < 2; end++)
            {
                var capRing = outerCylinder ? capAtEnd[end]!.OuterVertices! : capAtEnd[end]!.InnerVertices![0];
                if (!SamePoints(ends[end]!, capRing)) return false;
            }
            double perimeter = Perimeter(ends[0]!), lateral = perimeter * lengthFt;
            double sideArea = sides.Where(face => OnOuter(face) == outerCylinder)
                .Sum(face => PolygonArea(face.OuterVertices!));
            if (Math.Abs(perimeter - Perimeter(ends[1]!)) > 1e-6 * perimeter
                || Math.Abs(sideArea - lateral) > 1e-6 * lateral + 1e-12)
                return false;
        }

        extrusion = new CircularExtrusion(
            [origin[0] + low * axis[0], origin[1] + low * axis[1], origin[2] + low * axis[2]],
            axis, profileX, outerRadiusFt, lengthFt, innerRadiusFt);
        return true;
    }
}
