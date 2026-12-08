using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>The tree that the cut of family forms looks up faces and triangles in gives what trying each of them gives.</summary>
public class FamilyCombineBoxesTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void TheTreeFindsTheBoxesThatTryingEachOfThemFinds(int axes)
    {
        var random = new Random(axes);
        double[] Corner() => [.. Enumerable.Range(0, axes).Select(_ => random.Next(0, 40) / 4.0)];
        // Many small boxes and a few that reach across.
        var boxes = Enumerable.Range(0, 500).Select(i =>
        {
            var low = Corner();
            return (Low: low, High: low.Select(value => value + random.Next(0, i % 50 == 0 ? 40 : 3) / 4.0).ToArray());
        }).ToArray();
        var tree = new FamilyCombine.Boxes([.. boxes.Select(box => box.Low)], [.. boxes.Select(box => box.High)]);

        for (int query = 0; query < 200; query++)
        {
            var at = Corner();
            bool Holds(double[] low, double[] high) =>
                Enumerable.Range(0, axes).All(axis => low[axis] <= at[axis] + 0.5 && high[axis] >= at[axis]);

            Assert.Equal(Enumerable.Range(0, boxes.Length).Where(i => Holds(boxes[i].Low, boxes[i].High)), tree.Find(Holds));
        }
    }

    [Fact]
    public void ATreeOfNoBoxesFindsNone() => Assert.Empty(new FamilyCombine.Boxes([], []).Find((_, _) => true));
}
