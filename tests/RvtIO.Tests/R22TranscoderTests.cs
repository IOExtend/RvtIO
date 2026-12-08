using System.Text;
using System.Buffers.Binary;
using RvtIO.Parsing;
using RvtIO.Writing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The rewrite of a later release's partition stream into the Revit 2022 layout (<see cref="R22Transcoder"/>): a hand-made block
/// with a renumbered class, a 64-bit id, a field only the file has, a field only the 2022 class has and an object of a class the 2022
/// table does not know, then Test_2025.rvt read with the rewrite.</summary>
public class R22TranscoderTests
{
    private static SchemaField Field(string name, byte type, byte mods = 0, int? reference = null) =>
        new(name, type, mods, 0, null, reference, null, null);

    // the file: Holder(5) is renumbered to 11, Store(3) to 10 and Extra(4) has no counterpart
    private static SchemaDocument Source() => new()
    {
        Classes =
        [
            new(1, "Identifier", 0, 2, [Field("m_id64", 11)], []),
            new(2, "ElementId", 0, 1, [Field("m_id", 14, 0, 1)], []),
            new(3, "Store", 0, 1, [Field("m_value", 4)], []),
            new(4, "Extra", 0, 1, [Field("m_x", 4)], []),
            new(5, "Holder", 0, 1,
                [Field("m_pStore", 14, 1), Field("m_items", 14, 0x51), Field("m_id", 14, 0, 2), Field("m_added", 4), Field("m_name", 8, 96)], []),
            new(6, "Pair", 0, 1, [Field("m_first", 4), Field("m_second", 4), Field("m_id", 14, 0, 2)], []),
        ],
    };

    private static SchemaDocument Target() => new()
    {
        Classes =
        [
            new(1, "Identifier", 0, 1, [Field("m_id", 4)], []),
            new(2, "ElementId", 0, 1, [Field("m_id", 14, 0, 1)], []),
            new(10, "Store", 0, 1, [Field("m_value", 4)], []),
            new(11, "Holder", 0, 1,
                [Field("m_pStore", 14, 1), Field("m_items", 14, 0x51), Field("m_id", 14, 0, 2), Field("m_gone", 4), Field("m_name", 8, 96)], []),
            new(12, "Pair", 0, 1, [Field("m_id", 14, 0, 2), Field("m_second", 4), Field("m_first", 4)], []),
        ],
    };

    private static byte[] Bytes(Action<BinaryWriter> body)
    {
        var stream = new MemoryStream();
        body(new BinaryWriter(stream, Encoding.Unicode));
        return stream.ToArray();
    }

    private static void Owned(BinaryWriter w, int tag) { w.Write(0xFFFFFFFFu); w.Write((ushort)tag); }

