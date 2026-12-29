using System.Text;
using RvtIO.Geometry;
using RvtIO.Ifc;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Plans depend on a static switch that every export sets, so these tests must not overlap an export running in another test class.</summary>
[CollectionDefinition("FacetedPlans", DisableParallelization = true)]
public sealed class FacetedPlansCollection;

/// <summary>The faceted shell plans computed ahead of the writer: one thread and many threads give the same plans, bit for bit, in input
/// order, and an exception stays in the slot of the geometry that threw it.</summary>
[Collection("FacetedPlans")]
public class FacetedPlanTests
{
    [Fact]
    public void CollapseChecksConsecutiveEdgesFromAnAnchorEvenWhenItRepeats()
    {
        double[] anchor = [0, 0, 0], x = [1, 0, 0], y = [0, 1, 0];
        Assert.True(FacetedShell.FaceCollapsesAtIfcPrecision([anchor, x, x, anchor, y]));
        Assert.False(FacetedShell.FaceCollapsesAtIfcPrecision([anchor, x, y, anchor]));
    }

    [Fact]
    public void CollapseHandlesWideLatticeSpansAndValidatesTheWholeRing()
    {
        double[] first = [-2e14, -2e14, 0], far = [2e14, 2e14, 0], middle = [0, 0, 0];
        Assert.True(FacetedShell.FaceCollapsesAtIfcPrecision([first, far, middle]));
        Assert.False(FacetedShell.FaceCollapsesAtIfcPrecision([first, far, [1, 0, 0]]));
        Assert.False(FacetedShell.FaceCollapsesAtIfcPrecision([first, far, middle, [double.NaN, 0, 0]]));
        Assert.Throws<OverflowException>(() =>
            FacetedShell.FaceCollapsesAtIfcPrecision([first, far, [1, 0, 0], [double.MaxValue, 0, 0]]));
    }

    [Theory]
    [InlineData(6L, -10L, 15L, 0)]
    [InlineData(6L, -10L, 14L, 1)]
    [InlineData(0L, 1L, 0L, 0)]
    [InlineData(0L, 4L, 0L, 3)]
    [InlineData(2_147_483_649L, 1L, 0L, int.MaxValue)]
    public void CandidateSplitCountsInteriorLatticePoints(long x, long y, long z, int interior)
    {
        var forward = new FacetedShell.LatticeSegment((0, 0, 0), (x, y, z));
        var reverse = new FacetedShell.LatticeSegment((x, y, z), (0, 0, 0));

        Assert.Equal(interior, forward.InteriorLatticePointCount());
        Assert.Equal(interior, reverse.InteriorLatticePointCount());
        if (interior is > 0 and < int.MaxValue)
        {
            var step = forward.LatticeStep(interior + 1);
            Assert.True(forward.OnSegment(step));
            Assert.Equal((-step.X, -step.Y, -step.Z), reverse.LatticeStep(interior + 1));
        }
    }

    private static GeoFace Face(params double[][] corners) => new() { OuterVertices = [.. corners], PlaneSurface = true };

    [Fact]
    public void ExactFaceComponentsJoinAllEdgeOwnersInSourceIndexOrder()
    {
        double[] a = [0, 0, 0], b = [4, 0, 0], c = [4, 4, 0], d = [0, 4, 0], middle = [2, 0, 0];
        GeoFace[] faces =
        [
            Face(a, b, [0, 0, 1]),
            Face(a, middle, [0, -1, 0]), // Only part of the edge.
            Face(c, d, [4, 4, 1]),
            Face(d, c, [0, 4, 1]),
            Face(c, d, c, [1, 4, 2]), // Repeated edge of the same face.
            Face(a, b, c, d), // Joins the first face to the larger group.
            Face(a, middle, b), // Not selected.
        ];

        var groups = IfcExporter.GetExactFaceComponents(faces, [5, 1, -1, 4, 0, 3, 2, 4, faces.Length]);

        Assert.Collection(groups,
            group => Assert.Equal([0, 2, 3, 4, 5], group),
            group => Assert.Equal([1], group));
    }

