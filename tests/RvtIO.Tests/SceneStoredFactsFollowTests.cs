using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Scene values that must follow from the stored facts only: an unset entry is not a value, and a derived
/// value does not replace a measured one.</summary>
public class SceneStoredFactsFollowTests
{
    private static Parameter Stored(BuiltInParameter id, object value) => new()
    {
        Id = (int)id, Value = value, FromNativeFields = true,
        StorageType = value switch { double => StorageType.Double, string => StorageType.String, _ => StorageType.Integer },
        Definition = new Definition { Id = (int)id, BuiltInParameter = id.ToString(), Name = id.ToString() },
    };

    private static Parameter Reference(BuiltInParameter id, int value)
    {
        var parameter = Stored(id, value);
        parameter.StorageType = StorageType.ElementId;
        parameter.HasNoRevitValue = value < 0;
        return parameter;
    }

    private static Element ThermalAsset(int id) => new()
    {
        Id = id, CategoryId = -2000924,
        Parameters =
        [
            Stored(BuiltInParameter.THERMAL_MATERIAL_PARAM_EMISSIVITY, 0.9),
            Stored(BuiltInParameter.PHY_MATERIAL_PARAM_THERMAL_CONDUCTIVITY, 0.034 / 0.3048),
            Stored(BuiltInParameter.PHY_MATERIAL_PARAM_STRUCTURAL_DENSITY, 200 * 0.3048 * 0.3048 * 0.3048),
            Stored(BuiltInParameter.PHY_MATERIAL_PARAM_STRUCTURAL_SPECIFIC_HEAT, 710 / (0.3048 * 0.3048)),
        ],
    };

    private static Element Material(int id, string name, params int[] assets) => new()
    {
        Id = id, SerializedMaterialName = name, CategoryId = (int)BuiltInCategory.OST_Materials, References = [.. assets],
    };

    private static List<(string Name, string Text)> ReadType(string recordClass, HostTypeFields fields, double? validatedWidth, params Element[] others)
    {
        var type = new Element
        {
            Id = 1, NativeRootClassName = recordClass, SerializedHostTypeFields = fields,
            ValidatedBasicWallTypeWidthFeet = recordClass == "BasicWallType" ? validatedWidth : null,
        };
        var info = new RevitFileInfo { Elements = [type, .. others], Metadata = new() { RevitVersion = "2022" }, MaterialAssetsComplete = true };
        info.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)> { [12] = ("Solid", []) };
        return new SceneParameters(RvtDocument.FromInfo(info)).Read(type, isType: true).Select(property => (property.Name, property.Value.Text)).ToList();
    }

    // A furniture instance whose offset comes from its origin unless a stored offset is listed.
    private static List<string> OffsetTexts(params Parameter[] offsets)
    {
        var instance = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Furniture, NativeHeaderCategoryId = (int)BuiltInCategory.OST_Furniture,
            InstanceOriginZ = 2.0, Placement = new InstancePlacement(null, null, null, null, false) { CurveDriverIsNull = true },
            Parameters = [Reference(BuiltInParameter.ELEM_TYPE_PARAM, 3), .. offsets],
        };
        var info = new RevitFileInfo
        {
            Elements = [instance, new Element { Id = 3, SymbolFamilyId = 4 }, new Element { Id = 4, FamilyInstancesHaveHostOffset = true }],
            Metadata = new() { RevitVersion = "2022" },
        };
        return new SceneParameters(RvtDocument.FromInfo(info)).Read(instance, isType: false)
            .Where(property => property.Name == "Offset from Host").Select(property => property.Value.Text).ToList();
    }

    // The unset entry comes before or after the stored one: the stored offset is the one shown either way.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AStoredOffsetIsShownWhateverTheOrderOfTheUnsetEntry(bool unsetFirst)
    {
        var unset = Stored(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM, 1e30);
        var stored = Stored(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM, 0.5);
        Assert.Equal(["152.4 mm"], OffsetTexts(unsetFirst ? [unset, stored] : [stored, unset]));
    }

    // A layer whose width is unset contributes neither a thickness nor a resistance; the fill row stays.
    [Theory]
    [InlineData(1e30, false)]
    [InlineData(0.5, true)]
    public void FloorThicknessAndResistanceNeedEveryLayerWidth(double width, bool known)
    {
        var fields = new HostTypeFields(-1, 0, 2, 1, -1) { Layers = [(width, 20)] };
        var names = ReadType("FloorAttributes", fields, null, Material(20, "Wool", 30), ThermalAsset(30));
        Assert.Equal(known, names.Exists(p => p.Name == "Default Thickness"));
        Assert.Equal(known, names.Exists(p => p.Name == "Thermal Resistance (R)"));
        Assert.Contains(names, p => p.Name == "Coarse Scale Fill Color");
    }

    // The unset sentinel is not a wall width, while a stored width is listed.
    [Theory]
    [InlineData(1e30, false)]
    [InlineData(0.25, true)]
    public void BasicWallWidthIsNotTheUnsetSentinel(double width, bool listed)
    {
        var fields = new HostTypeFields(-1, 0, 2, 1, -1) { Layers = [(0.25, 20)] };
        Assert.Equal(listed, ReadType("BasicWallType", fields, width, Material(20, "Wool")).Exists(p => p.Name == "Width"));
    }

    // The cell is the opening: a measured area that the file stores is kept, and only an absent one is derived from the cell.
    [Theory]
    [InlineData(true, "1.48645 m\u00B2")]
    [InlineData(false, "1.85806 m\u00B2")]
    public void AMeasuredPanelAreaIsNotReplacedByTheAreaOfItsCell(bool measured, string expected)
    {
        var panel = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_CurtainWallPanels, NativeHeaderCategoryId = (int)BuiltInCategory.OST_CurtainWallPanels,
            CurtainCellSize = (4.0, 5.0),
            Parameters = [Reference(BuiltInParameter.ELEM_TYPE_PARAM, 3)],
        };
        if (measured) panel.Parameters.Add(Stored(BuiltInParameter.HOST_AREA_COMPUTED, 16.0));
        var info = new RevitFileInfo { Elements = [panel, new Element { Id = 3, SymbolFamilyId = 4 }, new Element { Id = 4 }], Metadata = new() { RevitVersion = "2022" } };
        var areas = new SceneParameters(RvtDocument.FromInfo(info)).Read(panel, isType: false)
            .Where(property => property.Name == "Area").Select(property => property.Value.Text).ToList();
        Assert.Equal([expected], areas);
    }
}
