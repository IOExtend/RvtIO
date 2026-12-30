using System.Reflection;
using RvtIO.Ifc;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A parameter whose definition belongs to the family of a component nested in the symbol stays in the parameter list, but no
/// window or door size is read from it.</summary>
public class NestedComponentParameterTests
{
    private const int OwnFamily = 900, OtherFamily = 901, Own = 5, Nested = 6, Unnamed = 7, Plain = 8;

    private static ParsingState State()
    {
        var state = new ParsingState { WideSchema = new FileSchema(new SchemaDocument()), R22View = true };
        void Definition(int id, int? family)
        {
            var native = new TfBlockDeserializer.NativeParams();
            if (family is int owner) native.Fields["m_famId"] = owner;
            state.NativeParams[(uint)id] = native;
        }
        Definition(Own, OwnFamily);
        Definition(Nested, OtherFamily);
        Definition(Unnamed, 0);
        // Records under the ids a parameter without an id of its own would be looked up by.
        Definition(0, OtherFamily);
        state.NativeParams[unchecked((uint)-1001000)] = state.NativeParams[0];
        // Plain has no definition record at all.
        return state;
    }

    private static Parameter Number(int id, string name, double value) =>
        new() { Id = id, Definition = new Definition { Id = id, Name = name }, StorageType = StorageType.Double, Value = value };

    private static Element Instance(int? familyId, params int[] parameterIds)
    {
        var element = new Element { Id = 100, SymbolFamilyId = familyId };
        foreach (int id in parameterIds) element.Parameters.Add(Number(id, "Width", 1.5));
        return element;
    }

    [Fact]
    public void AParameterOfAnotherFamilyIsMarked_AndTheOthersAreNot()
    {
        var element = Instance(OwnFamily, Own, Nested, Unnamed, Plain);

        ElementBuilder.MarkNestedComponentParameters([element], State(), new Dictionary<int, Element>());

        Assert.Equal([Nested], element.NestedComponentParamIds);
        Assert.Equal(4, element.Parameters.Count); // the list itself is untouched
    }

    [Fact]
    public void TheFamilyOfAnInstanceComesFromItsType()
    {
        var type = new Element { Id = 200, SymbolFamilyId = OwnFamily };
        var instance = Instance(null, Own, Nested);
        instance.Parameters.Add(new Parameter { Definition = new Definition { Name = "ELEM_TYPE_PARAM" }, Value = 200 });

        ElementBuilder.MarkNestedComponentParameters([instance], State(), new Dictionary<int, Element> { [200] = type });

        Assert.Equal([Nested], instance.NestedComponentParamIds);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    public void AnElementWithoutAFamilyMarksNothing(int? family)
    {
        var element = Instance(family, Own, Nested);

        ElementBuilder.MarkNestedComponentParameters([element], State(), new Dictionary<int, Element>());

        Assert.Null(element.NestedComponentParamIds);
    }

    [Fact]
    public void AParameterWithoutAnIdIsLeftOut()
    {
        var element = Instance(OwnFamily);
        element.Parameters.Add(Number(0, "Width", 1.5));
        element.Parameters.Add(Number(-1001000, "Width", 1.5));

        ElementBuilder.MarkNestedComponentParameters([element], State(), new Dictionary<int, Element>());

        Assert.Null(element.NestedComponentParamIds);
    }

    private static readonly MethodInfo NamedFeet = typeof(IfcExporter).GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
        .Single(m => m.Name == "ExactNamedParameterFeetCurrent" && m.GetParameters().Length == 5);

    private static double? NamedWidth(Element instance, Element? type) =>
        (double?)NamedFeet.Invoke(null, [instance, type, "Width", false, Array.Empty<int>()]);

    [Fact]
    public void ANamedSizeSkipsAParameterOfANestedComponent()
    {
        var instance = Instance(OwnFamily);
        instance.Parameters.Add(Number(Nested, "Width", 3.0));
        instance.Parameters.Add(Number(Own, "Width", 1.25));
        instance.NestedComponentParamIds = [Nested];

        Assert.Equal(1.25, NamedWidth(instance, null));
    }

    [Fact]
    public void ANamedSizeOfTheTypeSkipsAParameterOfANestedComponentToo()
    {
        var instance = Instance(OwnFamily);
        var type = Instance(OwnFamily);
        type.Parameters.Add(Number(Nested, "Width", 3.0));
        type.NestedComponentParamIds = [Nested];

        Assert.Null(NamedWidth(instance, type));
    }

    [Fact]
    public void ANamedSizeWithoutMarkedParametersIsTheFirstPositiveNumber()
    {
        var instance = Instance(OwnFamily);
        instance.Parameters.Add(Number(Nested, "Width", 3.0));

        Assert.Equal(3.0, NamedWidth(instance, null));
    }

    private static readonly MethodInfo TransformFallback = typeof(IfcExporter)
        .GetMethod("BuildTransformFallbackBbox", BindingFlags.NonPublic | BindingFlags.Static)!;

    private static double[]? FallbackBox(Element instance, Element? type)
    {
        instance.Transform = new InstanceTransform { Origin = [0, 0, 0], BasisX = [1, 0, 0], BasisY = [0, 1, 0], BasisZ = [0, 0, 1] };
        var byId = new Dictionary<int, Element> { [instance.Id] = instance };
        if (type != null) byId[type.Id] = type;
        return (double[]?)TransformFallback.Invoke(null, [instance, byId]);
    }

    [Fact]
    public void TheBoxOfAnInstanceTakesItsWidthFromItsOwnFamilyOnly()
    {
        var instance = Instance(OwnFamily);
        instance.Parameters.Add(Number(Nested, "Width", 3.0));
        instance.NestedComponentParamIds = [Nested];
        double fallback = 0.5 / 0.3048; // the width of a box without a named one

        var box = FallbackBox(instance, null)!;

        Assert.Equal(fallback, box[3] - box[0], 6);

        instance.NestedComponentParamIds = null;
        box = FallbackBox(instance, null)!;
        Assert.Equal(3.0, box[3] - box[0], 6);
    }

    [Fact]
    public void TheBoxOfAnInstanceSkipsANestedParameterOfItsTypeToo()
    {
        var instance = Instance(OwnFamily);
        var type = new Element { Id = 200 };
        type.Parameters.Add(Number(Nested, "Width", 3.0));
        type.NestedComponentParamIds = [Nested];
        instance.Parameters.Add(new Parameter { Definition = new Definition { Name = "ELEM_TYPE_PARAM" }, Value = 200 });

        var box = FallbackBox(instance, type)!;

        Assert.Equal(0.5 / 0.3048, box[3] - box[0], 6);
    }
}
