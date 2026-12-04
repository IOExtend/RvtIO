using System.Buffers.Binary;

namespace RvtIO.Writing;

/// <summary>
/// The <c>Contents</c> stream holds the archive version and a tagged
/// <c>DocumentStorageIndex</c>. A Revit release can share an archive version with
/// its predecessor while assigning a different class tag to the index.
/// The target profile supplies the compatible header and index together.
/// </summary>
internal static class ArchiveContents
{
    internal const uint Magic = 0x05221962;

    private const int VersionOffset = 4;

    /// <summary>True when the bytes are an archive header and its version is read.</summary>
    internal static bool TryReadVersion(byte[]? contents, out uint version)
    {
        version = 0;
        if (contents is null || contents.Length < VersionOffset + 4) return false;
        if (BinaryPrimitives.ReadUInt32LittleEndian(contents) != Magic) return false;
        version = BinaryPrimitives.ReadUInt32LittleEndian(contents.AsSpan(VersionOffset, 4));
        return true;
    }

    /// <summary>Uses a recognised profile header of the same or an older archive version.</summary>
    internal static byte[]? ForTarget(byte[]? sourceContents, byte[]? profileContents)
    {
        if (!TryReadVersion(profileContents, out uint target)) return sourceContents;
        if (!TryReadVersion(sourceContents, out uint source)) return null;
        return target <= source ? profileContents : sourceContents;
    }
}
