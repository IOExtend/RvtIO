using System.Buffers.Binary;
using RvtIO.Parsing;
using RvtIO.Writing;
using Xunit;

namespace RvtIO.Tests;

public sealed class ArchiveContentsTests
{
    private static SchemaDocument IndexSchema(ushort tag) => new()
    {
        Classes =
        [
            new(tag, "DocumentStorageIndexImpl", 0, 1,
                [new("m_bSingleUser", 1, 0, 0, null, null, null, null)], [])
        ]
    };

    private static byte[] Index(ushort tag, byte singleUser, byte trailing)
    {
        byte[] index = [0, 0, singleUser, trailing, 0, 0, 0];
        BinaryPrimitives.WriteUInt16LittleEndian(index, tag);
        return index;
    }

    private static byte[] Header(uint version, byte marker = 0)
    {
        var bytes = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, ArchiveContents.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), version);
        bytes[8] = marker;
        return bytes;
    }

    [Theory]
    [InlineData(26u)]
    [InlineData(31u)]
    public void ForTarget_KeepsSourceIndexWithTargetHeader_WhenItsVersionIsOlderOrEqual(uint targetVersion)
    {
        var sourceDoc = IndexSchema(1342);
        var targetDoc = IndexSchema(1285);
        byte[] targetHeader = Header(targetVersion, 2);
        byte[] source = PageCodec.EncodePadded([.. Header(31, 1), .. GzipMember.Write(Index(1342, 0, 3))]);
        byte[] profile = PageCodec.EncodePadded([.. targetHeader, .. GzipMember.Write(Index(1285, 1, 4))]);

        byte[] rewritten = Assert.IsType<byte[]>(ArchiveContents.ForTarget(source, profile, sourceDoc, targetDoc,
            new(sourceDoc, targetDoc, 8)));

        Assert.Equal(PageCheckStatus.Valid, PageCodec.Verify(rewritten).Status);
        Assert.Equal(targetHeader, rewritten[..targetHeader.Length]);
        Assert.Equal(Index(1285, 0, 3), PagedGzipStream.InflateMember(rewritten, targetHeader.Length));
    }

    [Fact]
    public void ForTarget_KeepsTheSourceHeader_WhenTheProfileIsNewer()
    {
        byte[] source = Header(26, 1);
        byte[] profile = Header(27, 2);
        var doc = IndexSchema(1285);

        Assert.Same(source, ArchiveContents.ForTarget(source, profile, doc, doc, new(doc, doc, 8)));
    }

    [Fact]
    public void ForTarget_WithoutAProfileHeader_KeepsTheSourceHeader()
    {
        byte[] source = Header(31);
        var doc = IndexSchema(1285);
        var transcoder = new R22Transcoder(doc, doc, 8);
        Assert.Same(source, ArchiveContents.ForTarget(source, null, doc, doc, transcoder));
        Assert.Null(ArchiveContents.ForTarget(null, Header(26), doc, doc, transcoder));
        Assert.Null(ArchiveContents.ForTarget([1, 2, 3], Header(26), doc, doc, transcoder));
    }

    [Fact]
    public void ForTarget_RefusesACorruptSourceIndex()
    {
        var doc = IndexSchema(1285);
        byte[] member = GzipMember.Write(Index(1285, 0, 3));
        member[^8] ^= 1;
        byte[] source = PageCodec.EncodePadded([.. Header(31), .. member]);
        byte[] profile = PageCodec.EncodePadded([.. Header(26), .. GzipMember.Write(Index(1285, 1, 4))]);

        Assert.Throws<DowngradeRefusedException>(
            () => ArchiveContents.ForTarget(source, profile, doc, doc, new(doc, doc, 8)));
    }

    [Fact]
    public void ForTarget_RewritesAnIndexAcrossSeveralPages()
    {
        var sourceDoc = IndexSchema(1342);
        var targetDoc = IndexSchema(1285);
        byte[] trailing = new byte[3 * PagedGzipStream.PageDataLength];
        new Random(26).NextBytes(trailing);
        byte[] source = PageCodec.EncodePadded([.. Header(28), .. GzipMember.Write([.. Index(1342, 0, 3), .. trailing])]);
        byte[] profile = PageCodec.EncodePadded([.. Header(27), .. GzipMember.Write(Index(1285, 1, 4))]);
        Assert.True(source.Length > 2 * PagedGzipStream.PageStride);

        byte[] result = Assert.IsType<byte[]>(ArchiveContents.ForTarget(source, profile, sourceDoc, targetDoc,
            new(sourceDoc, targetDoc, 8)));

        Assert.Equal(PageCheckStatus.Valid, PageCodec.Verify(result).Status);
        byte[] logical = Assert.IsType<byte[]>(PagedGzipStream.RemoveSegments(result));
        Assert.Equal(Header(27), logical[..12]);
        Assert.Equal([.. Index(1285, 0, 3), .. trailing], PagedGzipStream.InflateMember(logical, 12));
    }

    [Fact]
    public void TryReadVersion_RejectsForeignBytes()
    {
        Assert.False(ArchiveContents.TryReadVersion([0x62, 0x19, 0x22, 0x06, 0, 0, 0, 26], out _));
        Assert.True(ArchiveContents.TryReadVersion(Header(28), out uint version));
        Assert.Equal(28u, version);
    }
}
