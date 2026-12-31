using RvtIO.Families;
using RvtIO.Internal;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Meshes;

/// <summary>The file stores a round face as a few flat patches. For showing, they are cut finer on the surfaces the file gives
/// them, and nowhere else: the body stays closed and its volume goes to that of the exact solid.</summary>
public class SurfaceRefinementTests
{
    private static readonly double[] O = [0, 0, 0], X = [1, 0, 0], Y = [0, 1, 0], Z = [0, 0, 1];

    private static GeoFace Patch(ExactSurface? surface, params double[][] ring) =>
        new() { OuterVertices = [.. ring], Normal = Newell(ring), Origin = ring[0], CurvedSurface = true, Surface = surface, GeometryNode = 1 };

    private static GeoFace Flat(params double[][] ring) =>
        new() { OuterVertices = [.. ring], Normal = Newell(ring), Origin = ring[0], PlaneSurface = true, GeometryNode = 1 };

    private static double[] Newell(double[][] ring)
    {
        double x = 0, y = 0, z = 0;
        for (int i = 0; i < ring.Length; i++)
        {
            var (a, b) = (ring[i], ring[(i + 1) % ring.Length]);
            x += (a[1] - b[1]) * (a[2] + b[2]);
            y += (a[2] - b[2]) * (a[0] + b[0]);
            z += (a[0] - b[0]) * (a[1] + b[1]);
        }
        double length = Math.Sqrt(x * x + y * y + z * z);
        return [x / length, y / length, z / length];
    }

    // A body about Z between two circles given as (radius, height), its side of n flat patches on one surface and a disc at each end.
    private static List<GeoFace> Turned(ExactSurface surface, (double R, double H) low, (double R, double H) high, int n)
    {
        double[] At((double R, double H) circle, int i) =>
            [circle.R * Math.Cos(2 * Math.PI * i / n), circle.R * Math.Sin(2 * Math.PI * i / n), circle.H];
        var faces = Enumerable.Range(0, n).Select(i => Patch(surface, At(low, i), At(low, i + 1), At(high, i + 1), At(high, i))).ToList();
        faces.Add(Flat([.. Enumerable.Range(0, n).Select(i => At(high, i))]));
        faces.Add(Flat([.. Enumerable.Range(0, n).Reverse().Select(i => At(low, i))]));
        return faces;
    }

    private static List<double[][]> Triangles(IReadOnlyList<GeoFace> faces)
    {
        var (meshes, failed) = ElementMeshes.Triangulate(faces, _ => 0);
        Assert.Equal(0, failed);
        return meshes.SelectMany(Triangles).ToList();
    }

    internal static IEnumerable<double[][]> Triangles(TriangleMesh mesh) => Enumerable.Range(0, mesh.Indices.Length / 3).Select(t =>
        Enumerable.Range(0, 3).Select(c => Enumerable.Range(0, 3).Select(k => (double)mesh.Positions[3 * mesh.Indices[3 * t + c] + k]).ToArray()).ToArray());

    /// <summary>The edges of the triangles that are not shared by exactly one triangle running each way.</summary>
    internal static int OpenEdges(IEnumerable<double[][]> triangles)
    {
        static (long, long, long) Key(double[] p) => ((long)Math.Round(p[0] * 1e5), (long)Math.Round(p[1] * 1e5), (long)Math.Round(p[2] * 1e5));
        var count = new Dictionary<((long, long, long), (long, long, long)), int>();
        foreach (var triangle in triangles)
        {
            var keys = triangle.Select(Key).ToArray();
            if (keys.Distinct().Count() < 3) continue;
            for (int i = 0; i < 3; i++)
            {
                var (a, b) = (keys[i], keys[(i + 1) % 3]);
                bool forward = a.CompareTo(b) < 0;
                var edge = forward ? (a, b) : (b, a);
                count[edge] = count.GetValueOrDefault(edge) + (forward ? 1 : -1);
            }
        }
        return count.Values.Count(balance => balance != 0);
    }

