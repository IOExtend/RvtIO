using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>In a file read by its own schema a text placeholder of the type is not filled with a number the symbols list for an
/// instance, a placeholder follows the stored kind of its definition, and the spec identifier next to a key is no value.</summary>
public class OwnSchemaTypePlaceholderTests
{
    private const int Definition = 501;

    private static ParsingState State(bool wide)
    {
        var state = new ParsingState();
        if (wide) (state.WideSchema, state.R22View) = (new FileSchema(new SchemaDocument()), true);
        state.OwnedElementClassRoots[Definition] = new(1, 2870);
        state.ElemClassIdx[Definition] = 2873;
        state.ElemClassIdx[20] = 1829;
        state.ElemClassIdx[10] = 1794;
        var stored = new TfBlockDeserializer.NativeParams();
        stored.Fields["2870:m_pParamDef.class"] = 612;
        stored.StringFields[TfClassNames.Key("ParamDefValue", "m_specTypeId")] = "autodesk.spec.aec:length-1.0.0";
        state.NativeParams[Definition] = stored;
        state.NativeParams[10] = new TfBlockDeserializer.NativeParams();
        return state;
    }

    private static (RevitFileInfo Info, Element Instance) Model(double listed)
    {
        var instance = new Element { Id = 10, TypeId = 20 };
        instance.Parameters.Add(BipHelpers.MakeBipParam(Definition, "Thickness", StorageType.Double, listed));
        var type = new Element { Id = 20, References = [Definition] };
        var definition = new Element { Id = Definition, TypeId = -1, Name = "Thickness" };
        return (new RevitFileInfo { Elements = [instance, type, definition] }, instance);
    }

    private static void Run(RevitFileInfo info, ParsingState state) =>
        ElementBuilder.PropagateTypeElementIdParams(info, state, info.Elements.ToDictionary(element => element.Id));

    [Fact]
    public void ANumberListedFromTheSymbolsIsNotKeptOverATextPlaceholderOfTheType()
    {
        var (info, instance) = Model(0.5);

        Run(info, State(wide: true));

        var parameter = instance.Parameters.Single(p => p.Id == Definition);
        Assert.Equal(StorageType.String, parameter.StorageType);
        Assert.Equal("", parameter.Value);
        Assert.True(parameter.HasNoRevitValue);
    }

    [Fact]
    public void ANumberTheInstanceStoresItselfStands()
    {
        var (info, instance) = Model(0.5);
        var state = State(wide: true);
        state.NativeParams[10].NamedParams.Add(new TfBlockDeserializer.NamedParamRecord(Definition, null, 0.5, 0, 0, false, false));

        Run(info, state);

        var parameter = instance.Parameters.Single(p => p.Id == Definition);
        Assert.Equal(StorageType.Double, parameter.StorageType);
        Assert.Equal(0.5, parameter.Value);
    }

    [Theory]
    [InlineData(true, 0.5, 0.5)]
    [InlineData(true, 1.0, "")] // the instance has the number of another symbol
    [InlineData(false, 0.5, "")]
    public void ANumberTheTypeStoresStandsWhereItsReferencesLieBehindDoubles(bool behindDoubles, double ofType, object expected)
    {
        var (info, instance) = Model(0.5);
        info.Elements[1].ReferencesBehindDoubles = behindDoubles;
        var state = State(wide: true);
        state.NativeParams[20] = new TfBlockDeserializer.NativeParams();
        state.NativeParams[20].NamedParams.Add(new TfBlockDeserializer.NamedParamRecord(Definition, null, ofType, 0, 0, false, false));

        Run(info, state);

        Assert.Equal(expected, instance.Parameters.Single(p => p.Id == Definition).Value);
    }

    /// <summary>The entry of a parameter has a slot for a real number and one for an integer. A zero in the slot the parameter does not use
    /// is no zero the type stores.</summary>
    [Theory]
    [InlineData(2866, 0.0, 1, 0.0, "")]     // yes/no: the type stores yes
    [InlineData(2866, 0.0, 0, 0.0, 0.0)]
    [InlineData(2866, 0.0, 1, 1.0, 1.0)]
    [InlineData(612, 0.0, 1, 0.0, 0.0)]     // a length: the integer slot does not count
    [InlineData(612, 1.0, 0, 0.0, "")]
    [InlineData(0, 0.0, 1, 0.0, "")]        // the kind is unknown
    [InlineData(0, 0.0, 0, 0.0, 0.0)]
    [InlineData(0, 0.0, 1, 1.0, 1.0)]
    public void AZeroOfTheUnusedSlotIsNoNumberTheTypeStores(int definitionClass, double real, int whole, double listed, object expected)
    {
        var (info, instance) = Model(listed);
        info.Elements[1].ReferencesBehindDoubles = true;
        var state = State(wide: true);
        if (definitionClass == 0) state.NativeParams[Definition] = new TfBlockDeserializer.NativeParams();
        else state.NativeParams[Definition].Fields["2870:m_pParamDef.class"] = definitionClass;
        if (definitionClass == 2866) state.NativeParams[Definition].StringFields.Clear();
        state.NativeParams[20] = new TfBlockDeserializer.NativeParams();
        state.NativeParams[20].NamedParams.Add(new TfBlockDeserializer.NamedParamRecord(Definition, null, real, 0, whole, false, false));

        Run(info, state);

        Assert.Equal(expected, instance.Parameters.First(p => p.Id == Definition).Value);
    }

