using RvtIO.Geometry;
using RvtIO.Model;

namespace RvtIO.Ifc;

/// <summary>
/// The standard-case wall of an arc location curve the way the current profile writes it: the local placement at the start of
/// the arc with X along the tangent there, the Axis as an IfcTrimmedCurve over an IfcCircle, trimmed to the origin and the end
/// point, and the Body as the extrusion of the loop of the lower end face of the body whose circular edges are sampled by the
/// profile sampler.
/// </summary>
public partial class IfcExporter
{
    /// <summary>The horizontal tangent at the radial projection of a model-space point (feet).
    /// Its sign is immaterial to a symmetric box or an extent.</summary>
    private static double[]? HorizontalArcTangentAtCurrent(LocationCurve? location, double xFeet, double yFeet)
    {
        if (location is not { CurveType: "Arc", ArcRadius: double radius, ArcCenter: { Length: 3 } centre,
                ArcXDirection: { Length: 3 } x, ArcYDirection: { Length: 3 } y }
            || !double.IsFinite(radius) || radius <= 0
            || !(Math.Abs(x[2]) <= 1e-9 && Math.Abs(y[2]) <= 1e-9)
            || !(Math.Abs(Math.Abs(x[0] * y[1] - x[1] * y[0]) - 1) <= 1e-9))
            return null;
        double dx = xFeet - centre[0], dy = yFeet - centre[1];
        double distanceSquared = dx * dx + dy * dy;
        return double.IsFinite(distanceSquared) && distanceSquared > 1e-18 ? CleanAxisDirectionCurrent(-dy, dx) : null;
    }

