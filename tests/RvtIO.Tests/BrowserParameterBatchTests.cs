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
        using var queue = new Queue(mode);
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
    [InlineData("ok")]
    [InlineData("alternate")]
    [InlineData("submit")]
    [InlineData("empty")]
    [InlineData("truncated")]
    [InlineData("index")]
    [InlineData("count")]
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

    [Fact]
    public void QueuedPacketsDropOldBytesWhenTheNextBatchUsesFewerWorkers()
    {
        var state = new ParsingState();
        using var queue = new Queue("ok");
        var batches = new RvtFileReader.TfNativeBlocks(state, new TfStreamWalker.SegmentSources(), queue);
        foreach (uint[] owners in new uint[][] { [1, 2, 3, 4], [5], [6, 7] })
        {
            foreach (uint owner in owners)
            {
                byte[] block = Block(owner, (byte)(owner % 2));
                batches.Add(block, 0, BitConverter.ToUInt32(block, 8), 814, owner, true);
            }
            batches.Flush(drain: false);
        }
        batches.Flush();

        Assert.Equal(5, queue.Sent);
        Assert.Equal(queue.Sent, queue.Collected);
        Assert.Equal(7, state.NativeParams.Count);
        for (uint id = 1; id <= 7; id++)
            Assert.Equal((int)(id % 2), state.NativeParams[id].Fields["308:m_enableAnalyticalModel"]);
    }

    [Fact]
    public void CompactFormatRejectsUnrepresentedMetadataIncludingExplicitDefaults()
    {
        Assert.False(RvtFileReader.RequiresLocalParameterDecode(new NativeParams { CellClasses = [2, 5] }));
        Assert.True(RvtFileReader.RequiresLocalParameterDecode(new NativeParams { ModelClipBoxEnabled = false }));
        Assert.True(RvtFileReader.RequiresLocalParameterDecode(new NativeParams { SitePropertyCurve = [] }));
        Assert.True(RvtFileReader.RequiresLocalParameterDecode(new NativeParams { PlanViewRangeOffsets = new double[5] }));
        Assert.True(RvtFileReader.RequiresLocalParameterDecode(new NativeParams { DimensionLine = ([0, 0, 0], [1, 0, 0]) }));
        Assert.True(RvtFileReader.RequiresLocalParameterDecode(new NativeParams { ViewHiddenElements = [1] }));
        Assert.True(RvtFileReader.RequiresLocalParameterDecode(new NativeParams { ExtensibleStorage = [] }));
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

    private sealed class Queue(string mode) : BrowserSourceGeometry.IQueue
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
            // its flag to prove the queue result is actually used on success.
            if (mode == "alternate" && ticket == 1) packet[^5] = 0;
            var body = RvtFileReader.DecodeBrowserParameterBatch(packet);
            pending.Remove(ticket);
            WroteValues |= body.Length > 0;
            var frame = new byte[body.Length + 16];
            BitConverter.TryWriteBytes(frame.AsSpan(), body.Length);
            body.CopyTo(frame, 4);
            if (ticket == 1)
            {
                if (mode == "empty") return [];
                if (mode == "truncated") return frame[..^1];
                if (mode == "index") BitConverter.TryWriteBytes(frame.AsSpan(4), int.MaxValue);
                // Shard length, block index, two update flags and two completion flags.
                if (mode == "count") BitConverter.TryWriteBytes(frame.AsSpan(12), int.MaxValue);
            }
            return frame;
        }

        public void Dispose() => Assert.Empty(pending);
    }
}