    [Theory]
    [InlineData(0.5, 0.25, 0.5)] // another number than the one of the listed type
    [InlineData(0.5, 0.5, "")]
    [InlineData(0.0, 0.25, "")]
    public void TheNumberOfTheSymbolTheInstanceIsPlacedWithStands(double ofSymbol, double ofType, object expected)
    {
        var (info, instance) = Model(0.5);
        var state = State(wide: true);
        state.NativeParams[10].Fields["2237:m_symbolId"] = 21;
        state.ElemClassIdx[21] = 1829;
        foreach (var (id, number) in new[] { (21u, ofSymbol), (20u, ofType) })
        {
            state.NativeParams[id] = new TfBlockDeserializer.NativeParams();
            state.NativeParams[id].NamedParams.Add(new TfBlockDeserializer.NamedParamRecord(Definition, null, number, 0, 0, false, false));
        }

        Run(info, state);

        Assert.Equal(expected, instance.Parameters.Single(p => p.Id == Definition).Value);
    }

    [Theory]
    [InlineData(30, 30)] // a material
    [InlineData(502, "")] // the id of another parameter
    [InlineData(31, "")] // no element
    public void AnElementTheListNamesStands(int target, object expected)
    {
        var (info, instance) = Model(0.5);
        (instance.Parameters[0].StorageType, instance.Parameters[0].Value) = (StorageType.ElementId, target);
        info.Elements.Add(new Element { Id = 30, Name = "Steel" });
        info.Elements.Add(new Element { Id = 502, Name = "Width", Category = "OST_GenericModel" });
        var state = State(wide: true);
        state.OwnedElementClassRoots[502] = new(1, 2870);

        Run(info, state);

        Assert.Equal(expected, instance.Parameters.Single(p => p.Id == Definition).Value);
    }

    [Fact]
    public void AFileOfTheRevit2022LayoutKeepsTheListedNumber()
    {
        var (info, instance) = Model(0.5);

        Run(info, State(wide: false));

        Assert.Equal(0.5, instance.Parameters.Single(p => p.Id == Definition).Value);
    }

    [Fact]
    public void ThePlaceholderOfAStoredYesNoDefinitionIsNotANumberWhateverTheScannedSpecSays()
    {
        var wideState = State(wide: true);
        wideState.NativeParams[Definition].Fields["2870:m_pParamDef.class"] = 2866;
        wideState.NativeParams[Definition].StringFields.Clear();
        wideState.ForgeParamDefs[Definition] = ("autodesk.parameter.aec.revit.fake", "Thickness");
        wideState.ForgeParamSpecs["autodesk.parameter.aec.revit.fake"] = "autodesk.spec.aec:number-1.0.0";
        var wide = new Element { Id = 30, TypeId = 20 };
        var info = new RevitFileInfo { Elements = [wide, new Element { Id = 20, References = [Definition] },
            new Element { Id = Definition, TypeId = -1, Name = "Thickness" }] };

        Run(info, wideState);
        var wideParameter = wide.Parameters.Single(p => p.Id == Definition);

        var layoutState = State(wide: false);
        layoutState.ForgeParamDefs[Definition] = ("autodesk.parameter.aec.revit.fake", "Thickness");
        layoutState.ForgeParamSpecs["autodesk.parameter.aec.revit.fake"] = "autodesk.spec.aec:number-1.0.0";
        var layout = new Element { Id = 30, TypeId = 20 };
        var layoutInfo = new RevitFileInfo { Elements = [layout, new Element { Id = 20, References = [Definition] },
            new Element { Id = Definition, TypeId = -1, Name = "Thickness" }] };

        Run(layoutInfo, layoutState);

        Assert.Equal(StorageType.String, wideParameter.StorageType);
        Assert.Equal(StorageType.Double, layout.Parameters.Single(p => p.Id == Definition).StorageType);
    }

    [Theory]
    [InlineData(true, 1502, "")]     // a definition with a category is still no value
    [InlineData(true, 1503, 1503)]
    [InlineData(false, 1502, 1502)]  // the Revit 2022 reading is left as it is
    public void AnotherDefinitionPairedInTheSymbolBlockIsNotTheValueOfAParameter(bool wide, int paired, object expected)
    {
        var state = State(wide);
        state.OwnedElementClassRoots[1502] = new(1, 2870);
        state.FamilySymbolBlockElemIds[20] = new() { [1501] = paired };
        var instance = new Element { Id = 30, TypeId = 20 };
        instance.Parameters.Add(BipHelpers.MakeBipParam(1501, "Lower length", StorageType.String, ""));
        var info = new RevitFileInfo { Elements = [instance, new Element { Id = 20 },
            new Element { Id = 1502, Name = "Upper length", Category = "OST_Casework" }, new Element { Id = 1503, Category = "OST_Materials" }] };

        ElementBuilder.PropagateFamilySymbolParameters(info, state, [], info.Elements.ToDictionary(e => e.Id));

        Assert.Equal(expected, Assert.Single(instance.Parameters).Value);
    }

    [Fact]
    public void TheSpecIdentifierNextToAKeyIsNoValueForANumber()
    {
        var state = State(wide: true);
        var instance = new Element { Id = 10 };
        instance.Parameters.Add(BipHelpers.MakeBipParam(Definition, "Thickness", StorageType.Double, 10.0));
        var texts = new Dictionary<int, string> { [Definition] = "autodesk.spec.aec:number-1.0.0", [502] = "autodesk.spec.aec:number-1.0.0" };

        ElementBuilder.ApplyTypeStrings(instance, new(), texts, state, isInstanceSpecific: true);

        Assert.Equal(StorageType.Double, instance.Parameters.Single(p => p.Id == Definition).StorageType);
        Assert.Equal(10.0, instance.Parameters.Single(p => p.Id == Definition).Value);
        Assert.DoesNotContain(instance.Parameters, p => p.Id == 502);
    }
}
