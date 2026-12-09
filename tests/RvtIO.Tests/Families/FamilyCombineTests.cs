using RvtIO.Families;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>The shape of solid forms joined and voids cut out of them. Every result is closed (each side of a face is a side of
/// another, run the other way), and its outlines run counter-clockwise about its normals, its holes clockwise.</summary>
public class FamilyCombineTests
{
    // A prism over a counter-clockwise polygon of the plane across the axis, from one position along it to another.
    private static List<GeoFace> Prism(IReadOnlyList<(double U, double V)> polygon, double from, double to, int axis = 2,
        int style = 0)
    {
        double[] At((double U, double V) corner, double along)
        {
            var point = new double[3];
            point[axis] = along;
            point[(axis + 1) % 3] = corner.U;
            point[(axis + 2) % 3] = corner.V;
            return point;
        }
        var faces = new List<GeoFace>
        {
            Face([.. polygon.Select(corner => At(corner, to))], style),
            Face([.. polygon.Reverse().Select(corner => At(corner, from))], style),
        };
        for (int i = 0; i < polygon.Count; i++)
        {
            var (a, b) = (polygon[i], polygon[(i + 1) % polygon.Count]);
            faces.Add(Face([At(a, from), At(b, from), At(b, to), At(a, to)], style));
        }
        return faces;
    }

    // A face that looks the way its outline runs counter-clockwise about.
    private static GeoFace Face(List<double[]> ring, int style = 0)
    {
        var (x, y, z) = Newell(ring);
        double length = Math.Sqrt(x * x + y * y + z * z);
        return new((double[])ring[0].Clone(), [x / length, y / length, z / length]) { OuterVertices = ring, RenderStyleId = style };
    }

    private static List<GeoFace> Box(double x0, double y0, double z0, double x1, double y1, double z1, int style = 0) =>
        Prism([(x0, y0), (x1, y0), (x1, y1), (x0, y1)], z0, z1, style: style);

    private static List<(double, double)> Circle(int facets, double radius) =>
        [.. Enumerable.Range(0, facets).Select(i => (radius * Math.Cos(2 * Math.PI * i / facets), radius * Math.Sin(2 * Math.PI * i / facets)))];

    private static (double X, double Y, double Z) Newell(IReadOnlyList<double[]> ring)
    {
        double x = 0, y = 0, z = 0;
        for (int i = 0; i < ring.Count; i++)
        {
            double[] a = ring[i], b = ring[(i + 1) % ring.Count];
            x += (a[1] - b[1]) * (a[2] + b[2]);
            y += (a[2] - b[2]) * (a[0] + b[0]);
            z += (a[0] - b[0]) * (a[1] + b[1]);
        }
        return (x / 2, y / 2, z / 2);
    }

    private static IEnumerable<List<double[]>> Loops(GeoFace face) => new[] { face.OuterVertices! }.Concat(face.InnerVertices ?? []);

    private static double Volume(IEnumerable<GeoFace> faces)
    {
        double volume = 0;
        foreach (var loop in faces.SelectMany(Loops))
            for (int i = 1; i + 1 < loop.Count; i++)
            {
                double[] a = loop[0], b = loop[i], c = loop[i + 1];
                volume += (a[0] * (b[1] * c[2] - b[2] * c[1]) - a[1] * (b[0] * c[2] - b[2] * c[0]) + a[2] * (b[0] * c[1] - b[1] * c[0])) / 6;
            }
        return volume;
    }

    private static double Area(IEnumerable<GeoFace> faces) => faces.Sum(face => Loops(face).Sum(loop =>
    {
        var (x, y, z) = Newell(loop);
        return x * face.Normal[0] + y * face.Normal[1] + z * face.Normal[2];
    }));

    [Fact]
    public void AWallOfACutWhereSolidsOfTwoStylesOverlapIsNotTold() => Assert.Null(FamilyCombine.Join(
        [Box(0, 0, 0, 4, 4, 1, style: 7), Box(0, 0, 0.5, 4, 4, 2, style: 8)], [Box(1.5, 1.5, -1, 2.5, 2.5, 3)], Material));

    // A pocket in the top of one solid under another: its ceiling is a face of the other, whichever is listed first.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACeilingOfACutTakesTheStyleOfTheSolidOverIt(bool upperFirst)
    {
        var lower = Box(0, 0, 0, 4, 4, 1, style: 7);
        var upper = Box(0, 0, 1, 4, 4, 2, style: 8);

        var faces = Join(upperFirst ? [upper, lower] : [lower, upper], Box(1, 1, 0.5, 2, 2, 1));

        var ceiling = Assert.Single(faces, face => face.Normal[2] < 0 && Math.Abs(face.OuterVertices![0][2] - 1) < 1e-9);
        Assert.Equal(8, ceiling.RenderStyleId);
    }

    // A thin round hole that touches a side from inside: facets there are too near the side to tell, and what cannot be closed
    // is not drawn.
    [Theory]
    [InlineData(0.02)]
    [InlineData(0.05)]
    [InlineData(0.5)]
    public void ARoundHoleThatTouchesASideIsClosedOrNotTold(double radius)
    {
        var hole = Prism([.. Circle(720, radius).Select(corner => (corner.Item1 + radius, corner.Item2 + 2))], -1, 2);

        var faces = FamilyCombine.Join([Box(0, 0, 0, 4, 4, 1)], [hole], Material);

        if (faces != null) AssertClosed(faces);
    }

    // A blind round hole as wide as the plate is thick touches two faces along lines that part nothing off them.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ABlindHoleThatTouchesTwoFacesIsCut(double at)
    {
        const int Facets = 720;
        double disc = 0.25 * Facets / 2.0 * Math.Sin(2 * Math.PI / Facets), around = Facets * Math.Sin(Math.PI / Facets);
        var hole = Prism([.. Circle(Facets, 0.5).Select(corner => (corner.Item1 + at, corner.Item2 + 0.5))], 0.5, 2, axis: 0);

        var faces = Join([Box(0, 0, 0, 3, 3, 1)], hole);

        AssertShape(faces, 9 - 1.5 * disc, 30 + 1.5 * around + 2 * disc);
        Assert.Equal(8 + Facets, faces.Count);
    }

    // A void that touches a face in a point leaves the face whole, also where the point is the middle of a triangle of it.
    [Fact]
    public void VoidsThatTouchFacesInAPointLeaveThemWhole()
    {
        // A pyramid with its tip in a side of the cube from 0 to 3, reaching 0.3 into it.
        static List<GeoFace> Pyramid(int axis, bool far, double u, double v)
        {
            double[] At(double du, double dv, double depth)
            {
                var point = new double[3];
                point[axis] = far ? 3 - depth : depth;
                point[(axis + 1) % 3] = u + du;
                point[(axis + 2) % 3] = v + dv;
                return point;
            }
            double[][] square = [At(-0.1, -0.1, 0.3), At(0.1, -0.1, 0.3), At(0.1, 0.1, 0.3), At(-0.1, 0.1, 0.3)];
            var rings = Enumerable.Range(0, 4).Select(i => new List<double[]> { square[(i + 1) % 4], square[i], At(0, 0, 0) })
                .Append([.. square]).ToList();
            if (far) rings.ForEach(ring => ring.Reverse()); // the mirror image turns every face over
            return [.. rings.Select(ring => Face(ring))];
        }

        var faces = Join([Box(0, 0, 0, 3, 3, 3)], Pyramid(0, false, 2, 2), Pyramid(0, true, 1, 2), Pyramid(1, false, 2, 1),
            Pyramid(1, true, 2, 2), Pyramid(2, false, 1, 1), Pyramid(2, true, 1, 2));

        AssertShape(faces, 27 - 6 * 0.004, 54 + 6 * (0.04 + 0.4 * Math.Sqrt(0.1)));
        Assert.Equal(36, faces.Count);
    }

    // The faces of a form close on one another, so no cut is refused for what a form is.
    [Theory]
    [InlineData("Pi")]
    [InlineData("Frame")]
    [InlineData("Rounded")]
    [InlineData("Capped")]
    [InlineData("Round")]
    [InlineData("Bent")]
    [InlineData("Elbow")]
    [InlineData("Turned")]
    public void ASweepIsClosedAsCut(string name)
    {
        var model = SyntheticSweep.Built(name switch
        {
            "Pi" => SyntheticSweep.Pi(), "Frame" => SyntheticSweep.Frame(), "Rounded" => SyntheticSweep.Rounded(),
            "Capped" => SyntheticSweep.Capped(), "Round" => SyntheticSweep.Round(), "Bent" => SyntheticSweep.Bent(),
            "Elbow" => SyntheticSweep.Elbow(), _ => SyntheticSweep.Turned(),
        });

        Assert.NotEmpty(Join([FamilyCombine.Shape(model, SyntheticSweep.Sweep, [.. model.Variables.Select(v => v.Stored)], 720)]));
    }

    // A cone: its profile touches the axis along a side and meets it in the tip.
    [Fact]
    public void ARevolutionThatReachesItsAxisIsClosedAsCut()
    {
        var model = new FamilyModel([new(0, true), new(1, true), new(0, true), new(2, true)], [], [])
        {
            Revolutions = [new(50, [[new(0, 0, 2), new(1, 0, 2), new(0, 0, 3)]], 2, 1, 0, 0, new Dictionary<FamilyFaceKey, int>(), null, null)],
        };

        Assert.NotEmpty(Join([FamilyCombine.Shape(model, 50, [0, 1, 0, 2], 720)]));
    }

    // The material of a face of these tests is the number of its style.
    private static int Material(GeoFace face) => face.RenderStyleId ?? 0;

    private static List<GeoFace> Join(IReadOnlyList<List<GeoFace>> solids, params List<GeoFace>[] voids)
    {
        var result = FamilyCombine.Join(solids, voids, Material);
        Assert.NotNull(result);
        AssertClosed(result);
        return result;
    }

    private static void AssertClosed(List<GeoFace> result)
    {
        static string Point(double[] p) => string.Join(' ', p.Select(value => (Math.Round(value, 6) + 0.0).ToString("R")));
        var sides = new Dictionary<(string, string), int>();
        foreach (var face in result)
        {
            var outer = Newell(face.OuterVertices!);
            Assert.True(outer.X * face.Normal[0] + outer.Y * face.Normal[1] + outer.Z * face.Normal[2] > 0, "an outline runs the wrong way");
            foreach (var hole in face.InnerVertices ?? [])
            {
                var inner = Newell(hole);
                Assert.True(inner.X * face.Normal[0] + inner.Y * face.Normal[1] + inner.Z * face.Normal[2] < 0, "a hole runs the wrong way");
            }
            foreach (var loop in Loops(face))
                for (int i = 0; i < loop.Count; i++)
                {
                    var (a, b) = (Point(loop[i]), Point(loop[(i + 1) % loop.Count]));
                    sides[(a, b)] = sides.GetValueOrDefault((a, b)) + 1;
                }
        }
        Assert.All(sides, side => Assert.Equal(side.Value, sides.GetValueOrDefault((side.Key.Item2, side.Key.Item1))));
    }

    private static void AssertShape(List<GeoFace> faces, double volume, double area)
    {
        Assert.Equal(volume, Volume(faces), 6);
        Assert.Equal(area, Area(faces), 6);
    }

    [Fact]
    public void AVoidThroughASolidLeavesAHole()
    {
        var faces = Join([Box(0, 0, 0, 4, 4, 1)], Box(1.5, 1.5, -1, 2.5, 2.5, 2));

        AssertShape(faces, 15, 50);
        Assert.Equal(10, faces.Count);
        Assert.Equal(2, faces.Count(face => face.InnerVertices is { Count: 1 }));
    }

    [Fact]
    public void AVoidFlushWithAFaceLeavesAPocketOpenAtIt()
    {
        var faces = Join([Box(0, 0, 0, 4, 4, 2, style: 7)], Box(1, 1, 1, 2, 2, 2, style: 8));

        AssertShape(faces, 31, 68);
        Assert.Equal(11, faces.Count);
        // The walls and the floor of the pocket are faces of the void, turned over, in the style of the solid they bound.
        Assert.All(faces, face => Assert.Equal(7, face.RenderStyleId));
    }

    [Fact]
    public void AWallOfACutTakesTheStyleOfTheSolidItBounds()
    {
        var faces = Join([Box(0, 0, 0, 4, 4, 1, style: 7), Box(0, 0, 1, 4, 4, 2, style: 8)], Box(1.5, 1.5, -1, 2.5, 2.5, 3, style: 9));

        AssertShape(faces, 30, 70);
        Assert.Equal(9, faces.Count(face => face.RenderStyleId == 7));
        Assert.Equal(9, faces.Count(face => face.RenderStyleId == 8));
    }

    [Fact]
    public void AWallOfACutThroughASolidOfTwoStylesIsNotTold()
    {
        var solid = Box(0, 0, 0, 4, 4, 1, style: 7);
        solid[0].RenderStyleId = 8;

        Assert.Null(FamilyCombine.Join([solid], [Box(1.5, 1.5, -1, 2.5, 2.5, 2)], Material));
        // Styles of one material are alike.
        Assert.NotNull(FamilyCombine.Join([solid], [Box(1.5, 1.5, -1, 2.5, 2.5, 2)], _ => 1));
        // Nothing of the cut bounds it: no style is asked for.
        Assert.NotNull(FamilyCombine.Join([solid], [Box(9, 9, 9, 10, 10, 10)], Material));
    }

    [Fact]
    public void AVoidFlushWithASideLeavesAPocketInIt() =>
        AssertShape(Join([Box(0, 0, 0, 2, 2, 2)], Box(0, 0.5, 0.5, 1, 1.5, 1.5)), 7, 28);

    [Fact]
    public void AVoidOverACornerTakesItAway() => AssertShape(Join([Box(0, 0, 0, 2, 2, 2)], Box(1, 1, 1, 3, 3, 3)), 7, 24);

    [Theory]
    [InlineData(5)]
    [InlineData(2)] // flush with a face from outside
    public void AVoidOutsideASolidLeavesItWhole(double at)
    {
        var faces = Join([Box(0, 0, 0, 2, 2, 2)], Box(at, 0, 0, at + 1, 2, 2));

        AssertShape(faces, 8, 24);
        Assert.Equal(6, faces.Count);
    }

    [Fact]
    public void AVoidInsideASolidIsACavity() => AssertShape(Join([Box(0, 0, 0, 4, 4, 4)], Box(1, 1, 1, 3, 3, 3)), 56, 120);

    [Fact]
    public void AVoidAcrossASolidParts() => AssertShape(Join([Box(0, 0, 0, 3, 1, 1)], Box(1, -1, -1, 2, 2, 2)), 2, 12);

    [Fact]
    public void AVoidThatHoldsASolidTakesAllOfIt() => Assert.Empty(Join([Box(1, 1, 1, 2, 2, 2)], Box(0, 0, 0, 3, 3, 3)));

    [Fact]
    public void AVoidAsLargeAsASolidTakesAllOfIt() => Assert.Empty(Join([Box(0, 0, 0, 2, 2, 2)], Box(0, 0, 0, 2, 2, 2)));

    [Fact]
    public void SolidsThatOverlapAreOneShape() => AssertShape(Join([Box(0, 0, 0, 2, 2, 2), Box(1, 1, 1, 3, 3, 3)]), 15, 42);

    [Fact]
    public void SolidsThatTouchLoseTheFaceBetween() => AssertShape(Join([Box(0, 0, 0, 1, 1, 1), Box(0, 0, 1, 1, 1, 2)]), 2, 10);

    [Fact]
    public void ASolidTwiceIsThatSolid()
    {
        var faces = Join([Box(0, 0, 0, 2, 2, 2), Box(0, 0, 0, 2, 2, 2)]);

        AssertShape(faces, 8, 24);
        Assert.Equal(6, faces.Count);
    }

    [Fact]
    public void VoidsThatOverlapCutTheirUnion() =>
        AssertShape(Join([Box(0, 0, 0, 4, 4, 4)], Box(1, 1, -1, 3, 2, 5), Box(2, 1, -1, 3.5, 2, 5)), 54,
            96 - 2 * 2.5 + 4 * (2 * 2.5 + 2 * 1));

    [Fact]
    public void ASlantedVoidIsCutOut() =>
        AssertShape(Join([Box(0, 0, 0, 4, 4, 1)], Prism([(1, 1), (3, 1), (2, 3)], -1, 2)), 14,
            2 * 14 + 16 + 2 + 2 * Math.Sqrt(5));

    [Fact]
    public void ARoundHoleIsCut()
    {
        const int Facets = 720;
        double disc = Facets / 2.0 * Math.Sin(2 * Math.PI / Facets), around = Facets * 2 * Math.Sin(Math.PI / Facets);

        var faces = Join([Box(-2, -2, 0, 2, 2, 1)], Prism(Circle(Facets, 1), -1, 2));

        AssertShape(faces, 16 - disc, 2 * (16 - disc) + 16 + around);
        Assert.Equal(6 + Facets, faces.Count);
    }

    // Sides that lie along one another at a slant are in one line only to the last digits of their coordinates.
    [Fact]
    public void SolidsFlushAlongSlantedSidesAreOneShape()
    {
        for (int step = 1; step <= 60; step++)
        {
            double cos = Math.Cos(0.11 * step), sin = Math.Sin(0.11 * step);
            List<GeoFace> Slanted(double from, double to, double top) => Prism(
                [.. new[] { (from, 0.0), (to, 0.0), (to, 2.0), (from, 2.0) }
                    .Select(corner => (0.3 + cos * corner.Item1 - sin * corner.Item2, 0.7 + sin * corner.Item1 + cos * corner.Item2))],
                0, top);

            var faces = Join([Slanted(0, 3, 1), Slanted(1, 4, 2)]);

            AssertShape(faces, 14, 38);
        }
    }

    // A hexagon with its corners taken off by a ring whose inner side is a cone, as a nut has them.
    [Fact]
    public void ACornerRingWithAConeCutsAHexagon()
    {
        const int Sides = 24;
        var hexagon = Prism(Circle(6, 1), 0, 1);
        double[] At(double radius, double z, int i) => [radius * Math.Cos(2 * Math.PI * i / Sides), radius * Math.Sin(2 * Math.PI * i / Sides), z];
        GeoFace Face(params double[][] ring)
        {
            var (x, y, z) = Newell(ring);
            double length = Math.Sqrt(x * x + y * y + z * z);
            return new((double[])ring[0].Clone(), [x / length, y / length, z / length]) { OuterVertices = [.. ring] };
        }
        // The section of the ring: (0.8, 1.2), (1.2, 1.2), (1.2, 0).
        var ring = Enumerable.Range(0, Sides).SelectMany(i => new[]
        {
            Face(At(0.8, 1.2, i), At(1.2, 1.2, i), At(1.2, 1.2, i + 1), At(0.8, 1.2, i + 1)),
            Face(At(1.2, 1.2, i), At(1.2, 0, i), At(1.2, 0, i + 1), At(1.2, 1.2, i + 1)),
            Face(At(1.2, 0, i), At(0.8, 1.2, i), At(0.8, 1.2, i + 1), At(1.2, 0, i + 1)),
        }).ToList();

        double cut = Volume(Join([hexagon], ring));

        Assert.Equal(Volume(Join([hexagon, ring])) - Volume(ring), cut, 6);
        Assert.InRange(cut, 0.95 * Volume(hexagon), 0.999 * Volume(hexagon));
    }

    // A plate with a round hole as the file stores it: the walls of the hole curved, and cut finer than the form of the void.
    private static List<GeoFace> StoredPlate(int facets)
    {
        var faces = Join([Box(-2, -2, 0, 2, 2, 1)], Prism(Circle(facets, 1), -1, 2));
        foreach (var face in faces.Where(face => Math.Abs(face.Normal[2]) < 0.5 && face.OuterVertices!.All(p => p[0] * p[0] + p[1] * p[1] < 2)))
            face.CurvedSurface = true;
        return faces;
    }

    [Fact]
    public void ACutShapeIsTheStoredOneHoweverFinelyItsRoundsAreCut() =>
        Assert.True(FamilySavedState.SameCut(Join([Box(-2, -2, 0, 2, 2, 1)], Prism(Circle(18, 1), -1, 2)), StoredPlate(48)));

    [Fact]
    public void ACutShapeIsNotTheStoredOneWithoutItsRoundHole()
    {
        Assert.False(FamilySavedState.SameCut(Box(-2, -2, 0, 2, 2, 1), StoredPlate(48)));
        // A hole that the stored shape does not have shows the same way.
        var whole = Box(-2, -2, 0, 2, 2, 1);
        whole[2].CurvedSurface = true;
        Assert.False(FamilySavedState.SameCut(Join([Box(-2, -2, 0, 2, 2, 1)], Prism(Circle(18, 1), -1, 2)), whole));
    }

    [Fact]
    public void ACutShapeOfFlatFacesIsTheStoredOneOnlyWithTheSameFaces()
    {
        var stored = Join([Box(0, 0, 0, 4, 4, 2)], Box(1, 1, 1, 2, 2, 2));

        Assert.True(FamilySavedState.SameCut(Join([Box(0, 0, 0, 4, 4, 2)], Box(1, 1, 1, 2, 2, 3)), stored));
        // Deeper, wider, and not cut at all.
        Assert.False(FamilySavedState.SameCut(Join([Box(0, 0, 0, 4, 4, 2)], Box(1, 1, 0.5, 2, 2, 2)), stored));
        Assert.False(FamilySavedState.SameCut(Join([Box(0, 0, 0, 4, 4, 2)], Box(1, 1, 1, 2.5, 2, 2)), stored));
        Assert.False(FamilySavedState.SameCut(Box(0, 0, 0, 4, 4, 2), stored));
    }

    // The builder turns the ends of a round extrusion inward, as the file stores them; the cut needs them looking out.
    [Fact]
    public void ARoundExtrusionIsCutAsTheSolidItIs()
    {
        // Variables: 0 the middle and the floor, 1 and 2 the sides of the plate, 3 and 4 the ends of the radius, 5 and 6 the ends
        // of the form that goes through, 7 and 8 the sides of the square.
        var variables = new[] { 0.0, -2, 2, 1, -1, -1, 2, -0.5, 0.5 }.Select(value => new FamilyVariable(value, true)).ToArray();
        FamilyArcSegment?[] halves = [new(0, 0, 3, 1, 0, 2, 12), new(0, 0, 3, 1, 2, 2, 12)];
        FamilyExtrusion Round(int id, int from, int to) => new(id, [[new(3, 0, 0), new(4, 0, 0)]], 2, from, to,
            new Dictionary<FamilyFaceKey, int>(), null, null, [halves]);
        FamilyExtrusion Square(int id, int low, int high, int from, int to) => new(id,
            [[new(low, low, 0), new(high, low, 0), new(high, high, 0), new(low, high, 0)]], 2, from, to,
            new Dictionary<FamilyFaceKey, int>(), null, null);
        var model = new FamilyModel(variables, [], [Square(1, 1, 2, 0, 3), Round(2, 5, 6), Round(3, 0, 3), Square(4, 7, 8, 5, 6)]);
        var positions = variables.Select(variable => variable.Stored).ToArray();
        double disc = 12 * Math.Sin(2 * Math.PI / 24);
        List<GeoFace> Shape(int form) => FamilyCombine.Shape(model, form, positions, 0);

        Assert.Equal(16 - disc, Volume(Join([Shape(1)], Shape(2))), 6);
        Assert.Equal(disc - 1, Volume(Join([Shape(3)], Shape(4))), 6);
    }

    // The union of two shapes is the one less the other, and the other.
    [Fact]
    public void RodsThatCrossAreOneShape()
    {
        var upright = Prism(Circle(24, 1), -3, 3);
        var level = Prism(Circle(18, 0.6), -3, 3, axis: 0);

        double joined = Volume(Join([upright, level]));
        double cut = Volume(Join([upright], level));

        Assert.Equal(cut + Volume(level), joined, 6);
        Assert.InRange(joined, Volume(upright), Volume(upright) + Volume(level));
    }
}
