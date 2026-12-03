using OpenMcdf;
using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A family loaded into a family file is a record of the host that pairs the host's ids with the ids of the loaded
/// document, which sits in a block of the partitions: the link of each loaded family to its document is read from those pairs.</summary>
public class NestedFamilyLinkTests
{
    private static IReadOnlyList<LoadedFamily> LoadedFamilies()
    {
        string path = TestFiles.FindRelative("families/gate-valve.rfa");
        var document = RvtDocument.Open(path, new RvtReaderOptions { R22Layout = true });
        using var root = RootStorage.OpenRead(path);
        var (families, error) = NestedFamilies.Read(root, null, document.FamilyOwnerId!.Value);
        Assert.NotNull(families);
        Assert.Null(error);
        return families;
    }

    // The document of a loaded family that has a family loaded into it holds records of both.
    [Theory]
    [InlineData(new long[] { 10 }, new long[0], 10L)]
    [InlineData(new long[] { 10, 20 }, new long[] { 20, 30 }, 10L)]
    [InlineData(new long[] { 20, 10, 30 }, new long[] { 20, 30 }, 10L)]
    [InlineData(new long[] { 10, 20 }, new long[0], null)]
    [InlineData(new long[] { 20 }, new long[] { 20 }, null)]
    [InlineData(new long[0], new long[0], null)]
    public void TheFamilyOfADocumentIsTheOneNotLoadedIntoIt(long[] owners, long[] loaded, long? own) =>
        Assert.Equal(own, NestedFamilies.OwnFamily(owners, loaded.ToHashSet()));

    // The two flange families of the valve: «(Общ)_DIN_2633_PN16_(15-1000)_Фланец приварной» and «Фланец(Обобщ)».
    [SkippableTheory]
    [InlineData(10164755L, 8, 9999520L)]
    [InlineData(10164490L, 10, 10161440L)]
    public void ALoadedFamilyIsLinkedToTheBlockAndOwnerOfItsDocument(long hostFamily, int block, long owner)
    {
        var loaded = Assert.Single(LoadedFamilies(), family => family.HostFamilyId == hostFamily);

        Assert.Equal(block, loaded.Block);
        Assert.Equal(owner, loaded.OwnerId);
        Assert.True(loaded.HostToNested.Count > 50);
    }

    // A parameter of the loaded family has a host id and an id in its own document: the nominal radius of the DIN 2633 flange.
    [SkippableFact]
    public void TheIdsOfTheHostArePairedWithTheIdsOfTheLoadedDocument()
    {
        var loaded = Assert.Single(LoadedFamilies(), family => family.HostFamilyId == 10164755);

        Assert.Equal(10000091, loaded.HostToNested[10164385]);
    }

    // The host's own family and a family that names no document are not loaded families.
    [SkippableFact]
    public void TheHostItselfIsNotALoadedFamily()
    {
        string path = TestFiles.FindRelative("families/gate-valve.rfa");
        long own = RvtDocument.Open(path, new RvtReaderOptions { R22Layout = true }).FamilyOwnerId!.Value;

        Assert.DoesNotContain(LoadedFamilies(), family => family.HostFamilyId == own);
    }
}
