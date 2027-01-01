using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;
using static RvtIO.Parsing.TfBlockDeserializer;

namespace RvtIO.Tests;

public class BrowserParameterBatchTests
{
    [Theory]
    [InlineData("ok")]
    [InlineData("submit")]
    [InlineData("truncated")]
    public void QueuedSystemRootsMatchScalarReadsIncludingSkippedAndIncompleteBlocks(string mode)
    {
        var state = new ParsingState();
        var scalar = new ParsingState();
        using var queue = new Queue(mode, hostRows: true);
        var batches = new RvtFileReader.TfNativeBlocks(state, new TfStreamWalker.SegmentSources(), queue);
        void Add(byte[] block, uint? walkerOwner = null)
        {
            uint owner = walkerOwner ?? BitConverter.ToUInt32(block);
            uint size = BitConverter.ToUInt32(block, 8);
            ushort cls = BitConverter.ToUInt16(block, 12);
            RvtFileReader.RecordSystemTypeRoot(scalar, block, 0, size, cls, owner);
            RvtFileReader.RecordSystemOccurrenceTypeId(scalar, block, 0, size, cls, owner);
            batches.Add(block, 0, size, cls, owner, true);
            Array.Clear(block);
        }
        void Check()
        {
            Assert.Equal(scalar.SystemOccurrenceTypeIds.ToArray(), state.SystemOccurrenceTypeIds.ToArray());
            Assert.Equal(scalar.SystemTypeRoots.ToArray(), state.SystemTypeRoots.ToArray());
            Assert.Equal(scalar.MepTypeNames.ToArray(), state.MepTypeNames.ToArray());
        }

        Add(SystemTypeIdentityTests.Block(3524, "truncated_store"));
        Add(Convert.FromBase64String(MepCurveBlocks.PipeOccurrence));
        Add(Convert.FromBase64String(MepCurveBlocks.PipeType));
        Add(Convert.FromBase64String(MepCurveBlocks.CableTrayType));
        batches.Flush(drain: false);
        Add(Convert.FromBase64String(MepCurveBlocks.PipeOccurrence));
        Add(Convert.FromBase64String(MepCurveBlocks.PipeType));
        Add(Convert.FromBase64String(MepCurveBlocks.PipeOccurrence), walkerOwner: 725950);
        batches.Flush();
        Check();
        Assert.False(state.NativeParams[100].RootParameterStoresComplete);
        Assert.Equal(500, state.SystemOccurrenceTypeIds[100].TypeId);
        Assert.Equal(553634, state.SystemOccurrenceTypeIds[725949].TypeId);
        Assert.Equal(1, state.SystemTypeRoots[377386].Discriminator);

        // Parameter precedence has already picked these owners. Invalid or conflicting
        // later roots must still invalidate their identity, in the original stream order.
        Add(SystemTypeIdentityTests.Block(3524, "truncated"));
        byte[] damaged = Convert.FromBase64String(MepCurveBlocks.PipeOccurrence);
        damaged[^1] ^= 1;
        Add(damaged);
        Add(Convert.FromBase64String(MepCurveBlocks.CableTrayType), walkerOwner: 553634);
        batches.Flush();
        Check();
        Assert.Null(state.SystemOccurrenceTypeIds[725949].TypeId);
        Assert.Null(state.MepTypeNames[553634].Name);
        Assert.True(queue.Sent > 1);
        Assert.Equal(queue.Accepted, queue.Collected);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(4, false)]
    [InlineData(0, true)]
    [InlineData(4, true)]
    [InlineData(4, false, false)]
    public void HostRowsKeepCuttersSeparateFromTheOptionalStepSequence(int count, bool damagedPair, bool cutPair = true)
    {
        var (block, size) = TfBlockDeserializerGridTests.CreateCachedHostCutOutBlock(count, cutPair: cutPair);
        if (damagedPair)
        {
            size -= 16;
            BitConverter.GetBytes(size).CopyTo(block, 8);
            BitConverter.GetBytes(size).CopyTo(block, 12 + (int)size);
        }
        var state = new ParsingState();
        using var queue = new Queue("ok", hostRows: true);
        var batches = new RvtFileReader.TfNativeBlocks(state, new TfStreamWalker.SegmentSources(), queue);
        batches.Add(block, 0, size, 363, 42, true);
        Array.Clear(block);
        batches.Flush();

        Assert.True(queue.WroteValues);
        Assert.Equal(Enumerable.Range(2001, count).Select(id => (uint)id), state.HostCuttingElementIds[42]);
        if (damagedPair) Assert.False(state.HostCutOutSteps.ContainsKey(42));
        else
        {
            var steps = state.HostCutOutSteps[42];
            // the cut pair, and the cut-outs before it, can cut the host
            Assert.True(Assert.IsType<HostCutSteps>(steps).MayCutOutline);
            Assert.Equal(count + (cutPair ? 1 : 0), steps.Count);
            Assert.Equal(!cutPair, steps[^1].Cutout);
            Assert.Equal(cutPair ? 2005 : 2004, steps[^1].ElementId);
        }
    }

