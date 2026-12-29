using IOScene;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Scene arrays kept in scratch: whole-array copies, element reads at page edges and the chunk read last.</summary>
public class StoredArrayTests
{
    [Fact]
    public void CopyToReturnsEveryElementAcrossPages()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        int[] values = Enumerable.Range(0, 40_000).Select(i => i * 3 - 7).ToArray();
        var stored = scratch.Store(values);

        ICollection<int> collection = stored;
        int[] copy = new int[values.Length + 2];
        collection.CopyTo(copy, 1);

        Assert.Equal(values, copy.AsSpan(1, values.Length).ToArray());
        Assert.Equal(0, copy[0]);
        Assert.Equal(0, copy[^1]);
        Assert.Equal(values, stored.ToArray());
        Assert.Equal(values, stored.AsEnumerable().ToArray());
        foreach (int edge in new[] { 0, 16_383, 16_384, 32_767, 32_768, 39_999 })
            Assert.Equal(values[edge], stored[edge]);
    }

    [Fact]
    public void CopyToKeepsWholeVectorsAndRejectsASmallDestination()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var vectors = Enumerable.Range(0, 5_000).Select(i => new Vector3d(i, -i * 0.5, i * 1e-3)).ToArray();
        var stored = scratch.Store(vectors);

        ICollection<Vector3d> collection = stored;
        var copy = new Vector3d[vectors.Length];
        collection.CopyTo(copy, 0);

        Assert.Equal(vectors, copy);
        Assert.Throws<ArgumentException>(() => collection.CopyTo(new Vector3d[vectors.Length - 1], 0));
        Assert.Throws<NotSupportedException>(() => collection.Add(default));
        Assert.True(collection.IsReadOnly);
        Assert.True(collection.Contains(vectors[4_321]));
        Assert.False(collection.Contains(new Vector3d(1, 2, 3)));
    }

    [Fact]
    public void EmptyArrayCopiesNothing()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var stored = scratch.Store(Array.Empty<int>());

        ((ICollection<int>)stored).CopyTo([], 0);

        Assert.Empty(stored);
    }

    [Fact]
    public void ChunkReadLastIsReusedUntilAnotherChunkIsRead()
    {
        using var stream = new MemoryStream();
        var backing = new PartitionChunks.Backing(stream);
        var first = backing.Add(new byte[] { 1, 2, 3, 4 });
        var second = backing.Add(new byte[] { 5, 6, 7, 8 });

        byte[] firstBytes = backing.Read(first);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, firstBytes);
        Assert.Same(firstBytes, backing.Read(first));
        Assert.Equal(new byte[] { 5, 6, 7, 8 }, backing.Read(second));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, backing.Read(first));
    }

    [Fact]
    public void RewrittenChunkIsReadByItsNewIdentity()
    {
        using var stream = new MemoryStream();
        var backing = new PartitionChunks.Backing(stream);
        var original = backing.Add(new byte[] { 1, 2, 3, 4 });
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, backing.Read(original));

        var rewritten = backing.Overwrite(original.Offset, new byte[] { 9, 8, 7, 6 }, 4);

        Assert.Equal(new byte[] { 9, 8, 7, 6 }, backing.Read(rewritten));
        Assert.Equal(new byte[] { 9, 8, 7, 6 }, backing.Read(rewritten));
    }
}
