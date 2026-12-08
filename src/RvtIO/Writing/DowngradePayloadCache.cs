namespace RvtIO.Writing;

// Keeps converted bodies outside the WASM heap. The index is local to one immutable input.
internal sealed class DowngradePayloadCache(Stream storage, int maxBytes) : IDisposable
{
    internal readonly record struct Slice(int Offset, int Length);
    internal readonly record struct Entry(long SourceOffset, Slice Payload);

    private int length;
    private bool available = true;
    internal int BytesStored => length;
    internal long Hits { get; private set; }
    internal long BytesReused { get; private set; }
    internal bool Failed => !available;

    internal Slice? Append(ReadOnlySpan<byte> payload)
    {
        if (!available || payload.Length > maxBytes - length) return null;
        try
        {
            storage.Write(payload);
            var slice = new Slice(length, payload.Length);
            length += payload.Length;
            return slice;
        }
        catch (IOException)
        {
            available = false;
            return null;
        }
    }

    internal byte[]? Read(Slice slice)
    {
        if (!available) return null;
        try
        {
            storage.Position = slice.Offset;
            var bytes = GC.AllocateUninitializedArray<byte>(slice.Length);
            storage.ReadExactly(bytes);
            Hits++;
            BytesReused += bytes.Length;
            return bytes;
        }
        catch (IOException)
        {
            available = false;
            return null;
        }
    }

    public void Dispose()
    {
        try { storage.Dispose(); }
        catch (IOException) { available = false; }
    }
}