    [Theory]
    [InlineData("ok")]
    [InlineData("short-host")]
    [InlineData("host-count")]
    [InlineData("submit")]
    [InlineData("truncated")]
    public void WallAttachmentsFollowTheWholeBatchAndCountSkippedRoots(string mode)
    {
        var state = new ParsingState();
        using var queue = new Queue(mode, hostRows: true, editWall: true);
        var batches = new RvtFileReader.TfNativeBlocks(state, new TfStreamWalker.SegmentSources(), queue);
        void Add(byte[] block, uint owner)
        {
            batches.Add(block, 0, BitConverter.ToUInt32(block, 8), BitConverter.ToUInt16(block, 12), owner, true);
            Array.Clear(block);
        }

        const uint id = 506386;
        Add(Block(1200, 1), 1200);
        Add(Convert.FromBase64String(WallTopAttachmentTests.TopAttachedWall), id);
        batches.Flush();
        var top = state.WallJoinedToTop[id];
        Assert.Equal(1, top.BlockCount);
        Assert.Equal(mode != "ok", top.JoinedToTop);
        Assert.Equal(mode == "ok", top.JoinedToBase);
        if (mode == "ok") Assert.Null(top.Targets);
        else Assert.Equal(new[] { 243274 }, top.Targets);
        Assert.Empty(state.WallEndJoins[id].Joins!);

        Add(Convert.FromBase64String(WallTopAttachmentTests.TopAttachedWall), id);
        Add(Convert.FromBase64String(WallTopAttachmentTests.TopAttachedWall), id + 1);
        batches.Flush();
        Assert.Equal(2, state.WallJoinedToTop[id].BlockCount);
        Assert.Null(state.WallJoinedToTop[id].Targets);
        Assert.Null(state.WallJoinedToTop[id].JoinedToTop);
        Assert.Equal(2, state.WallEndJoins[id].BlockCount);
        Assert.Null(state.WallEndJoins[id].Joins);
        Assert.Null(state.WallJoinedToTop[id + 1].JoinedToTop);
        Assert.Null(state.WallEndJoins[id + 1].Joins);
        Assert.Equal(1, state.WallEndJoinFailures["owner"]);
        Assert.Equal(queue.Accepted, queue.Collected);
    }

    [Theory]
    [InlineData("ok")]
    [InlineData("alternate")]
    [InlineData("submit")]
    [InlineData("empty")]
    [InlineData("truncated")]
    [InlineData("index")]
    [InlineData("count")]
    [InlineData("short-row")]
    [InlineData("string-length")]
    [InlineData("duplicate")]
    [InlineData("merge")]
    public void QueuedOwnersFollowStreamOrderAndRootPrecedenceAfterWindowReuse(string mode)
    {
        var state = new ParsingState();
        using var queue = new Queue(mode);
        var batches = new RvtFileReader.TfNativeBlocks(state, new TfStreamWalker.SegmentSources(), queue);
        void Add(uint owner, bool root, byte enabled)
        {
            byte[] block = Block(owner, enabled);
            batches.Add(block, 0, BitConverter.ToUInt32(block, 8), 814, owner, root);
            Array.Clear(block); // the walk immediately reuses the window
        }
        Add(42, false, 0);
        Add(12, true, 1);
        Add(42, true, 1);
        batches.Flush(drain: false);
        Assert.Empty(state.NativeParams);
        Add(12, true, 0);
        Add(3, false, 1);
        batches.Flush();
        Assert.Equal(new uint[] { 42, 12, 3 }, state.NativeParams.Keys);
        foreach (var owner in state.NativeParams.Keys)
        {
            var fields = state.NativeParams[owner].Fields;
            Assert.True(fields.IsCompact);
            Assert.Equal(mode == "alternate" && owner == 12 ? 0 : 1, fields["308:m_enableAnalyticalModel"]);
        }
        Assert.True(state.NativeParamsFromRootClass.SetEquals([12, 42]));
        Assert.True(queue.Sent > 1);
        Assert.Equal(queue.Accepted, queue.Collected);
        if (mode == "ok") Assert.True(queue.WroteValues);
    }

