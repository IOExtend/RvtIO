using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class ElementRecordFieldStoreTests
{
    [Fact]
    public void ArchivedFieldsCanBeReadBeforeAndAfterPageSeal()
    {
        using var scratch = new MeasuredScratch();
        var store = new ElementRecordFieldStore(new PartitionChunks.Backing(scratch));
        var record = new ElementRecord { ElemId = 1, Body = new byte[] { 1, 2, 3 } };
        var fields = record.EditFields();
        fields.References.AddRange([23, 11, 23]);
        fields.BipParams.AddRange([new(-1001203, "ALL_MODEL_MARK", 3, -1), new(50, null, 205, null)]);
        fields.WritableParamIds.Add(50);
        fields.EntryValues.AddRange([-1, 11, 0]);
        record.ArchiveFields(store);

        Assert.Equal(fields.References, record.References);
        Assert.Equal(0, scratch.BytesRead);
        Assert.Throws<InvalidOperationException>(() => record.EditFields());

        var other = new ElementRecord { ElemId = 2 };
        other.EditFields().References.AddRange(Enumerable.Repeat(123u, 20_000));
        other.ArchiveFields(store);
        store.Seal();
        Assert.True(scratch.Length > 64 * 1024);
        Assert.Equal(20_000, other.References.Count);

        int beforeSmallRead = scratch.BytesRead;
        Assert.Equal(fields.References, record.References);
        int smallRead = scratch.BytesRead - beforeSmallRead;
        Assert.InRange(smallRead, 1, 256);
        Assert.Equal(fields.BipParams, record.BipParams);
        Assert.True(record.IsWritable(50));
        Assert.False(record.IsWritable(-1001203));
        Assert.Equal(fields.EntryValues, record.EntryValues);
        Assert.Equal(new byte[] { 1, 2, 3 }, record.Body.ToArray());
        Assert.Equal(beforeSmallRead + smallRead, scratch.BytesRead);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    [InlineData(int.MaxValue)]
    public void ReferenceScanRejectsCountsThatOverlapTheRemainingFields(int count)
    {
        if (!BitConverter.IsLittleEndian) return;
        using var scratch = new MemoryStream();
        var store = new ElementRecordFieldStore(new PartitionChunks.Backing(scratch));
        var record = new ElementRecord { References = [] };
        record.ArchiveFields(store);
        store.Seal();
        scratch.Position = 0;
        scratch.Write(BitConverter.GetBytes(count));

        Assert.Throws<InvalidDataException>(() => record.ReferenceIds.ToArray());
    }

    [Fact]
    public void ReferenceScanSharesSealedPagesWithoutDependingOnTheLastRead()
    {
        using var scratch = new MeasuredScratch();
        var store = new ElementRecordFieldStore(new PartitionChunks.Backing(scratch));
        var a = new ElementRecord();
        var b = new ElementRecord();
        Assert.True(a.ReferenceIds.IsEmpty);
        uint[] references = [5, 0, 5, uint.MaxValue];
        a.EditFields().References.AddRange(references);
        a.EditFields().BipParams.Add(new(-1, "Марка", 3, 4));
        b.EditFields().WritableParamIds.Add(3);
        Assert.Equal(references, a.ReferenceIds.ToArray());
        a.ArchiveFields(store);
        b.ArchiveFields(store);
        Assert.Equal(references, a.ReferenceIds.ToArray());
        Assert.Equal(0, scratch.BytesRead);
        store.Seal();

        var ids = a.ReferenceIds;
        long read = scratch.BytesRead;
        Assert.True(b.ReferenceIds.IsEmpty);
        Assert.True(b.IsWritable(3));
        if (BitConverter.IsLittleEndian)
        {
            Assert.Equal(scratch.Length, read);
            Assert.Equal(read, scratch.BytesRead);
        }
        Assert.Equal("Марка", Assert.Single(a.BipParams).BipName);

        for (uint i = 0; i < 20; i++)
        {
            var other = new ElementRecord { References = [i] };
            other.ArchiveFields(store);
            store.Seal();
            Assert.Equal(i, other.ReferenceIds[0]);
        }
        Assert.Equal(references, ids.ToArray());
        Assert.Equal(references, a.ReferenceIds.ToArray());
        Assert.Equal(references, a.References);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public void OnlyWideScenesReadR25ReferencesOnDemand(bool keepProvenance, bool rewritten, bool deferred)
    {
        using var scratch = new MeasuredScratch();
        var backing = new PartitionChunks.Backing(scratch);
        var chunks = new PartitionChunks(backing);
        var fields = new ElementRecordFieldStore(backing);
        var state = new ParsingState
        {
            AllKnownIds = [100002, 100009],
            WideSchema = new FileSchema(new SchemaDocument()),
            ReadSourceSceneGeometry = true,
            KeepExportProvenance = keepProvenance,
            R22View = rewritten,
        };

        byte[] first = new byte[108];
        BitConverter.GetBytes((ushort)0x1043).CopyTo(first, 0);
        BitConverter.GetBytes(100001L).CopyTo(first, 2);
        BitConverter.GetBytes((ushort)0x02EF).CopyTo(first, 10);
        BitConverter.GetBytes(1).CopyTo(first, 12);
        BitConverter.GetBytes(100002L).CopyTo(first, 16);
        Array.Fill(first, byte.MaxValue, 24, 12);
        // Eight preferred slots, including a duplicate, self and invalid IDs, then a final pair.
        long[] ids = [100003, 100004, 100003, 100002, 0x80000001, uint.MaxValue, 100005, 100006, 100007];
        Buffer.BlockCopy(ids, 0, first, 36, ids.Length * sizeof(long));
        byte[] second = new byte[14];
        BitConverter.GetBytes(-2000111).CopyTo(second, 2);
        BitConverter.GetBytes(100008L).CopyTo(second, 6);
        Parse(100002, first);
        Parse(100009, second);
        fields.Seal();
        var a = state.Records[100002];
        var b = state.Records[100009];
        Assert.Equal((ushort)0x1043, a.Subclass);
        Assert.Equal(-2000011, a.CategoryId);
        Assert.Equal(-2000111, b.CategoryId);
        Assert.Throws<InvalidOperationException>(() => a.EditFields());
        Assert.Empty(a.BipParams);
        Assert.Empty(a.EntryValues);
        Assert.False(a.IsWritable(1));
        long bodyBytes = first.Length + second.Length + 2 * 20;
        if (deferred)
        {
            Assert.Equal(0, scratch.BytesRead);
            Assert.Equal(bodyBytes, scratch.Length);
        }
        else
        {
            Assert.True(scratch.Length > bodyBytes);
            // Rewritten partitions may be released before model build.
            a.Body = b.Body = default;
        }

        uint[] expected = [100003, 100004, 100005, 100006, 100001, 100007];
        Assert.Equal(expected, a.References);
        Assert.Equal(expected, a.ReferenceIds.ToArray());
        int read = scratch.BytesRead;
        if (deferred) Assert.Equal(first.Length, read);
        Assert.Equal(expected, a.References);
        Assert.Equal(read, scratch.BytesRead);
        Assert.Equal(100008u, Assert.Single(b.References));
        Assert.Equal(expected, a.References);
        if (deferred) Assert.Equal(2 * first.Length + second.Length, scratch.BytesRead);

        void Parse(uint id, byte[] body)
        {
            byte[] chunk = new byte[body.Length + 20];
            BitConverter.GetBytes(id).CopyTo(chunk, 0);
            BitConverter.GetBytes(body.Length).CopyTo(chunk, 12);
            body.CopyTo(chunk, 16);
            BitConverter.GetBytes(body.Length).CopyTo(chunk, 16 + body.Length);
            chunks.Add(chunk);
            RecordParser.ParseChunkR25(chunk, state, chunks, chunks.Count - 1, fields);
            Array.Fill(chunk, byte.MaxValue);
        }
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
