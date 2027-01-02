using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;
using Capture = RvtIO.Parsing.WideBlockWalker.Capture;
using Kind = RvtIO.Parsing.WideBlockWalker.CaptureKind;

namespace RvtIO.Tests;

/// <summary>The scene rows of a rebar set: what the record of the bar instance holds, and what follows from it.</summary>
public class RebarSceneParametersTests
{
    private const int Length = 100, Angle = 101;

    private static RebarSetValues Set(bool uniform = true, bool whole = true, int layout = 2) =>
        new(8, layout, 100 / 304.8, 1135.6 / 304.8, uniform, 7, 21, -1, true, false, true, true, [(Length, 599.5 / 304.8), (Angle, 0)], whole)
        {
            ShapeName = "M_T1", ShapeStyle = 1, StirrupAttachment = 0, HookName0 = "Stirrup 135", HookName1 = null,
        };

    private static Dictionary<string, string> Read(RebarSetValues? set, string release = "2022", int system = 0, double nominal = 10 / 304.8,
        bool container = false)
    {
        var element = new Element
        {
            Id = 1,
            RebarBars = new RebarBars(9, system, null, [], nominal, 10 / 304.8, LengthRoundingMillimetres: 10,
                Items: container ? [] : null)
            {
                SetValues = set,
            },
        };
        var state = new ParsingState();
        void Define(int id, string caption, string spec)
        {
            var native = new TfBlockDeserializer.NativeParams();
            native.Fields["2870:m_pParamDef.class"] = 612;
            native.Fields["301:m_paramElemId"] = id;
            native.Fields["301:m_groupElemId"] = -1;
            native.StringFields["301:m_caption"] = caption;
            native.StringFields["612:m_specTypeId"] = spec;
            state.ElemClassIdx[(uint)id] = 2874;
            state.NativeParams[(uint)id] = native;
        }
        Define(Length, "A", "autodesk.spec.aec.structural:reinforcementLength-1.0.0");
        Define(Angle, "Opening", "autodesk.spec.aec:angle-1.0.0");
        var info = new RevitFileInfo
        {
            Elements = [element], Metadata = new() { RevitVersion = release }, UserParameters = UserParameterCatalog.BuildDefinitions(state),
        };
        return new SceneParameters(RvtDocument.FromInfo(info)).Read(element, false).ToDictionary(row => row.Name, row => row.Value.Text);
    }

