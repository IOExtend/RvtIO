using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;
using Xunit.Sdk;

namespace RvtIO.Tests;

public class RailingQuantitySourceTests
{
    private static byte[] Read(string kind)
    {
        using var stream = TestFiles.OpenBlock($"sample-a-railing-7583306-{kind}.bin");
        using var memory = new MemoryStream(); stream.CopyTo(memory); return memory.ToArray();
    }

    private static TfBlockDeserializer.OwnRailingQuantityInput Decode(string kind, ushort cls)
    {
        byte[] data = Read(kind);
        return TfBlockDeserializer.ExtractOwnRailingQuantityInput(data, 0, BitConverter.ToUInt32(data, 8), cls)!;
    }

    [SkippableFact]
    public void OwnOccurrenceAndSymbolSupplyTheNativeStoredLength()
    {
        var root = Decode("root", 485); var symbol = Decode("symbol", 492);
        Assert.Equal(7583307, root.SymbolId); Assert.Equal(7583306, symbol.RailingId);
        Assert.Equal(219.99999999997976, symbol.LengthFeet!.Value * 304.8, 10);
    }

    [SkippableFact]
    public void InlineParamsAndIdRecordsKeepTheFollowingFieldsAligned()
    {
        using var stream = TestFiles.OpenBlock("sample-a-railing-2653815-symbol.bin");
        using var memory = new MemoryStream(); stream.CopyTo(memory); byte[] data = memory.ToArray();
        var input = TfBlockDeserializer.ExtractOwnRailingQuantityInput(data, 0, BitConverter.ToUInt32(data, 8), 492)!;
        Assert.Equal(2653815, input.RailingId);
        Assert.Equal(10831.502025378875, input.LengthFeet!.Value * 304.8, 9);
        // First class493 record's deleted byte, after four doubles and three ElementIds.
        data[389] = 2;
        Assert.Null(TfBlockDeserializer.ExtractOwnRailingQuantityInput(data, 0, BitConverter.ToUInt32(data, 8), 492));
        BitConverter.GetBytes(uint.MaxValue).CopyTo(data, 341);
        Assert.Null(TfBlockDeserializer.ExtractOwnRailingQuantityInput(data, 0, BitConverter.ToUInt32(data, 8), 492));
    }

    [SkippableFact]
    public void SchoolSampleReadsTheSavedPlanLoopsOfAnAttachedRailing()
    {
        string path = TestFiles.TryFind("Technical_school-current_m.rvt")
            ?? throw new SkipException("The Revit 2022 school sample is not available.");
        var document = RvtDocument.Open(path);
        var loops = Assert.Contains(181737, document.RawData.LegacyRailingPlans!);
        Assert.Equal(10, loops.Length);
        Assert.Equal(3, loops[0].Lines.Length);
        Assert.Equal(6, loops[0].Heights.Length);
        Assert.Equal(3438.02039, loops[0].Lines[0].X1 * 304.8, 5);
        Assert.Equal(3925.93921, loops[0].Lines[0].Y2 * 304.8, 5);
        Assert.Equal(2600.93921, loops[0].Lines[1].Y2 * 304.8, 5);
        Assert.Equal(0.47950736927133536, loops[0].Heights[0], 9);
        Assert.Equal(181700, document.GetElement(181737)?.SerializedRailingStairHostId);
    }

    [SkippableTheory]
    [InlineData("owner")] [InlineData("footer")] [InlineData("size")] [InlineData("class")]
    [InlineData("custom_params")]
    public void DamagedFramesAreRejected(string mutation)
    {
        byte[] data = Read("symbol");
        int index = mutation switch { "owner" => 0, "footer" => data.Length - 1, "size" => 8, "custom_params" => 125, _ => 12 };
        data[index] ^= 1;
        Assert.Null(TfBlockDeserializer.ExtractOwnRailingQuantityInput(data, 0, BitConverter.ToUInt32(data, 8), 492));
    }

