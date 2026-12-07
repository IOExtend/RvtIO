using OpenMcdf;
using RvtIO.Families;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

public sealed class FamilyDocumentTests
{
    private static long? OwnerIdOfHeader(int owner, int group)
    {
        using var source = new StandaloneFamilyParameterTests();
        using var root = RootStorage.OpenRead(source.CreateSource(headerOwner: owner, headerGroup: group));
        return FamilyDocument.OwnerId(root);
    }

    [Fact]
    public void OwnerIdOfAFamilyDocumentIsItsOwnerFamily() => Assert.Equal(70, OwnerIdOfHeader(70, -1));

    [Fact]
    public void AProjectHeaderHasNoOwner() => Assert.Null(OwnerIdOfHeader(-1, -1));

    [Fact]
    public void AFamilyInsideAGroupHasNoOwner() => Assert.Null(OwnerIdOfHeader(70, 5));

    [Fact]
    public void TheReaderReportsTheOwnerOfAFamilyDocument()
    {
        using var source = new StandaloneFamilyParameterTests();
        Assert.Equal(70, RvtDocument.Open(source.CreateSource()).FamilyOwnerId);
        Assert.Null(RvtDocument.FromInfo(new RevitFileInfo()).FamilyOwnerId);
    }

    [SkippableFact]
    public void ProjectElementsOnlyDoesNotCutAFamilyDocument()
    {
        foreach (string path in FamilyFiles.All())
        {
            var narrow = RvtDocument.Open(path, new() { R22Layout = true, ProjectElementsOnly = true });
            var whole = RvtDocument.Open(path, new() { R22Layout = true });
            Assert.NotNull(narrow.FamilyOwnerId);
            Assert.Equal(whole.RawData.Elements.Count(e => e.Geometry != null),
                narrow.RawData.Elements.Count(e => e.Geometry != null));
        }
    }
}
