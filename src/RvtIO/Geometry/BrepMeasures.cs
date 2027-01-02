using RvtIO.Model;

namespace RvtIO.Geometry;

/// <summary>Measures decoded Revit faces, shells and solid nodes.</summary>
internal static class BrepMeasures
{
    private const double FeetToMetres = 0.3048;
    internal const double SquareFeetToSquareMetres = FeetToMetres * FeetToMetres;
    internal const double CubicFeetToCubicMetres = FeetToMetres * FeetToMetres * FeetToMetres;

    /// <summary>One decoded shell: its faces, its volume (the divergence theorem over its planar faces) and the sum of
    /// its face areas (holes subtracted), in feet. Complete analytic nodes use source surface integrals.</summary>
    internal sealed record ShellInfo(IReadOnlyList<GeoFace> Faces, bool Closed, double Volume, double Area)
    {
        public bool SourceMeasured { get; init; }
    }

    /// <summary>The prism a shell is, in feet: Depth is the distance of the two end faces, ProfileArea the net area of an
    /// end face, OuterPerimeter the length of its outer loop and ExtentX/ExtentY the world extents of the loop that is measured
    /// (they describe the profile only for a vertical prism): the first loop of the lower end face as the Face serializes its loops,
    /// which is a hole when the Face lists one first.</summary>
    internal readonly record struct ShellPrism(
        double Depth, double ProfileArea, double OuterPerimeter, double ExtentX, double ExtentY, bool Vertical,
        double InnerPerimeter = 0);

    /// <summary>The total surface area (feet squared) of the solids of a geometry: the sum over its shells, the holes of the faces
    /// subtracted.</summary>
    internal static double SurfaceAreaCurrent(GeometryData? geometry) => ShellFaces(geometry).Sum(shell =>
        (shell.Closed ? SourceMeasures(geometry!, shell.Faces)?.Area : null) ??
        shell.Faces.GroupBy(face => (face.GeometryNode, Marker: face.SourceFace != 0 ? face.SourceFace : face.MeshMarker))
            .Sum(group => group.Key.Marker != 0 && group.First().QuadratureArea is { } exact
                ? exact : group.Sum(face => NetFaceArea(face) ?? 0)));