    [SkippableTheory]
    [InlineData("valid")] [InlineData("duplicate_element")] [InlineData("duplicate_root")]
    [InlineData("duplicate_symbol")] [InlineData("wrong_symbol_class")] [InlineData("wrong_backlink")]
    [InlineData("negative")] [InlineData("zero")] [InlineData("nan")] [InlineData("infinity")]
    [InlineData("block_only")]
    public void OnlyUniqueOwnPositiveLengthReceivesValidation(string mutation)
    {
        var state = new ParsingState();
        var root = Decode("root", 485); var symbol = Decode("symbol", 492);
        symbol = mutation switch
        {
            "wrong_backlink" => symbol with { RailingId = 1 },
            "negative" => symbol with { LengthFeet = -1 },
            "zero" => symbol with { LengthFeet = 0 },
            "nan" => symbol with { LengthFeet = double.NaN },
            "infinity" => symbol with { LengthFeet = double.PositiveInfinity },
            _ => symbol,
        };
        state.OwnedElementClassRoots[7583306] = new(mutation == "duplicate_root" ? 2 : 1, 485);
        state.OwnedElementClassRoots[7583307] = new(1, mutation == "wrong_symbol_class" ? (ushort)1829 : (ushort)492);
        state.RailingQuantityInputs[7583306] = (1, root);
        state.RailingQuantityInputs[7583307] = (mutation == "duplicate_symbol" ? 2 : 1, symbol);
        var element = new Element { Id = 7583306, CategoryId = -2000126,
            IsBlockOnly = mutation == "block_only", ValidatedRailingLengthFeet = 999 };
        var elements = new List<Element> { element };
        if (mutation == "duplicate_element") elements.Add(element);
        ElementBuilder.ApplyValidatedRailingLengths(elements, state);
        Assert.Equal(mutation == "valid" ? symbol.LengthFeet : null, element.ValidatedRailingLengthFeet);
    }

