using System.Text;
using OpenMcdf;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Global/DocumentIncrementTable decoded by the file's own schema, the routing of a modification episode to a partition
/// stream, and the removal of the records that are not the current copy.</summary>
public class RecordRoutingTests
{
    internal static byte[] Schema(bool emptyRows = false)
    {
        var stream = new MemoryStream();
        var w = new BinaryWriter(stream);
        void Class(string name, params (string Name, byte Type, byte Mods, int Ref)[] fields)
        {
            w.Write((ushort)0);
            w.Write((ushort)name.Length); w.Write(Encoding.ASCII.GetBytes(name));
            w.Write((ushort)0); w.Write(1u); w.Write((uint)fields.Length);
            foreach (var f in fields)
            {
                w.Write((uint)f.Name.Length); w.Write(Encoding.ASCII.GetBytes(f.Name));
                w.Write(f.Type); w.Write(f.Mods); w.Write((ushort)0);
                if (f.Type == 0x0E && (f.Mods & 0x0F) == 0) w.Write((ushort)f.Ref);
            }
            w.Write(0u);
        }
        Class("EpisodeId", ("m_id", 4, 0, 0));                                                                                // 12
        Class("DocumentIncrementVersion", ("m_causedByIncrementNumber", 4, 0, 0), ("m_totalElements", 4, 0, 0));              // 13
        if (emptyRows) Class("DocumentIncrement");                                                                            // 14
        else Class("DocumentIncrement", ("m_incrementVersions", 0x0E, 0x50, 13), ("m_userName", 8, 0x60, 0),
            ("m_greatest", 0x0E, 0, 12), ("m_totalEpisodes", 4, 0, 0), ("m_totalElements", 4, 0, 0), ("m_overwrite", 1, 0, 0)); // 14
        Class("std::pair< EpisodeId, int >", ("first", 0x0E, 0, 12), ("second", 4, 0, 0));                                    // 15
        Class("DocumentIncrementTable", ("m_increments", 0x0E, 0x50, 14), ("m_localIncrements", 0x0E, 0x50, 14),
            ("m_permutation", 0x0E, 0x50, 15));                                                                               // 16
        w.Write(new byte[8]);
        return stream.ToArray();
    }

    /// <summary>One increment: greatest episode, element count, versions as (cause, count).</summary>
    internal static byte[] Table(IEnumerable<(int Greatest, int Total, (int Cause, int Count)[] Versions)> rows, string user = "u", int? localCount = null)
    {
        var stream = new MemoryStream();
        var w = new BinaryWriter(stream);
        w.Write((ushort)16);
        var list = rows.ToList();
        for (int pass = 0; pass < 2; pass++)
        {
            int rowCount = pass == 1 ? localCount ?? list.Count : list.Count;
            w.Write((uint)rowCount);
            foreach (var (greatest, total, versions) in list.TakeLast(rowCount))
            {
                w.Write((uint)versions.Length);
                foreach (var (cause, count) in versions) { w.Write(cause); w.Write(count); }
                w.Write((uint)user.Length); w.Write(Encoding.Unicode.GetBytes(user));
                w.Write(greatest); w.Write(greatest + 1); w.Write(total); w.Write((byte)1);
            }
        }
        w.Write(0u); // m_permutation
        w.Write(0u); // terminal
        return stream.ToArray();
    }

    private static DocumentIncrementTable.Table Parse(byte[] bytes)
    {
        var schema = FormatsSchema.TryParse(Schema())!;
        var table = DocumentIncrementTable.TryParse(bytes, schema, out var failure);
        Assert.Null(failure);
        return table!;
    }

    // the shape of a 2022 file: older increments are emptied and redirect to the increment that holds their elements
    private static readonly (int, int, (int, int)[])[] Rows =
    [
        (824, 0, [(-1, 78931), (1, 0)]),
        (826, 0, [(-1, 78931), (2, 0)]),
        (846, 85336, [(-1, 85336)]),
        (847, 50, [(-1, 50)]),
    ];

    [Fact]
    public void RoutesAnEpisodeToTheIncrementThatKeepsItsElements()
    {
        var table = Parse(Table(Rows));
        Assert.Equal(4, table.Increments.Count);
        Assert.True(table.Local.Zip(table.Increments).All(p => p.First.SameRouting(p.Second)));
        Assert.Equal(2, DocumentIncrementTable.Route(table, 0));      // increment 0 -> 1 -> 2
        Assert.Equal(2, DocumentIncrementTable.Route(table, 826));    // the greatest episode of increment 1
        Assert.Equal(2, DocumentIncrementTable.Route(table, 846));
        Assert.Equal(3, DocumentIncrementTable.Route(table, 847));
        Assert.Null(DocumentIncrementTable.Route(table, 848));        // beyond every increment
    }

