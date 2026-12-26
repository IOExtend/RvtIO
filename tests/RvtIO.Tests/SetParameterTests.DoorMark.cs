using System.Security.Cryptography;
using OpenMcdf;
using RvtIO.BuiltIns;
using RvtIO.Cli;
using RvtIO.Writing;
using Xunit;

namespace RvtIO.Tests;

public sealed partial class SetParameterTests
{
    private const int Mark = (int)BuiltInParameter.ALL_MODEL_MARK;
    private const int DoorSpecClass = 102;

    /// <summary>A family instance of a file whose class has m_oFamInstSpec. <paramref name="Number"/> null: the instance owns no
    /// FamInstDoor. <paramref name="Row"/>: a Mark in the parameter store.</summary>
    private sealed record DoorMark(string? Number, string? Row = null);

    private static byte[] DoorBody(DoorMark door) =>
        InstanceBody("Old", door.Row is null ? BindStore.None : BindStore.Value, door.Row ?? "", Mark, door: door);

    private string DoorSource(DoorMark door, bool twoPartitions = false, BuiltInCategory category = BuiltInCategory.OST_Doors) =>
        CreateSource(family: new(Instance: true, Category: category, Door: door), incrementalWindow: twoPartitions ? new(20, false) : null);

    [Theory]
    [InlineData("110", "rev-door", false)]
    [InlineData("110", "rev-door", true)]
    [InlineData("110", "", false)]
    [InlineData("", "First", false)]
    [InlineData("", "First", true)]
    public void WritesTheMarkOfADoorToItsDoorNumber(string before, string value, bool twoPartitions)
    {
        string source = DoorSource(new(before), twoPartitions);

        var result = RvtWriter.SetParameters(source, Output, [new(ProjectId, Mark, "Staged"), new(ProjectId, Mark, value)]);

        Assert.Equal(1, result.RewrittenRecordCount);
        using var input = RootStorage.OpenRead(source);
        using var output = RootStorage.OpenRead(Output);
        // The whole body: the number is replaced and no Mark row is added to the parameter store.
        Assert.Equal(DoorBody(new(value)), ReadBody(output, partition: twoPartitions ? "1" : "0"));
        if (twoPartitions)
            Assert.Equal(ReadPartition(input, "0"), ReadPartition(output, "0"));
    }

