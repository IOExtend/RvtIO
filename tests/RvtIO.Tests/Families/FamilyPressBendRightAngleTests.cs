using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A press bend (<see cref="FamilyPressBendTests"/>) saved at a right angle or next to one is refused: its leg then runs
/// along an axis and the file keeps no sign of the way the line leans. Kept so that a reader which learns to read it has to prove the
/// sign of the lean first (the type would be drawn with the line square to an axis in every type where the radius happens to fit).</summary>
public class FamilyPressBendRightAngleTests
{
    [Theory]
    [InlineData(Math.PI / 2)]
    [InlineData(Math.PI / 2 - 1e-12)]
    [InlineData(Math.PI / 2 - 1e-7)]
    [InlineData(Math.PI / 2 - 1e-4)]
    public void APressBendSavedAtOrNextToARightAngleIsRefused(double saved) =>
        Assert.Null(FamilyModelBuilder.Build(FamilyPressBendTests.Records(saved)).Model);
}