    [Fact]
    public void ABrokenVersionHistoryDoesNotRoute()
    {
        // terminal count differs from the increment's own count
        Assert.Null(DocumentIncrementTable.Route(Parse(Table([(10, 5, [(-1, 7)])])), 1));
        // an empty increment that redirects backwards
        Assert.Null(DocumentIncrementTable.Route(Parse(Table([(10, 0, [(-1, 7), (0, 0)]), (20, 3, [(-1, 3)])])), 1));
        // an empty increment without versions
        Assert.Null(DocumentIncrementTable.Route(Parse(Table([(10, 0, [])])), 1));
        // an empty increment that redirects past the last increment
        Assert.Null(DocumentIncrementTable.Route(Parse(Table([(10, 0, [(-1, 0), (5, 0)]), (20, 3, [(-1, 3)])])), 1));
    }

    [Fact]
    public void AnEpisodeBelongsToTheFirstIncrementThatReachesIt()
    {
        long[] greatest = [10, 10, 5, 30, 20, 40];
        var rows = greatest.Select(g => new DocumentIncrementTable.Increment(g, 0, 1, [])).ToList();
        var table = new DocumentIncrementTable.Table(rows, rows, []);
        for (long episode = -1; episode <= 41; episode++)
            Assert.Equal(Array.FindIndex(greatest, g => g >= episode), DocumentIncrementTable.IncrementOf(table, episode));
        Assert.Equal(-1, DocumentIncrementTable.IncrementOf(new([], [], []), 0));
    }

    [Fact]
    public void ARedirectBeyondTheIntRangeEndsTheWalk()
    {
        // 4294967296 wraps to 0 under an int cast and would loop on the first increment forever
        var table = new DocumentIncrementTable.Table(
            [new DocumentIncrementTable.Increment(10, 0, 0, [new DocumentIncrementTable.Version(4294967296L, 0)])], [], []);
        Assert.Null(DocumentIncrementTable.Route(table, 1));
    }

    [Fact]
    public void ReadsTheActiveLocalIncrementWhenCentralHistoryHasMoreRows()
    {
        var schema = FormatsSchema.TryParse(Schema())!;
        var data = Table(Rows, localCount: 1);

        Assert.Null(DocumentIncrementTable.TryParse(data, schema, out var routingFailure));
        Assert.Equal("global/local row count", routingFailure);
        var table = DocumentIncrementTable.TryParse(data, schema, out var failure, allowUnpairedHistory: true);
        Assert.Null(failure);
        Assert.Equal(Rows.Length, table!.Increments.Count);
        Assert.Equal(847, Assert.Single(table.Local).Greatest);
        Assert.Null(DocumentIncrementTable.TryParse(data[..^6], schema, out _, allowUnpairedHistory: true));
    }

    [Fact]
    public void ATableThatDoesNotFollowTheSchemaIsRejected()
    {
        var schema = FormatsSchema.TryParse(Schema())!;
        byte[] good = Table(Rows);
        Assert.NotNull(DocumentIncrementTable.TryParse(good, schema, out _));
        Assert.Null(DocumentIncrementTable.TryParse(good[..^6], schema, out var truncated));
        Assert.NotNull(truncated);
        byte[] wrongClass = (byte[])good.Clone(); wrongClass[0] = 17;
        Assert.Null(DocumentIncrementTable.TryParse(wrongClass, schema, out _));
        Assert.Null(DocumentIncrementTable.TryParse([.. good, 1], schema, out var trailing));
        Assert.Equal("trailing bytes", trailing);
    }

    [Fact]
    public void ACountBeyondTheNodeBudgetIsRejectedBeforeAnyRowIsBuilt()
    {
        // rows without fields take no bytes: three containers of 60 rows each exceed the 64 nodes a 64-byte stream can hold
        var schema = FormatsSchema.TryParse(Schema(emptyRows: true))!;
        var bytes = new byte[64];
        BitConverter.GetBytes((ushort)16).CopyTo(bytes, 0);
        for (int container = 0; container < 3; container++) BitConverter.GetBytes(60u).CopyTo(bytes, 2 + 4 * container);
        Assert.Null(DocumentIncrementTable.TryParse(bytes, schema, out var failure));
        Assert.Equal("container count", failure);
        // a count that exceeds the stream is rejected as well
        BitConverter.GetBytes(uint.MaxValue).CopyTo(bytes, 2);
        Assert.Null(DocumentIncrementTable.TryParse(bytes, schema, out failure));
        Assert.Equal("container count", failure);
    }