    private static double Volume(IEnumerable<double[][]> triangles) => triangles.Sum(t =>
        (t[0][0] * (t[1][1] * t[2][2] - t[1][2] * t[2][1]) - t[0][1] * (t[1][0] * t[2][2] - t[1][2] * t[2][0])
         + t[0][2] * (t[1][0] * t[2][1] - t[1][1] * t[2][0])) / 6);

    [Fact]
    public void AnEightSidedCylinderBecomesRoundAndStaysClosed()
    {
        var faces = Turned(ExactSurface.Cylinder(O, X, Y, Z, 1)!, (1, 0), (1, 2), 8);

        var triangles = Triangles(SurfaceRefinement.Refine(faces));

        Assert.Equal(0, OpenEdges(triangles));
        Assert.All(triangles.SelectMany(t => t), p => Assert.True(Math.Sqrt(p[0] * p[0] + p[1] * p[1]) < 1 + 1e-6));
        // Eight sides lose a tenth of the volume, sixty lose less than a five hundredth.
        Assert.Equal(2 * Math.PI, Volume(triangles), 2 * Math.PI * 2e-3);
    }

    // An instance taken as the file stores it is cut finer only where it is to be, for the page and the triangles alike.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStoredInstanceIsRefinedOnlyWhereItIsCut(bool cut)
    {
        var faces = Turned(ExactSurface.Cylinder(O, X, Y, Z, 1)!, (1, 0), (1, 2), 8);
        var instance = new CarriedInstance(faces, new Dictionary<long, double?>(), new("unsupported-construct", "x"), Cut: cut);

        var kept = Triangles(ElementMeshes.KeptFaces(instance, smooth: true));
        var carried = ElementMeshes.CarriedMeshes(instance, _ => 0, smooth: true).Meshes.SelectMany(Triangles);

        Assert.Equal(cut, kept.Count > Triangles(faces).Count);
        Assert.Equal(kept.Count, carried.Count());
    }

    [Fact]
    public void AConeIsCutOnItsOwnSurface()
    {
        const double half = Math.PI / 6;
        var cone = ExactSurface.Cone(O, X, Y, Z, half)!;
        (double R, double H) Circle(double v) => (v * Math.Sin(half), v * Math.Cos(half));
        var faces = Turned(cone, Circle(1), Circle(3), 6);

        var triangles = Triangles(SurfaceRefinement.Refine(faces));

        Assert.Equal(0, OpenEdges(triangles));
        var (r1, h1) = Circle(1);
        var (r2, h2) = Circle(3);
        double exact = Math.PI / 3 * (h2 - h1) * (r1 * r1 + r1 * r2 + r2 * r2);
        Assert.Equal(exact, Volume(triangles), exact * 2e-3);
    }

