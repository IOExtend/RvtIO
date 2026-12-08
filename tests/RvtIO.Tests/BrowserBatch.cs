namespace RvtIO.Tests;

/// <summary>The batch a browser worker is handed for one owner with one root block.</summary>
internal static class BrowserBatch
{
    internal static byte[] Of(int group, byte[] block)
    {
        using var batch = new MemoryStream();
        using var writer = new BinaryWriter(batch);
        writer.Write(group);
        writer.Write(false); // the owner has no parameters yet
        writer.Write(false); // nor any of its root class
        writer.Write(false); // not a rewritten view of a later release
        writer.Write(1);     // blocks of the owner
        writer.Write(group);
        writer.Write(BitConverter.ToUInt32(block, 8));
        writer.Write(BitConverter.ToUInt16(block, 12));
        writer.Write(true);
        writer.Write(block);
        writer.Flush();
        return batch.ToArray();
    }
}