    [Theory]
    [InlineData("ok")]
    [InlineData("replay")]
    public void QueuedPacketsDropOldBytesWhenTheNextBatchUsesFewerWorkers(string mode)
    {
        var state = new ParsingState();
        using var queue = new Queue(mode);
        var batches = new RvtFileReader.TfNativeBlocks(state, new TfStreamWalker.SegmentSources(), queue);
        foreach (uint[] owners in new uint[][] { [1, 2, 3, 4], [5], [6, 7] })
        {
            foreach (uint owner in owners)
            {
                byte[] block = Block(owner, (byte)(owner % 2));
                var window = new byte[13 + block.Length];
                block.CopyTo(window, 13);
                batches.Add(window, 13, BitConverter.ToUInt32(window, 21), 814, owner, true);
                Array.Clear(window);
            }
            batches.Flush(drain: false);
        }
        batches.Flush();

        Assert.Equal(5, queue.Sent);
        Assert.Equal(queue.Sent, queue.Collected);
        Assert.Equal(7, state.NativeParams.Count);
        var first = state.NativeParams[1].Fields;
        Assert.True(first.IsCompact);
        for (uint id = 1; id <= 7; id++)
        {
            var fields = state.NativeParams[id].Fields;
            Assert.Same(first.Layout, fields.Layout);
            Assert.Equal((int)(id % 2), fields["308:m_enableAnalyticalModel"]);
        }
        first["308:m_enableAnalyticalModel"] = 8;
        Assert.Equal(1, state.NativeParams[3].Fields["308:m_enableAnalyticalModel"]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(NativeFieldLayouts.MaxKeys)]
    [InlineData(NativeFieldLayouts.MaxKeys + 1)]
    public void ReplyFieldsKeepOrderAtTheLayoutLimit(int count)
    {
        var state = new ParsingState();
        using var queue = new Queue("fields", count);
        var batches = new RvtFileReader.TfNativeBlocks(state, new TfStreamWalker.SegmentSources(), queue);
        byte[] block = Block(42, 1);
        batches.Add(block, 0, BitConverter.ToUInt32(block, 8), 814, 42, true);
        batches.Flush();
        var fields = state.NativeParams[42].Fields;
        Assert.Equal(count <= NativeFieldLayouts.MaxKeys, fields.IsCompact);
        Assert.Equal(Enumerable.Range(0, count).Select(i => new KeyValuePair<string, int>(((char)('A' + i)).ToString(), i)),
            fields.ToArray());
    }

    [Fact]
    public void CompactFormatRejectsUnrepresentedMetadataIncludingExplicitDefaults()
    {
        static bool CanWrite(NativeParams values, ushort cls = 0)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            bool written = RvtFileReader.TryWriteBrowserParameterRow(writer, values, null, 0, true, false, cls);
            Assert.Equal(written, stream.Length != 0);
            return written;
        }

        Assert.True(CanWrite(new NativeParams { CellClasses = [2, 5] }));
        Assert.False(CanWrite(new NativeParams { ModelClipBoxEnabled = false }));
        Assert.False(CanWrite(new NativeParams { SitePropertyCurve = [] }));
        Assert.False(CanWrite(new NativeParams { PlanViewRangeOffsets = new double[5] }));
        Assert.False(CanWrite(new NativeParams { DimensionLine = ([0, 0, 0], [1, 0, 0]) }));
        Assert.False(CanWrite(new NativeParams { ViewHiddenElements = [1] }));
        Assert.False(CanWrite(new NativeParams { ExtensibleStorage = [] }));

        var line = new NativeParams { DimensionLine = ([0, 0, 0], [1, 0, 0]), DimensionReferences = [], DimensionValues = [] };
        Assert.False(CanWrite(line));
        Assert.False(CanWrite(line, 174));
        Assert.True(CanWrite(line, 2335));
        line.DimensionLabels = [];
        Assert.False(CanWrite(line, 2335));
        line.DimensionLabels = null;
        line.DimensionWitnessGaps = [];
        Assert.False(CanWrite(line, 2335));
        line.DimensionWitnessGaps = null;
        line.DimensionReferences.Add([0, 0]);
        Assert.False(CanWrite(line, 2335));
        line.DimensionReferences.Clear();
        line.DimensionAlternateFormat = Alternate;
        Assert.False(CanWrite(line, 2335));
        Assert.False(CanWrite(line, 174));
        Assert.False(CanWrite(new NativeParams { DimensionAlternateFormat = Alternate }));
    }

