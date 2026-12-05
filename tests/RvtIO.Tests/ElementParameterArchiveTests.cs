using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class ElementParameterArchiveTests
{
    [Fact]
    public void NewSlotsWriteTheEncodedParametersAndZeroPaddingTogether()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var first = TextElement('a', 600);
        var second = TextElement('b', 520);

        archive.Archive(first);
        int firstSlotLength = checked((int)scratch.Length);
        int lastTextByte = scratch.GetBuffer().AsSpan(0, firstSlotLength).LastIndexOf((byte)'a');
        archive.Archive(second);

        Assert.Equal(2, scratch.Writes);
        Assert.True(lastTextByte >= 0);
        // This byte held text in the reused serialization buffer before the shorter write.
        Assert.True(scratch.Length > firstSlotLength + lastTextByte);
        Assert.Equal((byte)0, scratch.GetBuffer()[firstSlotLength + lastTextByte]);
        Assert.Equal(new string('a', 600), first.ReadParameters[0].Value);
        Assert.Equal(new string('b', 520), second.ReadParameters[0].Value);
    }

    [Theory]
    [InlineData('b', 600, 0, 1)]
    [InlineData('b', 1200, 1, 1)]
    [InlineData('a', 1200, 1, 0)]
    public void EditingAStoredSlotReadsItOnlyWhenTheEncodedLengthMatches(
        char character, int length, int expectedReads, int expectedWrites)
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var original = TextElement('a', 1200);
        archive.Archive(original);
        var update = new string(character, length);
        original.Parameters[0].Value = update;

        // Move the previous slot out of the backing store's read cache.
        for (var i = 0; i < 20; i++)
        {
            var other = TextElement('c', i + 1);
            archive.Archive(other);
            _ = other.ReadParameters[0];
        }
        int reads = scratch.Reads;
        int writes = scratch.Writes;

        archive.Archive(original);

        Assert.Equal(expectedReads, scratch.Reads - reads);
        Assert.Equal(expectedWrites, scratch.Writes - writes);
        Assert.Equal(update, original.ReadParameters[0].Value);
    }

    [Fact]
    public void LargeSlotsKeepTheirPaddingSparse()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var large = TextElement('a', 70_000);

        archive.Archive(large);

        Assert.Equal(1, scratch.Writes);
        Assert.InRange(scratch.Length, 70_000 * sizeof(char), 256 * 1024 - 1);
        Assert.Equal(new string('a', 70_000), large.ReadParameters[0].Value);
    }

    private static Element TextElement(char character, int length) =>
        new() { Parameters = [new Parameter { Id = 20, StorageType = StorageType.String, Value = new string(character, length) }] };

    private sealed class CountedScratch : MemoryStream
    {
        public int Reads { get; private set; }
        public int Writes { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            Reads++;
            return base.Read(buffer);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Writes++;
            base.Write(buffer);
        }
    }
}