    [Fact]
    public void KeepsADoorRecordWhoseMarkIsAlreadyTheRequestedValue()
    {
        var result = RvtWriter.SetParameter(DoorSource(new("110")), Output, ProjectId, BuiltInParameter.ALL_MODEL_MARK, "110");
        Assert.Equal(0, result.RewrittenRecordCount);
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Doors, "312", false)]
    [InlineData(BuiltInCategory.OST_Doors, null, true)]
    [InlineData(BuiltInCategory.OST_Windows, "12", true)]
    [InlineData(BuiltInCategory.OST_LightingFixtures, null, false)]
    public void WritesTheMarkOfAnInstanceWithoutADoorNumberToItsParameterStore(BuiltInCategory category, string? before, bool twoPartitions)
    {
        string source = DoorSource(new(null, before), twoPartitions, category);

        RvtWriter.SetParameter(source, Output, ProjectId, BuiltInParameter.ALL_MODEL_MARK, "New");

        using var output = RootStorage.OpenRead(Output);
        Assert.Equal(DoorBody(new(null, "New")), ReadBody(output, partition: twoPartitions ? "1" : "0"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RefusesADoorWithBothADoorNumberAndAStoredMark(bool twoPartitions)
    {
        string source = DoorSource(new("110", "rev-door"), twoPartitions);
        byte[] hash = SHA256.HashData(File.ReadAllBytes(source));

        var (exit, text, error) = RunCli((output, errors) =>
            SetParameterCommand.Run([source, Output, ProjectId.ToString(), Mark.ToString(), "New"], output, errors));

        Assert.Equal(SaveAsCommand.Refused, exit);
        Assert.Contains("unverified-parameter-storage", error);
        Assert.DoesNotContain("Saved", text + error);
        Assert.False(File.Exists(Output));
        Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
    }

    private object? ShownValue(string path, long element, int parameter) =>
        RvtDocument.Open(path).GetElement(element)!.ReadParameters.Single(p => p.Id == parameter).Value;

    /// <summary>Runs set-parameter, or edit-parameters with a manifest of the one edit.</summary>
    private (int Exit, string Output, string Error) RunEdit(bool batch, string source, long element, int parameter, string value) =>
        RunCli((output, errors) => batch
            ? SetParameterCommand.RunBatch([source, Output, Manifest(
                $$"""[{"elementId":{{element}},"parameterId":{{parameter}},"value":"{{value}}"}]""")], output, errors)
            : SetParameterCommand.Run([source, Output, element.ToString(), parameter.ToString(), value], output, errors));

    [Theory]
    [InlineData(false, false, "110", "rev-door")]
    [InlineData(false, true, "110", "rev-door")]
    [InlineData(true, false, "110", "rev-door")]
    [InlineData(true, true, "110", "rev-door")]
    [InlineData(false, false, "", "First")]
    [InlineData(true, true, "", "First")]
    [InlineData(false, true, "110", "")]
    [InlineData(true, false, "110", "")]
    public void ACommandWritesTheMarkOfADoorThatTheOutputHolds(bool batch, bool twoPartitions, string before, string value)
    {
        string source = DoorSource(new(before), twoPartitions);

        var (exit, _, error) = RunEdit(batch, source, ProjectId, Mark, value);

        Assert.True(exit == RvtExitCodes.Success, error);
        using var output = RootStorage.OpenRead(Output);
        Assert.Equal(DoorBody(new(value)), ReadBody(output, partition: twoPartitions ? "1" : "0"));
    }

    [Theory]
    [InlineData(false, "60 MIN", "90 MIN")]
    [InlineData(true, "60 MIN", "90 MIN")]
    [InlineData(false, "", "90 MIN")]
    [InlineData(true, "", "90 MIN")]
    [InlineData(false, "60 MIN", "")]
    [InlineData(true, "60 MIN", "")]
    public void ACommandWritesTheFireRatingOfADoorTypeThatTheOutputHolds(bool batch, string before, string value)
    {
        const int rating = (int)BuiltInParameter.FIRE_RATING;
        string source = CreateSource(family: new(Category: BuiltInCategory.OST_Doors, OnlyPrimary: true,
            Identity: new(BuiltInParameter.FIRE_RATING, before)));

        var (exit, _, error) = RunEdit(batch, source, ProjectId, rating, value);

        Assert.True(exit == RvtExitCodes.Success, error);
        using var output = RootStorage.OpenRead(Output);
        Assert.Equal(SymbolBody(ProjectId, -1, "Old", identity: new(BuiltInParameter.FIRE_RATING, value)), ReadBody(output));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACommandRefusesTheFireRatingOfADoorTypeStoredInTwoPartitions(bool batch)
    {
        const int rating = (int)BuiltInParameter.FIRE_RATING;
        string source = CreateSource(family: new(Category: BuiltInCategory.OST_Doors, OnlyPrimary: true,
            Identity: new(BuiltInParameter.FIRE_RATING, "60 MIN")), incrementalWindow: new(20, false));

        var (exit, text, error) = RunEdit(batch, source, ProjectId, rating, "90 MIN");

        Assert.Equal(SaveAsCommand.Refused, exit);
        Assert.Contains($"Element {ProjectId}, parameter ", error);
        Assert.Contains($"({rating})", error);
        Assert.Equal("", text);
        Assert.False(File.Exists(Output));
    }

    [Fact]
    public void ABatchWithOneRefusedEditNamesItAndWritesNothing()
    {
        string source = DoorSource(new("110"));
        byte[] hash = SHA256.HashData(File.ReadAllBytes(source));

        var (exit, text, error) = RunCli((output, errors) => SetParameterCommand.RunBatch([source, Output, Manifest(
            $$"""[{"elementId":{{ProjectId}},"parameterId":{{Mark}},"value":"Staged"},{"elementId":999,"parameterId":{{Mark}},"value":"New"}]""")],
            output, errors));

        Assert.Equal(SaveAsCommand.Refused, exit);
        Assert.Contains("Element 999, parameter ", error);
        Assert.Contains($"({Mark})", error);
        Assert.Equal("", text);
        Assert.Equal([source], Directory.GetFiles(_folder, "*.rvt*"));
        Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
    }

    // The check of the written file, on files that do not show the value: an unchanged door number, and the row that earlier
    // versions added beside it.
    [Theory]
    [InlineData("110", null)]
    [InlineData("110", "New")]
    [InlineData("", "New")]
    [InlineData(null, null)]
    [InlineData(null, "Old")]
    public void TheCheckOfTheWrittenFileRefusesAMarkTheReaderDoesNotShow(string? number, string? row)
    {
        string file = DoorSource(new(number, row));
        var error = Assert.Throws<RvtWriteRefusedException>(() =>
            ParameterReadBack.Verify(file, Tags(2022), sizeof(int), [new(ProjectId, Mark, "New")], new()));
        Assert.Equal("unverified-parameter-storage", error.Kind);
        Assert.Contains($"Element {ProjectId}, parameter ", error.Message);
        Assert.Contains($"({Mark})", error.Message);
    }

    [Fact]
    public void TheCheckOfTheWrittenFileTakesTheLastValueOfAParameter()
    {
        string file = DoorSource(new("New"));
        ParameterReadBack.Verify(file, Tags(2022), sizeof(int), [new(ProjectId, Mark, "Staged"), new(ProjectId, Mark, "New")], new());
    }

    [Fact]
    public void TheCheckOfTheWrittenFileRefusesAFileWithoutAnEditedRecord()
    {
        var planned = new ParameterWriter.Pending();
        planned.Apply(new([new(0, 102, ProjectId, DoorBody(new("New")))], null));
        var error = Assert.Throws<RvtWriteRefusedException>(() =>
            ParameterReadBack.Verify(DoorSource(new("110")), Tags(2022), sizeof(int), [], planned));
        Assert.Contains($"element {ProjectId} ", error.Message);
    }

    /// <summary>A copy in the folder of the output: a file with relative links is only written beside its source.</summary>
    private string SampleCopy(string relative)
    {
        string source = Path.Combine(_folder, "sample.rvt");
        File.Copy(TestFiles.FindRelative(relative), source);
        return source;
    }

    // One partition, two partitions, and a door without a FamInstDoor of the Autodesk 2021 sample.
    [SkippableTheory]
    [InlineData(152622, false, "rev-door")]
    [InlineData(152622, true, "rev-door")]
    [InlineData(152622, true, "")]
    [InlineData(159804, false, "rev-door")]
    [InlineData(159804, true, "rev-door")]
    [InlineData(159804, true, "")]
    [InlineData(157814, false, "rev-door")]
    [InlineData(157814, true, "rev-door")]
    [InlineData(157814, true, "")]
    public void TheReaderShowsTheMarkThatACommandWroteToASampleDoor(int door, bool batch, string value)
    {
        string source = SampleCopy("2021/rac_advanced_sample_project.rvt");

        var (exit, _, error) = RunEdit(batch, source, door, Mark, value);

        Assert.True(exit == RvtExitCodes.Success, error);
        Assert.Equal(value, ShownValue(Output, door, Mark));
    }

    [SkippableTheory]
    [InlineData(false, "90 MIN")]
    [InlineData(true, "")]
    public void TheReaderShowsTheFireRatingThatACommandWroteToASampleDoorType(bool batch, string value)
    {
        const int type = 387954, rating = (int)BuiltInParameter.FIRE_RATING;
        string source = SampleCopy("2025/Snowdon Towers Sample Architectural.rvt");
        Assert.Equal("NR", ShownValue(source, type, rating));

        var (exit, _, error) = RunEdit(batch, source, type, rating, value);

        Assert.True(exit == RvtExitCodes.Success, error);
        Assert.Equal(value, ShownValue(Output, type, rating));
    }
}
