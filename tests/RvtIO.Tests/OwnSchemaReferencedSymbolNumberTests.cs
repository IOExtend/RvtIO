using System.Text;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A file of 64-bit identifiers: the number an instance lists for a parameter is the one of the symbol it is made of when another
/// symbol it references stores that number too, and only a number a symbol really stores counts.</summary>
public class OwnSchemaReferencedSymbolNumberTests
{
    private const uint Instance = 100, MadeOf = 200, TypeSymbol = 300, Other = 400;
    private const int Thickness = 8;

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

    private static TfBlockDeserializer.NativeParams Symbol(double number)
    {
        var native = new TfBlockDeserializer.NativeParams();
        native.NamedParams.Add(new TfBlockDeserializer.NamedParamRecord(Thickness, null, number, 0, 0, false, false));
        return native;
    }

    /// <summary>Lists the thickness of an instance made of <see cref="MadeOf"/> that references the given symbols in the given order.</summary>
    private static object? ListedThickness(Dictionary<uint, double> symbols, params uint[] references)
    {
        var state = new ParsingState { WideSchema = WideSchema(), R22View = true };
        var definition = new TfBlockDeserializer.NativeParams();
        definition.Fields["2870:m_pParamDef.class"] = 612;
        definition.StringFields[TfClassNames.Key("ParamDefValue", "m_specTypeId")] = "autodesk.spec.aec:length-1.0.0";
        state.NativeParams[Thickness] = definition;
        foreach (var (id, number) in symbols)
        {
            state.NativeParams[id] = Symbol(number);
            state.ElemClassIdx[id] = 1829;
        }
        state.NativeParams[Instance] = new TfBlockDeserializer.NativeParams();
        state.NativeParams[Instance].Fields["2237:m_symbolId"] = (int)MadeOf;
        state.ElemClassIdx[Instance] = 1794;

        var info = new RevitFileInfo();
        info.Elements.Add(new Element { Id = (int)Instance, TypeId = (int)TypeSymbol, References = references.Select(id => (int)id).ToList() });
        ElementBuilder.ApplyNativeParams(info, state);

        return Assert.Single(Assert.Single(info.Elements).Parameters, p => p.Id == Thickness).Value;
    }

    [Fact]
    public void TheNumberOfTheSymbolTheInstanceIsMadeOfWinsOverTheTypeWhenAnotherSymbolItReferencesStoresItToo()
    {
        // the first reference is the type: only a symbol other than the type can vouch for the number
        var listed = ListedThickness(new() { [TypeSymbol] = 0.25, [MadeOf] = 0.5 }, TypeSymbol, MadeOf);

        Assert.Equal(0.5, listed);
    }

    [Fact]
    public void ASymbolThatStoresZeroDoesNotVouchForTheNumber()
    {
        var listed = ListedThickness(new() { [TypeSymbol] = 0.25, [Other] = 0, [MadeOf] = 0.5 }, TypeSymbol, Other, MadeOf);

        Assert.Equal(0.5, listed);
    }

    [Fact]
    public void ANumberThatIsUnsetInTheSymbolsKeepsTheNumberOfTheType()
    {
        var listed = ListedThickness(new() { [TypeSymbol] = 0.25, [Other] = 1e30, [MadeOf] = 1e30 }, TypeSymbol, Other, MadeOf);

        Assert.Equal(0.25, listed);
    }
}
