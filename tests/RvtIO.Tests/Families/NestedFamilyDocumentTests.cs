using OpenMcdf;
using RvtIO.Families;
using RvtIO.Meshes;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A family loaded into a family file keeps its whole document in a block of the partitions other than 0, and the
/// records of the host are block 0: the reader can be asked for the document of the loaded family.</summary>
public class NestedFamilyDocumentTests
{
    // The cast-iron bend ADSK_ДетальЧугуннаяБезраструбная_Отвод loads the clamp families Norma Rapid and Kombi Grip. Kombi Grip
    // Kralle is the loaded family whose document is block 2 (its Family record 8459142 is the owner of the document), with
    // one extrusion, 8459688.
    private const long KombiGripFamily = 8459142;
    private const int KombiGripBlock = 2, KombiGripExtrusion = 8459688;

    [SkippableFact]
    public void TheDocumentOfALoadedFamilyIsReadFromItsBlock()
    {
        string path = TestFiles.FindRelative("families/cast-iron-bend.rfa");
        var document = RvtDocument.Open(path, new RvtReaderOptions { R22Layout = true });
        using var root = RootStorage.OpenRead(path);

        var nested = FamilyRecordReader.Read(root, document.RawData, null, KombiGripFamily, null, KombiGripBlock);

        Assert.True(nested.Types is { Types.Count: > 0 }, nested.TypesError);
        // Only the elements of this document: the elements of the other loaded families and the symbols of the host are not.
        var fact = Assert.Single(nested.Elements);
        Assert.Equal(KombiGripExtrusion, fact.ElementId);
        Assert.Equal("ExtrusionElem", fact.ClassName);
        Assert.True(fact.IsForm);
        // Its own flags (0x603E) do not show it at the Fine detail level, so it is not a shape to recompute.
        Assert.False(fact.ShownInFine);
        var records = Assert.IsType<FamilyRecords>(nested.Records);
        Assert.NotEmpty(records.Lines);
        Assert.Empty(records.Extrusions);
        Assert.Empty(records.UnsupportedContent);
        // The host stays what it was: the block 0 read of its own owner.
        Assert.Empty(FamilyRecordReader.Read(root, document.RawData, null, document.FamilyOwnerId!.Value, null).Elements
            .Where(fact => fact.ElementId == KombiGripExtrusion));
    }

    // A family of Revit 2021 read in the 2022 layout computes the types that show the families loaded into it. The elements it
    // lists stay those of its table: the many elements of the loaded families would change what the rules over all the
    // elements make of the host's own ones.
    [SkippableFact]
    public void AFamilyOfAnotherReleaseComputesTheTypesOfItsLoadedFamilies()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/loaded-forms-2021.rfa"),
            new RvtReaderOptions { R22Layout = true });

        Assert.DoesNotContain(document.RawData.Elements, element => element.IsDiscovered);
        Assert.All(Enumerable.Range(0, document.RawData.Family!.Types!.Types.Count),
            index => Assert.Null(ElementMeshes.ComputeFamilyType(document, index).Refusal));
    }

    // A loaded assembly can place only parts without forms, which just schedules list. With the documents of the loaded
    // families read, an instance of it is known to draw nothing, so it is no gap in the shape.
    [SkippableFact]
    public void AnAssemblyOfAnotherReleaseThatDrawsNothingIsNoGap()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/empty-assembly-2021.rfa"),
            new RvtReaderOptions { R22Layout = true });

        Assert.Empty(ElementMeshes.Extract(document).FamilyGaps);
    }

    // So does a family of a release that stores 64-bit ids: its types have the faces those of the same family of 2023 have, and
    // the elements it lists stay those of its table.
    [SkippableFact]
    public void AFamilyWith64BitIdsComputesTheTypesOfItsLoadedFamiliesAsTheOlderCopyDoes()
    {
        RvtDocument Open(string file) => RvtDocument.Open(TestFiles.FindRelative(file), new RvtReaderOptions { R22Layout = true });
        var (newer, older) = (Open("2025/rst_advanced_sample_family.rfa"), Open("2023/rst_advanced_sample_family.rfa"));
        static IEnumerable<double> Points(RvtFamilyTypeMeshes type) =>
            type.Elements!.SelectMany(element => element.Meshes).SelectMany(mesh => mesh.Positions).Select(value => Math.Round((double)value, 6));

        Assert.DoesNotContain(newer.RawData.Elements, element => element.IsDiscovered);
        Assert.NotEmpty(newer.RawData.LoadedFamilyElements!);
        Assert.All(Enumerable.Range(0, older.RawData.Family!.Types!.Types.Count), index =>
        {
            var (computed, expected) = (ElementMeshes.ComputeFamilyType(newer, index), ElementMeshes.ComputeFamilyType(older, index));
            Assert.Null(computed.Refusal);
            Assert.Null(expected.Refusal);
            Assert.NotEmpty(Points(computed));
            Assert.Equal(Points(expected), Points(computed));
        });
    }

    // Only a family is read so, and only in the 2022 layout: for a project and for a family read by its own schema nothing
    // outside the table is built.
    [SkippableTheory]
    [InlineData("2020/Test_2020.rvt", true)]
    [InlineData("2025/rac_advanced_sample_family.rfa", false)]
    [InlineData("families/stray-record-2021.rfa", false)]
    public void OtherFilesBuildTheElementsOfTheirTableOnly(string file, bool r22Layout)
    {
        var info = RvtDocument.Open(TestFiles.FindRelative(file), new RvtReaderOptions { R22Layout = r22Layout }).RawData;

        Assert.Null(info.LoadedFamilyElements);
        Assert.DoesNotContain(info.Elements, element => element.IsDiscovered);
    }

    // The documents of two loaded families can have the same block number, in different partitions. The fixture has such a
    // pair: one has a form that no element is listed for, the other draws only lines.
    [SkippableFact]
    public void DocumentsThatShareABlockNumberAreReadApart()
    {
        string path = TestFiles.FindRelative("families/shared-block-number.rfa");
        var document = RvtDocument.Open(path, new RvtReaderOptions { R22Layout = true });
        using var root = RootStorage.OpenRead(path);
        long owner = document.FamilyOwnerId!.Value;
        var pair = NestedFamilies.Read(root, null, owner).Families.GroupBy(family => family.Block)
            .Single(block => block.Count() == 2).ToArray();
        var tree = FamilyRecordReader.Documents(root, document.RawData, null, null, document.RawData.Family!, owner, 0, []);

        var documents = pair.Select(family => tree.Loaded(family.HostFamilyId)!).ToArray();

        Assert.NotSame(documents[0].Data, documents[1].Data);
        // The form of the one is not content of the other, and what has a form of its own is not taken to draw nothing.
        Assert.Single(documents, FamilyEmptyContent.DrawsNothing);
    }
}