    private static (double X, double Y, double Z) RingNormal(IReadOnlyList<double[]> ring)
    {
        double nx = 0, ny = 0, nz = 0;
        for (int i = 0; i < ring.Count; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Count];
            nx += (a[1] - b[1]) * (a[2] + b[2]);
            ny += (a[2] - b[2]) * (a[0] + b[0]);
            nz += (a[0] - b[0]) * (a[1] + b[1]);
        }
        return (nx, ny, nz);
    }

    /// <summary>Area of the polygon of a (planar) ring.</summary>
    internal static double RingArea(IReadOnlyList<double[]> ring)
    {
        if (ring.Count < 3) return 0;
        var n = RingNormal(ring);
        return 0.5 * Math.Sqrt(n.X * n.X + n.Y * n.Y + n.Z * n.Z);
    }

    internal static double RingPerimeter(IReadOnlyList<double[]> ring)
    {
        double length = 0;
        for (int i = 0; i < ring.Count; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Count];
            length += Math.Sqrt((b[0] - a[0]) * (b[0] - a[0]) + (b[1] - a[1]) * (b[1] - a[1]) + (b[2] - a[2]) * (b[2] - a[2]));
        }
        return length;
    }

    private readonly record struct BoundaryPoint(double X, double Y, double Z);

    private const double PointTolerance = 1e-9; // Feet.

    // Coplanar faces wound in the same direction share oppositely directed seams. Measure only the single outside loop;
    // a second loop can be a hole even when no individual face has inner rings.
    internal static double? PlanBoundaryLength(IReadOnlyList<(List<double[]> Ring, bool Reverse)> faces)
    {
        var next = UnpairedSeams(faces);
        if (next is null || next.Count < 3) return null;

        var start = next.First().Key;
        var current = start;
        double length = 0;
        while (next.Remove(current, out var end))
        {
            length += double.Hypot(end.X - current.X, end.Y - current.Y);
            current = end;
        }
        return current == start && next.Count == 0 && double.IsFinite(length) ? length : null;
    }

    /// <summary>Whether the faces of one plane bound an opening. Their shared seams are cancelled and the boundary that is left
    /// must be loops that all turn the same way about <paramref name="normal"/>: separate pieces of one side do, while a hole
    /// turns the other way. A vertex that starts two edges, or a seam that repeats, is not proved to be pieces, so it counts as
    /// an opening.</summary>
    internal static bool BoundsOpening(IReadOnlyList<(List<double[]> Ring, bool Reverse)> faces, double[] normal)
    {
        var next = UnpairedSeams(faces);
        if (next is null) return true;
        var turns = new List<double>();
        // Dictionary.First() passes every removed entry again, so the loops are started from a copy of the points.
        foreach (var start in next.Keys.ToList().Where(next.ContainsKey))
        {
            var current = start;
            double turn = 0;
            do
            {
                if (!next.Remove(current, out var end)) return true;
                // Measured from the first point of the loop: far from the origin, products of the coordinates themselves
                // round away the area of a small loop.
                double x = current.X - start.X, y = current.Y - start.Y, z = current.Z - start.Z;
                double endX = end.X - start.X, endY = end.Y - start.Y, endZ = end.Z - start.Z;
                turn += (y * endZ - z * endY) * normal[0] + (z * endX - x * endZ) * normal[1] + (x * endY - y * endX) * normal[2];
                current = end;
            } while (current != start);
            turns.Add(turn);
        }
        return turns.Any(turn => turn == 0 || Math.Sign(turn) != Math.Sign(turns[0]));
    }

    /// <summary>The seams that only one face has: a map from each point to the next along the outside of the faces. Null where a
    /// seam repeats, or a point starts two edges.</summary>
    private static Dictionary<BoundaryPoint, BoundaryPoint>? UnpairedSeams(IReadOnlyList<(List<double[]> Ring, bool Reverse)> faces)
    {
        // What each point as given stands for, and the points that stand for themselves by the cell they are in. A cell is
        // twice the tolerance wide, so a point within the tolerance is in the same or a neighbouring cell, and a cell holds
        // only a few points: a lookup does not grow with the number of points.
        var welded = new Dictionary<BoundaryPoint, BoundaryPoint>();
        var cells = new Dictionary<(double X, double Y, double Z), List<(int Order, BoundaryPoint Point)>>();
        int order = 0;
        var edges = new Dictionary<(BoundaryPoint From, BoundaryPoint To), bool>();
        foreach (var (ring, reverse) in faces)
        {
            var a = Point(ring[^1]);
            foreach (var point in ring)
            {
                var b = Point(point);
                if (a != b)
                {
                    var (from, to) = reverse ? (b, a) : (a, b);
                    if (edges.TryGetValue((to, from), out bool paired))
                    {
                        if (paired) return null;
                        edges[(to, from)] = true;
                    }
                    else if (!edges.TryAdd((from, to), false)) return null;
                }
                a = b;
            }
        }
        var next = new Dictionary<BoundaryPoint, BoundaryPoint>();
        foreach (var (edge, paired) in edges)
            if (!paired && !next.TryAdd(edge.From, edge.To)) return null;
        return next;

        // A seam whose ends differ only in the last bits of a rounded coordinate is the same point. Points farther apart
        // stay distinct, so a narrow hole is still a hole.
        BoundaryPoint Point(double[] point)
        {
            var candidate = new BoundaryPoint(point[0], point[1], point[2]);
            if (welded.TryGetValue(candidate, out var same)) return same;
            double x = Cell(candidate.X), y = Cell(candidate.Y), z = Cell(candidate.Z);
            // The first one met wins where the point is within the tolerance of several.
            (int Order, BoundaryPoint Point) first = (int.MaxValue, candidate);
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        if (!cells.TryGetValue((x + dx, y + dy, z + dz), out var near)) continue;
                        foreach (var known in near)
                            if (known.Order < first.Order && Math.Abs(known.Point.X - candidate.X) <= PointTolerance
                                && Math.Abs(known.Point.Y - candidate.Y) <= PointTolerance
                                && Math.Abs(known.Point.Z - candidate.Z) <= PointTolerance) first = known;
                    }
            if (first.Order == int.MaxValue)
            {
                if (!cells.TryGetValue((x, y, z), out var cell)) cells.Add((x, y, z), cell = []);
                cell.Add((order++, candidate));
            }
            welded.Add(candidate, first.Point);
            return first.Point;
        }

        static double Cell(double coordinate) => Math.Floor(coordinate / (2 * PointTolerance));
    }

    /// <summary>Face area with its inner loops subtracted; null when the face has no outer loop.</summary>
    internal static double? NetFaceArea(GeoFace face)
    {
        if (face.OuterVertices is not { Count: >= 3 } outer) return null;
        double area = RingArea(outer);
        if (face.InnerVertices != null)
            foreach (var hole in face.InnerVertices) area -= RingArea(hole);
        return area;
    }

    /// <summary>Unit normal of the outer loop by its winding; null for a degenerate loop.</summary>
    internal static double[]? FaceUnitNormal(GeoFace face)
    {
        if (face.OuterVertices is not { Count: >= 3 } outer) return null;
        var n = RingNormal(outer);
        double length = Math.Sqrt(n.X * n.X + n.Y * n.Y + n.Z * n.Z);
        return length < 1e-12 ? null : [n.X / length, n.Y / length, n.Z / length];
    }

    private static IEnumerable<(IReadOnlyList<GeoFace> Faces, bool Closed)> ShellFaces(GeometryData? geometry)
    {
        if (geometry?.ReadFaces is not { Count: > 0 } faces) yield break;
        if (geometry.BrepSolids is not { Count: > 0 } solids)
            yield return (faces, false);
        else
            foreach (var solid in solids)
                yield return (solid.FaceIndices.Where(i => (uint)i < (uint)faces.Count).Select(i => faces[i]).ToList(), solid.IsClosed);
    }

    private static (double Area, double Volume)? SourceMeasures(GeometryData geometry, IReadOnlyList<GeoFace> faces)
    {
        if (faces.Count == 0) return null;
        int nodeId = faces[0].GeometryNode;
        if (faces.Any(face => face.GeometryNode != nodeId)
            || geometry.NodeMeasures?.Any(measure => measure.Node == nodeId && measure.Volume < 0) == true)
            return null;
        return geometry.TryGetMeshNodeMeasures(nodeId,
            faces.Select(face => face.SourceFace != 0 ? face.SourceFace : face.MeshMarker), out var measures)
            ? measures : null;
    }

    /// <summary>The shells of an element geometry (all faces as one shell when none are listed).</summary>
    internal static List<ShellInfo> ShellsOfCurrent(GeometryData? geometry,
        HashSet<(long X, long Y, long Z)>? splitVertices = null)
    {
        var result = new List<ShellInfo>();
        foreach (var (shellFaces, closed) in ShellFaces(geometry))
        {
            if (closed && SourceMeasures(geometry!, shellFaces) is { } measures)
            {
                result.Add(new ShellInfo(shellFaces, closed, Math.Abs(measures.Volume), measures.Area) { SourceMeasured = true });
                continue;
            }
            double volume = 0, area = 0;
            // The signed volume needs every face wound the same way (outward); a closed shell that orients exactly is summed oriented.
            IReadOnlyList<GeoFace> computationFaces = shellFaces;
            if (closed && shellFaces.Count >= 4
                && FacetedShell.TryOrientExactFacetedShell(shellFaces, Enumerable.Range(0, shellFaces.Count).ToList(),
                    out var orientedShell, triangulateNonPlanarFaces: false, splitVertices))
                computationFaces = orientedShell;
            foreach (var face in computationFaces)
            {
                if (NetFaceArea(face) is not { } net || FaceUnitNormal(face) is not { } normal) continue;
                area += net;
                var p = face.OuterVertices![0];
                volume += (p[0] * normal[0] + p[1] * normal[1] + p[2] * normal[2]) * net / 3;
            }
            result.Add(new ShellInfo(shellFaces, closed, Math.Abs(volume), area));
        }
        return result;
    }

    /// <summary>Orients the complete planar shell of a single solid with a stored measure.</summary>
    internal static ShellInfo? MeasuredPlanarShell(GeometryData? geometry, out double geometricVolume)
    {
        geometricVolume = 0;
        if (geometry is not { UntriangulatedFaces: 0, BrepSolids: [{ IsClosed: true } solid],
                NodeMeasures: [{ Node: > 0, Volume: > 0 } measure] }
            || !double.IsFinite(measure.Volume)
            || solid.FaceIndices.Count != geometry.ReadFaces.Count
            || geometry.ReadFaces.Any(face => face.CurvedSurface || face.GeometryNode != measure.Node)
            || !FacetedShell.TryOrientExactFacetedShell(geometry.ReadFaces, solid.FaceIndices,
                out var faces, out geometricVolume, triangulateNonPlanarFaces: false))
            return null;
        return new ShellInfo(faces, Closed: true, measure.Volume, measure.Area);
    }

    /// <summary>Measures a single planar extrusion whose closed faces and stored node volume agree.</summary>
    internal static (ShellPrism Prism, double Volume)? MeasuredPlanarPrism(GeometryData? geometry, bool wallSides = false)
    {
        if (MeasuredPlanarShell(geometry, out _) is not { } shell
            || FindPrismCurrent(shell, verticalOnly: !wallSides, wallSides: wallSides) is not { ProfileArea: > 0 } prism
            || !(Math.Abs(prism.ProfileArea * prism.Depth - shell.Volume) <= shell.Volume * 1e-6))
            return null;
        return (prism, shell.Volume);
    }

    /// <summary>The prism of a shell: two planar faces of equal net area (within 1e-4 ft2) facing each other on
    /// different planes, with every other face parallel to their common normal. Null for any other shape, a curved face
    /// included.
    /// With <paramref name="arcSides"/> the vertical cylinders that tessellate the arcs of the outline are allowed as sides and left
    /// out of the search (the perimeters stay those of the chords), and a shell with any other curved face is no prism.</summary>
    /// <remarks>For a straight wall, the largest pair of vertical end faces bounds its thickness.</remarks>
    internal static ShellPrism? FindPrismCurrent(ShellInfo shell, bool verticalOnly = false, bool arcSides = false,
        bool wallSides = false)
    {
        var faces = shell.Faces;
        if (faces.Count < 4) return null;
        if (arcSides)
        {
            var cylinders = faces.Where(face => face.CurvedSurface).ToList();
            if (cylinders.Any(face => face.AnalyticCylinderAxis is not { Length: >= 3 } axis || Math.Abs(Math.Abs(axis[2]) - 1) > 1e-9
                || !(face.AnalyticCylinderRadius > 0))) return null;
            faces = faces.Where(face => !face.CurvedSurface).ToList();
        }
        int count = faces.Count;
        if (count < 2 || faces.Any(face => face.CurvedSurface)) return null;
        var normals = new double[count][];
        var areas = new double[count];
        for (int i = 0; i < count; i++)
        {
            if (FaceUnitNormal(faces[i]) is not { } n || NetFaceArea(faces[i]) is not { } a) return null;
            normals[i] = n;
            areas[i] = a;
        }
        ShellPrism? best = null;
        for (int i = 0; i < count; i++)
        {
            for (int j = i + 1; j < count; j++)
            {
                var a = normals[i];
                var b = normals[j];
                if (a[0] * b[0] + a[1] * b[1] + a[2] * b[2] > -1 + 1e-9 || Math.Abs(areas[i] - areas[j]) > 1e-4) continue;
                bool vertical = Math.Abs(a[2]) > 1 - 1e-9;
                if (verticalOnly && !vertical || wallSides && Math.Abs(a[2]) > 1e-9) continue;
                bool others = true;
                for (int k = 0; k < count && others; k++)
                    if (k != i && k != j)
                        others = Math.Abs(normals[k][0] * a[0] + normals[k][1] * a[1] + normals[k][2] * a[2]) < 1e-6;
                if (!others) continue;
                var pi = faces[i].OuterVertices![0];
                var pj = faces[j].OuterVertices![0];
                double depth = Math.Abs((pj[0] - pi[0]) * a[0] + (pj[1] - pi[1]) * a[1] + (pj[2] - pi[2]) * a[2]);
                // A box is a prism along each of its three axes; its long axis is the one a bar is extruded along.
                if (depth < 1e-9 || best is { } known && (wallSides ? known.ProfileArea >= areas[i] : known.Depth >= depth)) continue;
                var outer = faces[i].OuterVertices!;
                var lower = vertical && MeanHeightCurrent(faces[j]) < MeanHeightCurrent(faces[i]) ? faces[j] : faces[i];
                var measured = lower.FirstSourceLoop ?? lower.OuterVertices!;
                best = new ShellPrism(depth, areas[i], RingPerimeter(outer),
                    measured.Max(p => p[0]) - measured.Min(p => p[0]), measured.Max(p => p[1]) - measured.Min(p => p[1]), vertical,
                    faces[i].InnerVertices?.Sum(RingPerimeter) ?? 0);
            }
        }
        return best;
    }

    /// <summary>Mean height of the vertices of a face, in feet.</summary>
    internal static double MeanHeightCurrent(GeoFace face) => face.OuterVertices!.Average(point => point[2]);

    /// <summary>Volume (m3) and surface area (m2) of the solid geometry nodes, summed from their surface integrals
    /// (a cutting node, whose measure has a negative volume, is not taken). The scene also requires a measure for faces
    /// without a node assignment and for nodes without polygons, so the result cannot be a subtotal.</summary>
    internal static (double Volume, double Area)? NodeSolidTotalsCurrent(GeometryData? geometry, bool requireUnassignedMeasure = false)
    {
        if (geometry?.NodeMeasures is not { Count: > 0 } measures || geometry.ReadFaces.Count == 0) return null;
        var byNode = new Dictionary<int, RvtIO.Parsing.MeshNodeMeasure>();
        foreach (var measure in measures) byNode.TryAdd(measure.Node, measure);
        if (geometry.ReadFaces.Any(face => face.GeometryNode > 0 && !byNode.ContainsKey(face.GeometryNode)
            || requireUnassignedMeasure && face.GeometryNode == 0
                && (!byNode.TryGetValue(0, out var measure) || !double.IsFinite(measure.Volume) || measure.Volume == 0))) return null;
        if (requireUnassignedMeasure && geometry.GhostNodes?.Any(node => !byNode.TryGetValue(node.Node, out var measure)
            || !double.IsFinite(measure.Volume) || measure.Volume == 0) == true) return null;
        var taken = byNode.Values.Where(measure => measure.Volume > 0).ToList();
        if (taken.Count == 0) return null;
        return (taken.Sum(measure => measure.Volume) * CubicFeetToCubicMetres, taken.Sum(measure => measure.Area) * SquareFeetToSquareMetres);
    }
}
