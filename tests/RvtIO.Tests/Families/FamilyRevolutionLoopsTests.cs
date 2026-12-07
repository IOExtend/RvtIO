using RvtIO.Families;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A revolution may have several loops: one inside another is a hole of the solid, whichever way round it is drawn;
/// loops that meet or that stand on both sides of the axis are no profile.</summary>
public class FamilyRevolutionLoopsTests
{
    private static double Polygon(double radius) =>
        FamilyRevolutionBuilder.Facets * Math.Sin(2 * Math.PI / FamilyRevolutionBuilder.Facets) / 2 * radius * radius;

    // Loops of corners (distance from the axis, position along it) in the plane of a sketch square to the second axis, about
    // the vertical through the origin.
    private static (FamilyRevolution Revolution, double[] Positions) Outlines(params (double D, double V)[][] loops)
    {
        var positions = new List<double> { 0, 0 };
        var shapes = new List<IReadOnlyList<FamilyVertex>>();
        foreach (var loop in loops)
        {
            var vertices = new List<FamilyVertex>();
            foreach (var (d, v) in loop)
            {
                positions.Add(d);
                positions.Add(v);
                vertices.Add(new(positions.Count - 2, 1, positions.Count - 1));
            }
            shapes.Add(vertices);
        }
        return (new(7, shapes, 2, 1, 0, 1, new Dictionary<FamilyFaceKey, int>(), null, null), [.. positions]);
    }

    private static double Volume(IEnumerable<GeoFace> faces)
    {
        double volume = 0;
        foreach (var face in faces)
            foreach (var ring in new[] { face.OuterVertices! }.Concat(face.InnerVertices ?? []))
            {
                double x = 0, y = 0, z = 0;
                for (int i = 0; i < ring.Count; i++)
                {
                    var (a, b) = (ring[i], ring[(i + 1) % ring.Count]);
                    x += (a[1] - b[1]) * (a[2] + b[2]);
                    y += (a[2] - b[2]) * (a[0] + b[0]);
                    z += (a[0] - b[0]) * (a[1] + b[1]);
                }
                volume += (ring[0][0] * x + ring[0][1] * y + ring[0][2] * z) / 6;
            }
        return volume;
    }

    // A cylinder of radius 4 and height 4 with a ring-shaped void of 1 to 2 from the axis and 1 to 2 high.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ALoopInsideAnotherIsAHoleWhicheverWayRoundEachIsDrawn(bool outerClockwise, bool holeClockwise)
    {
        (double, double)[] Rectangle(double d0, double v0, double d1, double v1, bool clockwise) => clockwise
            ? [(d0, v0), (d0, v1), (d1, v1), (d1, v0)]
            : [(d0, v0), (d1, v0), (d1, v1), (d0, v1)];
        var (revolution, positions) = Outlines(Rectangle(0, 0, 4, 4, outerClockwise), Rectangle(1, 1, 2, 2, holeClockwise));

        Assert.True(FamilyRevolutionBuilder.Holds(revolution, positions, positions));

        var faces = FamilyRevolutionBuilder.Faces(revolution, positions, _ => 0);
        Assert.Equal(Polygon(4) * 4 - (Polygon(2) - Polygon(1)), Volume(faces), 1e-9);
    }

    [Theory]
    [InlineData("loops that meet")]
    [InlineData("loops that cross")]
    [InlineData("loops on both sides of the axis")]
    public void LoopsThatMeetOrStandOnBothSidesOfTheAxisAreNoProfile(string fault)
    {
        var (revolution, positions) = fault switch
        {
            "loops that meet" => Outlines([(1, 0), (2, 0), (2, 1), (1, 1)], [(2, 0), (3, 0), (3, 1), (2, 1)]),
            "loops that cross" => Outlines([(1, 0), (3, 0), (3, 2), (1, 2)], [(2, 1), (4, 1), (4, 3), (2, 3)]),
            _ => Outlines([(1, 0), (2, 0), (2, 1), (1, 1)], [(-2, 0), (-1, 0), (-1, 1), (-2, 1)]),
        };

        Assert.False(FamilyRevolutionBuilder.Holds(revolution, positions, positions));
    }

    // A loop without an area has no inside: three corners on a line.
    [Fact]
    public void ALoopWithoutAreaIsNoProfile()
    {
        var (revolution, positions) = Outlines([(1, 0), (1, 2), (1, 1)]);

        Assert.False(FamilyRevolutionBuilder.Holds(revolution, positions, positions));
    }

    // The solid is the same on the other side of the axis, and so is each wall of a tube, however its outline runs.
    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(-1, false)]
    [InlineData(-1, true)]
    public void ATubeIsTwoRingsAndTwoCylindersOnEitherSideOfTheAxis(int side, bool clockwise)
    {
        (double, double)[] Rectangle() => clockwise
            ? [(side * 1.0, 0), (side * 1.0, 1), (side * 2.0, 1), (side * 2.0, 0)]
            : [(side * 1.0, 0), (side * 2.0, 0), (side * 2.0, 1), (side * 1.0, 1)];
        var (revolution, positions) = Outlines(Rectangle());

        Assert.True(FamilyRevolutionBuilder.Holds(revolution, positions, positions));

        var faces = FamilyRevolutionBuilder.Faces(revolution, positions, _ => 0);
        Assert.Equal(Polygon(2) - Polygon(1), Volume(faces), 1e-9);
        Assert.Equal(2, faces.Count(face => face.InnerVertices is { Count: 1 }));
    }

    // Loops that keep their directions and their nesting are the loops of the saved state; a hole that leaves its loop, or a
    // side that runs the other way, is not.
    [Fact]
    public void ALoopThatLeavesTheLoopItWasInsideIsNoProfile()
    {
        var (revolution, saved) = Outlines([(0, 0), (4, 0), (4, 4), (0, 4)], [(1, 1), (2, 1), (2, 2), (1, 2)]);
        var moved = (double[])saved.Clone();
        foreach (int index in new[] { 10, 12, 14, 16 }) moved[index] += 5;

        Assert.True(FamilyRevolutionBuilder.Holds(revolution, saved, saved));
        Assert.False(FamilyRevolutionBuilder.Holds(revolution, moved, saved));
    }

    [Fact]
    public void ASideThatRunsTheOtherWayFromTheSavedOneIsNoProfile()
    {
        var (revolution, saved) = Outlines([(1, 0), (2, 0), (2, 1), (1, 1)]);
        var (_, turned) = Outlines([(1, 0), (1, 1), (2, 1), (2, 0)]);

        Assert.False(FamilyRevolutionBuilder.Holds(revolution, turned, saved));
    }

    [Fact]
    public void LoopsApartAreEachASolid()
    {
        var (revolution, positions) = Outlines([(1, 0), (2, 0), (2, 1), (1, 1)], [(3, 0), (4, 0), (4, 2), (3, 2)]);

        Assert.True(FamilyRevolutionBuilder.Holds(revolution, positions, positions));
        Assert.Equal((Polygon(2) - Polygon(1)) * 1 + (Polygon(4) - Polygon(3)) * 2,
            Volume(FamilyRevolutionBuilder.Faces(revolution, positions, _ => 0)), 1e-9);
    }
}
