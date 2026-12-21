using RvtIO.Internal;
using RvtIO.Lookup;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class ElementRecordFieldStoreTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void BuildingAnElementReadsOnlyItsOwnFields(bool discovered, bool editable)
    {
        using var scratch = new MeasuredScratch();
        var store = new ElementRecordFieldStore(new PartitionChunks.Backing(scratch));
        var state = new ParsingState { KeepExportProvenance = editable };
        var record = new ElementRecord { ElemId = 100, References = [13, 0, 13, uint.MaxValue, 0x80000000u] };
        state.Records[100] = record;
        record.ArchiveFields(store);
        var other = new ElementRecord();
        other.EditFields().EntryValues.AddRange(Enumerable.Range(0, 20000));
        other.ArchiveFields(store);
        store.Seal();
        Assert.True(scratch.Length > 64 * 1024);

        var element = discovered
            ? ElementBuilder.CreateDiscoveredElement(100, state, [])
            : ElementBuilder.CreateElemTableElement(100, 0, state, []);

        Assert.Equal(new[] { 13, 0, 13, -1, int.MinValue }, element.ReadReferences);
        if (editable) Assert.IsType<List<int>>(element.ReadReferences);
        else Assert.IsType<int[]>(element.ReadReferences);
        Assert.Equal(4 * sizeof(int) + 5 * sizeof(uint), scratch.BytesRead);
        element.References![0] = 99;
        Assert.Equal(13u, record.References[0]);
    }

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

    [Fact]
    public void OnlyExactBuiltInNamesAreOmittedFromArchivedFields()
    {
        const int id = -1001203;
        string name = BipNames.Lookup[id];
        using var scratch = new MemoryStream();
        var store = new ElementRecordFieldStore(new PartitionChunks.Backing(scratch));
        var canonical = store.Add(new() { BipParams = [new(id, new string(name.AsSpan()), 3, 7)] });
        var unnamed = store.Add(new() { BipParams = [new(id, null, 3, 7)] });
        Assert.Equal(unnamed.Length, canonical.Length);

        BipEntry[] entries =
        [
            new(id, name, 3, 7), new(id, name.ToLowerInvariant(), 3, 8), new(id, null, 4, null),
            new(id, "", 3, -1), new(125, name, 205, 9), new(125, "Марка" + new string('я', 90), 3, 7),
        ];
        var record = new ElementRecord { References = [17, 17], BipParams = entries };
        record.ArchiveFields(store);
        Check();
        store.Seal();
        Assert.Null(Assert.Single(store.Read(unnamed).BipParams).BipName);
        Assert.Same(name, Assert.Single(store.Read(canonical).BipParams).BipName);
        Check();

        void Check()
        {
            Assert.Equal(entries, record.BipParams);
            var visited = new List<long>();
            record.VisitProjectReferences(visited.Add);
            Assert.Equal(new long[] { 17, 17, 7, 8, 0, -1, 9, 7 }, visited);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void FieldCountsCannotAllocateBeyondTheirOwnRecord(int index)
    {
        using var scratch = new MemoryStream();
        var store = new ElementRecordFieldStore(new PartitionChunks.Backing(scratch));
        var fields = store.Add(new());
        store.Add(new() { References = [uint.MaxValue, 1, 2, 3] });
        store.Seal();
        scratch.Position = index * sizeof(int);
        using (var writer = new BinaryWriter(scratch, System.Text.Encoding.UTF8, leaveOpen: true))
            writer.Write(1);

        Assert.Throws<InvalidDataException>(() => store.Read(fields));
        Assert.Throws<InvalidDataException>(() => store.VisitProjectReferences(fields, _ => { }));
    }

    [Theory]
    [InlineData(int.MaxValue, (byte)2)]
    [InlineData(-1001203, (byte)3)]
    public void InvalidArchivedNameTagsFailBothFieldAndReferenceReads(int id, byte tag)
    {
        using var scratch = new MemoryStream();
        var store = new ElementRecordFieldStore(new PartitionChunks.Backing(scratch));
        var record = new ElementRecord { BipParams = [new(id, null, 3, 17)] };
        record.ArchiveFields(store);
        store.Seal();
        scratch.Position = 3 * sizeof(int); // reference count, parameter count and id
        scratch.WriteByte(tag);

        Assert.Throws<InvalidDataException>(() => record.BipParams);
        Assert.Throws<InvalidDataException>(() => record.VisitProjectReferences(_ => { }));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8000)]
    public void ArchivedR22RecordsKeepIndependentFieldsAcrossEmptyAndRepeatedEntries(int count)
    {
        using var input = new MemoryStream();
        using var writer = new BinaryWriter(input);
        WriteRecord(101, count, 42, 205, [13, 17, 13]);
        WriteRecord(102, 0, 0, 0, []);
        WriteRecord(103, 1, -1001101, 3, [23]);
        WriteRecord(104, 0, 0, 0, [31]);
        byte[] chunk = input.ToArray();

        var resident = new ParsingState();
        RecordParser.ParseChunk(chunk, resident);
        using var scratch = new MemoryStream();
        var store = new ElementRecordFieldStore(new PartitionChunks.Backing(scratch));
        var archived = new ParsingState();
        RecordParser.ParseChunk(chunk, archived, fieldStore: store);
        store.Seal();

        Assert.Equal(4, archived.Records.Count);
        Assert.Equal(new uint[] { 13, 17, 13 }, archived.Records[101].References);
        Assert.Equal(count, archived.Records[101].BipParams.Count);
        Assert.True(archived.Records[101].IsWritable(42));
        Assert.False(archived.Records[103].IsWritable(42));
        Assert.Empty(archived.Records[104].EntryValues);
        Assert.Throws<InvalidOperationException>(() => archived.Records[104].EditFields());
        Assert.Empty(archived.Records[102].EditFields().References);

        using var expected = new MemoryStream();
        var control = new ElementRecordFieldStore(new PartitionChunks.Backing(expected));
        foreach (var (id, record) in resident.Records)
        {
            Assert.Equal(record.References, archived.Records[id].References);
            Assert.Equal(record.EntryValues, archived.Records[id].EntryValues);
            Assert.Equal(record.BipParams, archived.Records[id].BipParams);
            record.ArchiveFields(control);
        }
        control.Seal();
        Assert.Equal(expected.ToArray(), scratch.ToArray());

        void WriteRecord(uint id, int entries, int key, ushort type, uint[] references)
        {
            writer.Write(id);
            writer.Write(2 + entries * 14 + 6 + references.Length * 4);
            writer.Write((ushort)0x053C);
            writer.Write((ushort)1);
            writer.Write((ushort)0);
            for (int i = 0; i < entries; i++)
            {
                writer.Write(123);
                writer.Write(key);
                writer.Write(type);
                writer.Write((ushort)1);
                writer.Write((ushort)0);
            }
            writer.Write((ushort)0x0548);
            writer.Write(references.Length);
            foreach (uint reference in references) writer.Write(reference);
        }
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
        Assert.Throws<InvalidDataException>(() => record.VisitProjectReferences(_ => { }));
    }

    [Fact]
    public void ProjectReferenceWalkPreservesOrderAndUnsignedIdsWithoutReadingTheWholePage()
    {
        using var scratch = new MeasuredScratch();
        var store = new ElementRecordFieldStore(new PartitionChunks.Backing(scratch));
        var record = new ElementRecord
        {
            References = [uint.MaxValue, 0, 17, 17],
            BipParams = [new(-5, new string('я', 90), 6, -1), new(1, null, 2, null), new(3, "", 4, int.MaxValue)],
        };
        record.EditFields().EntryValues.Add(53);
        record.EditFields().WritableParamIds.Add(17);
        Check();
        record.ArchiveFields(store);
        Check();
        var other = new ElementRecord { References = [4, 5] };
        other.EditFields().EntryValues.AddRange(Enumerable.Range(0, 5000));
        other.ArchiveFields(store);
        store.Seal();
        Check();
        Assert.InRange(scratch.BytesRead, 1, 512);

        void Check()
        {
            var ids = new List<long>();
            record.VisitProjectReferences(ids.Add);
            Assert.Equal(new long[] { uint.MaxValue, 0, 17, 17, -1, 0, int.MaxValue }, ids);
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    [InlineData(int.MaxValue)]
    public void ProjectReferenceWalkRejectsParameterCountsBeyondTheRecord(int count)
    {
        using var scratch = new MemoryStream();
        var store = new ElementRecordFieldStore(new PartitionChunks.Backing(scratch));
        var record = new ElementRecord { References = [] };
        record.ArchiveFields(store);
        store.Seal();
        scratch.Position = sizeof(int);
        using (var writer = new BinaryWriter(scratch, System.Text.Encoding.UTF8, leaveOpen: true))
            writer.Write(count);

        Assert.Throws<InvalidDataException>(() => record.VisitProjectReferences(_ => { }));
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
        var visited = new List<long>();
        a.VisitProjectReferences(visited.Add);
        Assert.Equal(expected.Select(id => (long)id), visited);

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
