using System.Buffers.Binary;

namespace RvtIO.Internal;

/// <summary>Writes a scratch record directly into its reusable buffer, in the format read by ParameterArchiveReader.</summary>
internal sealed class ParameterArchiveWriter
{
    private const int InitialCapacity = 64 * 1024;
    private byte[] buffer = new byte[InitialCapacity];

    internal int Length { get; private set; }
    internal int Capacity => buffer.Length;
    internal Span<byte> Buffer => buffer;
    internal Span<byte> Written => buffer.AsSpan(0, Length);

    internal void Reset()
    {
        Length = 0;
        if (buffer.Length > 2 * InitialCapacity) buffer = new byte[InitialCapacity];
    }

    internal Span<byte> Reserve(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        int start = Length;
        int end = checked(start + count);
        if (end > buffer.Length)
            Array.Resize(ref buffer, Math.Max(end, (int)Math.Min(Array.MaxLength, 2L * buffer.Length)));
        Length = end;
        return buffer.AsSpan(start, count);
    }

    internal void Write(byte value)
    {
        if (Length == buffer.Length) Reserve(1)[0] = value;
        else buffer[Length++] = value;
    }

    internal void Write(bool value) => Write((byte)(value ? 1 : 0));
    internal void WriteUInt16(ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(Reserve(sizeof(ushort)), value);
    internal void WriteUInt32(uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Reserve(sizeof(uint)), value);
    internal void Write(int value) => BinaryPrimitives.WriteInt32LittleEndian(Reserve(sizeof(int)), value);
    internal void Write(long value) => BinaryPrimitives.WriteInt64LittleEndian(Reserve(sizeof(long)), value);
    internal void Write(double value) => BinaryPrimitives.WriteDoubleLittleEndian(Reserve(sizeof(double)), value);
    internal void Write(ReadOnlySpan<byte> bytes) => bytes.CopyTo(Reserve(bytes.Length));

    internal void Write7BitEncodedInt(int value)
    {
        uint remaining = unchecked((uint)value);
        while (remaining >= 128)
        {
            Write((byte)((remaining & 0x7f) | 0x80));
            remaining >>= 7;
        }
        Write((byte)remaining);
    }
}
