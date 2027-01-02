using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;
using Kind = RvtIO.Parsing.WideBlockWalker.CaptureKind;
using Capture = RvtIO.Parsing.WideBlockWalker.Capture;

namespace RvtIO.Tests;

/// <summary>The user-entered mass of a fabric sheet type, which Scene lists only where Revit holds a value.</summary>
public class SheetTypeMassTests
{
    [Fact]
    public void UnsetUserEnteredMassIsNotStored()
    {
        Assert.Equal(50.0, SheetMassOf(50.0));
        // the finite unset sentinel of a double, and a value that is not a number
        Assert.Null(SheetMassOf(1e30));
        Assert.Null(SheetMassOf(double.NaN));
        Assert.Null(SheetMassOf(0));
    }

    private static object? SheetMassOf(double mass)
    {
        List<Capture> root =
        [
            new("FabricSheetType.m_isSheetMassCalculated", Kind.Integer, 0, 0, null, true, -1, "", ""),
            new("FabricSheetType.m_userEnteredSheetMass", Kind.Real, 0, mass, null, true, -1, "", ""),
        ];
        return RebarReader.SheetTypeValues(root).SingleOrDefault(value => value.ParameterId == RebarReader.SheetMass).Value;
    }
}
