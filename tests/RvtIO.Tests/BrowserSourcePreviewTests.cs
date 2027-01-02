using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

// The worker factory of the source geometry is static: a test that sets it runs alone.
[Collection("BrowserHooks")]
public class BrowserSourcePreviewTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TheEarlyPreviewReceivesTheFacesOfARecord(bool worker, bool scratch)
    {
        var schema = new SchemaDocument
        {
            Classes =
            [
                Class(20, "ElementId", 0),
                Class(21, "Identifier", 0, Field("m_id64", 11)),
                Class(99, "GRep", 0, Field("m_bBox", 13, 16, count: 2, args: [Field("", 7, 16, count: 3)])),
                Class(100, "GElement", 99, Field("m_subNodes", 14, 81)),
                Class(200, "GPolyMesh", 0, Field("m_pFacetedTopology", 14, 1), Field("m_materialID", 14, reference: 20)),
                Class(300, "FloatNormalsFacetedTopology", 0, Field("m_normalsFlag", 4), Field("m_commonNormal", 6, 16, count: 3),
                    Field("m_normalsArr", 13, 80, args: [Field("", 6, 16, count: 3)])),
                Class(301, "FloatFacetedTopology", 300, Field("m_pointsArr", 13, 80, args: [Field("", 6, 16, count: 3)])),
                Class(302, "FacetedTopology0", 301, Field("m_facetsArr", 13, 80, args: [Field("", 3, 16, count: 3)])),
                Class(303, "FacetedTopology8", 302, Field("m_edgeVisFlagsArr", 2, 80)),
            ],
        };
        double[] box = [0, 0, 0, 1, 1, 0];
        using var record = new MemoryStream();
        using (var writer = new BinaryWriter(record, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write((ushort)100);
            foreach (double value in box) writer.Write(value);
            writer.Write(1u); writer.Write(17u); writer.Write((ushort)200);
            writer.Write(18u); writer.Write((ushort)303);
            writer.Write(123L);
            writer.Write(0u); writer.Write(0f); writer.Write(0f); writer.Write(1f); writer.Write(0u);
            writer.Write(3u);
            foreach (float value in new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }) writer.Write(value);
            writer.Write(1u); writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)2);
            writer.Write(1u); writer.Write((byte)7);
        }
        byte[] payload = record.ToArray();
        byte[] frameBytes = [.. BitConverter.GetBytes(19L), .. new byte[4], .. BitConverter.GetBytes(payload.Length),
            .. payload, .. BitConverter.GetBytes(payload.Length)];
        var frame = new PartitionFraming.Framed([frameBytes], [new(103, 19, 0, frameBytes.Length)], 8);

        using var temporary = new MemoryStream();
        var state = new ParsingState
        {
            Chunks = scratch ? new PartitionChunks(new PartitionChunks.Backing(temporary)) : new PartitionChunks(null),
            WideSchema = new FileSchema(new SchemaDocument { Classes = [Class(1, "Symbol", 0), Class(2, "FamilyInstance", 0)] }),
            ElemTable = new() { [19] = 1 },
        };
        var native = new TfBlockDeserializer.NativeParams();
        native.Fields["m_createdPhaseId"] = 1;
        native.Fields["m_demolishedPhaseId"] = -1;
        state.NativeParams[19] = native.Stored(state.NativeFieldLayouts);
        state.HeaderCategories[19] = -2000011;
        state.SetHeaderDesignOption(19, -1);
        state.NativeRootClassNames[19] = "FamilyInstance";
        state.HeaderBoundingBoxes[19] = new ElementHeaderBox(true, box);

        var previewed = new List<(int Element, int Faces)>();
        bool dispatched = false;
        BrowserSourceGeometry.WorkerFactory = !worker ? null : (workerSchema, details) =>
        {
            var decoder = new BrowserSourceGeometry.Worker(workerSchema, details);
            return packet =>
            {
                dispatched = true;
                byte[] body = decoder.Decode(packet);
                return [.. BitConverter.GetBytes(body.Length), .. body, .. new byte[12]];
            };
        };
        try
        {
            RvtFileReader.ReadSourceSceneGeometry(state, schema, [frame], diag: null,
                previewOwnGeometry: (element, _, geometry) =>
                {
                    previewed.Add((element, geometry.Faces.Count));
                    return true;
                });
        }
        finally { BrowserSourceGeometry.WorkerFactory = null; }

        Assert.Equal(worker, dispatched);
        Assert.Equal((19, 1), Assert.Single(previewed));
    }

    private static SchemaClass Class(int id, string name, int parent, params SchemaField[] fields) =>
        new(id, name, parent, 0, [.. fields], []);

    private static SchemaField Field(string name, byte type, byte mods = 0, int? count = null,
        int? reference = null, List<SchemaField>? args = null) =>
        new(name, type, mods, 0, count, reference, null, args);
}
