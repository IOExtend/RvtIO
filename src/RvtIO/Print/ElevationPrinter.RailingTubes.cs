using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    private static IEnumerable<(GeoFace Face, bool FullProjection, RoundShaft? Shaft)> SectionFaces(RvtDocument document, Element element,
        GeometryData geometry, bool renderTubes, double[] horizontal, double[] vertical, double[] view, double[] origin,
        bool renderRoundShafts, double maxElevationTubeDiameter,
        List<(CollectedEdge Edge, int Owner, List<GeoFace> Patches)> elevationTubes,
        double? farDepth, bool patternOnCylinder = false)
    {
        var replaced = new HashSet<GeoFace>();
        if (renderRoundShafts && element.CategoryId == (int)BuiltInCategory.OST_StructuralFoundation
            && ProjectRoundFoundation(geometry, horizontal, vertical, view, origin, farDepth) is var (foundation, foundationShaft))
        {
            yield return (foundation, true, patternOnCylinder ? foundationShaft : null);
            yield break;
        }
        if (renderRoundShafts && element.CategoryId != (int)BuiltInCategory.OST_StructuralFoundation)
            foreach (var (shaft, facets, projection) in ProjectRoundShafts(document, geometry, horizontal, vertical, view, origin,
                element.CategoryId == (int)BuiltInCategory.OST_StructuralColumns, farDepth))
            {
                replaced.UnionWith(facets);
                yield return (shaft, true, projection);
            }
        if ((renderTubes || maxElevationTubeDiameter > 0) && element.SerializedBaseRailingSymbolId is int id
            && document.GetElement(id) is { NativeRecordClass: 492, Geometry: { } source }
            && geometry.Instances?.Where(instance => instance.SymbolId == id).Take(2).ToArray()
                is [{ Transform: { Length: 12 } transform }]
            && ElementBuilder.IsRigidPlacement(transform))
        {
            // Face handles are local to a GRep. Check the placed vertices as well as the source handle.
            var placed = geometry.Faces.Select(face => face.DisplayFace)
                .Where(face => !face.EarlierState && face.MeshMarker != 0 && face.OuterVertices is { Count: >= 3 })
                .ToLookup(face => (face.MeshMarker, Key(face.OuterVertices![0])));
            var cylinders = source.Faces.Where(face => face.SourceFace != 0 && face.CurvedSurface
                && face.AnalyticCylinderOrigin is { Length: 3 } && face.AnalyticCylinderAxis is { Length: 3 }
                && face.AnalyticCylinderRadius is > 0 and < double.PositiveInfinity && face.OuterVertices is { Count: >= 3 })
                .GroupBy(face => (face.GeometryNode, Centre: Key(face.AnalyticCylinderOrigin!),
                    Axis: Key(face.AnalyticCylinderAxis!), face.AnalyticCylinderRadius));
            foreach (var cylinder in cylinders)
            {
                // shortcut: two paired analytic sides of a straight rail segment.
                if (cylinder.Select(face => face.SourceFace).Distinct().Count() != 2
                    || !renderTubes && 2 * cylinder.Key.AnalyticCylinderRadius > maxElevationTubeDiameter) continue;
                var patches = new List<GeoFace>();
                foreach (var face in cylinder)
                {
                    var expected = face.OuterVertices!.Select(point => ElementBuilder.TransformGeometryPoint(point, transform)).ToArray();
                    var match = placed[(face.SourceFace, Key(expected[0]))].FirstOrDefault(candidate =>
                        candidate.OuterVertices!.Count == expected.Length
                        && candidate.OuterVertices.Zip(expected).All(pair => Key(pair.First) == Key(pair.Second)));
                    if (match == null) break;
                    patches.Add(match);
                }
                if (patches.Count != cylinder.Count()) continue;

                if (!renderTubes)
                {
                    var (x, y, z) = cylinder.Key.Axis;
                    double[] axis =
                    [
                        x * transform[0] + y * transform[1] + z * transform[2],
                        x * transform[3] + y * transform[4] + z * transform[5],
                        x * transform[6] + y * transform[7] + z * transform[8],
                    ];
                    if (Math.Abs(Project(axis, horizontal, 1)) <= 1e-9) continue;
                    var centre = cylinder.Key.Centre;
                    var placedCentre = ElementBuilder.TransformGeometryPoint([centre.X, centre.Y, centre.Z], transform);
                    var vertices = patches.SelectMany(patch => patch.OuterVertices!);
                    double axisLengthSquared = Project(axis, axis, 1);
                    double centreAlong = Project(placedCentre, axis, 1);
                    double from = (vertices.Min(point => Project(point, axis, 1)) - centreAlong) / axisLengthSquared;
                    double to = (vertices.Max(point => Project(point, axis, 1)) - centreAlong) / axisLengthSquared;
                    double startDepth = Project(placedCentre, view);
                    double forward = Project(axis, view);
                    double near = Project(origin, view, 1);
                    if (forward > 1e-9) from = Math.Max(from, (near - startDepth) / forward);
                    else if (forward < -1e-9) to = Math.Min(to, (near - startDepth) / forward);
                    else if (startDepth < near) continue;
                    if (!(to > from)) continue;
                    // A tube narrower than its print stroke inks once along the placed analytic axis.
                    double At(double t, double[] direction) => Project(placedCentre, direction) + t * Project(axis, direction);
                    double mid = At((from + to) / 2, view);
                    var edge = new CollectedEdge(At(from, horizontal), At(from, vertical), At(to, horizontal), At(to, vertical),
                        mid, mid, -1, -1, 0, 0, 0, 0, false, element.CategoryId ?? 0,
                        Math.Min(At(from, view), At(to, view)));
                    elevationTubes.Add((edge, element.Id, patches));
                    continue;
                }

                if (ProjectTube(patches) is { } tube)
                    yield return (tube, true, null);
            }
            if (renderTubes)
                foreach (var post in NestedRoundBalusterFaces(geometry))
                    if (!post.Any(face => face.EarlierState) && !replaced.Overlaps(post) && ProjectTube(post) is { } tube)
                        yield return (tube, true, null);
        }
        foreach (var original in geometry.Faces)
        {
            var face = original.DisplayFace;
            if (!replaced.Contains(original) && !replaced.Contains(face)) yield return (face, false, null);
        }

        GeoFace? ProjectTube(List<GeoFace> patches)
        {
            var points = patches.SelectMany(patch =>
                ClipBehind(patch.OuterVertices!.Select(point =>
                    point.Select(value => value * FeetToMillimetres).ToArray()).ToList(), origin, view));
            var hull = ProjectedRailHull(points, horizontal, vertical, view);
            if (hull.Count < 3) return null;
            replaced.UnionWith(patches);
            return new GeoFace
            {
                OuterVertices = hull.Select(point => point.Select(value => value / FeetToMillimetres).ToArray()).ToList(),
                Normal = view,
            };
        }

        static (double X, double Y, double Z) Key(double[] point) => (point[0], point[1], point[2]);
    }

    private static IEnumerable<List<GeoFace>> NestedRoundBalusterFaces(GeometryData geometry)
    {
        if (geometry.MeshNodes is not { Count: > 0 } nodes) yield break;
        // Nested baluster meshes retain their cylinder definitions in the family frame.
        var placed = geometry.Faces.Select(face => face.DisplayFace).Where(face => !face.PlaneSurface && face.MeshMarker != 0
            && face.OuterVertices is { Count: >= 3 }).ToLookup(face => face.GeometryNode);
        foreach (var node in nodes)
        {
            if (node.Placement is not { Length: 12 } placement || !ElementBuilder.IsRigidPlacement(placement)
                || Math.Abs(Math.Abs(placement[8]) - 1) >= 1e-9
                || node.Faces.Where(face => face.Cylinder is not null).ToArray() is not [var first, var second])
                continue;
            var a = first.Cylinder!;
            var b = second.Cylinder!;
            if (!a.Outer || !b.Outer || a.ConeHalfAngle != 0 || b.ConeHalfAngle != 0
                || !(a.Radius is > 0 and < double.PositiveInfinity) || !(Math.Abs(a.Radius - b.Radius) < 1e-9)
                || !(Math.Abs(Math.Abs(a.Axis[2]) - 1) < 1e-9) || !(Math.Abs(a.Axis[2] - b.Axis[2]) < 1e-9)
                || !a.Origin.Zip(b.Origin).All(pair => Math.Abs(pair.First - pair.Second) < 1e-9)
                || !a.Ref.Zip(b.Ref).All(pair => Math.Abs(pair.First - pair.Second) < 1e-9)
                || !(a.HeightHi > a.HeightLo)
                || !(Math.Abs(a.HeightLo - b.HeightLo) < 1e-9 && Math.Abs(a.HeightHi - b.HeightHi) < 1e-9)
                || !(Math.Abs(a.AngleHi - a.AngleLo - Math.PI) < 1e-9
                    && Math.Abs(b.AngleHi - b.AngleLo - Math.PI) < 1e-9
                    && Math.Abs(Math.Cos(a.AngleLo - b.AngleLo) + 1) < 1e-9))
                continue;

            var post = placed[node.Node].Where(face => face.MeshMarker == (uint)first.Marker
                || face.MeshMarker == (uint)second.Marker).ToList();
            if (post.Any(face => face.MeshMarker == (uint)first.Marker)
                && post.Any(face => face.MeshMarker == (uint)second.Marker))
                yield return post;
        }
    }

    private static (GeoFace Face, RoundShaft Shaft)? ProjectRoundFoundation(GeometryData geometry, double[] horizontal,
        double[] vertical, double[] view, double[] origin, double? farDepth)
    {
        if (Math.Abs(vertical[2] - 1) > 1e-9 || origin.Length != 3
            || geometry is not { BrepSolids: [{ IsClosed: true } solid], UnresolvedSymbol: false }
            || solid.FaceIndices.Count != geometry.Faces.Count) return null;
        var caps = geometry.Faces.Where(face => face is { PlaneSurface: true, CurvedSurface: false,
            OuterVertices.Count: >= 3 } && Math.Abs(Math.Abs(face.Normal[2]) - 1) < 1e-9)
            .OrderByDescending(face => face.OuterVertices![0][2]).ToArray();
        if (caps is not [var upper, var lower]) return null;
        // Caps verify the rims but do not contribute to the elevation silhouette.
        var sides = geometry.Faces.Except(caps).Select(face => face.DisplayFace).ToArray();
        if (sides.Any(face => face.EarlierState) || PlanPrinter.VerticalFoundationCylinder(upper, lower, sides) is not { } cylinder
            || sides.Select(face => face.RenderStyleId ?? face.NestedRenderStyleId).Distinct().ToArray()
                is not [> 0 and int material]) return null;
        double top = upper.OuterVertices![0][2], bottom = lower.OuterVertices![0][2];
        double radius = cylinder.Radius;
        var centre = cylinder.Origin;
        double depth = Project(centre, view);
        if (!(top > bottom) || depth - radius * FeetToMillimetres <= Project(origin, view, 1)
            || depth + radius * FeetToMillimetres > farDepth) return null;

        // A view-aligned drafting grid starts at the radial projection of the view origin.
        double centreX = Project(centre, horizontal);
        double angle = Math.Atan2(Project(origin, horizontal, 1) - centreX, depth - Project(origin, view, 1));
        double radiusMillimetres = radius * FeetToMillimetres;
        return (new GeoFace
        {
            OuterVertices = [Tangent(-radius, bottom), Tangent(radius, bottom), Tangent(radius, top), Tangent(-radius, top)],
            Normal = [-view[0], -view[1], -view[2]], PlaneSurface = true, RenderStyleId = material,
        }, new RoundShaft(centreX, radiusMillimetres, centreX + radiusMillimetres * angle));

        double[] Tangent(double offset, double height) =>
            [centre[0] + horizontal[0] * offset, centre[1] + horizontal[1] * offset, height];
    }

    private static IEnumerable<(GeoFace Shaft, GeoFace[] Facets, RoundShaft Projection)> ProjectRoundShafts(RvtDocument document,
        GeometryData geometry, double[] horizontal, double[] vertical, double[] view, double[] origin, bool column,
        double? farDepth)
    {
        if (Math.Abs(vertical[2] - 1) > 1e-9 || origin.Length != 3) yield break;
        double[] transform;
        GeometryData? symbol;
        if (geometry.Instances is [{ Transform: { Length: 12 } placement } instance])
            (transform, symbol) = (placement.ToArray(), document.GetElement(instance.SymbolId)?.Geometry);
        // A column that a join or a cut changed keeps its own solid in model space instead of placing its type.
        else if (column && geometry.Instances is not { Count: > 0 })
            (transform, symbol) = ([1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0], geometry);
        else yield break;
        if (!ElementBuilder.IsRigidPlacement(transform)
            || symbol is not { BrepSolids: { } solids } || geometry.Faces.Count != symbol.Faces.Count) yield break;
        // A family may model its post along any of its own axes: what counts is that the placed axis stands upright.
        bool Upright(double[] direction) => Math.Abs(Math.Abs(direction[0] * transform[6]
            + direction[1] * transform[7] + direction[2] * transform[8]) - 1) < 1e-9;

        foreach (var indices in ShaftFaceIndices())
        {
            var native = indices.Select(index => symbol.Faces[index]).ToArray();
            var facets = indices.Select(index => geometry.Faces[index]).ToArray();
            var sides = native.Where(face => face.AnalyticCylinderRadius > 0).ToArray();
            var placedSides = facets.Where((_, index) => native[index].AnalyticCylinderRadius > 0)
                .Select(face => face.DisplayFace).ToArray();
            if (sides.Length < 2 || column && (native.Length != sides.Length + 2
                || native.Except(sides).Any(face => !face.PlaneSurface || !Upright(face.Normal)))
                || placedSides.Any(face => face.EarlierState)
                || sides[0] is not { AnalyticCylinderOrigin: { Length: 3 } axisOrigin,
                    AnalyticCylinderRadius: > 0 and < double.PositiveInfinity and double radius }
                // The two halves of a cylinder come out of the file with parameters that differ in the last bits.
                || sides.Any(face => face.AnalyticCylinderAxis is not { Length: 3 } axis || !Upright(axis)
                    || Math.Abs(face.AnalyticCylinderRadius - radius) > 1e-9
                    || face.AnalyticCylinderOrigin is not { Length: 3 } centreline
                    || centreline.Zip(axisOrigin).Any(pair => Math.Abs(pair.First - pair.Second) > 1e-9))
                || (placedSides[0].RenderStyleId ?? placedSides[0].NestedRenderStyleId) is not (> 0 and int material)
                || placedSides.Any(face => (face.RenderStyleId ?? face.NestedRenderStyleId) != material)
                || !native.Zip(facets).All(pair => pair.First.OuterVertices is { Count: >= 3 } source
                    && pair.Second.OuterVertices is { } placed && source.Count == placed.Count
                    && source.Zip(placed).All(points => ElementBuilder.TransformGeometryPoint(points.First, transform).Zip(points.Second)
                        .All(coordinate => Math.Abs(coordinate.First - coordinate.Second) < 1e-6)))) continue;

            var centre = ElementBuilder.TransformGeometryPoint(axisOrigin, transform);
            if ((Project(centre, view, 1) - radius) * FeetToMillimetres <= Project(origin, view, 1)) continue;
            double bottom = placedSides.Min(face => face.OuterVertices!.Min(point => point[2]));
            double top = placedSides.Max(face => face.OuterVertices!.Max(point => point[2]));
            if (!(top > bottom)) continue;
            if (!column && (placedSides.Any(facet =>
                Math.Abs(facet.OuterVertices!.Min(p => p[2]) - bottom) > 1e-6
                || Math.Abs(facet.OuterVertices!.Max(p => p[2]) - top) > 1e-6)
                || !HasTangent(-1, bottom) || !HasTangent(1, bottom)
                || !HasTangent(-1, top) || !HasTangent(1, top))) continue;
            // A far plane in front of the axis leaves the chord it cuts from the circle, standing on that plane.
            double[] middle = centre;
            double halfWidth = radius;
            if (farDepth is double bound
                && Project(centre, view, 1) - bound / FeetToMillimetres is > 0 and double beyond && beyond < radius)
            {
                halfWidth = Math.Sqrt(radius * radius - beyond * beyond);
                // Just inside the plane, so that rounding cannot clip the whole outline away.
                double back = beyond + 1e-9;
                middle = [centre[0] - view[0] * back, centre[1] - view[1] * back, centre[2] - view[2] * back];
            }
            // shortcut: the silhouette uses tangent depth, replace it when cylindrical depth tests are supported.
            double[] Edge(double offset, double height) =>
                [middle[0] + horizontal[0] * offset, middle[1] + horizontal[1] * offset, height];
            double centerX = Project(centre, horizontal);
            double radiusMillimetres = radius * FeetToMillimetres;
            // A view-aligned drafting grid starts at the radial projection of the view origin.
            double angle = Math.Atan2(Project(origin, horizontal, 1) - centerX,
                Project(centre, view) - Project(origin, view, 1));
            var projection = new RoundShaft(centerX, radiusMillimetres, centerX + radiusMillimetres * angle);
            yield return (new GeoFace
            {
                OuterVertices = [Edge(-halfWidth, bottom), Edge(halfWidth, bottom), Edge(halfWidth, top),
                    Edge(-halfWidth, top)],
                Normal = [-view[0], -view[1], -view[2]], PlaneSurface = true, RenderStyleId = material,
            }, facets, projection);

            bool HasTangent(int side, double height)
            {
                // A trimmed cylinder can omit a tangent. Check that its actual rims span each tangent
                // at both ends before replacing the curved sides of a compound solid.
                double centreX = Project(centre, horizontal, 1), centreDepth = Project(centre, view, 1);
                foreach (var facet in placedSides)
                {
                    var vertices = facet.OuterVertices!;
                    for (int i = 0; i < vertices.Count; i++)
                    {
                        var a = vertices[i];
                        var b = vertices[(i + 1) % vertices.Count];
                        if (Math.Abs(a[2] - height) > 1e-6 || Math.Abs(b[2] - height) > 1e-6
                            || side * (Project(a, horizontal, 1) - centreX) <= 0
                            || side * (Project(b, horizontal, 1) - centreX) <= 0) continue;
                        double da = Project(a, view, 1) - centreDepth;
                        double db = Project(b, view, 1) - centreDepth;
                        if (Math.Min(da, db) <= 1e-6 && Math.Max(da, db) >= -1e-6) return true;
                    }
                }
                return false;
            }
        }

        IEnumerable<IReadOnlyList<int>> ShaftFaceIndices()
        {
            foreach (var solid in solids.Where(solid => solid.IsClosed))
            {
                if (solid.FaceIndices.Any(index => (uint)index >= symbol.Faces.Count)) continue;
                if (column)
                {
                    yield return solid.FaceIndices;
                    continue;
                }
                var cylinders = solid.FaceIndices.Where(index => symbol.Faces[index] is
                    { CurvedSurface: true, SourceFace: not 0, AnalyticCylinderRadius: > 0,
                        AnalyticCylinderOrigin: { Length: 3 }, InnerVertices: not { Count: > 0 }, InnerLoops: not { Count: > 0 } })
                    .GroupBy(index =>
                    {
                        var face = symbol.Faces[index];
                        var axis = face.AnalyticCylinderOrigin!;
                        return (face.GeometryNode, axis[0], axis[1], axis[2], face.AnalyticCylinderRadius);
                    });
                foreach (var cylinder in cylinders)
                    if (cylinder.Select(index => symbol.Faces[index].SourceFace).Distinct().Count() == 2)
                        yield return cylinder.ToArray();
            }
        }
    }

    private static List<double[]> ProjectedRailHull(IEnumerable<double[]> vertices, double[] horizontal,
        double[] vertical, double[] view)
    {
        var points = vertices.Select(point => (X: Dot(point, horizontal), Y: Dot(point, vertical), Point: point))
            .OrderBy(point => point.X).ThenBy(point => point.Y).ThenBy(point => Dot(point.Point, view))
            .DistinctBy(point => (point.X, point.Y)).ToArray();
        if (points.Length < 3) return [];
        var hull = new List<(double X, double Y, double[] Point)>();
        AddHalf(points, 0);
        hull.RemoveAt(hull.Count - 1);
        AddHalf(Enumerable.Reverse(points), hull.Count);
        hull.RemoveAt(hull.Count - 1);
        return hull.Select(point => point.Point).ToList();

        void AddHalf(IEnumerable<(double X, double Y, double[] Point)> sorted, int start)
        {
            foreach (var point in sorted)
            {
                while (hull.Count > start + 1)
                {
                    var a = hull[^2];
                    var b = hull[^1];
                    if ((b.X - a.X) * (point.Y - a.Y) > (b.Y - a.Y) * (point.X - a.X)) break;
                    hull.RemoveAt(hull.Count - 1);
                }
                hull.Add(point);
            }
        }

        static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
    }
}
