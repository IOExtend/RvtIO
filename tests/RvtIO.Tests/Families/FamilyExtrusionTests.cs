using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

public class FamilyExtrusionTests
{
    private const long Width = 100;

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
    [InlineData("labelled dimension of zero")]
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
            case "labelled dimension of zero": values[Width] = 0; break;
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
