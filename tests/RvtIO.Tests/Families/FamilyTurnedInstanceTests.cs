using RvtIO.Families;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

public class FamilyTurnedInstanceTests
{
    private const double Degree = Math.PI / 180;

    // A basis that stands 40 degrees from the first axis of the plane across the first axis: rows (0, cos, sin), (0, -sin, cos), (1, 0, 0).
    private static double[][] Stand(double degrees) =>
        [[0, Math.Cos(degrees * Degree), Math.Sin(degrees * Degree)], [0, -Math.Sin(degrees * Degree), Math.Cos(degrees * Degree)], [1, 0, 0]];

    private static readonly FamilyAngleTurn Turn = new(7, 45 * Degree, 1, 2, 1);

    // The label of the angle goes down 5 degrees and the plane of the instance goes with it, the same way: a label that is
    // smaller leaves the instance at the smaller angle.
    [Fact]
    public void ALabelThatGoesDownTurnsTheInstanceDown()
    {
        var (basis, refusal) = Turn.Turned(Stand(40), new Dictionary<long, double> { [7] = 40 * Degree });

        Assert.Null(refusal);
        var expected = Stand(35);
        for (int row = 0; row < 3; row++)
            for (int i = 0; i < 3; i++)
                Assert.Equal(expected[row][i], basis![row][i], 12);
    }

    [Fact]
    public void ALabelAsStoredLeavesTheBasis()
    {
        var (basis, refusal) = Turn.Turned(Stand(40), new Dictionary<long, double> { [7] = 45 * Degree });

        Assert.Null(refusal);
        Assert.Equal(Stand(40)[0], basis![0]);
    }

    [Fact]
    public void ATypeWithoutTheLabelIsUnderdetermined()
    {
        var (basis, refusal) = Turn.Turned(Stand(40), new Dictionary<long, double>());

        Assert.Null(basis);
        Assert.Equal("underdetermined", refusal!.Code);
    }

    // A line has no way: only a label within a quarter turn of the stored one gives the turn Revit takes.
    [Theory]
    [InlineData(45 + 91.0)]
    [InlineData(0.0)]
    [InlineData(180.0)]
    public void ALabelFarFromTheStoredOneIsRefused(double degrees)
    {
        var (basis, refusal) = Turn.Turned(Stand(40), new Dictionary<long, double> { [7] = degrees * Degree });

        Assert.Null(basis);
        Assert.Equal("unsupported-construct", refusal!.Code);
    }

    private static GeoFace Face(double[] normal, params double[][] corners) => new() { Normal = normal, OuterVertices = [.. corners] };

    // The corners of the two faces are the same to a hundred-millionth of a foot, and the side is 0.03 foot long: the planes
    // the two corner sets make are turned from each other by 4e-6 at most, which a stored normal may differ by.
    [Fact]
    public void ANormalThatTheCornersCanTellApartIsTheSame()
    {
        double[][] stored = [[0, 0, 0], [1, 0, 0], [1, 0.03, 0], [0, 0.03, 0]];
        double[][] built = [[0, 0, 0], [1, 0, 0], [1, 0.03, 1e-7], [0, 0.03, 0]];
        var normal = new double[] { 0, 3e-6, 1 };

        Assert.True(FamilySavedState.SameShape(Face(normal, built), Face([0, 0, 1], stored)));
    }

    // The same corners and a normal that is turned by more than they allow is another face.
    [Fact]
    public void ANormalTurnedMoreThanTheCornersAllowIsAnotherFace()
    {
        double[][] corners = [[0, 0, 0], [1, 0, 0], [1, 0.03, 0], [0, 0.03, 0]];

        Assert.False(FamilySavedState.SameShape(Face([0, 1e-3, 1], corners), Face([0, 0, 1], corners)));
    }

    // Corners that are further apart than the tolerance give no room for a turned normal.
    [Fact]
    public void ACornerOffTheToleranceAllowsNoTurnedNormal()
    {
        double[][] stored = [[0, 0, 0], [1, 0, 0], [1, 0.03, 0], [0, 0.03, 0]];
        double[][] built = [[0, 0, 0], [1, 0, 0], [1, 0.03, 1e-4], [0, 0.03, 0]];

        Assert.False(FamilySavedState.SameShape(Face([0, 3e-6, 1], built), Face([0, 0, 1], stored)));
    }

    // A corner stored twice within the gap makes a side the corners cannot turn a plane by: it allows no other normal.
    [Fact]
    public void ARepeatedCornerAllowsNoTurnedNormal()
    {
        double[][] stored = [[0, 0, 0], [1, 0, 0], [1, 1e-10, 0], [1, 0.03, 0], [0, 0.03, 0]];
        double[][] built = [[0, 0, 0], [1, 0, 0], [1, 1e-10, 0], [1, 0.03, 1e-7], [0, 0.03, 0]];

        Assert.False(FamilySavedState.SameShape(Face([0, 0.5, 1], built), Face([0, 0, 1], stored)));
        Assert.True(FamilySavedState.SameShape(Face([0, 3e-6, 1], built), Face([0, 0, 1], stored)));
    }
}
