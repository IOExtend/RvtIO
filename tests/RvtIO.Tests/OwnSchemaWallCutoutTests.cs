using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A wall of a file read by its own layout keeps the cut-out inputs the Revit 2022 layout gives, and a door or window the
/// second host that layout stores.</summary>
public class OwnSchemaWallCutoutTests
{
    private const int Door = (int)BuiltInCategory.OST_Doors, Window = (int)BuiltInCategory.OST_Windows;

    private static ParsingState State(bool ownSchema) =>
        new() { WideSchema = ownSchema ? new FileSchema(new SchemaDocument()) : null, R22View = true };

    private static Element Wall(int id, params (ushort ClassId, int ElementId, bool Cutout)[] steps) =>
        new() { Id = id, CutOutSteps = [.. steps] };

    private static Element Insert(int id, int category, int host) =>
        new() { Id = id, CategoryId = category, SerializedHostId = host };

    [Fact]
    public void ApplyOwnExtraHosts_OfAnOwnSchemaFile_NamesTheOtherWallsThatItsThroughCutStepsNameTheInsert()
    {
        var door = Insert(10, Door, host: 1);
        var window = Insert(11, Window, host: 1);
        var elements = new List<Element>
        {
            Wall(1, (4137, 10, true), (4137, 11, true)),
            Wall(2, (4137, 10, true)),
            // a wall only embedded in, or a step that cuts nothing, is no second host
            Wall(3, (4138, 10, true), (4137, 11, false)),
            door, window,
        };

        ElementBuilder.ApplyOwnExtraHosts(elements, State(true));

        Assert.Equal([2], door.ExtraHostIds);
        Assert.Null(window.ExtraHostIds);
    }

    [Fact]
    public void ApplyOwnExtraHosts_OfTheLayoutOf2022OrAStoredList_KeepsWhatTheFileStores()
    {
        var stored = Insert(10, Door, host: 1);
        stored.ExtraHostIds = [5];
        var absent = Insert(11, Door, host: 1);
        var elements = new List<Element>
        {
            Wall(1, (4137, 10, true), (4137, 11, true)),
            Wall(2, (4137, 10, true), (4137, 11, true)),
            stored, absent,
        };

        ElementBuilder.ApplyOwnExtraHosts(elements, State(true));
        Assert.Equal([5], stored.ExtraHostIds);
        Assert.Equal([2], absent.ExtraHostIds);

        absent.ExtraHostIds = null;
        ElementBuilder.ApplyOwnExtraHosts(elements, State(false));
        Assert.Null(absent.ExtraHostIds);
    }

    [SkippableTheory]
    [InlineData(2024)]
    [InlineData(2026)]
    [InlineData(2027)]
    public void Read_OfAFoundationSlab_FilesItUnderFloorsInEveryRelease(int release)
    {
        // the header of a Floor occurrence of a foundation slab type states the foundation category in every release
        foreach (string candidate in PageCodecSampleTests.ProjectFiles())
        {
            using (var root = OpenMcdf.RootStorage.OpenRead(candidate))
                if (TfSchemaReader.Read(root) is not { } document || SchemaRelease.FromSchema(new FormatsSchema(document)) != release)
                    continue;
            var slabs = new RvtFileReader(new RvtReaderOptions()).Read(candidate).Elements
                .Where(e => e is { NativeRootClassName: "Floor", NativeHeaderCategoryId: (int)BuiltInCategory.OST_StructuralFoundation }).ToList();
            if (slabs.Count == 0) continue;
            Assert.All(slabs, slab => Assert.Equal((int)BuiltInCategory.OST_Floors, slab.CategoryId));
            return;
        }
        throw TestFiles.Missing($"a project of release {release} with a foundation slab");
    }

    [SkippableTheory]
    [InlineData(2024)]
    [InlineData(2025)]
    [InlineData(2026)]
    [InlineData(2027)]
    public void Read_OfAFileOfALaterRelease_DecodesTheCutOutInputsOfItsCutWalls(int release)
    {
        string path = null!;
        Element[]? cutWalls = null;
        foreach (string candidate in PageCodecSampleTests.ProjectFiles())
        {
            using (var root = OpenMcdf.RootStorage.OpenRead(candidate))
                if (TfSchemaReader.Read(root) is not { } document || SchemaRelease.FromSchema(new FormatsSchema(document)) != release)
                    continue;
            var info = new RvtFileReader(new RvtReaderOptions()).Read(candidate);
            var byId = info.Elements.GroupBy(e => e.Id).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single());
            // a wall that a door or window cuts through, in a layout of its own
            var walls = info.Elements.Where(wall => wall is { ReadByOwnSchema: true, CategoryId: (int)BuiltInCategory.OST_Walls }
                && wall.CutOutSteps?.Any(step => step.ClassId == 4137 && step.Cutout
                    && byId.TryGetValue(step.ElementId, out var insert) && insert.CategoryId is Door or Window) == true).ToArray();
            if (walls.Length == 0) continue;
            path = candidate;
            cutWalls = walls;
            break;
        }
        if (cutWalls == null) throw TestFiles.Missing($"a project of release {release} with a wall cut by a door or window");

        // a wall whose steps do not decode has no cross section either: none of the wall inputs reaches the exporter
        Assert.Contains(cutWalls, wall => wall.OwnWallCutoutSteps != null && wall.OwnWallCrossSection != null && wall.OwnWallAxisLine != null);
        Assert.NotEmpty(path);
    }
}