    // A file with its own class schema: the schema index seeds the class root and the stream walk counts the same block again.
    [Theory]
    [InlineData(1, true)] [InlineData(2, false)]
    public void SchemaSeededRootCountedAgainByTheWalkIsReadByTheWalkCount(int walkedBlocks, bool validated)
    {
        var state = new ParsingState();
        foreach (var (id, cls) in new[] { (100u, (ushort)485), (101u, (ushort)492) })
        {
            state.OwnedElementClassRoots[id] = new(2, null);
            state.WalkedElementClassRoots[id] = new(walkedBlocks, walkedBlocks == 1 ? cls : (ushort?)null);
        }
        state.RailingQuantityInputs[100] = (1, new(485, 100, 101, null, null));
        state.RailingQuantityInputs[101] = (1, new(492, 101, null, 100, 12.5));
        var element = new Element { Id = 100, CategoryId = -2000126 };
        ElementBuilder.ApplyValidatedRailingLengths([element], state);
        Assert.Equal(validated ? 12.5 : null, element.ValidatedRailingLengthFeet);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void RailingQuantitiesAndPlansComeFromUniqueFramedProjectRecords(bool damaged, bool duplicateSymbol)
    {
        const uint railing = 123, symbol = 124;
        var header = CoverageCensusTests.R(railing, [0x3c, 0x05, 0, 0, 0, 0, 0, 0, 0, 0]);
        var headers = new[] { header, header with { Owner = symbol } };
        var geometry = new[] { CoverageCensusTests.R(railing, [1, 0, 0]), CoverageCensusTests.R(symbol, [1, 0, 0]) };
        var ownRailing = CoverageCensusTests.R(railing, [.. QuantityBody(485, railing, symbol, 0), .. new byte[1_100_000]]);
        var ownSymbol = CoverageCensusTests.R(symbol, [.. QuantityBody(492, symbol, railing, 12.5), .. new byte[1_100_000]]);
        var familyRailing = CoverageCensusTests.R(railing, QuantityBody(485, railing, symbol, 0));
        var familySymbol = CoverageCensusTests.R(symbol, QuantityBody(492, symbol, railing, 75));
        var otherClass = CoverageCensusTests.R(symbol, [.. BitConverter.GetBytes((ushort)157), .. new byte[12]]);
        byte[] partition = CoverageCensusTests.Partition(
            (false, [headers, [ownRailing, ownSymbol], geometry]),
            (true, [headers, [familyRailing, familySymbol], geometry]),
            (true, [[headers[1]], [otherClass], [geometry[1]]]));
        byte[] other = CoverageCensusTests.Partition(CoverageCensusTests.Block(false,
            CoverageCensusTests.R(200, [1, 0, 0])));
        if (damaged) other[^1] = 0;
        var framing = (PartitionFraming.TagsOf(new FormatsSchema(CoverageCensusTests.Schema))!.Value, 4);
        var decompressor = new ChunkDecompressor();
        var chunks = RvtFileReader.CutPartition(partition, framing, decompressor, out _, out var failure, out var frame);
        Assert.Null(failure);
        Assert.NotNull(frame);
        frame = frame! with { Partition = 0 };
        var otherChunks = RvtFileReader.CutPartition(other, framing, decompressor, out _, out _, out var otherFrame);
        Assert.Equal(damaged, otherFrame == null);
        var duplicate = duplicateSymbol ? frame with
        {
            Items = [frame.Items.Single(item => item is { Channel: 102, Owner: symbol })],
        } : null;
        var state = new ParsingState
        {
            AllKnownIds = [railing, symbol],
            ElemRecOwningElementIds = new() { [railing] = -1, [symbol] = -1 },
            Chunks = [.. chunks, .. otherChunks],
            FramedPartitions = duplicate == null ? [frame, otherFrame] : [frame, otherFrame, duplicate],
            TableRoutedPartitions = new Dictionary<ulong, int> { [railing] = 0, [symbol] = 0 },
        };
        state.LegacyStairRoots[200] = (1, null); // Enable saved-plan reading.
        var element = new Element { Id = (int)railing, CategoryId = -2000126 };
        var info = new RevitFileInfo { Elements = [element] };

        RvtFileReader.RunTfStreamWalk(state);
        ElementBuilder.PostProcess(info, state);

        Assert.Equal(duplicateSymbol ? null : 12.5, element.ValidatedRailingLengthFeet);
        if (duplicateSymbol) Assert.Null(info.LegacyRailingPlans);
        else
        {
            var plan = Assert.Single(info.LegacyRailingPlans!);
            Assert.Equal((int)railing, plan.Key);
            var loop = Assert.Single(plan.Value);
            Assert.Equal(12.5, Assert.Single(loop.Lines).X2);
        }
    }

    private static byte[] QuantityBody(ushort cls, uint owner, uint reciprocalId, double length)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(cls);
        writer.Write(new byte[8 * sizeof(uint)]); // Element pointers and empty constraints.
        writer.Write(1u); writer.Write(owner); // Project document handle and Element.m_id.
        for (int i = 0; i < 7; i++) writer.Write(-1);
        writer.Write(new byte[3]);
        if (cls == 485)
        {
            writer.Write(new byte[6 * sizeof(uint) + 13 * sizeof(double)]); // Overrides, driver, transform, offset.
            writer.Write(reciprocalId);
            writer.Write(new byte[7 * sizeof(uint) + 2]);
        }
        else
        {
            writer.Write(new byte[3 * sizeof(uint)]); // Symbol info and two IDs.
            writer.Write(1u); writer.Write(uint.MaxValue); writer.Write((ushort)3103); // Deferred railing loop.
            writer.Write(new byte[4 * sizeof(uint)]); // Empty balusters, params/IDs, sweep and symbols.
            writer.Write(length);
            writer.Write(new byte[4 * sizeof(double)]); // Offset and direction.
            writer.Write(reciprocalId);
            writer.Write(new byte[3]);

            writer.Write(uint.MaxValue); writer.Write((ushort)938); // Railing loop: curve loop and heights.
            writer.Write(2u); writer.Write(0d); writer.Write(0d);
            writer.Write(true); writer.Write(1u); writer.Write(uint.MaxValue); writer.Write((ushort)1736);
            writer.Write(new byte[16]); // Line GInfo.
            writer.Write(0d); writer.Write(length); // End parameters.
            writer.Write(0d); writer.Write(0d); writer.Write(0d); // Origin.
            writer.Write(1d); writer.Write(0d); writer.Write(0d); // Direction.
        }
        return stream.ToArray();
    }
}