    [Fact]
    public void ExactFaceComponentsUseHoleEdgesAtIfcPrecisionOnlyWithAnOuterRing()
    {
        const double step = FacetedShell.IfcGeometryPrecisionMetres / 0.3048;
        double[] a = [0, 0, 0], b = [1, 0, 0];
        var plate = Face([-4, -4, 0], [4, -4, 0], [0, 4, 0]);
        plate.InnerVertices = [[a, [0, 1, 0], b]];
        var shortOuter = Face(a, b);
        shortOuter.InnerVertices = plate.InnerVertices;
        GeoFace[] faces =
        [
            plate,
            Face([step * 0.25, 0, 0], b, [1, 0, 1]), // Matches the closing edge of the hole.
            Face([step * 0.75, 0, 0], b, [1, 0, 2]),
            shortOuter,
        ];

        var groups = IfcExporter.GetExactFaceComponents(faces, [0, 1, 2, 3]);

        Assert.Collection(groups,
            group => Assert.Equal([0, 1], group),
            group => Assert.Equal([2], group),
            group => Assert.Equal([3], group));
    }

    [Fact]
    public void ExactFaceComponentsSkipShortAndCollapsedEdgesButStillValidateUsableEdges()
    {
        double[] a = [0, 0, 0], huge = [double.MaxValue, 0, 0];
        GeoFace[] faces =
        [
            Face(a, a, [1, 0, 0]),
            Face(a, a, [0, 1, 0]),
            Face([], huge, []),
            Face(a, huge, [0, 0, 1]),
        ];

        Assert.Empty(IfcExporter.GetExactFaceComponents(faces, [-1, faces.Length]));
        Assert.Collection(IfcExporter.GetExactFaceComponents(faces, [0, 1, 2]),
            group => Assert.Equal([0], group),
            group => Assert.Equal([1], group),
            group => Assert.Equal([2], group));
        Assert.Throws<OverflowException>(() => IfcExporter.GetExactFaceComponents(faces, [3]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedEdgeSplitsKeepIncidenceOrderForBothDirections(bool descendingDominantAxis)
    {
        double[] EdgePoint(double step) => [step, descendingDominantAxis ? 12 - 3 * step : 0, 0];
        var a = EdgePoint(0);
        var m = EdgePoint(1);
        var n = EdgePoint(3);
        var b = EdgePoint(4);
        var faces = new Dictionary<int, GeoFace>
        {
            [9] = Face(a, b, [0, 0, 1]),
            [5] = Face(m, n, [0, 0, 2]),
            [3] = Face(b, a, [0, 0, 3]),
        };

        Assert.False(FacetedShell.TryGetFacetedAtomicEdgeUses(faces, [9, 5, 3], out var edges));

        var first = (FacetedShell.IfcPrecisionKeyFeet(a), FacetedShell.IfcPrecisionKeyFeet(m));
        var middle = (FacetedShell.IfcPrecisionKeyFeet(m), FacetedShell.IfcPrecisionKeyFeet(n));
        var end = (FacetedShell.IfcPrecisionKeyFeet(n), FacetedShell.IfcPrecisionKeyFeet(b));
        Assert.Equal([first, middle, end], edges.Keys.Take(3));
        Assert.Equal([(9, 1), (3, -1)], Incidences(edges[first]));
        Assert.Equal([(9, 1), (5, 1), (3, -1)], Incidences(edges[middle]));
        Assert.Equal([(9, 1), (3, -1)], Incidences(edges[end]));

        static IEnumerable<(int FaceIndex, int Direction)> Incidences(FacetedShell.EdgeUses uses)
        {
            for (int i = 0; i < uses.Count; i++) yield return uses[i];
        }
    }

    [Fact]
    public void EdgeUsesKeepFullPrecisionKeysInHashCollisions()
    {
        const long wide = (1L << 32) + 1;
        var first = Point(0, 0);
        var second = Point(8, 0);
        var wideFirst = Point(wide, 0);
        var wideSecond = Point(wide + 8, 0);
        var faces = new Dictionary<int, GeoFace>
        {
            [4] = Face(first, second, Point(0, 2)),
            [6] = Face(wideFirst, wideSecond, Point(wide, 2)),
        };

        Assert.False(FacetedShell.TryGetFacetedAtomicEdgeUses(faces, [4, 6], out var edges));

        Assert.Equal(6, edges.Count);
        var nearEdge = (FacetedShell.IfcPrecisionKeyFeet(first), FacetedShell.IfcPrecisionKeyFeet(second));
        var wideEdge = (FacetedShell.IfcPrecisionKeyFeet(wideFirst), FacetedShell.IfcPrecisionKeyFeet(wideSecond));
        Assert.Equal((4, 1), edges[nearEdge].First);
        Assert.Equal((6, 1), edges[wideEdge].First);
        Assert.Equal(1, edges[nearEdge].Count);
        Assert.Equal(1, edges[wideEdge].Count);

        static double[] Point(long x, long y) =>
            [x * FacetedShell.IfcGeometryPrecisionMetres / 0.3048, y * FacetedShell.IfcGeometryPrecisionMetres / 0.3048, 0];
    }

    [Fact]
    public void ReusedEdgeTableContainsOnlyCurrentFaceIncidences()
    {
        var faces = new Dictionary<int, GeoFace>
        {
            [4] = Face([0, 0, 0], [1, 0, 0], [0, 1, 0]),
            [6] = Face([0, 0, 0], [1, 0, 0], [0, 0, 1]),
        };
        Assert.False(FacetedShell.TryGetFacetedAtomicEdgeUses(faces, [4], out var edges));
        var splitVertices = new HashSet<(long X, long Y, long Z)>();

        Assert.False(FacetedShell.TryGetFacetedAtomicEdgeUses(faces, [6], edges, splitVertices));
        Assert.Equal(3, edges.Count);
        Assert.All(edges.Values, uses =>
        {
            Assert.Equal(1, uses.Count);
            Assert.Equal(6, uses.First.FaceIndex);
        });
        Assert.False(FacetedShell.TryGetFacetedAtomicEdgeUses(faces, [6, 99], edges, splitVertices));
        Assert.Empty(edges);
    }

    private static List<GeoFace> Box(double x, double y, double z, double a, double b, double c)
    {
        double[] p000 = [x, y, z], p100 = [x + a, y, z], p110 = [x + a, y + b, z], p010 = [x, y + b, z];
        double[] p001 = [x, y, z + c], p101 = [x + a, y, z + c], p111 = [x + a, y + b, z + c], p011 = [x, y + b, z + c];
        return
        [
            Face(p000, p010, p110, p100), Face(p001, p101, p111, p011), Face(p000, p100, p101, p001),
            Face(p010, p011, p111, p110), Face(p000, p001, p011, p010), Face(p100, p110, p111, p101),
        ];
    }

    private static GeometryData Solids(bool withSolids, bool closed, params List<GeoFace>[] boxes)
    {
        var geometry = new GeometryData();
        foreach (var box in boxes)
        {
            var solid = new GeoBrepSolid { IsClosed = closed };
            foreach (var face in box) { solid.FaceIndices.Add(geometry.Faces.Count); geometry.Faces.Add(face); }
            if (withSolids) (geometry.BrepSolids ??= []).Add(solid);
        }
        return geometry;
    }

    private static List<GeometryData> Geometries()
    {
        var random = new Random(5);
        var list = new List<GeometryData>();
        for (int i = 0; i < 60; i++)
        {
            double s = 1 + random.Next(1, 9) * 0.25;
            var boxes = Enumerable.Range(0, 1 + i % 3).Select(k => Box(k * 3.0, i * 0.5, 0, s, s * 0.5, s * 2)).ToArray();
            list.Add(Solids(i % 4 != 3, true, boxes));
        }
        // Edge records that do not close the solid: only the current profile judges such a solid by its polygons, so the flag changes the plan.
        for (int i = 0; i < 8; i++)
            list.Add(Solids(true, false, Box(0, i, 0, 1 + i * 0.25, 1, 2), Box(5, i, 0, 1, 1 + i * 0.25, 2)));
        // A corner pulled out of its plane: the three faces at it are not planar and are triangulated unless the plan keeps proven planar faces.
        for (int i = 0; i < 6; i++)
        {
            var box = Box(0, i, 0, 1 + i * 0.25, 1, 2);
            double[] pulled = [1 + i * 0.25, i + 1, 2.4];
            foreach (var face in box)
                for (int v = 0; v < face.OuterVertices!.Count; v++)
                    if (face.OuterVertices[v][0] == pulled[0] && face.OuterVertices[v][1] == pulled[1] && face.OuterVertices[v][2] == 2)
                        face.OuterVertices[v] = [.. pulled];
            list.Add(Solids(true, true, box));
        }
        list.Add(new GeometryData());
        return list;
    }

    private static string Fingerprint(List<IfcExporter.ClosedComponentCurrent> plan)
    {
        var sb = new StringBuilder();
        foreach (var c in plan)
        {
            sb.Append("C[").AppendJoin(',', c.SourceIndices).Append("][").AppendJoin(',', c.ConsumedIndices).Append("][");
            sb.Append(c.OrientedSources == null ? "-" : string.Join(',', c.OrientedSources)).Append(']');
            foreach (var f in c.OrientedFaces)
            {
                sb.Append('F');
                foreach (var v in f.OuterVertices!) foreach (var d in v) sb.Append(BitConverter.DoubleToInt64Bits(d)).Append(' ');
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    [Theory]
    [InlineData(7, 7, 7, true)]
    [InlineData(7, 9, 7, false)]
    [InlineData(-7, -7, 7, false)]
    [InlineData(0, 0, 7, false)]
    [InlineData(0, 0, 0, true)]
    [InlineData(int.MaxValue, int.MaxValue, int.MaxValue, false)]
    public void WithoutSolidsOnlyFullNodeCoverageSkipsThePlan(int node, int lastNode, int written, bool skipped)
    {
        var faces = Box(0, 0, 0, 1, 1, 1);
        foreach (var face in faces) face.GeometryNode = node;
        faces[^1].GeometryNode = lastNode;
        var full = IfcExporter.ComputeClosedComponentsFromFaces(faces, null, false, true);
        Assert.Single(full);

        var plan = IfcExporter.ComputeClosedComponentsFromFaces(faces, null, false, true, [written]);

        if (skipped) Assert.Empty(plan);
        else Assert.Equal(Fingerprint(full), Fingerprint(plan));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SkippingOneSolidKeepsTheSharedFaceInTheMixedSolid(bool closed)
    {
        var left = Box(0, 0, 0, 1, 1, 1);
        var right = Box(1, 0, 0, 1, 1, 1);
        // Both solids use the same face at x = 1, the last face of the left box.
        right.RemoveAt(4);
        foreach (var face in left.Concat(right)) face.GeometryNode = 7;
        left[0].GeometryNode = -8;
        right[^1].GeometryNode = 9;
        var geometry = Solids(true, closed, left, right);
        geometry.BrepSolids![1].FaceIndices.Add(left.Count - 1);
        var full = IfcExporter.ComputeClosedComponents(geometry, false, true);
        Assert.Equal(2, full.Count);

        var plan = IfcExporter.ComputeClosedComponentsFromFaces(geometry.SnapshotFaces(), geometry.BrepSolids,
            false, true, writtenNodes: [7], dropUntakenNodes: true);

        Assert.Equal(Fingerprint([full[1]]), Fingerprint(plan));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void One_thread_and_many_threads_give_identical_plans_in_input_order(bool currentProfile)
    {
        var geometries = Geometries();
        var one = IfcExporter.ComputePlans(geometries, currentProfile, 1);
        var many = IfcExporter.ComputePlans(geometries, currentProfile, 16);
        Assert.Equal(geometries.Count, many.Length);
        int nonEmpty = 0;
        for (int i = 0; i < geometries.Count; i++)
        {
            Assert.Null(one[i].Error);
            Assert.Null(many[i].Error);
            var inline = IfcExporter.ComputeClosedComponents(geometries[i], false, currentProfile);
            Assert.Equal(Fingerprint(inline), Fingerprint(one[i].Result!));
            Assert.Equal(Fingerprint(inline), Fingerprint(many[i].Result!));
            if (inline.Count > 0) nonEmpty++;
        }
        Assert.True(nonEmpty > (currentProfile ? 40 : 30));
    }

    [Fact]
    public void The_current_profile_flag_reaches_the_computation()
    {
        var geometries = Geometries();
        var on = IfcExporter.ComputePlans(geometries, true, 4);
        var off = IfcExporter.ComputePlans(geometries, false, 4);
        int differing = 0;
        for (int i = 0; i < geometries.Count; i++)
            if (Fingerprint(on[i].Result!) != Fingerprint(off[i].Result!)) differing++;
        Assert.True(differing >= 8);
        // The geometries 60..67 are solids whose edge records do not close them: only the current profile accepts them by their polygons.
        for (int i = 60; i < 68; i++)
        {
            Assert.NotEmpty(on[i].Result!);
            Assert.Empty(off[i].Result!);
        }
    }

    [Fact]
    public void An_exception_stays_in_the_slot_of_its_geometry()
    {
        var geometries = Geometries();
        var slots = IfcExporter.ComputePlans(geometries, false, 8, (geo, preserve, currentProfile) =>
            ReferenceEquals(geo, geometries[7]) ? throw new InvalidOperationException("boom") : IfcExporter.ComputeClosedComponents(geo, preserve, currentProfile));
        for (int i = 0; i < slots.Length; i++)
        {
            if (i == 7) { Assert.Null(slots[i].Result); Assert.Throws<InvalidOperationException>(() => slots[i].Error!.Throw()); }
            else { Assert.Null(slots[i].Error); Assert.NotNull(slots[i].Result); }
        }
    }
}
