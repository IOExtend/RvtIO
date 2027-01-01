using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A railing of a file with its own schema takes its length from the stored fields of the railing and of its symbol when the
/// stream walk read neither.</summary>
public class OwnSchemaRailingLengthTests
{
    private const int Railing = 100, Symbol = 101;

    private static ParsingState State(bool ownSchema, bool r22View = true, bool sceneOnly = false)
    {
        var state = new ParsingState { WideSchema = ownSchema ? new FileSchema(new SchemaDocument()) : null, R22View = r22View, SceneOnly = sceneOnly };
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

    [Theory]
    [InlineData(1, Railing, 10, "3048 mm")]
    [InlineData(2, Railing, 10, null)]
    [InlineData(1, Railing, 1e30, null)]
    [InlineData(1, Railing, -10, null)]
    [InlineData(1, 7, 10, null)]
    public void SceneListsOnlyAValidatedRailingLength(int symbolRoots, int backlink, double feet, string? expected)
    {
        var state = State(true);
        state.OwnedElementClassRoots[Symbol] = new(symbolRoots, 492);
        var symbol = state.NativeParams[Symbol]!;
        symbol.DoubleFields["492:m_approxLength"] = feet;
        symbol.Fields["492:m_baseRailingId"] = backlink;
        symbol.Fields["m_baseRailingId"] = backlink;
        symbol.DoubleFields["m_approxLength"] = feet;
        var railing = Rail();
        var info = new RevitFileInfo { Elements = [railing] };

        ElementBuilder.PostProcess(info, state, sceneOnly: true);

        var length = new SceneParameters(RvtDocument.FromInfo(info)).Read(railing, isType: false)
            .SingleOrDefault(property => property.Name == "Length");
        Assert.Equal(expected, length?.Value.Text);
        Assert.Equal(expected == null ? null : (double?)feet, railing.ValidatedRailingLengthFeet);
    }

    [Fact]
    public void ApplyValidatedRailingLengths_OfAnOwnSchemaFile_ReadsTheStoredSymbolLength()
    {
        var element = Rail();
        ElementBuilder.ApplyValidatedRailingLengths([element], State(true));
        Assert.Equal(19.5, element.ValidatedRailingLengthFeet);
    }

    // The IFC export of a source geometry read takes the same value, so only a scene read widens the rule.
    [Theory]
    [InlineData(true, 19.5)]
    [InlineData(false, null)]
    public void ApplyValidatedRailingLengths_OfAReadOfThePartitionsAlone_ReadsTheStoredSymbolLengthForAScene(bool sceneOnly, double? expected)
    {
        var element = Rail();
        ElementBuilder.ApplyValidatedRailingLengths([element], State(true, r22View: false, sceneOnly));
        Assert.Equal(expected, element.ValidatedRailingLengthFeet);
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
