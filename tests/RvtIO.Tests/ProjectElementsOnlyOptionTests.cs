using System.Text.Json;
using IOScene;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary><see cref="RvtReaderOptions.ProjectElementsOnly"/>: of the ids the reader finds outside the element table, only those
/// that an element of the project reaches are built.</summary>
public class ProjectElementsOnlyOptionTests
{
    [Fact]
    public void SceneReadAsksForTheProjectOnly() =>
        Assert.True(RvtSceneReader.ReaderOptions(new RvtReadDiagnostics(), null).ProjectElementsOnly);

    /// <summary>A model with no record outside its element table is read the same with the option.</summary>
    [Fact]
    public void SyntheticModel_WithNothingOutsideTheTable_IsReadTheSame()
    {
        string path = TestFiles.Scratch($"project-elements-{Guid.NewGuid():N}.rvt");
        SpatialPhaseTests.WriteSyntheticNativeR22ModelWithPhaseZero(path);
        try
        {
            var all = new RvtFileReader().Read(path);
            var project = new RvtFileReader(new RvtReaderOptions { ProjectElementsOnly = true }).Read(path);

            Assert.NotEmpty(all.Elements);
            Assert.Equal(all.Elements.Select(Describe), project.Elements.Select(Describe));
        }
        finally { File.Delete(path); }
    }

    /// <summary>Of the records outside the table, the one an element of the table refers to is built, then the one that element
    /// refers to in its turn; the one nothing refers to is left out. The built ones follow the elements in id order.</summary>
    [Fact]
    public void Build_TakesOfTheRecordsOutsideTheTableOnlyThoseReferredTo_WaveByWave()
    {
        var state = new ParsingState();
        state.ElemTable[10] = 0;
        var elements = new List<Element> { new() { Id = 10, References = [42] } };
        var waves = new List<uint[]>();

        var leftOut = RvtFileReader.BuildReferredToOutsideTheTable(state, elements, [40, 41, 42], ids =>
        {
            waves.Add([.. ids]);
            // 42 refers to 40 and to an id that has no record
            return ids.Select(id => new Element { Id = (int)id, References = id == 42 ? [40, 99] : null });
        });

        Assert.Equal([[42u], [40u]], waves);
        Assert.Equal([10, 40, 42], elements.Select(element => element.Id));
        Assert.Equal([41u], leftOut);
    }

    /// <summary>An id outside the table is reached through the type of an element, its references, an integer parameter, the
    /// ids its records name, a symbol its geometry places and the material of a face; an id of the table is not.</summary>
    [Fact]
    public void Reach_TakesEveryIdAnElementRefersTo_OutsideTheTableOnly()
    {
        var state = new ParsingState();
        state.ElemTable[10] = 0;
        state.ElemTable[11] = 0;
        state.FamilyInstanceSymbolIds[10] = (1, 109);
        state.HostCuttingElementIds[10] = [110, 11];
        // the block of a definition that is no element yet
        state.GrepBlocks[200] = new GRepData { SymbolElemId = 111 };
        var block = new GRepData { SymbolElemId = 105 };
        block.Instances.Add(new GRepInstance { SymbolElemId = 106 });
        block.Faces.Add(new GRepFace { RenderStyleId = 107 });
        state.GrepBlocks[10] = block;
        // the block of a reached symbol places a nested one
        state.GrepBlocks[105] = new GRepData { SymbolElemId = 108 };
        var element = new Element { Id = 10, TypeId = 101, References = [102, 11, -1, 0] };
        element.Parameters.Add(BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.Integer, 103));
        element.Parameters.Add(BipHelpers.MakeBipParam(-1001300, "TEXT", StorageType.String, "104"));

        var reached = new HashSet<uint>();
        var added = RvtFileReader.ReachOutsideTheElementTable(state, [element], reached, [200]);

