using RvtIO.Families;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>Every form a type computes is drawn closed, with all its faces looking out of it: the volume of what is drawn, signed by
/// the way its triangles wind, is that of the solid (see <see cref="ClosedSolid"/>).</summary>
public class FamilyClosedShapeTests
{
    private static (FamilyModel Model, double[] Positions) Stored(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(refusal == null, refusal?.Detail);
        return (model!, [.. model!.Variables.Select(variable => variable.Stored)]);
    }

    // The area a ring encloses seen along the axis of an extrusion.
    private static double Area(List<double[]> ring, int axis)
    {
        int u = (axis + 1) % 3, v = (axis + 2) % 3;
        return Math.Abs(Enumerable.Range(0, ring.Count)
            .Sum(i => ring[i][u] * ring[(i + 1) % ring.Count][v] - ring[(i + 1) % ring.Count][u] * ring[i][v])) / 2;
    }

    // A prism has the area of its end face times its length.
    private static void AssertPrism(FamilyExtrusion extrusion, double[] positions, int facetsPerTurn = 0)
    {
        var faces = FamilyExtrusionBuilder.Faces(extrusion, positions, _ => 0, facetsPerTurn);
        var end = faces.First(face => face.Normal[extrusion.Axis] > 0.5 && face.OuterVertices!.All(point =>
            point[extrusion.Axis] == face.OuterVertices![0][extrusion.Axis]));
        double area = Area(end.OuterVertices!, extrusion.Axis) - (end.InnerVertices ?? []).Sum(hole => Area(hole, extrusion.Axis));
        double length = Math.Abs(positions[extrusion.End] - positions[extrusion.Start]);

        Assert.Equal(area * length, ClosedSolid.Volume(faces), 9);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(720)]
    public void ACircleIsClosed(int facetsPerTurn)
    {
        var (model, positions) = Stored(SyntheticArcs.Disc());
        AssertPrism(model.Extrusions[0], positions, facetsPerTurn);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void ARingIsClosedWhicheverWayItsHoleIsDrawn(int holeWay)
    {
        // 0, 1 centre; 2, 3 outer and inner radius; 4, 5 ends of the extrusion; 6..9 the corners at +-2 and +-1 on the axis of U.
        double[] positions = [0, 0, 2, 1, 0, 1, 2, -2, 1, -1];
        FamilyVertex Corner(int u) => new(u, 1, 1);
        FamilyArcSegment Half(int radius, int way, int quarter) => new(0, 1, radius, way, quarter, 2, 6);
        var ring = new FamilyExtrusion(50, [[Corner(6), Corner(7)], [Corner(8), Corner(9)]], 2, 4, 5,
            new Dictionary<FamilyFaceKey, int>(), null, null,
            [[Half(2, 1, 0), Half(2, 1, 2)], [Half(3, holeWay, 0), Half(3, holeWay, 2)]]);

        AssertPrism(ring, positions);
    }

    [Fact]
    public void AProfileOfLinesIsClosed()
    {
        var (model, positions) = Stored(SyntheticFamily.Leaf());
        AssertPrism(model.Extrusions[0], positions);
    }

    [Fact]
    public void AProfileOfLinesAndArcsIsClosed()
    {
        var (model, positions) = Stored(SyntheticArcs.RoundedLeaf());
        AssertPrism(model.Extrusions[0], positions);
    }

    [Fact]
    public void ABlendIsClosed()
    {
        var (model, positions) = Stored(SyntheticFamily.Blend());
        Assert.True(ClosedSolid.Volume(FamilyExtrusionBuilder.Faces(model.Extrusions[0], positions, _ => 0)) > 0);
    }

    // A cylinder of radius 1 and height 2 turned about its axis, cut finely: its volume is 2 pi.
    [Fact]
    public void ARevolutionIsClosed()
    {
        var (model, positions) = Stored(SyntheticRevolution.Cylinder());
        var faces = FamilyRevolutionBuilder.Faces(Assert.Single(model.Revolutions), positions, _ => 0, 720);
        Assert.Equal(2 * Math.PI, ClosedSolid.Volume(faces), 2 * Math.PI * 2e-5);
    }

    [Fact]
    public void ASweepIsClosed()
    {
        var model = SyntheticSweep.Built(SyntheticSweep.Pi());
        double[] positions = [.. model.Variables.Select(variable => variable.Stored)];
        Assert.True(ClosedSolid.Volume(FamilySweepBuilder.Faces(model.Sweeps[0], positions)) > 0);
    }

    // Each face of a sweep has the identity of what it is swept from: the same faces, each with the cap or the loop, line and leg
    // it comes from, so that a face is found again in a type that has other faces before it.
    [Fact]
    public void EachFaceOfASweepNamesTheCapOrTheLegItIsSweptAlong()
    {
        var model = SyntheticSweep.Built(SyntheticSweep.Pi());
        double[] positions = [.. model.Variables.Select(variable => variable.Stored)];
        var sweep = model.Sweeps[0];

        var (faces, keys) = FamilySweepBuilder.KeyedFaces(sweep, positions);

        var plain = FamilySweepBuilder.Faces(sweep, positions);
        Assert.Equal(plain.Count, faces.Count);
        Assert.Equal(faces.Count, keys.Count);
        Assert.Equal(2, keys.Count(key => key.Kind is FamilyFaceKind.StartCap or FamilyFaceKind.EndCap));
        Assert.All(keys.Where(key => key.Kind == FamilyFaceKind.Side), key => Assert.True(key.Leg >= 0 && key.Segment >= 0));
        Assert.Equal(keys.Count, keys.Distinct().Count());
    }
}
