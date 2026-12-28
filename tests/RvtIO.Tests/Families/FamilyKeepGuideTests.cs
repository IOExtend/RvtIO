using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

// A guide (the slope of a drawn line that only agrees with a type) is met by moving what the relations leave free. A place a form
// uses that the relations leave free is kept where it is stored instead, so a guide that only that place could meet is not met.
public class FamilyKeepGuideTests
{
    private const long Width = 100;

    // FamilySolverTests.Model: 0 the anchored centre, 1 and 2 the sides, 3 apart as stored, both placed by the relations. A second
    // form stands on the free places 7 to 10 (7 at -1.5), which the relations do not name; a guide keeps 2 and 7 three apart.
    private static FamilyModel Sides()
    {
        var model = FamilySolverTests.Model();
        var other = new FamilyExtrusion(21, [[new(7, 9, -1), new(8, 9, -1), new(8, 10, -1), new(7, 10, -1)]], 2, 5, 6,
            new Dictionary<FamilyFaceKey, int>(), null, null);
        return model with
        {
            Variables = [.. model.Variables, new(-1.5, false), new(1, false), new(0, false), new(1, false)],
            Extrusions = [.. model.Extrusions, other],
            Guides = [new([new(2, 1), new(7, -1)], null, 1, 3, 12)],
        };
    }

    [Fact]
    public void AFreePlaceThatTheTypeKeepsWhereItIsStoredMeetsTheGuideOrTheTypeIsRefused()
    {
        var model = Sides();

        // As saved the free place is where the guide has it.
        var saved = FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 3 }, keepStored: true);
        Assert.Null(saved.Refusal);
        Assert.Equal(-1.5, saved.Positions![7]);
        // Another width moves the side the guide names; the free place stays at -1.5, where the guide is not met.
        Assert.NotNull(FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 4 }, keepStored: true).Refusal);
    }

    [Fact]
    public void ThePageRefusesAsCSharpDoes()
    {
        var codes = FamilyTypeProgramTests.AssertSame(FamilyTypeProgramTests.Prepared(Sides()), [(Width, 3)], [(Width, 4)]);

        Assert.Equal("", codes[0]);
        Assert.NotEqual("", codes[1]);
    }
}
