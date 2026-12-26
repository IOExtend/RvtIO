using RvtIO.Model;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

public class ExactIfcStringParameterResolverTests
{
    [Fact]
    public void ResolveReference_UsesInstanceBeforeTypeAndPreservesWhitespaceValue()
    {
        var instance = ElementWithParameter("Re fer ence", StorageType.String, "   ");
        var type = ElementWithParameter("Reference", StorageType.String, "Type value");

        ExactIfcStringParameterResult result =
            ExactIfcStringParameterResolver.ResolveReference(instance, type);

        Assert.Equal(ExactIfcStringParameterState.Value, result.State);
        Assert.Equal("   ", result.Value);
    }

    [Fact]
    public void ResolveReference_EmptyInstanceFallsThroughToTypeThenTypeSuffix()
    {
        var instance = ElementWithParameter("Reference", StorageType.String, "");
        var type = ElementWithParameter("reference [type]", StorageType.String, "Type suffix");

        ExactIfcStringParameterResult result =
            ExactIfcStringParameterResolver.ResolveReference(instance, type);

        Assert.Equal(ExactIfcStringParameterState.Value, result.State);
        Assert.Equal("Type suffix", result.Value);
    }

    [Fact]
    public void ResolveReference_AsksForTheTypePartOnlyWhenTheInstanceHasNone()
    {
        var withValue = ElementWithParameter("Reference", StorageType.String, "Instance value");
        var empty = ElementWithParameter("Reference", StorageType.String, "");
        var type = ElementWithParameter("Reference [Type]", StorageType.String, "Type suffix");
        var asked = new List<Element>();
        ExactIfcStringParameterResult TypePart(Element element)
        {
            asked.Add(element);
            return ExactIfcStringParameterResolver.ResolveTypeReference(element);
        }

        Assert.Equal("Instance value", ExactIfcStringParameterResolver.ResolveReference(withValue, type, TypePart).Value);
        Assert.Empty(asked);
        Assert.Equal("Type suffix", ExactIfcStringParameterResolver.ResolveReference(empty, type, TypePart).Value);
        Assert.Same(type, Assert.Single(asked));
        Assert.Equal(ExactIfcStringParameterState.Absent, ExactIfcStringParameterResolver.ResolveReference(empty, null, TypePart).State);
        Assert.Single(asked);
        Assert.Equal(ExactIfcStringParameterResolver.ResolveReference(empty, type),
            ExactIfcStringParameterResolver.ResolveReference(empty, type, TypePart));
    }

    [Fact]
    public void ResolveReference_LeavesInstanceAndTypeParametersInScratch()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var instance = ElementWithParameter("Reference", StorageType.String, "");
        var type = ElementWithParameter("reference [type]", StorageType.String, "Type suffix");
        scratch.ArchiveParameters(instance);
        scratch.ArchiveParameters(type);
        var storedInstance = instance.ReadParameters;
        var storedType = type.ReadParameters;

        var result = ExactIfcStringParameterResolver.ResolveReference(instance, type);

        Assert.Equal(ExactIfcStringParameterState.Value, result.State);
        Assert.Equal("Type suffix", result.Value);
        Assert.Same(storedInstance, instance.ReadParameters);
        Assert.Same(storedType, type.ReadParameters);
    }

    [Theory]
    [InlineData(StorageType.Double, 12.5)]
    [InlineData(StorageType.Integer, 12)]
    [InlineData(StorageType.ElementId, 12)]
    [InlineData(StorageType.String, "{Element.Name}")]
    [InlineData(StorageType.String, "u{Element.Name}")]
    public void Resolve_PresentButUnreproducibleValueBlocksFallback(
        StorageType storageType, object value)
    {
        var element = ElementWithParameter("Reference", storageType, value);

        ExactIfcStringParameterResult result =
            ExactIfcStringParameterResolver.Resolve(element, "Reference");

        Assert.Equal(ExactIfcStringParameterState.Blocked, result.State);
        Assert.Null(result.Value);
    }

    [Fact]
    public void Resolve_ConflictingDuplicateBlocksButIdenticalDuplicatesAreOrderIndependent()
    {
        var conflicting = ElementWithParameter("Reference", StorageType.String, "First");
        conflicting.Parameters.Add(Parameter("Reference", StorageType.String, "Second", 20));
        Assert.Equal(ExactIfcStringParameterState.Blocked,
            ExactIfcStringParameterResolver.Resolve(conflicting, "Reference").State);

        var identical = ElementWithParameter("Reference", StorageType.String, "Same");
        identical.Parameters.Add(Parameter("REF ERENCE", StorageType.String, "Same", 20));
        ExactIfcStringParameterResult identicalResult =
            ExactIfcStringParameterResolver.Resolve(identical, "Reference");
        Assert.Equal(ExactIfcStringParameterState.Value, identicalResult.State);
        Assert.Equal("Same", identicalResult.Value);
    }

    [Theory]
    [InlineData("IfcExportAs", StorageType.String, "IfcWall")]
    [InlineData("ifc export as", StorageType.String, "IfcWall")]
    [InlineData("IfcExportAs", StorageType.String, "")]
    [InlineData("IfcExportAs", StorageType.String, null)]
    [InlineData("IfcExportAs", StorageType.String, "{Element.Name}")]
    [InlineData("IFCTYPE [TYPE]", StorageType.Integer, 3)]
    [InlineData("IfcExportType", StorageType.Double, double.NaN)]
    [InlineData("IfcExportAsSomething", StorageType.String, "IfcWall")]
    [InlineData("Reference", StorageType.String, "IfcWall")]
    public void AnyPresent_MatchesResolveForEveryName(string name, StorageType storageType, object? value)
    {
        string[] names = ["IfcExportAs", "IfcExportType", "IfcType",
            "IfcExportAs[Type]", "IfcExportType[Type]", "IfcType[Type]"];
        var element = ElementWithParameter(name, storageType, value);
        element.Parameters.Add(Parameter("IfcType", StorageType.String, "", 20));

        bool expected = names.Any(propertyName =>
            ExactIfcStringParameterResolver.Resolve(element, propertyName).State
                != ExactIfcStringParameterState.Absent);

        Assert.Equal(expected, ExactIfcStringParameterResolver.AnyPresent(element, names));
    }

    private static Element ElementWithParameter(
        string name, StorageType storageType, object? value) => new()
    {
        Parameters = [Parameter(name, storageType, value, 10)],
    };

    private static Parameter Parameter(
        string name, StorageType storageType, object? value, int id) => new()
    {
        Id = id,
        Definition = new Definition { Id = id, Name = name },
        StorageType = storageType,
        Value = value,
    };
}
