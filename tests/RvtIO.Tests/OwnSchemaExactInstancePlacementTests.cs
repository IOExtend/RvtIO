using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The symbol and transform an instance's own InstanceInfo stores replace a placement the search guessed for another symbol, in a
/// file read by its own schema only.</summary>
public class OwnSchemaExactInstancePlacementTests
{
    private const uint Owner = 40;
    private const int GuessedSymbol = 50, StoredSymbol = 60;

    private static readonly double[] Guessed = [1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 2, 3];
    private static readonly double[] Stored = [0, 1, 0, -1, 0, 0, 0, 0, 1, 4, 5, 6];

    private static ParsingState State(bool own, int blockCount, int symbolId, double[]? transform)
    {
        var state = new ParsingState { WideSchema = own ? new FileSchema(new SchemaDocument()) : null, R22View = true };
        state.FamilyInstanceTransforms[Owner] = new FamilyInstanceData { Trf = [.. Guessed], SymbolId = GuessedSymbol };
        state.ComputedFamilySymbols[Owner] = (blockCount, new TfBlockDeserializer.ComputedFamilySymbol(symbolId, 0, 0, 0) { Transform = transform });
        return state;
    }

    [Fact]
    public void StoredSymbolAndTransform_ReplaceTheGuessedPlacement()
    {
        var state = State(own: true, blockCount: 1, StoredSymbol, Stored);

        RvtFileReader.ApplyExactInstancePlacements(state);

        var placement = state.FamilyInstanceTransforms[Owner];
        Assert.Equal(StoredSymbol, placement.SymbolId);
        Assert.Equal(Stored, placement.Trf);
    }

    [Fact]
    public void TheReplacementIsACopyOfTheStoredTransform()
    {
        var transform = (double[])Stored.Clone();
        var state = State(own: true, blockCount: 1, StoredSymbol, transform);

        RvtFileReader.ApplyExactInstancePlacements(state);
        transform[9] = 99;

        Assert.Equal(4, state.FamilyInstanceTransforms[Owner].Trf[9]);
    }

    [Fact]
    public void ThePlacementOfTheSameSymbolIsKept()
    {
        var state = State(own: true, blockCount: 1, GuessedSymbol, Stored);
        var before = state.FamilyInstanceTransforms[Owner];

        RvtFileReader.ApplyExactInstancePlacements(state);

        Assert.Same(before, state.FamilyInstanceTransforms[Owner]);
        Assert.Equal(Guessed, before.Trf);
    }

    [Theory]
    [InlineData(2, StoredSymbol, 12)] // a second root of the owner makes the stored one ambiguous
    [InlineData(1, 0, 12)]            // no symbol stored
    [InlineData(1, StoredSymbol, 9)]  // not a 3x4 transform
    [InlineData(1, StoredSymbol, 13)]
    [InlineData(1, StoredSymbol, -1)] // no transform stored
    public void AStoredPlacementThatIsNotExactIsLeftOut(int blockCount, int symbolId, int length)
    {
        var state = State(own: true, blockCount, symbolId, length < 0 ? null : new double[length]);
        var before = state.FamilyInstanceTransforms[Owner];

        RvtFileReader.ApplyExactInstancePlacements(state);

        Assert.Same(before, state.FamilyInstanceTransforms[Owner]);
        Assert.Equal(GuessedSymbol, before.SymbolId);
    }

    [Fact]
    public void FileOfRevit2022_KeepsTheGuessedPlacement()
    {
        var state = State(own: false, blockCount: 1, StoredSymbol, Stored);
        var before = state.FamilyInstanceTransforms[Owner];

        RvtFileReader.ApplyExactInstancePlacements(state);

        Assert.Same(before, state.FamilyInstanceTransforms[Owner]);
        Assert.Equal(GuessedSymbol, before.SymbolId);
    }

    [Fact]
    public void AnInstanceWithoutAGuessedPlacementGetsNone()
    {
        var state = State(own: true, blockCount: 1, StoredSymbol, Stored);
        state.FamilyInstanceTransforms.Clear();

        RvtFileReader.ApplyExactInstancePlacements(state);

        Assert.Empty(state.FamilyInstanceTransforms);
    }
}
