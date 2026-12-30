using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The display unit of a parameter by its measurement spec. Revit's internal units are SI with the foot in place of
/// the metre, so a factor of 1 is right only for a quantity without a length in it.</summary>
public class ParameterDisplayUnitsTests
{
    private static readonly UnitSchemaEvaluator.UnitConversions Sdk = UnitSchemaEvaluator.EvaluateDisplay(
        new TfBlockDeserializer.DocumentSchemaMap(0, 0, []), out _)!;

    private static Parameter Number(string spec, double value)
    {
        var parameter = new Parameter { Id = 900, StorageType = StorageType.Double, Value = value };
        parameter.SetDisplayUnits(RvtFileReader.DisplayUnits(spec, null)!);
        return parameter;
    }

    [Theory]
    [InlineData("aec:length", "millimeters", "mm")]
    [InlineData("aec:distance", "millimeters", "mm")]
    [InlineData("aec:decimalSheetLength", "millimeters", "mm")]
    [InlineData("aec:sheetLength", "millimeters", "mm")]
    [InlineData("aec.electrical:cableTraySize", "millimeters", "mm")]
    [InlineData("aec.electrical:conduitSize", "millimeters", "mm")]
    [InlineData("aec.electrical:wireDiameter", "millimeters", "mm")]
    [InlineData("aec.hvac:ductInsulationThickness", "millimeters", "mm")]
    [InlineData("aec.hvac:ductLiningThickness", "millimeters", "mm")]
    [InlineData("aec.hvac:ductSize", "millimeters", "mm")]
    [InlineData("aec.hvac:roughness", "millimeters", "mm")]
    [InlineData("aec.piping:pipeDimension", "millimeters", "mm")]
    [InlineData("aec.piping:pipeInsulationThickness", "millimeters", "mm")]
    [InlineData("aec.piping:pipeSize", "millimeters", "mm")]
    [InlineData("aec.piping:roughness", "millimeters", "mm")]
    [InlineData("aec.structural:barDiameter", "millimeters", "mm")]
    [InlineData("aec.structural:crackWidth", "millimeters", "mm")]
    [InlineData("aec.structural:displacement", "millimeters", "mm")]
    [InlineData("aec.structural:reinforcementCover", "millimeters", "mm")]
    [InlineData("aec.structural:reinforcementLength", "millimeters", "mm")]
    [InlineData("aec.structural:reinforcementSpacing", "millimeters", "mm")]
    [InlineData("aec.structural:sectionDimension", "millimeters", "mm")]
    [InlineData("aec.structural:sectionProperty", "millimeters", "mm")]
    [InlineData("aec.infrastructure:stationing", "millimeters", "mm")]
    [InlineData("aec.infrastructure:stationingInterval", "millimeters", "mm")]
    [InlineData("aec:area", "squareMeters", "m\u00B2")]
    [InlineData("aec.hvac:crossSection", "squareMeters", "m\u00B2")]
    [InlineData("aec.structural:sectionArea", "squareMeters", "m\u00B2")]
    [InlineData("aec.structural:reinforcementArea", "squareMeters", "m\u00B2")]
    [InlineData("aec.structural:surfaceAreaPerUnitLength", "squareMetersPerMeter", "m\u00B2/m")]
    [InlineData("aec.structural:reinforcementAreaPerUnitLength", "squareMetersPerMeter", "m\u00B2/m")]
    [InlineData("aec:volume", "cubicMeters", "m\u00B3")]
    [InlineData("aec.piping:volume", "cubicMeters", "m\u00B3")]
    [InlineData("aec.structural:reinforcementVolume", "cubicMeters", "m\u00B3")]
    [InlineData("aec:angle", "degrees", "\u00B0")]
    [InlineData("aec:siteAngle", "degrees", "\u00B0")]
    [InlineData("aec.structural:rotation", "degrees", "\u00B0")]
    [InlineData("aec.hvac:temperature", "kelvin", "K")]
    [InlineData("aec.piping:temperature", "kelvin", "K")]
    [InlineData("aec.electrical:temperature", "kelvin", "K")]
    [InlineData("aec.electrical:colorTemperature", "kelvin", "K")]
    [InlineData("aec.hvac:temperatureDifference", "celsiusInterval", "\u0394\u00B0C")]
    [InlineData("aec.electrical:current", "amperes", "A")]
    [InlineData("aec.electrical:potential", "volts", "V")]
    [InlineData("aec.electrical:power", "watts", "W")]
    [InlineData("aec.hvac:power", "watts", "W")]
    [InlineData("aec.electrical:wattage", "watts", "W")]
    [InlineData("aec.hvac:coolingLoad", "watts", "W")]
    [InlineData("aec.hvac:heatingLoad", "watts", "W")]
    [InlineData("aec.hvac:heatGain", "watts", "W")]
    [InlineData("aec.electrical:apparentPower", "voltAmperes", "VA")]
    [InlineData("aec.electrical:frequency", "hertz", "Hz")]
    [InlineData("aec.electrical:illuminance", "lux", "lx")]
    [InlineData("aec.electrical:luminousFlux", "lumens", "lm")]
    [InlineData("aec.electrical:luminousIntensity", "candelas", "cd")]
    [InlineData("aec:energy", "joules", "J")]
    [InlineData("aec.structural:energy", "joules", "J")]
    [InlineData("aec.hvac:pressure", "pascals", "Pa")]
    [InlineData("aec.piping:pressure", "pascals", "Pa")]
    [InlineData("aec.structural:stress", "pascals", "Pa")]
    [InlineData("aec.structural:force", "newtons", "N")]
    [InlineData("aec.structural:linearForce", "newtonsPerMeter", "N/m")]
    [InlineData("aec.structural:areaForce", "newtonsPerSquareMeter", "N/m\u00B2")]
    [InlineData("aec.structural:moment", "newtonMeters", "N\u00B7m")]
    [InlineData("aec.structural:mass", "kilograms", "kg")]
    [InlineData("aec.structural:massPerUnitLength", "kilogramsPerMeter", "kg/m")]
    [InlineData("aec:massDensity", "kilogramsPerCubicMeter", "kg/m\u00B3")]
    [InlineData("aec.piping:density", "kilogramsPerCubicMeter", "kg/m\u00B3")]
    [InlineData("aec.hvac:velocity", "metersPerSecond", "m/s")]
    [InlineData("aec.piping:velocity", "metersPerSecond", "m/s")]
    [InlineData("aec.hvac:airFlow", "litersPerSecond", "L/s")]
    [InlineData("aec.piping:flow", "litersPerSecond", "L/s")]
    public void TheFactorIsRevitsConversionToTheUnitOfTheSymbol(string spec, string unit, string symbol)
    {
        var parameter = Number($"autodesk.spec.{spec}-1.0.0", 1.0);

        Assert.Equal(symbol, parameter.UnitSymbol);
        Assert.True(Sdk.TryFromInternal(1.0 + Offset(unit), "autodesk.unit.unit:" + unit, out double expected));
        // The factor of a volume is kept to nine digits.
        Assert.InRange(parameter.ConversionFactor!.Value / expected, 1 - 1e-8, 1 + 1e-8);

        static double Offset(string unit) => Sdk.GetNormal("autodesk.unit.unit:" + unit)!.Core.Offset;
    }

