using System.Text;
using RvtIO.Parsing;
using Xunit;
using static RvtIO.Tests.SchemaStreamEditorTests;

namespace RvtIO.Tests;

/// <summary>With <see cref="RvtReaderOptions.ReleasePartitions"/> the reader takes the project location, the wall
/// functions, the framed type records and the element strings from the partitions before it drops them. Each has to
/// reach the model as it does when the partitions are kept.</summary>
public class ReleasePartitionsWiringTests
{
    private const int GridChainId = 30, GridTypeId = 31, WallTypeId = 40, NamedId = 41;

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void WhatTheReaderTakesFromThePartitionsReachesTheModel(bool releasePartitions, bool useScratch, bool archiveExport)
    {
        string path = TestFiles.Scratch($"release-partitions-wiring-{System.Guid.NewGuid():N}.rvt");
        try
        {
            WriteModel(path);

            using var archive = new MemoryStream();
            int? wallFunction = null;
            int? chunkCount = null;
            bool scannedNames = false;
            Action<Model.Element>? archiveGeometry = archiveExport ? new GeometryFaceStore(new PartitionChunks.Backing(archive)).ArchiveForExport : null;
            var reader = new RvtFileReader(new RvtReaderOptions
            {
                ReleasePartitions = releasePartitions,
                CreatePartitionScratch = useScratch ? () => new MemoryStream() : null,
                ReadSourceSceneGeometry = archiveExport,
                ArchiveExportGeometry = archiveGeometry,
            })
            {
                CaptureRecordWalk = state =>
                {
                    if (releasePartitions) Assert.Empty(state.ElemScanStrings);
                    else
                    {
                        var names = state.ElemScanStrings[NamedId];
                        Assert.Equal("Scanned Name", names[0]);
                        Assert.Contains("&Caption", names);
                        Assert.Contains("Group - Label", names);
                        if (useScratch && archiveExport) Assert.DoesNotContain("Later Name", names);
                        else Assert.Contains("Later Name", names);
                    }
                    scannedNames = true;
                },
                CaptureScratchExportFacts = state =>
                {
                    Assert.Equal(!archiveExport, state.CollectPrintGraphics);
                    Assert.True(state.KeepExportProvenance);
                    Assert.False(state.GrepBlocks.SceneMeshFactsOnly);
                    // A read in scratch keeps no state after it returns: the tables of the record walk go before the finalization.
                    if (useScratch)
                    {
                        Assert.Empty(state.ElemScanStrings);
                        Assert.Empty(state.Records);
                    }
                    if (state.WallTypeFunctions.TryGetValue(WallTypeId, out int function)) wallFunction = function;
                    chunkCount = state.Chunks.Count;
                },
            };
            var info = reader.Read(path);

            // The exporter puts the faces it takes out of the archive back with the same archive.
            Assert.Same(archiveGeometry, info.ExportGeometryArchive);
            Assert.NotNull(chunkCount);
            Assert.True(scannedNames);
            Assert.Equal(releasePartitions, chunkCount == 0);
            Assert.True(info.SharedTransformIsActiveLocation);
            Assert.Equal(0.9730210579868378, info.SiteLatitudeRadians);
            Assert.Equal(1, wallFunction);
            Assert.Equal(GridTypeId, info.Elements.Single(element => element.Id == GridChainId).TypeId);
            Assert.Equal("Scanned Name", info.Elements.Single(element => element.Id == NamedId).Name);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void FamilyForgeIdsComeFromTheLastMatchingBlockForAKnownOwner()
    {
        const string prefix = "autodesk.parameter.aec.revit.family:";
        byte[] data =
        [
            .. FamilyBlock(10, prefix + "1-1.0"),
            .. FamilyBlock(11, prefix + "2-1.0"),
            .. FamilyBlock(10, prefix + "3-1.0", prefix + "4-1.0"),
            .. BitConverter.GetBytes(10), .. new byte[4], .. BitConverter.GetBytes(int.MaxValue), .. BitConverter.GetBytes(0x0725),
            .. FamilyBlock(10, prefix + "5-1.0"),
        ];

        var matches = RvtFileReader.ScanFamilyForgeIds(data, [10]);

        var owner = Assert.Single(matches!);
        Assert.Equal(10u, owner.Key);
        Assert.Equal([prefix + "3-1.0", prefix + "4-1.0"], owner.Value);

        static byte[] FamilyBlock(int owner, params string[] forgeIds)
        {
            byte[] body = [0x61, 0, 0x7f, .. new byte[22], .. Encoding.Unicode.GetBytes(string.Join("\0\0", forgeIds)), .. new byte[32]];
            return [.. BitConverter.GetBytes(owner), .. new byte[4], .. BitConverter.GetBytes(body.Length), .. BitConverter.GetBytes(0x0725), .. body];
        }
    }

    private static void WriteModel(string path)
    {
        int gridChainClass = 0, gridTypeClass = 0;
        byte[] schema = RvtWriterTests.BuildSchemaBytesForRelease(2022, domainClasses: writer =>
        {
            int Add(string name, Ref baseClass, params Fld[] fields)
            {
                writer.Top(new Cls(name, baseClass, 1, fields, []));
                return writer.Placed[^1].Id;
            }
            int identifier = Add("Identifier", new NoRef(), new Fld("m_id", 4));
            int elementId = Add("ElementId", new NoRef(), new Fld("m_id", 14, Target: new Back(identifier)));
            Fld Id(string name) => new(name, 14, Target: new Back(elementId));
            int element = Add("Element", new NoRef(), Id("m_id"));
            gridTypeClass = Add("GridAttributes", new Back(element));
            gridChainClass = Add("GridChain", new Back(element), Id("m_typeId"));
        });

        // A wall function block inside another record's body, where only the byte search for such blocks finds it:
        // element id, 4 bytes, data size, the class id 0x00012100, then the function at offset 0x18 of the data.
        byte[] wallFunction =
        [
            0, 0, .. BitConverter.GetBytes(WallTypeId), .. new byte[4], .. BitConverter.GetBytes(0x1C),
            .. BitConverter.GetBytes(0x00012100), .. new byte[0x18], .. BitConverter.GetBytes(1),
        ];
        // Only the partition string scan reads these names and captions.
        static byte[] Text(string value) => [.. BitConverter.GetBytes(value.Length), .. Encoding.Unicode.GetBytes(value)];
        byte[] namedElement =
        [
            0, 0, .. BitConverter.GetBytes(NamedId), .. Text("Scanned Name"), .. Text("Later Name"),
            .. Text("&Caption"), .. Text("Group - Label"),
        ];
        static byte[] Block(string hex) => Convert.FromHexString(hex)[12..^4];
        static byte[] Root(int classId, params int[] values) =>
            [.. BitConverter.GetBytes((ushort)classId), .. values.SelectMany(BitConverter.GetBytes)];

        SpatialPhaseTests.WriteSyntheticNativeR22ModelWithPhaseZero(path, schema,
            (GridChainId, Root(gridChainClass, GridChainId, GridTypeId)),
            (GridTypeId, Root(gridTypeClass, GridTypeId)),
            (WallTypeId, wallFunction),
            (NamedId, namedElement),
            (1282, Block(ProjectLocationTests.SsTrackingElement)),
            (1283, Block(ProjectLocationTests.SsGeoSite)),
            (1284, Block(ProjectLocationTests.SsActiveGeoLocation)));
    }
}
