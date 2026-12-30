using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The facts and parameters that the native field pass takes from the record of an element.</summary>
public class NativeSceneFactsTests
{
    private const int CurtainWallType = 2559, Floor = 1913, Railing = 485;

    private static Element Apply(int recordClass, Action<TfBlockDeserializer.NativeParams> fill, int category = -2000011)
    {
        var element = new Element { Id = 10, CategoryId = category };
        var native = new TfBlockDeserializer.NativeParams();
        fill(native);
        var state = new ParsingState();
        state.NativeParams[10] = native;
        state.ElemClassIdx[10] = (ushort)recordClass;
        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [element] }, state);
        return element;
    }

    private static object? Value(Element element, int id) => element.ReadParameters.SingleOrDefault(parameter => parameter.Id == id)?.Value;

    [Theory]
    [InlineData(3524, "362:m_oDefiningFaceRefs", 0, 0)]
    [InlineData(3524, "362:m_oDefiningFaceRefs", 363, 1)]
    [InlineData(3451, null, 0, 0)] // a roof with no place for mass faces
    [InlineData(3524, null, 0, null)]
    public void AHostMadeFromMassFacesIsRelatedToMass(int recordClass, string? key, int faces, int? related)
    {
        var host = Apply(recordClass, native => { if (key != null) native.Fields[key] = faces; });
        Assert.Equal(related, Value(host, -1001713));
    }

    [Theory]
    [InlineData(70, 70, 70, 70, 70)]
    [InlineData(70, 70, 70, 71, null)]
    public void BorderMullionsOfACurtainWallTypeAreKnownWhenAllAreTheSame(int a, int b, int c, int d, int? expected)
    {
        var type = Apply(CurtainWallType, native =>
        {
            int[] ids = [a, b, c, d];
            for (int i = 0; i < 4; i++) native.Fields[$"513:m_bordMullions@{i / 2}/{i % 2}"] = ids[i];
            native.Fields["513:m_allowAutoEmbed"] = 1;
        });
        for (int id = -1007394; id <= -1007391; id++) Assert.Equal(expected, Value(type, id));
        Assert.Equal(1, Value(type, -1001009));
    }

    [Theory]
    [InlineData(-1, 30)]
    [InlineData(5, null)] // on a stair
    public void ARailingHasABaseLevelOnlyWithoutAStair(int stair, int? level)
    {
        var railing = Apply(Railing, native =>
        {
            native.Fields["485:m_stairsId"] = stair;
            native.Fields["m_assocLevelId"] = 30;
            native.DoubleFields["485:m_placementOffset"] = 0.25;
        }, category: -2000126);
        Assert.Equal(level, Value(railing, -1008620));
        Assert.Equal(0.25, Value(railing, -1152300));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void OnlyTheFillOfARemovedOpeningIsMarked(int kind, bool fills) =>
        Assert.Equal(fills, Apply(3524, native => native.Fields["2231:m_type"] = kind).FillsRemovedOpening);

    [Fact]
    public void AFloorKeepsItsAnalyticalSwitchAndTheCoversItsFacesAgreeOn()
    {
        var floor = Apply(Floor, native =>
        {
            native.Fields["308:m_enableAnalyticalModel"] = 1;
            native.Fields["877:m_active"] = 1;
            TfBlockDeserializer.KeepRebarCover(native, -1013437, 7);
            TfBlockDeserializer.KeepRebarCover(native, -1013435, 7);
            TfBlockDeserializer.KeepRebarCover(native, -1013435, 8);
        }, category: -2000032);
        Assert.True(floor.FloorAnalyticalModel);
        Assert.Equal([(-1013437, 7)], floor.RebarCovers!);
        Assert.Null(Apply(Floor, native => TfBlockDeserializer.KeepRebarCover(native, -1013437, 7)).RebarCovers); // not active
        Assert.Equal(0.1, Apply(880, native => native.DoubleFields["880:m_length"] = 0.1).RebarCoverDistance);
    }

    [Theory]
    [InlineData(-1, -1)] // on no datum
    [InlineData(44, 44)]
    [InlineData(0, null)]
    public void ASketchPlaneTellsNoDatumFromAnUnreadOne(int stored, int? datum) =>
        Assert.Equal(datum, Apply(3607, native => native.Fields["140:m_elemId"] = stored).SketchPlaneDatumId);

    [Fact]
    public void AStructuralColumnOfAWideFileKeepsBothLevels()
    {
        void Fill(TfBlockDeserializer.NativeParams native)
        {
            for (int i = 0; i < 2; i++)
            {
                native.Fields[WideNativeParams.ColumnLevelKey + i + ".level"] = 40 + i;
                native.DoubleFields[WideNativeParams.ColumnLevelKey + i + ".offset"] = 0.5 * i;
            }
        }
        Assert.Equal((40, 0.0, 41, 0.5), Apply(1794, Fill, category: -2001330).ColumnLevels);
        Assert.Null(Apply(1794, Fill, category: -2000100).ColumnLevels);
    }

    [Fact]
    public void TheCurveDriverOfABeamDecidesItsOrientation()
    {
        var beam = Apply(1794, native =>
        {
            native.Fields["1794:m_insertOrientation"] = 0;
            native.Fields["1708:m_orientation"] = 1;
        }, category: -2001320);
        Assert.Equal(1, Value(beam, -1001573));
    }

    [Fact]
    public void AFamilyKeepsItsClassificationCode() =>
        Assert.Equal("23.30", Apply(1773, native => native.StringFields["1773:m_omniClassCode"] = "23.30").FamilyOmniClassCode);

    [Fact]
    public void FieldsOfAHostTypeNeedAnUnambiguousStructureOrNoValidationAtAll()
    {
        var fields = new HostTypeFields(1, 2, 0, 0, 0);
        var state = new ParsingState();
        state.HostTypeFields[10] = fields;
        var type = new Element { Id = 10, CategoryId = -2000011 };
        // a wide file keeps no validation
        ElementBuilder.ApplyHostTypeCompoundStructures([type], state);
        Assert.Equal(fields, type.SerializedHostTypeFields);
        // two structures of one type do not agree
        state.HostTypeCompoundStructures[10] = new() { BlockCount = 2, ClassId = 512 };
        ElementBuilder.ApplyHostTypeCompoundStructures([type], state);
        Assert.Null(type.SerializedHostTypeFields);
    }
}
