using RvtIO.Families;
using RvtIO.Internal;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>Where the file places a corner along the seam of two curved faces: on a chord of the seam, or at a node of the grid of
/// its face beside the chord. Such a corner is off the cut, and is let be only where a chord of the cut explains it.</summary>
public class FamilySeamTests
{
    private static GeoFace Face(params double[][] ring) => new(ring[0], [0, 0, 1]) { OuterVertices = [.. ring] };

    // A cut of two planes meeting in the ridge z = depth |x|.
    private static List<GeoFace> Ridge(double depth) =>
    [
        Face([-3, -2, 3 * depth], [0, -2, 0], [0, 2, 0], [-3, 2, 3 * depth]),
        Face([0, -2, 0], [3, -2, 3 * depth], [3, 2, 3 * depth], [0, 2, 0]),
    ];

    // The chord (-1, 0, depth) to (1, 0, depth) is on the cut at its ends and above the ridge between them: a corner of the file at
    // its middle, on the line of the chord, is off the cut by the depth. Without a curved face of the file there is no seam of two
    // curved faces for the chord to be one of: a flat that the file has and the cut does not (or the other way round) leaves it off.
    [Theory]
    [InlineData(0.0004)] // 0.12 mm
    [InlineData(0.001)] // 0.3 mm
    [InlineData(0.0026)] // 0.8 mm
    [InlineData(0.01)] // 3 mm
    [InlineData(0.3)]
    public void ACornerOnAChordOfFlatFacesIsNotLetBe(double depth)
    {
        var stored = new List<GeoFace> { Face([-1, 0, depth], [0, 0, depth], [1, 0, depth], [0, 1, 0]) };

        Assert.True(FamilySavedState.Farthest(Ridge(depth), stored, seams: true) > FamilySavedState.CornerSlack);
    }

    // A cylinder of radius 1 about the X axis cut by the plane z = 0.5 + 0.2 x: the seam. Its chord runs from p to q; the corner c
    // of the grid of the face that has the place of p along the axis and the angle of q is on the cylinder, 0.2 from the plane.
    private static ExactSurface Cylinder() => ExactSurface.Cylinder([0, 0, 0], [0, 1, 0], [0, 0, 1], [1, 0, 0], 1)!;

    private static List<GeoFace> Plane(double lift = 0) =>
        [Face([-2, -2, 0.1 + lift], [2, -2, 0.9 + lift], [2, 2, 0.9 + lift], [-2, 2, 0.1 + lift])];

    // The face of the grid with the chord p-q as an edge and the corner c, and the face on the other side of the chord, whose third
    // corner is on the cut.
    private static List<GeoFace> Node(double[] p, double[] q, double[] c, ExactSurface? surface, double[]? third = null)
    {
        var face = Face(p, q, c);
        face.Surface = surface;
        return [face, Face(q, p, third ?? [0.5, 0.1, 0.6])];
    }

    private static readonly double[] P = [0, Math.Sqrt(0.75), 0.5], Q = [1, Math.Sqrt(1 - 0.49), 0.7];

    [Fact]
    public void ANodeOfTheGridBesideAChordOfTheSeamIsLetBe()
    {
        double[] node = [0, Q[1], Q[2]];
        var stored = Node(P, Q, node, Cylinder());

        Assert.True(FamilySavedState.Farthest(Plane(), stored) > FamilySavedState.CornerSlack);
        Assert.InRange(FamilySavedState.Farthest(Plane(), stored, seams: true), 0, FamilySavedState.CornerSlack);
    }

    [Fact]
    public void ANodeOutsideTheBoxOfTheChordIsNotLetBe()
    {
        // The same angle as q, at a place along the axis the chord does not reach.
        double[] node = [-0.5, Q[1], Q[2]];

        Assert.True(FamilySavedState.Farthest(Plane(), Node(P, Q, node, Cylinder()), seams: true) > FamilySavedState.CornerSlack);
    }

    [Fact]
    public void ANodeOffItsCurveIsNotLetBe()
    {
        double[] node = [0, Q[1] * 1.001, Q[2] * 1.001];

        Assert.True(FamilySavedState.Farthest(Plane(), Node(P, Q, node, Cylinder()), seams: true) > FamilySavedState.CornerSlack);
    }

    [Fact]
    public void ANodeOfAFaceWithoutItsCurveIsNotLetBe()
    {
        double[] node = [0, Q[1], Q[2]];

        Assert.True(FamilySavedState.Farthest(Plane(), Node(P, Q, node, null), seams: true) > FamilySavedState.CornerSlack);
    }

    [Fact]
    public void ANodeBesideAChordWhoseEndIsOffTheCutIsNotLetBe()
    {
        // The seam is where the cut is: a cut moved up by 0.3 mm leaves the ends of the chord off it, so the node is no node of it.
        double[] node = [0, Q[1], Q[2]];

        Assert.True(FamilySavedState.Farthest(Plane(0.001), Node(P, Q, node, Cylinder()), seams: true) > FamilySavedState.CornerSlack);
    }

