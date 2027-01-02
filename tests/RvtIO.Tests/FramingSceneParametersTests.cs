using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Scene values of the elevations, of the solid and of the ends of a structural framing member.</summary>
public class FramingSceneParametersTests
{
    [Theory]
    [InlineData("2027", -1d, "Cut Length=2438.4 mm")]
    // a coped end is not measured by the extent of the solid
    [InlineData("2027", 0.5, "")]
    [InlineData("2022", -1d, "Cut Length=2438.4 mm")]
    // the other releases were not compared
    [InlineData("2024", -1d, "")]
    public void CutLengthIsTheExtentOfTheSolidAlongTheDriveLine(string release, double coping, string expected)
    {
        var beam = CutBeam();
        beam.FramingCopingDistance = coping;
        Assert.Equal(expected, Text(release, beam));
    }

    [Theory]
    // a connection cuts the member it joins by its fabrication
    [InlineData(1, "")]
    [InlineData(2, "Cut Length=2438.4 mm")]
    // the connections were not read
    [InlineData(null, "")]
    public void AMemberAConnectionJoinsHasNoCutLength(int? joined, string expected) =>
        Assert.Equal(expected, CutText("2027", CutBeam(), joined is { } id ? [id] : null));

    [Theory]
    [InlineData("2022", 0, 0, 0d, 0d, "Cut Length=2438.4 mm")]
    // unequal ends tilt the solid against the drive line
    [InlineData("2022", 1, 0, 0d, 0d, "")]
    [InlineData("2022", 0, 1, 0d, 0d, "")]
    [InlineData("2022", 0, 0, 0.01, 0d, "")]
    [InlineData("2022", 0, 0, 0d, 0.01, "")]
    // offsets that were not read do not make the ends equal
    [InlineData("2022", 0, 0, null, null, "")]
    // the ends were compared in Revit 2022 only
    [InlineData("2027", 0, 0, 0d, 0d, "")]
    public void IndependentJustificationNeedsEqualEndsForACutLength(string release, int endY, int endZ, double? endYOffset, double? endZOffset,
        string expected)
    {
        var beam = CutBeam();
        beam.Parameters.Add(Stored(BuiltInParameter.YZ_JUSTIFICATION, 1));
        double? start = endYOffset == null ? null : 0;
        beam.FramingEnds = (new(-1, -1, 0, 0, 0, start, start), new(-1, -1, 0, endY, endZ, endYOffset, endZOffset));
        Assert.Equal(expected, CutText(release, beam, joined: []));
    }

