using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class ElementValueStoreTests
{
    [Fact]
    public void NumericRowsAreReadByExtentAndCacheCollisionsKeepTheRightOwner()
    {
        using var scratch = new MeasuredScratch();
        var store = new ElementValueStore<int, int>(new PartitionChunks.Backing(scratch), new()
        {
            [74] = new() { [-1] = 72 },
            [11] = new() { [-1] = 5 },
            [10] = new() { [-1] = -3 },
        }, static (writer, value) => writer.Write(value), static (writer, value) => writer.Write(value),
            static reader => reader.ReadInt32(), static reader => reader.ReadInt32());

        Assert.True(store.TryGetValue(10, out var first));
        Assert.Equal(-3, first[-1]);
        Assert.Equal(12, scratch.BytesRead);
        Assert.True(store.TryGetValue(11, out var other));
        Assert.Equal(5, other[-1]);
        Assert.True(store.TryGetValue(10, out var cached));
        Assert.Same(first, cached);
        Assert.Equal(24, scratch.BytesRead);
        Assert.True(store.TryGetValue(74, out var collision));
        Assert.Equal(72, collision[-1]);
        Assert.True(store.TryGetValue(10, out var reloaded));
        Assert.Equal(-3, reloaded[-1]);
        Assert.Equal(48, scratch.BytesRead);
        Assert.False(store.TryGetValue(138, out _));
    }

    [Fact]
    public void ConsecutiveOwnersShareTheEncodedRowAcrossAPageFlush()
    {
        using var scratch = new MeasuredScratch();
        var shared = Enumerable.Range(0, 10_000).ToDictionary(index => -index - 1, index => index);
        var source = new Dictionary<uint, Dictionary<int, int>>
        {
            [14] = new() { [-1] = 42 },
            [12] = shared,
            [10] = shared,
        };
        var store = new ElementValueStore<int, int>(new PartitionChunks.Backing(scratch), source,
            static (writer, value) => writer.Write(value), static (writer, value) => writer.Write(value),
            static reader => reader.ReadInt32(), static reader => reader.ReadInt32());

        Assert.Empty(source);
        Assert.Equal(80_016, scratch.Length);
        Assert.True(store.TryGetValue(10, out var first));
        Assert.True(store.TryGetValue(12, out var second));
        Assert.True(store.TryGetValue(14, out var distinct));
        Assert.Equal(shared, first);
        Assert.Equal(shared, second);
        Assert.NotSame(first, second);
        Assert.Equal(42, distinct[-1]);
    }

    [Fact]
    public void TemporaryRowsReuseOnlyTheMatchingExtentAfterACacheCollision()
    {
        using var scratch = new MeasuredScratch();
        var shared = new Dictionary<int, double> { [-1] = 7 };
        var source = new Dictionary<uint, Dictionary<int, double>> { [1] = shared, [2] = shared };
        for (uint i = 3; i <= 66; i++) source[i] = new() { [-1] = i };
        var store = new ElementValueStore<int, double>(new PartitionChunks.Backing(scratch), source,
            static (w, v) => w.Write(v), static (w, v) => w.Write(v), static r => r.ReadInt32(), static r => r.ReadDouble());

        double Read(uint owner)
        {
            var reader = new ParameterArchiveReader(store.ReadTemporarily(store.RowOf(owner)));
            Assert.Equal(1, reader.ReadInt32());
            Assert.Equal(-1, reader.ReadInt32());
            return reader.ReadDouble();
        }

        Assert.Equal(7, Read(1));
        Assert.Equal(7, Read(2));
        Assert.Equal(16, scratch.BytesRead);
        Assert.Equal(66, Read(66));
        Assert.Equal(7, Read(1));
        Assert.Equal(48, scratch.BytesRead);
    }

    [Fact]
    public void PagedBuildMapsKeepTypesOrderingAndTextAcrossPages()
    {
        using var scratch = new MemoryStream();
        var state = new ParsingState
        {
            KeepExportProvenance = false,
            Chunks = new PartitionChunks(new PartitionChunks.Backing(scratch)),
        };
        int[] signedKeys = [-1001203, int.MinValue, 19];
        state.ElemBipInts[0] = new() { [signedKeys[0]] = -1, [signedKeys[1]] = 42, [signedKeys[2]] = 0 };
        state.ElemBipInts[123] = new();
        state.ElemBipDoubles[13] = new() { [-1001100] = -0.0, [19] = double.PositiveInfinity };
        const uint unsignedKey = uint.MaxValue;
        const string text = "Text\uD800";
        state.ElemParamStrings[1] = new() { [1] = new string('x', 70_000) };
        state.ElemParamStrings[2] = new() { [unsignedKey] = text, [2] = "" };

        state.ArchiveElementValues();

        Assert.Empty(state.ElemBipInts);
        Assert.Empty(state.ElemBipDoubles);
        Assert.Empty(state.ElemParamStrings);
        Assert.True(scratch.Length > 64 * 1024);
        Assert.True(state.TryReadBipInts(0, out var integers));
        Assert.Equal(signedKeys, integers.Keys);
        Assert.Equal([-1, 42, 0], integers.Values);
        Assert.True(state.TryReadBipInts(123, out var empty));
        Assert.Empty(empty);
        Assert.False(state.TryReadBipInts(31, out _));
        Assert.True(state.TryReadBipDoubles(13, out var doubles));
        Assert.Equal(BitConverter.DoubleToInt64Bits(-0.0), BitConverter.DoubleToInt64Bits(doubles[-1001100]));
        Assert.Equal(double.PositiveInfinity, doubles[19]);
        Assert.True(state.TryReadParamStrings(2, out var strings));
        Assert.Equal([unsignedKey, 2u], strings.Keys);
        Assert.Equal([text, ""], strings.Values);
        Assert.True(state.TryReadParamStrings(1, out var large));
        Assert.Equal(70_000, large[1].Length);
        Assert.True(state.TryReadParamStrings(2, out strings));
        Assert.Equal(text, strings[unsignedKey]);

        state.ReleaseElementBuildInputs();
        Assert.False(state.TryReadParamStrings(2, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BlockScanReleasesOverwrittenTextsAndKeepsTheFinalValue(bool repeatText)
    {
        const int count = 5000;
        const uint owner = 123, parameter = 456;
        // Header + one user-parameter entry with a fixed-length UTF-16 value.
        const int bodySize = 26;
        var chunk = new byte[count * (16 + bodySize)];
        for (int i = 0; i < count; i++)
        {
            int start = i * (16 + bodySize);
            BitConverter.GetBytes(owner).CopyTo(chunk, start);
            BitConverter.GetBytes(bodySize).CopyTo(chunk, start + 8);
            BitConverter.GetBytes(0x0702).CopyTo(chunk, start + 12);
            BitConverter.GetBytes(uint.MaxValue).CopyTo(chunk, start + 16);
            BitConverter.GetBytes(parameter).CopyTo(chunk, start + 20);
            BitConverter.GetBytes((ushort)4).CopyTo(chunk, start + 30);
            System.Text.Encoding.Unicode.GetBytes(repeatText ? "same" : i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture))
                .CopyTo(chunk, start + 34);
        }
        using var scratch = new MemoryStream();
        var state = new ParsingState
        {
            KeepExportProvenance = false,
            Chunks = new PartitionChunks(new PartitionChunks.Backing(scratch)),
            NonRecordChunks = [chunk],
            AllKnownIds = [owner],
        };

        RvtFileReader.ParseBlocks(state, diag: null);
        Assert.Equal(repeatText ? "same" : "4999", Assert.Single(state.ElemParamStrings[owner]).Value);
        Assert.Empty(state.ParamTexts);
        state.ArchiveElementValues();
        Assert.Empty(state.ElemParamStrings);
        Assert.True(state.TryReadParamStrings(owner, out var values));
        Assert.Equal(repeatText ? "same" : "4999", values[parameter]);
    }

    private sealed class MeasuredScratch : MemoryStream
    {
        internal int BytesRead { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            int read = base.Read(buffer);
            BytesRead += read;
            return read;
        }
    }
}
