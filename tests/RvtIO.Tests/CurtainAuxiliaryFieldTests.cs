using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class CurtainAuxiliaryFieldTests
{
    [Theory]
    [InlineData(90, 0)] [InlineData(90, 1)] [InlineData(90, 3)]
    [InlineData(370, 0)] [InlineData(370, 1)] [InlineData(370, 3)]
    [InlineData(586, 0)] [InlineData(586, 1)] [InlineData(586, 3)]
    public void CountedInlineValuesHaveExactSpansAndNoPointerQueue(int cls, int count)
        => Complete(cls, Payload(cls, count));

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(3)]
    public void CurtainDriverHasTwoRulesThenCountedJoinsAndItsOwnTail(int count)
    {
        Complete(368, Payload(368, count));
        Assert.Null(TfBlockDeserializer.SerializationFields(368)!.Single(f => f.Name == "m_ruleInst").Ref);
        Assert.Equal(2, TfBlockDeserializer.SerializationFields(368)!.Single(f => f.Name == "m_ruleInst").Cnt);
    }

    [Fact]
    public void DriverRulesAreKeptByPosition()
    {
        var result = Read(Block(368, Payload(368, 0)));
        Assert.NotNull(result);
        // the vertical grid is stored first, the horizontal one second
        Assert.Equal(11.125, result.DoubleFields["368#0:m_angle"]);
        Assert.Equal(22.125, result.DoubleFields["368#1:m_angle"]);
        Assert.Equal(-1, result.Fields["368#1:m_fixedNum"]);
    }

    // Vertical (0) and horizontal (1) of the driver; the queued pair of a wall whose driver was not read is the other way round,
    // and a basic wall can queue a pair without having a grid.
    [Theory]
    [InlineData(3524, "368", 2559, 5, 4)]
    [InlineData(3524, "369", 2559, 4, 5)]
    [InlineData(3524, "369", 512, null, null)]
    [InlineData(361, "368", 2559, 5, 4)]
    [InlineData(361, "369", 2559, 4, 5)]
    [InlineData(361, "369", 512, null, null)]
    // a stacked wall stores a driver but is not of a curtain wall type
    [InlineData(3524, "368", 512, null, null)]
    [InlineData(361, "368", 512, null, null)]
    public void NumbersOfAWallGoToTheirGrids(ushort wallClass, string source, int typeClass, int? vertical, int? horizontal)
    {
        var state = new ParsingState();
        state.ElemClassIdx[102] = wallClass;
        state.SystemOccurrenceTypeIds[102] = (1, wallClass, 7);
        state.SystemTypeRoots[7] = (1, (ushort)typeClass, null);
        var native = state.NativeParams[102] = new TfBlockDeserializer.NativeParams();
        for (int i = 0; i < 2; i++)
        {
            native.Fields[$"{source}#{i}:m_fixedNum"] = 5 - i;
            native.Fields[$"{source}#{i}:m_justify"] = 15 - i;
            native.DoubleFields[$"{source}#{i}:m_angle"] = 25 - i;
            native.DoubleFields[$"{source}#{i}:m_origin"] = 35 - i;
        }
        var wall = new Element { Id = 102, CategoryId = -2000011 };
        var info = new RevitFileInfo { Elements = [wall] };
        ElementBuilder.ApplyNativeParams(info, state);
        ElementBuilder.PruneNativeFieldTableOutsideDomains(info, state.ElemClassIdx);

        object? Value(int id) => wall.ReadParameters.FirstOrDefault(parameter => parameter.Id == id)?.Value;
        foreach (var (verticalId, horizontalId, offset) in new[] { (-1013306, -1013307, 0), (-1013304, -1013305, 10) })
            Assert.Equal((vertical + offset, horizontal + offset), ((int?)Value(verticalId), (int?)Value(horizontalId)));
        foreach (var (verticalId, horizontalId, offset) in new[] { (-1013309, -1013310, 20.0), (-1013312, -1013313, 30.0) })
            Assert.Equal((vertical + offset, horizontal + offset), ((double?)Value(verticalId), (double?)Value(horizontalId)));
    }

    [Theory]
    [InlineData(1169, 1169)]
    [InlineData(1169, 0)]
    [InlineData(0, 1169)]
    [InlineData(0, 0)]
    public void TypeRulesBelongToTheLineSpecsThatExist(int u, int v)
    {
        var np = new TfBlockDeserializer.NativeParams();
        np.Fields["513:m_oULineSpec"] = u;
        np.Fields["513:m_oVLineSpec"] = v;
        for (int i = 0; i < (u > 0 ? 1 : 0) + (v > 0 ? 1 : 0); i++)
        {
            np.Fields[$"1169#{i}:m_layoutType"] = 1;
            np.Fields[$"1169#{i}:m_adjustBorder"] = 0;
            np.DoubleFields[$"1169#{i}:m_spacing"] = i + 1;
        }
        var grids = ElementBuilder.CurtainTypeGrids(np);
        Assert.Equal((true, u > 0 ? 1 : 0, u > 0 ? 1.0 : (double?)null, u > 0 ? 0 : (int?)null), grids[0]);
        Assert.Equal((false, v > 0 ? 1 : 0, v > 0 ? (u > 0 ? 2.0 : 1.0) : (double?)null, v > 0 ? 0 : (int?)null), grids[1]);
        // more rules than line specs: which is whose is not known
        np.DoubleFields[$"1169#{(u > 0 ? 1 : 0) + (v > 0 ? 1 : 0)}:m_spacing"] = 1;
        Assert.Empty(ElementBuilder.CurtainTypeGrids(np));
    }

    // The two rules of a type with both line specs, without what the reader did not get from the file.
    [Theory]
    [InlineData("", "-1013301 -1013303 -1013317 -1013300 -1013302 -1013316")]
    [InlineData("1169#0:m_adjustBorder 1169#1:m_adjustBorder", "-1013301 -1013303 -1013300 -1013302")]
    [InlineData("1169#0:m_layoutType", "-1013303 -1013317 -1013300 -1013302 -1013316")]
    [InlineData("1169#1:m_spacing", "-1013301 -1013303 -1013317 -1013300 -1013316")]
    // the walk stopped in the second rule
    [InlineData("1169#1:m_layoutType 1169#1:m_spacing 1169#1:m_adjustBorder", "-1013301 -1013303 -1013317")]
    [InlineData("513:m_oVLineSpec", "-1013301 -1013303 -1013317")]
    // without the U line spec the number of the rule of the V grid is not known
    [InlineData("513:m_oULineSpec", "")]
    public void AValueOfATypeGridThatWasNotReadLeavesOutOnlyItself(string missing, string written)
    {
        var state = new ParsingState();
        state.ElemClassIdx[102] = 2559;
        var native = state.NativeParams[102] = new TfBlockDeserializer.NativeParams();
        native.Fields["513:m_oULineSpec"] = native.Fields["513:m_oVLineSpec"] = 1169;
        for (int i = 0; i < 2; i++)
        {
            native.Fields[$"1169#{i}:m_layoutType"] = 1 + 2 * i;
            native.Fields[$"1169#{i}:m_adjustBorder"] = 1;
            native.DoubleFields[$"1169#{i}:m_spacing"] = 2.5 + i;
        }
        foreach (string key in missing.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            native.Fields.Remove(key);
            native.DoubleFields.Remove(key);
        }
        var type = new Element { Id = 102 };
        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [type] }, state);

        var stored = new Dictionary<int, object>
        {
            [-1013301] = 1, [-1013303] = 2.5, [-1013317] = 1, // horizontal grid
            [-1013300] = 3, [-1013302] = 3.5, [-1013316] = 1, // vertical grid
        };
        var expected = written.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).Order().Select(id => (id, stored[id]));
        var actual = type.ReadParameters.Where(parameter => stored.ContainsKey(parameter.Id))
            .OrderBy(parameter => parameter.Id).Select(parameter => (parameter.Id, parameter.Value!));
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(90)] [InlineData(370)] [InlineData(586)]
    public void NullCollectionSentinelsAreNotHugeCounts(int cls)
        => Complete(cls, Bytes(w =>
        {
            w.Write(uint.MaxValue);
            if (cls == 370) { w.Write(-1); w.Write((byte)1); }
            if (cls == 586) w.Write(uint.MaxValue);
        }));

    [Theory]
    [InlineData(-1)] [InlineData(0)] [InlineData(int.MinValue)] [InlineData(int.MaxValue)]
    public void StandaloneIdIndexSetPreservesIdentifierAndIndexBits(int value)
        => Complete(90, Bytes(w => { w.Write(2u); for (int i = 0; i < 2; i++) { w.Write(value); w.Write(value); } }));

    [Theory]
    [InlineData(-1)] [InlineData(0)] [InlineData(int.MinValue)] [InlineData(int.MaxValue)]
    public void MullionInfoValuesDoNotQueueAnObjectForIdentifierSentinelBits(int value)
        => Complete(586, Bytes(w => { w.Write(1u); w.Write(value); w.Write(value); w.Write(1u); w.Write(value); w.Write(value); }));

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(255)]
    public void RuleAndGridFlagsDoNotSelectAByteBoundary(int flag)
    {
        Complete(369, Bytes(w => Rule(w, 7, (byte)flag)));
        Complete(370, Bytes(w => { w.Write(0u); w.Write(-1); w.Write((byte)flag); }));
    }

    [Fact]
    public void FixedRulesDoNotConsumeACountPrefixOrWriteTheSharedSchema()
    {
        var bytes = Block(368, Payload(368, 0)); var trace = Trace(bytes);
        var rules = Assert.Single(trace.Fields, f => f.Name == "m_ruleInst");
        Assert.Equal(98, rules.End - rules.Start);
        Assert.Null(TfBlockDeserializer.SerializationFields(368)!.Single(f => f.Name == "m_ruleInst").Ref);
        Assert.Null(TfBlockDeserializer.SerializationFields(370)![0].Ref);
        Assert.Null(TfBlockDeserializer.SerializationFields(586)![0].Ref);
        Assert.Null(TfBlockDeserializer.SerializationFields(90)![0].Ref);
    }

    [Theory]
    [InlineData(90)] [InlineData(368)] [InlineData(369)] [InlineData(370)]
    [InlineData(371)] [InlineData(586)] [InlineData(587)]
    public void EveryTruncationFailsWithAnOtherwiseValidFrameFooter(int cls)
    {
        var payload = Payload(cls, 1);
        for (int length = 0; length < payload.Length; length++)
        {
            var bytes = Block(cls, payload[..length]);
            Assert.Null(Read(bytes)); Assert.NotNull(Trace(bytes).Failure);
        }
    }

    [Theory]
    [InlineData(90)] [InlineData(370)] [InlineData(586)]
    public void ExcessiveCountsAreRejected(int cls)
        => Assert.Null(Read(Block(cls, BitConverter.GetBytes(1_000_001u))));

    [Fact]
    public void OwnedPointersRetainQueueOrderAndRootPrefixContract()
    {
        var payload = Payload(368, 0);
        var owned = Bytes(w => { w.Write(73u); w.Write((ushort)901); w.Write(payload[4..]); });
        var bytes = Block(368, owned); var trace = Trace(bytes);
        Assert.Null(trace.Failure); Assert.Equal(bytes.Length - 4, trace.End);
        Assert.Equal(new[] { ((ushort)901, 73u) }, trace.Queued);
        Assert.NotNull(Read(bytes)); // deferred grid geometry is outside ExtractParams's prefix contract
    }

    [Fact]
    public void NonzeroFrameStartAndInvalidFooterAreChecked()
    {
        var bytes = Block(90, Payload(90, 1)); var container = new byte[bytes.Length + 17]; bytes.CopyTo(container, 9);
        Assert.NotNull(TfBlockDeserializer.ExtractParams(container, 9, BitConverter.ToUInt32(bytes, 8), 90));
        bytes[^1] ^= 1; Assert.Null(Read(bytes));
    }

    private static byte[] Payload(int cls, int count) => Bytes(w =>
    {
        if (cls == 368)
        {
            w.Write(0u); w.Write(0u); w.Write(0u); Rule(w, 1, 1); Rule(w, 2, 0);
            w.Write((uint)count); for (int i = 0; i < count; i++) Join(w, i + 1);
            w.Write(0u); w.Write(0u); w.Write(-1);
        }
        else if (cls == 369) Rule(w, 1, 1);
        else if (cls == 370) Join(w, count);
        else if (cls is 371 or 587) { w.Write(-1); w.Write(int.MinValue); }
        else
        {
            w.Write((uint)count); for (int i = 0; i < count; i++) { w.Write(-1 - i); w.Write(int.MinValue + i); }
            if (cls == 586) { w.Write((uint)count); for (int i = 0; i < count; i++) { w.Write(-10 - i); w.Write(100 + i); } }
        }
    });
    private static void Rule(BinaryWriter w, int index, byte flag)
    {
        for (int i = 0; i < 5; i++) w.Write(index * 11.0 + i + 0.125);
        w.Write(-1); w.Write(int.MinValue); w.Write(flag);
    }
    private static void Join(BinaryWriter w, int count)
    {
        w.Write((uint)count); for (int i = 0; i < count; i++) { w.Write(-1 - i); w.Write(int.MinValue + i); }
        w.Write(-1); w.Write((byte)1);
    }
    private static void Complete(int cls, byte[] payload)
    {
        var bytes = Block(cls, payload); var result = Read(bytes);
        Assert.NotNull(result); Assert.True(result.RootParameterStoresComplete);
        var trace = Trace(bytes); Assert.Null(trace.Failure);
        Assert.Equal(bytes.Length - 4, trace.End); Assert.Empty(trace.Queued);
    }
    private static DeferredFieldProbe.Result Trace(byte[] bytes)
        => DeferredFieldProbe.Read(bytes, 14, bytes.Length - 4, BitConverter.ToUInt16(bytes, 12), BitConverter.ToUInt16(bytes, 12));
    private static TfBlockDeserializer.NativeParams? Read(byte[] bytes)
        => TfBlockDeserializer.ExtractParams(bytes, 0, BitConverter.ToUInt32(bytes, 8), BitConverter.ToUInt16(bytes, 12));
    private static byte[] Bytes(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
        write(writer); return stream.ToArray();
    }
    private static byte[] Block(int cls, byte[] payload) => Bytes(w =>
    {
        uint size = (uint)payload.Length + 2;
        w.Write(100); w.Write(0u); w.Write(size); w.Write((ushort)cls); w.Write(payload); w.Write(size);
    });
}