    [Fact]
    public void MutatedTablesNeverThrowAndStayInsideTheBudget()
    {
        var schema = FormatsSchema.TryParse(Schema())!;
        byte[] good = Table(Rows);
        var random = new Random(32);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int round = 0; round < 3000; round++)
        {
            var bytes = (byte[])good.Clone();
            for (int flips = random.Next(1, 4); flips > 0; flips--)
            {
                // a random byte, and in half of the cases the three bytes behind it set to 0xFF (a huge count when it hits a count field)
                int at = random.Next(2, bytes.Length);
                bytes[at] = (byte)random.Next(256);
                if (random.Next(2) == 0 && at + 3 < bytes.Length) { bytes[at + 1] = 0xFF; bytes[at + 2] = 0xFF; bytes[at + 3] = 0xFF; }
            }
            // a failure is a null table with a reason, never an exception
            var table = DocumentIncrementTable.TryParse(bytes, schema, out var failure);
            Assert.True(table != null || failure != null);
        }
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"decoding took {watch.Elapsed}");
    }

    [Fact]
    public void WhereTheNamedIncrementHoldsTheElementTheTableIsFollowedOnlyToTheLatestHolderOrIdenticalCopies()
    {
        var schema = FormatsSchema.TryParse(Schema())!;
        var table = Parse(Table(Rows));   // episodes 827 to 846 route to increment 2, 847 to increment 3
        var census = new RecordRouting.Census { Schema = schema, Tags = new PartitionFraming.Tags(1, 2, 3, 4, 5), IdWidth = 4 };
        census.StreamLengths[0] = 5000; census.StreamLengths[2] = 1000; census.StreamLengths[3] = 10;
        void Holder(ulong owner, int partition, byte digest)
        {
            if (!census.Holders.TryGetValue(owner, out var list)) census.Holders[owner] = list = [];
            list.Add(new(partition, 0));
            census.Digests[(owner, partition)] = [digest];
        }
        Holder(1, 0, 1); Holder(1, 2, 2);   // differing copies, route 2 holds one: 2
        Holder(2, 0, 1); Holder(2, 3, 2);   // differing copies, route 2 holds none: 3 was written after the last modification
        Holder(6, 0, 1); Holder(6, 2, 2); Holder(6, 3, 3);   // differing copies, route 2 holds one but is not the latest: every copy stays
        Holder(7, 0, 1); Holder(7, 2, 5); Holder(7, 3, 5);   // route 2 holds the bytes of the latest copy: the latest, 3
        Holder(3, 2, 7); Holder(3, 3, 7);   // identical copies, route 3: the copy in the longer stream, 2
        Holder(4, 3, 9);                    // one copy: not repeated
        Holder(5, 0, 1); Holder(5, 2, 2);   // no ElemTable row: left alone
        var rows = new List<ElemTableLayout.Row>
        {
            new(1, 1, 0, 0, -1, 830), new(2, 2, 0, 0, -1, 830), new(3, 3, 0, 0, -1, 847), new(4, 4, 0, 0, -1, 847), new(6, 6, 0, 0, -1, 830), new(7, 7, 0, 0, -1, 830),
        };
        var current = RecordRouting.Current(census, rows, table);
        Assert.Equal(new Dictionary<ulong, int> { [1] = 2, [2] = 3, [3] = 2, [7] = 3 }, current);
    }

    // later saves took elements out of earlier increments: the counts left are what those partition streams still hold
    private static readonly (int, int, (int, int)[])[] TakenRows =
    [
        (0, 10, [(-1, 10)]),                  // 0: never taken from, so its superseded copies stay
        (1, 0, [(-1, 5), (2, 0)]),            // 1: emptied by 2
        (2, 0, [(-1, 6), (3, 0)]),            // 2: emptied by 3
        (3, 1, [(-1, 7), (4, 1)]),            // 3: 4 took all but one
        (4, 8, [(-1, 8)]),
        (5, 0, [(-1, 9), (6, 2), (7, 0)]),    // 5: 6 took most of it, 7 the rest
        (6, 3, [(-1, 3)]),
        (7, 2, [(-1, 2)]),
    ];

    [Fact]
    public void AnElementItsIncrementNoLongerHoldsIsReadFromTheLatestHolderWrittenAfterIt()
    {
        var table = Parse(Table(TakenRows));
        var census = new RecordRouting.Census
        {
            Schema = FormatsSchema.TryParse(Schema())!, Tags = new PartitionFraming.Tags(1, 2, 3, 4, 5), IdWidth = 4,
        };
        var rows = new List<ElemTableLayout.Row>();
        void Element(int id, int modified, params int[] partitions)
        {
            rows.Add(new(id, id, 0, 0, -1, modified));
            census.Holders[(ulong)id] = partitions.Select(p => new RecordRouting.Holder(p, 0)).ToList();
            foreach (int partition in partitions)
            {
                census.StreamLengths[partition] = 100;
                census.Digests[((ulong)id, partition)] = [(byte)partition]; // every copy differs
            }
        }
        Element(1, 3, 0, 4);    // 3 gave it away to 4
        Element(2, 3, 0, 3);    // 3 still holds it: the table names the latest holder
        Element(3, 3, 0, 2);    // the only holders are older than the modification: every copy stays
        Element(4, 3, 0, 6);    // 6 was written after 3, though no history leads there
        Element(5, 1, 0, 4);    // taken three times: 1 to 2 to 3 to 4
        Element(6, 5, 0, 6);    // the emptied 5 is routed on to 7, yet 6 took from 5 as well
        Element(7, 1, 0, 3, 4); // the table names 3, which holds it, and 4 differs: every copy stays, as before
        Element(8, 5, 5, 6);    // the emptied 5 still holds it, against its own row: every copy stays

        Assert.Equal(new Dictionary<ulong, int> { [1] = 4, [2] = 3, [4] = 6, [5] = 4, [6] = 6 }, RecordRouting.Current(census, rows, table));
        // a permutation of the episodes is not interpreted: only what the table names directly is taken
        Assert.Equal(new Dictionary<ulong, int> { [2] = 3 }, RecordRouting.Current(census, rows, table with { Permutation = [(1L, 2L)] }));
    }

    [Fact]
    public void AnEpisodeBelongsToTheIncrementWhoseRangeHoldsIt()
    {
        var table = Parse(Table(TakenRows));
        Assert.Equal(1, DocumentIncrementTable.IncrementOf(table, 1));
        Assert.Equal(-1, DocumentIncrementTable.IncrementOf(table, 8));
    }

    [Fact]
    public void TheMoveNeedNotBeRecordedInAVersionHistory()
    {
        // increment 1 still counts an element and records no decrease; its stream no longer holds element 10
        foreach (var versions in new (int, int)[][] { [(2, 1)], [(-1, 1), (2, 1)], [(-1, 1)] })
        {
            var table = Parse(Table([(0, 5, [(-1, 5)]), (10, 1, versions), (20, 5, [(-1, 5)])]));
            // episode 5 is of increment 1: the copy of 2 was written after it, the copy of 0 before it
            Assert.Equal(new Dictionary<ulong, int> { [10] = 2 }, CurrentFor(table, 5, 0, 2));
            Assert.Empty(CurrentFor(table, 5, 0, 1, 2));   // 1 still holds it, and its copy differs from the latest
            Assert.Empty(CurrentFor(table, 15, 0, 1));     // episode 15 is of increment 2: both copies are older
        }
    }

    [Fact]
    public void AnEmptiedOrInconsistentDestinationHolderIsNotPruned()
    {
        // increment 1 gave elements to 2, which was emptied into 3
        var emptied = Parse(Table([
            (0, 5, [(-1, 5)]),
            (10, 5, [(-1, 10), (2, 5)]),
            (20, 0, [(-1, 5), (3, 0)]),
            (30, 8, [(-1, 8)]),
        ]));
        // 2 is still a consistent intermediate, but its own row says its partition holds nothing
        Assert.Empty(CurrentFor(emptied, 5, 0, 2));
        Assert.Equal(new Dictionary<ulong, int> { [10] = 3 }, CurrentFor(emptied, 5, 0, 3));

        // increment 2's terminal count (4) disagrees with its row (5): it is no destination, and 3 still is
        var inconsistent = Parse(Table([
            (0, 5, [(-1, 5)]),
            (10, 5, [(-1, 10), (2, 5)]),
            (20, 5, [(-1, 9), (3, 4)]),
            (30, 7, [(-1, 7)]),
        ]));
        Assert.Empty(CurrentFor(inconsistent, 5, 0, 2));
        Assert.Equal(new Dictionary<ulong, int> { [10] = 3 }, CurrentFor(inconsistent, 5, 0, 3));
    }

    private static RecordRouting.Census Census(ulong owner, int[] partitions)
    {
        var census = new RecordRouting.Census
        {
            Schema = FormatsSchema.TryParse(Schema())!, Tags = new PartitionFraming.Tags(1, 2, 3, 4, 5), IdWidth = 4,
        };
        census.Holders[owner] = partitions.Select(p => new RecordRouting.Holder(p, 0)).ToList();
        foreach (int partition in partitions)
        {
            census.StreamLengths[partition] = 100;
            census.Digests[(owner, partition)] = [(byte)partition];
        }
        return census;
    }

    private static Dictionary<ulong, int> CurrentFor(DocumentIncrementTable.Table table, int modified, params int[] partitions) =>
        RecordRouting.Current(Census(10, partitions), [new(10, 10, 0, 0, -1, modified)], table);

    private static DocumentIncrementTable.Table ChainTable(int increments)
    {
        var rows = new List<DocumentIncrementTable.Increment>();
        for (int index = 0; index < increments; index++)
        {
            int total = increments - index;
            var versions = new List<DocumentIncrementTable.Version>
            {
                new(-1, index + 1 < increments ? total + 1 : total),
            };
            if (index + 1 < increments) versions.Add(new(index + 1, total));
            rows.Add(new DocumentIncrementTable.Increment(index * 10, 1, total, versions));
        }
        return new DocumentIncrementTable.Table(rows, rows, []);
    }

    [Fact]
    public void ALongChainOfIncrementsIsRoutedToASharedHolderInLinearSpace()
    {
        const int increments = 4096;
        var table = ChainTable(increments);
        var census = new RecordRouting.Census
        {
            Schema = FormatsSchema.TryParse(Schema())!, Tags = new PartitionFraming.Tags(1, 2, 3, 4, 5), IdWidth = 4,
        };
        int latest = increments - 1;
        census.StreamLengths[0] = 100;
        census.StreamLengths[latest] = 100;
        var rows = new List<ElemTableLayout.Row>();
        for (int source = 0; source < latest; source++)
        {
            ulong owner = (ulong)(source + 1);
            int earlier = source == 0 ? 1 : 0;
            census.Holders[owner] = [new(earlier, 0), new(latest, 0)];
            census.Digests[(owner, earlier)] = [1];
            census.Digests[(owner, latest)] = [2];
            rows.Add(new((int)owner, (int)owner, 0, 0, -1, source * 10));
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        var current = RecordRouting.Current(census, rows, table);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(latest, current.Count);
        Assert.All(current, pair => Assert.Equal(latest, pair.Value));
        Assert.True(allocated < 64L * 1024 * 1024, $"routing allocated {allocated} bytes");
    }

    [Fact]
    public void ALongChainOfIncrementsIsRoutedForEveryHolder()
    {
        const int increments = 1024;
        var table = ChainTable(increments);
        var census = new RecordRouting.Census
        {
            Schema = FormatsSchema.TryParse(Schema())!, Tags = new PartitionFraming.Tags(1, 2, 3, 4, 5), IdWidth = 4,
        };
        for (int partition = 0; partition < increments; partition++) census.StreamLengths[partition] = 100;
        var rows = new List<ElemTableLayout.Row>();
        for (int source = 1; source < increments - 1; source++)
        {
            ulong owner = (ulong)(source + 1);
            census.Holders[owner] = [new(0, 0), new(source + 1, 0)];
            census.Digests[(owner, 0)] = [1];
            census.Digests[(owner, source + 1)] = [2];
            rows.Add(new((int)owner, (int)owner, 0, 0, -1, source * 10));
        }

        var current = RecordRouting.Current(census, rows, table);

        // every element has another latest holder; none is left out for the size of the table
        Assert.Equal(rows.Count, current.Count);
        Assert.All(current, pair => Assert.Equal(census.Holders[pair.Key].Max(holder => holder.Partition), pair.Value));
    }

    [Fact]
    public void RemovesRecordRangesAcrossChunkBoundaries()
    {
        byte[][] chunks = [[0, 1, 2, 3, 4], [5, 6, 7, 8, 9], [10, 11, 12]];
        int[] lengths = [5, 5, 3];
        // ranges: [1,3) inside a chunk, [4,7) across the first boundary, [9,13) across the second and to the end
        var pruned = RecordRouting.Prune(chunks, lengths, [(1, 2), (4, 3), (9, 4)])!;
        Assert.Equal([[0, 3], [7, 8], []], pruned.Select(c => c.ToArray()).ToArray());
        // no ranges keep every byte; a chunk no range reaches is the same array
        Assert.Equal(chunks.Select(c => c.ToArray()), RecordRouting.Prune(chunks, lengths, [])!.Select(c => c.ToArray()));
        var first = RecordRouting.Prune(chunks, lengths, [(1, 2)])!;
        Assert.Same(chunks[1], first[1]);
        Assert.Same(chunks[2], first[2]);
        Assert.Equal([0, 3, 4], first[0]);
        // chunks that are not the framed segments are not touched
        Assert.Null(RecordRouting.Prune(chunks, [5, 5, 4], [(1, 2)]));
        Assert.Null(RecordRouting.Prune(chunks, [5, 5], [(1, 2)]));
    }

    [Fact]
    public void DropsTheFramedRecordsThatAreNotTheCurrentCopy()
    {
        var items = new List<PartitionFraming.ProjectItem> { new(101, 1, 0, 20), new(101, 2, 20, 20), new(102, 1, 40, 24), new(102, 2, 64, 24) };
        RecordRouting.Drop(items, [(20, 20), (64, 24)]);
        Assert.Equal([new(101, 1, 0, 20), new(102, 1, 40, 24)], items);
    }

    /// <summary>TESTFILE.rvt is a Revit 2022 project saved in five increments (partition streams 0, 1, 3, 4, 5). Measured
    /// on the file: the null-key map holds 8050 + 88 + 1 + 90 + 0 element records, 68 element ids occur in more than one
    /// partition, and the 50,851 keyed records of the loaded families never carry a project element id.</summary>
    [SkippableFact]
    public void TheIncrementsOfARealFileRouteEveryRepeatedElementToAPartitionThatHoldsIt()
    {
        string path = TestFiles.Find("TESTFILE.rvt");
        using var root = RootStorage.OpenRead(path);
        var schema = FormatsSchema.TryRead(root)!;
        var rows = ElemTableLayout.TryParse(PagedGzipStream.Read(root, "Global", "ElemTable")!, schema)!;
        var table = DocumentIncrementTable.TryParse(PagedGzipStream.Read(root, "Global", "DocumentIncrementTable")!, schema, out var failure)!;
        Assert.Null(failure);
        Assert.Equal(6, table.Increments.Count);
        var census = RecordRouting.Begin(schema, out failure)!;
        Assert.Null(failure);
        var storage = root.OpenStorage("Partitions");
        var frames = new List<PartitionFraming.Framed?>();
        var streamLengths = new List<long>();
        foreach (int partition in new[] { 0, 1, 3, 4, 5 })
        {
            using var stream = storage.OpenStream(partition.ToString());
            var raw = new byte[stream.Length];
            stream.ReadExactly(raw);
            Assert.True(RecordRouting.Collect(census, partition, raw, out failure), failure);
            RvtFileReader.CutPartition(raw, (census.Tags, census.IdWidth), new ChunkDecompressor(),
                out _, out failure, out var framed);
            Assert.Null(failure);
            Assert.NotNull(framed);
            frames.Add(framed with { Partition = partition });
            streamLengths.Add(raw.LongLength);
        }
        Assert.Equal(8050 + 88 + 1 + 90, census.Items.Count / 3);
        Assert.Equal(50851, census.KeyedRecords);
        var ids = rows.Select(r => (ulong)r.Id).ToHashSet();
        Assert.Equal(4, census.Holders.Keys.Count(id => !ids.Contains(id))); // records of ids the ElemTable does not declare stay in place
        var current = RecordRouting.Current(census, rows, table);
        Assert.Equal(68, census.Holders.Count(h => h.Value.Count > 1 && ids.Contains(h.Key)));
        Assert.Equal(68, current.Count); // the table names the latest holder, or a copy with its bytes, for every one of them
        Assert.All(current, pair => Assert.Contains(census.Holders[pair.Key], holder => holder.Partition == pair.Value));
        // the records dropped are exactly the copies of the other partitions, three channels each
        int stale = RecordRouting.StaleByPartition(census, current).Values.Sum(ranges => ranges.Count);
        Assert.Equal(census.Items.Count(i => current.ContainsKey(i.Owner)) - 3 * current.Count, stale);

        var reused = RecordRouting.Begin(schema, out _)!;
        Assert.True(RecordRouting.TryCollectFramed(reused, rows, frames, streamLengths));
        Assert.Equal(census.Items, reused.Items);
        var reusedCurrent = RecordRouting.Current(reused, rows, table);
        Assert.Equal(current.OrderBy(pair => pair.Key), reusedCurrent.OrderBy(pair => pair.Key));
        // where the lengths tell the copies apart the digest is the length, so compare which copies are the same
        foreach (var copies in reused.Digests.GroupBy(d => d.Key.Owner))
            foreach (var a in copies)
                foreach (var b in copies)
                    Assert.Equal(census.Digests[a.Key].AsSpan().SequenceEqual(census.Digests[b.Key]), a.Value.AsSpan().SequenceEqual(b.Value));
        var originalStale = RecordRouting.StaleByPartition(census, current);
        foreach (var (partition, ranges) in RecordRouting.StaleByPartition(reused, reusedCurrent))
            Assert.Equal(originalStale[partition], ranges);
    }

    [Fact]
    public void FramedRoutingHashesOnlyRepeatedOwnersInItemOrder()
    {
        var census = new RecordRouting.Census
        {
            Schema = FormatsSchema.TryParse(Schema())!, Tags = new(1, 2, 3, 4, 5), IdWidth = 4,
        };
        var first = new PartitionFraming.Framed([[1, 2, 3, 4, 5], [6, 7, 8, 9]],
            [new(101, 10, 1, 2), new(101, 20, 3, 1), new(102, 10, 4, 3)], census.IdWidth, Partition: 1)
        {
            KeyedRecordCount = 3,
        };
        var second = new PartitionFraming.Framed([[2, 3, 5], [6, 7, 9]],
            [new(101, 10, 0, 2), new(102, 10, 2, 3), new(101, 30, 5, 1)], census.IdWidth, Partition: 2);

        ElemTableLayout.Row[] rows = [new(10, 10, 0, 0, -1, 0)];
        Assert.False(RecordRouting.TryCollectFramed(census, rows, [first, null], [7, 8]));
        Assert.False(RecordRouting.TryCollectFramed(census, rows, [first, second with { Partition = 1 }], [7, 8]));
        Assert.Empty(census.Items);
        Assert.Empty(census.StreamLengths);
        Assert.True(RecordRouting.TryCollectFramed(census, rows, [first, second], [7, 8]));

        byte[] hash = System.Security.Cryptography.SHA256.HashData([2, 3, 5, 6, 7]);
        Assert.Equal(hash, census.Digests[(10, 1)]);
        Assert.Equal(hash, census.Digests[(10, 2)]);
        Assert.Equal(2, census.Digests.Count);
        Assert.Equal(3, census.KeyedRecords);
        Assert.Equal([5, 4], census.SegmentLengths[1]);
        var stale = RecordRouting.StaleByPartition(census, new() { [10] = 2 });
        Assert.Single(stale);
        Assert.Equal(new (long, int)[] { (1, 2), (4, 3) }, stale[1]);
    }

    [Fact]
    public void FramedRoutingNamesCopiesByLengthWhereTheirTotalLengthIsUnique()
    {
        var census = new RecordRouting.Census
        {
            Schema = FormatsSchema.TryParse(Schema())!, Tags = new(1, 2, 3, 4, 5), IdWidth = 4,
        };
        // Element 11 has one copy of 3 bytes and one of 4, the lengths element 10 has once: each element counts only its own.
        var frames = new List<PartitionFraming.Framed?>
        {
            new([[1, 2], [3, 4, 5]], [new(101, 10, 0, 2), new(101, 11, 2, 3)], census.IdWidth, Partition: 1),
            new([[1, 2, 3]], [new(101, 10, 0, 3)], census.IdWidth, Partition: 2),
            new([[8, 9], [10, 11, 12, 13]], [new(101, 10, 0, 2), new(101, 11, 2, 4)], census.IdWidth, Partition: 3),
            new([[15, 16, 17, 18]], [new(101, 10, 0, 4)], census.IdWidth, Partition: 4),
        };
        ElemTableLayout.Row[] rows = [new(10, 10, 0, 0, -1, 0), new(11, 11, 0, 0, -1, 0)];
        Assert.True(RecordRouting.TryCollectFramed(census, rows, frames, [17, 17, 17, 17]));

        Assert.Equal(System.Security.Cryptography.SHA256.HashData([1, 2]), census.Digests[(10, 1)]);
        Assert.Equal(BitConverter.GetBytes(3L), census.Digests[(10, 2)]);
        Assert.Equal(System.Security.Cryptography.SHA256.HashData([8, 9]), census.Digests[(10, 3)]);
        Assert.Equal(BitConverter.GetBytes(4L), census.Digests[(10, 4)]);
        Assert.Equal(BitConverter.GetBytes(3L), census.Digests[(11, 1)]);
        Assert.Equal(BitConverter.GetBytes(4L), census.Digests[(11, 3)]);
    }

    /// <summary>The bytes of the stale ranges leave the chunks: a range inside a chunk, a range that runs from one chunk into
    /// the next, a range at the very end. A chunk no range reaches is the same array.</summary>
    [Fact]
    public void Prune_RemovesTheRangesFromTheChunks_AlsoARangeThatRunsIntoTheNextChunk()
    {
        byte[][] chunks = [.. Enumerable.Range(0, 4).Select(chunk => Enumerable.Range(10 * chunk, 10).Select(value => (byte)value).ToArray())];

        var pruned = RecordRouting.Prune(chunks, [10, 10, 10, 10], [(2, 3), (8, 4), (15, 1), (38, 2)]);

        Assert.NotNull(pruned);
        Assert.Equal(new byte[] { 0, 1, 5, 6, 7 }, pruned[0]);
        Assert.Equal(new byte[] { 12, 13, 14, 16, 17, 18, 19 }, pruned[1]);
        Assert.Same(chunks[2], pruned[2]);
        Assert.Equal(new byte[] { 30, 31, 32, 33, 34, 35, 36, 37 }, pruned[3]);
        // chunks that are not the segments the ranges were measured in are left alone
        Assert.Null(RecordRouting.Prune(chunks, [10, 10, 10, 9], [(2, 3)]));
    }

    [Fact]
    public void PrunePartition_CompactsScratchWithoutChangingOriginalSegments()
    {
        using var scratch = new MemoryStream();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch));
        chunks.Add([0, 1, 2, 3, 4, 5, 6, 7]);
        chunks.Add([8, 9, 10]);
        chunks.Add([11, 12, 13, 14, 15]);
        chunks.Add([16, 17]);
        chunks.Add([18, 19]);
        byte[] original = chunks[0]; // Also keep a cached copy alive across the overlapping move.

        chunks.StreamName = "Partitions/7";
        var pruned = RecordRouting.PrunePartition(chunks, [8, 3, 5, 2, 2], [(1, 1), (7, 5), (14, 2), (16, 2)]);
        Assert.Equal("Partitions/7", pruned!.StreamName);

        Assert.NotNull(pruned);
        Assert.Same(chunks.Store, pruned.Store);
        Assert.Equal(5, pruned.Count);
        Assert.Equal(new byte[] { 0, 2, 3, 4, 5, 6 }, pruned[0]);
        Assert.Empty(pruned[1]);
        Assert.Equal(new byte[] { 12, 13 }, pruned[2]);
        Assert.Empty(pruned[3]);
        Assert.Same(chunks.Reference(4), pruned.Reference(4));
        Assert.Equal(28, scratch.Length);
        Assert.Equal(new byte[] { 0, 1, 2, 3, 4, 5, 6, 7 }, original);
        Assert.Equal(Enumerable.Range(0, 20).Select(i => (byte)i), chunks.SelectMany(c => c));
    }

    [Fact]
    public void PrunePartition_UsesResidentBytesEvenWhenThePartitionHasScratch()
    {
        using var scratch = new MemoryStream();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch));
        chunks.Add([1, 2, 3]);
        byte[] resident = [4, 5, 6];
        chunks.Add(new PartitionChunks.Chunk(resident.Length, resident, 0));

        var pruned = RecordRouting.PrunePartition(chunks, [3, 3], [(2, 2)]);

        Assert.NotNull(pruned);
        Assert.Equal(new byte[] { 1, 2 }, pruned[0]);
        Assert.Equal(new byte[] { 5, 6 }, pruned[1]);
        Assert.Equal(new byte[] { 4, 5, 6 }, resident);
    }

    [Fact]
    public void PrunePartition_ChecksLengthsBeforeReadingAndPropagatesScratchFailures()
    {
        using var scratch = new MemoryStream();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch));
        chunks.Add([1, 2, 3]);
        scratch.SetLength(1);

        Assert.Null(RecordRouting.PrunePartition(chunks, [2], [(1, 1)]));
        Assert.Throws<PartitionChunks.StorageFailure>(() => RecordRouting.PrunePartition(chunks, [3], [(1, 1)]));
        Assert.Equal(1, scratch.Length);
    }

    /// <summary>After the pruning the framing reads every record that stays from the pruned chunks, at the offset it has there:
    /// a record behind removed ones, one that runs from a chunk into the next, a record of a family document, and a record
    /// behind a chunk that was removed whole.</summary>
    [Fact]
    public void OnPruned_ReadsEveryRecordThatStays_FromThePrunedChunks()
    {
        // every byte holds its offset in the stream
        List<byte[]> chunks = [.. Enumerable.Range(0, 4).Select(chunk => Enumerable.Range(10 * chunk, 10).Select(value => (byte)value).ToArray())];
        (long Start, int Length)[] stale = [(2, 3), (8, 4), (38, 2)];
        var framed = new PartitionFraming.Framed(chunks,
            [new(101, 1, 0, 2), new(101, 2, 2, 3), new(101, 3, 5, 3), new(101, 4, 8, 4), new(101, 5, 12, 6), new(102, 6, 18, 5), new(101, 7, 30, 8), new(101, 8, 38, 2)],
            4, 3)
        {
            FamilyEntityCandidates = [new("key", new(102, 9, 23, 4))],
            FamilyKeys = new HashSet<string> { "key" },
            FamilyAnnotationItems = [("note", new(102, 10, 30, 3))],
        };

        RecordRouting.Drop(framed.Items, stale);
        var pruned = RecordRouting.Prune(chunks, [10, 10, 10, 10], stale)!;
        var onPruned = RecordRouting.OnPruned(framed, pruned, stale);

        Assert.Same(pruned, onPruned.Segments);
        Assert.Equal((3, 4), (onPruned.Partition, onPruned.IdWidth));
        Assert.Same(framed.FamilyKeys, onPruned.FamilyKeys);
        Assert.Equal([1UL, 3UL, 5UL, 6UL, 7UL], onPruned.Items.Select(item => item.Owner));
        Assert.Equal([0L, 2L, 5L, 11L, 23L], onPruned.Items.Select(item => item.Offset));
        // the bytes are those the record had at its offset before the pruning
        Assert.Equal(new byte[][] { [0, 1], [5, 6, 7], [12, 13, 14, 15, 16, 17], [18, 19, 20, 21, 22], [30, 31, 32, 33, 34, 35, 36, 37] },
            onPruned.Items.Select(item => BytesOf(onPruned, item)));
        var family = Assert.Single(onPruned.FamilyEntityCandidates);
        Assert.Equal("key", family.ContentKey);
        Assert.Equal(new byte[] { 23, 24, 25, 26 }, BytesOf(onPruned, family.Item));
        // the graphics a tag family draws (the title of a viewport, a room tag) are read from these records by the print
        var annotation = Assert.Single(onPruned.FamilyAnnotationItems!);
        Assert.Equal("note", annotation.Key);
        Assert.Equal(new byte[] { 30, 31, 32 }, BytesOf(onPruned, annotation.Item));

        // a chunk removed whole leaves an empty chunk; the record behind it is read from the next one
        List<byte[]> three = [[0, 1, 2, 3], [4, 5, 6, 7], [8, 9, 10, 11]];
        var whole = new PartitionFraming.Framed(three, [new(101, 1, 2, 2), new(101, 2, 8, 3)], 4);
        var cut = RecordRouting.OnPruned(whole, RecordRouting.Prune(three, [4, 4, 4], [(4, 4)])!, [(4, 4)]);
        Assert.Equal(new byte[][] { [2, 3], [8, 9, 10] }, cut.Items.Select(item => BytesOf(cut, item)));

        static byte[] BytesOf(PartitionFraming.Framed frame, PartitionFraming.ProjectItem item)
        {
            var (data, start, _) = frame.Bytes(item);
            return data[start..(start + item.Length)];
        }
    }
}
