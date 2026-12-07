using System.IO.Compression;
using System.Text.Json;
using RvtIO.Parsing;
using RvtIO.Writing;
using Xunit;
using static RvtIO.Tests.PartitionStreamEditorTests;

namespace RvtIO.Tests;

public sealed class EnergyAnalysisArchiveTests
{
    [Fact]
    public void KeepsTheOriginalRecordAndClassTableInsideAProjectInformationEntity()
    {
        static SchemaField Field(string name, byte type, byte mods = 0, int? reference = null) =>
            new(name, type, mods, 0, null, reference, null, null);

        var doc = new SchemaDocument
        {
            Classes =
            [
                new(12, "GUIDvalue", 0, 1, [Field("value", 9)], []),
                new(13, "ESField", 0, 1,
                    [Field("m_documentation", 8, 0x60), Field("m_fieldName", 8, 0x60), Field("m_fieldTypeName", 8, 0x60),
                     Field("m_containerType", 4), Field("m_entryIndex", 4), Field("m_subSchemaGUID", 14, 0, 12),
                     Field("m_unitType", 4)], []),
                new(14, "ESSchema", 0, 3,
                    [Field("m_documentation", 8, 0x60), Field("m_fields", 14, 0x50, 13), Field("m_schemaName", 8, 0x60),
                     Field("m_vendorId", 8, 0x60), Field("m_applicationGUID", 14, 0, 12), Field("m_guid", 14, 0, 12),
                     Field("m_readAccessLevel", 4), Field("m_writeAccessLevel", 4)], []),
                new(15, "std::pair< GUIDvalue, ESSchema >", 0, 0, [Field("first", 14, 0, 12), Field("second", 14, 0, 14)], []),
                new(16, "ESSchemaStorage", 0, 3, [Field("m_storedSchemas", 14, 0x50, 15)], []),
                new(17, "ADocument", 0, 1, [Field("m_storage", 14, 1)], []),
                new(18, "ESEntity", 0, 1, [Field("m_blob", 14, 1)], []),
                new(19, "std::pair< GUIDvalue, ESEntity >", 0, 0, [Field("first", 14, 0, 12), Field("second", 14, 0, 18)], []),
                new(20, "ESEntityCell", 0, 3, [Field("m_entityMap", 14, 0x50, 19)], []),
                new(21, "CellList", 0, 3, [Field("m_cells", 14, 0x51)], []),
                new(22, "Element", 0, 1, [Field("m_cellList", 14, 1)], []),
                new(23, "ProjectInfo", 22, 3, [], []),
                new(24, "EnergyAnalysisMaterial", 22, 5, [Field("m_thermalValue", 4)], []),
            ],
        };
        const string partition = "Partitions/0";
        const string latestPath = "Global/Latest";
        var tags = new PartitionFraming.Tags(200, 201, 202, 203, 204);
        byte[] original = TaggedBody(24, [0, 0, 0, 0, 7, 0, 0, 0]);
        byte[] project = TaggedBody(23, [0, 0, 0, 0]);
        byte[] latest = TaggedBody(17, [255, 255, 255, 255, 16, 0, 0, 0, 0, 0]);
        var stored = BuildPartitionStream(4, tags, new SpecBlock(false,
        [
            new SpecChain(101, [new(2, project), new(3, original), new(uint.MaxValue, [])]),
            new SpecChain(102, [new(2, project), new(3, original), new(uint.MaxValue, [])]),
            new SpecChain(103, [new(2, project), new(3, original), new(uint.MaxValue, [])]),
        ]));
        var partitions = new (string Path, Func<Stream> Open)[] { (partition, () => new MemoryStream(stored, writable: false)) };
        byte[] classTable = [19, 83, 255, 32];
        var content = Assert.IsType<EnergyAnalysisArchive.Content>(
            EnergyAnalysisArchive.Capture(doc, classTable, 2023, 4, tags, partitions));
        var replacements = new Dictionary<string, byte[]> { [latestPath] = PageCodec.EncodePadded(GzipMember.Write(latest)) };
        var transcoder = new R22Transcoder(doc, doc, 4);
        var attachment = Assert.IsType<EnergyAnalysisArchive.Attachment>(EnergyAnalysisArchive.Prepare(
            content, doc, doc, tags, 4, partitions, transcoder, replacements));

        Assert.Equal((partition, 2ul), (attachment.Partition, attachment.Owner));
        var walker = new WideBlockWalker(doc, (c, f) => c.Name == "ESBlob" ? f.Name : null, []);
        walker.UseEntitySchemas(EntitySchemaReader.Read(PagedGzipStream.Decompress(replacements[latestPath])!, doc)!);
        var walk = walker.Run(attachment.Body, 0, attachment.Body.Length, 23);
        Assert.True(walk.Exact, walk.Error);
        string payload = Assert.Single(walk.Captures).Text!;
        using var gzip = new GZipStream(new MemoryStream(Convert.FromBase64String(payload)), CompressionMode.Decompress);
        var recovered = JsonSerializer.Deserialize<EnergyAnalysisArchive.Content>(gzip)!;
        Assert.Equal(classTable, recovered.ClassTable);
        var record = Assert.Single(recovered.Records);
        Assert.Equal((3ul, "EnergyAnalysisMaterial"), (record.ElementId, record.Class));
        Assert.Equal(original, record.Payload);
        Assert.Null(EnergyAnalysisArchive.Prepare(content, doc, doc, tags, 4, partitions, transcoder, replacements));
    }
}
