using System.Text;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A file of 64-bit identifiers: an element lists the values of the family symbols it is made of, beneath the ones it stores.</summary>
public class OwnSchemaListedSymbolValuesTests
{
    private const uint Instance = 100, InstanceSymbol = 200, TypeSymbol = 300;
    private const int Material = 5, Count = 6, OnlyOnSymbol = 7, Thickness = 8;

    /// <summary>The smallest class table with an 8-byte element id: Identifier, ElementId and ElemRec.m_id.</summary>
    private static FileSchema WideSchema()
    {
        var s = new MemoryStream();
        void U16(int v) => s.Write(BitConverter.GetBytes((ushort)v));
        void U32(int v) => s.Write(BitConverter.GetBytes(v));
        void Class(string name, string field, byte type, int reference)
        {
            U16(0); U16(name.Length); s.Write(Encoding.ASCII.GetBytes(name));
            U16(0); U32(1); U32(1);
            U32(field.Length); s.Write(Encoding.ASCII.GetBytes(field));
            s.WriteByte(type); s.WriteByte(0); U16(0);
            if (type == 0x0E) U16(reference);
            U32(0);
        }
        Class("Identifier", "m_id64", 11, 0);   // class 12
        Class("ElementId", "m_id", 0x0E, 12);   // class 13
        Class("ElemRec", "m_id", 0x0E, 13);
        s.Write(new byte[8]);
        return FileSchema.Parse(s.ToArray())!;
    }

    private static TfBlockDeserializer.NamedParamRecord Record(int id, double number = 0, int elementId = 0, int integer = 0)
        => new(id, null, number, elementId, integer, false, false);

    private static TfBlockDeserializer.NativeParams Definition(int paramClass, string? spec = null)
    {
        var definition = new TfBlockDeserializer.NativeParams();
        definition.Fields["2870:m_pParamDef.class"] = paramClass;
        if (spec != null) definition.StringFields[TfClassNames.Key("ParamDefValue", "m_specTypeId")] = spec;
        return definition;
    }

    private static (ParsingState State, RevitFileInfo Info) Build(
        TfBlockDeserializer.NamedParamRecord[] own, TfBlockDeserializer.NamedParamRecord[] instanceSymbol,
        TfBlockDeserializer.NamedParamRecord[] typeSymbol, uint madeOf = InstanceSymbol)
    {
        var state = new ParsingState { WideSchema = WideSchema(), R22View = true };
        Assert.Equal(8, WideElementRecords.IdWidth(state.WideSchema));
        state.NativeParams[Material] = Definition(2781);                                   // material
        state.NativeParams[Count] = Definition(2866);                                      // yes/no
        state.NativeParams[OnlyOnSymbol] = Definition(2866);
        state.NativeParams[Thickness] = Definition(612, "autodesk.spec.aec:length-1.0.0"); // number
        void Add(uint id, TfBlockDeserializer.NamedParamRecord[] records, ushort cls)
        {
            var native = new TfBlockDeserializer.NativeParams();
            foreach (var record in records) native.NamedParams.Add(record);
            state.NativeParams[id] = native;
            state.ElemClassIdx[id] = cls;
        }
        Add(Instance, own, 1794);
        Add(InstanceSymbol, instanceSymbol, 1829);
        Add(TypeSymbol, typeSymbol, 1829);
        state.NativeParams[Instance].Fields["2237:m_symbolId"] = (int)madeOf;

        var info = new RevitFileInfo();
        info.Elements.Add(new Element { Id = (int)Instance, TypeId = (int)TypeSymbol, References = [(int)InstanceSymbol, (int)TypeSymbol] });
        ElementBuilder.ApplyNativeParams(info, state);
        return (state, info);
    }

    [Fact]
    public void AStoredEntryOfTheElementIsNotReplacedByASymbolValue()
    {
        var (_, info) = Build(
            [Record(Material, elementId: -1), Record(Count, integer: 2)],
            [Record(Material, elementId: 900), Record(Count, integer: 3), Record(OnlyOnSymbol, integer: 1)],
            []);

        var parameters = Assert.Single(info.Elements).Parameters;
        Assert.Equal(-1, Assert.Single(parameters, p => p.Id == Material).Value);
        Assert.Equal(2, Assert.Single(parameters, p => p.Id == Count).Value);
        Assert.Equal(1, Assert.Single(parameters, p => p.Id == OnlyOnSymbol).Value);
    }

    // A joined, hosted or nested element is a reference too, and its symbol holds the values of that element.
    [Fact]
    public void ASymbolTheInstanceOnlyReferencesGivesItNoValue()
    {
        var (_, info) = Build([], [Record(Material, elementId: 900), Record(OnlyOnSymbol, integer: 1), Record(Thickness, number: 0.5)],
            [Record(Count, integer: 1)], madeOf: TypeSymbol);

        Assert.Equal((int)Count, Assert.Single(Assert.Single(info.Elements).Parameters, p => p.Id > 0).Id);
    }

    [Fact]
    public void AnInstanceTakesANumberFromItsOwnSymbolBeforeItsType()
    {
        var (state, info) = Build([], [Record(Thickness, number: 0.5)], [Record(Thickness, number: 0.25)]);
        var instance = Assert.Single(info.Elements);

        ElementBuilder.PropagateFamilySymbolParameters(info, state, [], info.Elements.ToDictionary(e => e.Id));

        Assert.Equal(0.5, Assert.Single(instance.Parameters, p => p.Id == Thickness).Value);
    }

    [Fact]
    public void AnotherSymbolTheInstanceReferencesDoesNotReplaceTheNumberOfItsType()
    {
        var (state, info) = Build([], [Record(Thickness, number: 0.5)], [Record(Thickness, number: 0.25)],
            madeOf: TypeSymbol);
        var instance = Assert.Single(info.Elements);

        ElementBuilder.PropagateFamilySymbolParameters(info, state, [], info.Elements.ToDictionary(e => e.Id));

        Assert.Equal(0.25, Assert.Single(instance.Parameters, p => p.Id == Thickness).Value);
    }
}
