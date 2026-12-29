using RvtIO.Families;
using RvtIO.Internal;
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

    // A solid whose corner stands out of a sloped side by less than the distance the sides of a face are asked at: the pieces
    // there are thinner than that and are lost, and the corners around the loss differ by less than a wall can be thick.
    [Theory]
    [InlineData(3e-7)]
    [InlineData(-3e-7)]
    public void ACornerThatStandsOutOfASlopedSideByAHairIsOneWithIt(double standing)
    {
        var wedge = Prism([(0, 0), (10, 0), (10, 5), (0, 10)], 0, 12, axis: 0);
        var block = Prism([(2, 1), (8, 1), (8, 6 + standing), (2, 8)], 6, 12, axis: 0);

        var faces = Join([wedge, block]);

        AssertClosed(faces);
        Assert.Equal(6, faces.Count);
        Assert.Equal(900, Volume(faces), 4);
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

    // The corners of the file are on the curve, and a cut finely enough holds them; a hole of another size does not.
    [Fact]
    public void TheCornersOfAStoredRoundHoleLieOnTheFinelyCutHoleOnlyWhereItIsTheSameHole()
    {
        var stored = StoredPlate(48);

        Assert.InRange(FamilySavedState.Farthest(Join([Box(-2, -2, 0, 2, 2, 1)], Prism(Circle(720, 1), -1, 2)), stored), 0, FamilySavedState.CornerSlack);
        Assert.True(FamilySavedState.Farthest(Join([Box(-2, -2, 0, 2, 2, 1)], Prism(Circle(720, 1.05), -1, 2)), stored) > FamilySavedState.CornerSlack);
    }

    // The file keeps, inside a shape, the remnant of a seam as a face a few micrometres wide: it draws nothing, so a corner of it
    // off the cut is no difference. A face as long and wider than a seam gap is one, and its corner is off the cut.
    [Theory]
    [InlineData(3e-6, true)]
    [InlineData(2e-4, false)]
    public void ACornerOfASeamSliverInsideTheShapeIsNoDifferenceButOneOfAWiderFaceIs(double width, bool near)
    {
        var plate = Box(-2, -2, 0, 2, 2, 1);
        plate.Add(Face([[0, 0, 0.2], [0, 0, 0.8], [width, 0, 0.8], [width, 0, 0.2]]));

        double far = FamilySavedState.Farthest(Box(-2, -2, 0, 2, 2, 1), plate);

        Assert.Equal(near, far <= FamilySavedState.CornerSlack);
    }

    // A plane that cuts a chord of a round wall leaves a corner on the chord, inside the curve. Where the file stores the curve
    // the corner is as far off the cut as the chord is off the curve; where it does not, nothing says it may be.
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void ACornerOnAChordOfAStoredCurveIsOnTheCutOnlyWhereTheFileStoresTheCurve(bool stored, bool near)
    {
        var plate = StoredPlate(24);
        var wall = plate.First(face => face.CurvedSurface);
        var ring = wall.OuterVertices!;
        int top = Enumerable.Range(0, ring.Count).First(i => ring[i][2] == 1 && ring[(i + 1) % ring.Count][2] == 1);
        var next = ring[(top + 1) % ring.Count];
        ring.Insert(top + 1, [(ring[top][0] + next[0]) / 2, (ring[top][1] + next[1]) / 2, 1]);
        if (stored) foreach (var face in plate.Where(face => face.CurvedSurface)) face.Surface = ExactSurface.Cylinder([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], 1);

        var far = FamilySavedState.Farthest(Join([Box(-2, -2, 0, 2, 2, 1)], Prism(Circle(720, 1), -1, 2)), plate);

        Assert.Equal(near, far <= FamilySavedState.CornerSlack);
    }

    // A plate with a round hole as the file stores it, a few facets to the hole, each with the cylinder it is cut from.
    private static List<GeoFace> StoredSurfacedPlate(int facets, double radius = 1)
    {
        var plate = StoredPlate(facets);
        foreach (var face in plate.Where(face => face.CurvedSurface)) face.Surface = ExactSurface.Cylinder([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], radius);
        return plate;
    }

    // The slack of a stored curve is what a corner cut out of a chord is off it, not what its widest chord is: a hole of another
    // size has every corner of the file off its cut however few facets the file draws it with.
    [Theory]
    [InlineData(8, 0.95)]
    [InlineData(8, 1.05)]
    [InlineData(6, 0.9)]
    [InlineData(12, 0.98)]
    public void AHoleOfAnotherSizeIsNotTheStoredOneHoweverFewFacetsTheFileDrawsItWith(int facets, double radius)
    {
        var stored = StoredSurfacedPlate(facets);
        var drawn = Join([Box(-2, -2, 0, 2, 2, 1)], Prism(Circle(720, radius), -1, 2));

        Assert.True(FamilySavedState.Farthest(drawn, stored) > FamilySavedState.CornerSlack
            || FamilySavedState.FarthestBeyond(drawn, stored) > FamilySavedState.CornerSlack);
    }

    // A sphere as facets: bands of quadrilaterals between two parallels, triangles at the poles; outwards counter-clockwise.
    private static List<GeoFace> Sphere(int bands, int around, double radius, bool stored)
    {
        double[] At(int band, int i) => band == 0 ? [0, 0, radius] : band == bands ? [0, 0, -radius]
            : [radius * Math.Sin(Math.PI * band / bands) * Math.Cos(2 * Math.PI * i / around),
               radius * Math.Sin(Math.PI * band / bands) * Math.Sin(2 * Math.PI * i / around), radius * Math.Cos(Math.PI * band / bands)];
        var surface = ExactSurface.RevolvedCircle([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], 0, 0, radius);
        var faces = new List<GeoFace>();
        for (int band = 0; band < bands; band++)
            for (int i = 0; i < around; i++)
            {
                int j = (i + 1) % around;
                List<double[]> ring = band == 0 ? [At(0, 0), At(1, i), At(1, j)] : band == bands - 1 ? [At(band, i), At(bands, 0), At(band, j)]
                    : [At(band, i), At(band + 1, i), At(band + 1, j), At(band, j)];
                // Outwards: the order above runs counter-clockwise seen from outside for z down the bands.
                var face = Face(ring);
                if (face.Normal[0] * ring[0][0] + face.Normal[1] * ring[0][1] + face.Normal[2] * ring[0][2] < 0)
                {
                    ring.Reverse();
                    face = Face(ring);
                }
                face.CurvedSurface = true;
                if (stored) face.Surface = surface;
                faces.Add(face);
            }
        return faces;
    }

    // A round shape of curved faces only has no flat face to say its size: only its corners and its chords do.
    [Theory]
    [InlineData(0.98)]
    [InlineData(1.02)]
    [InlineData(0.995)]
    public void ASphereOfAnotherSizeIsNotTheStoredOneHoweverCoarseTheFileDrawsIt(double radius)
    {
        var stored = Sphere(6, 12, 1, stored: true);
        var drawn = Sphere(120, 240, radius, stored: false);

        Assert.True(FamilySavedState.Farthest(drawn, stored) > FamilySavedState.CornerSlack
            || FamilySavedState.FarthestBeyond(drawn, stored) > FamilySavedState.CornerSlack);
    }

    [Fact]
    public void ASphereIsTheStoredOneWhereItIsTheSameSphere()
    {
        var stored = Sphere(6, 12, 1, stored: true);
        var drawn = Sphere(120, 240, 1, stored: false);

        Assert.InRange(FamilySavedState.Farthest(drawn, stored), 0, FamilySavedState.CornerSlack);
        Assert.InRange(FamilySavedState.FarthestBeyond(drawn, stored), 0, FamilySavedState.CornerSlack);
    }

    // A notch in the wall that is shallower than the chord of the file is off its curve is no part of the stored shape, though its
    // points are nearer the chords than the chords are off the curve.
    [Theory]
    [InlineData(1.03)]
    [InlineData(1.06)]
    public void ANotchInAStoredRoundWallShallowerThanItsChordIsShown(double depth)
    {
        var stored = StoredSurfacedPlate(8);
        var notch = new[] { (0.9, 0.05), (depth, 0.05), (depth, 0.07), (0.9, 0.07) };
        var drawn = Join([Box(-2, -2, 0, 2, 2, 1)], Prism(Circle(720, 1), -1, 2), Prism(notch, -1, 2));

        Assert.True(FamilySavedState.Farthest(drawn, stored) > FamilySavedState.CornerSlack
            || FamilySavedState.FarthestBeyond(drawn, stored) > FamilySavedState.CornerSlack);
    }

    [Fact]
    public void TheHoleOfAFewFacetsIsTheStoredOneWhereItIsTheSameHole()
    {
        var stored = StoredSurfacedPlate(8);
        var drawn = Join([Box(-2, -2, 0, 2, 2, 1)], Prism(Circle(720, 1), -1, 2));

        Assert.InRange(FamilySavedState.Farthest(drawn, stored), 0, FamilySavedState.CornerSlack);
        Assert.InRange(FamilySavedState.FarthestBeyond(drawn, stored), 0, FamilySavedState.CornerSlack);
    }

    // A pipe as the file stores it, its walls of 24 chords.
    private static List<GeoFace> StoredPipe()
    {
        var faces = Join([Prism(Circle(24, 1), 0, 2)], Prism(Circle(24, 0.8), -1, 3));
        foreach (var face in faces.Where(face => Math.Abs(face.Normal[2]) < 0.5)) face.CurvedSurface = true;
        return faces;
    }

    private static List<GeoFace> DrawnPipe() => Join([Prism(Circle(720, 1), 0, 2)], Prism(Circle(720, 0.8), -1, 3));

    [Fact]
    public void AFinelyCutPipeGoesNowhereBeyondTheChordsOfTheStoredOne() =>
        Assert.InRange(FamilySavedState.FarthestBeyond(DrawnPipe(), StoredPipe()), 0, FamilySavedState.CornerSlack);

    // The same pipe leaning: a point near its rim stands off a chord of the file square to it, not along an axis of the space.
    [Fact]
    public void ALeaningPipeGoesNowhereBeyondTheStoredOneEither()
    {
        var circle = Circle(720, 1);
        var drawn = DrawnPipe();
        // The wall once more in a narrow band below the rim, as a finely cut bend has it.
        for (int i = 0; i < circle.Count; i++)
        {
            var ((ax, ay), (bx, by)) = (circle[i], circle[(i + 1) % circle.Count]);
            drawn.Add(new([ax, ay, 1.99], [ax, ay, 0]) { OuterVertices = [[ax, ay, 1.99], [bx, by, 1.99], [bx, by, 1.997], [ax, ay, 1.997]] });
        }

        Assert.InRange(FamilySavedState.FarthestBeyond(Leaning(drawn), Leaning(StoredPipe())), 0, FamilySavedState.CornerSlack);

        static List<GeoFace> Leaning(List<GeoFace> faces)
        {
            double c = Math.Cos(0.7), s = Math.Sin(0.7);
            // About x, then about y.
            double[] Turn(double[] p) => [c * p[0] + s * (s * p[1] + c * p[2]), c * p[1] - s * p[2], -s * p[0] + c * (s * p[1] + c * p[2])];
            return [.. faces.Select(face => new GeoFace(Turn(face.Origin), Turn(face.Normal))
            {
                OuterVertices = face.OuterVertices!.ConvertAll(Turn),
                InnerVertices = face.InnerVertices?.ConvertAll(ring => ring.ConvertAll(Turn)),
                CurvedSurface = face.CurvedSurface,
            })];
        }
    }

    // A slot of the rim, all its height or half of it, and a hole through the wall, each between two corners of the file: every
    // corner of the file is on the cut, but the cut has what the file does not.
    [Theory]
    [InlineData(-1, 3)]
    [InlineData(-1, 1)]
    [InlineData(0.9, 1.1)]
    public void ACutBetweenTheStoredCornersOfARoundWallShows(double from, double to)
    {
        // Half a chord round from the corner of the file on the x axis.
        double c = Math.Cos(2 * Math.PI / 48), s = Math.Sin(2 * Math.PI / 48);
        var slot = new[] { (0.7, -0.02), (1.2, -0.02), (1.2, 0.02), (0.7, 0.02) }
            .Select(p => (p.Item1 * c - p.Item2 * s, p.Item1 * s + p.Item2 * c)).ToList();
        var cut = Join([Prism(Circle(720, 1), 0, 2)], Prism(Circle(720, 0.8), -1, 3), Prism(slot, from, to));

        Assert.InRange(FamilySavedState.Farthest(cut, StoredPipe()), 0, FamilySavedState.CornerSlack);
        Assert.True(FamilySavedState.FarthestBeyond(cut, StoredPipe()) > FamilySavedState.CornerSlack);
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

    [Fact]
    public void AFlatFaceNoBuiltFaceLiesWithIsLeftToTheCornersOnlyWhereTheCallerCheckedThem()
    {
        // The file has one more flat face, in a plane of its own, than the built box has.
        List<GeoFace> stored = [.. Box(0, 0, 0, 4, 4, 2), Box(0, 0, 5, 1, 1, 6)[0]];

        Assert.False(FamilySavedState.SameCut(Box(0, 0, 0, 4, 4, 2), stored));
        Assert.True(FamilySavedState.SameCut(Box(0, 0, 0, 4, 4, 2), stored, refaceted: true));
        // The faces that do lie in a plane of the built shape still have to cover the same extent of it.
        Assert.False(FamilySavedState.SameCut(Box(0, 0, 0, 4, 4, 2), Box(0, 0, 0, 4, 4, 2.5), refaceted: true));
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

    // The relations of a model may leave two faces that are one this far apart: no skin is left between them.
    [Theory]
    [InlineData(0)]
    [InlineData(2.5e-7)]
    [InlineData(9e-7)]
    public void FacesApartByLessThanRelationsAreSolvedToAreOne(double apart)
    {
        var halved = FamilyCombine.Join([Box(0, 0, 0, 2, 2, 4)], [Box(-1, -1, 2, 3, 3, 4 - apart)], Material);
        var stacked = FamilyCombine.Join([Box(0, 0, 0, 2, 2, 2), Box(0, 0, 2 + apart, 2, 2, 4)], [], Material);

        Assert.NotNull(halved);
        Assert.NotNull(stacked);
        Assert.Equal(24, Area(halved), 4);
        Assert.Equal(40, Area(stacked), 4);
    }

    // Each corner of a slanted side is solved for alone, so two such sides that are one may also lean this much towards one another.
    [Theory]
    [InlineData(0, 5e-7)]
    [InlineData(4.5e-7, 5.8e-7)]
    [InlineData(9e-7, 0)]
    public void FacesThatLeanByLessThanRelationsAreSolvedToAreOne(double first, double second)
    {
        var halved = FamilyCombine.Join([Box(0, 0, 0, 2, 2, 2)], [Prism([(1, -1), (2 - first, -1), (2 - second, 3), (1, 3)], -1, 3)], Material);
        var paired = FamilyCombine.Join([Box(0, 0, 0, 2, 2, 2), Prism([(2 + first, 0), (4, 0), (4, 2), (2 + second, 2)], 0, 2)], [], Material);

        Assert.NotNull(halved);
        Assert.NotNull(paired);
        Assert.Equal(16, Area(halved), 4);
        Assert.Equal(40, Area(paired), 4);
    }

    // Round rods of one radius that meet at a right angle, as in a tee, a cross or an elbow, touch where their sides are farthest
    // from both axes. The facets part from one another there by less than their sides are asked about elsewhere.
    [Theory]
    [InlineData(0.026, -3, -3)]
    [InlineData(0.026, -3, 0)]
    [InlineData(0.026, 0, 0)]
    [InlineData(0.05, -3, -3)]
    [InlineData(0.05, 0, 0)]
    [InlineData(0.5, -3, 0)]
    public void RoundRodsOfOneRadiusThatMeetAreOneShape(double radius, double from, double levelFrom)
    {
        var upright = Prism(Circle(720, radius), from, 3);
        var level = Prism(Circle(720, radius), levelFrom, 3, axis: 0);

        // Null unless closed. A side of a facet may be run back by two shorter ones here, so AssertClosed is too strict.
        var joined = FamilyCombine.Join([upright, level], [], Material);
        var cut = FamilyCombine.Join([upright], [level], Material);

        Assert.NotNull(joined);
        // What a void of the same radius leaves runs out to nothing where the two touch, which is not told from a skin.
        if (cut != null) Assert.Equal(Volume(cut) + Volume(level), Volume(joined), 9);
        // What rods that go through one another share is two thirds of the cube around it.
        if (levelFrom < 0)
            Assert.Equal(16 / 3.0 * Math.Pow(radius, 3), Volume(upright) + Volume(level) - Volume(joined), 2e-4 * Math.Pow(radius, 3));
    }

    // Rounds meant to be one whose facets start elsewhere, or whose radii differ by as much as relations are solved to, cross one
    // another all along: no wall of no thickness may be left between them. Where the shape cannot be told it is not given.
    [Theory]
    [InlineData(0, 0)]
    [InlineData(-4e-7, 0)]
    [InlineData(-4e-7, 0.1)]
    [InlineData(-4e-7, 0.25)]
    [InlineData(0, 0.1)]
    [InlineData(0, 0.2)]
    [InlineData(0, 0.25)]
    [InlineData(4e-7, 0.1)]
    [InlineData(4e-7, 0.25)]
    public void ARodCutByAVoidOfItsOwnRadiusLeavesNoSkin(double wider, double turned)
    {
        const double Radius = 0.05;
        static List<(double, double)> Turned(double radius, double degrees) => [.. Enumerable.Range(0, 720).Select(k =>
            (radius * Math.Cos((k * 0.5 + degrees) * Math.PI / 180), radius * Math.Sin((k * 0.5 + degrees) * Math.PI / 180)))];
        var plate = Box(-0.2, -0.2, 0, 0.2, 0.2, 0.05);
        var rod = Prism(Turned(Radius, 0), -0.1, 0.3);
        var bore = Prism(Turned(Radius + wider, turned), 0.02, 0.4);

        // Below the plate the rod stands out by 0.1; above z = 0.02 there is neither rod nor plate.
        double around = 720 * Math.Sin(Math.PI / 360) / 2 * 2 * Radius;
        double plateArea = 2 * 0.16 + 4 * 0.4 * 0.05;
        var both = FamilyCombine.Join([plate, rod], [bore], Material);
        if (both != null) Assert.InRange(Area(both), 0.999 * (plateArea + around * 0.13), 1.001 * (plateArea + around * 0.13));
        else Assert.True((wider, turned) != (0, 0));

        double end = 720 / 2 * Math.Sin(Math.PI / 360) * Radius * Radius;
        var alone = FamilyCombine.Join([rod], [bore], Material);
        if (alone != null) Assert.InRange(Area(alone), 0.999 * (around * 0.12 + 2 * end), 1.001 * (around * 0.12 + 2 * end));
        else Assert.True((wider, turned) != (0, 0));
    }

    // Two boxes 4 by 4 that share half a foot of their heights, 0 to 1 and 0.5 to 2, and a void 1 by 1 through both: a solid the void
    // is not taken off keeps what it has inside the void, whichever is listed first.
    [Theory]
    [InlineData(false, false, 30)]
    [InlineData(false, true, 31.5)]
    [InlineData(true, false, 31)]
    [InlineData(true, true, 32)]
    public void AVoidIsNotTakenOffASolidItSpares(bool lower, bool upper, double volume)
    {
        List<GeoFace> low = Box(0, 0, 0, 4, 4, 1), high = Box(0, 0, 0.5, 4, 4, 2), hole = Box(1, 1, -1, 2, 2, 3);
        List<(int, int)> Spared(int first, int second) => [.. new[] { (lower, first), (upper, second) }.Where(solid => solid.Item1).Select(solid => (solid.Item2, 0))];

        Assert.Equal(volume, Volume(FamilyCombine.Join([low, high], [hole], Material, Spared(0, 1))!), 1e-9);
        Assert.Equal(volume, Volume(FamilyCombine.Join([high, low], [hole], Material, Spared(1, 0))!), 1e-9);
    }

    // The tops of two solids lie in one plane, and the void takes the first away: over the hole the top is of the second, whichever
    // is listed first.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFaceOverAHoleIsOfTheSolidTheVoidSpares(bool sparedFirst)
    {
        List<GeoFace> cut = Box(0, 0, 0, 4, 4, 2, 1), spared = Box(0, 0, 1, 4, 4, 2, 2), hole = Box(1, 1, -1, 2, 2, 3);

        var faces = sparedFirst ? FamilyCombine.Join([spared, cut], [hole], Material, [(0, 0)])! : FamilyCombine.Join([cut, spared], [hole], Material, [(1, 0)])!;

        Assert.Equal(31, Volume(faces), 1e-9);
        var tops = faces.Where(face => face.Normal[2] > 0.5).ToList();
        Assert.Equal(sparedFirst ? [2] : [1, 2], tops.Select(Material).Order());
        Assert.Equal(sparedFirst ? 16 : 1, Area(tops.Where(face => Material(face) == 2)), 1e-9);
    }

    // The wall one void makes in the first solid lies where another void takes the second solid away: it is of the first alone.
    [Fact]
    public void AWallIsNotOfASolidThatIsCutAwayThere()
    {
        List<GeoFace> first = Box(0, 0, 0, 4, 4, 1, 1), second = Box(0, 0, 0, 4, 4, 1, 2);
        List<GeoFace> narrow = Box(1, 1, -1, 2, 2, 2), wide = Box(-1, -1, -1, 5, 5, 2);

        var faces = FamilyCombine.Join([first, second], [narrow, wide], Material, [(0, 1)])!;

        Assert.Equal(15, Volume(faces), 1e-9);
        Assert.All(faces, face => Assert.Equal(1, Material(face)));
    }

    // The same for one corner of an arc that is solved for apart from the others.
    [Theory]
    [InlineData(3e-7)]
    [InlineData(1e-6)]
    public void ARodWithACornerOfItsOwnLeavesNoSkin(double off)
    {
        var round = Circle(720, 0.05).ToList();
        var bent = round.ToList();
        bent[7] = (bent[7].Item1 + off, bent[7].Item2 - off);

        var faces = FamilyCombine.Join([Prism(round, -0.1, 0.3)], [Prism(bent, 0.02, 0.4)], Material);

        double expected = 720 * Math.Sin(Math.PI / 720) * 2 * 0.05 * 0.12 + 720 * Math.Sin(Math.PI / 360) * 0.05 * 0.05;
        if (faces != null) Assert.InRange(Area(faces), 0.999 * expected, 1.001 * expected);
    }

    // A blend from a hexagon to an octagon has sides whose four corners lie in no plane: it stands on a round prism, whose end
    // holds the hexagon, as one shape, closed, with the volume of the two.
    [Fact]
    public void ABlendWithSidesThatAreNotFlatStandsOnAPrismAsOneShape()
    {
        var hexagon = Circle(6, 1);
        var octagon = Circle(8, 1.6);
        var start = hexagon.Select(corner => new[] { 1.0, corner.Item1, corner.Item2 }).ToList();
        var end = octagon.Select(corner => new[] { 2.0, corner.Item1, corner.Item2 }).ToList();
        var blend = new List<GeoFace>
        {
            Face([.. end]),
            Face([.. start.AsEnumerable().Reverse()]),
        };
        // A quad over each edge of the hexagon to a chord of the octagon, and a triangle where the chord skips a corner.
        for (int i = 0; i < 6; i++)
        {
            var (a, b) = (start[i], start[(i + 1) % 6]);
            int from = i * 8 / 6, to = (i + 1) * 8 / 6;
            blend.Add(Face([a, b, end[to % 8], end[from % 8]]));
            if (to - from > 1) blend.Add(Face([end[from % 8], end[to % 8], end[(from + 1) % 8]]));
        }
        Assert.Contains(blend.Skip(2), face => face.OuterVertices!.Count == 4 && Math.Abs(OffPlane(face.OuterVertices!)) > 1e-4);

        var faces = FamilyCombine.Join([Prism(Circle(24, 1), 0, 1, axis: 0), blend], [], Material);

        Assert.NotNull(faces);
        AssertClosed(faces);
        double expected = Volume(Prism(Circle(24, 1), 0, 1, axis: 0)) + Volume(blend);
        Assert.InRange(Volume(faces), 0.98 * expected, 1.02 * expected);
    }

    // The diagonal that is shorter lies outside a quad that is concave in projection: a triangle along it runs the other way round.
    // The split is along the diagonal that lies inside.
    [Fact]
    public void AWarpedQuadThatIsConcaveIsSplitAlongTheDiagonalInsideIt()
    {
        double[] a = [0, 0, 0], b = [10, 3, 0], c = [9, 0, 0], d = [10, -3, 0.05];
        var quad = Face([a, b, c, d]);
        Assert.True(Math.Abs(OffPlane(quad.OuterVertices!)) > 1e-4);

        var split = FamilyCombine.Flat([quad]);

        Assert.Equal(2, split.Count);
        double[] Newell(List<double[]> ring)
        {
            double x = 0, y = 0, z = 0;
            for (int i = 0; i < ring.Count; i++)
            {
                double[] p = [ring[i][0] - ring[0][0], ring[i][1] - ring[0][1], ring[i][2] - ring[0][2]];
                double[] q = [ring[(i + 1) % ring.Count][0] - ring[0][0], ring[(i + 1) % ring.Count][1] - ring[0][1], ring[(i + 1) % ring.Count][2] - ring[0][2]];
                x += (p[1] - q[1]) * (p[2] + q[2]);
                y += (p[2] - q[2]) * (p[0] + q[0]);
                z += (p[0] - q[0]) * (p[1] + q[1]);
            }
            return [x, y, z];
        }
        var whole = Newell(quad.OuterVertices!);
        foreach (var half in split)
        {
            var n = Newell(half.OuterVertices!);
            Assert.True(n[0] * whole[0] + n[1] * whole[1] + n[2] * whole[2] > 0);
            // Both have the diagonal from the first corner to the third.
            Assert.Contains(half.OuterVertices!, corner => corner.SequenceEqual(a));
            Assert.Contains(half.OuterVertices!, corner => corner.SequenceEqual(c));
        }
    }

    // How far the fourth corner of a quad is off the plane of the other three.
    private static double OffPlane(List<double[]> c)
    {
        double[] Minus(double[] a, double[] b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
        var (u, v, w) = (Minus(c[1], c[0]), Minus(c[2], c[0]), Minus(c[3], c[0]));
        double[] n = [u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2], u[0] * v[1] - u[1] * v[0]];
        return (n[0] * w[0] + n[1] * w[1] + n[2] * w[2]) / Math.Sqrt(n[0] * n[0] + n[1] * n[1] + n[2] * n[2]);
    }
}
