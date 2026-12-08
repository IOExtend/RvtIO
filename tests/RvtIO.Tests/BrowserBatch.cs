using Xunit;

namespace RvtIO.Tests;

/// <summary>The batch a browser worker is handed for one owner with one root block.</summary>
internal static class BrowserBatch
{
    private const int Number = 41;

    internal static byte[] Of(int group, byte[] block)
    {
        using var batch = new MemoryStream();
        using var writer = new BinaryWriter(batch);
        writer.Write(Number);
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

    /// <summary>The records of an answer, between the number of its batch and its end mark with the blocks read.</summary>
    internal static byte[] Records(byte[] answer)
    {
        Assert.Equal(Number, BitConverter.ToInt32(answer));
        Assert.Equal(int.MinValue, BitConverter.ToInt32(answer, answer.Length - 8));
        Assert.Equal(1, BitConverter.ToInt32(answer, answer.Length - 4));
        return answer[4..^8];
    }
}
