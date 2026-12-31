using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A Yes/No parameter of a file read by its own schema keeps the flag the file stores.</summary>
public class OwnSchemaFlagValueTests
{
    private static ParsingState State(bool ownSchema) =>
        new() { WideSchema = ownSchema ? new FileSchema(new SchemaDocument()) : null, R22View = true };

    private static void DefineYesNo(ParsingState state, uint id, string wrongSpec)
    {
        var definition = new TfBlockDeserializer.NativeParams();
        definition.Fields["2870:m_pParamDef.class"] = 2866; // ParamDefYesNo
        state.NativeParams[id] = definition;
        // the scan behind the spec table pairs the definition with the spec of another one
        state.ForgeParamDefs[id] = ("autodesk.parameter.aec:wrong-1.0.0", null);
        state.ForgeParamSpecs["autodesk.parameter.aec:wrong-1.0.0"] = wrongSpec;
    }

    [Fact]
    public void FamilyParamStorageFromSpec_OfAnOwnSchemaFile_TakesTheStoredKindBeforeTheScannedSpec()
    {
        var wide = State(true);
        DefineYesNo(wide, 40, "autodesk.spec.aec:length-2.0.0");
        Assert.Equal(StorageType.Integer, ElementBuilder.FamilyParamStorageFromSpec(wide, 40));

        // the layout of Revit 2022 keeps the scanned spec
        var layout2022 = State(false);
        DefineYesNo(layout2022, 40, "autodesk.spec.aec:length-2.0.0");
        Assert.Equal(StorageType.Double, ElementBuilder.FamilyParamStorageFromSpec(layout2022, 40));
    }

    [Fact]
    public void IsEmptyValue_CountsANumberZeroAsASlotOnly()
    {
        Assert.True(RvtFileReader.IsEmptyValue(new Parameter { Value = 0.0 }));
        Assert.True(RvtFileReader.IsEmptyValue(new Parameter { Value = 0 }));
        Assert.False(RvtFileReader.IsEmptyValue(new Parameter { Value = 1 }));
        Assert.False(RvtFileReader.IsEmptyValue(new Parameter { Value = 0.984 }));
    }
}
