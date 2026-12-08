using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class CoarseDuctTapTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TapUsesTheReciprocalHostAndBranchConnectorPositions(bool reciprocal)
    {
        const int ductCategory = (int)BuiltInCategory.OST_DuctCurves;
        var host = new Element
        {
            Id = 1, CategoryId = ductCategory, MechanicalPlanStrokes = [new([0, -10, 8], [0, 10, 8], -1)],
            SerializedConnectorGraph = [(3, 0, []), (5, 0, []), (9, 0, reciprocal ? [(3, 10, 1)] : [])],
        };
        var branch = new Element
        {
            Id = 2, CategoryId = ductCategory, MechanicalPlanStrokes = [new([3, 2, 8], [7, 2, 8], -1)],
            SerializedConnectorGraph = [(7, 0, [(3, 11, 1)]), (8, 0, [])],
        };
        branch.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.RBS_CURVE_WIDTH_PARAM,
            "Width", StorageType.Double, 2d));
        var fitting = new Element
        {
            Id = 3, CategoryId = (int)BuiltInCategory.OST_DuctFitting, MechanicalPlanStrokes = [new([3, 2, 8], [2.5, 2, 8], 42)],
            SerializedConnectorGraph = [(11, 0, [(2, 7, 1)]), (10, 0, [(1, 9, 2)])],
        };
        var state = new ParsingState();
        state.NativeParams[1] = new();
        state.NativeParams[1].DoubleFields["3558#0:m_paramOnCurve"] = 0;
        state.NativeParams[1].DoubleFields["3558#1:m_paramOnCurve"] = 1;
        state.NativeParams[1].DoubleFields["3558#2:m_paramOnCurve"] = 0.6;
        state.NativeParams[2] = new();
        state.NativeParams[2].DoubleFields["771#0:m_paramOnCurve"] = 0;
        Element[] elements = [host, branch, fitting];
        ElementBuilder.ApplyMechanicalDuctTaps(elements, state, elements.ToDictionary(e => e.Id));

        if (!reciprocal)
        {
            Assert.Null(fitting.MechanicalPlanTap);
            return;
        }
        var tap = Assert.IsType<CoarseDuctTap>(fitting.MechanicalPlanTap);
        Assert.Equal(host.Id, tap.HostId);
        Assert.Equal(branch.Id, tap.BranchId);
        Assert.Equal(4, tap.Strokes.Count);
        Assert.Equal(new double[] { 0, 3, 8 }, tap.Strokes[0].Start);
        Assert.Equal(new double[] { 0.5, 3, 8 }, tap.Strokes[0].End);
        Assert.Equal(new double[] { 0.5, 1, 8 }, tap.Strokes[1].End);
        Assert.Equal(new double[] { 0, 1, 8 }, tap.Strokes[2].End);
        Assert.Equal(new double[] { 0.5, 2, 8 }, tap.Strokes[3].Start);
        Assert.Equal(new double[] { 3, 2, 8 }, tap.Strokes[3].End);
        Assert.All(tap.Strokes, stroke => Assert.Equal(42, stroke.StyleId));
    }
}
