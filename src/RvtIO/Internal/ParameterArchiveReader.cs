using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace RvtIO.Internal;

/// <summary>Reads the binary values of a record already loaded from scratch.</summary>
internal ref struct ParameterArchiveReader(ReadOnlySpan<byte> bytes)
{
    private ReadOnlySpan<byte> remaining = bytes;
    internal int Remaining => remaining.Length;
    internal bool HasRemaining => !remaining.IsEmpty;
    internal byte ReadByte() => Take(1)[0];
    internal bool ReadBoolean() => ReadByte() != 0;
    internal ushort ReadUInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(sizeof(ushort)));
    internal uint ReadUInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(sizeof(uint)));
    internal int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(Take(sizeof(int)));
    internal long ReadInt64() => BinaryPrimitives.ReadInt64LittleEndian(Take(sizeof(long)));
    internal double ReadDouble() => BitConverter.Int64BitsToDouble(ReadInt64());

    internal int Read7BitEncodedInt()
    {
        uint value = 0;
        for (int shift = 0; shift < 28; shift += 7)
        {
            byte part = ReadByte();
            value |= (uint)(part & 0x7f) << shift;
            if (part < 0x80) return (int)value;
        }
        byte last = ReadByte();
        if (last > 0x0f) throw new InvalidDataException("Invalid archived parameter integer.");
        return (int)(value | (uint)last << 28);
    }

    internal string? ReadText()
    {
        int length = ReadInt32();
        return length == -1 ? null : ReadUtf16(length);
    }

    internal void SkipText()
    {
        int length = ReadInt32();
        if (length != -1) Take(checked(length * sizeof(char)));
    }

    /// <summary>Reads a count of items that each take at least <paramref name="minimumBytes"/> bytes. A count the rest of the
    /// record cannot hold is rejected before anything is allocated for it; -1 stands for an absent list when <paramref name="optional"/>.</summary>
    internal int ReadCount(int minimumBytes, bool optional = false)
    {
        int count = ReadInt32();
        if (count < (optional ? -1 : 0) || count > remaining.Length / minimumBytes)
            throw new InvalidDataException("Invalid archive record count.");
        return count;
    }

    internal string ReadString() => ReadUtf16(ReadInt32());

    private string ReadUtf16(int length) => new(MemoryMarshal.Cast<byte, char>(Take(checked(length * sizeof(char)))));

    internal ReadOnlySpan<byte> Take(int count)
    {
        if ((uint)count > (uint)remaining.Length) throw new EndOfStreamException("Truncated archive record.");
        var part = remaining[..count];
        remaining = remaining[count..];
        return part;
    }
}