    private static readonly UnitFormatOption Alternate = new("length", "", "m²", 0.125, -3, 0, 1, 2, 3, 4, 255);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void QueuedDimensionsRetainExactCoordinatesAndFormatAlongsideReplayedOwners(bool empty)
    {
        var style = new NativeParams { DimensionAlternateFormat = Alternate };
        style.Fields.Add(Alternate.Spec, 17);
        var line = new NativeParams
        {
            DimensionLine = ([-0.0, 1.5, 2], [0, 1, 0]),
            DimensionReferences = empty ? [] : [[3, 4, 5], [6, 7, 8]],
            DimensionValues = empty ? [] : [double.Epsilon, -0.0],
        };
        line.Fields.Add(Alternate.Unit, 9);
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        var strings = new Dictionary<string, int>(StringComparer.Ordinal);
        writer.Write(~0);
        Assert.True(RvtFileReader.TryWriteBrowserParameterRow(writer, style, strings, 1, true, false, 174));
        Assert.True(RvtFileReader.TryWriteBrowserParameterRow(writer, line, strings, 2, true, false, 2335));

        var state = ApplyReply(output.ToArray(), 814, 174, 2335);
        Assert.Equal(1, state.NativeParams[1].Fields["308:m_enableAnalyticalModel"]);
        Assert.Equal(Alternate, state.NativeParams[2].DimensionAlternateFormat);
        Assert.Equal(17, state.NativeParams[2].Fields[Alternate.Spec]);
        var received = state.NativeParams[3];
        Assert.Equal(9, received.Fields[Alternate.Unit]);
        Assert.Equal(line.DimensionLine.Value.Origin.Select(BitConverter.DoubleToInt64Bits),
            received.DimensionLine!.Value.Origin.Select(BitConverter.DoubleToInt64Bits));
        Assert.Equal(line.DimensionLine.Value.Direction, received.DimensionLine.Value.Direction);
        Assert.Equal(line.DimensionReferences, received.DimensionReferences);
        Assert.Equal(line.DimensionValues.Select(BitConverter.DoubleToInt64Bits),
            received.DimensionValues!.Select(BitConverter.DoubleToInt64Bits));
        Assert.True(state.NativeParamsFromRootClass.SetEquals([1, 2, 3]));
    }

    [Theory]
    [InlineData("short")]
    [InlineData("references")]
    [InlineData("values")]
    [InlineData("class")]
    [InlineData("index")]
    public void InvalidDimensionReplyReplaysEarlierRowsToo(string damage)
    {
        var line = new NativeParams { DimensionLine = ([0, 0, 0], [1, 0, 0]), DimensionReferences = [], DimensionValues = [] };
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        var first = new NativeParams();
        first.Fields.Add("worker", 1);
        Assert.True(RvtFileReader.TryWriteBrowserParameterRow(writer, first, null, 0, true, false, 814));
        Assert.True(RvtFileReader.TryWriteBrowserParameterRow(writer, line, null, damage == "index" ? 2 : 1, true, false, 2335));
        var body = output.ToArray();
        if (damage == "short") body = body[..^1];
        if (damage == "references") BitConverter.TryWriteBytes(body.AsSpan(^8), int.MaxValue);
        if (damage == "values") BitConverter.TryWriteBytes(body.AsSpan(^4), -1);
        var state = ApplyReply(body, 814, damage == "class" ? (ushort)814 : (ushort)2335);
        Assert.Equal(1, state.NativeParams[1].Fields["308:m_enableAnalyticalModel"]);
    }

