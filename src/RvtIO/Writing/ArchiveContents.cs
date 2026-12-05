using System.Buffers.Binary;
using RvtIO.Parsing;

namespace RvtIO.Writing;

/// <summary>
/// Rewrites the document storage index in <c>Contents</c> using the target archive header
/// and the source model's storage and worksharing metadata.
/// </summary>
internal static class ArchiveContents
{
    internal const uint Magic = 0x05221962;

    private const int VersionOffset = 4;
    private const int HeaderLength = 8;
    private const string IndexClass = "DocumentStorageIndexImpl";

    /// <summary>True when the bytes are an archive header and its version is read.</summary>
    internal static bool TryReadVersion(byte[]? contents, out uint version)
    {
        version = 0;
        if (contents is null || contents.Length < HeaderLength) return false;
        if (BinaryPrimitives.ReadUInt32LittleEndian(contents) != Magic) return false;
        version = BinaryPrimitives.ReadUInt32LittleEndian(contents.AsSpan(VersionOffset, 4));
        return true;
    }

    internal static byte[]? ForTarget(byte[]? sourceContents, byte[]? profileContents,
        SchemaDocument sourceDoc, SchemaDocument targetDoc, R22Transcoder transcoder)
    {
        if (!TryReadVersion(profileContents, out uint target)) return sourceContents;
        if (!TryReadVersion(sourceContents, out uint source)) return null;
        if (target > source) return sourceContents;

        var (sourceIndex, _) = ReadIndex(sourceContents!, sourceDoc, "source");
        var (_, targetHeader) = ReadIndex(profileContents!, targetDoc, "target profile");
        byte[]? index = transcoder.PayloadWithTail(sourceIndex, 0, sourceIndex.Length, out string? failure);
        if (index is null)
            throw new DowngradeRefusedException("contents-transcode-failed",
                $"Contents cannot be rewritten for the target release: {failure}");

        return PageCodec.EncodePadded([.. targetHeader, .. GzipMember.Write(index)]);
    }

    private static (byte[] Index, byte[] Header) ReadIndex(byte[] stored, SchemaDocument document, string role)
    {
        if (PageCodec.Verify(stored).Status is PageCheckStatus.BadPage or PageCheckStatus.BadTail)
            throw new DowngradeRefusedException("contents-transcode-failed", $"Contents in the {role} fails page parity.");
        byte[]? body = PagedGzipStream.RemoveSegments(stored) ?? PagedGzipStream.RemoveSegments(stored, tolerateTail: true);
        if (body != null)
        {
            int offset = body.AsSpan(HeaderLength).IndexOf((ReadOnlySpan<byte>)[0x1F, 0x8B, 8, 0, 0, 0, 0, 0, 0, 0x0B]);
            if (offset >= 0)
            {
                offset += HeaderLength;
                byte[]? index = PagedGzipStream.InflateMember(body, offset);
                var indexClass = document.Classes.FirstOrDefault(c => c.Name == IndexClass);
                if (index is { Length: >= sizeof(ushort) } && indexClass?.Id == BinaryPrimitives.ReadUInt16LittleEndian(index))
                    return (index, body[..offset]);
            }
        }
        throw new DowngradeRefusedException("contents-transcode-failed", $"The document storage index in Contents of the {role} could not be read.");
    }
}
