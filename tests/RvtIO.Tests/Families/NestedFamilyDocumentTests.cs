using OpenMcdf;
using RvtIO.Families;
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
