using RvtIO.Model;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary><see cref="RvtReaderOptions.DetailLevelQuantities"/>: the measures of doors, windows and structural columns at the
/// Coarse and Medium detail levels, and the Medium geometry of columns and framing, which only the IFC export and the print read.</summary>
public class DetailLevelQuantitiesOptionTests
{
    [Fact]
    public void OnByDefault_AndASceneReadTurnsItOff()
    {
        Assert.True(new RvtReaderOptions().DetailLevelQuantities);
        Assert.False(RvtSceneReader.ReaderOptions(new RvtReadDiagnostics(), null).DetailLevelQuantities);
    }

    /// <summary>A real file: with the option off no element carries a measure, and nothing else of any element differs, with the
    /// decoded blocks released before the finalization as a scene read releases them.</summary>
    [SkippableFact]
    public void Test2022_WithoutThePass_ElementsDifferOnlyInTheMeasures()
    {
        string path = TestFiles.Find("Test_2022.rvt");
        var measured = new RvtFileReader(new RvtReaderOptions { ReleasePartitions = true }).Read(path);
        var plain = new RvtFileReader(new RvtReaderOptions { ReleasePartitions = true, DetailLevelQuantities = false }).Read(path);

        Assert.Contains(measured.Elements, HasMeasure);
        Assert.DoesNotContain(plain.Elements, HasMeasure);
        Assert.Equal(measured.Elements.Select(Describe), plain.Elements.Select(Describe));
    }

    private static bool HasMeasure(Element element) =>
        element.CoarseSurfaceArea != null || element.MediumSolidTotals != null || element.HasMediumAlternatives
        || element.MediumGeometry != null;

    private static string Describe(Element element) => string.Join('|', element.Id, element.CategoryId, element.Name, element.TypeId,
        element.UniqueId, element.IsDiscovered, element.IsBlockOnly, element.Geometry?.Faces.Count, element.Geometry?.Instances?.Count,
        Numbers(element.Geometry?.BoundingBox ?? element.BoundingBox),
        // what the element takes from the stores that are released with the blocks
        element.FamilyCutGeometry?.Faces.Count, element.OwnPrimaryPlanarBody?.Faces.Count,
        string.Join(';', element.Parameters.Select(parameter => $"{parameter.Id}={parameter.Value}:{parameter.HasNoRevitValue}")));

    private static string Numbers(double[]? values) => values == null ? "-" : string.Join(',', values);
}
