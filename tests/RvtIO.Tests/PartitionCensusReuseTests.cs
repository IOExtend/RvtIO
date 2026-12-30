using System.Buffers.Binary;
using System.Text;
using OpenMcdf;
using RvtIO.Parsing;
using RvtIO.Writing;
using Xunit;
using Cls = RvtIO.Tests.SchemaStreamEditorTests.Cls;
using Fld = RvtIO.Tests.SchemaStreamEditorTests.Fld;
using NoRef = RvtIO.Tests.SchemaStreamEditorTests.NoRef;
using Back = RvtIO.Tests.SchemaStreamEditorTests.Back;
using Rec = RvtIO.Tests.ElementCensusTests.Rec;

namespace RvtIO.Tests;

/// <summary>The census of record routing taken from the partition streams the reader has already cut, so that a file with several
/// partitions has every stream read and inflated once. The files are synthetic: a release 2022 class table with the framing, element
/// table and increment table classes, Global/ElemTable, Global/DocumentIncrementTable and partition streams written by the writer of
/// <see cref="ElementCensusTests"/>.</summary>
public sealed class PartitionCensusReuseTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "rvtio-census-" + Guid.NewGuid().ToString("N"));

    public PartitionCensusReuseTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>One element of a synthetic file: its id, the episode of its last modification, and its body in each partition that
    /// holds it (partition number to body).</summary>
    internal sealed record Element(uint Id, int LastModified, IReadOnlyDictionary<int, byte[]> Bodies);

    internal static byte[] SchemaBytes() => RvtWriterTests.BuildSchemaBytesForRelease(2022, domainClasses: writer =>
    {
        int Id(string name) => writer.Placed.Single(p => p.Name == name).Id;
        int Next() => 12 + writer.Placed.Count;
        int version = Next();
        writer.Top(new Cls("DocumentIncrementVersion", new NoRef(), 1, [new Fld("m_causedByIncrementNumber", 4), new Fld("m_totalElements", 4)], []));
        int increment = Next();
        writer.Top(new Cls("DocumentIncrement", new NoRef(), 1,
        [
            new Fld("m_incrementVersions", 0x0E, 0x50, 0, null, new Back(version)), new Fld("m_userName", 8, 0x60),
            new Fld("m_greatest", 0x0E, 0, 0, null, new Back(Id("EpisodeId"))), new Fld("m_totalEpisodes", 4), new Fld("m_totalElements", 4),
            new Fld("m_overwrite", 1),
        ], []));
        int pair = Next();
        writer.Top(new Cls("std::pair< EpisodeId, int >", new NoRef(), 1,
            [new Fld("first", 0x0E, 0, 0, null, new Back(Id("EpisodeId"))), new Fld("second", 4)], []));
        writer.Top(new Cls("DocumentIncrementTable", new NoRef(), 1,
        [
            new Fld("m_increments", 0x0E, 0x50, 0, null, new Back(increment)), new Fld("m_localIncrements", 0x0E, 0x50, 0, null, new Back(increment)),
            new Fld("m_permutation", 0x0E, 0x50, 0, null, new Back(pair)),
        ], []));
    });

    /// <summary>Writes a project whose partition streams 0 to <paramref name="partitions"/> - 1 hold the given elements. Increment
    /// <c>p</c> takes the episodes 10 * p + 1 to 10 * p + 10, so an element modified in episode 10 * p + 5 routes to partition p.
    /// Partition 0 also holds a keyed block (a loaded family) with one record.</summary>
    internal static void WriteFile(string path, int partitions, IReadOnlyList<Element> elements)
    {
        byte[] schemaBytes = SchemaBytes();
        var schema = new FormatsSchema(TfSchemaReader.Parse(schemaBytes));
        ushort Tag(string name) => (ushort)schema.IdOf(name)!.Value;

        using var root = RootStorage.Create(path, OpenMcdf.Version.V3);
        using (var latest = root.CreateStorage("Formats").CreateStream("Latest"))
            latest.Write(PagedStreamCodec.Encode([], schemaBytes));

        var global = root.CreateStorage("Global");
        var rec = schema.Get("ElemRec")!;
        int rowLength = ElemTableLayout.RowLength(schema)!.Value;
        using (var table = new MemoryStream())
        using (var writer = new BinaryWriter(table))
        {
            writer.Write((ushort)schema.Get("ElemTable")!.Id);
            writer.Write((uint)elements.Count);
            foreach (var element in elements.OrderBy(e => e.Id))
            {
                byte[] row = new byte[rowLength];
                void Put(string[] fieldPath, int value) =>
                    BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(ElemTableLayout.Offset(schema, rec, fieldPath)!.Value), value);
                Put(["m_id"], (int)element.Id);
                Put(["m_history", "m_originalElementId"], (int)element.Id);
                Put(["m_history", "m_lastModificationDate"], element.LastModified);
                Put(["m_OwningElementId"], -1);
                writer.Write(row);
            }
            writer.Write((byte)0);
            using var stream = global.CreateStream("ElemTable");
            stream.Write(PagedStreamCodec.Encode(new byte[8], table.ToArray()));
        }

        var rows = Enumerable.Range(0, partitions).Select(p =>
        {
            int count = elements.Count(e => e.Bodies.ContainsKey(p));
            return (10 * p + 10, count, new[] { (-1, count) });
        });
        byte[] increments = RecordRoutingTests.Table(rows);
        BinaryPrimitives.WriteUInt16LittleEndian(increments, Tag("DocumentIncrementTable"));
        using (var stream = global.CreateStream("DocumentIncrementTable"))
            stream.Write(PagedStreamCodec.Encode(new byte[8], increments));

        var storage = root.CreateStorage("Partitions");
        for (int p = 0; p < partitions; p++)
        {
            var records = elements.Where(e => e.Bodies.ContainsKey(p)).Select(e => new Rec(e.Id, e.Bodies[p])).ToArray();
            var blocks = new List<(bool Keyed, Rec[][] Channels)> { (false, [records, records, records]) };
            if (p == 0)
            {
                Rec[] family = [new Rec(7, [1, 2, 3, 4])];
                blocks.Add((true, [family, family, family]));
            }
            using var stream = storage.CreateStream(p.ToString(System.Globalization.CultureInfo.InvariantCulture));
            stream.Write(ElementCensusTests.Partition(Tag, 4, [.. blocks]));
        }
    }

    private static byte[] Bytes(params int[] values) => [.. values.Select(v => (byte)v)];

    // Partition 0 is the longer stream, so the reader cuts it first.
    private static readonly Element[] Elements =
    [
        new(100, 15, new Dictionary<int, byte[]> { [0] = Bytes(1, 1, 1, 1), [1] = Bytes(2, 2, 2, 2, 2) }),   // modified in increment 1
        new(101, 5, new Dictionary<int, byte[]> { [0] = Bytes(3, 3, 3), [1] = Bytes(3, 3, 3) }),             // identical copies
        new(102, 5, new Dictionary<int, byte[]> { [0] = Bytes(4, 4, 4, 4, 4, 4, 4, 4) }),
        new(103, 5, new Dictionary<int, byte[]> { [0] = Bytes(5, 5, 5, 5, 5, 5, 5, 5, 5) }),
        new(104, 15, new Dictionary<int, byte[]> { [1] = Bytes(6, 6) }),
    ];

    private string WriteSample(int partitions, IReadOnlyList<Element> elements)
    {
        string path = Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".rvt");
        WriteFile(path, partitions, elements);
        return path;
    }

    private sealed record Decompressed(List<byte[]> Chunks, List<IReadOnlyList<byte[]>> Streams, List<PartitionFraming.Framed?> Framed,
        bool StaleRemoved, IReadOnlyDictionary<ulong, int>? Current, IReadOnlyDictionary<ulong, int>? Unrouted, string Diagnostics);

    private static Decompressed Decompress(string path, bool resolve = true, bool familyStorage = false)
    {
        using var root = RootStorage.OpenRead(path);
        var diag = new StringWriter();
        var reader = new RvtFileReader(new RvtReaderOptions { ResolveCurrentCopies = resolve });
        var chunks = reader.DecompressPartitions(root, diag, out _, out var streams, out var framed, out bool stale, out var routes,
            collectFamilyStorage: familyStorage);
        return new Decompressed(chunks.ToList(), streams, framed, stale, routes.Current, routes.UnroutedTypePartitions, diag.ToString());
    }

    /// <summary>What the reader gave before: a census walk of its own over the stored streams, then the chunks cut and pruned one
    /// stream at a time, longest stream first.</summary>
    private static (List<byte[]> Chunks, List<List<PartitionFraming.ProjectItem>> Items, Dictionary<ulong, int> Current) TwoWalks(string path)
    {
        using var root = RootStorage.OpenRead(path);
        var schema = FormatsSchema.TryRead(root)!;
        var rows = ElemTableLayout.TryParse(PagedGzipStream.Read(root, "Global", "ElemTable")!, schema)!;
        var table = DocumentIncrementTable.TryParse(PagedGzipStream.Read(root, "Global", "DocumentIncrementTable")!, schema, out var failure)!;
        Assert.Null(failure);
        var census = RecordRouting.Begin(schema, out failure)!;
        var storage = root.OpenStorage("Partitions");
        var names = storage.EnumerateEntries().OrderByDescending(e => e.Length).Select(e => e.Name).ToList();
        byte[] Raw(string name)
        {
            using var stream = storage.OpenStream(name);
            var raw = new byte[stream.Length];
            stream.ReadExactly(raw);
            return raw;
        }
        foreach (string name in names) Assert.True(RecordRouting.Collect(census, int.Parse(name), Raw(name), out failure), failure);
        var current = RecordRouting.Current(census, rows, table);
        var chunks = new List<byte[]>();
        var items = new List<List<PartitionFraming.ProjectItem>>();
        var staleByPartition = RecordRouting.StaleByPartition(census, current);
        foreach (string name in names)
        {
            var cut = RvtFileReader.CutPartition(Raw(name), (census.Tags, census.IdWidth), new ChunkDecompressor(), out _, out failure, out var framed);
            Assert.Null(failure);
            var stale = staleByPartition.GetValueOrDefault(int.Parse(name)) ?? [];
            RecordRouting.Drop(framed!.Items, stale);
            var pruned = RecordRouting.Prune(cut, census.SegmentLengths[int.Parse(name)], stale)!;
            chunks.AddRange(pruned);
            items.Add([.. RecordRouting.OnPruned(framed, pruned, stale).Items]);
        }
        return (chunks, items, current);
    }

    [Fact]
    public void ACensusFromTheCutStreams_GivesTheChunksRecordsAndRoutesOfTheSeparateCensusWalk()
    {
        string path = WriteSample(2, Elements);

        var result = Decompress(path);
        var (chunks, items, current) = TwoWalks(path);

        Assert.Contains("Record routing: census taken from the framed partition streams", result.Diagnostics);
        // element 100: the copy of partition 1, where its episode routes; 101: identical copies, the one in the longer stream 0
        Assert.Equal(new Dictionary<ulong, int> { [100] = 1, [101] = 0 }, current);
        Assert.Equal(current, result.Current);
        Assert.True(result.StaleRemoved);
        Assert.Equal(chunks, result.Chunks);
        Assert.Equal(items, result.Framed.Select(f => f!.Items));
        Assert.Equal([0, 1], result.Framed.Select(f => f!.Partition!.Value));
        // the stream and its framing share the pruned chunks
        Assert.All(result.Framed.Zip(result.Streams), pair => Assert.Same(pair.Second, pair.First!.Segments));
        Assert.Contains("  Record routing: 3 records of 0 are not the current copy and were removed", result.Diagnostics);
        Assert.Contains("  Record routing: 3 records of 1 are not the current copy and were removed", result.Diagnostics);
        Assert.Contains("1 keyed-block records are not project elements", result.Diagnostics);
    }

    [Fact]
    public void KeepingEveryCopy_StillRoutes_AndRemovesNothing()
    {
        string path = WriteSample(2, Elements);

        var result = Decompress(path, resolve: false, familyStorage: true);

        Assert.False(result.StaleRemoved);
        Assert.Equal(2, result.Current!.Count);
        Assert.NotNull(result.Unrouted);
        Assert.Equal(Elements.Sum(e => e.Bodies.Count), result.Framed.Sum(f => f!.Items.Count) / 3);
    }

    [Fact]
    public void ThreePartitions_RouteEachRepeatedElementToTheCopyItsEpisodeNames()
    {
        Element[] elements =
        [
            new(200, 25, new Dictionary<int, byte[]> { [0] = Bytes(1, 1, 1, 1, 1, 1, 1, 1), [1] = Bytes(2), [2] = Bytes(3, 3) }),
            new(201, 15, new Dictionary<int, byte[]> { [0] = Bytes(4, 4, 4, 4, 4, 4, 4, 4, 4, 4), [1] = Bytes(5, 5, 5) }),
            new(202, 5, new Dictionary<int, byte[]> { [0] = Bytes(6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6) }),
        ];
        string path = WriteSample(3, elements);

        var result = Decompress(path);
        var (chunks, items, current) = TwoWalks(path);

        Assert.Equal(new Dictionary<ulong, int> { [200] = 2, [201] = 1 }, current);
        Assert.Equal(current, result.Current);
        Assert.Equal(chunks, result.Chunks);
        Assert.Equal(items, result.Framed.Select(f => f!.Items));
    }

    [Fact]
    public void AStreamWhoseFramingFails_LeavesEveryCopy_WithTheReasonTheCensusWalkGives()
    {
        string path = WriteSample(2, Elements);
        string damaged = Path.Combine(_folder, "damaged.rvt");
        using (var source = RootStorage.OpenRead(path))
        using (var target = RootStorage.Create(damaged, OpenMcdf.Version.V3))
        {
            foreach (var storageEntry in source.EnumerateEntries())
            {
                var from = source.OpenStorage(storageEntry.Name);
                var to = target.CreateStorage(storageEntry.Name);
                foreach (var streamEntry in from.EnumerateEntries())
                {
                    using var input = from.OpenStream(streamEntry.Name);
                    var bytes = new byte[input.Length];
                    input.ReadExactly(bytes);
                    // the first segment marker of partition 1 is no longer the schema's SegmentMarker
                    if (storageEntry.Name == "Partitions" && streamEntry.Name == "1") bytes[18] ^= 0xFF;
                    using var output = to.CreateStream(streamEntry.Name);
                    output.Write(bytes);
                }
            }
        }

        var result = Decompress(damaged);

        Assert.False(result.StaleRemoved);
        Assert.Null(result.Current);
        Assert.Contains("Record routing: not applied (framing of partition 1: segment-marker)", result.Diagnostics);
        Assert.DoesNotContain("census taken", result.Diagnostics);
    }

    [Fact]
    public void TryCollectFramed_HoldsWhatTheCensusWalkHolds_AndTellsTheSameCopiesApart()
    {
        Element[] elements =
        [
            .. Elements,
            new(110, 15, new Dictionary<int, byte[]> { [0] = Bytes(1, 2, 3), [1] = Bytes(1, 2, 4) }),
            new(111, 15, new Dictionary<int, byte[]> { [0] = Bytes(1, 2, 3), [1] = Bytes(1, 2) }),
            new(112, 15, new Dictionary<int, byte[]> { [0] = Bytes(1, 2, 3), [1] = Bytes(1, 2, 3) }),
        ];
        string path = WriteSample(2, elements);
        using var root = RootStorage.OpenRead(path);
        var schema = FormatsSchema.TryRead(root)!;
        var walked = RecordRouting.Begin(schema, out _)!;
        var framedCensus = RecordRouting.Begin(schema, out _)!;
        var storage = root.OpenStorage("Partitions");
        var frames = new List<PartitionFraming.Framed?>();
        var lengths = new List<long>();
        foreach (string name in new[] { "0", "1" })
        {
            using var stream = storage.OpenStream(name);
            var raw = new byte[stream.Length];
            stream.ReadExactly(raw);
            Assert.True(RecordRouting.Collect(walked, int.Parse(name), raw, out var failure), failure);
            RvtFileReader.CutPartition(raw, (walked.Tags, walked.IdWidth), new ChunkDecompressor(), out _, out failure, out var framed,
                countKeyedRecords: true);
            Assert.Null(failure);
            frames.Add(framed! with { Partition = int.Parse(name) });
            lengths.Add(raw.Length);
        }

        var rows = elements.Where(e => e.Id != 112).Select(e => new ElemTableLayout.Row(e.Id, e.Id, 0, 0, -1, e.LastModified)).ToList();
        Assert.True(RecordRouting.TryCollectFramed(framedCensus, rows, frames, lengths));

        Assert.Equal(walked.Items, framedCensus.Items);
        Assert.Equal(walked.Holders, framedCensus.Holders);
        Assert.Equal(walked.KeyedRecords, framedCensus.KeyedRecords);
        Assert.Equal(1, framedCensus.KeyedRecords);
        Assert.Equal(walked.StreamLengths, framedCensus.StreamLengths);
        Assert.Equal(walked.SegmentLengths, framedCensus.SegmentLengths);
        // Every repeated element with a row has the digests that its comparison asks for, and 112 has no row.
        var repeated = walked.Holders.Where(h => h.Value.Count > 1 && h.Key != 112).Select(h => h.Key).ToList();
        Assert.Equal(new ulong[] { 100, 101, 110, 111 }, repeated.Order());
        Assert.Equal(repeated.SelectMany(id => new[] { (id, 0), (id, 1) }).Order(), framedCensus.Digests.Keys.Order());
        Assert.All(repeated, id => Assert.Equal(walked.Digests[(id, 0)].AsSpan().SequenceEqual(walked.Digests[(id, 1)]),
            framedCensus.Digests[(id, 0)].AsSpan().SequenceEqual(framedCensus.Digests[(id, 1)])));
        Assert.Equal(walked.Digests[(110, 0)], framedCensus.Digests[(110, 0)]);
        // The lengths alone tell the copies of 111 apart, so their bytes are not hashed.
        Assert.Equal(sizeof(long), framedCensus.Digests[(111, 0)].Length);
    }

    [Fact]
    public void TryCollectFramed_BoundsAllocationForEqualLengthCopies()
    {
        const int owners = 16_384;
        var schema = new FormatsSchema(TfSchemaReader.Parse(SchemaBytes()));
        var rows = Enumerable.Range(1, owners).Select(id => new ElemTableLayout.Row(id, id, 0, 0, -1, null)).ToArray();
        var items = new List<PartitionFraming.ProjectItem>(owners * 3);
        foreach (var row in rows)
            for (int channel = 101; channel <= 103; channel++)
                items.Add(new(channel, (ulong)row.Id, items.Count * 16L, 16));
        var frame = new PartitionFraming.Framed([new byte[items.Count * 16]], items, 4, 0);
        PartitionFraming.Framed?[] frames = [frame, frame with { Partition = 1 }];
        long[] lengths = [1, 2];
        RecordRouting.Census Collect()
        {
            var census = RecordRouting.Begin(schema, out _)!;
            Assert.True(RecordRouting.TryCollectFramed(census, rows, frames, lengths));
            return census;
        }

        Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();
        var measured = Collect();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(owners * 2, measured.Digests.Count);
        Assert.All(measured.Digests.Values, digest => Assert.Equal(32, digest.Length));
        var current = RecordRouting.Current(measured, rows, new DocumentIncrementTable.Table([], [], []));
        Assert.Equal(owners, current.Count);
        Assert.All(current.Values, partition => Assert.Equal(1, partition));
        Assert.True(allocated < 23 * 1024 * 1024, $"census allocated {allocated:N0} bytes");
    }

    [Fact]
    public void TryCollectFramed_OnlyHashesMatchingTotalLengthsAcrossManyPartitions()
    {
        const int count = 64;
        var schema = new FormatsSchema(TfSchemaReader.Parse(SchemaBytes()));
        PartitionFraming.Framed?[] frames = new PartitionFraming.Framed?[count];
        for (int partition = 0; partition < count; partition++)
        {
            int tail = partition == 31 ? 30 : partition;
            int first = partition == 31 ? 17 : 16;
            frames[partition] = new([new byte[48 + tail]],
                [new(101, 1, 0, first), new(102, 1, first, 32 - first), new(103, 1, 32, 16 + tail)], 4, partition);
        }

        var census = RecordRouting.Begin(schema, out _)!;
        Assert.True(RecordRouting.TryCollectFramed(census, [new(1, 1, 0, 0, -1, null)], frames, new long[count]));
        Assert.Equal(count, census.Digests.Count);
        for (int partition = 0; partition < count; partition++)
        {
            byte[] digest = census.Digests[(1, partition)];
            if (partition is 30 or 31)
                Assert.Equal(32, digest.Length);
            else
                Assert.Equal(48L + partition, BitConverter.ToInt64(digest));
        }
        Assert.Equal(census.Digests[(1, 30)], census.Digests[(1, 31)]);
    }

    [Fact]
    public void TryCollectFramed_RefusesStreamsItCannotPlace_AndLeavesTheCensusEmpty()
    {
        var schema = new FormatsSchema(TfSchemaReader.Parse(SchemaBytes()));
        PartitionFraming.Framed Frame(int? partition, int idWidth = 4) =>
            new([Bytes(1, 2, 3)], [new(101, 5, 0, 3)], idWidth, partition);
        void Refused(IReadOnlyList<PartitionFraming.Framed?> frames, IReadOnlyList<long>? lengths = null)
        {
            var census = RecordRouting.Begin(schema, out _)!;
            Assert.False(RecordRouting.TryCollectFramed(census, [], frames, lengths ?? [.. frames.Select(_ => 10L)]));
            Assert.Empty(census.Items);
            Assert.Empty(census.StreamLengths);
        }

        Refused([Frame(0), null]);              // a stream the framing did not cut
        Refused([Frame(0), Frame(null)]);       // a stream without a partition number
        Refused([Frame(1), Frame(1)]);          // two streams with one number
        Refused([Frame(0), Frame(1, 8)]);       // another id width
        Refused([Frame(0), Frame(1)], [10]);    // a length missing
    }
}