    [Fact]
    public void AWholeSet_ShowsItsStoredAndDerivedValues()
    {
        var rows = Read(Set());
        Assert.Equal("Shape Driven", rows["Geometry"]);
        Assert.Equal("Maximum Spacing", rows["Layout Rule"]);
        Assert.Equal("100 mm", rows["Spacing"]);
        Assert.Equal("M_T1", rows["Shape"]);
        Assert.Equal("Stirrup / Tie", rows["Style"]);
        Assert.Equal("Interior Face of Cover Reference", rows["Stirrup/Tie Attachment"]);
        Assert.Equal("Stirrup 135", rows["Hook At Start"]);
        Assert.Equal("None", rows["Hook At End"]);
        Assert.Equal("0 °", rows["Hook Rotation At Start"]);
        Assert.False(rows.ContainsKey("Hook Rotation At End"));
        Assert.Equal("None", rows["End Treatment At End"]);
        Assert.Equal("8", rows["Quantity"]);
        Assert.Equal("599.5 mm", rows["A"]);
        Assert.Equal("0 °", rows["Opening"]);
        Assert.Equal("1135.6 mm", rows["Bar Length"]);
        // eight bars of 1140 mm, the length as the document rounds it
        Assert.Equal("9120 mm", rows["Total Bar Length"]);
        Assert.Equal("716.283 cm³", rows["Reinforcement Volume"]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    public void SpacingThatRevitDoesNotShow_IsLeftOut(int layout)
    {
        var rows = Read(Set(layout: layout));
        Assert.False(rows.ContainsKey("Spacing"));
        Assert.Equal(layout != 4, rows.ContainsKey("Layout Rule"));
    }

    [Fact]
    public void LengthsOfASetOfVaryingBars_AreLeftOut()
    {
        var rows = Read(Set(uniform: false));
        Assert.Equal("8", rows["Quantity"]);
        Assert.All(["A", "Bar Length", "Total Bar Length", "Reinforcement Volume"], name => Assert.False(rows.ContainsKey(name)));
    }

    [Theory]
    [InlineData("2022", true)]
    [InlineData("2024", false)]
    public void VaryingBarsThatAreAllAlike_ShowOneLengthWhereItWasCompared(string release, bool listed)
    {
        var rows = Read(Set(uniform: false) with { BarsAlike = true }, release);
        Assert.Equal(listed, rows.ContainsKey("A"));
        Assert.Equal(listed, rows.ContainsKey("Bar Length"));
    }

    [Fact]
    public void VaryingBars_ShowTheSumOfTheirRoundedLengths()
    {
        double[] lengths = [.. Enumerable.Repeat(1004 / 304.8, 7), 1006 / 304.8];
        var rows = Read(Set(uniform: false) with { IncludedLengths = lengths });
        // seven of 1000 mm and one of 1010 mm
        Assert.Equal("8010 mm", rows["Total Bar Length"]);
        Assert.True(rows.ContainsKey("Reinforcement Volume"));
        Assert.False(rows.ContainsKey("Bar Length"));
        Assert.All(new[]
        {
            Read(Set(uniform: false) with { IncludedLengths = lengths[1..] }),
            Read(Set(uniform: false) with { IncludedLengths = [.. lengths[1..], 1e30] }),
            Read(Set(uniform: false) with { IncludedLengths = lengths, OwnRounding = true }),
            Read(Set(uniform: false) with { IncludedLengths = lengths }, release: "2024"),
        }, other => Assert.False(other.ContainsKey("Total Bar Length")));
    }

    [Fact]
    public void ARecordThatDoesNotStandForAllBars_GivesNoCountOrLength()
    {
        var rows = Read(Set(whole: false), system: 5);
        Assert.Equal("Maximum Spacing", rows["Layout Rule"]);
        Assert.All(["Quantity", "A", "Bar Length", "Total Bar Length", "Geometry", "End Treatment At Start"], name => Assert.False(rows.ContainsKey(name)));
    }

    [Fact]
    public void ValuesThatWereNotVerified_AreLeftOut()
    {
        var other = Read(Set(), release: "2024");
        Assert.Equal("1135.6 mm", other["Bar Length"]);
        Assert.All(["Total Bar Length", "Reinforcement Volume", "Stirrup/Tie Attachment"], name => Assert.False(other.ContainsKey(name)));
        Assert.False(Read(Set() with { OwnRounding = true }).ContainsKey("Total Bar Length"));
        var twoDiameters = Read(Set(), nominal: 12 / 304.8);
        Assert.Equal("9120 mm", twoDiameters["Total Bar Length"]);
        Assert.False(twoDiameters.ContainsKey("Reinforcement Volume"));
    }

    [Fact]
    public void AContainerOrABarWithoutSetValues_HasNone()
    {
        Assert.Empty(Read(null));
        Assert.Empty(Read(Set(), container: true));
    }

    [Fact]
    public void SetValues_CountIncludedBarsAndTakeOnlyDoubleParameters()
    {
        static Capture Int(string key, long value) => new(key, Kind.Integer, value, 0, null, false, 0, key, key);
        var caps = new List<Capture>
        {
            Int("RebarInstBase.m_numberOfBarPositions", 3), Int("RebarInstBase.m_hookTypeId0", -1),
            Int("std::pair< ElementId, ParamVectorIterator >.first", 100), Int("ParamVectorIterator.m_ste", 2), Int("ParamVectorIterator.m_index", 0),
            Int("std::pair< ElementId, ParamVectorIterator >.first", 101), Int("ParamVectorIterator.m_ste", 1), Int("ParamVectorIterator.m_index", 0),
            new(WideBlockWalker.AllItemsKeyPrefix + "ParamVectorValues.m_doubles@0", Kind.Real, 0, 1.5, null, false, 0, "", ""),
        };
        var bare = RebarReader.ReadSetValues(caps);
        Assert.Null(bare.Quantity);
        Assert.Null(bare.BarLength);
        Assert.False(bare.Uniform);
        Assert.False(bare.Unrotated0);
        Assert.Equal([(100, 1.5)], bare.Dimensions);
        for (int i = 0; i < 3; i++) caps.Add(Int($"{WideBlockWalker.AllItemsKeyPrefix}RebarInstBase.m_includedBars@{i}", i == 1 ? 0 : 1));
        Assert.Equal(2, RebarReader.ReadSetValues(caps).Quantity);
        caps.AddRange([
            Int("RebarInstBase.m_distributionType", 0), Int("RebarInstBase.m_layoutRule", 3), Int("RebarInstBase.m_shapeId", 7),
            Int("RebarInstBase.m_hookTypeId1", 8), Int("RebarInstBase.m_endTreatmentTypeId0", -1), Int("RebarInstBase.m_endTreatmentTypeId1", 5),
            new("RebarInstBase.m_maxSpacing", Kind.Real, 0, 0.5, null, false, 0, "", ""),
            new("RebarInstBase.m_orientationAngleAtStart", Kind.Real, 0, 0, null, false, 0, "", ""),
            new("RebarInstBase.m_orientationAngleAtEnd", Kind.Real, 0, 1, null, false, 0, "", ""),
        ]);
        var full = RebarReader.ReadSetValues(caps);
        Assert.Equal((true, 3, 0.5, 7), (full.Uniform, full.LayoutRule, full.MaxSpacing, full.ShapeId));
        Assert.Equal((-1, 8), (full.HookId0, full.HookId1));
        Assert.Equal((true, false, true, false), (full.Unrotated0, full.Unrotated1, full.NoTreatment0, full.NoTreatment1));
    }
}