    // An answer names the keys of a layout once; the rows that share it give its number.
    [Fact]
    public void RowsOfOneAnswerShareTheKeysOfTheirLayout()
    {
        string[][] keys =
        [
            ["b", "a"], ["b", "a"], ["a", "b"], [], [.. Enumerable.Range(0, NativeFieldLayouts.MaxKeys + 1).Select(i => $"k{i}")],
            [.. Enumerable.Range(0, NativeFieldLayouts.MaxKeys).Select(i => $"k{i}")], [], ["a", "b"], ["b", "a"],
        ];
        var strings = new Dictionary<string, int>(StringComparer.Ordinal);
        var layouts = new RvtFileReader.SentLayouts();
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        for (int row = 0; row < keys.Length; row++)
        {
            var values = new NativeParams { Ints = { (1, row) } };
            for (int i = 0; i < keys[row].Length; i++) values.Fields.Add(keys[row][i], 1000 * row + i);
            values.DoubleFields.Add("b", row);
            long before = output.Length;
            Assert.True(RvtFileReader.TryWriteBrowserParameterRow(writer, values, strings, row, true, false, 814, layouts));
            if (row == 1) Assert.True(output.Length - before < before);
        }

        var state = ApplyReply(output.ToArray(), [.. Enumerable.Repeat((ushort)814, keys.Length)]);

        for (int row = 0; row < keys.Length; row++)
        {
            var read = state.NativeParams[(uint)row + 1];
            Assert.Equal(keys[row].Select((key, i) => new KeyValuePair<string, int>(key, 1000 * row + i)), read.Fields.ToArray());
            Assert.Equal((1, row), Assert.Single(read.Ints));
            Assert.Equal(row, read.DoubleFields["b"]);
        }
        Assert.Same(state.NativeParams[1].Fields.Layout, state.NativeParams[9].Fields.Layout);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(-3)]
    [InlineData(int.MaxValue)]
    public void AnAnswerWithAnUnknownLayoutIsReplayed(int token)
    {
        var values = new NativeParams();
        values.Fields.Add("worker", 1);
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        Assert.True(RvtFileReader.TryWriteBrowserParameterRow(writer, values, null, 0, true, false, 814));
        byte[] body = output.ToArray();
        // The count of fields stands before the only key, whose length is its own first number.
        int at = body.AsSpan().IndexOf(System.Text.Encoding.Unicode.GetBytes("worker")) - 2 * sizeof(int);
        Assert.Equal(1, BitConverter.ToInt32(body, at));
        BitConverter.TryWriteBytes(body.AsSpan(at), token);

        var fields = ApplyReply(body, 814).NativeParams[1].Fields;

        Assert.False(fields.ContainsKey("worker"));
        Assert.Equal(1, fields["308:m_enableAnalyticalModel"]);
    }

    private const ushort TextNote = 3971;

    [Fact]
    public void WorkerAnswersGiveEachOwnerItsOwnParameters()
    {
        var state = ReadWithDecoder(TextNoteAnswer, [1, 2, 3, 4, 5, 6]);

        for (uint owner = 1; owner <= 6; owner++)
            Assert.Equal(TextNoteStyle(owner), NativeTypePointers.Of(TextNote, state.NativeParams[owner]));
    }

