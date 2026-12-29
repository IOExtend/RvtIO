using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

public class SourceScenePlacementTests
{
    [SkippableFact]
    public void Test2022_GroupsDirectPlacementsInScratchWithoutReorderingTheDocument()
    {
        using var input = File.OpenRead(TestFiles.Find("Test_2022.rvt"));
        using var geometry = Scratch();
        using var partitions = Scratch();
        var scratch = new SceneMeshScratch(geometry);
        var options = RvtSceneReader.ReaderOptions(new RvtReadDiagnostics(), new RvtSceneOptions
        {
            ReadSourceSceneGeometry = true,
            CreatePartitionScratch = () => partitions,
        });
        List<(int Id, int? Symbol)> archived = [];
        options.ArchiveSceneGeometry = element =>
        {
            int? symbol = element.Geometry?.ExactMappedInstances is [var instance] ? instance.SymbolId : null;
            archived.Add((element.Id, symbol));
            scratch.ArchiveGeometry(element);
        };
        options.ArchiveSceneParameters = scratch.ArchiveParameters;

        var document = new RvtFileReader(options).ReadStream(input);
        var positions = document.Elements.Select((element, index) => (element.Id, index))
            .ToDictionary(row => row.Id, row => row.index);
        // Successive placements in the archive can be separated in the original table.
        Assert.Contains(archived.Zip(archived.Skip(1)), pair =>
            pair.First.Symbol is > 0 && pair.First.Symbol == pair.Second.Symbol
            && positions.TryGetValue(pair.First.Id, out int first)
            && positions.TryGetValue(pair.Second.Id, out int second) && second > first + 1);

        static FileStream Scratch() => new(TestFiles.Scratch(Guid.NewGuid().ToString("N")), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, bufferSize: 64 * 1024, FileOptions.DeleteOnClose);
    }
}
