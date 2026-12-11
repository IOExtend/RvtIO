using System.Reflection;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The fields few elements carry live in side objects of <see cref="Element"/> (views, details, plan graphics, structure,
/// materials, host types, family symbols, detail levels, other rare fields and remapped 64-bit source IDs); they read and copy as plain properties did.</summary>
public class ElementSideObjectTests
{
    private static readonly string[] SideObjects =
        ["_view", "_detail", "_planGraphics", "_structure", "_material", "_hostType", "_familySymbol", "_detailLevel", "_rare", "_sourceIds"];

    [Fact]
    public void ShallowCopyKeepsRareFieldsAndChangesThemIndependently()
    {
        double[][] nodes = [[0.0, 1.0]];
        var source = new Element
        {
            SectionViewerId = 1,
            ImageHolderId = 2,
            FlexDuctAxisNodes = nodes,
            StructuralConnectionTypes = (3, 4),
            HasShadingAppearance = true,
            SerializedVariableLayerIndex = 5,
            SymbolFamilyId = 6,
            HasMediumAlternatives = true,
            SerializedHostParentId = 7,
            NativeHostId = 8L + int.MaxValue,
        };

        var copy = source.ShallowCopy();
        Assert.Equal(1, copy.SectionViewerId);
        Assert.Equal(2, copy.ImageHolderId);
        Assert.Same(nodes, copy.FlexDuctAxisNodes);
        Assert.Equal((3, 4), copy.StructuralConnectionTypes);
        Assert.True(copy.HasShadingAppearance);
        Assert.Equal(5, copy.SerializedVariableLayerIndex);
        Assert.Equal(6, copy.SymbolFamilyId);
        Assert.True(copy.HasMediumAlternatives);
        Assert.Equal(7, copy.SerializedHostParentId);
        Assert.Equal(8L + int.MaxValue, copy.NativeHostId);

        copy.SectionViewerId = null;
        copy.ImageHolderId = 20;
        copy.FlexDuctAxisNodes = null;
        copy.StructuralConnectionTypes = null;
        copy.HasShadingAppearance = false;
        copy.SerializedVariableLayerIndex = null;
        copy.SymbolFamilyId = 60;
        copy.HasMediumAlternatives = false;
        copy.SerializedHostParentId = null;
        copy.NativeHostId = null;
        copy.NativeId = 9L + int.MaxValue;

        Assert.Equal(1, source.SectionViewerId);
        Assert.Equal(2, source.ImageHolderId);
        Assert.Same(nodes, source.FlexDuctAxisNodes);
        Assert.Equal((3, 4), source.StructuralConnectionTypes);
        Assert.True(source.HasShadingAppearance);
        Assert.Equal(5, source.SerializedVariableLayerIndex);
        Assert.Equal(6, source.SymbolFamilyId);
        Assert.True(source.HasMediumAlternatives);
        Assert.Equal(7, source.SerializedHostParentId);
        Assert.Equal(8L + int.MaxValue, source.NativeHostId);
        Assert.Null(source.NativeId);
        Assert.Null(copy.SectionViewerId);
        Assert.Equal(20, copy.ImageHolderId);
        Assert.False(copy.HasShadingAppearance);
        Assert.Equal(60, copy.SymbolFamilyId);
        Assert.Null(copy.NativeHostId);
        Assert.Equal(9L + int.MaxValue, copy.NativeId);
        Assert.Equal(9L + int.MaxValue, copy.ElementId);
    }

    [Fact]
    public void WritingDefaultsToAnElementWithoutRareFieldsCreatesNoSideObject()
    {
        var element = new Element
        {
            ViewCrop = null,
            HasSavedOrthographicProjection = false,
            DetailCircle = null,
            PipeFitting = null,
            RebarBars = null,
            HasShadingAppearance = false,
            SerializedHostTypeLayers = null,
            FamilyCutLoops = null,
            HasMediumAlternatives = false,
            CoarseSurfaceArea = null,
            ExtraHostIds = null,
            NativeId = null,
            NativeTypeId = null,
            NativeHostId = null,
        };

        foreach (string name in SideObjects)
            Assert.Null(typeof(Element).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(element));
        Assert.False(element.HasSavedOrthographicProjection);
        Assert.False(element.HasShadingAppearance);
        Assert.False(element.HasMediumAlternatives);
        Assert.Null(element.CoarseSurfaceArea);
        Assert.Equal(element.Id, element.ElementId);
        Assert.Null(element.HostElementId);
    }

    [Fact]
    public void EverySideObjectIsCopiedByShallowCopy()
    {
        var source = new Element
        {
            SectionViewerId = 1,
            ImageHolderId = 2,
            PipeFitting = null,
            FlexDuctAxisNodes = [],
            RebarBars = null,
            JoistSystem = null,
            StructuralConnectionTypes = (1, 2),
            SerializedMaterialName = "m",
            SerializedHostTypeShellLayers = (0, 1),
            SerializedCutLoopCount = 1,
            CoarseSurfaceArea = 1.5,
            SerializedGroupFamilyLabel = "g",
            NativeTypeId = 10L + int.MaxValue,
        };
        var copy = source.ShallowCopy();

        foreach (string name in SideObjects)
        {
            var field = typeof(Element).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
            object? original = field.GetValue(source);
            object? copied = field.GetValue(copy);
            Assert.NotNull(original);
            Assert.NotNull(copied);
            Assert.NotSame(original, copied);
        }
    }
}
