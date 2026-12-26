using RvtIO.Families;
using RvtIO.Internal;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>Where the file cuts the seam of a curved face and its neighbour into a chord, the curved face of the file ends on the
/// chord and the neighbour reaches over the lune between chord and seam, while the shape built exactly keeps the curved face up to
/// the seam. A point of the built shape in that lune is let be; one that is not on the curve of the face, is not between chord and
/// seam, or has no neighbour of the file under it is not.</summary>
public class FamilyLuneTests
{
    // A torus about the Z axis whose tube, of radius 1, is about the circle of radius 3 at height 1: it rises from the plane z = 0
    // along the circle of radius 3, the seam.
    private static readonly ExactSurface Torus = ExactSurface.RevolvedCircle([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], 3, 1, 1)!;

    private static GeoFace Face(params double[][] ring) => new(ring[0], [0, 0, 1]) { OuterVertices = [.. ring] };

    private static double[] OnTorus(double radius, double degrees, double lift = 0) =>
        Place(radius, degrees, 1 - Math.Sqrt(1 - (radius - 3) * (radius - 3)) + lift);

    private static double[] Place(double radius, double degrees, double height) =>
        [radius * Math.Cos(degrees * Math.PI / 180), radius * Math.Sin(degrees * Math.PI / 180), height];

    // The seam from 0 to 45 degrees is cut into the chord of its two ends, with two nodes of the grid between them.
    private static readonly double[] From = Place(3, 0, 0), To = Place(3, 45, 0);
    private static double[] Between(double part) => [.. From.Zip(To, (a, b) => a + part * (b - a))];

    // The facets of the curved face end on the chord; the neighbour is the plane z = 0 outside it.
    private static List<GeoFace> Stored(bool neighbourOutside = true)
    {
        var curved = Face(From, Between(1.0 / 3), Between(2.0 / 3), To, OnTorus(2.4, 45), OnTorus(2.4, 0));
        curved.Surface = Torus;
        var inside = Face(From, Between(1.0 / 3), Between(2.0 / 3), To, Place(2.6, 45, 0), Place(2.6, 0, 0));
        var outside = Face(From, Between(1.0 / 3), Between(2.0 / 3), To, Place(4, 45, 0), Place(4, 0, 0));
        return [curved, neighbourOutside ? outside : inside];
    }

    // A small face of the shape built exactly, on the torus.
    private static List<GeoFace> Built(double radius, double degrees, double lift = 0, double side = 0.01) =>
    [
        Face(OnTorus(radius, degrees, lift), OnTorus(radius + side, degrees, lift), OnTorus(radius + side, degrees + 0.2, lift),
            OnTorus(radius, degrees + 0.2, lift)),
    ];

    // Half way along the chord the lune is from the radius 2.77 of the chord to 3.
    [Theory]
    [InlineData(2.85, 22)]
    [InlineData(2.95, 22)]
    [InlineData(2.9, 5)]
    [InlineData(2.99, 40)]
    public void APointOfTheCurvedFaceBetweenTheChordAndTheSeamIsLetBe(double radius, double degrees)
    {
        Assert.InRange(FamilySavedState.FarthestBeyond(Built(radius, degrees), Stored()), 0, FamilySavedState.CornerSlack);
    }

    [Fact]
    public void AChordWhoseEndsAreNotOnTheSeamLeavesTheLuneOut()
    {
        // The same cut, but the chord ends 0.1 inside the seam: it is no chord of the seam.
        double[] from = Place(2.9, 0, 0), to = Place(2.9, 45, 0);
        var curved = Face(from, to, OnTorus(2.4, 45), OnTorus(2.4, 0));
        curved.Surface = Torus;
        var outside = Face(from, to, Place(4, 45, 0), Place(4, 0, 0));

        Assert.True(FamilySavedState.FarthestBeyond(Built(2.85, 22), [curved, outside]) > FamilySavedState.CornerSlack);
    }

    [Fact]
    public void APointOnTheSeamBetweenTheEndsOfTheChordIsLetBe()
    {
        var seam = Face(Place(3, 20, 0), Place(3, 20.01, 0), Place(3, 20.02, 0));

        Assert.InRange(FamilySavedState.FarthestBeyond([seam], Stored()), 0, FamilySavedState.CornerSlack);
    }

    // The far side of the tube is on the same surface at the same turn, and over the chord in a plan view, but it is no strip
    // between the chord and the seam: the file has nothing there.
    [Theory]
    [InlineData(2.9, 22)]
    [InlineData(2.99, 5)]
    public void APointOfTheSameSurfaceAtAnotherPlaceAlongItsProfileIsNotLetBe(double radius, double degrees)
    {
        double[] Far(double r, double d) => Place(r, d, 1 + Math.Sqrt(1 - (r - 3) * (r - 3)));
        var far = new List<GeoFace> { Face(Far(radius, degrees), Far(radius + 0.01, degrees), Far(radius + 0.01, degrees + 0.2), Far(radius, degrees + 0.2)) };

        Assert.True(FamilySavedState.FarthestBeyond(far, Stored()) > FamilySavedState.CornerSlack);
    }

    [Fact]
    public void APointOffTheCurveOfTheFaceIsNotLetBe()
    {
        Assert.True(FamilySavedState.FarthestBeyond(Built(2.9, 22, lift: 0.002), Stored()) > FamilySavedState.CornerSlack);
    }

    [Theory]
    [InlineData(2.9, 50)] // beyond the end of the chord
    [InlineData(2.9, -5)] // before its start
    public void APointBesideTheEndsOfTheChordIsNotLetBe(double radius, double degrees)
    {
        Assert.True(FamilySavedState.FarthestBeyond(Built(radius, degrees), Stored()) > FamilySavedState.CornerSlack);
    }

    [Fact]
    public void APointPastTheSeamIsNotLetBe()
    {
        // The tube goes on up beyond the seam, where the plane is no neighbour of the file under it that the chord left over it.
        Assert.True(FamilySavedState.FarthestBeyond(Built(3.05, 22), Stored()) > FamilySavedState.CornerSlack);
    }

    [Fact]
    public void ANeighbourThatDoesNotReachOverTheLuneLeavesItsPointsOut()
    {
        Assert.True(FamilySavedState.FarthestBeyond(Built(2.9, 22), Stored(neighbourOutside: false)) > FamilySavedState.CornerSlack);
    }
}