    [Fact]
    public void AnAnswerToAnEarlierBatchIsNotApplied()
    {
        byte[]? earlier = null;

        var state = ReadWithDecoder((a, b, c, d) =>
        {
            byte[] answer = earlier ?? TextNoteAnswer(a, b, c, d);
            earlier = answer;
            return answer;
        }, [1, 2, 3, 4], [5, 6, 7, 8]);

        for (uint owner = 1; owner <= 8; owner++)
            Assert.Equal(TextNoteStyle(owner), NativeTypePointers.Of(TextNote, state.NativeParams[owner]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void AShortenedAnswerFailsTheRead(int kept)
    {
        Assert.Throws<InvalidDataException>(() => ReadWithDecoder((a, b, c, d) =>
        {
            using var output = new MemoryStream();
            using var writer = new BinaryWriter(output);
            foreach (byte[] input in new[] { a, b, c, d })
            {
                // An unused shard stays empty, as it was sent.
                byte[] answer = input.Length == 0 ? [] : RvtFileReader.DecodeBrowserParameterBatch(input);
                writer.Write(Math.Min(kept, answer.Length));
                writer.Write(answer.AsSpan(0, Math.Min(kept, answer.Length)));
            }
            writer.Flush();
            return output.ToArray();
        }, [1]));
    }

    [Fact]
    public void AnAnswerWithAnImpossibleLengthIsRejected()
    {
        Assert.Throws<InvalidDataException>(() => ReadWithDecoder((a, b, c, d) =>
        {
            byte[] answer = TextNoteAnswer(a, b, c, d);
            // The two optional lists of the first record are absent: two lengths of -1.
            int at = answer.AsSpan().IndexOf(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF });
            Assert.True(at >= 0);
            BitConverter.TryWriteBytes(answer.AsSpan(at), int.MaxValue);
            return answer;
        }, [1]));
    }

    private static ParsingState ReadWithDecoder(Func<byte[], byte[], byte[], byte[], byte[]> decoder, params uint[][] batches)
    {
        var state = new ParsingState();
        var blocks = new RvtFileReader.TfNativeBlocks(state, new TfStreamWalker.SegmentSources(), decoder: decoder);
        foreach (uint[] owners in batches)
        {
            foreach (uint owner in owners)
            {
                byte[] block = TextNoteBlock(owner);
                blocks.Add(block, 0, BitConverter.ToUInt32(block, 8), TextNote, owner, root: true);
            }
            blocks.Flush();
        }
        return state;
    }

    // The answers of four workers, each one framed by its length; a shard that was not sent is answered by nothing.
    private static byte[] TextNoteAnswer(byte[] a, byte[] b, byte[] c, byte[] d)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        foreach (byte[] input in new[] { a, b, c, d })
        {
            byte[] answer = input.Length == 0 ? [] : RvtFileReader.DecodeBrowserParameterBatch(input);
            writer.Write(answer.Length);
            writer.Write(answer);
        }
        writer.Flush();
        return output.ToArray();
    }

    private static int TextNoteStyle(uint owner) => 1000 + (int)owner;

    // The root block of a text note: its element base, then its own fields with the id of its type.
    private static byte[] TextNoteBlock(uint owner)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(owner); writer.Write(0u); writer.Write(0u); writer.Write(TextNote);
        for (int index = 0; index < 6; index++) writer.Write(0u);
        writer.Write(0u); // constraints
        writer.Write(0u); // cell list
        writer.Write(1u); // project document
        writer.Write(owner);
        for (int index = 1; index < 8; index++) writer.Write(-1);
        writer.Write(new byte[3]);
        writer.Write(new byte[3 * sizeof(uint) + 13 * sizeof(double)]); // text fragments, optional pointers, and dimensions
        writer.Write(TextNoteStyle(owner));
        writer.Write(new byte[4 * sizeof(uint) + 3 + sizeof(uint)]); // flags, attachment, leaders, and extension points
        uint size = (uint)stream.Length - 12;
        writer.Write(size);
        stream.Position = 8;
        writer.Write(size);
        return stream.ToArray();
    }

    // A single worker supplies predecoded rows. Only replay reads the local cell.
    private static ParsingState ApplyReply(byte[] body, params ushort[] classes)
    {
        var state = new ParsingState();
        using var queue = new ReplyQueue(body, classes.Length);
        var batches = new RvtFileReader.TfNativeBlocks(state, new TfStreamWalker.SegmentSources(), queue);
        uint owner = 0;
        foreach (ushort cls in classes)
        {
            byte[] block = Block(++owner, 1);
            batches.Add(block, 0, BitConverter.ToUInt32(block, 8), cls, owner, true);
        }
        batches.Flush();
        return state;
    }

    // Answers the one shard with the rows of the test, between the number of the batch and the end mark with the blocks read.
    private sealed class ReplyQueue(byte[] rows, int blocks) : BrowserSourceGeometry.IQueue
    {
        private int number;
        public int Capacity => 1;
        public int Submit(Span<byte> packet)
        {
            number = BitConverter.ToInt32(packet);
            return 0;
        }

        public byte[] Collect(int ticket)
        {
            byte[] answer = [.. BitConverter.GetBytes(number), .. rows, .. BitConverter.GetBytes(int.MinValue), .. BitConverter.GetBytes(blocks)];
            return [.. BitConverter.GetBytes(answer.Length), .. answer, .. new byte[12]];
        }

        public void Dispose() { }
    }

