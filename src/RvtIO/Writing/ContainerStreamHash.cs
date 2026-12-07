using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Digests;

namespace RvtIO.Writing;

internal sealed class ContainerStreamHash(bool useManaged) : IDisposable
{
    internal ContainerStreamHash() : this(OperatingSystem.IsBrowser()) { }

    // The browser implementation of IncrementalHash buffers the whole input.
    private readonly Sha256Digest? managed = useManaged ? new() : null;
    private readonly IncrementalHash? native = useManaged ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

    internal void Append(ReadOnlySpan<byte> data)
    {
        if (managed != null) managed.BlockUpdate(data);
        else native!.AppendData(data);
    }

    internal string Finish()
    {
        Span<byte> digest = stackalloc byte[32];
        if (managed != null) managed.DoFinal(digest);
        else native!.GetHashAndReset(digest);
        return Convert.ToHexString(digest);
    }

    public void Dispose()
    {
        managed?.Reset();
        native?.Dispose();
    }
}
