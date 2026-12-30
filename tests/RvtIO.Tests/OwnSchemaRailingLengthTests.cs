using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A railing of a file with its own schema takes its length from the stored fields of the railing and of its symbol when the
/// stream walk read neither.</summary>
public class OwnSchemaRailingLengthTests
{
    private const int Railing = 100, Symbol = 101;

    private static ParsingState State(bool ownSchema)
    {
        var state = new ParsingState { WideSchema = ownSchema ? new FileSchema(new SchemaDocument()) : null, R22View = true };
        state.OwnedElementClassRoots[Railing] = new(1, 485);
        state.OwnedElementClassRoots[Symbol] = new(1, 492);
        var railing = new TfBlockDeserializer.NativeParams();
        railing.Fields["m_id"] = Railing;
        railing.Fields["m_baseRailingSymbolId"] = Symbol;
        state.NativeParams[Railing] = railing;
        var symbol = new TfBlockDeserializer.NativeParams();
        symbol.Fields["m_id"] = Symbol;
        symbol.Fields["492:m_baseRailingId"] = Railing;
        symbol.DoubleFields["492:m_approxLength"] = 19.5;
        state.NativeParams[Symbol] = symbol;
        return state;
    }

    private static Element Rail() => new() { Id = Railing, CategoryId = -2000126 };

    [Fact]
    public void ApplyValidatedRailingLengths_OfAnOwnSchemaFile_ReadsTheStoredSymbolLength()
    {
        var element = Rail();
        ElementBuilder.ApplyValidatedRailingLengths([element], State(true));
        Assert.Equal(19.5, element.ValidatedRailingLengthFeet);
    }

    [Fact]
    public void ApplyValidatedRailingLengths_OfAnOwnSchemaFile_RefusesASymbolThatNamesAnotherRailing()
    {
        var state = State(true);
        state.NativeParams[Symbol]!.Fields["492:m_baseRailingId"] = 7;
        var element = Rail();
        ElementBuilder.ApplyValidatedRailingLengths([element], state);
        Assert.Null(element.ValidatedRailingLengthFeet);
    }

    [Fact]
    public void ApplyValidatedRailingLengths_OfTheLayoutOf2022_LeavesTheLengthToTheStreamWalk()
    {
        var element = Rail();
        ElementBuilder.ApplyValidatedRailingLengths([element], State(false));
        Assert.Null(element.ValidatedRailingLengthFeet);
    }
}