    // ContentElemRecPointers with an AnalyticalSettingsCell in its deferred header.
    private static byte[] Block(uint owner, byte enabled)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        const uint size = 4 + 2 + 16 + 8 + 9 + 2;
        writer.Write(owner);
        writer.Write(0);
        writer.Write(size);
        writer.Write((ushort)814);
        writer.Write(44);
        writer.Write((ushort)308);
        writer.Write(new byte[16]);
        writer.Write(7);
        writer.Write(8);
        writer.Write(-1);
        writer.Write(1);
        writer.Write(enabled);
        writer.Write(size);
        return stream.ToArray();
    }

    private sealed class Queue(string mode, int fieldCount = 0, bool hostRows = false, bool editWall = false) : BrowserSourceGeometry.IQueue
    {
        private readonly Dictionary<int, byte[]> pending = [];
        public int Capacity => 2;
        public int Sent { get; private set; }
        public int Accepted { get; private set; }
        public int Collected { get; private set; }
        public bool WroteValues { get; private set; }
        public int Submit(Span<byte> packet)
        {
            int ticket = Sent++;
            if (ticket == 1 && mode == "submit") return -1;
            pending.Add(ticket, packet.ToArray());
            Accepted++;
            return ticket;
        }

        public byte[] Collect(int ticket)
        {
            Collected++;
            var packet = pending[ticket];
            // The second shard contains one cell. Change only the worker's copy of
            // its flag. The valid reply should win, a short row must use the original.
            if (ticket == 1 && mode is ("alternate" or "short-row")) packet[^5] = 0;
            if (editWall && ticket == 0)
            {
                // Change only the worker's wall. A damaged sibling reply must
                // invalidate this result and re-read the retained original.
                const int start = 4 + 11 + 11; // batch number, owner group and block headers
                Assert.Equal(506386u, BitConverter.ToUInt32(packet, start));
                BitConverter.TryWriteBytes(packet.AsSpan(start + WallTopAttachmentTests.JoinToRoofBaseOrTopOffset), 0);
            }
            var body = RvtFileReader.DecodeQueuedBrowserParameters(packet);
            // Only the queued reply names the keys of a repeated layout by its number, so it is never the longer one.
            if (!hostRows) Assert.InRange(body.Length, 1, RvtFileReader.DecodeBrowserParameterBatch(packet).Length);
            if (editWall && ticket == 0 && mode == "short-host") body = body[..11];
            if (editWall && ticket == 0 && mode == "host-count")
                BitConverter.TryWriteBytes(body.AsSpan(8), int.MaxValue);
            pending.Remove(ticket);
            if (mode == "replay") return [];
            if (mode == "fields" || ticket == 1 && mode is ("duplicate" or "string-length"))
            {
                // Keep the batch number, the block index and the flags of this one-row response.
                using var output = new MemoryStream();
                using var writer = new BinaryWriter(output);
                writer.Write(body, 0, 12);
                writer.Write(-1); // cell classes
                writer.Write(-1); // roof tags
                for (int i = 0; i < 5; i++) writer.Write(0); // parameter stores
                int count = mode switch { "duplicate" => 2, "string-length" => 1, _ => fieldCount };
                writer.Write(count);
                for (int i = 0; i < count; i++)
                {
                    writer.Write(mode == "string-length" ? int.MaxValue : 1);
                    writer.Write((ushort)('A' + (mode == "duplicate" ? 0 : i)));
                    writer.Write(i);
                }
                writer.Write(0); // double fields
                writer.Write(0); // string fields
                writer.Write(int.MinValue); // the end of the answer, with the blocks read
                writer.Write(1);
                body = output.ToArray();
            }
            WroteValues |= body.Length > 0;
            var frame = new byte[body.Length + 16];
            BitConverter.TryWriteBytes(frame.AsSpan(), body.Length);
            body.CopyTo(frame, 4);
            if (ticket == 1)
            {
                if (mode == "empty") return [];
                if (mode == "merge") frame[13] = 1;
                if (mode == "truncated") return frame[..^1];
                if (mode == "short-row") BitConverter.TryWriteBytes(frame.AsSpan(), body.Length - 1);
                if (mode == "index") BitConverter.TryWriteBytes(frame.AsSpan(8), int.MaxValue);
                // Shard length, batch number, block index, two update flags and two completion flags.
                if (mode == "count") BitConverter.TryWriteBytes(frame.AsSpan(16), int.MaxValue);
            }
            return frame;
        }

        public void Dispose() => Assert.Empty(pending);
    }
}