    [Fact]
    public void PayloadPreservesLargeCompatibleInlineNumericArrays()
    {
        const int count = (int)FixedNumericArrayLayout.IteratedItemLimit + 1;
        const int arrayBytes = count * (2 * sizeof(short));
        var input = new byte[sizeof(ushort) + sizeof(uint) + arrayBytes + sizeof(int)];
        BinaryPrimitives.WriteUInt16LittleEndian(input, 3);
        BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(2), count);
        input[6] = 0x8A;
        input[^5] = 0x73;
        BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(input.Length - 4), 827);

        var converter = new R22Transcoder(NumericArraySchema(false), NumericArraySchema(true), 8);
        Assert.True(converter.CanRewritePayload(input));
        var output = converter.Payload(input, 0, input.Length, out var failure);
        Assert.NotNull(output);
        Assert.Null(failure);
        Assert.Equal(input.Length, output.Length);
        Assert.Equal(13, BinaryPrimitives.ReadUInt16LittleEndian(output));
        Assert.Equal(827, BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(2)));
        Assert.Equal(count, BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(6)));
        Assert.True(input.AsSpan(6, arrayBytes).SequenceEqual(output.AsSpan(10, arrayBytes)));
    }

    [Fact]
    public void PayloadRejectsTruncatedOrIncompatibleLargeInlineArrays()
    {
        byte[] header = Bytes(w => { w.Write((ushort)3); w.Write(FixedNumericArrayLayout.IteratedItemLimit + 1); });
        var converter = new R22Transcoder(NumericArraySchema(false), NumericArraySchema(true), 8);
        Assert.False(converter.CanRewritePayload(header));
        Assert.Null(converter.Payload(header, 0, header.Length, out var failure));
        Assert.Contains("end of payload", failure);

        var incompatible = new R22Transcoder(NumericArraySchema(false), NumericArraySchema(true, reversePair: true), 8);
        Assert.Null(incompatible.Payload(header, 0, header.Length, out failure));
        Assert.Contains("count", failure);
    }

    private static SchemaDocument NumericArraySchema(bool target, bool reversePair = false)
    {
        int first = target ? 11 : 1;
        var array = Field("points", 14, 0x50, first + 1);
        var suffix = Field("suffix", 4);
        var left = Field("left", 14, 0, first);
        var right = Field("right", 14, 0, first);
        return new SchemaDocument
        {
            Classes =
            [
                new(first, "Point", 0, 1, [Field("coordinate", 3)], []),
                new(first + 1, "PointPair", 0, 1, reversePair ? [right, left] : [left, right], []),
                new(first + 2, "Image", 0, 1, target ? [suffix, array] : [array, suffix], []),
            ],
        };
    }

    [Fact]
    public void Payload_PrunesExplicitlyDroppedIdsFromSameWidthRecords()
    {
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(1, "Identifier", 0, 1, [Field("m_id", 4)], []),
                new(2, "ElementId", 0, 1, [Field("m_id", 14, 0, 1)], []),
                new(30, "Holder", 0, 1, [Field("m_host", 14, 0, 2), Field("m_members", 14, 0x50, 2)], []),
            ],
        };
        var record = Bytes(writer =>
        {
            writer.Write((ushort)30);
            writer.Write(7);
            writer.Write(2u);
            writer.Write(7);
            writer.Write(42);
        });
        var transcoder = new R22Transcoder(schema, schema, 4);
        Assert.Equal(record, transcoder.Payload(record, 0, record.Length));
        var log = new R22Transcoder.DropReferenceLog(8);
        Assert.Equal(record, transcoder.PayloadWithDropReferences(record, log, out var proof));
        Assert.NotNull(proof);
        Assert.True(log.UnaffectedBy(proof.Value, new HashSet<ulong> { 8 }));
        Assert.False(log.UnaffectedBy(proof.Value, new HashSet<ulong> { 7 }));
        Assert.False(log.UnaffectedBy(proof.Value, new HashSet<ulong> { 42 }));
        var received = new DowngradePartitionRewriter.InspectionResults(new R22Transcoder.DropReferenceLog(8), 2);
        received.Remember(81, log.Values(proof.Value));
        int matched = 0;
        Assert.True(received.RemainsWritable(81, new HashSet<ulong> { 8 }, ref matched));
        Assert.False(received.RemainsWritable(81, new HashSet<ulong> { 7 }, ref matched));

        using var cache = new DowngradePayloadCache(new MemoryStream(), record.Length);
        var inspection = new DowngradePartitionRewriter.InspectionResults(log, 4, cache);
        var framed = new PartitionFraming.Record(0, "", 102, 100, 0, record, record, 81);
        Assert.True(inspection.CanRewriteRecord(framed, transcoder));
        Assert.True(inspection.CanRewriteRecord(framed with { Offset = 120 }, transcoder));
        var cached = Assert.Single(inspection.KeepUnaffectedPayloads(new HashSet<ulong> { 8 })!);
        Assert.Equal(81, cached.SourceOffset);
        Assert.Equal(record, cache.Read(cached.Payload));
        Assert.Null(inspection.KeepUnaffectedPayloads(new HashSet<ulong> { 7 }));

        var limited = new R22Transcoder.DropReferenceLog(1);
        Assert.Equal(record, transcoder.PayloadWithDropReferences(record, limited, out var incomplete));
        Assert.Null(incomplete);

        var walker = new WideBlockWalker(schema, (owner, field) => WideBlockWalker.AllItemsKeyPrefix + owner.Name + "." + field.Name, []);
        var walk = walker.Run(record, 0, record.Length, 30);
        Assert.True(walk.Exact, walk.Error);
        Assert.Collection(walk.Captures.Where(c => c.IsElementId),
            first => { Assert.Equal(7, first.Integer); Assert.Equal(2, first.Offset); },
            second => { Assert.Equal(7, second.Integer); Assert.Equal(10, second.Offset); },
            third => { Assert.Equal(42, third.Integer); Assert.Equal(14, third.Offset); });

        transcoder.SetDroppedElementIds(new HashSet<ulong> { 7 });
        var expected = Bytes(writer =>
        {
            writer.Write((ushort)30);
            writer.Write(-1);
            writer.Write(1u);
            writer.Write(42);
        });
        Assert.Equal(expected, transcoder.Payload(record, 0, record.Length));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PayloadDoesNotCopyLargeArraysThatHoldElementIds(bool nested)
    {
        // Same-width ids: ElementId reduces to one 4-byte number, so the item layout alone looks numeric.
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(1, "Identifier", 0, 1, [Field("m_id", 4)], []),
                new(2, "ElementId", 0, 1, [Field("m_id", 14, 0, 1)], []),
                new(3, "Link", 0, 1, [Field("m_kind", 4), Field("m_target", 14, 0, 2)], []),
                new(30, "Holder", 0, 1, [Field("m_members", 14, 0x50, nested ? 3 : 2)], []),
            ],
        };
        const int count = (int)FixedNumericArrayLayout.IteratedItemLimit + 1;
        int itemBytes = nested ? 8 : 4;
        var record = new byte[sizeof(ushort) + sizeof(uint) + (long)count * itemBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(record, 30);
        BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(2), count);
        BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(record.Length - 4), 7);

        var transcoder = new R22Transcoder(schema, schema, 4);
        transcoder.SetDroppedElementIds(new HashSet<ulong> { 7 });
        Assert.False(transcoder.CanRewritePayload(record));
        Assert.Null(transcoder.Payload(record, 0, record.Length, out var failure));
        Assert.Contains("count", failure);

        // The reference log of the payload cache must not report such a record free of dropped ids.
        var references = new R22Transcoder.DropReferenceLog(8);
        Assert.Null(new R22Transcoder(schema, schema, 4).PayloadWithDropReferences(record, references, out var proof));
        Assert.Null(proof);
    }

    [Fact]
    public void Payload_RenumbersCutsInsertsAndLeavesOutUnknownObjects()
    {
        var block = Bytes(w =>
        {
            w.Write((ushort)5);
            Owned(w, 3);                                   // m_pStore
            w.Write(2u); Owned(w, 4); Owned(w, 3);         // m_items: an Extra and a Store
            w.Write(77L);                                  // m_id (64 bits)
            w.Write(5);                                    // m_added
            w.Write(2u); w.Write(Encoding.Unicode.GetBytes("ab"));
            w.Write(42);                                   // Store
            w.Write(9);                                    // Extra
            w.Write(43);                                   // Store
        });
        var expected = Bytes(w =>
        {
            w.Write((ushort)11);
            Owned(w, 10);
            w.Write(1u); Owned(w, 10);                     // the Extra left the array, the count follows
            w.Write(77);                                   // m_id (32 bits)
            w.Write(0);                                    // m_gone, empty
            w.Write(2u); w.Write(Encoding.Unicode.GetBytes("ab"));
            w.Write(42);
            w.Write(43);
        });
        var transcoder = new R22Transcoder(Source(), Target(), 8);
        var result = transcoder.Payload(block, 0, block.Length);
        Assert.Equal(expected, result);
        byte[] framed = [0xCC, 0xDD, .. block, 0xEE];
        Assert.Equal(expected, transcoder.Payload(framed.AsMemory(2, block.Length)));
        var inspection = new DowngradePartitionRewriter.InspectionResults(new R22Transcoder.DropReferenceLog(8), 1);
        var record = new PartitionFraming.Record(0, "", 102, 100, 0, block, block, 81);
        Assert.False(inspection.CanRewriteRecord(record with { Body = block.AsMemory(0, block.Length - 1) }, transcoder));
        Assert.Equal(0, inspection.Count);
        Assert.True(inspection.CanRewriteRecord(record, transcoder));
        Assert.Equal(1, inspection.Count);
        Assert.False(inspection.CanRewriteRecord(record with { Body = framed.AsMemory(2) }, transcoder));
        Assert.Equal(expected, transcoder.Payload(block));
        var walk = new WideBlockWalker(Target(), (_, _) => null, []).Run(result!, 0, result!.Length, 11);
        Assert.True(walk.Exact, walk.Error);
        Array.Clear(result);
        Assert.Equal(expected, transcoder.Payload(block));
    }

    // the fields the 2022 class adds at the end of an object are inserted where the next object starts: cutting that one keeps them
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Payload_KeepsTheFieldsAddedAtTheEndOfAnObjectBeforeOneItCuts(bool forReader)
    {
        var target = Target();
        target.Classes[target.Classes.FindIndex(c => c.Id == 10)] = new(10, "Store", 0, 1, [Field("m_value", 4), Field("m_later", 4)], []);
        var block = Bytes(w =>
        {
            w.Write((ushort)5);
            Owned(w, 3);                                   // m_pStore
            w.Write(1u); Owned(w, 4);                      // m_items: an Extra
            w.Write(77L); w.Write(5);                      // m_id, m_added
            w.Write(0u);                                   // m_name, empty
            w.Write(42);                                   // Store
            w.Write(9);                                    // Extra
        });
        var expected = Bytes(w =>
        {
            w.Write((ushort)11);
            Owned(w, 10);
            w.Write(0u);
            w.Write(77); w.Write(0);                       // m_id, m_gone
            w.Write(0u);
            w.Write(42); w.Write(0);                       // Store: m_value, m_later
        });
        var result = new R22Transcoder(Source(), target, 8, forReader: forReader).Payload(block, 0, block.Length);
        Assert.Equal(expected, result);
        var walk = new WideBlockWalker(target, (_, _) => null, []).Run(result!, 0, result!.Length, 11);
        Assert.True(walk.Exact, walk.Error);
    }

    [Fact]
    public void Payload_WritesFieldsInTheOrderOfThe2022Class()
    {
        var block = Bytes(w => { w.Write((ushort)6); w.Write(1); w.Write(2); w.Write(77L); });
        var expected = Bytes(w => { w.Write((ushort)12); w.Write(77); w.Write(2); w.Write(1); });
        Assert.Equal(expected, new R22Transcoder(Source(), Target(), 8).Payload(block, 0, block.Length));
    }

    [Fact]
    public void Payload_ReportsTheFieldThatWasCutOff()
    {
        var block = Bytes(w => { w.Write((ushort)6); w.Write(1); });
        var transcoder = new R22Transcoder(Source(), Target(), 8);

        Assert.Null(transcoder.Payload(block, 0, block.Length, out var failure));
        Assert.EndsWith(" at Pair.m_second", failure);
    }

    [Fact]
    public void Payload_TakesARenamedNarrowedFieldFromTheSource()
    {
        var source = new SchemaDocument
        {
            Classes =
            [
                new(1, "Identifier", 0, 2, [Field("m_id64", 11)], []),
                new(2, "ElementId", 0, 1, [Field("m_id", 14, 0, 1)], []),
                new(30, "Holder", 0, 1, [Field("m_nodes", 14, 0x50, 31)], []),
                new(31, "TreeItemData", 0, 1, [Field("m_identifier", 11), Field("m_parentOrOtherDataId", 11), Field("m_type", 4)], []),
            ],
        };
        var target = new SchemaDocument
        {
            Classes =
            [
                new(1, "Identifier", 0, 1, [Field("m_id", 4)], []),
                new(2, "ElementId", 0, 1, [Field("m_id", 14, 0, 1)], []),
                new(40, "Holder", 0, 1, [Field("m_nodes", 14, 0x50, 41)], []),
                new(41, "TreeItemData", 0, 1, [Field("m_id", 4), Field("m_parentIdOrOtherData", 4), Field("m_type", 4)], []),
            ],
        };
        var block = Bytes(w =>
        {
            w.Write((ushort)30);
            w.Write(2u);
            w.Write(1069808L); w.Write(1069828L); w.Write(5);
            w.Write(1069463L); w.Write(1069433L); w.Write(1);
        });
        var expected = Bytes(w =>
        {
            w.Write((ushort)40);
            w.Write(2u);
            w.Write(1069808); w.Write(1069828); w.Write(5);
            w.Write(1069463); w.Write(1069433); w.Write(1);
        });

        var result = new R22Transcoder(source, target, 8).Payload(block, 0, block.Length);

        Assert.Equal(expected, result);
        var walk = new WideBlockWalker(target, (_, _) => null, []).Run(result!, 0, result!.Length, 40);
        Assert.True(walk.Exact, walk.Error);
    }

    [Fact]
    public void Payload_BytesAfterTheObjectAreNotRewritten_AndSayWhy()
    {
        var block = Bytes(w => { w.Write((ushort)6); w.Write(1); w.Write(2); w.Write(77L); w.Write((ushort)0); });
        Assert.Null(new R22Transcoder(Source(), Target(), 8).Payload(block, 0, block.Length, out var failure));
        Assert.Equal("Pair: bytes after the end of the object", failure);
    }

    [Fact]
    public void Payload_RootClassWithoutCounterpartIsNotRewritten()
    {
        var block = Bytes(w => { w.Write((ushort)4); w.Write(1); });
        Assert.Null(new R22Transcoder(Source(), Target(), 8).Payload(block, 0, block.Length));
    }

    [Fact]
    public void Payload_IdBeyond32BitsIsNotRewritten()
    {
        var block = Bytes(w =>
        {
            w.Write((ushort)5); w.Write(0u); w.Write(0u);
            w.Write(1L << 40); w.Write(5); w.Write(0u);
        });
        Assert.Null(new R22Transcoder(Source(), Target(), 8).Payload(block, 0, block.Length));
    }

    [Fact]
    public void Framed_RewritesTheBlocksOfTheProjectBlock_EachWholeInOneSegment_AndLeavesOutTheHeaders()
    {
        var payload = Bytes(w => { w.Write((ushort)6); w.Write(1); w.Write(2); w.Write(77L); });
        var unknown = Bytes(w => { w.Write((ushort)4); w.Write(1); });
        // [owner:8][channel != 101: checksum:4][size:4][payload][size:4]
        byte[] Item(ulong owner, bool header, byte[] body) => Bytes(w =>
        {
            w.Write(owner);
            if (!header) w.Write(0u);
            w.Write((uint)body.Length); w.Write(body); w.Write((uint)body.Length);
        });
        byte[] header = Item(123, true, payload), root = Item(123, false, payload), geometry = Item(456, false, unknown);
        byte[] stream = [.. header, .. root, .. geometry];
        int cut = header.Length + 10; // the root runs into the next segment
        var source = new PartitionFraming.Framed([stream[..cut], stream[cut..]],
            [new(101, 123, 0, header.Length), new(102, 123, header.Length, root.Length), new(103, 456, header.Length + root.Length, geometry.Length)], 8);
        var transcoder = new R22Transcoder(Source(), Target(), 8);

        var framed = transcoder.Framed(source, out var stats)!;

        Assert.Equal(4, framed.IdWidth);
        Assert.Equal([(102, 123UL), (103, 456UL)], framed.Items.Select(i => (i.Channel, i.Owner)));
        Assert.Equal((1, 1, 1, 0), (stats.RootBlocks, stats.RootBlocksRewritten, stats.OtherBlocks, stats.OtherBlocksRewritten));
        byte[] Block(uint owner, byte[] body) => Bytes(w =>
        {
            w.Write(owner); w.Write(Adler32(body));
            w.Write((uint)body.Length); w.Write(body); w.Write((uint)body.Length);
        });
        byte[] marked = [.. unknown];
        marked[0] = 0xFE; marked[1] = 0xFF; // R22Transcoder.UnknownTag
        byte[][] expected = [Block(123, transcoder.Payload(payload, 0, payload.Length)!), Block(456, marked)];
        for (int i = 0; i < 2; i++)
        {
            var (data, start, copied) = framed.Bytes(framed.Items[i]);
            Assert.False(copied);
            Assert.Equal(expected[i], data.AsSpan(start, framed.Items[i].Length).ToArray());
        }
        // a frame of another id width than the file's schema is not rewritten
        Assert.Null(transcoder.Framed(source with { IdWidth = 4 }, out _));
    }

    /// <summary>A frame lists records of its stream. Once the stream is rewritten, the rewritten frame is those records where
    /// the stream wrote them: the same records with the same bytes as a rewrite of the frame on its own, held once.</summary>
    [Fact]
    public void FramedOver_ReadsTheRecordsOfTheFrameFromTheChunksOfItsRewrittenStream()
    {
        var pair = Bytes(w => { w.Write((ushort)6); w.Write(1); w.Write(2); w.Write(77L); });
        var unknown = Bytes(w => { w.Write((ushort)4); w.Write(1); });
        // a record is [owner:8][size:4][payload][size:4], a block has four bytes more before its size
        byte[] Item(ulong owner, bool record, byte[] body) => Bytes(w =>
        {
            w.Write(owner);
            if (!record) w.Write(0u);
            w.Write((uint)body.Length); w.Write(body); w.Write((uint)body.Length);
        });
        byte[] record = Item(123, true, pair), root = Item(123, false, pair), otherRoot = Item(456, false, pair), second = Item(123, false, unknown);
        // one section of a stream: records, root blocks, second blocks, each closed by its separator
        byte[] stream = Bytes(w =>
        {
            w.Write(record);
            w.Write(ulong.MaxValue); w.Write(0L);
            w.Write(root); w.Write(otherRoot);
            w.Write(ulong.MaxValue); w.Write(2); w.Write(0L);
            w.Write(second);
            w.Write(ulong.MaxValue); w.Write(1); w.Write(0L);
        });
        int rootAt = record.Length + 16, otherRootAt = rootAt + root.Length, secondAt = otherRootAt + otherRoot.Length + 20;
        // the second root block runs from one chunk into the next
        List<byte[]> chunks = [stream[..(otherRootAt + 10)], stream[(otherRootAt + 10)..]];
        var source = new PartitionFraming.Framed(chunks,
            [new(101, 123, 0, record.Length), new(102, 123, rootAt, root.Length), new(102, 456, otherRootAt, otherRoot.Length),
                new(103, 123, secondAt, second.Length)], 8);

        var alone = new R22Transcoder(Source(), Target(), 8).Framed(source, out var aloneStats)!;
        var transcoder = new R22Transcoder(Source(), Target(), 8);
        var placed = new Dictionary<long, R22Transcoder.Placed>();
        var rewritten = transcoder.Stream(chunks, out var streamStats, placed);
        var over = transcoder.FramedOver(source, rewritten, placed, out var stats)!;

        Assert.Equal(0, streamStats.UnparsedBytes);
        Assert.Same(rewritten, over.Segments);
        Assert.Equal(4, over.IdWidth);
        Assert.Equal(alone.Items.Select(i => (i.Channel, i.Owner, i.Length)), over.Items.Select(i => (i.Channel, i.Owner, i.Length)));
        Assert.Equal([(102, 123UL), (102, 456UL), (103, 123UL)], over.Items.Select(i => (i.Channel, i.Owner)));
        Assert.Equal((aloneStats.RootBlocks, aloneStats.RootBlocksRewritten, aloneStats.OtherBlocks, aloneStats.OtherBlocksRewritten),
            (stats.RootBlocks, stats.RootBlocksRewritten, stats.OtherBlocks, stats.OtherBlocksRewritten));
        Assert.Equal((2, 2, 1, 0), (stats.RootBlocks, stats.RootBlocksRewritten, stats.OtherBlocks, stats.OtherBlocksRewritten));
        for (int i = 0; i < over.Items.Count; i++)
        {
            var (expected, expectedStart, _) = alone.Bytes(alone.Items[i]);
            var (data, start, copied) = over.Bytes(over.Items[i]);
            Assert.False(copied);
            Assert.Equal(expected.AsSpan(expectedStart, alone.Items[i].Length).ToArray(), data.AsSpan(start, over.Items[i].Length).ToArray());
        }

        // a record that is no block of the stream, or not the whole of one: the frame is left to a rewrite of its own
        Assert.Null(transcoder.FramedOver(source with { Items = [.. source.Items, new(102, 9, rootAt + 3, root.Length)] }, rewritten, placed, out _));
        Assert.Null(transcoder.FramedOver(source with { Items = [new(102, 123, rootAt, root.Length - 1)] }, rewritten, placed, out _));
        Assert.Null(transcoder.FramedOver(source with { IdWidth = 4 }, rewritten, placed, out _));
    }

    private static uint Adler32(byte[] data)
    {
        uint a = 1, b = 0;
        foreach (byte x in data) { a = (a + x) % 65521; b = (b + a) % 65521; }
        return (b << 16) | a;
    }

    [SkippableFact]
    public void Test2025_ReadWithTheRewriteSeesBlocksAndGeometryOfTheRevit2022Readers()
    {
        var diag = new StringWriter();
        var reader = new RvtFileReader(new RvtReaderOptions { R22Layout = true, DiagnosticOutput = diag });
        var info = reader.Read(TestFileFixture.FindTestFile("Test_2025.rvt"));
        var state = reader.LastParsingState!;
        Assert.True(state.R22View);
        Assert.Contains("Revit 2022 layout:", diag.ToString());
        Assert.NotEmpty(state.GrepBlocks);
        Assert.True(state.Records.Count > state.ElemTable.Count / 2);
        Assert.Contains(info.Elements, e => e.Geometry?.Faces.Count > 0);
    }

    [Fact]
    public void DriveCurve_OnlyTheCurveKeysOfTheRewrittenBlockAreAddedAndNothingIsOverwritten()
    {
        var target = new TfBlockDeserializer.NativeParams();
        target.DoubleFields["87:m_pCrv.endParams@1"] = 5.0;
        target.DoubleFields["1709:m_rotation"] = 0.25;
        var tail = new TfBlockDeserializer.NativeParams();
        tail.DoubleFields["87:m_pCrv.dirVec@0"] = 1.0;
        tail.DoubleFields["87:m_pCrv.endParams@1"] = 9.0;
        tail.DoubleFields["1709:m_rotation"] = 3.0;
        RvtFileReader.AddDriveCurveFromRewrittenBlock(target, tail);
        Assert.Equal(1.0, target.DoubleFields["87:m_pCrv.dirVec@0"]);
        Assert.Equal(5.0, target.DoubleFields["87:m_pCrv.endParams@1"]);
        Assert.Equal(0.25, target.DoubleFields["1709:m_rotation"]);
        RvtFileReader.AddDriveCurveFromRewrittenBlock(target, null);
        Assert.Equal(3, target.DoubleFields.Count);
    }

    [SkippableFact]
    public void Test2025_WithoutTheRewriteTheSchemaPathAloneApplies()
    {
        var reader = new RvtFileReader(new RvtReaderOptions());
        reader.Read(TestFileFixture.FindTestFile("Test_2025.rvt"));
        Assert.False(reader.LastParsingState!.R22View);
    }

    [Fact]
    public void Stream_SkipsAllPrunedRecordlessSectionAndRewritesFollowingSection()
    {
        var recordPayload = Bytes(w => { w.Write((ushort)6); w.Write(1); w.Write(2); w.Write(77L); });
        var stream = Bytes(w =>
        {
            // All-pruned section: zero records, zero root blocks, zero other blocks.
            w.Write(0xFFFFFFFFFFFFFFFFuL);
            w.Write(0L);
            w.Write(0xFFFFFFFFFFFFFFFFuL);
            w.Write(0);
            w.Write(0L);
            w.Write(0xFFFFFFFFFFFFFFFFuL);
            w.Write(0);
            w.Write(0L);

            // Second section with a normal 8-byte-id record.
            w.Write(10L);
            w.Write(recordPayload.Length);
            w.Write(recordPayload);
            w.Write(recordPayload.Length);
            w.Write(0xFFFFFFFFFFFFFFFFuL);
            w.Write(0L);
            w.Write(0xFFFFFFFFFFFFFFFFuL);
            w.Write(0);
            w.Write(0L);
            w.Write(0xFFFFFFFFFFFFFFFFuL);
            w.Write(0);
            w.Write(0L);
        });

        var transcoder = new R22Transcoder(Source(), Target(), 8);
        _ = transcoder.Stream([stream], out var stats);

        Assert.Equal(0, stats.UnparsedBytes);
        Assert.Equal(stream.Length, stats.StoppedAt);
        Assert.Equal(1, stats.Records);
        Assert.Equal(1, stats.RecordsRewritten);
        Assert.Empty(stats.Failures);
    }

    /// <summary>The edits of an object are applied in the order of their places, an insertion before the replacement that
    /// starts at the same place, and equal ones in the order they were given in: whatever order they come in, the bytes are
    /// those of that ordering.</summary>
    [Fact]
    public void Edits_AreAppliedInTheOrderOfTheirPlaces_WhateverOrderTheyComeIn()
    {
        var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
        var editType = typeof(R22Transcoder).GetNestedType("Edit", System.Reflection.BindingFlags.NonPublic)!;
        var apply = typeof(R22Transcoder).GetMethod("Apply", flags)!;
        var random = new Random(20241130);
        for (int round = 0; round < 300; round++)
        {
            var data = new byte[random.Next(1, 200)];
            random.NextBytes(data);
            int start = random.Next(0, data.Length / 2 + 1), end = random.Next(start, data.Length + 1);
            // replacements that do not overlap, and insertions anywhere between them, several at one place too
            var edits = new List<(int Start, int End, byte[] Replacement)>();
            for (int at = start; at < end;)
            {
                int from = at + random.Next(0, 6), to = Math.Min(end, from + random.Next(1, 5));
                if (from >= end) break;
                edits.Add((from, to, Bytes(random.Next(0, 4))));
                at = to;
            }
            for (int i = random.Next(0, 6); i > 0; i--)
            {
                int at = random.Next(start, end + 1);
                if (!edits.Any(e => e.End > e.Start && at > e.Start && at < e.End)) edits.Add((at, at, Bytes(random.Next(1, 4))));
            }
            for (int i = edits.Count - 1; i > 0; i--)
            {
                int other = random.Next(i + 1);
                (edits[i], edits[other]) = (edits[other], edits[i]);
            }

            var expected = new List<byte>();
            int source = start;
            foreach (var e in edits.OrderBy(e => e.Start).ThenBy(e => e.End > e.Start ? 1 : 0))
            {
                expected.AddRange(data[source..e.Start]);
                expected.AddRange(e.Replacement);
                source = e.End;
            }
            expected.AddRange(data[source..end]);

            var given = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(editType))!;
            foreach (var e in edits) given.Add(Activator.CreateInstance(editType, e.Start, e.End, e.Replacement, null));
            Assert.Equal(expected.ToArray(), (byte[])apply.Invoke(null, [data, start, end, given])!);
        }

        // two replacements that overlap are refused whatever order they come in
        foreach (var overlapping in new[] { new[] { (2, 6), (4, 8) }, new[] { (4, 8), (2, 6) } })
        {
            var given = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(editType))!;
            foreach (var (from, to) in overlapping) given.Add(Activator.CreateInstance(editType, from, to, Array.Empty<byte>(), null));
            var refused = Assert.Throws<System.Reflection.TargetInvocationException>(() => apply.Invoke(null, [new byte[10], 0, 10, given]));
            Assert.Equal("overlapping edits", refused.InnerException!.Message);
        }

        byte[] Bytes(int count)
        {
            var bytes = new byte[count];
            random.NextBytes(bytes);
            return bytes;
        }
    }
}