    [Fact]
    public void ANodeBesideTwoCornersThatNoEdgeJoinsIsNotLetBe()
    {
        // p and q lie on the cut, but no edge of the file runs between them: they are no chord.
        double[] node = [0, Q[1], Q[2]], far = [0.5, 2, 0.6];
        var face = Face(P, node, far);
        face.Surface = Cylinder();
        var other = Face(Q, [2, 2, 0.9], [2, 1.5, 0.9]);

        Assert.True(FamilySavedState.Farthest(Plane(), [face, other], seams: true) > FamilySavedState.CornerSlack);
    }

    [Fact]
    public void ANodeBesideAChordThatCrossesTheTurnOfTheAngleIsLetBeOnTheShortWayOnly()
    {
        // The chord runs from angle pi - 0.04 to -pi + 0.04: its box is the short way through pi, not the long way through 0.
        double[] p = [0, -Math.Cos(0.04), Math.Sin(0.04)], q = [1, -Math.Cos(0.04), -Math.Sin(0.04)];
        var cut = new List<GeoFace> { Face(p, q, [0.5, -0.9, 0]) };

        Assert.InRange(FamilySavedState.Farthest(cut, Node(p, q, [0.5, -1, 0], Cylinder(), [0.5, -0.9, 0]), seams: true), 0, FamilySavedState.CornerSlack);
        Assert.True(FamilySavedState.Farthest(cut, Node(p, q, [0.5, 1, 0], Cylinder(), [0.5, -0.9, 0]), seams: true) > FamilySavedState.CornerSlack);
    }

    [Fact]
    public void ANodeAroundTheTubeOfATorusIsNotLetBeWhereTheChordCrossesTheInnerEquator()
    {
        // The angle along the tube of a torus goes round: a chord across pi - 0.04 to -pi + 0.04 is a short one on the inside of the
        // ring, and its box is no span of the whole tube up to the outside.
        var torus = ExactSurface.RevolvedCircle([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], 3, 0, 1)!;
        double[] p = [3 - Math.Cos(0.04), 0, Math.Sin(0.04)], q = [(3 - Math.Cos(0.04)) * Math.Cos(0.1), (3 - Math.Cos(0.04)) * Math.Sin(0.1), -Math.Sin(0.04)];
        double[] third = [p[0], p[1] + 0.0001, p[2]];
        var cut = new List<GeoFace> { Face(p, q, third) };
        double[] outside = [4 * Math.Cos(0.05), 4 * Math.Sin(0.05), 0], inside = [2 * Math.Cos(0.05), 2 * Math.Sin(0.05), 0];

        Assert.True(FamilySavedState.Farthest(cut, Node(p, q, outside, torus, third), seams: true) > FamilySavedState.CornerSlack);
        Assert.InRange(FamilySavedState.Farthest(cut, Node(p, q, inside, torus, third), seams: true), 0, FamilySavedState.CornerSlack);
    }

    [Fact]
    public void ANodeOfAnotherFaceThanTheChordIsNotLetBe()
    {
        // The node is a corner of a face of its own, on the curve and in the box, but no edge of that face runs along the chord.
        // All the other corners are on the cut.
        double[] node = [0, Q[1], Q[2]];
        var chord = Node(P, Q, [0.5, 0.1, 0.6], Cylinder());
        var own = Face(node, [0.3, -0.5, 0.56], [-0.4, 1, 0.42]);
        own.Surface = Cylinder();

        Assert.True(FamilySavedState.Farthest(Plane(), [.. chord, own], seams: true) > FamilySavedState.CornerSlack);
    }

    [Fact]
    public void ANodeOfAFaceThatOnlyTouchesTheChordIsNotLetBe()
    {
        // The face of the node has the end q of the chord as a corner, but no edge of it runs along the chord.
        double[] node = [0, Q[1], Q[2]];
        var chord = new List<GeoFace> { Face(P, Q, [0.5, 0.1, 0.6]), Face(Q, P, [0.3, -0.5, 0.56]) };
        var own = Face(Q, [0.3, -0.5, 0.56], node);
        own.Surface = Cylinder();

        Assert.True(FamilySavedState.Farthest(Plane(), [.. chord, own], seams: true) > FamilySavedState.CornerSlack);
    }

    [Fact]
    public void AChordThatOnlyOneFaceHoldsIsNotLetBe()
    {
        // The edge p-q is the edge of one face only: it is no seam of two faces.
        double[] node = [0, Q[1], Q[2]];
        var face = Face(P, Q, node);
        face.Surface = Cylinder();

        Assert.True(FamilySavedState.Farthest(Plane(), [face], seams: true) > FamilySavedState.CornerSlack);
    }
}
