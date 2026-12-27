using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class ParameterDisplayUnitsTests
{
    // The spec a file with its own schema stores for a defined parameter decides the unit shown: an angle is never a length.
    [Fact]
    public void AnAngleSpecGivesDegreesNotMillimetres()
    {
        var units = RvtFileReader.DisplayUnits("autodesk.spec.aec:angle-1.0.0", "Angle");

        Assert.NotNull(units);
        Assert.Equal("\u00B0", units.Symbol);
        Assert.Equal(180.0 / Math.PI, units.Factor);
    }

    [Fact]
    public void ALengthSpecGivesMillimetres()
    {
        var units = RvtFileReader.DisplayUnits("autodesk.spec.aec:length-1.0.0", "Frame Width");

        Assert.NotNull(units);
        Assert.Equal("mm", units.Symbol);
        Assert.Equal(304.8, units.Factor);
    }

    // A Yes/No stored as a number has no unit: the scene reader leaves a value without an exact unit out.
    [Fact]
    public void AYesNoSpecHasNoUnit()
    {
        var units = RvtFileReader.DisplayUnits("autodesk.spec:spec.bool-1.0.0", "Up Flow Arrow");

        Assert.NotNull(units);
        Assert.Equal("", units.Symbol);
        Assert.Equal(1.0, units.Factor);
    }
}
