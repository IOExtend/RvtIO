using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class OwnElementClassTests
{
    [Theory]
    [InlineData(3708)] // Run
    [InlineData(3686)] // Landing
    [InlineData(3727)] // Support
    [InlineData(3739)] // Service symbol: class identity does not make it an IFC component
    [InlineData(157)]
    public void OwnElementPrefix_IsNotAFullSubtypeOrDeferredGeometryValidation(ushort cls)
    {
        byte[] bytes = Frame(cls);
        Assert.True(TfBlockDeserializer.TryExtractOwnElementClass(bytes, 0, Size(bytes), cls, out int owner));
        Assert.Equal(123, owner);
    }

    [Theory]
    [InlineData(2007)] // GElement, independent geometry frame
    [InlineData(0)]
    [InlineData(65000)]
    public void NonElementOrUnknownClass_Rejects(ushort cls)
        => Reject(Frame(cls), cls);

    [Theory]
    [InlineData(0)] // header owner
    [InlineData(8)] // size
    [InlineData(12)] // class tag
    [InlineData(46)] // project document reference
    [InlineData(50)] // named Element.m_id
    public void ConflictingFrameOrIdentity_Rejects(int offset)
    {
        byte[] bytes = Frame(3708);
        bytes[offset] ^= 1;
        Reject(bytes, 3708);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BlockScansKeepTheFirstNameInPartitionOrder(bool scratch)
    {
        using var storage = new MemoryStream();
        var chunks = new PartitionChunks(scratch ? new PartitionChunks.Backing(storage) : null);
        chunks.Add(NameHolder("first"));
        chunks.Add(NameHolder("later"));
        var state = new ParsingState
        {
            Chunks = chunks,
            NonRecordChunks = chunks.Select([0]),
            RecordChunks = chunks.Select([1]),
        };

        RvtFileReader.ParseBlocks(state, null);

        Assert.Equal("first", state.ElementNameTable[42]);
        Assert.Equal(42u, state.NameHolderTarget[13]);

        static byte[] NameHolder(string name)
        {
            var result = new byte[64 + name.Length * 2];
            result[0] = 1;
            BitConverter.TryWriteBytes(result.AsSpan(4), 13u);
            result.AsSpan(8, 28).Fill(0xff);
            result[40] = 1;
            BitConverter.TryWriteBytes(result.AsSpan(44), 42u);
            BitConverter.TryWriteBytes(result.AsSpan(48), name.Length);
            System.Text.Encoding.Unicode.GetBytes(name, result.AsSpan(52));
            BitConverter.TryWriteBytes(result.AsSpan(52 + name.Length * 2), -2000011);
            return result;
        }
    }

    [Fact]
    public void WrongFooter_Rejects()
    {
        byte[] bytes = Frame(3708);
        bytes[^1] ^= 1;
        Reject(bytes, 3708);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(0x80000000u)]
    public void NonPositiveSignedHeaderOwner_Rejects(uint owner)
    {
        byte[] bytes = Frame(3708);
        BitConverter.GetBytes(owner).CopyTo(bytes, 0);
        Reject(bytes, 3708);
    }

    [Fact]
    public void OwnClassReadsTheFullElementTailAfterAVariableLengthPointer()
    {
        byte[] source = Frame(3708);
        // The first non-null pointer carries a class tag even for an external handle.
        byte[] frame = [.. source[..14], .. BitConverter.GetBytes(19u), 0, 0, .. source[18..]];
        uint size = (uint)frame.Length - 16;
        BitConverter.TryWriteBytes(frame.AsSpan(8), size);
        BitConverter.TryWriteBytes(frame.AsSpan(frame.Length - 4), size);
        Assert.True(TfBlockDeserializer.TryExtractOwnElementClass(frame, 0, size, 3708, out int owner));
        Assert.Equal(123, owner);

        const int scalarBytes = 8 * sizeof(int) + 3;
        int ownerOffset = frame.Length - sizeof(uint) - scalarBytes;
        var foreign = (byte[])frame.Clone();
        BitConverter.TryWriteBytes(foreign.AsSpan(ownerOffset - sizeof(uint)), 2u);
        Reject(foreign, 3708);
        var other = (byte[])frame.Clone();
        BitConverter.TryWriteBytes(other.AsSpan(ownerOffset), 124);
        Reject(other, 3708);

        for (int missing = 1; missing <= scalarBytes; missing++)
        {
            var shorter = frame[..^missing];
            uint remaining = size - (uint)missing;
            BitConverter.TryWriteBytes(shorter.AsSpan(8), remaining);
            BitConverter.TryWriteBytes(shorter.AsSpan(shorter.Length - 4), remaining);
            Reject(shorter, 3708);
        }
    }

    [Theory]
    [InlineData(0u, 37, true)]
    [InlineData(uint.MaxValue, 0, true)]
    [InlineData(0u, 65000, false)]
    [InlineData(1u, 37, true)]
    [InlineData(1u, 65000, false)]
    public void OwnerCheckValidatesTagsOnBothSidesOfConstraints(uint constraints, ushort cellTag, bool valid)
    {
        byte[] source = Frame(3708);
        byte[] entries = constraints == 1 ? [1, 0, 0, 0, 37, 0] : [];
        byte[] frame = [.. source[..14], 1, 0, 0, 0, 37, 0, .. source[18..38],
            .. BitConverter.GetBytes(constraints), .. entries, 2, 0, 0, 0, .. BitConverter.GetBytes(cellTag), .. source[46..]];
        uint size = (uint)frame.Length - 16;
        BitConverter.TryWriteBytes(frame.AsSpan(8), size);
        BitConverter.TryWriteBytes(frame.AsSpan(frame.Length - 4), size);
        byte[] padded = [0, 0, .. frame, 0];
        Assert.Equal(valid, TfBlockDeserializer.TryExtractOwnElementClass(padded, 2, size, 3708, out int owner));
        Assert.Equal(valid ? 123 : -1, owner);
        padded[20] = 0xff;
        padded[21] = 0xff;
        Assert.False(TfBlockDeserializer.TryExtractOwnElementClass(padded, 2, size, 3708, out _));
    }

    [Fact]
    public void InlinePointerConsumesItsGInfoBeforeOwnerValidation()
    {
        byte[] source = Frame(3708);
        byte[] frame = [.. source[..14], 1, 0, 0, 0, 4, 0, 8, 0, .. source[18..]];
        uint size = (uint)frame.Length - 16;
        BitConverter.TryWriteBytes(frame.AsSpan(8), size);
        BitConverter.TryWriteBytes(frame.AsSpan(frame.Length - 4), size);
        Assert.True(TfBlockDeserializer.TryExtractOwnElementClass(frame, 0, size, 3708, out int owner));
        Assert.Equal(123, owner);
        frame[20] = 9;
        Reject(frame, 3708);
    }

    [Fact]
    public void EveryTruncatedFrame_Rejects()
    {
        byte[] bytes = Frame(3708);
        for (int end = 0; end < bytes.Length; end++)
        {
            Assert.False(TfBlockDeserializer.TryExtractOwnElementClass(bytes[..end], 0, Size(bytes), 3708, out int owner));
            Assert.Equal(-1, owner);
        }
    }

    [Fact]
    public void OversizedConstraintArray_Rejects()
    {
        byte[] bytes = Frame(3708);
        BitConverter.GetBytes(uint.MaxValue - 1).CopyTo(bytes, 38);
        Reject(bytes, 3708);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public void InvalidStart_Rejects(int start)
    {
        byte[] bytes = Frame(3708);
        Assert.False(TfBlockDeserializer.TryExtractOwnElementClass(bytes, start, Size(bytes), 3708, out int owner));
        Assert.Equal(-1, owner);
    }

    [Fact]
    public void ValidSubspan_DoesNotRequireTheOuterBufferEnd()
    {
        byte[] bytes = Frame(3708);
        byte[] outer = [11, 12, 13, .. bytes, 99];
        Assert.True(TfBlockDeserializer.TryExtractOwnElementClass(outer, 3, Size(bytes), 3708, out int owner));
        Assert.Equal(123, owner);
    }

    [Fact]
    public void TheRootOfAnElement_IsItsRecordInTheProjectBlock_NotACopyOfItsIdInAFamilyDocument()
    {
        // the stream holds the element's root and, behind it, a block of the same id in the document of a loaded family, which the
        // framing does not list as a record of the project
        byte[] root = Frame(3708), copy = Frame(157);
        byte[] stream = [.. root, .. copy];
        var state = new ParsingState
        {
            ElemRecOwningElementIds = new() { [123] = -1 },
            FramedPartitions = [new PartitionFraming.Framed([stream[..10], stream[10..]], [new(102, 123, 0, root.Length)], 4)],
        };

        RvtFileReader.RecordFramedRoots(state);

        Assert.Equal(new StairComponentSource.ElementClassRoot(1, 3708), state.OwnedElementClassRoots[123]);
        Assert.Equal(new StairComponentSource.ElementClassRoot(1, 3708), state.WalkedElementClassRoots[123]);
        // counted per block met, as the stream walk does, the copy makes the root a duplicate and its class unknown
        var walked = new ParsingState { ElemRecOwningElementIds = new() { [123] = -1 } };
        StairComponentSource.Record(walked, stream, 0, Size(root), 3708, 123);
        StairComponentSource.Record(walked, stream, root.Length, Size(copy), 157, 123);
        Assert.Equal(new StairComponentSource.ElementClassRoot(2, null), walked.OwnedElementClassRoots[123]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SmallElementClassesComeFromTheirProjectRecordsEvenWhenAnotherPartitionCannotBeFramed(bool removeFamilyRecords)
    {
        const ushort linePattern = 2325, material = 2486;
        byte[] pattern = Frame(linePattern), paint = Frame(material);
        BitConverter.GetBytes(456u).CopyTo(paint, 0);
        BitConverter.GetBytes(456).CopyTo(paint, 50);
        // A loaded family can reuse both IDs. Neither of its roots belongs to the project table.
        byte[] family = Frame(157);
        byte[] stream = removeFamilyRecords ? [.. pattern, .. paint] : [.. family, .. pattern, .. paint, .. paint];
        int start = removeFamilyRecords ? 0 : family.Length;
        var state = new ParsingState
        {
            AllKnownIds = [123, 456],
            ElemRecOwningElementIds = new() { [123] = -1, [456] = -1 },
            Chunks = [stream],
            FramedPartitions = [new PartitionFraming.Framed([stream],
                [new(102, 123, start, pattern.Length), new(102, 456, start + pattern.Length, paint.Length)], 4), null],
        };
        Element[] elements = [new() { Id = 123 }, new() { Id = 456 }];

        RvtFileReader.RunTfStreamWalk(state);
        StairComponentSource.Apply(elements, state);

        Assert.Multiple(
            () => Assert.Equal("LinePatternElem", elements[0].RootClassName),
            () => Assert.Equal("MaterialElem", elements[1].RootClassName),
            () => Assert.Equal((linePattern, material), (state.ElemClassIdx[123], state.ElemClassIdx[456])));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARootTheWalkCannotAnchorOnIsHandedOverByTheFraming(bool framed)
    {
        // The only block of a chunk, with the end of the chunk behind it: no item follows that would confirm it. Removing the superseded
        // copies in front of a block leaves it like this.
        byte[] root = Frame(37);
        byte[] stream = [.. root, .. Enumerable.Repeat((byte)0xAB, 12)];
        var state = new ParsingState
        {
            AllKnownIds = [123], Chunks = [stream],
            FramedPartitions = framed ? [new PartitionFraming.Framed([stream], [new(102, 123, 0, root.Length)], 4)] : null,
        };

        RvtFileReader.RunTfStreamWalk(state);

        Assert.Equal(framed, state.NativeParams.TryGetValue(123, out var native) && native.Fields["m_id"] == 123);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void UnframedBytesCannotSupplyOrInvalidateAnOwnClass(bool hasSchemaSeed, bool duplicate)
    {
        const ushort material = 2486;
        byte[] stream = Frame(material);
        var state = new ParsingState
        {
            WideSchema = hasSchemaSeed ? new FileSchema(new SchemaDocument()) : null,
            R22View = hasSchemaSeed,
            AllKnownIds = [123],
            ElemRecOwningElementIds = new() { [123] = -1 },
            Chunks = [duplicate ? [.. stream, .. stream] : stream],
            FramedPartitions = [null],
        };
        if (hasSchemaSeed) state.OwnedElementClassRoots[123] = new(1, material);
        var element = new Element { Id = 123 };

        RvtFileReader.RunTfStreamWalk(state);
        StairComponentSource.Apply([element], state);

        Assert.Empty(state.WalkedElementClassRoots);
        Assert.Equal(hasSchemaSeed ? "MaterialElem" : null, element.RootClassName);
    }

    [Fact]
    public void AFileWithItsOwnClassSchema_CountsTheRecordInPlaceOfTheSeededRoot_AndKeepsTheSeedOfARootLeftWithoutA2022Class()
    {
        // both roots are seeded by the element index; the rewrite of the root of 456 failed, which marks it with the unknown tag
        byte[] root = Frame(3708), unknown = Frame(3708);
        BitConverter.GetBytes(456u).CopyTo(unknown, 0);
        BitConverter.GetBytes(R22Transcoder.UnknownTag).CopyTo(unknown, 12);
        byte[] stream = [.. root, .. unknown];
        var state = new ParsingState
        {
            WideSchema = new FileSchema(new SchemaDocument()),
            R22View = true,
            ElemRecOwningElementIds = new() { [123] = -1, [456] = -1 },
            FramedPartitions = [new PartitionFraming.Framed([stream], [new(102, 123, 0, root.Length), new(102, 456, root.Length, unknown.Length)], 4)],
        };
        state.OwnedElementClassRoots[123] = new(1, 3708);
        state.OwnedElementClassRoots[456] = new(1, 3708);

        RvtFileReader.RecordFramedRoots(state);

        Assert.Equal(new StairComponentSource.ElementClassRoot(1, 3708), state.OwnedElementClassRoots[123]);
        Assert.Equal(new StairComponentSource.ElementClassRoot(1, 3708), state.OwnedElementClassRoots[456]);
        Assert.False(state.WalkedElementClassRoots.ContainsKey(456));
    }

    [Fact]
    public void TheBlockParser_ReadsTheRecordsOfTheProjectBlock_EvenAcrossSegments_AndNotTheBlocksOfAFamilyDocument()
    {
        // the project's record of element 123 runs into the next segment; behind it a block of element 456 in the document of a loaded
        // family, which the framing does not list as a record of the project
        byte[] record = Frame(3708), family = Frame(157);
        BitConverter.GetBytes(456u).CopyTo(family, 0);
        byte[] stream = [.. record, .. family];
        var state = new ParsingState
        {
            FramedPartitions = [new PartitionFraming.Framed([stream[..10], stream[10..]], [new(102, 123, 0, record.Length)], 4)],
        };

        RvtFileReader.ParseFramedBlocks(state, collectBlockOnlyIds: true, []);

        Assert.Equal(1, state.BlockClassInventory[3708].Count);
        Assert.False(state.BlockClassInventory.ContainsKey(157));
        Assert.Equal([123u], state.BlockOnlyIds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CrossingGeometryUsesOnlyItsOwnBytesAndLeavesContiguousGeometryQueued(bool storeSegments)
    {
        var contiguous = Frame(2007);
        var large = new byte[144];
        Frame(2006).CopyTo(large, 0);
        byte[] signature = [0xFF, 0xFF, 0xFF, 0xFF, 0xB5, 0x0B, 1, 0, 0, 0];
        signature.CopyTo(large, 92);
        BitConverter.GetBytes(4).CopyTo(large, 110);
        System.Text.Encoding.Unicode.GetBytes("East").CopyTo(large, 114);
        var small = Frame(2007);
        BitConverter.GetBytes(456u).CopyTo(large, 0);
        BitConverter.GetBytes((uint)(large.Length - 16)).CopyTo(large, 8);
        BitConverter.GetBytes((uint)(large.Length - 16)).CopyTo(large, large.Length - 4);
        BitConverter.GetBytes(789u).CopyTo(small, 0);
        using var scratch = new MemoryStream();
        var segments = new PartitionChunks(storeSegments ? new PartitionChunks.Backing(scratch) : null)
        {
            contiguous, large[..20], Array.Empty<byte>(), large[20..], small[..24], small[24..],
        };
        var state = new ParsingState
        {
            AllKnownIds = [123, 456, 789],
            Chunks = segments,
            FramedPartitions = [new PartitionFraming.Framed(segments,
                [new(102, 123, 0, contiguous.Length), new(102, 456, contiguous.Length, large.Length),
                 new(102, 789, contiguous.Length + large.Length, small.Length)], 4)],
        };
        var pending = new List<BlockParser.PendingGRep>();

        RvtFileReader.ParseFramedBlocks(state, collectBlockOnlyIds: true, pending);

        var job = Assert.Single(pending);
        if (storeSegments)
        {
            Assert.Empty(job.Chunk);
            Assert.Equal(contiguous, job.Stored!.Value.Read().Data);
        }
        else Assert.Same(contiguous, job.Chunk);
        Assert.Equal("East", state.ViewNames[456]);
        Assert.False(state.ViewNames.ContainsKey(789));
        Assert.Equal(2, state.BlockClassInventory[2007].Count);
        Assert.Equal(1, state.BlockClassInventory[2006].Count);
    }

    [Fact]
    public void FramedBlockReplayCollectsStringsAndViewNamesForNewOwners()
    {
        byte[] first = Frame(3708);
        byte[] signature = [0xFF, 0xFF, 0xFF, 0xFF, 0xB5, 0x0B, 1, 0, 0, 0];
        signature.CopyTo(first, 16);
        BitConverter.GetBytes(4).CopyTo(first, 34);
        System.Text.Encoding.Unicode.GetBytes("East").CopyTo(first, 38);
        byte[] second = (byte[])first.Clone();
        BitConverter.GetBytes(456u).CopyTo(second, 0);
        var state = new ParsingState
        {
            AllKnownIds = [123],
            FramedPartitions = [new PartitionFraming.Framed([first, second],
                [new(102, 123, 0, first.Length), new(102, 456, first.Length, second.Length)], 4)],
        };

        RvtFileReader.ParseFramedBlocks(state, collectBlockOnlyIds: true, []);
        Assert.Equal("East", state.ViewNames[123]);
        Assert.False(state.ElemStrings.ContainsKey(456));
        Assert.False(state.ViewNames.ContainsKey(456));

        state.AllKnownIds.UnionWith(state.BlockOnlyIds);
        RvtFileReader.ParseFramedBlocks(state, collectBlockOnlyIds: false, [], repeatOfFirstPass: true);
        Assert.Contains("East", state.ElemStrings[123]);
        Assert.Equal(state.ElemStrings[123], state.ElemStrings[456]);
        Assert.Equal("East", state.ViewNames[456]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FramedBlockReplayKeepsFirstFamilyDefaultsAndStillQueuesFamilyCuts(bool storeSegments)
    {
        static byte[] Symbol(uint owner, int value, string name)
        {
            var bytes = new byte[448];
            using var writer = new BinaryWriter(new MemoryStream(bytes));
            writer.Write(owner); writer.Write(0); writer.Write(bytes.Length - 16); writer.Write(0x0725);
            writer.Write(name.Length); writer.Write(System.Text.Encoding.Unicode.GetBytes(name));
            writer.Write(-1); writer.Write(0x0EB6); writer.Write(new byte[6]); writer.Write(-1); writer.Write(100001);
            writer.BaseStream.Position = 96;
            writer.Write((double)value); writer.Write(-1); writer.Write(100002);
            writer.BaseStream.Position = 160;
            writer.Write(-1); writer.Write(100003); writer.Write(value); writer.Write(1);
            writer.BaseStream.Position = 224;
            writer.Write(value); writer.Write(100004); writer.Write(new byte[12]); writer.Write(-1);
            writer.BaseStream.Position = bytes.Length - 4;
            writer.Write(bytes.Length - 16);
            return bytes;
        }

        var first = Symbol(123, 700, "first");
        var later = Symbol(123, 800, "later");
        var added = Symbol(456, 900, "added");
        // The crossing frame contributes defaults, but only contiguous frames can queue cuts.
        using var scratch = new MemoryStream();
        var segments = new PartitionChunks(storeSegments ? new PartitionChunks.Backing(scratch) : null);
        foreach (var bytes in new[] { first[..32], first[32..], later, added }) segments.Add(bytes);
        var state = new ParsingState
        {
            AllKnownIds = [123],
            Chunks = segments,
            FramedPartitions = [new PartitionFraming.Framed(segments,
                [new(102, 123, 0, first.Length), new(102, 123, first.Length, later.Length),
                 new(102, 456, first.Length + later.Length, added.Length)], 4)],
        };
        RvtFileReader.ParseFramedBlocks(state, collectBlockOnlyIds: true, []);
        Assert.False(state.FamilySymbolBlockStrings.ContainsKey(456));

        state.AllKnownIds.UnionWith(state.BlockOnlyIds);
        var pending = new List<BlockParser.PendingGRep>();
        RvtFileReader.ParseFramedBlocks(state, collectBlockOnlyIds: false, pending, repeatOfFirstPass: true);

        Assert.Equal([123u, 456u], pending.Select(job => job.Eid));
        Assert.All(pending, job => Assert.True(job.IsFamilyCut));
        foreach (var job in pending)
        {
            var expected = job.Eid == 123 ? later : added;
            if (storeSegments)
            {
                Assert.Empty(job.Chunk);
                var (bytes, start) = job.Stored!.Value.Read();
                Assert.Equal(expected, bytes.AsSpan(start, expected.Length).ToArray());
            }
            else Assert.Same(expected, job.Chunk);
        }
        Assert.Equal("first", state.FamilySymbolBlockStrings[123][100001]);
        Assert.Equal("added", state.FamilySymbolBlockStrings[456][100001]);
        foreach (var (owner, value) in new[] { (123u, 700), (456u, 900) })
        {
            Assert.Equal((double)value, state.FamilySymbolBlockDoubles[owner][100002]);
            Assert.Equal(value, state.FamilySymbolBlockInts[owner][100003]);
            Assert.Equal(value, state.FamilySymbolBlockElemIds[owner][100004]);
        }
    }

    [Fact]
    public void FramedBlockReplayUsesRecordReferencesForPlacementsAndScansNewOwners()
    {
        static byte[] Instance(uint owner, int symbol)
        {
            var bytes = new byte[120];
            BitConverter.GetBytes(owner).CopyTo(bytes, 0);
            BitConverter.GetBytes(bytes.Length - 16).CopyTo(bytes, 8);
            BitConverter.GetBytes(0x0702).CopyTo(bytes, 12);
            foreach (int offset in new[] { 16, 48, 80 }) BitConverter.GetBytes(1d).CopyTo(bytes, offset);
            BitConverter.GetBytes(symbol).CopyTo(bytes, 112);
            BitConverter.GetBytes(bytes.Length - 16).CopyTo(bytes, 116);
            return bytes;
        }

        var state = new ParsingState
        {
            AllKnownIds = [123, 789],
            Records = new() { [123] = new() { References = [789] }, [789] = new() { References = [123] } },
            FramedPartitions = [new PartitionFraming.Framed(
                [Instance(123, 456), Instance(123, 789), Instance(789, 456), Instance(456, 123)],
                [new(102, 123, 0, 120), new(102, 123, 120, 120), new(102, 789, 240, 120), new(102, 456, 360, 120)], 4)],
        };
        RvtFileReader.ParseFramedBlocks(state, collectBlockOnlyIds: true, []);
        Assert.Equal(789, Assert.Single(state.FamilyInstanceTransforms).Value.SymbolId);

        state.AllKnownIds.UnionWith(state.BlockOnlyIds);
        RvtFileReader.ParseFramedBlocks(state, collectBlockOnlyIds: false, [], repeatOfFirstPass: true);
        Assert.Equal(789, state.FamilyInstanceTransforms[123].SymbolId);
        Assert.False(state.FamilyInstanceTransforms.ContainsKey(789));
        Assert.Equal(123, state.FamilyInstanceTransforms[456].SymbolId);
    }

    [Fact]
    public void ParseBlocks_OfAFileReadByItsFraming_TakesThePartitionRecords_AndScansOnlyTheOtherChunks()
    {
        // the partition chunk holds the project's record of element 123 and behind it a block of element 456 in the document of a loaded
        // family; the chunk of Global, which has no framing, holds a block of element 789
        byte[] record = Frame(3708), family = Frame(157), global = Frame(2000);
        BitConverter.GetBytes(456u).CopyTo(family, 0);
        BitConverter.GetBytes(789u).CopyTo(global, 0);
        byte[] partition = [.. record, .. family];
        var state = new ParsingState
        {
            AllKnownIds = [123, 789],
            Chunks = [partition, global],
            RecordChunks = [partition],
            NonRecordChunks = [global],
            PartitionChunkCount = 1,
            FramedPartitions = [new PartitionFraming.Framed([partition], [new(102, 123, 0, record.Length)], 4)],
        };

        RvtFileReader.ParseBlocks(state, null);

        Assert.Equal(1, state.BlockClassInventory[3708].Count);
        Assert.False(state.BlockClassInventory.ContainsKey(157));
        Assert.Equal(1, state.BlockClassInventory[2000].Count);
    }

    [Fact]
    public void AFileWithItsOwnClassSchema_IsReadByItsFraming_OnlyInTheRevit2022View()
    {
        var framed = new PartitionFraming.Framed([[]], [], 4);
        var state = new ParsingState { WideSchema = new FileSchema(new SchemaDocument()), FramedPartitions = [framed] };
        Assert.False(state.ReadsFramedRecords);
        state.R22View = true;
        Assert.True(state.ReadsFramedRecords);
        state.FramedPartitions = [framed, null];
        Assert.False(state.ReadsFramedRecords);
    }

    [Fact]
    public void ParseBlocks_InTheRevit2022View_ReadsTheBlockBehindAHeaderLikeRunOfAnUnknownElement()
    {
        // a byte run that looks like the block of element 999, which the element table does not list, lies in front of the record of
        // element 123; the rewritten partition chunk is the one the transcoder wrote, the framed record lies in its own segment
        byte[] run = Frame(3708), record = Frame(3708);
        BitConverter.GetBytes(999u).CopyTo(run, 0);
        byte[] partition = [.. run, .. record];
        var state = new ParsingState
        {
            WideSchema = new FileSchema(new SchemaDocument()),
            R22View = true,
            AllKnownIds = [123],
            Chunks = [partition],
            RecordChunks = [partition],
            PartitionChunkCount = 1,
            FramedPartitions = [new PartitionFraming.Framed([record], [new(102, 123, 0, record.Length)], 4)],
        };

        RvtFileReader.ParseBlocks(state, null);

        Assert.Equal(1, state.BlockClassInventory[3708].Count);
        Assert.DoesNotContain(999u, state.BlockOnlyIds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ParseBlocks_KeepsTheLegacyScanOrderWithScratchSegments(bool storeSegments)
    {
        byte[] known = Frame(0x07D7), discovered = Frame(0x07D7);
        BitConverter.GetBytes(456u).CopyTo(discovered, 0);
        using var scratch = new MemoryStream();
        var segments = new PartitionChunks(storeSegments ? new PartitionChunks.Backing(scratch) : null);
        segments.Add(known);
        segments.Add(discovered);
        var state = new ParsingState
        {
            AllKnownIds = [123],
            Chunks = segments,
            NonRecordChunks = segments,
        };

        RvtFileReader.ParseBlocks(state, null);

        Assert.Equal([456u], state.BlockOnlyIds);
        Assert.Equal(4, state.BlockClassInventory[0x07D7].Count);
        Assert.Equal(storeSegments ? known.Length + discovered.Length : 0, scratch.Length);
    }

    [Fact]
    public void PendingGeometryUsesTheExactRecordAfterAShorterSegmentReusesTheBuffer()
    {
        var first = Frame(0x07D7);
        var last = Frame(0x07D6);
        BitConverter.GetBytes(456u).CopyTo(last, 0);
        first[16] = 13;
        last[16] = 27;
        using var scratch = new MemoryStream();
        var segments = new PartitionChunks(new PartitionChunks.Backing(scratch));
        segments.Add([0, 0, 0, 0, .. first]);
        segments.Add([0, .. last]);
        var state = new ParsingState
        {
            Chunks = segments, AllKnownIds = [123, 456], CollectBlockClassInventory = true,
            FramedPartitions = [new PartitionFraming.Framed(segments,
                [new(103, 123, 4, first.Length), new(103, 456, 5 + first.Length, last.Length)], 4)],
        };
        var pending = new List<BlockParser.PendingGRep>();

        RvtFileReader.ParseFramedBlocks(state, collectBlockOnlyIds: false, pending);

        Assert.Equal([123u, 456u], pending.Select(p => p.Eid));
        Assert.Equal(13, state.BlockClassInventory[0x07D7].SampleData![0]);
        Assert.Equal(27, state.BlockClassInventory[0x07D6].SampleData![0]);
        Assert.All(pending, p => Assert.Empty(p.Chunk));
        Assert.Equal(first, pending[0].Stored!.Value.Read().Data);
        Assert.Equal(last, pending[1].Stored!.Value.Read().Data);
    }

    [Fact]
    public void FramedClassCountIncludesAnOwnedRootWithAMismatchedHeader()
    {
        var first = Frame(3708);
        var second = Frame(157);
        BitConverter.GetBytes(456u).CopyTo(second, 0);
        var state = new ParsingState
        {
            ElemRecOwningElementIds = new() { [123] = -1 },
            FramedPartitions = [new PartitionFraming.Framed([first, second],
                [new(102, 123, 0, first.Length, 3708), new(102, 123, first.Length, second.Length, 157)], 4)],
        };

        RvtFileReader.RecordFramedRoots(state);

        Assert.Equal(new StairComponentSource.ElementClassRoot(2, null), state.OwnedElementClassRoots[123]);
        Assert.Equal(state.OwnedElementClassRoots[123], state.WalkedElementClassRoots[123]);
        Assert.Equal(3708, state.ElemClassIdx[123]);
    }

    [Theory]
    [InlineData(true, 3524, -2000011)]
    [InlineData(false, 1913, -2000032)]
    public void PartialFramingOnlySeedsClassHintsFromMatchingRoots(bool matchingOwner, ushort expectedClass, int expectedCategory)
    {
        byte[] wall = Frame(3524), floor = Frame(1913);
        if (!matchingOwner) BitConverter.GetBytes(999).CopyTo(wall, 50);
        const uint size = 2_000_000;
        Array.Resize(ref wall, (int)size + 16);
        BitConverter.TryWriteBytes(wall.AsSpan(8), size);
        BitConverter.TryWriteBytes(wall.AsSpan(wall.Length - 4), size);
        // The wall is framed but unavailable to the scan. The floor is in the
        // readable bytes of a partition that could not be framed.
        var state = new ParsingState
        {
            AllKnownIds = [123],
            ElemRecOwningElementIds = new() { [123] = -1 },
            Chunks = [wall, [.. floor, .. floor]],
            FramedPartitions = [new PartitionFraming.Framed([wall], [new(102, 123, 0, wall.Length)], 4), null],
        };

        RvtFileReader.RunTfStreamWalk(state);
        var element = new Element { Id = 123, CategoryId = -2000032 };
        ElementBuilder.PostProcess(new RevitFileInfo { Elements = [element] }, state);

        Assert.Equal(expectedClass, state.ElemClassIdx[123]);
        Assert.Equal(matchingOwner ? expectedClass : (ushort?)null, state.WalkedElementClassRoots[123].ClassId);
        Assert.Equal(expectedCategory, element.CategoryId);
    }

    [Theory]
    [InlineData(2, false, true)]
    [InlineData(2, true, true)]
    [InlineData(1, false, false)]
    public void AFullyFramedFileSeedsTheClassHintFromItsProjectRecordsBeforeTheScan(int copies, bool largeCopies, bool tableOwner)
    {
        // A family block of the same id comes first in the stream: the scan must not decide the class of the element.
        byte[] family = Frame(1913);
        var framed = new List<PartitionFraming.Framed?>();
        for (int copy = 0; copy < copies; copy++)
        {
            byte[] wall = Frame(3524);
            if (largeCopies)
            {
                const uint size = 2_000_000;
                Array.Resize(ref wall, (int)size + 16);
                BitConverter.TryWriteBytes(wall.AsSpan(8), size);
                BitConverter.TryWriteBytes(wall.AsSpan(wall.Length - 4), size);
            }
            framed.Add(new PartitionFraming.Framed([wall], [new(102, 123, 0, wall.Length)], 4));
        }
        var state = new ParsingState { AllKnownIds = [123], Chunks = [family], FramedPartitions = framed };
        if (tableOwner) state.ElemRecOwningElementIds = new() { [123] = -1 };

        RvtFileReader.RunTfStreamWalk(state);
        var element = new Element { Id = 123, CategoryId = -2000011 };
        ElementBuilder.PostProcess(new RevitFileInfo { Elements = [element] }, state);

        Assert.Equal(3524, state.ElemClassIdx[123]);
        Assert.Equal(-2000011, element.CategoryId);
        // the own class is still only read from a unique, verified root
        Assert.Equal(copies == 1 && tableOwner ? (ushort?)3524 : null, state.WalkedElementClassRoots.GetValueOrDefault(123u)?.ClassId);
    }

    [Fact]
    public void FramedScheduleRecoveryKeepsTheSourceRecordLocation()
    {
        byte[] schedule = Frame(1012);
        using var scratch = new MemoryStream();
        var segments = new PartitionChunks(new PartitionChunks.Backing(scratch));
        segments.Add(schedule[..15]);
        segments.Add(schedule[15..]);
        var item = new PartitionFraming.ProjectItem(102, 123, 0, schedule.Length);
        var frame = new PartitionFraming.Framed(segments, [item], 4);
        var state = new ParsingState { AllKnownIds = [123], FramedPartitions = [frame] };
        var deferred = new List<(PartitionFraming.Framed Frame, PartitionFraming.ProjectItem Item, ushort Class, uint Owner)>();

        RvtFileReader.RecordFramedRoots(state, deferred);

        var source = Assert.Single(deferred);
        Assert.Same(frame, source.Frame);
        Assert.Equal(item, source.Item);
        Assert.Equal((1012, 123u), ((int)source.Class, source.Owner));
        Assert.Equal(schedule.Length, scratch.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheGeometryOfARecordThatRunsIntoTheNextSegmentOrIsOverTheSizeLimit_IsNotDecoded(bool storeSegments)
    {
        byte[] crossing = Frame(0x07D7), whole = Frame(0x07D7);
        BitConverter.GetBytes(456u).CopyTo(whole, 0);
        // [owner][checksum][size][class][data][size] with data over the limit of the scan
        uint size = BlockParser.MaxBlockSize + 4;
        byte[] large = new byte[16 + size];
        BitConverter.GetBytes(789u).CopyTo(large, 0);
        BitConverter.GetBytes(size).CopyTo(large, 8);
        BitConverter.GetBytes((ushort)0x07D7).CopyTo(large, 12);
        BitConverter.GetBytes(size).CopyTo(large, 16 + (int)size - 4);
        byte[] stream = [.. crossing, .. whole, .. large];
        using var scratch = new MemoryStream();
        var segments = new PartitionChunks(storeSegments ? new PartitionChunks.Backing(scratch) : null);
        segments.Add(stream[..10]);
        segments.Add(stream[10..]);
        var state = new ParsingState
        {
            AllKnownIds = [123, 456, 789],
            Chunks = segments,
            FramedPartitions = [new PartitionFraming.Framed(segments,
                [new(103, 123, 0, crossing.Length), new(103, 456, crossing.Length, whole.Length),
                 new(103, 789, crossing.Length + whole.Length, large.Length)], 4)],
        };
        var pending = new List<BlockParser.PendingGRep>();

        RvtFileReader.ParseFramedBlocks(state, collectBlockOnlyIds: true, pending);

        Assert.Equal(3, state.BlockClassInventory[0x07D7].Count);
        Assert.Equal([456u], pending.Select(p => p.Eid));
        if (storeSegments)
        {
            Assert.Equal(stream.Length, scratch.Length);
            var job = Assert.Single(pending);
            Assert.Empty(job.Chunk);
            var (data, start) = job.Stored!.Value.Read();
            Assert.Equal(0, start);
            Assert.Equal(whole, data);
        }
    }

    // The same geometry takes more bytes in a file that stores its identifiers in eight bytes than in the layout of Revit 2022.
    [Theory]
    [InlineData(false, 1, 0, true)]
    [InlineData(false, 1, 4, false)]
    [InlineData(true, 1, 4, true)]
    [InlineData(true, 2, 0, true)]
    [InlineData(true, 2, 4, false)]
    public void TheSizeLimitOfFramedGeometry_AllowsForTheIdentifiersOfAFileReadByItsOwnLayout(bool ownLayout, uint limits, uint over, bool decoded)
    {
        uint size = limits * BlockParser.MaxBlockSize + over;
        byte[] block = new byte[16 + size];
        BitConverter.GetBytes(789u).CopyTo(block, 0);
        BitConverter.GetBytes(size).CopyTo(block, 8);
        BitConverter.GetBytes((ushort)0x07D7).CopyTo(block, 12);
        BitConverter.GetBytes(size).CopyTo(block, block.Length - 4);
        var segments = new PartitionChunks(null);
        segments.Add(block);
        var state = new ParsingState
        {
            AllKnownIds = [789],
            Chunks = segments,
            FramedPartitions = [new PartitionFraming.Framed(segments, [new(103, 789, 0, block.Length)], 4)],
        };
        var pending = new List<BlockParser.PendingGRep>();

        using (ownLayout ? OwnLayoutTestSupport.UseFile(OwnLayoutTestSupport.Shipped(), 8) : null)
            RvtFileReader.ParseFramedBlocks(state, collectBlockOnlyIds: true, pending);

        Assert.Equal(decoded ? [789u] : [], pending.Select(p => p.Eid));
    }

    // TESTFILE.rvt is saved in five increments; reading it with and without the removal of the superseded copies changes the records around
    // the elements that one partition holds, but not their roots.
    [SkippableFact]
    public void TheClassOfAnElementHeldOnce_DoesNotDependOnTheRemovalOfOtherCopies()
    {
        string path = TestFiles.Find("TESTFILE.rvt");
        var (_, resolved) = new RvtFileReader(new RvtReaderOptions { ResolveCurrentCopies = true }).ReadWithState(path);
        var (_, everyCopy) = new RvtFileReader(new RvtReaderOptions { ResolveCurrentCopies = false }).ReadWithState(path);
        Assert.True(resolved.StaleCopiesRemoved);
        var heldOnce = everyCopy.WalkedElementClassRoots.Where(r => r.Value.BlockCount == 1).ToList();
        Assert.True(heldOnce.Count > 8000);
        Assert.All(heldOnce, r => Assert.Equal(r.Value, resolved.WalkedElementClassRoots[r.Key]));
        // the root of this arc wall is a record of the project's block that the stream walk does not reach
        Assert.Equal(new StairComponentSource.ElementClassRoot(1, 361), resolved.WalkedElementClassRoots[290112]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TextNoteType_UsesAnUnambiguousFramedRootWhenTheScanCannotAnchor(bool duplicate)
    {
        const ushort textNote = 3971;
        const int style = 456;
        byte[] prefix = Frame(textNote)[..^4];
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(prefix);
        writer.Write(new byte[3 * sizeof(uint) + 13 * sizeof(double)]); // text fragments, optional pointers, and dimensions
        writer.Write(style);
        writer.Write(new byte[4 * sizeof(uint) + 3 + sizeof(uint)]); // flags, attachment, leaders, and extension points
        var size = (uint)stream.Length - 12;
        writer.Write(size);
        byte[] block = stream.ToArray();
        BitConverter.GetBytes(size).CopyTo(block, 8);

        byte[] chunk = [.. block, .. new byte[16]];
        var frame = new PartitionFraming.Framed([chunk], [new(102, 123, 0, block.Length)], 4, 2);
        var state = new ParsingState
        {
            AllKnownIds = [123, style],
            ElemRecOwningElementIds = new Dictionary<uint, int> { [123] = -1 },
            Chunks = [chunk],
            FramedPartitions = duplicate ? [frame, frame with { Partition = 3 }] : [frame],
            StaleCopiesRemoved = true,
        };

        RvtFileReader.RunTfStreamWalk(state);

        if (duplicate) Assert.False(state.NativeParams.ContainsKey(123));
        else Assert.Equal(style, NativeTypePointers.Of(textNote, state.NativeParams[123]));
    }

    [Theory]
    [InlineData(1794, -2002000, true, false)]
    [InlineData(1794, -2000150, true, false)]
    [InlineData(3061, -2003101, true, false)]
    [InlineData(1794, -2003101, false, false)]
    [InlineData(1794, -2000150, false, true)]
    public void CategoryComesFromTheCompatibleCurrentProjectHeader(
        ushort rootClass, int category, bool accepted, bool conflictingHeader)
    {
        byte[] root = Frame(rootClass);
        byte[] Header(int value)
        {
            var header = new byte[22];
            BitConverter.GetBytes(123u).CopyTo(header, 0);
            BitConverter.GetBytes(10u).CopyTo(header, 4);
            BitConverter.GetBytes((ushort)0x053C).CopyTo(header, 8);
            BitConverter.GetBytes(value).CopyTo(header, 14);
            BitConverter.GetBytes(10u).CopyTo(header, 18);
            return header;
        }

        byte[] header = Header(category);
        var frame = new PartitionFraming.Framed([[.. header, .. root]],
            [new(101, 123, 0, header.Length), new(102, 123, header.Length, root.Length)], 4, 2);
        byte[] other = Header(-2000700);
        var conflict = new PartitionFraming.Framed([other], [new(101, 123, 0, other.Length)], 4, 3);
        var state = new ParsingState
        {
            AllKnownIds = [123],
            ElemRecOwningElementIds = new() { [123] = -1 },
            FramedPartitions = conflictingHeader ? [frame, conflict] : [frame],
            StaleCopiesRemoved = true,
        };
        var element = new Element { Id = 123 };

        RvtFileReader.RunTfStreamWalk(state);
        ElementBuilder.PostProcess(new RevitFileInfo { Elements = [element] }, state);

        Assert.Equal(accepted ? (int?)category : null, state.CurrentFramedCategories.GetValueOrDefault(123u));
        if (accepted)
        {
            Assert.Equal(category, element.CategoryId);
            Assert.Equal(category, element.Parameters.Single(p => p.Id == -1140362).Value);
        }
    }

    private static uint Size(byte[] bytes) => BitConverter.ToUInt32(bytes, 8);

    private static void Reject(byte[] bytes, ushort cls)
    {
        Assert.False(TfBlockDeserializer.TryExtractOwnElementClass(bytes, 0, Size(bytes), cls, out int owner));
        Assert.Equal(-1, owner);
    }

    private static byte[] Frame(ushort cls)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(123u); writer.Write(0u); writer.Write(0u); writer.Write(cls);
        for (int index = 0; index < 6; index++) writer.Write(0u);
        writer.Write(0u); // constraints
        writer.Write(0u); // cell list
        writer.Write(1u); // project document
        writer.Write(123);
        for (int index = 1; index < 8; index++) writer.Write(-1);
        writer.Write(new byte[3]);
        uint size = (uint)stream.Length - 12;
        writer.Write(size);
        stream.Position = 8; writer.Write(size);
        return stream.ToArray();
    }

    [Fact]
    public void ParameterRootPreservesBaseIdsFlagsAndRejectsATruncatedScalarTail()
    {
        byte[] frame = Frame(37);
        const int scalarBytes = 8 * sizeof(int) + 3;
        int start = frame.Length - sizeof(uint) - scalarBytes;
        for (int i = 0; i < 8; i++)
            BitConverter.TryWriteBytes(frame.AsSpan(start + i * sizeof(int)), -111 - i);
        frame[^5] = 0xA5;

        var root = Assert.IsType<TfBlockDeserializer.NativeParams>(TfBlockDeserializer.ExtractParams(frame, 0, Size(frame), 37));
        Assert.Equal(-111, root.Fields["m_id"]);
        Assert.Equal(-112, root.Fields["m_assocLevelId"]);
        Assert.Equal(-112, root.Fields["37:m_assocLevelId"]);
        Assert.Equal(-116, root.Fields["37:m_createdPhaseId"]);
        Assert.Equal(-117, root.Fields["m_demolishedPhaseId"]);
        Assert.Equal(0xA5, root.Fields["37:m_dummy"]);

        for (int missing = 1; missing <= scalarBytes; missing++)
        {
            var truncated = (byte[])frame.Clone();
            uint size = Size(frame) - (uint)missing;
            BitConverter.TryWriteBytes(truncated.AsSpan(8), size);
            BitConverter.TryWriteBytes(truncated.AsSpan(12 + (int)size), size);
            Assert.Null(TfBlockDeserializer.ExtractParams(truncated, 0, size, 37));
        }
    }
}