    private static bool TryResolveCurvedFallbackOpeningCurrent(Element insert, double[] bbox, Element wall,
        IReadOnlyDictionary<int, Element> elements, out HostedOpeningGeometry opening, out HostedOpeningGeometry legacyBox,
        out double profileOffsetFt, out double thicknessFt)
    {
        opening = legacyBox = default;
        profileOffsetFt = thicknessFt = 0;
        if (bbox.Length < 6) return false;
        // General host references can include neighbours. Only a serialized primary host
        // or a decoded cutout step on this wall authorizes a synthesized cut here.
        if (insert.SerializedHostId != wall.Id && wall.CuttingElementIds?.Contains(insert.Id) != true
            && wall.OwnWallCutoutInstanceIds?.Contains(insert.Id) != true)
            return false;
        var insertType = LinkedFamilyType(insert, elements);
        double width = GetStoredPositiveDimension(insert, insertType, -1001301, -1001305);
        double height = GetStoredPositiveDimension(insert, insertType, -1001300, -1001304);
        var dimensions = (width, height > 0 ? height : bbox[5] - bbox[2]);
        if (wall.Location is not { ArcCenter: { Length: 3 } centre }
            || !TryGetSerializedInsertionOrigin(insert, out double insertionX, out double insertionY)
            || HorizontalArcTangentAtCurrent(wall.Location, insertionX, insertionY) is not { } tangent
            // Without a stored width the box of the insert would give one, and it is too wide along a slanted tangent.
            || width <= 0
            || wall.Geometry?.BrepSolids is not [{ IsClosed: true }]
            || FirstSolidFacesCurrent(wall) is not { Count: 6 } faces
            || faces.Any(face => face.InnerVertices is { Count: > 0 })
            || WallExtrusion.FindAxisExtrusion(faces, [0, 0, 1], out _) is not
                { Loops: [var ring], Arcs: [var first, var second] } wallSection)
            return false;

        // Prove a gross concentric wall section. A cut or non-concentric body must keep the old routing.
        const double gapFt = 2 * FacetedShell.IfcGeometryPrecisionMetres / FeetToMetres;
        bool Concentric(Internal.Arc arc) => Math.Abs(arc.Centre[0] - centre[0]) < gapFt
            && Math.Abs(arc.Centre[1] - centre[1]) < gapFt
            && Math.Abs(arc.X[2]) <= 1e-9 && Math.Abs(arc.Y[2]) <= 1e-9;
        // A gross wall has no reveal return to remove. Matching an arbitrary length parameter
        // to the nominal width minus wall thickness does not establish a narrower cut.
        if (!Concentric(first) || !Concentric(second)
            || !TryResolveHostedOpeningBox(insert, bbox, wall, elements, default, out legacyBox,
                allowInferredClearWidth: false, decodedDimensions: dimensions)
            || !TryResolveHostedOpeningBox(insert, bbox, wall, elements, default, out opening, tangent,
                allowInferredClearWidth: false, decodedDimensions: dimensions))
            return false;

        var sampled = CurveLoopCurrent(ring, [0, 0, 1], outer: true, [first, second], out var corners, shift: 0);
        if (corners.Count != 4) return false;

        // Circle radii bound the analytic faces. The inner face of the emitted wall can
        // run even farther inward on a chord, so also clip both polygonal outlines to
        // the full tangent span, including intersections at the two cutter edges.
        var box = opening with { CentreXFt = insertionX, CentreYFt = insertionY };
        if (!TryGetCentredInsertSectionCurrent(insert, box, gapFt, out var insertSection)) return false;
        double bottom = Math.Max(wallSection.StartParameterFeet, Math.Max(box.BaseZFt, insertSection.Base));
        double top = Math.Min(wallSection.StartParameterFeet + wallSection.LengthFeet,
            Math.Min(box.BaseZFt + box.HeightFt, insertSection.Top));
        if (!(top - bottom > gapFt)) return false;
        double u = tangent[0], v = tangent[1], halfWidth = box.WidthFt / 2;
        double radius = (box.CentreXFt - centre[0]) * v - (box.CentreYFt - centre[1]) * u;
        double inner = Math.Min(first.Radius, second.Radius), outer = Math.Max(first.Radius, second.Radius);
        if (!(halfWidth < inner) || !(radius > 0) || !(outer > inner)) return false;
        double near = Math.Sqrt((inner - halfWidth) * (inner + halfWidth)) - radius, far = outer - radius;
        (double Along, double Radial) Local(double[] p)
        {
            double x = p[0] - box.CentreXFt, y = p[1] - box.CentreYFt;
            return (x * u + y * v, x * v - y * u);
        }

        // Require an interior overlap on the insertion ray before extending the profile.
        // Intersect the analytic annulus as well as the written outline: chord sagitta
        // alone can otherwise turn radial contact into an apparent overlap.
        double overlapNear = Math.Max(inner - radius, insertSection.Near);
        double overlapFar = Math.Min(outer - radius, insertSection.Far);
        if (!(overlapFar - overlapNear > gapFt)) return false;
        var crossings = new List<double>();
        var from = Local(sampled[^1]);
        foreach (var point in sampled)
        {
            var to = Local(point);
            if ((from.Along > 0) != (to.Along > 0))
                crossings.Add(from.Radial + (to.Radial - from.Radial) * (-from.Along / (to.Along - from.Along)));
            from = to;
        }
        crossings.Sort();
        bool hasRadialOverlap = false;
        for (int i = 1; i < crossings.Count; i += 2)
            hasRadialOverlap |= Math.Min(overlapFar, crossings[i]) - Math.Max(overlapNear, crossings[i - 1]) > gapFt;
        if (!hasRadialOverlap) return false;

        bool overlaps = false;
        void Include(double radial)
        {
            overlaps = true;
            near = Math.Min(near, radial);
            far = Math.Max(far, radial);
        }
        foreach (var loop in new[] { ring, sampled })
        {
            var previous = Local(loop[^1]);
            foreach (var p in loop)
            {
                var next = Local(p);
                if (Math.Abs(next.Along) <= halfWidth) Include(next.Radial);
                foreach (double side in new[] { -halfWidth, halfWidth })
                    if (Math.Min(previous.Along, next.Along) < side && side < Math.Max(previous.Along, next.Along))
                        Include(previous.Radial + (next.Radial - previous.Radial) * (side - previous.Along) / (next.Along - previous.Along));
                previous = next;
            }
        }
        // Reject a span that could cut the other side of the circle. Keep object placement
        // at the insert and move only the profile along local Y (which points inward).
        if (!overlaps || !(near + radius > gapFt) || !double.IsFinite(far)) return false;
        profileOffsetFt = -(near + far) / 2;
        thicknessFt = outer - inner;
        opening = box with { DepthFt = far - near + 2 * gapFt };
        return true;
    }