    // A quarter of a torus of radii 3 and 1 about Z: 3 by 8 flat patches and a disc at each end.
    private static List<GeoFace> QuarterTorus()
    {
        var torus = ExactSurface.RevolvedCircle(O, X, Y, Z, 3, 0, 1)!;
        double[] P(int i, int j)
        {
            double u = Math.PI / 6 * i, v = Math.PI / 4 * j;
            return [(3 + Math.Cos(v)) * Math.Cos(u), (3 + Math.Cos(v)) * Math.Sin(u), Math.Sin(v)];
        }
        var faces = new List<GeoFace>();
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 8; j++)
                faces.Add(Patch(torus, P(i, j), P(i + 1, j), P(i + 1, j + 1), P(i, j + 1)));
        faces.Add(Flat([.. Enumerable.Range(0, 8).Select(j => P(0, j))]));
        faces.Add(Flat([.. Enumerable.Range(0, 8).Reverse().Select(j => P(3, j))]));
        return faces;
    }

    [Fact]
    public void AQuarterTorusIsCutAboutItsAxisAndAlongItsProfile()
    {
        var triangles = Triangles(SurfaceRefinement.Refine(QuarterTorus()));

        Assert.Equal(0, OpenEdges(triangles));
        Assert.All(triangles.SelectMany(t => t), p =>
            Assert.True(Math.Pow(Math.Sqrt(p[0] * p[0] + p[1] * p[1]) - 3, 2) + p[2] * p[2] < 1 + 1e-5));
        // Pappus: the disc of radius 1 carried a quarter of the circle of radius 3.
        double exact = Math.PI * 3 * Math.PI / 2;
        Assert.Equal(exact, Volume(triangles), exact * 5e-3);
    }

    // A chamfer is a cone that is nearly flat. Along the normal of such a surface the middle of a long chord lands past the
    // edge of the patch, and the triangles fold over one another: a cut point is taken between its ends on the surface itself.
    [Fact]
    public void ANearlyFlatConeIsCutWithoutFoldingOverItsRims()
    {
        var chamfer = ExactSurface.RevolvedLine(O, X, Y, Z, 9, 0, -1, 0.5)!;
        var faces = Turned(chamfer, (9, 0), (8, 0.5), 6);

        var triangles = Triangles(SurfaceRefinement.Refine(faces));

        Assert.Equal(0, OpenEdges(triangles));
        Assert.All(triangles.SelectMany(t => t), p => Assert.InRange(p[2], -1e-6, 0.5 + 1e-6));
        double exact = Math.PI / 3 * 0.5 * (81 + 72 + 64);
        Assert.Equal(exact, Volume(triangles), exact * 2e-3);
    }

    // The same for a revolved arc: the belt of a torus beside its top, from 60 to 90 degrees of its profile.
    [Fact]
    public void ANearlyFlatBeltOfATorusIsCutWithoutFoldingOverItsRims()
    {
        var torus = ExactSurface.RevolvedCircle(O, X, Y, Z, 8, 0, 1)!;
        double low = Math.Sqrt(3) / 2;
        var faces = Turned(torus, (8.5, low), (8, 1), 6);

        var triangles = Triangles(SurfaceRefinement.Refine(faces));

        Assert.Equal(0, OpenEdges(triangles));
        Assert.All(triangles.SelectMany(t => t), p => Assert.InRange(p[2], low - 1e-6, 1 + 1e-6));
        // The discs of radius 8 + sqrt(1 - h^2) between the two heights.
        static double Stacked(double h) => 65 * h - h * h * h / 3 + 8 * (h * Math.Sqrt(1 - h * h) + Math.Asin(h));
        double exact = Math.PI * (Stacked(1) - Stacked(low));
        Assert.Equal(exact, Volume(triangles), exact * 2e-3);
    }

    // A flat side can cut a nearly flat cone along chords: the stored patch then has corners off the cone that nothing can put
    // on it. Points midway on the cone would stand out past those chords and swell the patch.
    [Fact]
    public void APatchWithACornerOffItsSurfaceIsNotSwollenByTheCut()
    {
        var cone = ExactSurface.RevolvedLine(O, X, Y, Z, 2, 0, 1, 0.2)!;
        // A quarter of it from radius 2 to 13: the middle of its outer edge is on the chord, and a corner of its inner edge too.
        double[] low = [2, 0, 0], high = [13, 0, 2.2], middle = [6.5, 6.5, 2.2], far = [0, 13, 2.2], near = [0, Math.Sqrt(2), 0];
        var patch = Patch(cone, low, high, middle, far, near);

        var refined = SurfaceRefinement.Refine([patch, Patch(null, far, middle, high, [13, 0, 3.2]), Patch(null, near, low, [2, 0, -1])]);

        var cut = refined.Where(face => face.Surface != null).ToList();
        Assert.True(cut.Count > 1);
        double stored = Area(Triangles([patch]));
        Assert.InRange(Area(Triangles(cut)), 0.98 * stored, 1.02 * stored);
    }

    private static double Area(IEnumerable<double[][]> triangles) => triangles.Sum(t =>
    {
        double[] a = [t[1][0] - t[0][0], t[1][1] - t[0][1], t[1][2] - t[0][2]], b = [t[2][0] - t[0][0], t[2][1] - t[0][1], t[2][2] - t[0][2]];
        return Math.Sqrt(Math.Pow(a[1] * b[2] - a[2] * b[1], 2) + Math.Pow(a[2] * b[0] - a[0] * b[2], 2)
            + Math.Pow(a[0] * b[1] - a[1] * b[0], 2)) / 2;
    });

    // The stored patches can have a corner on the chord of a neighbour, off the surface, that the neighbour does not name (the
    // side of a cylinder split between the corners of its end). Such a corner is put on the surface, and the neighbour takes it.
    [Fact]
    public void ACornerOnTheChordOfANeighbourIsPutOnTheSurfaceWithoutACrack()
    {
        var cylinder = ExactSurface.Cylinder(O, X, Y, Z, 1)!;
        var faces = Turned(cylinder, (1, 0), (1, 2), 8);
        var side = faces[0].OuterVertices!;
        double[] Between(double[] a, double[] b) => [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2, (a[2] + b[2]) / 2];
        double[] low = Between(side[0], side[1]), high = Between(side[3], side[2]);
        faces[0] = Patch(cylinder, side[0], low, high, side[3]);
        faces.Insert(1, Patch(cylinder, low, side[1], side[2], high));

        var triangles = Triangles(SurfaceRefinement.Refine(faces));

        Assert.Equal(0, OpenEdges(triangles));
        Assert.All(triangles.SelectMany(t => t), p => Assert.Equal(1.0, Math.Sqrt(p[0] * p[0] + p[1] * p[1]), 1e-6));
        Assert.Equal(2 * Math.PI, Volume(triangles), 2 * Math.PI * 2e-3);
    }

    // The corner can be on a chord of a quarter turn, nearer to one of its ends: the longer edge left at it is not much longer
    // than half the chord, and the corner is still put on the surface.
    [Fact]
    public void ACornerNearTheEndOfAWideChordIsPutOnTheSurface()
    {
        var cylinder = ExactSurface.Cylinder(O, X, Y, Z, 1)!;
        var faces = Turned(cylinder, (1, 0), (1, 0.2), 4);
        var side = faces[0].OuterVertices!;
        double[] At(double[] a, double[] b) => [(2 * a[0] + b[0]) / 3, (2 * a[1] + b[1]) / 3, (2 * a[2] + b[2]) / 3];
        double[] low = At(side[0], side[1]), high = At(side[3], side[2]);
        faces[0] = Patch(cylinder, side[0], low, high, side[3]);
        faces.Insert(1, Patch(cylinder, low, side[1], side[2], high));

        var triangles = Triangles(SurfaceRefinement.Refine(faces));

        Assert.Equal(0, OpenEdges(triangles));
        Assert.All(triangles.SelectMany(t => t), p => Assert.Equal(1.0, Math.Sqrt(p[0] * p[0] + p[1] * p[1]), 1e-6));
        Assert.Equal(0.2 * Math.PI, Volume(triangles), 0.2 * Math.PI * 2e-3);
    }

    // A corner off its surface that cannot be put on it, as a patch without a surface holds it too, stays with the edges at it
    // whole: new points between it and the surface would fold the faces over one another.
    [Fact]
    public void TheEdgesOfACornerThatStaysOffItsSurfaceAreNotCut()
    {
        var cylinder = ExactSurface.Cylinder(O, X, Y, Z, 1)!;
        var faces = Turned(cylinder, (1, 0), (1, 2), 8);
        var side = faces[0].OuterVertices!;
        double[] Between(double[] a, double[] b) => [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2, (a[2] + b[2]) / 2];
        double[] low = Between(side[0], side[1]), high = Between(side[3], side[2]);
        faces[0] = Patch(cylinder, side[0], low, high, side[3]);
        faces.Insert(1, Patch(null, low, side[1], side[2], high));

        var triangles = Triangles(SurfaceRefinement.Refine(faces));

        Assert.Equal(0, OpenEdges(triangles));
        // Nothing new between the first corner of the split side and its middle.
        Assert.DoesNotContain(triangles.SelectMany(t => t), p => Math.Atan2(p[1], p[0]) is > 0.01 and < Math.PI / 8 - 0.01);
    }

    // A patch whose surface is not read (a ruled one) is not cut, and its neighbours are not cut along it: no crack opens.
    [Fact]
    public void NoEdgeOfAPatchWithoutASurfaceIsCut()
    {
        var faces = Turned(ExactSurface.Cylinder(O, X, Y, Z, 1)!, (1, 0), (1, 2), 8);
        faces[3].Surface = null;

        var refined = SurfaceRefinement.Refine(faces);

        Assert.Equal(0, OpenEdges(Triangles(refined)));
        Assert.Contains(faces[3], refined);
        Assert.True(refined.Count > faces.Count);
    }

    // A face on a plane of the file whose corners are not in one plane gives its edges no plane to stay on: it stays as it is.
    [Fact]
    public void AFaceWhoseCornersAreNotInOnePlaneIsNotTakenForAFlatOne()
    {
        var faces = Turned(ExactSurface.Cylinder(O, X, Y, Z, 1)!, (1, 0), (1, 2), 8);
        double[] Top(int i) => [Math.Cos(Math.PI * i / 4), Math.Sin(Math.PI * i / 4), i % 2 == 0 ? 2 : 2.1];
        for (int i = 0; i < 8; i++)
            faces[i] = Patch(faces[i].Surface, faces[i].OuterVertices![0], faces[i].OuterVertices![1], Top(i + 1), Top(i));
        var cap = Flat([.. Enumerable.Range(0, 8).Select(Top)]);
        faces[8] = cap;

        var refined = SurfaceRefinement.Refine(faces);

        Assert.Contains(cap, refined);
        Assert.Equal(0, OpenEdges(Triangles(refined)));
    }

    // A patch of a surface of revolution has its corners in one plane. Placed from a nested symbol or cut, it can come without
    // its surface and without its mark: it is not a flat face, and its neighbours are not cut along it on that plane.
    [Fact]
    public void ACurvedPatchWhoseCornersAreInOnePlaneIsNotTakenForAFlatFace()
    {
        var faces = QuarterTorus();
        var bare = faces[9];
        bare.Surface = null;
        bare.CurvedSurface = false;

        var refined = SurfaceRefinement.Refine(faces);

        Assert.Contains(bare, refined);
        Assert.Equal(0, OpenEdges(Triangles(refined)));
    }

    // A sliver of the file whose corners come together on the surfaces has no area left. Cut along its edges it would fold
    // onto itself, and its triangles would span the chord that its neighbours have left for the arc.
    [Fact]
    public void APatchLeftWithTwoCornersIsDropped()
    {
        var cylinder = ExactSurface.Cylinder(O, X, Y, Z, 1)!;
        var faces = Turned(cylinder, (1, 0), (1, 2), 8);
        var side = faces[0].OuterVertices!;
        double[] from = side[0], to = side[2];
        faces[0] = Patch(cylinder, side[0], side[1], side[2]);
        faces.Insert(1, Patch(cylinder, from, from, to, to));
        faces.Insert(2, Patch(cylinder, side[0], side[2], side[3]));

        var triangles = Triangles(SurfaceRefinement.Refine(faces));

        Assert.Equal(0, OpenEdges(triangles));
        Assert.DoesNotContain(triangles, t => t.Any(p => Same(p, from)) && t.Any(p => Same(p, to)));

        static bool Same(double[] a, double[] b) => Math.Abs(a[0] - b[0]) + Math.Abs(a[1] - b[1]) + Math.Abs(a[2] - b[2]) < 1e-5;
    }

    // A sphere is a circle about a point of the axis turned about it: its other half plane holds the same circle. A point must
    // not be told to stand on one or the other by the noise of its numbers, or two near points look half a turn apart.
    [Theory]
    [InlineData(1 - 1e-12)]
    [InlineData(1 + 1e-12)]
    public void APointOfASphereStandsAtItsOwnAngle(double noise)
    {
        // The centre of the profile circle is a little off the axis, as a file stores it.
        var sphere = ExactSurface.RevolvedCircle(O, X, Y, Z, 3.5e-15, 0, 1)!;

        Assert.True(sphere.TryLocate([0.6 * noise, 0, 0.8 * noise], out _, out _, out double turn, out double along));

        Assert.Equal(0, turn, 1e-9);
        Assert.Equal(Math.Atan2(0.8, 0.6), along, 1e-9);
    }

    // The apex of a cone has no angle about the axis: the straight sides that end there are not cut for the turn of the cone.
    // A file can leave it a hair beside the axis, where its angle would be the noise of its numbers.
    [Theory]
    [InlineData(0)]
    [InlineData(1e-8)]
    public void TheSidesOfAConeAreNotCutTowardsItsApex(double beside)
    {
        const double half = Math.PI / 6;
        var cone = ExactSurface.Cone(O, X, Y, Z, half)!;
        double[] Rim(int i) => [Math.Sin(half) * Math.Cos(Math.PI / 3 * i), Math.Sin(half) * Math.Sin(Math.PI / 3 * i), Math.Cos(half)];
        var faces = Enumerable.Range(0, 6).Select(i => Patch(cone, [0, beside, 0], Rim(i + 1), Rim(i))).ToList();
        faces.Add(Flat([.. Enumerable.Range(0, 6).Select(Rim)]));

        var triangles = Triangles(SurfaceRefinement.Refine(faces));

        Assert.Equal(0, OpenEdges(triangles));
        Assert.Equal(97, Corners(triangles).Count);
    }

    private static List<double[]> Corners(IEnumerable<double[][]> triangles) => triangles.SelectMany(t => t)
        .DistinctBy(p => (Math.Round(p[0], 4), Math.Round(p[1], 4), Math.Round(p[2], 4))).ToList();

    [Fact]
    public void FacesWithoutACurvedSurfaceAreLeftAsTheyAre()
    {
        var faces = Turned(ExactSurface.Cylinder(O, X, Y, Z, 1)!, (1, 0), (1, 2), 8);
        foreach (var face in faces) face.Surface = null;

        Assert.Same(faces, SurfaceRefinement.Refine(faces));
    }

    [Fact]
    public void TheNormalsOfACurvedPatchAreThoseOfItsSurface()
    {
        var faces = Turned(ExactSurface.Cylinder(O, X, Y, Z, 1)!, (1, 0), (1, 2), 8);

        var mesh = Assert.Single(ElementMeshes.Triangulate(faces, _ => 0, smoothNormals: true).Meshes);

        int side = 0;
        for (int v = 0; v < mesh.Positions.Length / 3; v++)
        {
            if (Math.Abs(mesh.Normals[3 * v + 2]) > 0.5) continue; // a cap
            side++;
            Assert.Equal((double)mesh.Positions[3 * v], mesh.Normals[3 * v], 1e-6);
            Assert.Equal((double)mesh.Positions[3 * v + 1], mesh.Normals[3 * v + 1], 1e-6);
        }
        Assert.Equal(32, side);
    }

    // At its apex a cone has a different normal along every side: the corner of a side takes the normal of the side itself,
    // not that of whichever side the numbers name at the axis.
    [Fact]
    public void TheApexOfAConeTakesTheNormalOfItsFace()
    {
        const double half = Math.PI / 6;
        var cone = ExactSurface.Cone(O, X, Y, Z, half)!;
        double[] Rim(int i) => [Math.Sin(half) * Math.Cos(Math.PI / 3 * i), Math.Sin(half) * Math.Sin(Math.PI / 3 * i), Math.Cos(half)];
        var faces = Enumerable.Range(0, 6).Select(i => Patch(cone, [0, 0, 0], Rim(i + 1), Rim(i))).ToList();

        var mesh = Assert.Single(ElementMeshes.Triangulate(faces, _ => 0, smoothNormals: true).Meshes);

        var apices = Enumerable.Range(0, mesh.Indices.Length)
            .Where(i => Enumerable.Range(0, 3).All(k => mesh.Positions[3 * mesh.Indices[i] + k] == 0)).ToList();
        Assert.Equal(6, apices.Count);
        Assert.All(apices, i => Assert.True(
            Enumerable.Range(0, 3).Sum(k => mesh.Normals[3 * mesh.Indices[i] + k] * faces[i / 3].Normal[k]) > 1 - 1e-6));
    }

    // At the pole of a sphere the normal is along the axis, the same from every side: it is the normal of the surface.
    [Fact]
    public void ThePoleOfASphereKeepsTheNormalOfTheSurface()
    {
        var sphere = ExactSurface.RevolvedCircle(O, X, Y, Z, 0, 0, 1)!;
        var faces = new List<GeoFace> { Patch(sphere, [0, 0, 1], [0.6, 0, 0.8], [0, 0.6, 0.8]) };

        var mesh = Assert.Single(ElementMeshes.Triangulate(faces, _ => 0, smoothNormals: true).Meshes);

        int pole = Enumerable.Range(0, mesh.Positions.Length / 3).Single(v => mesh.Positions[3 * v + 2] == 1);
        Assert.Equal(1, (double)mesh.Normals[3 * pole + 2], 1e-6);
    }

    // A real family of pipe fittings, read from the file: every round face has its surface, and showing it cuts the body finer
    // without opening a crack that the faces of the file do not have.
    [SkippableFact]
    public void TheRoundFacesOfARealFittingAreCutOnTheirSurfacesWithoutNewCracks()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/cast-iron-bend.rfa"),
            new RvtReaderOptions { R22Layout = true, FineCircularEdges = true });

        var coarse = ElementMeshes.Extract(document);
        var smooth = ElementMeshes.Extract(document, new ElementMeshOptions { SmoothFamilySurfaces = true });

        var curved = document.RawData.Elements.Where(element => element.Geometry != null)
            .SelectMany(element => element.Geometry!.Faces).Where(face => face.CurvedSurface).ToList();
        Assert.NotEmpty(curved);
        Assert.All(curved, face => Assert.NotNull(face.Surface));
        var before = coarse.Elements.SelectMany(element => element.Meshes).SelectMany(Triangles).ToList();
        var after = smooth.Elements.SelectMany(element => element.Meshes).SelectMany(Triangles).ToList();
        Assert.True(after.Count > 2 * before.Count, $"{before.Count} triangles stayed {after.Count}");
        Assert.True(OpenEdges(after) <= 4 * OpenEdges(before), $"open edges {OpenEdges(before)} became {OpenEdges(after)}");
        // No triangle of the shape shown turns from its surface by more than the widest angle left uncut.
        foreach (var mesh in smooth.Elements.SelectMany(element => element.Meshes))
            for (int t = 0; t < mesh.Indices.Length; t += 3)
            {
                var p = Enumerable.Range(0, 3).Select(c => Enumerable.Range(0, 3).Select(k => (double)mesh.Positions[3 * mesh.Indices[t + c] + k]).ToArray()).ToArray();
                double[] a = [p[1][0] - p[0][0], p[1][1] - p[0][1], p[1][2] - p[0][2]], b = [p[2][0] - p[0][0], p[2][1] - p[0][1], p[2][2] - p[0][2]];
                double[] n = [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
                double length = Math.Sqrt(n[0] * n[0] + n[1] * n[1] + n[2] * n[2]);
                if (length < 1e-8) continue;
                for (int c = 0; c < 3; c++)
                {
                    int v = mesh.Indices[t + c];
                    double dot = (n[0] * mesh.Normals[3 * v] + n[1] * mesh.Normals[3 * v + 1] + n[2] * mesh.Normals[3 * v + 2]) / length;
                    Assert.True(dot > Math.Cos(8 * Math.PI / 180), $"a triangle turns {Math.Acos(Math.Clamp(dot, -1, 1)) * 180 / Math.PI:F1} degrees from its surface");
                }
            }
    }
}
