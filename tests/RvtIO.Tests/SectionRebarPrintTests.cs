using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

public class SectionRebarPrintTests
{
    [Fact]
    public void SectionRebarUsesItsModelPlacementAndClipsAtBothDepthPlanesAndTheCrop()
    {
        const double foot = 304.8;
        var visible = Rebar(1, [0, 0, 1], [1, 1, 0], 5);
        var hidden = Rebar(2, [0, 2, 1], [1, 0, 0], 5);
        var endOn = Rebar(3, [2, 0, 1], [0, 1, 0], 5);
        var croppedOut = Rebar(4, [0, 0, 3], [1, 1, 0], 5);
        var crossesFar = Rebar(5, [0, 0, 1], [0.5, 1, 0], 5);
        var document = RvtDocument.FromInfo(new RevitFileInfo
            { Elements = [visible, hidden, endOn, croppedOut, crossesFar] });
        double[] right = [1, 0, 0], up = [0, 0, 1], look = [0, 1, 0];
        var crop = (0d, 0d, 2.5 * foot, 2 * foot);

        var pieces = ElevationPrinter.CollectSectionRebar(document, right, up, look, foot, 3 * foot,
            crop, new HashSet<int> { hidden.Id }, null);
        Assert.Collection(pieces,
            piece => Assert.Equal(2.5 * foot, piece.Points[1].X, 9),
            piece => Assert.All(piece.Points, point => Assert.Equal((2 * foot, foot), point)),
            piece =>
            {
                Assert.Equal(foot / 2, piece.Points[0].X, 9);
                Assert.Equal(1.5 * foot, piece.Points[1].X, 9);
            });

        Assert.Empty(ElevationPrinter.CollectSectionRebar(document, right, up, look, foot, 3 * foot,
            crop, null, [(int)BuiltInCategory.OST_Rebar]));

        static Element Rebar(int id, double[] origin, double[] axis, double end) => new()
        {
            Id = id, CategoryId = (int)BuiltInCategory.OST_Rebar,
            RebarBars = new(10, 0, null, [], ModelDiameter: 0.04,
                ModelPaths: [[new(false, origin, axis, [], 0, 0, end)]]),
        };
    }
}
