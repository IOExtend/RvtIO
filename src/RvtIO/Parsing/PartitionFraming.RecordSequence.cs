using RvtIO.Internal;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using ICSharpCode.SharpZipLib.Checksum;

namespace RvtIO.Parsing;

internal static partial class PartitionFraming
{
    // The common case borrows records from a verified member. Only a record crossing a member
    // boundary needs a copy, and the copy grows with the bytes read rather than the declared size.
    private sealed class RecordSequence(int idWidth, Action<Record> onRecord, IReadOnlySet<ulong>? omitOwners, bool verifyChecksums)
    {
        private const int RetainedBytes = 8 * 1024 * 1024;
        private const int OmitThreshold = 1024 * 1024;
        private readonly byte[] _header = new byte[16];
        private readonly byte[] _footer = new byte[4];
        private readonly Adler32? _checksum = verifyChecksums ? new() : null;
        private byte[] _carry = [];
        private int _block, _channel, _headerLength, _received, _itemLength;
        private long _start, _bytes, _count, _bodyBytes;
        private bool _omit;
        private string _key = "";
        private FastSet<ulong> _owners = null!;

        internal void Begin(int block, string key, int channel, FastSet<ulong> owners, long start)
        {
            _block = block;
            _key = key;
            _channel = channel;
            _owners = owners;
            _headerLength = idWidth + (channel == 101 ? 4 : 8);
            _start = start;
            _bytes = _count = _bodyBytes = 0;
        }

        internal void Read(ReadOnlyMemory<byte> fragment)
        {
            while (!fragment.IsEmpty)
            {
                if (_received == 0 && fragment.Length >= _headerLength)
                {
                    int length = ItemLength(fragment.Span);
                    if (fragment.Length >= length)
                    {
                        Visit(fragment[..length]);
                        fragment = fragment[length..];
                        continue;
                    }
                }

                if (_itemLength == 0)
                {
                    int count = Math.Min(fragment.Length, _headerLength - _received);
                    fragment.Span[..count].CopyTo(_header.AsSpan(_received));
                    _received += count;
                    fragment = fragment[count..];
                    if (_received < _headerLength) return;

                    _itemLength = ItemLength(_header);
                    ulong owner = Owner(_header);
                    _omit = _checksum != null ||
                        _itemLength >= OmitThreshold && owner != Terminator && omitOwners?.Contains(owner) == true;
                    _checksum?.Reset();
                    if (!_omit)
                    {
                        Reserve(_headerLength);
                        _header.AsSpan(0, _headerLength).CopyTo(_carry);
                    }
                }

                int added = Math.Min(fragment.Length, _itemLength - _received);
                int end = _received + added;
                if (_omit)
                {
                    int footerAt = _itemLength - 4;
                    int bodyEnd = Math.Min(footerAt, end);
                    if (_checksum != null && _channel != 101 && bodyEnd > _received)
                        UpdateChecksum(_checksum, fragment[..(bodyEnd - _received)]);
                    int copyAt = Math.Max(footerAt, _received);
                    if (copyAt < end)
                        fragment.Span.Slice(copyAt - _received, end - copyAt).CopyTo(_footer.AsSpan(copyAt - footerAt));
                }
                else
                {
                    Reserve(end);
                    fragment.Span[..added].CopyTo(_carry.AsSpan(_received));
                }
                _received = end;
                fragment = fragment[added..];
                if (_received != _itemLength) continue;

                if (_omit)
                    Visit(_header, _footer, _itemLength, default, default);
                else
                    Visit(_carry.AsMemory(0, _itemLength));
                if (_carry.Length > RetainedBytes) _carry = [];
                _received = _itemLength = 0;
            }
        }

        internal long End(long expectedCount, long expectedBodyBytes)
        {
            Require(_received == 0, "bounds");
            Require(_count == expectedCount && _bodyBytes == expectedBodyBytes, "chain-counts");
            return _bytes;
        }

        private ulong Terminator => idWidth == 8 ? ulong.MaxValue : uint.MaxValue;

        private ulong Owner(ReadOnlySpan<byte> header) => idWidth == 8
            ? BinaryPrimitives.ReadUInt64LittleEndian(header) : BinaryPrimitives.ReadUInt32LittleEndian(header);

        private int ItemLength(ReadOnlySpan<byte> header)
        {
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(header[(_headerLength - 4)..]);
            Require(size <= int.MaxValue - _headerLength - 4, "record-length");
            return _headerLength + (int)size + 4;
        }

        private void Visit(ReadOnlyMemory<byte> item) => Visit(item.Span, item.Span[^4..], item.Length,
            item[_headerLength..^4], item);

        private void Visit(ReadOnlySpan<byte> header, ReadOnlySpan<byte> footer, int length,
            ReadOnlyMemory<byte> body, ReadOnlyMemory<byte> item)
        {
            int bodySize = length - _headerLength - 4;
            Require(BinaryPrimitives.ReadUInt32LittleEndian(footer) == bodySize, "record-footer");
            ulong owner = Owner(header);
            uint extra = _channel == 101 ? 0 : BinaryPrimitives.ReadUInt32LittleEndian(header[idWidth..]);
            if (_checksum != null && _channel != 101 && (owner != Terminator || bodySize != 0))
            {
                if (_itemLength == 0)
                {
                    _checksum.Reset();
                    UpdateChecksum(_checksum, body);
                }
                if ((uint)_checksum.Value != extra)
                    throw new InvalidDataException($"Record has a mismatched Adler-32 checksum (block {_block}, channel {_channel}, owner {owner}).");
            }
            if (owner != Terminator) _owners.Add(owner);
            onRecord(new Record(_block, _key, _channel, owner, extra, body, item, _start + _bytes));
            _count++;
            _bodyBytes += bodySize;
            _bytes += length;
        }

        private static void UpdateChecksum(Adler32 checksum, ReadOnlyMemory<byte> body)
        {
            if (MemoryMarshal.TryGetArray(body, out var slice)) checksum.Update(slice);
            else checksum.Update(body.ToArray());
        }

        private void Reserve(int size)
        {
            if (size <= _carry.Length) return;
            int capacity = (int)Math.Min(_itemLength, Math.Max(size, 2L * _carry.Length));
            var next = GC.AllocateUninitializedArray<byte>(capacity);
            if (_carry.Length != 0) _carry.AsSpan(0, Math.Min(_received, _carry.Length)).CopyTo(next);
            _carry = next;
        }
    }
}