    // A full-width prism can corroborate the jambs at the stored insertion. The whole
    // insert's bounding box cannot: it can include independent trim or hardware.
    private static bool TryGetCentredInsertSectionCurrent(Element insert, HostedOpeningGeometry box, double gapFt,
        out (double Near, double Far, double Base, double Top) section)
    {
        section = default;
        if (insert.Geometry is not { BrepSolids: { } solids } geometry) return false;
        bool found = false;
        foreach (var solid in solids)
        {
            if (!solid.IsClosed || solid.FaceIndices.Count != 6
                || solid.FaceIndices.Any(i => (uint)i >= (uint)geometry.Faces.Count)
                || solid.FaceIndices.Distinct().Count() != 6)
                continue;
            var prism = new GeometryData
            {
                Faces = solid.FaceIndices.Select(i => geometry.Faces[i]).ToList(),
                BrepSolids = [new GeoBrepSolid { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] }],
            };
            if (!TryGetExactVerticalRectangularPrismPlan(prism, out var plan, out double z, out double height))
                continue;
            var along = plan.Select(p => (p[0] - box.CentreXFt) * box.AxisX + (p[1] - box.CentreYFt) * box.AxisY).ToArray();
            double halfWidth = box.WidthFt / 2;
            if (along.Count(a => Math.Abs(a + halfWidth) <= gapFt) != 2
                || along.Count(a => Math.Abs(a - halfWidth) <= gapFt) != 2)
                continue;
            var radial = plan.Select(p => (p[0] - box.CentreXFt) * box.AxisY - (p[1] - box.CentreYFt) * box.AxisX).ToArray();
            if (found) return false;
            found = true;
            section = (radial.Min(), radial.Max(), z, z + height);
        }
        return found;
    }

    /// <summary>Rewrites the arc wall of the finished writer. Returns false, leaving the writer as it was, when the wall is not the
    /// extrusion of a face whose circular edges are known or its arc is not horizontal.</summary>
    private static bool TryConvertArcStandardCaseWallCurrent(
        StepWriter w, Dictionary<int, int> indexById, GlobalsCurrent globals, string[] wall, int placementIndex, string[] placement, int frameIndex, int frameId,
        double[] oldOrigin, int axisCurveIndex, int solidIndex, List<int> detached, Element element)
    {
        var location = element.Location;
        if (location is not { CurveType: "Arc", ArcRadius: double radiusFeet, ArcCenter: { Length: 3 } centre,
                ArcXDirection: { Length: 3 } arcX, ArcYDirection: { Length: 3 } arcY }
            || !(location.ArcEndParameter != location.ArcStartParameter))
            return false;
        if (FirstSolidFacesCurrent(element) is not { Count: > 0 } solidFaces
            || WallExtrusion.FindAxisExtrusion(solidFaces, [0, 0, 1], out _) is not { Arcs: { Count: > 0 } } extrusion)
            return false;

        double[] normal = CrossCurrent(arcX, arcY);
        if (Math.Abs(Math.Abs(normal[2]) - 1) > 1e-9) return false;
        double t0 = location.ArcStartParameter, direction = Math.Sign(location.ArcEndParameter - t0);
        double[] tangent3 = [direction * (-Math.Sin(t0) * arcX[0] + Math.Cos(t0) * arcY[0]),
            direction * (-Math.Sin(t0) * arcX[1] + Math.Cos(t0) * arcY[1]), 0];
        double[] u = CleanAxisDirectionCurrent(tangent3[0], tangent3[1]);
        double[] origin = [location.StartPoint[0] * FeetToMetres, location.StartPoint[1] * FeetToMetres, oldOrigin[2]];

        double[] ToFrame(double[] point) =>
        [
            (point[0] * FeetToMetres - origin[0]) * u[0] + (point[1] * FeetToMetres - origin[1]) * u[1],
            -(point[0] * FeetToMetres - origin[0]) * u[1] + (point[1] * FeetToMetres - origin[1]) * u[0],
            point[2] * FeetToMetres - origin[2],
        ];
        double[] Rotate(double[] vector) => [vector[0] * u[0] + vector[1] * u[1], -vector[0] * u[1] + vector[1] * u[0], vector[2]];

        var rings = extrusion.Loops.Select(loop => loop.Select(ToFrame).ToList()).ToList();
        double area = 0;
        for (int i = 0; i < rings[0].Count; i++)
            area += CrossCurrent(rings[0][i], rings[0][(i + 1) % rings[0].Count])[2];
        if (!(Math.Abs(area) > 1e-12)) return false;
        double[] planeNormal = [0, 0, area > 0 ? 1 : -1];
        var frameArcs = extrusion.Arcs.Select(arc => arc.Transformed(ToFrame, Rotate, FeetToMetres)).ToList();
        var loops = new List<IReadOnlyList<double[]>>();
        List<double[]> outerCorners = [];
        for (int i = 0; i < rings.Count; i++)
        {
            loops.Add(CurveLoopCurrent(rings[i], planeNormal, outer: i == 0, frameArcs, out var corners, shift: 0));
            if (i == 0) outerCorners = corners;
        }
        // a ring whose circular edges could not all be told is left to the writer of the straight form
        if (outerCorners.Count >= rings[0].Count) return false;

        var centreLocal = ToFrame(centre);
        var referenceLocal = Rotate(arcX);
        int circlePlacement = w.Add("IFCAXIS2PLACEMENT3D",
            $"{StepWriter.Ref(globals.Point3D(centreLocal[0], centreLocal[1], 0))},{StepWriter.Ref(globals.Direction3D(0, 0, normal[2] > 0 ? 1 : -1))},"
            + StepWriter.Ref(globals.Direction3D(referenceLocal[0], referenceLocal[1], 0)));
        int circle = w.Add("IFCCIRCLE", $"{StepWriter.Ref(circlePlacement)},{StepWriter.Real(radiusFeet * FeetToMetres)}");
        var endLocal = ToFrame(location.EndPoint);
        int endPoint = globals.Point3D(endLocal[0], endLocal[1], 0);

        var solid = SplitStepArguments(w.EntityAt(solidIndex).Args);
        if (solid.Length != 4 || !TryEntityId(solid[0], out int profileId) || !TryEntityId(solid[1], out int positionId)
            || !TryEntityId(solid[2], out int solidDirectionId))
            return false;
        string[] nameParts = wall[2].Trim('\'').Split(':');
        var parts = WriteExtrusionProfileCurrent(w, globals, nameParts.Length >= 3 ? $"'{nameParts[1]}'" : "''", loops, planeNormal,
            [u[1], u[0], 0], extrusion: [0, 0, 1], originPoints: outerCorners);
        detached.AddRange(ReferencedIdsCurrent(w.EntityAt(frameIndex).Args));
        detached.Add(frameId);
        detached.AddRange(ReferencedIdsCurrent(w.EntityAt(axisCurveIndex).Args));
        foreach (int oldId in new[] { profileId, positionId })
            if (indexById.TryGetValue(oldId, out int oldIndex)) detached.AddRange(ReferencedIdsCurrent(w.EntityAt(oldIndex).Args));
        detached.AddRange([profileId, positionId, solidDirectionId]);

        int newFrame = globals.Axis3D(origin, [0, 0, 1], [u[0], u[1], 0]);
        w.ReplaceArgs(placementIndex, $"{placement[0]},{StepWriter.Ref(newFrame)}");
        w.ReplaceArgs(solidIndex, $"{StepWriter.Ref(parts.ProfileId)},{StepWriter.Ref(parts.PositionId)},{StepWriter.Ref(parts.DirectionId)},"
            + StepWriter.Real(extrusion.LengthFeet * FeetToMetres));
        w.ReplaceEntity(axisCurveIndex, "IFCTRIMMEDCURVE",
            $"{StepWriter.Ref(circle)},{StepWriter.List(StepWriter.Ref(globals.Origin3D()))},{StepWriter.List(StepWriter.Ref(endPoint))},.T.,.CARTESIAN.");
        return true;
    }
}
