using System.Buffers.Binary;
using System.Globalization;

namespace RvtIO.Parsing;

/// <summary>
/// Presents the partition streams of a file with 64-bit element identifiers to the readers that locate a block by its header
/// (<see cref="BlockHeader"/>) with the 4-byte owner of the Revit 2022 header. Only the owner of each record and block is
/// narrowed, to the document-local key of <see cref="ElementIdMap"/>; the size, the adler word, the class tag and every field are
/// copied exactly as the file stores them, and the fields are read by the layout of the file (<see cref="FileLayout"/>). A
/// stream is cut at the same item boundaries as the rewrite into the Revit 2022 layout cuts it (so no item runs into the next
/// chunk), and an item the grammar does not take is copied as it is.
/// </summary>
internal sealed class WideHeaderNarrower(int sourceWidth, ElementIdMap? ids)
{
    /// <summary>Where <see cref="Stream"/> wrote a block of its input: <see cref="At"/> in the concatenation of the chunks it returned,
    /// for <see cref="Length"/> bytes; the block was <see cref="SourceLength"/> bytes in the input.</summary>
    internal readonly record struct Placed(long At, int Length, int SourceLength);

    private readonly int _w = sourceWidth;

    /// <summary>Where and at which bytes the last <see cref="Stream"/> stopped before the end of its input or inside a section; null when it
    /// reached the end after a whole one.</summary>
    internal string? StoppedEarly { get; private set; }

    /// <summary>The chunks of one partition stream with narrowed owners, cut at item boundaries. <paramref name="placed"/>, when given,
    /// receives every block by its offset in the input. <paramref name="backing"/> keeps the result in scratch storage.</summary>
    internal PartitionChunks Stream(IReadOnlyList<byte[]> chunks, Dictionary<long, Placed>? placed = null,
        PartitionChunks.Backing? backing = null)
    {
        var input = new ChunkedInput(chunks);
        var result = new PartitionChunks(backing);
        using var output = new MemoryStream();
        long flushed = 0;
        void Flush(bool force)
        {
            if (output.Length > 0 && (force || output.Length >= 1 << 20))
            {
                flushed += output.Length;
                result.Add(output.ToArray());
                output.SetLength(0);
            }
        }
        void Item(long p, int length, bool block)
        {
            long at = flushed + output.Length;
            var (data, from) = input.Bytes(p, length);
            WriteNarrowed(data, from, length, output);
            if (block) placed?.Add(p, new(at, (int)(flushed + output.Length - at), length));
            Flush(false);
        }
        void Separator(long p, bool counted)
        {
            // ff*W [u32 k]? 00*8 in the source width, ff*4 ... in the narrow width
            var sep = new byte[(counted ? 4 : 0) + 4 + 8];
            sep.AsSpan(0, 4).Fill(0xFF);
            if (counted) BinaryPrimitives.WriteUInt32LittleEndian(sep.AsSpan(4), input.UInt32(p + _w));
            output.Write(sep);
        }
        var (at, complete) = WalkSections(input, Item, Separator, () => Flush(true));
        StoppedEarly = complete ? null : StopDetail(input, at);
        if (at < input.Length && input.Length - at > TfStreamWalker.MaxResidentChunk - output.Length)
        {
            // The tail cannot be read as one array: it keeps its own chunks.
            Flush(true);
            input.AppendTail(at, result);
        }
        else if (at < input.Length) input.CopyTail(at, output);
        Flush(true);
        return result;
    }

    /// <summary>Checks an unframed stream without copying it into narrow chunks.</summary>
    internal string? CheckSections(IReadOnlyList<byte[]> chunks)
    {
        var input = new ChunkedInput(chunks);
        var (at, complete) = WalkSections(input, null, null, null);
        return complete ? null : StopDetail(input, at);
    }

    private static string StopDetail(ChunkedInput input, long at) => at == input.Length
        ? string.Create(CultureInfo.InvariantCulture, $"the data ends inside a section, after {at:N0} decoded bytes")
        : string.Create(CultureInfo.InvariantCulture,
            $"the sections end at {at:N0} of {input.Length:N0} decoded bytes, at bytes {Convert.ToHexString(input.Span(at, (int)Math.Min(16, input.Length - at)))}; what follows was only searched for blocks");

