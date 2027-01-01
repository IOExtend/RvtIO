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

    [Theory]
    [InlineData(true, false, new[] { "F90" })]
    [InlineData(false, false, new[] { "F90" })]
    // a value of the instances is not the type's
    [InlineData(true, true, new string[0])]
    public void FireRatingOfAFamilyTypeIsReadFromItsTable(bool sceneOnly, bool ofInstances, string[] expected)
    {
        var type = new Element { Id = 10, CategoryId = -2000014 };
        var native = new TfBlockDeserializer.NativeParams();
        native.NamedParams.Add(new(-1001206, "F90", 0, -1, 0, ofInstances, false));
        var state = new ParsingState();
        state.NativeParams[10] = native;
        state.ElemClassIdx[10] = 1829;
        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [type] }, state, sceneOnly: sceneOnly);
        Assert.Equal(expected, type.ReadParameters.Where(parameter => parameter.Id == -1001206 && !parameter.HasNoRevitValue).Select(parameter => parameter.Value));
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
    [InlineData(1604, 1)]
    [InlineData(1604, 0)]
    [InlineData(1623, 3)]
    [InlineData(1623, 0)]
    public void AFaceHostCountsTheMassFacesItKeepsInline(int recordClass, int faces)
    {
        byte[] block = FaceHost((ushort)recordClass, faces);
        var fields = TfBlockDeserializer.ExtractParams(block, 0, BitConverter.ToUInt32(block, 8), (ushort)recordClass)!.Fields;
        Assert.Equal(faces, fields[recordClass + ":m_definingFaceRefs"]);
    }

    [Theory]
    [InlineData(1604)]
    [InlineData(1623)]
    public void AListOfMassFacesThatIsNotReadIsNotCounted(int recordClass)
    {
        // the count promises more faces than the block holds
        byte[] block = FaceHost((ushort)recordClass, faces: 0, declared: 1000);
        var native = TfBlockDeserializer.ExtractParams(block, 0, BitConverter.ToUInt32(block, 8), (ushort)recordClass);
        Assert.False(native?.Fields.ContainsKey(recordClass + ":m_definingFaceRefs") == true);
    }

    // The root of a FaceRoof or FaceWall of the 2022 layout with every field empty but the list of its defining faces.
    private static byte[] FaceHost(ushort classId, int faces, int? declared = null)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(100u);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(classId);
        foreach (var field in TfBlockDeserializer.SerializationFields(classId)!) Write(field);
        writer.Write(0u);
        byte[] block = stream.ToArray();
        uint size = (uint)block.Length - 16;
        BitConverter.GetBytes(size).CopyTo(block, 8);
        BitConverter.GetBytes(size).CopyTo(block, block.Length - 4);
        return block;

        void Write(TfBlockDeserializer.TfField field)
        {
            if (field.Name == "m_aFaces")
            {
                writer.Write(declared ?? faces);
                for (int i = 0; i < faces; i++)
                    foreach (var part in TfBlockDeserializer.SerializationFields(field.Ref!.Value)!) Write(part);
                return;
            }
            if (field.Mods >> 4 is 5 or 6) { writer.Write(0u); return; }
            for (int index = 0; index < (field.Mods >> 4 == 1 ? field.Cnt!.Value : 1); index++)
                switch (field.Type)
                {
                    case 1: case 2: writer.Write((byte)0); break;
                    case 3: writer.Write((short)0); break;
                    case 4: case 5: case 6: writer.Write(0); break;
                    case 7: case 11: writer.Write(0d); break;
                    // Trf.m_3x3: three rows of three doubles
                    case 13 when field.Name == "m_3x3": writer.Write(new byte[72]); return;
                    case 14 when (field.Mods & 15) == 0 && field.Ref is not null and not 20:
                        foreach (var nested in TfBlockDeserializer.SerializationFields(field.Ref.Value)!) Write(nested);
                        break;
                    case 14: writer.Write(field.Ref == 20 ? -1 : 0); break;
                    default: throw new InvalidOperationException($"{field.Declaring}:{field.Name} {field.Type}");
                }
        }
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

    // A legacy railing keeps its stair in m_stairsComponentId with m_stairsId zero: the stair hosts it, whatever the level.
    [Theory]
    [InlineData(0, 576198, null)]
    [InlineData(0, 0, 30)]
    public void ALegacyRailingOnAStairHasNoBaseLevel(int stair, int component, int? level)
    {
        var railing = Apply(Railing, native =>
        {
            native.Fields["485:m_stairsId"] = stair;
            native.Fields["485:m_stairsComponentId"] = component;
            native.Fields["m_assocLevelId"] = 30;
        }, category: -2000126);
        Assert.Equal(level, Value(railing, -1008620));
    }

    // A stored driver whose curve was not read is unknown: it is not the null curve that a beam on a line lists.
    [Fact]
    public void AnUnreadDriverCurveIsNotANullCurve()
    {
        var native = new TfBlockDeserializer.NativeParams();
        native.Fields["1794:m_pCurveDriver"] = 5;
        var element = new Element { Id = 1 };
        ElementBuilder.ApplyFamilyPlacement(native, element);
        Assert.Equal("", element.FamilyDriverCurveClass);
        native.Fields["87:m_pCrv"] = 0;
        ElementBuilder.ApplyFamilyPlacement(native, element);
        Assert.Null(element.FamilyDriverCurveClass);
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
        Assert.Null(Apply(880, native => native.DoubleFields["880:m_length"] = 1e30).RebarCoverDistance); // unset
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
    public void APropertySetKeepsItsKind()
    {
        Assert.Equal(2, Apply(3073, native => native.Fields["3073:m_propertySetType"] = 2, category: -2000924).PropertySetType);
        Assert.Null(Apply(3073, _ => { }, category: -2000924).PropertySetType);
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
