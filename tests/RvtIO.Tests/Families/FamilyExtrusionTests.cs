using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

public class FamilyExtrusionTests
{
    private const long Width = 100;

    // The fixture joins a void blend to solid forms. The file stores a void inside out, its end faces too.
    [SkippableFact]
    public void TheSavedTypeOfAFamilyWithAVoidBlendIsComputed()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/void-blend.rfa"), new RvtReaderOptions { R22Layout = true });

        var computed = ElementMeshes.ComputeFamilyType(document, document.FamilyTypes!.CurrentIndex);

        Assert.True(computed.Elements != null, $"{computed.Refusal?.Code} {computed.Refusal?.Detail}");
    }

    /// <summary>
    /// An extrusion along <paramref name="axis"/> from 1 to 1 + <paramref name="depth"/> of loops given in the two other
    /// axes, in the order that makes them right-handed with the axis. Every coordinate is a variable of its own.
    /// </summary>
    private static (FamilyModel Model, double[] Positions) Prism(int axis, double depth, params (double U, double V)[][] loops)
    {
        var stored = new List<double>();
        int Add(double value)
        {
            stored.Add(value);
            return stored.Count - 1;
        }
        var vertexLoops = loops.Select(loop => (IReadOnlyList<FamilyVertex>)loop.Select(point =>
        {
            var components = new[] { -1, -1, -1 };
            components[(axis + 1) % 3] = Add(point.U);
            components[(axis + 2) % 3] = Add(point.V);
            return new FamilyVertex(components[0], components[1], components[2]);
        }).ToList()).ToList();
        var extrusion = new FamilyExtrusion(20, vertexLoops, axis, Add(1), Add(1 + depth),
            new Dictionary<FamilyFaceKey, int>(), null, null);
        var labelled = new FamilyEquation([new(0, 1)], Width, 1, 0, 11);
        return (new([.. stored.Select(value => new FamilyVariable(value, false))], [labelled], [extrusion]), [.. stored]);
    }

    private static (double U, double V)[] Rectangle(double u0, double v0, double u1, double v1) =>
        [(u0, v0), (u1, v0), (u1, v1), (u0, v1)];

    /// <summary>A blend along Z from 1 to 2 of the loop <paramref name="start"/> to the loop <paramref name="end"/>, whose
    /// corners the sides join in order. Every coordinate is a variable of its own.</summary>
    private static (FamilyModel Model, double[] Positions) Blend((double U, double V)[] start, (double U, double V)[] end,
        bool startInward = false, bool endInward = false)
    {
        var (model, positions) = Prism(2, 1, start);
        var stored = positions.ToList();
        var loop = end.Select(point =>
        {
            stored.Add(point.U);
            stored.Add(point.V);
            return new FamilyVertex(stored.Count - 2, stored.Count - 1, -1);
        }).ToList();
        var blend = model.Extrusions[0] with { Blend = new(loop, null, startInward, endInward) };
        return (model with { Variables = [.. stored.Select(value => new FamilyVariable(value, false))], Extrusions = [blend] },
            [.. stored]);
    }

    /// <summary>A blend along Z from 1 to 2 of a circle about the origin, two halves of <paramref name="startFacets"/> facets
    /// each, to a smaller one of halves of <paramref name="endFacets"/>.</summary>
    private static (FamilyModel Model, double[] Positions) Circles(double startRadius, int startFacets, double endRadius,
        int endFacets)
    {
        var stored = new List<double>();
        int Add(double value)
        {
            stored.Add(value);
            return stored.Count - 1;
        }
        (List<FamilyVertex> Loop, List<FamilyArcSegment?> Arcs) Circle(double radius, int facets)
        {
            int centre = Add(0), radiusAt = Add(radius), level = Add(0);
            return ([new(Add(radius), level, -1), new(Add(-radius), level, -1)],
                [new FamilyArcSegment(centre, centre, radiusAt, 1, 0, 2, facets), new FamilyArcSegment(centre, centre, radiusAt, 1, 2, 2, facets)]);
        }
        var (start, startArcs) = Circle(startRadius, startFacets);
        var (end, endArcs) = Circle(endRadius, endFacets);
        var extrusion = new FamilyExtrusion(20, [start], 2, Add(1), Add(2), new Dictionary<FamilyFaceKey, int>(), null, null, [startArcs])
        {
            Blend = new(end, endArcs, false, false),
        };
        return (new([.. stored.Select(value => new FamilyVariable(value, false))], [], [extrusion]), [.. stored]);
    }

    private static (double Volume, int Failed) Measure(List<GeoFace> faces)
    {
        var (meshes, failed) = ElementMeshes.Triangulate(faces, face => 0);
        double volume = 0;
        foreach (var mesh in meshes)
            for (int i = 0; i < mesh.Indices.Length; i += 3)
            {
                double P(int corner, int component) => mesh.Positions[3 * mesh.Indices[i + corner] + component];
                volume += (P(0, 0) * (P(1, 1) * P(2, 2) - P(1, 2) * P(2, 1))
                    + P(0, 1) * (P(1, 2) * P(2, 0) - P(1, 0) * P(2, 2))
                    + P(0, 2) * (P(1, 0) * P(2, 1) - P(1, 1) * P(2, 0))) / 6;
            }
        return (volume, failed);
    }

    private static List<GeoFace> Build((FamilyModel Model, double[] Positions) prism, Func<FamilyFaceKey, int>? material = null) =>
        FamilyExtrusionBuilder.Faces(prism.Model.Extrusions[0], prism.Positions, material ?? (_ => 0));

    // The box stands away from the origin, so that a face turned inward changes the signed volume.
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(2, true)] // a loop drawn the other way round gives the same solid
    public void ABoxHasSixOutwardFaces(int axis, bool clockwise)
    {
        var rectangle = Rectangle(1, 1, 3, 2);
        if (clockwise) Array.Reverse(rectangle);

        var faces = Build(Prism(axis, 0.1, rectangle));

        Assert.Equal(6, faces.Count);
        var (volume, failed) = Measure(faces);
        Assert.Equal(0, failed);
        Assert.Equal(0.2, volume, 1e-9);
        double[] centre = new double[3];
        centre[axis] = 1.05;
        centre[(axis + 1) % 3] = 2;
        centre[(axis + 2) % 3] = 1.5;
        Assert.All(faces, face => Assert.True(Enumerable.Range(0, 3)
            .Sum(i => face.Normal[i] * (face.OuterVertices![0][i] - centre[i])) > 0));
    }

    // A frustum: each side joins an edge of the square below to the edge of the smaller square above it.
    [Fact]
    public void ABlendJoinsTheCornersOfItsTwoProfiles()
    {
        var faces = Build(Blend(Rectangle(0, 0, 2, 2), Rectangle(0.5, 0.5, 1.5, 1.5)));

        Assert.Equal(6, faces.Count);
        var (volume, failed) = Measure(faces);
        Assert.Equal(0, failed);
        Assert.Equal((4 + 1 + 2) / 3.0, volume, 1e-9);
        double[] centre = [1, 1, 1.4];
        Assert.All(faces, face => Assert.True(Enumerable.Range(0, 3)
            .Sum(i => face.Normal[i] * (face.OuterVertices![0][i] - centre[i])) > 0));
        Assert.All(faces, face => Assert.Equal(1, Math.Sqrt(face.Normal.Sum(c => c * c)), 1e-12));
        Assert.Contains(faces, face => face.OuterVertices!.Any(corner => corner is [0.5, 0.5, 2]));
    }

    // Revit cuts each circle of a blend into facets of its own: a side face runs from each point where a facet of either begins
    // to the next such point, each end of it on the facet of its own circle there (a third of the way round a half of two
    // facets is two thirds along the first of them).
    [Fact]
    public void TheSidesOfABlendOfTwoCirclesMeetTheFacetsOfBoth()
    {
        var faces = Build(Circles(2, 3, 1, 2));

        Assert.Equal(2 + 2 * 4, faces.Count);
        var (volume, failed) = Measure(faces);
        Assert.Equal(0, failed);
        Assert.True(volume > 0);
        Assert.Contains(faces, face => face.OuterVertices!.Any(corner =>
            Math.Abs(corner[0] - 1 / 3.0) < 1e-12 && Math.Abs(corner[1] - 2 / 3.0) < 1e-12 && corner[2] == 2));
        Assert.All(faces, face => Assert.True(Enumerable.Range(0, 3).Sum(i =>
            face.Normal[i] * (face.OuterVertices!.Average(corner => corner[i]) - (i == 2 ? 1.5 : 0))) > 0));
    }

    /// <summary>A blend along Z from 1 to 2 of a square of side 4 about the origin to a circle of radius 1 in four quarters of
    /// <paramref name="facets"/> facets each, whose corners the file joins by pairs: each side of the square to the circle corner
    /// nearest it, and each corner of the square to the quarter of the circle nearest it. Both run the other way round when
    /// <paramref name="clockwise"/>, mirrored across y.</summary>
    internal static (FamilyModel Model, double[] Positions) Funnel(int facets, bool clockwise = false)
    {
        int y = clockwise ? -1 : 1;
        var (model, positions) = Blend([(2, 2 * y), (-2, 2 * y), (-2, -2 * y), (2, -2 * y)], [(1, 0), (0, y), (-1, 0), (0, -y)]);
        var stored = positions.ToList();
        int Add(double value)
        {
            stored.Add(value);
            return stored.Count - 1;
        }
        int centre = Add(0), radius = Add(1);
        var arcs = Enumerable.Range(0, 4).Select(quarter => (FamilyArcSegment?)new FamilyArcSegment(centre, centre, radius, y,
            clockwise ? (4 - quarter) % 4 : quarter, 1, facets)).ToList();
        var blend = model.Extrusions[0].Blend! with
        {
            Arcs = arcs,
            Steps = [new(false, 0, 0), new(true, 0, 1), new(false, 1, 1), new(true, 1, 2), new(false, 2, 2), new(true, 2, 3), new(false, 3, 3), new(true, 3, 0)],
        };
        return (model with { Variables = [.. stored.Select(value => new FamilyVariable(value, false))],
            Extrusions = [model.Extrusions[0] with { Blend = blend }] }, [.. stored]);
    }

    // Where the corners are joined by pairs, a side runs from a segment of one profile to a corner of the other: the square's sides
    // are triangles, its corners fan out to the quarters of the circle, and what they bound is the hull of the two profiles, 8 + π/3
    // for a height of 1.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheSidesOfABlendJoinedByPairsFanFromCornerToSegment(bool clockwise)
    {
        var faces = Build(Funnel(90, clockwise));

        Assert.Equal(2 + 4 + 4 * 90, faces.Count);
        var (volume, failed) = Measure(faces);
        Assert.Equal(0, failed);
        Assert.Equal(8 + Math.PI / 3, volume, 1e-3);
        Assert.All(faces, face => Assert.True(Enumerable.Range(0, 3).Sum(i =>
            face.Normal[i] * (face.OuterVertices!.Average(corner => corner[i]) - (i == 2 ? 1.5 : 0))) > 0));
        // The side of the square at y = 2 reaches the circle at its corner (0, 1), where the circle is nearest to it.
        Assert.Contains(faces, face => face.OuterVertices!.Count == 3 && face.OuterVertices.Any(corner => corner is [0, 1, 2])
            && face.OuterVertices.Count(corner => corner[2] == 1) == 2 && face.OuterVertices.All(corner => corner[2] == 2 || corner[1] == 2));
        // Its corner (2, 2) is the apex of the fan over the quarter of the circle from (1, 0) to (0, 1).
        Assert.Equal(90, faces.Count(face => face.OuterVertices!.Count == 3 && face.OuterVertices.Any(corner => corner is [2, 2, 1])
            && face.OuterVertices.Count(corner => corner[2] == 2) == 2));
    }

    // A blend drawn from the upper profile down to the lower one is the same solid as drawn upward, and a plain extrusion
    // that ends below its start is still refused.
    [Fact]
    public void ABlendDrawnDownwardIsTheSameSolid()
    {
        var up = Blend(Rectangle(0, 0, 2, 2), Rectangle(0.5, 0.5, 1.5, 1.5));
        var (model, positions) = (up.Model, up.Positions);
        var down = positions.ToArray();
        (down[model.Extrusions[0].Start], down[model.Extrusions[0].End]) = (positions[model.Extrusions[0].End], positions[model.Extrusions[0].Start]);

        Assert.Null(FamilyContourChecks.Check(model, down, new Dictionary<long, double>()));
        var faces = FamilyExtrusionBuilder.Faces(model.Extrusions[0], down, _ => 0);
        Assert.Equal(6, faces.Count);
        var (volume, failed) = Measure(faces);
        Assert.Equal(0, failed);
        // The wide square is now the upper profile of a solid that narrows downward: its volume is that of the frustum.
        Assert.Equal((4 + 1 + 2) / 3.0, volume, 1e-9);
        var plain = Prism(2, 1, Rectangle(0, 0, 2, 2));
        var turned = plain.Positions.ToArray();
        (turned[plain.Model.Extrusions[0].Start], turned[plain.Model.Extrusions[0].End]) = (plain.Positions[plain.Model.Extrusions[0].End], plain.Positions[plain.Model.Extrusions[0].Start]);
        Assert.Equal("degenerate-geometry", FamilyContourChecks.Check(plain.Model, turned, new Dictionary<long, double>())?.Code);
    }

    // Which end of a blend the file stores looking into the solid is known only for the way the saved type draws it: a type that
    // draws the blend the other way round is refused, where the saved type is drawn that way it is computed.
    [Fact]
    public void ABlendWithAnInwardEndIsComputedOnlyAsDrawnInTheSavedType()
    {
        var up = Blend(Rectangle(0, 0, 2, 2), Rectangle(0.5, 0.5, 1.5, 1.5), startInward: true);
        var extrusion = up.Model.Extrusions[0];
        var down = up.Positions.ToArray();
        (down[extrusion.Start], down[extrusion.End]) = (up.Positions[extrusion.End], up.Positions[extrusion.Start]);
        var savedDown = up.Model with { Variables = [.. down.Select(value => new FamilyVariable(value, false))] };

        Assert.Null(FamilyContourChecks.Check(up.Model, up.Positions, new Dictionary<long, double>()));
        Assert.Equal("degenerate-geometry", FamilyContourChecks.Check(up.Model, down, new Dictionary<long, double>())?.Code);
        Assert.Null(FamilyContourChecks.Check(savedDown, down, new Dictionary<long, double>()));
        Assert.Equal("degenerate-geometry", FamilyContourChecks.Check(savedDown, up.Positions, new Dictionary<long, double>())?.Code);
    }

    // The file stores the end faces of some blends looking into the solid, which a blend is built with.
    [Fact]
    public void AnEndOfABlendStoredInwardLooksIntoTheSolid()
    {
        var faces = Build(Blend(Rectangle(0, 0, 2, 2), Rectangle(0.5, 0.5, 1.5, 1.5), startInward: true));

        var start = Assert.Single(faces, face => face.OuterVertices!.All(corner => corner[2] == 1));
        var end = Assert.Single(faces, face => face.OuterVertices!.All(corner => corner[2] == 2));
        Assert.Equal([0, 0, 1], start.Normal);
        Assert.Equal([0, 0, 1], end.Normal);
    }

    [Fact]
    public void EveryFaceTakesTheMaterialOfItsKey()
    {
        var keys = new List<FamilyFaceKey>();

        var faces = Build(Prism(2, 1, Rectangle(0, 0, 4, 3), Rectangle(1, 1, 3, 2)), key =>
        {
            keys.Add(key);
            return 1000 + keys.Count;
        });

        Assert.Equal(faces.Count, keys.Distinct().Count());
        Assert.Equal(faces.Count, faces.Select(face => face.RenderStyleId).Distinct().Count());
        Assert.Contains(new FamilyFaceKey(FamilyFaceKind.StartCap, 0), keys);
        Assert.Contains(new FamilyFaceKey(FamilyFaceKind.EndCap, 0), keys);
        Assert.Contains(new FamilyFaceKey(FamilyFaceKind.Side, 1, 3), keys);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFrameHasHolesInItsCaps(bool clockwiseHole)
    {
        var hole = Rectangle(1, 1, 3, 2);
        if (clockwiseHole) Array.Reverse(hole);

        var faces = Build(Prism(2, 0.5, Rectangle(0, 0, 4, 3), hole));

        Assert.Equal(10, faces.Count);
        var (volume, failed) = Measure(faces);
        Assert.Equal(0, failed);
        Assert.Equal((12 - 2) * 0.5, volume, 1e-9);
    }

    [Fact]
    public void AnIslandInAHoleHasCapsOfItsOwn()
    {
        var faces = Build(Prism(2, 1, Rectangle(2, 2, 3, 3), Rectangle(0, 0, 8, 8), Rectangle(1, 1, 5, 5)));

        Assert.Equal(3 * 4 + 2 * 2, faces.Count);
        var (volume, failed) = Measure(faces);
        Assert.Equal(0, failed);
        Assert.Equal(64 - 16 + 1, volume, 1e-9);
    }

    // The frame: outer loop in variables 0-7 (u and v of each corner in turn), hole in 8-15, then the two ends.
    private static (FamilyModel Model, double[] Positions) Frame() =>
        Prism(2, 1, Rectangle(0, 0, 4, 3), Rectangle(1, 1, 3, 2));

    // A loop with a notch from the top; the floor of the notch is at v = 1.
    private static (FamilyModel Model, double[] Positions) Notched() =>
        Prism(2, 1, [(0, 0), (5, 0), (5, 3), (3, 3), (3, 1), (2, 1), (2, 3), (0, 3)]);

    private static void Move((FamilyModel Model, double[] Positions) prism, int loop, int component, double from, double to)
    {
        foreach (var vertex in prism.Model.Extrusions[0].Loops[loop])
        {
            int variable = component == 0 ? vertex.X : vertex.Y;
            if (prism.Positions[variable] == from) prism.Positions[variable] = to;
        }
    }

    [Theory]
    [InlineData("collapsed segment")]
    [InlineData("reversed segment")]
    [InlineData("self-intersection")]
    [InlineData("loops cross")]
    [InlineData("loops touch")]
    [InlineData("hole moved outside")]
    [InlineData("extrusion end not above start")]
    [InlineData("a position that is not a number")]
    [InlineData("negative labelled dimension")]
    [InlineData("loop flattened to a line")]
    public void Degenerate(string change)
    {
        var prism = change == "self-intersection" ? Notched()
            : change == "loop flattened to a line" ? Prism(2, 1, [(0, 0), (4, 0), (2, 1)]) : Frame();
        var values = new Dictionary<long, double> { [Width] = 4 };
        switch (change)
        {
            case "collapsed segment": Move(prism, 1, 0, 3, 1); break;
            case "reversed segment": Move(prism, 1, 0, 3, 0.5); break;
            case "self-intersection": Move(prism, 0, 1, 1, -1); break;
            case "loops cross": Move(prism, 1, 0, 3, 5); break;
            case "loops touch": Move(prism, 1, 0, 3, 4); break;
            case "hole moved outside": Move(prism, 1, 0, 3, 7); Move(prism, 1, 0, 1, 5); break;
            case "extrusion end not above start": prism.Positions[^1] = prism.Positions[^2]; break;
            case "a position that is not a number": prism.Positions[0] = double.NaN; break;
            case "loop flattened to a line": Move(prism, 0, 1, 1, 0); break;
            default: values[Width] = -1; break;
        }

        var refusal = FamilyContourChecks.Check(prism.Model, prism.Positions, values);

        Assert.Equal("degenerate-geometry", refusal?.Code);
        Assert.Equal(change.Contains("labelled", StringComparison.Ordinal)
            ? "100" : "20", refusal!.Detail);
    }

    [Fact]
    public void AValidChangePasses()
    {
        var prism = Frame();
        Move(prism, 0, 0, 4, 5);
        Move(prism, 1, 0, 3, 3.5);

        Assert.Null(FamilyContourChecks.Check(prism.Model, prism.Positions, new Dictionary<long, double> { [Width] = 5 }));
    }

    [Fact]
    public void AValidNotchedLoopPasses()
    {
        var prism = Notched();
        Move(prism, 0, 1, 1, 0.5);

        Assert.Null(FamilyContourChecks.Check(prism.Model, prism.Positions, new Dictionary<long, double> { [Width] = 5 }));
    }
}
