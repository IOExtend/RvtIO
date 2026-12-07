using IOScene;
using RvtIO.Model;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary><see cref="RvtReaderOptions.ReleasePartitions"/>: the reader drops the raw partition streams before it builds the model,
/// and the model it reads is the same.</summary>
public class ReleasePartitionsOptionTests
{
    [Fact]
    public void OptionReleasesThePartitionsOfAFileInTheRevit2022Layout()
    {
        string path = SyntheticModel();
        try
        {
            var keeping = new RvtFileReader();
            keeping.Read(path);
            var releasing = new RvtFileReader(new RvtReaderOptions { ReleasePartitions = true });
            releasing.Read(path);

            // The release applies to a file read in the layout the reader ships, which the synthetic model is.
            Assert.Null(releasing.LastParsingState!.WideSchema);
            Assert.NotEmpty(keeping.LastParsingState!.Chunks);
            Assert.Empty(releasing.LastParsingState.Chunks);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void OptionReleasesTheDecodedGeometryAndTheMapsOnlyElementConstructionReads()
    {
        string path = SyntheticModel();
        try
        {
            var keeping = new RvtFileReader();
            keeping.Read(path);
            var releasing = new RvtFileReader(new RvtReaderOptions { ReleasePartitions = true });
            releasing.Read(path);

            Assert.NotEmpty(keeping.LastParsingState!.GrepBlocks);
            Assert.Empty(releasing.LastParsingState!.GrepBlocks);
            Assert.Empty(releasing.LastParsingState.FamilyCutGreps);
            Assert.Empty(releasing.LastParsingState.OwnWallPlanarBodies);
            Assert.Empty(releasing.LastParsingState.ElemBipDoubles);
            Assert.Empty(releasing.LastParsingState.ElemBipInts);
            Assert.Empty(releasing.LastParsingState.ElemParamStrings);
            Assert.Empty(releasing.LastParsingState.ElemBaseFields);
        }
        finally { File.Delete(path); }
    }

    /// <summary>The Compact JSON export and the command line tool read the state of the read afterwards, so their read keeps it.</summary>
    [Fact]
    public void ExportReadKeepsTheDecodedGeometryAlsoWithTheOption()
    {
        string path = SyntheticModel();
        try
        {
            var reader = new RvtFileReader(new RvtReaderOptions { ReleasePartitions = true }) { ReleaseExportPartitions = true };
            reader.Read(path);

            Assert.NotEmpty(reader.LastParsingState!.GrepBlocks);
        }
        finally { File.Delete(path); }
    }

    /// <summary>A real file of Revit 2022 with doors and windows: the quantity pass reads the decoded geometry before it is released.</summary>
    [SkippableFact]
    public void Test2022_ElementsParametersGeometryAndQuantitiesAreTheSameWithTheOption()
    {
        string path = TestFiles.Find("Test_2022.rvt");
        var kept = new RvtFileReader().Read(path);
        var released = new RvtFileReader(new RvtReaderOptions { ReleasePartitions = true }).Read(path);

        Assert.Contains(kept.Elements, element => element.Geometry != null);
        Assert.Equal(Describe(kept), Describe(released));
    }

    /// <summary>With the project alone built, the release also drops the state of the records that were not built, before the
    /// finalization: every element must come out of it the same, with every value the passes give it.</summary>
    [SkippableFact]
    public void Test2022_ProjectAlone_EveryValueOfEveryElementIsTheSameWithTheOption()
    {
        string path = TestFiles.Find("Test_2022.rvt");
        var keeping = new RvtFileReader(new RvtReaderOptions { ProjectElementsOnly = true });
        var kept = keeping.Read(path);
        // without a diagnostic writer, as a scene read runs
        var releasing = new RvtFileReader(new RvtReaderOptions { ProjectElementsOnly = true, ReleasePartitions = true });
        var released = releasing.Read(path);

        // the release took effect
        Assert.True(releasing.LastParsingState!.NativeParams.Count < keeping.LastParsingState!.NativeParams.Count);
        Assert.True(releasing.LastParsingState.Records.Count < keeping.LastParsingState.Records.Count);
        Assert.NotEmpty(keeping.LastParsingState.HeaderCategories);
        Assert.Empty(releasing.LastParsingState.HeaderCategories);
        Assert.NotNull(keeping.LastParsingState.RecordsNotReferredTo);
        Assert.Null(releasing.LastParsingState.RecordsNotReferredTo);
        Assert.Equal(Describe(kept), Describe(released));
        Assert.Equal(kept.Elements.Select(Values), released.Elements.Select(Values));
        // the comparison reads the values the finalization takes from the parsed parameters
        Assert.Contains(kept.Elements, element => Values(element).Contains("NativeRecordClass="));

        // The Compact JSON export and the command line tool read the state after the read: their read keeps all of it.
        var exporting = new RvtFileReader(new RvtReaderOptions { ProjectElementsOnly = true, ReleasePartitions = true }) { ReleaseExportPartitions = true };
        exporting.Read(path);
        Assert.Equal(keeping.LastParsingState.NativeParams.Count, exporting.LastParsingState!.NativeParams.Count);
        Assert.Equal(keeping.LastParsingState.Records.Count, exporting.LastParsingState.Records.Count);
        Assert.NotEmpty(exporting.LastParsingState.HeaderCategories);
    }

    // Every property of an element that holds a plain value or a list of them, the internal ones as well.
    private static string Values(Element element) => string.Join('|', typeof(Element)
        .GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
        .Where(property => property.GetIndexParameters().Length == 0 && IsPlain(property.PropertyType))
        .OrderBy(property => property.Name, StringComparer.Ordinal)
        .Select(property => property.GetValue(element) switch
        {
            null => "",
            string text => $"{property.Name}={text}",
            System.Collections.IEnumerable items => $"{property.Name}=[{string.Join(',', items.Cast<object?>())}]",
            var value => $"{property.Name}={value}",
        }));

    private static bool IsPlain(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsPrimitive || type.IsEnum || type == typeof(string)) return true;
        var item = type.IsArray ? type.GetElementType()
            : type.IsGenericType && type.GetGenericArguments() is [var argument] && typeof(System.Collections.IEnumerable).IsAssignableFrom(type) ? argument : null;
        return item != null && (item.IsPrimitive || item.IsEnum || item == typeof(string));
    }

    [Fact]
    public void ElementsParametersGeometryAndLocationAreTheSameWithTheOption()
    {
        string path = SyntheticModel();
        try
        {
            var kept = new RvtFileReader().Read(path);
            var released = new RvtFileReader(new RvtReaderOptions { ReleasePartitions = true }).Read(path);

            Assert.NotEmpty(kept.Elements);
            Assert.Contains(kept.Elements, element => element.Geometry != null);
            Assert.Equal(Describe(kept), Describe(released));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void SceneReadAsksForTheRelease() =>
        Assert.True(RvtSceneReader.ReaderOptions(new RvtReadDiagnostics(), null).ReleasePartitions);

    [Fact]
    public void SyntheticModel_SceneIsTheSameAsFromADocumentThatKeptItsPartitions()
    {
        string path = SyntheticModel();
        try { AssertSameScene(path); }
        finally { File.Delete(path); }
    }

    /// <summary>The scene of a real file of Revit 2022 has meshes, properties and levels, which the synthetic model has few of.</summary>
    [SkippableFact]
    public void Test2022_SceneIsTheSameAsFromADocumentThatKeptItsPartitions() =>
        Assert.NotEmpty(AssertSameScene(TestFiles.Find("Test_2022.rvt")).Elements);

    [Fact]
    public void OptionReleasesThePartitionsOfAFileRewrittenIntoTheRevit2022Layout()
    {
        string path = WideModel();
        try
        {
            var keeping = new RvtFileReader(new RvtReaderOptions { R22Layout = true });
            keeping.Read(path);
            var releasing = new RvtFileReader(new RvtReaderOptions { R22Layout = true, ReleasePartitions = true });
            releasing.Read(path);

            Assert.True(releasing.LastParsingState!.R22View);
            Assert.NotEmpty(keeping.LastParsingState!.Chunks);
            Assert.NotNull(keeping.LastParsingState.FramedPartitions);
            Assert.Empty(releasing.LastParsingState.Chunks);
            Assert.Null(releasing.LastParsingState.FramedPartitions);
            // the streams of the file itself, which lie beside the rewritten ones, go already before the blocks are decoded
            Assert.True(releasing.LastParsingState.FileStreamsReleasedBeforeBlocks);
            Assert.False(keeping.LastParsingState.FileStreamsReleasedBeforeBlocks);
        }
        finally { File.Delete(path); }
    }

    /// <summary>Without the rewrite the values read from the file's own frames still need them.</summary>
    [Fact]
    public void FileReadByItsOwnSchemaWithoutTheRewriteKeepsItsPartitions()
    {
        string path = WideModel();
        try
        {
            var reader = new RvtFileReader(new RvtReaderOptions { ReleasePartitions = true });
            reader.Read(path);

            Assert.NotNull(reader.LastParsingState!.WideSchema);
            Assert.False(reader.LastParsingState.R22View);
            Assert.NotEmpty(reader.LastParsingState.Chunks);
        }
        finally { File.Delete(path); }
    }

    /// <summary>The wide model that <see cref="RvtReaderOptions.PreserveWideLayout"/> keeps shares the original streams with the read.</summary>
    [Fact]
    public void PreservedWideModelKeepsThePartitions()
    {
        string path = WideModel();
        try
        {
            var reader = new RvtFileReader(new RvtReaderOptions { R22Layout = true, PreserveWideLayout = true, ReleasePartitions = true });
            reader.Read(path);

            Assert.NotNull(reader.WideModel);
            Assert.True(reader.LastParsingState!.R22View);
            Assert.NotEmpty(reader.LastParsingState.Chunks);
            Assert.NotEmpty(reader.WideState!.FramedPartitions!);
            Assert.False(reader.LastParsingState.FileStreamsReleasedBeforeBlocks);
            Assert.False(reader.WideState.FileStreamsReleasedBeforeBlocks);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void RewrittenFile_ElementsParametersGeometryAndLocationAreTheSameWithTheOption()
    {
        string path = WideModel();
        try
        {
            var kept = new RvtFileReader(new RvtReaderOptions { R22Layout = true }).Read(path);
            var released = new RvtFileReader(new RvtReaderOptions { R22Layout = true, ReleasePartitions = true }).Read(path);

            Assert.NotEmpty(kept.Elements);
            Assert.Equal(Describe(kept), Describe(released));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void RewrittenFile_SceneIsTheSameAsFromADocumentThatKeptItsPartitions()
    {
        string path = WideModel();
        try { AssertSameScene(path); }
        finally { File.Delete(path); }
    }

    /// <summary>A real file that is read by its own class schema and rewritten into the Revit 2022 layout for the scene.</summary>
    [SkippableFact]
    public void Test2025_SceneIsTheSameAsFromADocumentThatKeptItsPartitions() =>
        Assert.NotEmpty(AssertSameScene(TestFiles.Find("Test_2025.rvt")).Elements);

    /// <summary>Every element of a real rewritten file with all its parameters and its geometry; the scene carries only a part of them.</summary>
    [SkippableFact]
    public void Test2025_ElementsParametersGeometryAndLocationAreTheSameWithTheOption()
    {
        string path = TestFiles.Find("Test_2025.rvt");
        var kept = new RvtFileReader(new RvtReaderOptions { R22Layout = true }).Read(path);
        var released = new RvtFileReader(new RvtReaderOptions { R22Layout = true, ReleasePartitions = true }).Read(path);

        Assert.Contains(kept.Elements, element => element.Geometry != null);
        Assert.Contains(kept.Elements, element => element.Parameters.Count > 0);
        Assert.Equal(Describe(kept), Describe(released));
    }

    /// <summary>A rewritten file has two sets of streams, its own and the rewritten ones. The read that releases its partitions
    /// lets the streams of the file go once the element records are read, before the blocks are decoded; the two tests above
    /// compare what it reads. A read that keeps its partitions keeps both sets.</summary>
    [SkippableFact]
    public void Test2025_TheStreamsOfTheFileGoBeforeTheBlocksAreDecoded()
    {
        string path = TestFiles.Find("Test_2025.rvt");
        var releasing = new RvtFileReader(new RvtReaderOptions { R22Layout = true, ReleasePartitions = true });
        releasing.Read(path);
        var keeping = new RvtFileReader(new RvtReaderOptions { R22Layout = true });
        keeping.Read(path);

        Assert.True(releasing.LastParsingState!.FileStreamsReleasedBeforeBlocks);
        Assert.False(keeping.LastParsingState!.FileStreamsReleasedBeforeBlocks);
    }

    /// <summary>With <see cref="RvtReaderOptions.ResolveCurrentCopies"/> off the type of a wall, a text note or a dimension
    /// depends on what the stream walk anchors, so the streams of a file with such records stay until the walk is over; the
    /// model is the one read without the release.</summary>
    [SkippableFact]
    public void Test2025_WithoutCurrentCopiesTheStreamsOfTheFileWaitForTheWalk_AndTheModelIsTheSame()
    {
        string path = TestFiles.Find("Test_2025.rvt");
        var keeping = new RvtFileReader(new RvtReaderOptions { R22Layout = true, ResolveCurrentCopies = false });
        var kept = keeping.Read(path);
        var releasing = new RvtFileReader(new RvtReaderOptions { R22Layout = true, ReleasePartitions = true, ResolveCurrentCopies = false });
        var released = releasing.Read(path);

        Assert.False(releasing.LastParsingState!.FileStreamsReleasedBeforeBlocks);
        Assert.Equal(Describe(kept), Describe(released));
    }

    /// <summary>Compares the scene of <see cref="RvtSceneReader.Read(string, RvtSceneOptions?)"/>, which releases the partitions, with the
    /// scene mapped from a document that was opened with the same options except the release.</summary>
    private static SceneDocument AssertSameScene(string path)
    {
        var keeping = RvtSceneReader.ReaderOptions(new RvtReadDiagnostics(), null);
        keeping.ReleasePartitions = false;
        var kept = RvtSceneReader.Read(RvtDocument.Open(path, keeping), new RvtSceneOptions { ModelKey = Path.GetFileName(path) });
        var released = RvtSceneReader.Read(path);

        Assert.Equal(SceneJson.Write(kept.Document), SceneJson.Write(released.Document));
        return released.Document;
    }

    private static string SyntheticModel()
    {
        string path = TestFiles.Scratch($"release-partitions-{Guid.NewGuid():N}.rvt");
        SpatialPhaseTests.WriteSyntheticNativeR22ModelWithPhaseZero(path);
        return path;
    }

    /// <summary>A synthetic project that the reader reads by its own class schema and can rewrite into the Revit 2022 layout.</summary>
    private static string WideModel()
    {
        string path = TestFiles.Scratch($"release-partitions-wide-{Guid.NewGuid():N}.rvt");
        WideElementRecordsTests.WriteWideProject(path);
        return path;
    }

    // The release moves the reading of the project location ahead of the model, so the location is compared with the elements.
    private static string[] Describe(RevitFileInfo info) =>
    [
        $"transform={Numbers(info.SharedTransform)} active={info.SharedTransformIsActiveLocation} site={info.SiteLatitudeRadians}/"
            + $"{info.SiteLongitudeRadians}/{info.SiteElevationFeet}/{info.SitePlaceName}",
        .. info.Elements.Select(element => string.Join('|', element.Id, element.CategoryId, element.Category, element.Name, element.TypeId,
            element.UniqueId, element.Geometry?.Faces.Count, Numbers(element.Geometry?.BoundingBox ?? element.BoundingBox),
            // what the reader takes from the decoded geometry blocks besides the geometry of the element
            element.CoarseSurfaceArea, element.MediumSolidTotals, element.MediumGeometry?.Faces.Count,
            element.FamilyCutGeometry?.Faces.Count, element.OwnPrimaryPlanarBody?.Faces.Count,
            string.Join(';', element.Parameters.Select(parameter =>
                $"{parameter.Id}={parameter.Value}:{parameter.HasNoRevitValue}:{parameter.HasResolvedZeroElementId}:{parameter.DefinitionName}:{parameter.StorageType}")))),
    ];

    private static string Numbers(double[]? values) => values == null ? "-" : string.Join(',', values);
}
