using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;
using static RvtIO.Tests.OwnLayoutTestSupport;

namespace RvtIO.Tests;

/// <summary>Blocks a file of another release stores differently from Revit 2022: a root that 64-bit identifiers make too large for the
/// walk, format options without unit ids, and bytes the scan for a view range must not take for one.</summary>
public class OwnSchemaStoredBlockTests
{
    [Theory]
    [InlineData(true, 1_000_000, true)]
    [InlineData(true, 999_999, false)]
    [InlineData(false, 1_000_000, false)]
    public void ARootInTwoCopiesTheWalkLeavesOutForItsSizeIsReadFromTheFramingOfAFileWithItsOwnSchema(bool ownLayout, int size, bool read)
    {
        const ushort stairsType = 3742;
        var block = new byte[size + 16];
        BitConverter.TryWriteBytes(block, 123u);
        BitConverter.TryWriteBytes(block.AsSpan(8), (uint)size);
        BitConverter.TryWriteBytes(block.AsSpan(12), stairsType);
        BitConverter.TryWriteBytes(block.AsSpan(block.Length - 4), (uint)size);
        // what the walk had in memory last: bytes of no block, enough to be taken for the root
        var other = new byte[2 * size];
        Array.Fill(other, (byte)0xFF);
        var state = new ParsingState
        {
            WideSchema = ownLayout ? new FileSchema(new SchemaDocument()) : null,
            R22View = true,
            AllKnownIds = [123],
            Chunks = [other],
            // a single copy is handed over whatever its size
            FramedPartitions = [new PartitionFraming.Framed([block], [new(102, 123, 0, block.Length), new(102, 123, 0, block.Length)], 4)],
        };

        RvtFileReader.RunTfStreamWalk(state);

        Assert.Equal(read, state.StairTypeRootSource.ContainsKey(123));
        Assert.Equal(read, state.NativeParamsFromRootClass.Contains(123));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)] // in a project the owner is an element of a loaded family's document, whose id is not the project's
    public void AnElementOutsideTheTableHasItsStoredValuesInAFamilyThatBuildsIt(bool family, bool read)
    {
        const int size = 1_000_000;
        var block = new byte[size + 16];
        BitConverter.TryWriteBytes(block, 123u);
        BitConverter.TryWriteBytes(block.AsSpan(8), (uint)size);
        BitConverter.TryWriteBytes(block.AsSpan(12), (ushort)3742);
        BitConverter.TryWriteBytes(block.AsSpan(block.Length - 4), (uint)size);
        var state = new ParsingState
        {
            WideSchema = new FileSchema(new SchemaDocument()), R22View = true, RewrittenFamily = family, AllKnownIds = [123],
            Chunks = [new byte[100]],
            FramedPartitions = [new PartitionFraming.Framed([block], [new(102, 123, 0, block.Length)], 4)],
        };

        RvtFileReader.RunTfStreamWalk(state);

        Assert.Equal(read, state.NativeParams.ContainsKey(123));
    }

    [Theory]
    [InlineData((ushort)0x0A50, true)]
    [InlineData((ushort)3742, false)] // the number Revit 2022 gives the class is none of this file
    public void ARootTheWalkDidNotMeetIsHandedOverByTheClassTagOfTheFile(ushort tag, bool read)
    {
        const int size = 64;
        var block = new byte[size + 16];
        BitConverter.TryWriteBytes(block, 123u);
        BitConverter.TryWriteBytes(block.AsSpan(8), (uint)size);
        BitConverter.TryWriteBytes(block.AsSpan(12), tag);
        BitConverter.TryWriteBytes(block.AsSpan(block.Length - 4), (uint)size);
        var state = new ParsingState
        {
            WideSchema = new FileSchema(new SchemaDocument()), R22View = true, AllKnownIds = [123], Chunks = [new byte[100]],
            FramedPartitions = [new PartitionFraming.Framed([block], [new(102, 123, 0, block.Length)], 4)],
        };

        using (TfBlockDeserializer.UseFile(OwnLayoutScaffold.Layout(4, (3742, 0x0A50)), null)) RvtFileReader.RunTfStreamWalk(state);

        Assert.Equal(read, state.StairTypeRootSource.ContainsKey(123));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)] // no boolean: the bytes are something else
    public void AFormatWithoutUnitIdsKeepsItsAccuracyRoundingAndFlags(byte lastFlag, bool read)
    {
        const int formatOptions = 84;
        var shipped = Shipped();
        // Revit 2020 names the unit and its symbol by enumeration values
        var own = WithFields(shipped, formatOptions, fields =>
        [
            fields.First(f => f.Name == "m_accuracy"), Field("m_displayUnits", 4), fields.First(f => f.Name == "m_roundingMethod"),
            Field("m_unitSymbol", 4), .. fields.Where(f => f.Name.StartsWith("m_b", StringComparison.Ordinal)),
        ]);
        byte[] data = Bytes(F64(0.25), I32(7), I32(2), I32(9), [1, 0, 1, 0, 1, lastFlag]);
        object?[] arguments = [data, 0, data.Length];

        object? option;
        using (UseFile(own, 4, shipped)) option = Call("ReadFormatOptionOfFile", arguments);

        Assert.Equal(read ? new TfBlockDeserializer.UnitFormatOption("", "", "", 0.25, 2, 1, 0, 1, 0, 1, 1) : null, option);
        Assert.Equal(read ? data.Length : 0, arguments[1]);
    }

    [Theory]
    [InlineData(1.31950791E-308, true, false)]
    [InlineData(-1e-7, true, false)]
    [InlineData(0, true, true)]
    [InlineData(-1e-5, true, true)]
    [InlineData(1.31950791E-308, false, true)] // the Revit 2022 reading stays as it is
    public void AnOffsetNoPlaneHasIsNoViewRangeInAFileWithItsOwnSchema(double offset, bool ownLayout, bool found)
    {
        byte[] block = Bytes(new byte[30], F64(4), F64(7.5), F64(offset), F64(0), F64(0),
            I32(311), I32(311), I32(311), I32(311), I32(-1), new byte[12]);
        BitConverter.TryWriteBytes(block.AsSpan(8), (uint)(block.Length - 16));

        bool result;
        double[] offsets;
        using (ownLayout ? UseFile(Shipped(), 4) : null)
            result = TfBlockDeserializer.TryScanPlanViewRange(block, 0, (uint)(block.Length - 16), out offsets, out _);

        Assert.Equal(found, result);
        if (found) Assert.Equal([4, 7.5, offset, 0, 0], offsets);
    }
}
