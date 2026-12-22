using System.Text;
using System.Buffers.Binary;
using RvtIO.Internal;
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Framed_RewritesTheBlocksOfTheProjectBlock_EachWholeInOneSegment_AndLeavesOutTheHeaders(bool storeSegments)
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

        using var scratch = new MemoryStream();
        var backing = storeSegments ? new PartitionChunks.Backing(scratch) : null;
        var framed = transcoder.Framed(source, out var stats, backing: backing)!;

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
        Assert.Equal(storeSegments ? expected.Sum(block => block.Length) : 0, scratch.Length);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Framed_LargeScratchBlockPreservesPayloadAndChecksum(bool known)
    {
        List<SchemaField> fields = [Field("first", 1, 0x50), Field("second", 1, 0x50)];
        var inputSchema = new SchemaDocument { Classes = [new(5, "Images", 0, 1, fields, [])] };
        var outputSchema = new SchemaDocument { Classes = known ? [new(7, "Images", 0, 1, fields, [])] : [] };
        var transcoder = new R22Transcoder(inputSchema, outputSchema, 8);
        byte[] bytes = new byte[4_300_000];
        new Random(123).NextBytes(bytes);
        byte[] payload = Bytes(w =>
        {
            w.Write((ushort)5);
            w.Write((uint)bytes.Length); w.Write(bytes);
            w.Write((uint)bytes.Length); w.Write(bytes);
        });
        byte[] block = Bytes(w =>
        {
            w.Write(37UL); w.Write(0U); w.Write((uint)payload.Length); w.Write(payload); w.Write((uint)payload.Length);
        });
        byte[] small = Bytes(w =>
        {
            w.Write(38UL); w.Write(0U); w.Write(2U); w.Write((ushort)999); w.Write(2U);
        });
        var frame = new PartitionFraming.Framed(
            [small, block, small],
            [new(102, 38, 0, small.Length), new(102, 37, small.Length, block.Length),
             new(103, 38, small.Length + block.Length, small.Length)], 8);
        var resident = transcoder.Framed(frame, out var fullStats)!;
        using var temporary = new CountingReadStream();
        var storage = new PartitionChunks.Backing(temporary);
        var original = new PartitionChunks(storage);
        original.Add(small);
        // The root class tag crosses a segment boundary.
        original.Add(block[..17]);
        original.Add(block[17..]);
        original.Add(small);
        var pagedFrame = new PartitionFraming.Framed(original, frame.Items, frame.IdWidth);
        var scratch = transcoder.Framed(pagedFrame, out var pagedStats, storage)!;
        Assert.InRange(temporary.LargestRead, 1, 1024 * 1024);

        Assert.Equal(resident.Items, scratch.Items);
        Assert.Equal(known ? 1 : 0, pagedStats.RootBlocksRewritten);
        Assert.Equal(fullStats.Failures, pagedStats.Failures);
        Assert.Equal(3, scratch.Segments.Count);
        for (int index = 0; index < resident.Items.Count; index++)
        {
            var item = scratch.Items[index];
            var (expected, at) = resident.ReadItem(resident.Items[index]);
            var (actual, start, copied) = scratch.Bytes(item);
            Assert.False(copied);
            Assert.True(expected.AsSpan(at, item.Length).SequenceEqual(actual.AsSpan(start, item.Length)));
        }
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DriveCurve_OnlyTheCurveKeysOfTheRewrittenBlockAreAddedAndNothingIsOverwritten(bool paged)
    {
        var target = new TfBlockDeserializer.NativeParams();
        target.DoubleFields["87:m_pCrv.endParams@1"] = 5.0;
        target.DoubleFields["1709:m_rotation"] = 0.25;
        var tail = new TfBlockDeserializer.NativeParams();
        tail.DoubleFields["87:m_pCrv.dirVec@0"] = 1.0;
        tail.DoubleFields["87:m_pCrv.endParams@1"] = 9.0;
        tail.DoubleFields["1709:m_rotation"] = 3.0;
        using var stream = new MemoryStream();
        var store = new NativeParameterStore(paged ? new PartitionChunks.Backing(stream) : null);
        store[1] = target;
        RvtFileReader.AddDriveCurveFromRewrittenBlock(store, 1, tail);
        target = store[1];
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

        byte[] suffix = [0xBC, 0xAD, 0xDE, 0x0A];
        byte[] input = [.. stream, .. suffix];
        var transcoder = new R22Transcoder(Source(), Target(), 8);
        var expected = transcoder.Stream([input], out var contiguous);
        using var scratch = new MemoryStream();
        var backing = new PartitionChunks.Backing(scratch);
        var split = new PartitionChunks(backing);
        // Every scalar, payload and separator crosses input segment boundaries.
        foreach (byte value in input) { split.Add([]); split.Add([value]); }
        var actual = transcoder.Stream(split, out var stats, backing: backing);

        Assert.Equal(suffix.Length, stats.UnparsedBytes);
        Assert.Equal(stream.Length, stats.StoppedAt);
        Assert.Equal("BCADDE0A", stats.StoppedBytes);
        Assert.Equal(contiguous.StoppedAt, stats.StoppedAt);
        Assert.Equal(1, stats.Records);
        Assert.Equal(1, stats.RecordsRewritten);
        Assert.Empty(stats.Failures);
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++) Assert.Equal(expected[i], actual[i]);
        Assert.Equal(suffix, actual[^1]);
    }

    [Fact]
    public void Stream_KeepsOversizedTailInItsSourceSegments()
    {
        var recordPayload = Bytes(w => { w.Write((ushort)6); w.Write(1); w.Write(2); w.Write(77L); });
        var record = Bytes(w =>
        {
            w.Write(10L);
            w.Write(recordPayload.Length);
            w.Write(recordPayload);
            w.Write(recordPayload.Length);
        });
        byte[] suffix = new byte[64];
        suffix[0] = 0xBC;
        using var scratch = new MemoryStream();
        var backing = new PartitionChunks.Backing(scratch);
        var input = new PartitionChunks(backing);
        input.Add([.. record, .. suffix]);
        const int segmentLength = 8 * 1024 * 1024;
        for (long offset = 1L << 32; offset < (1L << 32) + (1L << 31); offset += segmentLength)
            input.Add(new PartitionChunks.Chunk(segmentLength, null, offset));

        var transcoder = new R22Transcoder(Source(), Target(), 8);
        var result = transcoder.Stream(input, out var stats, backing: backing);

        Assert.Equal(1, stats.RecordsRewritten);
        Assert.Equal(record.Length, stats.StoppedAt);
        Assert.Equal((1L << 31) + suffix.Length, stats.UnparsedBytes);
        Assert.Equal(suffix, result[1]);
        Assert.Equal(input.Count + 1, result.Count);
        Assert.Same(input.Reference(1), result.Reference(2));
        Assert.Same(input.Reference(input.Count - 1), result.Reference(result.Count - 1));
        Assert.True(scratch.Length < 256);
    }

    /// <summary>A read in memory of a stream whose tail does not fit in one array, or fits only without the overlap that the
    /// stream walkers put before it. The segments are one shared array, so the test holds few of the bytes it describes.</summary>
    [Theory]
    [InlineData((1L << 31) + 1)] // more than a MemoryStream holds
    [InlineData(0x7FFFFFC7L)] // Array.MaxLength
    [InlineData(0x7FFFFFC7L - 1_000_000)]
    public void Stream_KeepsOversizedTailInItsSourceSegmentsInMemory(long tailLength)
    {
        var recordPayload = Bytes(w => { w.Write((ushort)6); w.Write(1); w.Write(2); w.Write(77L); });
        var record = Bytes(w =>
        {
            w.Write(10L);
            w.Write(recordPayload.Length);
            w.Write(recordPayload);
            w.Write(recordPayload.Length);
        });
        const int segmentLength = 8 * 1024 * 1024;
        var segment = new byte[segmentLength];
        // The tail starts inside the first segment.
        var suffix = new byte[(int)(tailLength % segmentLength)];
        suffix[0] = 0xBC;
        var input = new List<byte[]> { (byte[])[.. record, .. suffix] };
        input.AddRange(Enumerable.Repeat(segment, (int)(tailLength / segmentLength)));

        var result = new R22Transcoder(Source(), Target(), 8).Stream(input, out var stats);

        Assert.Equal(1, stats.RecordsRewritten);
        Assert.Equal(record.Length, stats.StoppedAt);
        Assert.Equal(tailLength, stats.UnparsedBytes);
        Assert.Equal(input.Count + 1, result.Count);
        Assert.Equal(suffix, result[1]);
        for (int i = 1; i < input.Count; i++) Assert.Same(segment, result[i + 1]);
    }

    [Theory]
    [InlineData(4096, true)]
    [InlineData(8 * 1024 * 1024 + 1, false)]
    public void Framed_BoundsUncachedReadsWithoutChangingItemContiguity(int segmentLength, bool cacheable)
    {
        byte[] segment = new byte[segmentLength];
        byte[] expected = [0x0A, 0x20, 0x7F, 0x28, 0xBC];
        const int offset = 120;
        expected.CopyTo(segment, offset);
        using var stream = new CountingReadStream();
        var segments = new PartitionChunks(new PartitionChunks.Backing(stream));
        segments.Add(segment);
        var item = new PartitionFraming.ProjectItem(102, 7, offset, expected.Length);
        var frame = new PartitionFraming.Framed(segments, [item], 4);

        var (legacy, legacyStart, legacyCopied) = frame.Bytes(item);
        long before = stream.BytesRead;
        var (data, start, copied) = frame.Bytes(item, out var stored, boundUncachedRead: true);

        Assert.Equal(segmentLength, before);
        Assert.Equal(cacheable ? 0 : expected.Length, stream.BytesRead - before);
        Assert.False(legacyCopied);
        Assert.False(copied);
        Assert.NotNull(stored);
        Assert.Equal(legacy.AsSpan(legacyStart, expected.Length).ToArray(), data.AsSpan(start, expected.Length).ToArray());
        Assert.Equal(expected, data.AsSpan(start, expected.Length).ToArray());
    }

    [Fact]
    public void Framed_ReadsOnlyTheRecordSlicesOfLargeCrossingSegments()
    {
        using var stream = new CountingReadStream();
        var segments = new PartitionChunks(new PartitionChunks.Backing(stream));
        var segment = new byte[PartitionChunks.Backing.CacheLimit + 1];
        byte[] expected = [0x11, 0x22, 0x33, 0x44, 0x55];
        expected.AsSpan(0, 2).CopyTo(segment.AsSpan(segment.Length - 2));
        segments.Add(segment);
        expected.AsSpan(2).CopyTo(segment);
        segments.Add(segment);
        var item = new PartitionFraming.ProjectItem(102, 7, segment.Length - 2, expected.Length);
        var frame = new PartitionFraming.Framed(segments, [item], 4);

        var (data, start, copied) = frame.Bytes(item, out var stored, boundUncachedRead: true);

        Assert.True(copied);
        Assert.Null(stored);
        Assert.Equal(expected.Length, stream.BytesRead);
        Assert.Equal(expected, data.AsSpan(start, expected.Length).ToArray());
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(16, true)]
    [InlineData(25, true)]
    [InlineData(100, false)]
    public void CrossingBorrowReadsTheExactUncachedPrefixOnce(int prefixLength, bool lendBuffer)
    {
        using var stream = new CountingReadStream();
        var segments = new PartitionChunks(new PartitionChunks.Backing(stream));
        byte[] expected = Enumerable.Range(1, prefixLength + 3).Select(i => (byte)i).ToArray();
        var segment = new byte[PartitionChunks.Backing.CacheLimit + 1];
        int offset = segment.Length - prefixLength;
        expected.AsSpan(0, prefixLength).CopyTo(segment.AsSpan(offset));
        segments.Add(segment);
        segments.Add([]);
        segments.Add(expected[prefixLength..]);
        var item = new PartitionFraming.ProjectItem(103, 7, offset, expected.Length);
        var frame = new PartitionFraming.Framed(segments, [item], 4);
        var output = new byte[expected.Length + 1];
        output[^1] = 0xFF;
        int calls = 0;
        byte[]? Borrow(ReadOnlySpan<byte> prefix, int length)
        {
            calls++;
            Assert.Equal(expected[..Math.Min(prefixLength, 16)], prefix.ToArray());
            Assert.Equal(expected.Length, length);
            return lendBuffer ? output : null;
        }

        var (data, start, copied) = frame.Bytes(item, out var stored, Borrow, boundUncachedRead: true,
            buffer: new PartitionFraming.SegmentBuffer());

        Assert.Equal(1, calls);
        Assert.True(copied);
        Assert.Null(stored);
        Assert.Equal(0, start);
        if (lendBuffer) Assert.Same(output, data);
        else Assert.Equal(expected.Length, data.Length);
        Assert.Equal(0xFF, output[^1]);
        Assert.Equal(expected, data.AsSpan(start, expected.Length).ToArray());
        Assert.Equal(expected.Length, stream.BytesRead);
        int headerBytes = Math.Min(16, prefixLength);
        Assert.Equal(Math.Max(3, Math.Max(headerBytes, prefixLength - headerBytes)), stream.LargestRead);
    }

    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(false, false, false, true, 0xFFFE)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    public void SecondFramedPassSkipsOnlyPreviouslyScannedOrdinaryImageAndUnknownBlocks(
        bool blockOnly, bool bipLayout, bool inventory, bool prefixOnly, ushort classId = 0x0890)
    {
        const uint owner = 7;
        var block = new byte[PartitionChunks.Backing.CacheLimit + 1];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(12), classId);
        if (bipLayout) block[14] = block[15] = 0xFF;
        using var stream = new CountingReadStream();
        var segments = new PartitionChunks(new PartitionChunks.Backing(stream));
        segments.Add(block);
        var item = new PartitionFraming.ProjectItem(102, owner, 0, block.Length);
        var frame = new PartitionFraming.Framed(segments, [item], 4);
        var state = new ParsingState { Chunks = segments, FramedPartitions = [frame], AllKnownIds = [owner], CollectBlockClassInventory = inventory };
        if (blockOnly) state.BlockOnlyIds.Add(owner);

        var pending = new List<BlockParser.PendingGRep>();
        RvtFileReader.ParseFramedBlocks(state, collectBlockOnlyIds: false, pending, repeatOfFirstPass: true);

        long expected = prefixOnly ? 16 : block.Length + (blockOnly || inventory ? 0 : 16);
        Assert.Equal(expected, stream.BytesRead);
        Assert.Empty(pending);
    }

    [Fact]
    public void FramedByteLookupSkipsEmptySegmentsAtEitherEndOfACrossing()
    {
        byte[] first = [1, 2, 3], last = [4, 5, 6];
        var frame = new PartitionFraming.Framed([[], [], first, [], [], [], last, []], [], 4);
        var start = frame.Bytes(new PartitionFraming.ProjectItem(102, 1, 0, 3));
        Assert.Same(first, start.Data);
        Assert.Equal(0, start.Start);
        var boundary = frame.Bytes(new PartitionFraming.ProjectItem(102, 2, 3, 2));
        Assert.Same(last, boundary.Data);
        Assert.Equal(0, boundary.Start);
        var inside = frame.Bytes(new PartitionFraming.ProjectItem(102, 3, 4, 2));
        Assert.Same(last, inside.Data);
        Assert.Equal(1, inside.Start);
        var crossing = frame.Bytes(new PartitionFraming.ProjectItem(102, 4, 2, 3));
        Assert.True(crossing.Copied);
        Assert.Equal(new byte[] { 3, 4, 5 }, crossing.Data);
    }

    [Fact]
    public void FramedScanReusesOnlyItsOwnBufferAndPreservesQueuedRanges()
    {
        using var stream = new CountingReadStream();
        var segments = new PartitionChunks(new PartitionChunks.Backing(stream));
        segments.Add(new byte[] { 1, 2, 3, 4 });
        segments.Add(new byte[] { 5, 6, 7, 8 });
        segments.Add(new byte[] { 9, 10 });
        var frame = new PartitionFraming.Framed(segments, [], 4);
        var buffer = new PartitionFraming.SegmentBuffer();
        var (bytes, start, _) = frame.Bytes(new(103, 1, 1, 2), out var stored, buffer: buffer);
        Assert.Equal(1, start);
        Assert.Equal(2, bytes[start]);
        Assert.Same(bytes, frame.Bytes(new(103, 2, 3, 1), out _, buffer: buffer).Data);
        Assert.Equal(4, stream.BytesRead);
        var cached = segments[0];
        Assert.NotSame(bytes, cached);
        Assert.Same(bytes, frame.Bytes(new(103, 3, 4, 4), out _, buffer: buffer).Data);
        Assert.Equal(5, bytes[0]);
        Assert.Equal(1, cached[0]);
        Assert.Equal(new byte[] { 2, 3 }, stored!.Value.Read().Data);
        var last = frame.Bytes(new(103, 4, 8, 2), out _, buffer: buffer);
        Assert.Same(bytes, last.Data);
        Assert.Equal(new byte[] { 9, 10 }, last.Data.AsSpan(last.Start, 2).ToArray());
        Assert.Equal(new byte[] { 8, 9 }, frame.Bytes(new(103, 5, 7, 2), out _, buffer: buffer).Data);
    }

    [Fact]
    public void CrossingScanKeepsOnlyTheRealPrefixAndReusesTheFinalSegment()
    {
        using var stream = new CountingReadStream();
        var segments = new PartitionChunks(new PartitionChunks.Backing(stream))
        {
            new byte[32], new byte[] { 0, 1, 2 }, Array.Empty<byte>(), new byte[] { 3, 4 }, new byte[] { 5, 6, 7, 8 },
        };
        var frame = new PartitionFraming.Framed(segments, [], 4);
        var buffer = new PartitionFraming.SegmentBuffer();
        var previous = frame.Bytes(new(103, 1, 0, 32), out _, buffer: buffer);
        var output = new byte[8];
        byte[] Borrow(ReadOnlySpan<byte> prefix, int length)
        {
            Assert.Equal(new byte[] { 1, 2 }, prefix.ToArray());
            Assert.Equal(6, length);
            return output;
        }

        var copy = frame.Bytes(new(103, 2, 33, 6), out var stored, Borrow, buffer: buffer);
        Assert.True(copy.Copied);
        Assert.Null(stored);
        Assert.Equal(0, copy.Start);
        Assert.Same(output, copy.Data);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 0, 0 }, output);
        Assert.Equal(41, stream.BytesRead);

        var tail = frame.Bytes(new(103, 3, 39, 2), out _, buffer: buffer);
        Assert.Same(previous.Data, tail.Data);
        Assert.Equal(new byte[] { 7, 8 }, tail.Data.AsSpan(tail.Start, 2).ToArray());
        Assert.Equal(41, stream.BytesRead);
        // The scan did not populate the persistent cache.
        Assert.NotSame(tail.Data, segments[4]);
        Assert.Equal(45, stream.BytesRead);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void FailedFramedScanReadInvalidatesThePreviousSegment(int offset)
    {
        using var stream = new MemoryStream();
        var segments = new PartitionChunks(new PartitionChunks.Backing(stream));
        segments.Add(new byte[] { 1, 2 });
        segments.Add(new byte[] { 3, 4 });
        var frame = new PartitionFraming.Framed(segments, [], 4);
        var buffer = new PartitionFraming.SegmentBuffer();
        var first = new PartitionFraming.ProjectItem(103, 1, 0, 2);
        Assert.Equal(1, frame.Bytes(first, out _, buffer: buffer).Data[0]);
        stream.SetLength(3);
        Assert.Throws<PartitionChunks.StorageFailure>(() => frame.Bytes(first with { Offset = offset }, out _, buffer: buffer));
        Assert.Equal(new byte[] { 1, 2 }, frame.Bytes(first, out _, buffer: buffer).Data);
    }

    [Theory]
    [InlineData(false, R22Transcoder.UnknownTag)]
    [InlineData(true, R22Transcoder.UnknownTag)]
    [InlineData(false, 157)]
    [InlineData(true, 157)]
    public void UnusedFramedRootKeepsItsClassIndexWithoutReadingItsPayload(bool savedClass, ushort classId)
    {
        var block = new byte[PartitionChunks.Backing.CacheLimit + 1];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(12), classId);
        using var stream = new CountingReadStream();
        var segments = new PartitionChunks(new PartitionChunks.Backing(stream));
        segments.Add(block);
        const uint owner = 9;
        var item = new PartitionFraming.ProjectItem(102, owner, 0, block.Length,
            savedClass ? classId : null);
        var frame = new PartitionFraming.Framed(segments, [item], 4);
        var state = new ParsingState { Chunks = segments, FramedPartitions = [frame], AllKnownIds = [owner] };

        RvtFileReader.RecordFramedRoots(state);

        Assert.Equal(classId, state.ElemClassIdx[owner]);
        Assert.Empty(state.OwnedElementClassRoots);
        Assert.Equal(savedClass ? 0 : 14, stream.BytesRead);
    }

    private sealed class CountingReadStream : MemoryStream
    {
        internal long BytesRead { get; private set; }
        internal int LargestRead { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            int count = base.Read(buffer);
            BytesRead += count;
            LargestRead = Math.Max(LargestRead, count);
            return count;
        }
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
        var input = apply.GetParameters()[0].ParameterType.GetConstructor(
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
            [typeof(ReadOnlyMemory<byte>)])!;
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
            Assert.Equal(expected.ToArray(), (byte[])apply.Invoke(null, [input.Invoke([new ReadOnlyMemory<byte>(data)]), start, end, given])!);
        }

        // two replacements that overlap are refused whatever order they come in
        foreach (var overlapping in new[] { new[] { (2, 6), (4, 8) }, new[] { (4, 8), (2, 6) } })
        {
            var given = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(editType))!;
            foreach (var (from, to) in overlapping) given.Add(Activator.CreateInstance(editType, from, to, Array.Empty<byte>(), null));
            var refused = Assert.Throws<System.Reflection.TargetInvocationException>(() => apply.Invoke(null, [input.Invoke([new ReadOnlyMemory<byte>(new byte[10])]), 0, 10, given]));
            Assert.Equal("overlapping edits", refused.InnerException!.Message);
        }

        byte[] Bytes(int count)
        {
            var bytes = new byte[count];
            random.NextBytes(bytes);
            return bytes;
        }
    }

    [Fact]
    public void Framed_LargeScratchEnergyModelKeepsItsDaySchedules()
    {
        // Two byte arrays, to make the block too large to be held in memory with scratch storage.
        SchemaField first = Field("m_first", 1, 0x50), second = Field("m_second", 1, 0x50);
        var inputSchema = new SchemaDocument
        {
            Classes =
            [
                new(3, "ATime", 0, 1, [Field("m_high", 4), Field("m_low", 4)], []),
                new(4, "EnergyAnalysisYearScheduleInfo", 0, 1,
                    [Field("m_end", 14, 0, 3), Field("m_start", 14, 0, 3), Field("m_dayScheduleIndex", 4), Field("m_dayScheduleValues", 7, 0x50)], []),
                new(5, "EnergyAnalysisSchedule", 0, 1, [Field("m_oYearScheduleInfos", 14, 0x51, 4)], []),
                new(6, "EnergyAnalysisDetailModel", 0, 1, [Field("m_pSchedule", 14, 1, 5), first, second], []),
            ],
        };
        var outputSchema = new SchemaDocument
        {
            Classes =
            [
                new(3, "ATime", 0, 1, [Field("m_high", 4), Field("m_low", 4)], []),
                new(5, "EnergyAnalysisSchedule", 0, 1, [Field("m_dayScheduleValues", 7, 0x50)], []),
                new(6, "EnergyAnalysisDetailModel", 0, 1, [Field("m_pSchedule", 14, 1, 5), first, second], []),
            ],
        };
        byte[] hours = Bytes(w =>
        {
            w.Write(24U);
            for (int hour = 0; hour < 24; hour++) w.Write(hour + 0.5);
        });
        byte[] payload = Bytes(w =>
        {
            w.Write((ushort)6);
            w.Write(1U); w.Write((ushort)5);
            var half = new byte[PartitionChunks.Backing.CacheLimit / 2];
            w.Write((uint)half.Length); w.Write(half);
            w.Write((uint)half.Length); w.Write(half);
            w.Write(1U); w.Write(1U); w.Write((ushort)4); // the schedule: one year
            w.Write(0); w.Write(1735646400); w.Write(0); w.Write(1704110400); // 31 December and 1 January 2024
            w.Write(-1); w.Write(hours);
        });
        byte[] block = Bytes(w =>
        {
            w.Write(37UL); w.Write(0U); w.Write((uint)payload.Length); w.Write(payload); w.Write((uint)payload.Length);
        });
        var frame = new PartitionFraming.Framed([block], [new(102, 37, 0, block.Length)], 8);
        var transcoder = new R22Transcoder(inputSchema, outputSchema, 8, forReader: true);

        var resident = transcoder.Framed(frame, out var residentStats)!;
        using var temporary = new MemoryStream();
        var scratch = transcoder.Framed(frame, out var scratchStats, new PartitionChunks.Backing(temporary))!;

        Assert.True(residentStats.Failures.Count == 0, string.Join("; ", residentStats.Failures.Keys));
        Assert.True(scratchStats.Failures.Count == 0, string.Join("; ", scratchStats.Failures.Keys));
        var (expected, at) = resident.ReadItem(Assert.Single(resident.Items));
        var (actual, start, _) = scratch.Bytes(Assert.Single(scratch.Items));
        Assert.True(expected.AsSpan(at, resident.Items[0].Length).IndexOf(hours) >= 0);
        Assert.True(expected.AsSpan(at, resident.Items[0].Length).SequenceEqual(actual.AsSpan(start, scratch.Items[0].Length)));
    }

    [Fact]
    public void UnknownFramedRootKeepsItsClassIndexWithoutReadingItsPayload()
    {
        var block = new byte[PartitionChunks.Backing.CacheLimit + 1];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(12), R22Transcoder.UnknownTag);
        using var stream = new CountingReadStream();
        var segments = new PartitionChunks(new PartitionChunks.Backing(stream));
        segments.Add(block);
        const uint owner = 9;
        var item = new PartitionFraming.ProjectItem(102, owner, 0, block.Length);
        var frame = new PartitionFraming.Framed(segments, [item], 4);
        var state = new ParsingState { Chunks = segments, FramedPartitions = [frame], AllKnownIds = [owner] };

        RvtFileReader.RecordFramedRoots(state);

        Assert.Equal(R22Transcoder.UnknownTag, state.ElemClassIdx[owner]);
        Assert.Empty(state.OwnedElementClassRoots);
        Assert.Equal(14, stream.BytesRead);
    }
}
