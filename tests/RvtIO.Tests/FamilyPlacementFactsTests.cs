using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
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
        native.Fields["1794:m_pCurveDriver"] = 0;
        native.Fields["1794:m_useOffsetPos"] = 0;
        native.Fields["1794:m_refs#"] = references;
        native.Fields["1794:m_workPlaneBased"] = workPlane;
        native.Fields["1794:m_pConnectorManager"] = connectors;
        var element = new Element();
        ElementBuilder.ApplyFamilyPlacement(native, element);
        Assert.Equal(unanchored, element.InstanceIsUnanchored);
    }

    // A field that was not read is not a stored zero: the driver of an instance whose class has no mapping is not known to be none.
    [Theory]
    [InlineData("1794:m_pCurveDriver")]
    [InlineData("1794:m_workPlaneBased")]
    [InlineData("1794:m_useOffsetPos")]
    [InlineData("1794:m_pConnectorManager")]
    public void AnUnreadFieldOfTheGuardIsNotAStoredZero(string unread)
    {
        var native = new TfBlockDeserializer.NativeParams();
        foreach (string field in new[] { "1794:m_pCurveDriver", "1794:m_workPlaneBased", "1794:m_useOffsetPos", "1794:m_pConnectorManager" })
            native.Fields[field] = 0;
        native.Fields["1794:m_refs#"] = 0;
        Assert.True(native.Fields.Remove(unread));
        var element = new Element();
        ElementBuilder.ApplyFamilyPlacement(native, element);
        Assert.Null(element.InstanceIsUnanchored);
    }

    [Fact]
    public void PlacementOfAnInstanceAndFactsOfItsFamilyAreKept()
    {
        var native = new TfBlockDeserializer.NativeParams();
        native.Fields["1794:m_masterSymbolId"] = 20;
        native.Fields["m_assocLevelId"] = 30;
        native.Fields["m_scheduleOnlyLevelId"] = -1;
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

    // an id the record did not give is not "no host" or "no level": the height of the origin is not the elevation then
    [Theory]
    [InlineData(null, -1, -1, true)]
    [InlineData("m_hostId", -1, -1, false)]
    [InlineData("m_assocLevelId", -1, -1, false)]
    [InlineData("m_scheduleOnlyLevelId", -1, -1, false)]
    // a driver of a class without a mapping is not decoded: the instance may be driven
    [InlineData("1794:m_pCurveDriver", -1, -1, false)]
    [InlineData(null, 5, -1, true)]
    [InlineData("m_hostId", 5, -1, false)]
    [InlineData("m_assocLevelId", 5, -1, false)]
    public void ElevationFromTheOriginNeedsTheHostAndTheLevelsRead(string? unread, int level, int host, bool listed)
    {
        const int instance = 1, symbol = 2, family = 3;
        var native = new TfBlockDeserializer.NativeParams();
        native.Fields["1794:m_masterSymbolId"] = symbol;
        native.Fields["m_assocLevelId"] = level;
        native.Fields["m_scheduleOnlyLevelId"] = -1;
        native.Fields["m_hostId"] = host;
        native.Fields["1794:m_pCurveDriver"] = 0;
        if (unread != null) Assert.True(native.Fields.Remove(unread));
        var element = new Element
        {
            Id = instance, TypeId = symbol, CategoryId = (int)BuiltInCategory.OST_Furniture, InstanceOriginZ = 1,
            Parameters = [new Parameter
            {
                Id = (int)BuiltInParameter.ELEM_TYPE_PARAM, Value = symbol, StorageType = StorageType.ElementId,
                Definition = new Definition { Id = (int)BuiltInParameter.ELEM_TYPE_PARAM, Name = "ELEM_TYPE_PARAM", BuiltInParameter = "ELEM_TYPE_PARAM" },
            }],
        };
        ElementBuilder.ApplyFamilyPlacement(native, element);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [element, new Element { Id = symbol, SymbolFamilyId = family }, new Element { Id = family, FamilyElevationIsFixed = true }],
        });
        Assert.Equal(listed, new SceneParameters(document).Read(element, false).Any(property => property.Name == "Elevation from Level"));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(null, false)]
    public void OnlyADecodedNullDriverLetsTheOriginGiveTheOffsetFromHost(int? driver, bool listed)
    {
        var native = new TfBlockDeserializer.NativeParams();
        native.Fields["1794:m_masterSymbolId"] = 2;
        if (driver is int value) native.Fields["1794:m_pCurveDriver"] = value;
        var element = new Element
        {
            Id = 1, TypeId = 2, CategoryId = (int)BuiltInCategory.OST_Furniture, InstanceOriginZ = 1,
            Parameters = [new Parameter
            {
                Id = (int)BuiltInParameter.ELEM_TYPE_PARAM, Value = 2, StorageType = StorageType.ElementId,
                Definition = new Definition { Id = (int)BuiltInParameter.ELEM_TYPE_PARAM, Name = "ELEM_TYPE_PARAM", BuiltInParameter = "ELEM_TYPE_PARAM" },
            }],
        };
        ElementBuilder.ApplyFamilyPlacement(native, element);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [element, new Element { Id = 2, SymbolFamilyId = 3 }, new Element { Id = 3, FamilyInstancesHaveHostOffset = true }],
        });
        Assert.Equal(listed, new SceneParameters(document).Read(element, false).Any(property => property.Name == "Offset from Host"));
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
