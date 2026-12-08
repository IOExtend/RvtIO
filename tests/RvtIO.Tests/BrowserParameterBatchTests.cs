using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The parameters a host's workers decode are those the reader decodes itself, or the read says that they are not.</summary>
public class BrowserParameterBatchTests
{
    private const ushort TextNote = 3971;

    [Fact]
    public void WorkerAnswersGiveEachOwnerItsOwnParameters()
    {
        var state = Read(Answer, [1, 2, 3, 4, 5, 6]);

        for (uint owner = 1; owner <= 6; owner++)
            Assert.Equal(Style(owner), NativeTypePointers.Of(TextNote, state.NativeParams[owner]));
    }

    [Fact]
    public void AnAnswerToAnEarlierBatchIsNotApplied()
    {
        byte[]? earlier = null;

        var state = Read((a, b, c, d) =>
        {
            byte[] answer = earlier ?? Answer(a, b, c, d);
            earlier = answer;
            return answer;
        }, [1, 2, 3, 4], [5, 6, 7, 8]);

        for (uint owner = 1; owner <= 8; owner++)
            Assert.Equal(Style(owner), NativeTypePointers.Of(TextNote, state.NativeParams[owner]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void AShortenedAnswerFailsTheRead(int kept)
    {
        Assert.Throws<InvalidDataException>(() => Read((a, b, c, d) =>
        {
            using var output = new MemoryStream();
            using var writer = new BinaryWriter(output);
            foreach (byte[] input in new[] { a, b, c, d })
            {
                byte[] answer = RvtFileReader.DecodeBrowserParameterBatch(input);
                writer.Write(Math.Min(kept, answer.Length));
                writer.Write(answer.AsSpan(0, Math.Min(kept, answer.Length)));
            }
            writer.Flush();
            return output.ToArray();
        }, [1]));
    }

    [Fact]
    public void AnAnswerWithAnImpossibleLengthIsRejected()
    {
        Assert.Throws<InvalidDataException>(() => Read((a, b, c, d) =>
        {
            byte[] answer = Answer(a, b, c, d);
            // The two optional lists of the first record are absent: two lengths of -1.
            int at = answer.AsSpan().IndexOf(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF });
            Assert.True(at >= 0);
            BitConverter.TryWriteBytes(answer.AsSpan(at), int.MaxValue);
            return answer;
        }, [1]));
    }

    private static ParsingState Read(Func<byte[], byte[], byte[], byte[], byte[]> decoder, params uint[][] batches)
    {
        var state = new ParsingState();
        var blocks = new RvtFileReader.TfNativeBlocks(state, new TfStreamWalker.SegmentSources(), decoder);
        foreach (uint[] owners in batches)
        {
            foreach (uint owner in owners)
            {
                byte[] block = Block(owner);
                blocks.Add(block, 0, BitConverter.ToUInt32(block, 8), TextNote, owner, root: true);
            }
            blocks.Flush();
        }
        return state;
    }

    private static byte[] Answer(byte[] a, byte[] b, byte[] c, byte[] d)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        foreach (byte[] input in new[] { a, b, c, d })
        {
            byte[] answer = RvtFileReader.DecodeBrowserParameterBatch(input);
            writer.Write(answer.Length);
            writer.Write(answer);
        }
        writer.Flush();
        return output.ToArray();
    }

    private static int Style(uint owner) => 1000 + (int)owner;

    // The root block of a text note: its element base, then its own fields with the id of its type.
    private static byte[] Block(uint owner)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(owner); writer.Write(0u); writer.Write(0u); writer.Write(TextNote);
        for (int index = 0; index < 6; index++) writer.Write(0u);
        writer.Write(0u); // constraints
        writer.Write(0u); // cell list
        writer.Write(1u); // project document
        writer.Write(owner);
        for (int index = 1; index < 8; index++) writer.Write(-1);
        writer.Write(new byte[3]);
        writer.Write(new byte[3 * sizeof(uint) + 13 * sizeof(double)]); // text fragments, optional pointers, and dimensions
        writer.Write(Style(owner));
        writer.Write(new byte[4 * sizeof(uint) + 3 + sizeof(uint)]); // flags, attachment, leaders, and extension points
        uint size = (uint)stream.Length - 12;
        writer.Write(size);
        stream.Position = 8;
        writer.Write(size);
        return stream.ToArray();
    }
}
