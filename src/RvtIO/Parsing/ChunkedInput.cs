using System.Buffers.Binary;

namespace RvtIO.Parsing;

/// <summary>Reads the chunks of a stream as one run of bytes. A chunk kept in scratch storage is loaded when a read needs it.</summary>
internal sealed class ChunkedInput
{
    private readonly IReadOnlyList<byte[]> _chunks;
    private readonly long[] _starts;
    private int _current = -1;
    private byte[] _data = [];

    internal ChunkedInput(IReadOnlyList<byte[]> chunks)
    {
        _chunks = chunks;
        _starts = new long[chunks.Count + 1];
        for (int index = 0; index < chunks.Count; index++)
            _starts[index + 1] = _starts[index] + PartitionChunks.LengthAt(chunks, index);
    }

    internal long Length => _starts[^1];

    private int Locate(long at)
    {
        if (_current < 0 || at < _starts[_current] || at >= _starts[_current + 1])
        {
            int index = Array.BinarySearch(_starts, at);
            if (index < 0) index = ~index - 1;
            while (at == _starts[index + 1]) index++;
            _data = _chunks[index];
            _current = index;
        }
        return (int)(at - _starts[_current]);
    }

    internal (byte[] Data, int Offset) Bytes(long at, int count)
    {
        int offset = Locate(at);
        if (count <= _data.Length - offset) return (_data, offset);
        var buffer = new byte[count];
        Copy(at, buffer);
        return (buffer, 0);
    }

    /// <summary>Reads a scan window, borrowing one chunk where possible or reusing a buffer for a window across chunks.</summary>
    internal (byte[] Data, int Offset) Window(long at, int count, ref byte[]? buffer)
    {
        int offset = Locate(at);
        if (count <= _data.Length - offset) return (_data, offset);
        if (buffer == null || buffer.Length < count) buffer = GC.AllocateUninitializedArray<byte>(count);
        Copy(at, buffer.AsSpan(0, count));
        return (buffer, 0);
    }

    private void Copy(long at, Span<byte> buffer)
    {
        for (int copied = 0; copied < buffer.Length;)
        {
            int offset = Locate(at + copied);
            int length = Math.Min(buffer.Length - copied, _data.Length - offset);
            _data.AsSpan(offset, length).CopyTo(buffer[copied..]);
            copied += length;
        }
    }

    internal ReadOnlySpan<byte> Span(long at, int count)
    {
        var (data, offset) = Bytes(at, count);
        return data.AsSpan(offset, count);
    }

    internal uint UInt32(long at) => BinaryPrimitives.ReadUInt32LittleEndian(Span(at, 4));

    internal void CopyTail(long at, Stream output)
    {
        while (at < Length)
        {
            int offset = Locate(at);
            int length = _data.Length - offset;
            output.Write(_data, offset, length);
            at += length;
        }
    }

    internal void AppendTail(long at, PartitionChunks output)
    {
        int offset = Locate(at);
        var stored = _chunks as PartitionChunks;
        bool sameStorage = stored != null && ReferenceEquals(stored.Store, output.Store);
        for (int index = _current; index < _chunks.Count; index++, offset = 0)
        {
            int length = PartitionChunks.LengthAt(_chunks, index) - offset;
            if (length == 0) continue;

            if (sameStorage)
            {
                var chunk = stored!.Reference(index);
                if (offset == 0)
                {
                    output.Add(chunk);
                    continue;
                }
                if (chunk.Memory == null)
                {
                    output.Add(new PartitionChunks.Chunk(length, null, checked(chunk.Offset + offset)));
                    continue;
                }
            }

            var data = _chunks[index];
            output.Add(offset == 0 ? data : data[offset..]);
        }
    }
}
