using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

public class CoarsePipeElbowTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PaperSizeChangesTheElbowAndBothConnectedPipeEnds(bool reciprocal)
    {
        var a = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_PipeCurves, MechanicalPlanStrokes = [new([8, 0, 3], [1, 0, 3], -1)],
            SerializedConnectorGraph = [(4, 0, [(3, 5, 1)])],
        };
        var b = new Element
        {
            Id = 2, CategoryId = (int)BuiltInCategory.OST_PipeCurves, MechanicalPlanStrokes = [new([0, 1, 3], [0, 8, 3], -1)],
            SerializedConnectorGraph = [(7, 0, reciprocal ? [(3, 6, 1)] : [])],
        };
        var elbow = new Element
        {
            Id = 3, CategoryId = (int)BuiltInCategory.OST_PipeFitting,
            MechanicalPlanPipeElbow = new([0, 0, 3], 1, [1, 0, 3], [0, 1, 3], [new([1, 0, 3], [0, 1, 3], 12)]),
            SerializedConnectorGraph = [(5, 0, [(1, 4, 1)]), (6, 0, [(2, 7, 1)])],
        };
        var doc = RvtDocument.FromInfo(new RevitFileInfo { Elements = [a, b, elbow], PipeFittingAnnotationSize = 0.12 });

        var result = PlanPrinter.CollectPipeElbowStrokes(doc, [elbow], _ => true, 50, 0, 10);

        var fittingStroke = Assert.Single(result[elbow.Id]);
        if (!reciprocal)
        {
            Assert.Single(result);
            Assert.Equal(new double[] { 1, 0, 3 }, fittingStroke.Start);
            return;
        }
        Assert.Equal(new double[] { 3, 0, 3 }, fittingStroke.Start);
        Assert.Equal(new double[] { 0, 3, 3 }, fittingStroke.End);
        Assert.Equal(fittingStroke.Start, Assert.Single(result[a.Id]).End);
        Assert.Equal(fittingStroke.End, Assert.Single(result[b.Id]).Start);
    }
}