    [Theory]
    [InlineData(0d, 0d, "Cut Length=2438.4 mm")]
    [InlineData(1e30, 0d, "")]
    [InlineData(0d, -1e30, "")]
    public void EqualNativeOffsetsMustBothBeSet(double y, double z, string expected)
    {
        var beam = CutBeam();
        beam.Parameters.Add(Stored(BuiltInParameter.YZ_JUSTIFICATION, 1));
        var native = new TfBlockDeserializer.NativeParams();
        foreach (int end in new[] { 0, 1 })
        {
            native.Fields[$"705:m_endOfReferencedElement@{end}"] = -1;
            native.Fields[$"705:m_levelReferenceId@{end}"] = -1;
            native.Fields[$"2080:m_yJustification@{end}"] = 0;
            native.Fields[$"2080:m_zJustification@{end}"] = 0;
            native.DoubleFields[$"705:m_attachmentDistance@{end}"] = 0;
            native.DoubleFields[$"2080:m_yOffsets@{end}"] = y;
            native.DoubleFields[$"2080:m_zOffsets@{end}"] = z;
        }
        var state = new ParsingState();
        state.NativeParams[(uint)beam.Id] = native;
        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [beam] }, state);
        Assert.NotNull(beam.FramingEnds);
        Assert.Equal(expected, CutText("2022", beam, joined: []));
    }

    private static string CutText(string release, Element beam, int[]? joined) =>
        string.Join(";", Properties(release, beam, other: null, joined: joined, joinsRead: joined != null)
            .Where(property => property.Name == "Cut Length")
            .Select(property => property.Name + "=" + property.Value.Text));

    [Theory]
    // the distance is the height of the end above the level
    [InlineData("2022", 10d, "Start Attachment Level Reference=Low;Start Attachment Elevation=3048 mm")]
    // attached to a member: no distance along it, and the end is not on the level
    [InlineData("2022", 0d, "Start of Attachment to Reference Element=End")]
    // a distance that is not the height above the level is neither
    [InlineData("2022", 4d, "")]
    [InlineData("2027", 10d, "")]
    public void AttachedEndListsItsLevelOrItsReferenceEnd(string release, double distance, string expected)
    {
        var beam = Beam(Stored(BuiltInParameter.STRUCTURAL_BEAM_START_ATTACHMENT_TYPE, 1));
        beam.CurveDriverLineZ = (15, 20);
        beam.FramingEnds = (new(1, 2, distance, null, null), new(-1, -1, 0, null, null));
        // the type itself is listed with or without the values of the ends
        Assert.Equal(expected, Text(release, beam, Low(5), "Start Attachment Type"));
    }

    [Theory]
    [InlineData(1, "Start y Justification=Origin;Start z Justification=Top;End y Justification=Left;End z Justification=Bottom")]
    [InlineData(0, "")]
    public void IndependentJustificationListsBothEnds(int independent, string expected)
    {
        var beam = Beam(Stored(BuiltInParameter.YZ_JUSTIFICATION, independent));
        beam.FramingEnds = (new(-1, -1, 0, 2, 0), new(-1, -1, 0, 0, 3));
        Assert.Equal(expected, Text("2022", beam, other: null, "yz Justification"));
    }

    [Theory]
    [InlineData("2022", 0d, 0d, -1d, "Elevation at Top=609.6 mm;Elevation at Bottom=304.8 mm")]
    // noise of the stored doubles
    [InlineData("2027", 2e-9, 0d, 0d, "Elevation at Top=609.6 mm;Elevation at Bottom=304.8 mm")]
    // sloped
    [InlineData("2022", 0.01, 0d, 0d, "")]
    // the project base point is not at zero
    [InlineData("2022", 0d, 4d, 0d, "")]
    [InlineData("2022", 0d, null, 0d, "")]
    // a release that was not compared
    [InlineData("2024", 0d, 0d, 0d, "")]
    public void LevelMemberUsesTheDecodedBasePointNotItsOutline(string release, double rise, double? baseZ, double outlineZ, string expected)
    {
        // the elevations are what the reader derives from the box of the member, not a field of the file
        var beam = Beam(new Parameter { Id = (int)BuiltInParameter.STRUCTURAL_ELEVATION_AT_TOP, Value = 2d, StorageType = StorageType.Double },
            new Parameter { Id = (int)BuiltInParameter.STRUCTURAL_ELEVATION_AT_BOTTOM, Value = 1d, StorageType = StorageType.Double });
        beam.CurveDriverLineZ = (10, 10 + rise);
        Assert.Equal(expected, Text(release, beam, BasePoint(outlineZ), heightState: HeightState(baseZ)));
    }

    [Theory]
    // the datum of a source read, where the table of the base points is not filled
    [InlineData(0d, "Elevation at Top=609.6 mm;Elevation at Bottom=304.8 mm")]
    [InlineData(4d, "")]
    [InlineData(null, "")]
    public void SourceReadBasePointGivesTheFramingElevations(double? sourceZ, string expected)
    {
        var beam = Beam(new Parameter { Id = (int)BuiltInParameter.STRUCTURAL_ELEVATION_AT_TOP, Value = 2d, StorageType = StorageType.Double },
            new Parameter { Id = (int)BuiltInParameter.STRUCTURAL_ELEVATION_AT_BOTTOM, Value = 1d, StorageType = StorageType.Double });
        beam.CurveDriverLineZ = (10, 10);
        var state = HeightState(null);
        state.SourceProjectBasePointElevation = sourceZ;
        Assert.Equal(expected, Text("2027", beam, other: null, heightState: state));
    }

    [Theory]
    // the point of the project base point, and a point that is not finite
    [InlineData(0d, 0d)]
    [InlineData(4d, 4d)]
    [InlineData(double.NaN, null)]
    // no point, or two of them, tell no datum
    [InlineData(null, null)]
    public void BasePointElevationIsTheZOfItsQueuedPoint(double? z, double? expected)
    {
        double[] points = z is double value ? [value] : [];
        Assert.Equal(expected, ReadBasePointElevation(points));
    }

    [Fact]
    public void BasePointWithTwoQueuedPointsHasNoElevation()
    {
        Assert.Null(ReadBasePointElevation([0d, 0d]));
    }

    // Walks a base point record that queues one GPoint for each of its points, as a source read does.
    private static double? ReadBasePointElevation(double[] points)
    {
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(1, "BasePoint", 0, 1, [new("m_pointA", 14, 1, 0, null, null, null, null), new("m_pointB", 14, 1, 0, null, null, null, null)], []),
                new(2, "GPoint", 0, 1, [new("m_coord", 7, 16, 0, 3, null, null, null)], []),
            ],
        };
        var fields = new WideNativeParams(schema, captureSceneMetadata: true);
        using var payload = new MemoryStream();
        using (var writer = new BinaryWriter(payload, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            // the class tag of the record leads the block
            writer.Write((ushort)1);
            // the pointers: a handle, and the class tag of the queued point; a null pointer has no handle
            for (int i = 0; i < 2; i++)
            {
                if (i >= points.Length) { writer.Write(0u); continue; }
                writer.Write(1u + (uint)i); writer.Write((ushort)2);
            }
            // the queued points in their order
            foreach (double z in points)
            {
                writer.Write(0.0); writer.Write(0.0); writer.Write(z);
            }
        }
        byte[] bytes = payload.ToArray();
        var walk = fields.Walker.Run(bytes, 0, bytes.Length, 1);
        Assert.True(walk.Exact, walk.Error);
        return fields.ReadSceneMetadata(walk, 1).BasePointElevation;
    }

    [Theory]
    [InlineData(null, true, "3657.6 mm")]
    [InlineData(1e30, true, "3657.6 mm")]
    [InlineData(1e30, false, null)]
    [InlineData(11d, true, "3352.8 mm")]
    public void MemberTopElevationFallsBackToAValidBound(double? top, bool valid, string? expected)
    {
        var beam = top is double value ? Beam(Stored(BuiltInParameter.STRUCTURAL_ELEVATION_AT_TOP, value)) : Beam();
        beam.CurveDriverLineZ = (10, 10);
        beam.BoundingBox = [0, 0, valid ? 9 : 13, 10, 1, 12];
        var properties = Properties("2022", beam, BasePoint(0), HeightState(0));
        Assert.Equal(expected, properties.SingleOrDefault(p => p.Key == "revit:bip:" + (int)BuiltInParameter.STRUCTURAL_ELEVATION_AT_TOP)?.Value.Text);
    }

    private static Element BasePoint(double outlineZ) => new()
    {
        Id = 2, CategoryId = (int)BuiltInCategory.OST_ProjectBasePoint, BoundingBox = [0, 0, outlineZ, 0, 0, Math.Max(0, outlineZ)],
    };

    private static ParsingState HeightState(double? baseZ)
    {
        var state = new ParsingState();
        if (baseZ is double z)
        {
            state.Records[2] = new ElementRecord { ElemId = 2, CategoryId = (int)BuiltInCategory.OST_ProjectBasePoint };
            state.BasePointCoordinates[2] = ([0, 0, z], [0, 0, 0]);
        }
        state.ReleaseRecordWalkTables();
        return state;
    }

    [Theory]
    // on the level, with a height of zero
    [InlineData(1, 5d, 5d)]
    // no referenced end
    [InlineData(-1, 0d, 5d)]
    // an arc has no height to compare, and neither has a level without its elevation
    [InlineData(1, null, 5d)]
    [InlineData(1, 0d, null)]
    public void EndOfAnUnknownKindOfAttachmentListsNothing(int referencedEnd, double? z, double? elevation)
    {
        var beam = Beam(Stored(BuiltInParameter.STRUCTURAL_BEAM_START_ATTACHMENT_TYPE, 1));
        beam.CurveDriverLineZ = z is { } height ? (height, height + 5) : null;
        beam.FramingEnds = (new(referencedEnd, 2, 0, null, null), new(-1, -1, 0, null, null));
        Assert.Equal("", Text("2022", beam, Low(elevation), "Start Attachment Type"));
    }

    [Theory]
    // not attached at a distance
    [InlineData(2, true)]
    // not a value of the file
    [InlineData(1, false)]
    public void OnlyAStoredDistanceAttachmentListsItsValues(int type, bool stored)
    {
        var parameter = Stored(BuiltInParameter.STRUCTURAL_BEAM_START_ATTACHMENT_TYPE, type);
        parameter.FromNativeFields = stored;
        var beam = Beam(parameter);
        beam.CurveDriverLineZ = (15, 20);
        beam.FramingEnds = (new(1, 2, 10, null, null), new(-1, -1, 0, null, null));
        Assert.Equal("", Text("2022", beam, Low(5), "Start Attachment Type"));
    }

    [Fact]
    public void SecondEndListsItsOwnHeightUnderItsOwnParameters()
    {
        var beam = Beam(Stored(BuiltInParameter.STRUCTURAL_BEAM_END_ATTACHMENT_TYPE, 1));
        beam.CurveDriverLineZ = (15, 20);
        beam.FramingEnds = (new(-1, -1, 0, null, null), new(-1, 2, 15, null, null));
        Assert.Equal("End Attachment Level Reference=Low;End Attachment Elevation=4572 mm", Text("2022", beam, Low(5), "End Attachment Type"));
        Assert.Contains(Properties("2022", beam, Low(5)), p => p.Key == "revit:bip:" + (int)BuiltInParameter.STRUCTURAL_ATTACHMENT_END_VALUE_ELEVATION);
    }

    [Fact]
    public void NativeEndFieldsBecomeTheFramingEnds()
    {
        var native = new TfBlockDeserializer.NativeParams();
        for (int end = 0; end < 2; end++)
        {
            native.Fields["705:m_endOfReferencedElement@" + end] = end;
            native.Fields["705:m_levelReferenceId@" + end] = 20 + end;
            native.DoubleFields["705:m_attachmentDistance@" + end] = 1.5 + end;
        }
        var beam = Beam();
        var state = new ParsingState();
        state.NativeParams[1] = native;
        state.ElemClassIdx[1] = 1;
        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [beam] }, state);
        Assert.Equal((new FramingEndFacts(0, 20, 1.5, null, null), new FramingEndFacts(1, 21, 2.5, null, null)), beam.FramingEnds);
    }

    [Fact]
    public void AReadByTheOwnSchemaKeepsTheAttachmentOfBothEnds()
    {
        static SchemaField Pair(string name, byte type) => new(name, type, 16, 0, 2, null, null, null);
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(1, "FamInstStructuralAttachment", 0, 1,
                    [Pair("m_endOfReferencedElement", 4), Pair("m_levelReferenceId", 4), Pair("m_attachmentDistance", 7)], []),
            ],
        };
        var parameters = new WideNativeParams(schema, captureSceneMetadata: true);
        var stream = new MemoryStream();
        var w = new BinaryWriter(stream);
        w.Write((ushort)1); w.Write(0); w.Write(1); w.Write(20); w.Write(21); w.Write(1.5); w.Write(2.5);
        byte[] block = stream.ToArray();
        var walk = parameters.Walker.Run(block, 0, block.Length, 1);
        Assert.True(walk.Exact, walk.Error);
        var native = parameters.Build(walk, 1)!;
        Assert.Equal(1, native.Fields["705:m_endOfReferencedElement@1"]);
        Assert.Equal(21, native.Fields["705:m_levelReferenceId@1"]);
        Assert.Equal(2.5, native.DoubleFields["705:m_attachmentDistance@1"]);
    }

    [Theory]
    [InlineData("clipped")]
    [InlineData("box")]
    [InlineData("unresolved")]
    [InlineData("untriangulated")]
    public void IncompleteSolidHasNoCutLength(string flaw)
    {
        var beam = CutBeam();
        Assert.Equal(8, ElementBuilder.FramingSolidLength(beam));
        var geometry = beam.Geometry!;
        if (flaw == "clipped") geometry.PlacedSymbolClipped = true;
        if (flaw == "box") geometry.PlacedSymbolBox = true;
        if (flaw == "unresolved") geometry.UnresolvedSymbol = true;
        if (flaw == "untriangulated") geometry.UntriangulatedFaces = 1;
        Assert.Null(ElementBuilder.FramingSolidLength(beam));
    }

    [Fact]
    public void FramingCutLengthIgnoresTheFacesOfAnUntakenNode()
    {
        var beam = CutBeam();
        beam.Geometry!.Faces[0].GeometryNode = 1;
        // An untaken node's face far away is not drawn, so it does not extend the member.
        beam.Geometry.Faces.Add(new GeoFace([0, 0, 0], [0, 0, 1]) { OuterVertices = [[1, 0, 0], [100, 0, 0], [100, 1, 0]], GeometryNode = -1 });
        Assert.Equal(8, ElementBuilder.FramingSolidLength(beam));
    }

    [Fact]
    public void ColumnGetsNoCutLength()
    {
        var column = CutBeam();
        column.CategoryId = (int)BuiltInCategory.OST_StructuralColumns;
        ElementBuilder.ApplyFramingCutLength(new RevitFileInfo { Elements = [column] });
        Assert.Null(column.ParameterById((int)BuiltInParameter.STRUCTURAL_FRAME_CUT_LENGTH));
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_StructuralFraming, false)]
    [InlineData(BuiltInCategory.OST_GenericModel, true)]
    public void ElevationsNeedAFramingMemberAndAProjectBasePoint(BuiltInCategory category, bool basePoint)
    {
        var beam = Beam(new Parameter { Id = (int)BuiltInParameter.STRUCTURAL_ELEVATION_AT_TOP, Value = 2d, StorageType = StorageType.Double });
        beam.CategoryId = (int)category;
        beam.CurveDriverLineZ = (10, 10);
        var point = new Element { Id = 2, CategoryId = (int)BuiltInCategory.OST_ProjectBasePoint, BoundingBox = [0, 0, 0, 0, 0, 0] };
        Assert.DoesNotContain(Properties("2022", beam, basePoint ? point : null), p => p.Name == "Elevation at Top");
    }

    private static Element CutBeam()
    {
        var beam = Beam();
        beam.NativeMasterSymbolId = 5;
        beam.CurveDriverLineDirection = (1, 0, 0);
        beam.FramingCopingDistance = -1;
        beam.Geometry = new GeometryData();
        beam.Geometry.Faces.Add(new GeoFace([0, 0, 0], [0, 0, 1]) { OuterVertices = [[1, 0, 0], [9, 0, 0], [9, 1, 0]] });
        return beam;
    }

    private static Element Low(double? elevation) => new()
    {
        Id = 2, Name = "Low", NativeRootClassName = "Level", CategoryId = (int)BuiltInCategory.OST_Levels,
        Parameters = elevation is { } feet ? [Stored(BuiltInParameter.LEVEL_ELEV, feet)] : [],
    };

    private static Element Beam(params Parameter[] parameters) => new()
    {
        Id = 1, NativeRootClassName = "FamilyInstance", CategoryId = (int)BuiltInCategory.OST_StructuralFraming,
        Parameters = [.. parameters],
    };

    private static Parameter Stored(BuiltInParameter id, object value) => new()
    {
        Id = (int)id, Value = value, FromNativeFields = true,
        StorageType = value is double ? StorageType.Double : StorageType.Integer,
    };

    private static string Text(string release, Element beam, Element? other = null, string? skipped = null, ParsingState? heightState = null) =>
        string.Join(";", Properties(release, beam, other, heightState)
            .Where(property => property.Name != "Export to IFC" && property.Name != skipped)
            .Select(property => property.Name + "=" + property.Value.Text));

    private static List<IOScene.SceneProperty> Properties(string release, Element beam, Element? other, ParsingState? heightState = null,
        int[]? joined = null, bool joinsRead = true)
    {
        var info = new RevitFileInfo
        {
            Elements = other == null ? [beam] : [beam, other], Metadata = new() { RevitVersion = release },
            ConnectedMembers = joinsRead ? joined?.ToHashSet() ?? [] : null,
        };
        if (heightState != null) ElementBuilder.ApplyComputedHeights(info, heightState, sceneOnly: true);
        var document = RvtDocument.FromInfo(info);
        return [.. new SceneParameters(document).Read(beam, isType: false)];
    }
}
