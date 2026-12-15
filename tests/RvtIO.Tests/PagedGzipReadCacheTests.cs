using System.IO.Compression;
using OpenMcdf;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The read cache of the paged gzip streams, on compound files built here with OpenMcdf: no private file is needed.
/// A file is changed while a scope is open to see which streams the scope kept: a kept stream still gives the bytes it decoded
/// first, any other stream is decoded again and gives the new bytes.</summary>
public sealed class PagedGzipReadCacheTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "rvtio-gzcache-" + Guid.NewGuid().ToString("N"));

    public PagedGzipReadCacheTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static byte[] Payload(int seed, int length)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    /// <summary>The raw stream: one stored gzip member, behind the 8-byte prefix of a Global stream when <paramref name="prefix"/> is set.
    /// A stored member of one length has one raw length, whatever its bytes.</summary>
    private static byte[] Raw(byte[] payload, bool prefix)
    {
        using var member = new MemoryStream();
        using (var gzip = new GZipStream(member, CompressionLevel.NoCompression, leaveOpen: true)) gzip.Write(payload);
        return prefix ? [.. new byte[PagedGzipStream.PrefixLength], .. member.ToArray()] : member.ToArray();
    }

    private static void Put(RootStorage root, string storage, string stream, byte[] raw)
    {
        var parent = root.TryOpenStorage(storage, out var existing) ? existing : root.CreateStorage(storage);
        using var data = parent.CreateStream(stream);
        data.Write(raw);
    }

    private string Create(string name, byte[] formats, byte[] global, byte[] elemTable)
    {
        string path = Path.Combine(_folder, name);
        using var root = RootStorage.Create(path, OpenMcdf.Version.V3);
        Put(root, "Formats", "Latest", Raw(formats, prefix: false));
        Put(root, "Global", "Latest", Raw(global, prefix: true));
        Put(root, "Global", "ElemTable", Raw(elemTable, prefix: true));
        return path;
    }

    private static void Replace(RootStorage root, string storage, string stream, byte[] raw)
    {
        using var data = root.OpenStorage(storage).OpenStream(stream);
        data.Position = 0;
        data.Write(raw);
        data.SetLength(raw.Length);
    }

    [Theory]
    [InlineData("Formats", "Latest", true)]
    [InlineData("Global", "Latest", true)]
    [InlineData("Global", "ElemTable", false)]
    [InlineData("Global", "ContentDocuments", false)]
    [InlineData("Global", "History", false)]
    [InlineData("Global", "DocumentIncrementTable", false)]
    [InlineData("Formats", "Other", false)]
    public void ARead_KeepsOnlyTheTwoStreamsItDecodesAgainAndAgain(string storage, string stream, bool kept) =>
        Assert.Equal(kept, PagedGzipStream.ReadCache.Keeps(storage, stream));

    [Fact]
    public void AScope_ServesTheKeptStreamsFromItsFirstDecode_AndDecodesTheOthersAgain()
    {
        byte[] formats = Payload(1, 3_000), global = Payload(2, 5_000), elemTable = Payload(3, 4_000);
        byte[] formatsNew = Payload(4, 3_000), globalNew = Payload(5, 5_000), elemTableNew = Payload(6, 4_000);
        string path = Create("a.rvt", formats, global, elemTable);
        using var root = RootStorage.Open(path, FileMode.Open);

        using (PagedGzipStream.ReadCache.Use(root))
        {
            Assert.Equal(formats, PagedGzipStream.Read(root, "Formats", "Latest"));
            Assert.Equal(global, PagedGzipStream.Read(root, "Global", "Latest"));
            Assert.Equal(elemTable, PagedGzipStream.Read(root, "Global", "ElemTable"));
            Replace(root, "Formats", "Latest", Raw(formatsNew, prefix: false));
            Replace(root, "Global", "Latest", Raw(globalNew, prefix: true));
            Replace(root, "Global", "ElemTable", Raw(elemTableNew, prefix: true));

            Assert.Equal(formats, PagedGzipStream.Read(root, "Formats", "Latest"));
            Assert.Equal(global, PagedGzipStream.Read(root, "Global", "Latest"));
            Assert.Equal(elemTableNew, PagedGzipStream.Read(root, "Global", "ElemTable"));
        }

        Assert.Equal(formatsNew, PagedGzipStream.Read(root, "Formats", "Latest"));
        Assert.Equal(globalNew, PagedGzipStream.Read(root, "Global", "Latest"));
    }

    [Fact]
    public void ACachedRead_GivesEveryCallerItsOwnCopyAndTheRawLength()
    {
        byte[] global = Payload(2, 5_000);
        string path = Create("a.rvt", Payload(1, 3_000), global, Payload(3, 4_000));
        using var root = RootStorage.Open(path, FileMode.Open);
        long expectedRaw = Raw(global, prefix: true).Length;

        using var scope = PagedGzipStream.ReadCache.Use(root);
        var first = PagedGzipStream.Read(root, "Global", "Latest", out long firstLength)!;
        first[0] ^= 0xFF;
        first[^1] ^= 0xFF;
        var second = PagedGzipStream.Read(root, "Global", "Latest", out long secondLength)!;

        Assert.NotSame(first, second);
        Assert.Equal(global, second);
        Assert.Equal(expectedRaw, firstLength);
        Assert.Equal(expectedRaw, secondLength);
    }

    [Fact]
    public void AScope_KeepsAStreamThatDoesNotDecodeAsNull_AndAMissingOneAsNull()
    {
        byte[] global = Payload(2, 5_000);
        string path = Create("a.rvt", Payload(1, 3_000), global, Payload(3, 4_000));
        using var root = RootStorage.Open(path, FileMode.Open);
        byte[] damaged = Raw(global, prefix: true);
        damaged[^1] ^= 1;
        Replace(root, "Global", "Latest", damaged);

        using (PagedGzipStream.ReadCache.Use(root))
        {
            Assert.Null(PagedGzipStream.Read(root, "Global", "Latest", out long length));
            Assert.Equal(damaged.Length, length);
            Replace(root, "Global", "Latest", Raw(global, prefix: true));
            Assert.Null(PagedGzipStream.Read(root, "Global", "Latest", out length));
            Assert.Equal(damaged.Length, length);
            Assert.Null(PagedGzipStream.Read(root, "Formats", "Missing", out length));
            Assert.Equal(0, length);
        }

        Assert.Equal(global, PagedGzipStream.Read(root, "Global", "Latest"));
    }

    [Fact]
    public void AScope_ServesOnlyItsOwnFile_AndAnInnerScopeGivesTheOuterOneBack()
    {
        byte[] globalA = Payload(2, 5_000), globalB = Payload(7, 5_000), globalNew = Payload(8, 5_000);
        string pathA = Create("a.rvt", Payload(1, 3_000), globalA, Payload(3, 4_000));
        string pathB = Create("b.rvt", Payload(4, 3_000), globalB, Payload(6, 4_000));
        using var rootA = RootStorage.Open(pathA, FileMode.Open);
        using var rootB = RootStorage.Open(pathB, FileMode.Open);

        using (PagedGzipStream.ReadCache.Use(rootA))
        {
            Assert.Equal(globalA, PagedGzipStream.Read(rootA, "Global", "Latest"));
            Assert.Equal(globalB, PagedGzipStream.Read(rootB, "Global", "Latest"));
            using (PagedGzipStream.ReadCache.Use(rootB))
            {
                Assert.Equal(globalB, PagedGzipStream.Read(rootB, "Global", "Latest"));
                Replace(rootA, "Global", "Latest", Raw(globalNew, prefix: true));
                Assert.Equal(globalNew, PagedGzipStream.Read(rootA, "Global", "Latest"));
            }

            Assert.Equal(globalA, PagedGzipStream.Read(rootA, "Global", "Latest"));
        }

        Assert.Equal(globalNew, PagedGzipStream.Read(rootA, "Global", "Latest"));
    }

    [Fact]
    public void AScope_FlowsIntoTheParallelWorkOfTheRead()
    {
        byte[] formats = Payload(1, 3_000);
        string path = Create("a.rvt", formats, Payload(2, 5_000), Payload(3, 4_000));
        using var root = RootStorage.Open(path, FileMode.Open);

        using (PagedGzipStream.ReadCache.Use(root))
        {
            Assert.Equal(formats, PagedGzipStream.Read(root, "Formats", "Latest"));
            Replace(root, "Formats", "Latest", Raw(Payload(4, 3_000), prefix: false));

            var seen = new byte[]?[16];
            Parallel.For(0, seen.Length, index => seen[index] = PagedGzipStream.Read(root, "Formats", "Latest"));

            Assert.All(seen, bytes => Assert.Equal(formats, bytes));
        }
    }
}
