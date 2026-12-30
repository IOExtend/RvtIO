using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The facts a scene keeps from the stored placement of a family instance.</summary>
public class FamilyPlacementFactsTests
{
    [Theory]
    [InlineData(0, 0, 0, true)]
    [InlineData(1, 0, 0, false)]
    [InlineData(0, 1, 0, null)]
    [InlineData(0, 0, 1, null)]
    public void OnlyAFreeInstanceCanBeUnanchored(int references, int workPlane, int connectors, bool? unanchored)
    {
        var native = new TfBlockDeserializer.NativeParams();
        native.Fields["1794:m_refs#"] = references;
        native.Fields["1794:m_workPlaneBased"] = workPlane;
        native.Fields["1794:m_pConnectorManager"] = connectors;
        var element = new Element();
        ElementBuilder.ApplyFamilyPlacement(native, element);
        Assert.Equal(unanchored, element.InstanceIsUnanchored);
    }

    [Fact]
    public void PlacementOfAnInstanceAndFactsOfItsFamilyAreKept()
    {
        var native = new TfBlockDeserializer.NativeParams();
        native.Fields["1794:m_masterSymbolId"] = 20;
        native.Fields["m_assocLevelId"] = 30;
        native.Fields["m_hostId"] = 40;
        native.DoubleFields["1795:m_elevation"] = 2;
        native.Fields["1772:m_refTypeIds@0"] = 0;
        native.Fields["1772:m_elevationFixed"] = 1;
        native.Fields["1773:m_inPlace"] = 0;
        native.Fields["1773:m_lightSourceDefBits"] = 34;
        var element = new Element();
        ElementBuilder.ApplyFamilyPlacement(native, element);
        Assert.Equal(new InstancePlacement(2, 30, -1, 40, false), element.Placement);
        Assert.False(element.UnhostedFamilyIsInPlace);
        Assert.True(element.FamilyElevationIsFixed);
        Assert.Equal(34, element.FamilyLightSourceBits);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 500)]
    public void ASceneReadKeepsTheValueTheElementStores(bool keepStored, int expected)
    {
        const int type = 20, key = 200_000, material = 500;
        var parameter = new Parameter { Id = key, Value = 0, StorageType = StorageType.Integer, FromNativeFields = true };
        var element = new Element { Id = 10, TypeId = type, Parameters = [parameter] };
        var target = new Element { Id = material, Category = "Materials" };
        var state = new ParsingState();
        state.FamilySymbolBlockElemIds[type] = new() { [key] = material };
        ElementBuilder.PropagateFamilySymbolParameters(new RevitFileInfo { Elements = [element] }, state, [],
            new Dictionary<int, Element> { [10] = element, [material] = target }, keepStored: keepStored);
        Assert.Equal(expected, parameter.Value);
    }
}