    [Theory]
    [InlineData("aec.hvac:pressure", 5.486400000000001, "18 Pa")]
    [InlineData("aec.hvac:airFlow", 2.0129360031248495, "57 L/s")]
    [InlineData("aec.electrical:potential", 1291.6692833361, "120 V")]
    [InlineData("aec.hvac:temperature", 293.0, "293 K")]
    public void AStoredValueIsShownInItsUnit(string spec, double stored, string shown)
        => Assert.Equal(shown, Number($"autodesk.spec.{spec}-1.0.0", stored).AsValueString());

    [Theory]
    [InlineData("aec:number")]
    [InlineData("aec:slope")]
    [InlineData("aec.hvac:factor")]
    [InlineData("aec.electrical:demandFactor")]
    public void APlainNumberHasNoSymbolAndTheFactorOne(string spec)
    {
        var parameter = Number($"autodesk.spec.{spec}-1.0.0", 0.5);

        Assert.Equal(("", 1.0), (parameter.UnitSymbol, parameter.ConversionFactor));
    }

    [Theory]
    [InlineData("aec.hvac:viscosity")]
    [InlineData("aec.structural:momentOfInertia")]
    [InlineData("aec:notASpecOfRevit")]
    public void ASpecWithoutAKnownConversionHasNoUnitAndShowsTheStoredNumber(string spec)
    {
        string id = $"autodesk.spec.{spec}-1.0.0";
        var parameter = Number(id, 2.5);

        Assert.Equal(id, parameter.SpecType);
        Assert.Null(parameter.UnitSymbol);
        Assert.Null(parameter.ConversionFactor);
        Assert.Equal(2.5.ToString(System.Globalization.CultureInfo.InvariantCulture), parameter.AsValueString());
    }

    // The spec a file with its own schema stores for a defined parameter decides the unit shown: an angle is never a length.
    [Fact]
    public void TheSpecComesBeforeTheName()
    {
        var units = RvtFileReader.DisplayUnits("autodesk.spec.aec:angle-1.0.0", "Frame Width");

        Assert.Equal(("\u00B0", 180.0 / Math.PI), (units?.Symbol, units?.Factor));
    }

    // A Yes/No stored as a number has no unit: the scene reader leaves a value without an exact unit out.
    [Fact]
    public void AYesNoSpecHasNoUnit()
    {
        var units = RvtFileReader.DisplayUnits("autodesk.spec:spec.bool-1.0.0", "Up Flow Arrow");

        Assert.NotNull(units);
        Assert.Equal((null, null), (units.Symbol, units.Factor));
    }
}