        Assert.Equal(new uint[] { 101, 102, 103, 105, 106, 107, 108, 109, 110, 111 }, added.Order());
        Assert.Equal(added.Order(), reached.Order());
        // a second pass over the same elements adds nothing
        Assert.Empty(RvtFileReader.ReachOutsideTheElementTable(state, [element], reached, [200]));
    }

    /// <summary>A real file of Revit 2022 holds the content of its loaded families outside the element table. With the option fewer
    /// elements are built; every element of the table is there with the same category and geometry; and no element that was built
    /// refers to an id that only the read of every element has.</summary>
    [SkippableFact]
    public void Test2022_LeavesOutWhatTheProjectDoesNotReach()
    {
        string path = TestFiles.Find("Test_2022.rvt");
        var all = new RvtFileReader().Read(path);
        var project = new RvtFileReader(new RvtReaderOptions { ProjectElementsOnly = true }).Read(path);

        Assert.True(all.ElemTableIsExact);
        Assert.Contains(all.Elements, element => element.IsDiscovered);
        Assert.True(project.Elements.Count < all.Elements.Count / 2);
        Assert.Equal(all.Elements.Where(element => !element.IsDiscovered).Select(Shape),
            project.Elements.Where(element => !element.IsDiscovered).Select(Shape));

        var allIds = all.Elements.Select(element => element.Id).ToHashSet();
        var projectIds = project.Elements.Select(element => element.Id).ToHashSet();
        Assert.Subset(allIds, projectIds);
        var leftOut = allIds.Except(projectIds).ToHashSet();
        Assert.DoesNotContain(project.Elements, element => leftOut.Contains(element.TypeId)
            || element.References?.Any(leftOut.Contains) == true
            || element.Parameters.Any(parameter => parameter.StorageType == StorageType.ElementId
                && parameter.Value is int id && leftOut.Contains(id)));
    }

    /// <summary>The scene of <see cref="RvtSceneReader.Read(string, RvtSceneOptions?)"/>, which reads the project only, has the
    /// elements, geometry, properties, levels and grids of the scene mapped from a document with every element. The name of a
    /// material can differ: whether a material takes the name of its appearance depends on what refers to it, and the content of
    /// the loaded families no longer does.</summary>
    [SkippableFact]
    public void Test2022_SceneIsTheSameAsFromADocumentWithEveryElement_ButForMaterialNames()
    {
        string path = TestFiles.Find("Test_2022.rvt");
        var everything = RvtSceneReader.ReaderOptions(new RvtReadDiagnostics(), null);
        everything.ProjectElementsOnly = false;
        var full = RvtSceneReader.Read(RvtDocument.Open(path, everything), new RvtSceneOptions { ModelKey = Path.GetFileName(path) });
        var project = RvtSceneReader.Read(path);

        Assert.NotEmpty(project.Document.Elements);
        Assert.Equal(full.Document.Materials.Select(material => (material.Id, material.Color)),
            project.Document.Materials.Select(material => (material.Id, material.Color)));
        Assert.Equal(SectionsButMaterials(full.Document), SectionsButMaterials(project.Document));
    }

    private static string[] SectionsButMaterials(SceneDocument scene)
    {
        using var json = JsonDocument.Parse(SceneJson.Write(scene));
        return json.RootElement.EnumerateObject().Where(section => section.Name != "Materials")
            .Select(section => section.Name + section.Value.GetRawText()).ToArray();
    }

    // What a consumer reads of an element.
    private static string Describe(Element element) => string.Join('|', Shape(element), element.Name, element.TypeId,
        string.Join(';', element.Parameters.Select(parameter =>
            $"{parameter.Id}={parameter.Value}:{parameter.HasNoRevitValue}:{parameter.HasResolvedZeroElementId}")));

    // The identity, category and geometry of an element: what does not depend on the other elements of the model.
    private static string Shape(Element element) => string.Join('|', element.Id, element.IsBlockOnly, element.CategoryId,
        element.UniqueId, element.Geometry?.Faces.Count, Numbers(element.Geometry?.BoundingBox ?? element.BoundingBox),
        element.CoarseSurfaceArea);

    private static string Numbers(double[]? values) => values == null ? "-" : string.Join(',', values);
}
