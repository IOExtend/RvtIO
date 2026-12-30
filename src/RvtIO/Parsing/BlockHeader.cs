using System.Buffers.Binary;

namespace RvtIO.Parsing;

/// <summary>
/// The geometry of a block of a partition stream for an element identifier of <see cref="Width"/> bytes (4 in the Revit 2022
/// layout, 8 in the releases after it):
/// <c>[owner:W][adler32:4][size:4][class tag:2][fields...][size:4]</c>, where <c>size</c> counts the class tag and the fields.
/// Every offset a decoder used to write as a literal for the 4-byte identifier (+8, +12, +14, +16) is derived from the width here.
/// </summary>
internal readonly struct BlockHeader(int width)
{
    /// <summary>The header of the 2022 layout and of every block the rewrite produces.</summary>
    internal static readonly BlockHeader Narrow = new(4);

    /// <summary>The header of a block with 8-byte identifiers.</summary>
    internal static readonly BlockHeader Wide = new(8);

    /// <summary>The header for a stream whose identifiers are <paramref name="width"/> bytes; null for any other width.</summary>
    internal static BlockHeader? ForWidth(int width) => width switch { 4 => Narrow, 8 => Wide, _ => null };

    /// <summary>The width of the owner identifier in bytes.</summary>
    internal int Width { get; } = width;

    /// <summary>Offset of the size that precedes the payload.</summary>
    internal int SizeOffset => Width + 4;

    /// <summary>Offset of the class tag, which is the first two bytes of the payload.</summary>
    internal int ClassOffset => Width + 8;

    /// <summary>Offset of the first field, after the class tag.</summary>
    internal int FieldsOffset => Width + 10;

    /// <summary>Bytes of a block with an empty payload: the header up to the payload and the trailing size.</summary>
    internal int MinimumLength => Width + 12;

    /// <summary>The length of a block whose payload is <paramref name="size"/> bytes.</summary>
    internal long Length(uint size) => (long)MinimumLength + size;

    /// <summary>The end of the block that starts at <paramref name="start"/>: after its trailing size.</summary>
    internal long End(int start, uint size) => start + Length(size);

    /// <summary>The offset where the fields end, in front of the trailing size.</summary>
    internal long FieldsEnd(int start, uint size) => End(start, size) - 4;

    /// <summary>The owner identifier at <paramref name="start"/>, read as the 32 low bits for a 4-byte width.</summary>
    internal uint Owner32(ReadOnlySpan<byte> data, int start) => BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(start));

    /// <summary>The size stored in front of the payload.</summary>
    internal uint Size(ReadOnlySpan<byte> data, int start) => BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(start + SizeOffset));

    /// <summary>The class tag of the block as the decoders number classes: a file read by its own layout stores other numbers, which
    /// <see cref="TfBlockDeserializer.CanonicalTag"/> maps to the Revit 2022 ones (the stored tag unchanged without such a layout).</summary>
    internal ushort ClassTag(ReadOnlySpan<byte> data, int start) =>
        TfBlockDeserializer.CanonicalTag(BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(start + ClassOffset)));

    /// <summary>The class word of the block (class tag and the half above it) with the tag canonical, as <see cref="ClassTag"/> gives it.</summary>
    internal uint ClassWord(ReadOnlySpan<byte> data, int start)
    {
        uint word = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(start + ClassOffset));
        return (word & 0xFFFF0000u) | TfBlockDeserializer.CanonicalTag((ushort)word);
    }

    /// <summary>True when a block of class <paramref name="classId"/> and payload size <paramref name="size"/> lies inside
    /// <paramref name="data"/> at <paramref name="start"/>: the stored size and class tag agree with the arguments, and the size
    /// is repeated after the payload. <paramref name="fieldsEnd"/> is then the offset where the fields end.</summary>
    internal bool IsBlock(ReadOnlySpan<byte> data, int start, uint size, ushort classId, out int fieldsEnd)
    {
        fieldsEnd = 0;
        long end = End(start, Math.Max(size, 0u));
        if (start < 0 || size < 4 || start > data.Length - MinimumLength || end > data.Length
            || Size(data, start) != size || ClassTag(data, start) != classId
            || BinaryPrimitives.ReadUInt32LittleEndian(data.Slice((int)end - 4)) != size)
            return false;
        fieldsEnd = (int)end - 4;
        return true;
    }
}