    /// <summary>Walks the sections of a stream. Gives where the walk ended, and whether that is the end of the input after a whole section:
    /// input that ends after an item, before the separator that has to follow, is cut off although no byte is left.</summary>
    private (long At, bool Complete) WalkSections(ChunkedInput input, Action<long, int, bool>? item, Action<long, bool>? separator, Action? endSection)
    {
        int w = _w;
        long n = input.Length, p = 0;
        void Item(int length, bool block)
        {
            item?.Invoke(p, length, block);
            p += length;
        }
        void Separator(int length, bool counted)
        {
            separator?.Invoke(p, counted);
            p += length;
        }
        bool IsSeparator(long at) => at + w <= n && input.Span(at, w).IndexOfAnyExcept((byte)0xFF) < 0;
        bool IsZero(long at) => input.Span(at, 8).IndexOfAnyExcept((byte)0) < 0;
        // A separator stores an empty item: its two size words, after the owner and the count where it has one, are zero.
        bool IsWholeSeparator(long at, int sizes) => at + sizes + 8 <= n && IsSeparator(at) && IsZero(at + sizes);
        // [id:W][u32 size][size bytes][u32 size], a block with a u32 before the size. A body starts with the tag of its class, so it has two
        // bytes at least; one larger than any an element has is no body either, as nothing bounds the sections here.
        bool TryItem(long at, int head, out int length)
        {
            length = 0;
            if (at + head + 8 > n) return false;
            uint size = input.UInt32(at + head);
            if (size < 2 || size > 64_000_000 || at + head + 8 + size > n || input.UInt32(at + head + 4 + size) != size) return false;
            length = head + 8 + (int)size;
            return true;
        }
        bool TryRecord(long at, out int length) => TryItem(at, w, out length);
        bool TryBlock(long at, out int length) => TryItem(at, w + 4, out length);
        // An element without geometry can have an empty block in the last part of a section. Its owner is not zero: that is a run of zeros.
        bool TryGeometry(long at, out int length)
        {
            if (TryBlock(at, out length)) return true;
            if (at + w + 12 > n || !IsZero(at + w + 4) || input.Span(at, w).IndexOfAnyExcept((byte)0) < 0) return false;
            length = w + 12;
            return true;
        }
        bool HasRecordlessSectionAhead(long at)
        {
            if (at + w + 8 > n || !IsSeparator(at) || !IsZero(at + w)) return false;
            long q = at + w + 8;
            while (q + w + 12 <= n && !IsSeparator(q) && TryBlock(q, out int len)) q += len;
            if (q + w + 12 > n || !IsSeparator(q) || !IsZero(q + w + 4)) return false;
            q += w + 12;
            while (q + w + 12 <= n && !IsSeparator(q) && TryGeometry(q, out int len)) q += len;
            return q + w + 12 <= n && IsSeparator(q) && IsZero(q + w + 4);
        }
        while (p < n)
        {
            // section: records
            long recordsAt = p;
            while (p + w + 8 <= n && !IsSeparator(p) && TryRecord(p, out int length)) Item(length, block: false);
            if (!IsWholeSeparator(p, w) || (p == recordsAt && !HasRecordlessSectionAhead(p))) return (p, false);
            Separator(w + 8, false);
            // root blocks
            while (p + w + 12 <= n && !IsSeparator(p) && TryBlock(p, out int length)) Item(length, block: true);
            if (!IsWholeSeparator(p, w + 4)) return (p, false);
            Separator(w + 12, true);
            // second blocks (one per record: placeholders and geometry)
            while (p + w + 12 <= n && !IsSeparator(p) && TryGeometry(p, out int length)) Item(length, block: true);
            if (!IsWholeSeparator(p, w + 4)) return (p, false);
            Separator(w + 12, true);
            endSection?.Invoke();
        }
        return (p, true);
    }

    /// <summary>The item at <paramref name="p"/> of <paramref name="length"/> bytes with its owner narrowed: the key of the owner, then
    /// everything after the owner as it is. A record and a block differ only after the owner.</summary>
    private void WriteNarrowed(byte[] b, int p, int length, MemoryStream output)
    {
        Span<byte> id = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(id, Key(b, p));
        output.Write(id);
        output.Write(b, p + _w, length - _w);
    }

    private uint Key(byte[] b, int p) => ids != null && _w == 8
        ? unchecked((uint)ids.Key(BitConverter.ToInt64(b, p))) : BitConverter.ToUInt32(b, p);

    /// <summary>The channel-102 and 103 records of the project's own block of one framed stream with narrowed owners, each as
    /// <see cref="Stream"/> writes a block and none running into the next segment; channel 101 is left out. Null when the frame's id
    /// width is not the one of the file.</summary>
    internal PartitionFraming.Framed? Framed(PartitionFraming.Framed source, PartitionChunks.Backing? backing = null)
    {
        if (source.IdWidth != _w) return null;
        var segments = new PartitionChunks(backing);
        var items = new List<PartitionFraming.ProjectItem>();
        using var output = new MemoryStream();
        long flushed = 0;
        foreach (var item in source.Items)
        {
            if (item.Channel == 101 || item.Length < _w + 14) continue;
            var (data, start) = source.ReadItem(item);
            long at = flushed + output.Length;
            WriteNarrowed(data, start, item.Length, output);
            items.Add(new(item.Channel, Owner(item), at, (int)(flushed + output.Length - at)));
            if (output.Length >= 1 << 20) { flushed += output.Length; segments.Add(output.ToArray()); output.SetLength(0); }
        }
        if (output.Length > 0) segments.Add(output.ToArray());
        return new(segments, items, 4, source.Partition);
    }

    /// <summary>The frame <see cref="Framed"/> gives, read from the chunks <see cref="Stream"/> wrote for the stream of
    /// <paramref name="source"/>: every record of a frame is a block of its stream. Null when a record of the frame is not among the
    /// blocks Stream wrote; the caller then narrows the frame on its own.</summary>
    internal PartitionFraming.Framed? FramedOver(PartitionFraming.Framed source, IReadOnlyList<byte[]> narrowed,
        Dictionary<long, Placed> placed)
    {
        if (source.IdWidth != _w) return null;
        var items = new List<PartitionFraming.ProjectItem>();
        foreach (var item in source.Items)
        {
            if (item.Channel == 101 || item.Length < _w + 14) continue;
            if (!placed.TryGetValue(item.Offset, out var block) || block.SourceLength != item.Length) return null;
            items.Add(new(item.Channel, Owner(item), block.At, block.Length));
        }
        return new(narrowed, items, 4, source.Partition);
    }

    private ulong Owner(PartitionFraming.ProjectItem item) =>
        ids == null ? item.Owner : unchecked((uint)ids.Key(unchecked((long)item.Owner)));
}
