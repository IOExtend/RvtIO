using RvtIO.Parsing;
using Xunit;
using static RvtIO.Tests.OwnLayoutTestSupport;

namespace RvtIO.Tests;

/// <summary>The unit options of a document are found in the block of the units element by the class tag of the file that stores it,
/// with the element identifiers of its width.</summary>
public class OwnUnitOptionsClassTagTests
{
    private const int Owner = 100, Family = 77;

    // the part of an identifier above the key: a reader that takes four bytes of it reads another value
    private const long High = 1L << 33;

    private static byte[] UnitsBlock(int width, int shift)
    {
        using var buffer = new MemoryStream();
        var writer = BeginElementBlock(buffer, width, Owner | High, Family | High);
        // m_units: one format option [spec][symbol][unit][accuracy][rounding][six flags], then four settings
        writer.Write(U32(1));
        writer.Write(Text("spec.length"));
        writer.Write(Text("m"));
        writer.Write(Text("unit.metre"));
        writer.Write(F64(0.01));
        writer.Write(I32(2));
        writer.Write(new byte[] { 1, 0, 1, 0, 1, 0 });
        foreach (int setting in new[] { 3, 4, 5, 6 }) writer.Write(setting);
        return EndElementBlock(buffer, writer, Owner, (ushort)(4029 + shift));
    }

    [Theory]
    [InlineData(4, 0)]
    [InlineData(8, 0)]
    [InlineData(8, 5000)]
    public void TheUnitsElementIsFoundByTheClassTagOfTheFileWhateverTheIdentifierWidth(int width, int shift)
    {
        var shipped = Shipped();
        byte[] block = UnitsBlock(width, shift);

        TfBlockDeserializer.UnitsElemOptions? read;
        using (UseFile(shift == 0 ? shipped : Renumbered(shipped, shift), width, shipped))
            read = TfBlockDeserializer.ExtractOwnUnitOptions(block, 0, BitConverter.ToUInt32(block, 8), 4029);

        Assert.NotNull(read);
        Assert.Equal((uint)Owner, read.OwnerId);
        Assert.Equal((Family, 1), (read.FamilyId, read.DocumentAccess));
        var option = Assert.Single(read.Value.Options);
        Assert.Equal(("spec.length", "m", "unit.metre", 0.01, 2), (option.Spec, option.Symbol, option.Unit, option.Accuracy, option.RoundingMethod));
        Assert.Equal((3, 4, 5, 6), (read.Value.UniversalUnitSystem, read.Value.DecimalSymbol, read.Value.DigitGroupingSymbol, read.Value.DigitGroupingAmount));
    }

    [Fact]
    public void ABlockOfAnotherReleaseIsNotTheUnitsOfAReaderOfTheShippedClassNumbers()
    {
        // the tag of the file is not the class the reader was asked for, as long as no view of the file is in force
        byte[] block = UnitsBlock(4, 5000);
        Assert.Null(TfBlockDeserializer.ExtractOwnUnitOptions(block, 0, BitConverter.ToUInt32(block, 8), 4029));
    }
}
