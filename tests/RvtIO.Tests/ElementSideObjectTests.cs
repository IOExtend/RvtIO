using System.Reflection;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The fields few elements carry live in side objects of <see cref="Element"/> (views, details, plan graphics, structure,
/// materials, host types, family symbols, detail levels, other rare fields, fields of a few percent of the elements and remapped 64-bit source IDs); they read and copy as plain properties did.</summary>
public class ElementSideObjectTests
{
    private static readonly string[] SideObjects =
        ["_view", "_detail", "_planGraphics", "_structure", "_material", "_hostType", "_familySymbol", "_detailLevel", "_rare", "_sourceIds", "_sparse"];

    // One reference of the element holds all of them but the last.
    private static object? SideObject(Element element, string name) => typeof(Element)
        .GetMember(name, BindingFlags.Instance | BindingFlags.NonPublic).Single() switch
        {
            FieldInfo field => field.GetValue(element),
            var member => ((PropertyInfo)member).GetValue(element),
        };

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
            MediumSolidTotals = null,
            ColumnAttachment = null,
            OwnSingleFamilyCutout = null,
            SerializedAreaScheme = null,
            ExtensibleStorage = null,
            DebugNativeFields = null,
            RefStrings = null,
            TypeGuessOnNoType = 0,
            TypeIdOnNoType = 0,
            ValidatedIfcTypeObjectName = null,
            ValidatedIfcTypeOwnName = null,
            SuperInstanceId = null,
            SketchLoops = null,
            SketchPlaneDatumId = null,
            BoundingBoxDimensionParamIds = null,
            ValidatedOriginalFamilySymbolId = null,
            NativeNamedParameters = null,
            CuttingElementIds = null,
            CutOutSteps = null,
            Layers = null,
            Transform = null,
            LevelShells = new Element().LevelShells,
            LevelSolidCounts = new Element().LevelSolidCounts,
        };

        foreach (string name in (string[])["_parts", .. SideObjects])
            Assert.Null(SideObject(element, name));
        Assert.Equal([null, null, null], element.LevelShells);
        Assert.Equal([0, 0, 0], element.LevelSolidCounts);
        Assert.False(element.HasSavedOrthographicProjection);
        Assert.False(element.HasShadingAppearance);
        Assert.False(element.HasMediumAlternatives);
        Assert.Null(element.CoarseSurfaceArea);
        Assert.Equal(element.Id, element.ElementId);
        Assert.Null(element.HostElementId);
        Assert.Null(element.MediumSolidTotals);
        Assert.Equal(0, element.TypeIdOnNoType);
        Assert.Null(element.SuperInstanceId);
        Assert.Null(element.CutOutSteps);
    }

    [Fact]
    public void SparseFieldsReadBackAndChangeIndependentlyInACopy()
    {
        var loops = new List<List<double[]>> { new() { new[] { 1.0, 2.0, 3.0 } } };
        var cuts = new List<int> { 4, 5 };
        var steps = new List<(ushort ClassId, int ElementId, bool Cutout)> { (6, 7, true) };
        int[] dimensions = new int[] { 8 };
        var named = new[] { (-9, true) };
        var source = new Element
        {
            MediumSolidTotals = (1.5, 2.5),
            ColumnAttachment = (true, 3.5, 4),
            SerializedAreaScheme = ("scheme", "description"),
            ExtensibleStorage = [],
            DebugNativeFields = new() { ["a:b"] = 1 },
            RefStrings = new() { ["1"] = ["s"] },
            TypeGuessOnNoType = 12,
            TypeIdOnNoType = 13,
            ValidatedIfcTypeObjectName = "Family:Type",
            ValidatedIfcTypeOwnName = "Type",
            SuperInstanceId = 14,
            SketchLoops = loops,
            SketchPlaneDatumId = 15,
            BoundingBoxDimensionParamIds = dimensions,
            ValidatedOriginalFamilySymbolId = 16,
            NativeNamedParameters = named,
            CuttingElementIds = cuts,
            CutOutSteps = steps,
        };

        var copy = source.ShallowCopy();
        Assert.Equal((1.5, 2.5), copy.MediumSolidTotals);
        Assert.Equal((true, 3.5, 4), copy.ColumnAttachment);
        Assert.Equal(("scheme", "description"), copy.SerializedAreaScheme);
        Assert.NotNull(copy.ExtensibleStorage);
        Assert.Equal(1, copy.DebugNativeFields!["a:b"]);
        Assert.Equal(["s"], copy.RefStrings!["1"]);
        Assert.Equal(12, copy.TypeGuessOnNoType);
        Assert.Equal(13, copy.TypeIdOnNoType);
        Assert.Equal("Family:Type", copy.ValidatedIfcTypeObjectName);
        Assert.Equal("Type", copy.ValidatedIfcTypeOwnName);
        Assert.Equal(14, copy.SuperInstanceId);
        Assert.Same(loops, copy.SketchLoops);
        Assert.Equal(15, copy.SketchPlaneDatumId);
        Assert.Same(dimensions, copy.BoundingBoxDimensionParamIds);
        Assert.Equal(16, copy.ValidatedOriginalFamilySymbolId);
        Assert.Same(named, copy.NativeNamedParameters);
        Assert.Same(cuts, copy.CuttingElementIds);
        Assert.Same(steps, copy.CutOutSteps);

        copy.MediumSolidTotals = null;
        copy.TypeIdOnNoType = 0;
        copy.SuperInstanceId = 99;
        copy.CutOutSteps = null;
        copy.BoundingBoxDimensionParamIds ??= [];

        Assert.Equal((1.5, 2.5), source.MediumSolidTotals);
        Assert.Equal(13, source.TypeIdOnNoType);
        Assert.Equal(14, source.SuperInstanceId);
        Assert.Same(steps, source.CutOutSteps);
        Assert.Null(copy.MediumSolidTotals);
        Assert.Equal(0, copy.TypeIdOnNoType);
        Assert.Equal(99, copy.SuperInstanceId);
        Assert.Null(copy.CutOutSteps);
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
            SuperInstanceId = 11,
            Layers = [],
            Transform = new(),
            LevelSolidCounts = [1, 2, 3],
        };
        var copy = source.ShallowCopy();
        Assert.Same(source.Layers, copy.Layers);
        Assert.Same(source.Transform, copy.Transform);
        Assert.Same(source.LevelSolidCounts, copy.LevelSolidCounts);
        copy.Layers = null;
        Assert.NotNull(source.Layers);

        foreach (string name in SideObjects)
        {
            object? original = SideObject(source, name);
            object? copied = SideObject(copy, name);
            Assert.NotNull(original);
            Assert.NotNull(copied);
            Assert.NotSame(original, copied);
        }
    }
}
