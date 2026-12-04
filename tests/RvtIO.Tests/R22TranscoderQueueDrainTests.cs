using System.Buffers.Binary;
using RvtIO.Parsing;
using Xunit;
using Cls = RvtIO.Tests.SchemaStreamEditorTests.Cls;
using Fld = RvtIO.Tests.SchemaStreamEditorTests.Fld;
using NoRef = RvtIO.Tests.SchemaStreamEditorTests.NoRef;

namespace RvtIO.Tests;

/// <summary>A trailing default field value appended to one queued object must survive the cut
/// of the queued object that follows it: the cut discards only the edits strictly inside
/// its own byte range, never a zero-width insertion exactly at its start.</summary>
public sealed class R22TranscoderQueueDrainTests
{
    private static SchemaDocument Doc(params Cls[] classes) =>
        TfSchemaReader.Parse(SchemaStreamEditorTests.Write([.. classes]).Data);

    // Source: R { a: i32, pv: pointer to V, p: pointer to X }, V { d: i32 }, X { x: i32 }.
    // Target: R { a, pv, p }, V { d, e: i32 (missing in source, written empty) }, no X.
    private static readonly Cls[] SourceModel =
    [
        new("R", new NoRef(), 1, [new Fld("a", 0x04), new Fld("pv", 0x0E, 1), new Fld("p", 0x0E, 1)], []),
        new("V", new NoRef(), 1, [new Fld("d", 0x04)], []),
        new("X", new NoRef(), 1, [new Fld("x", 0x04)], []),
    ];

    private static readonly Cls[] TargetModel =
    [
        new("R", new NoRef(), 1, [new Fld("a", 0x04), new Fld("pv", 0x0E, 1), new Fld("p", 0x0E, 1)], []),
        new("V", new NoRef(), 1, [new Fld("d", 0x04), new Fld("e", 0x04)], []),
    ];

    private static byte[] U32(uint v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); return b; }
    private static byte[] I32(int v) { var b = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(b, v); return b; }

    [Theory]
    [InlineData(2023)]
    [InlineData(2025)]
    public void PropagationRuleForLayerShadowIsRemovedOnlyForRevit2023(int release)
    {
        var rule = new Cls("OneDependencyPropagationFilterData", new NoRef(), 1,
            [new Fld("m_otherData", 0x04), new Fld("m_atomType", 0x03)], []);
        var model = Doc(rule, new Cls("PropagationFilterData", new NoRef(), 1,
            [new Fld("m_data", 0x0E, 0x50, 0, null, new SchemaStreamEditorTests.Back(12)), new Fld("tail", 0x04)], []));
        byte[] compatibleRule = [.. I32(-1), .. BitConverter.GetBytes((ushort)1414)];
        byte[] newerRule = [.. I32(-1), .. BitConverter.GetBytes((ushort)1568)];
        byte[] followingRule = [.. I32(-1140103), .. BitConverter.GetBytes((ushort)4)];
        byte[] input = [13, 0, .. I32(3), .. compatibleRule, .. newerRule, .. followingRule, .. I32(42)];
        byte[] expected = release == 2023
            ? [13, 0, .. I32(2), .. compatibleRule, .. followingRule, .. I32(42)]
            : input;
        var transcoder = new R22Transcoder(model, model, sourceIdWidth: 4, downgradeRelease: release);

        Assert.Equal(expected, transcoder.Payload(input, 0, input.Length, out var failure));
        Assert.Null(failure);
    }

    [Theory]
    [InlineData("", -2)]
    [InlineData("autodesk.spec:custom-1.0.0", -1)]
    [InlineData("autodesk.spec.aec:length-2.0.1", 0)]
    [InlineData("autodesk.spec.aec.structural:stress-1.0.0", 45)]
    [InlineData("autodesk.spec.aec.structural:unmapped-1.0.0", null)]
    public void ExtensibleStorageFieldKeepsItsLegacyUnit(string spec, int? expectedUnit)
    {
        var entryIndex = new Fld("m_entryIndex", 0x04);
        var unit = new Fld("m_unitType", 0x04);
        var source = Doc(
            new Cls("ForgeTypeId", new NoRef(), 1, [new Fld("m_typeId", 0x08)], []),
            new Cls("ESField", new NoRef(), 2,
                [new Fld("m_specTypeId", 0x0E, 0, 0, null, new SchemaStreamEditorTests.Back(12)), entryIndex], []));
        var target = Doc(new Cls("ESField", new NoRef(), 1, [entryIndex, unit], []));
        var transcoder = new R22Transcoder(source, target, sourceIdWidth: 4);
        byte[] payload = [13, 0, .. I32(spec.Length), .. System.Text.Encoding.Unicode.GetBytes(spec), .. I32(7)];
        byte[]? converted = transcoder.Payload(payload, 0, payload.Length, out var failure);

        if (expectedUnit is null)
        {
            Assert.Null(converted);
            Assert.Contains(spec, failure);
            return;
        }

        Assert.Null(failure);
        byte[] expected = [12, 0, .. I32(7), .. I32(expectedUnit.Value)];
        Assert.Equal(expected, converted);
        var legacy = new R22Transcoder(target, target, sourceIdWidth: 4);
        Assert.Equal(expected, legacy.Payload(expected, 0, expected.Length, out _));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(10)]
    public void NumberingFormatKeepsTheMinimumDigitsInTheLegacyLayout(int digits)
    {
        var minimumDigits = new Fld("m_minimumNumberOfDigits", 0x04);
        var numberingParameter = new Fld("m_numberingParameterId", 0x04);
        var source = Doc(
            new Cls("NumberingFormatSettings", new NoRef(), 1,
                [new Fld("m_firstNumberFormattingOption", 0x04), minimumDigits, new Fld("m_increment", 0x04)], []),
            new Cls("NumberingSchema", new NoRef(), 8,
                [new Fld("m_formatSettings", 0x0E, 0, 0, null, new SchemaStreamEditorTests.Back(12)), numberingParameter], []));
        var target = Doc(new Cls("NumberingSchema", new NoRef(), 5, [numberingParameter, minimumDigits], []));
        byte[] payload = [13, 0, .. I32(0), .. I32(digits), .. I32(2), .. I32(-1154616)];
        byte[] expected = [12, 0, .. I32(-1154616), .. I32(digits)];

        var legacy = new R22Transcoder(source, target, sourceIdWidth: 4);
        Assert.Equal(expected, legacy.Payload(payload, 0, payload.Length, out var failure));
        Assert.Null(failure);
        var current = new R22Transcoder(source, source, sourceIdWidth: 4);
        Assert.Equal(payload, current.Payload(payload, 0, payload.Length, out _));
    }

    [Fact]
    public void DowngradeDistinguishesElementsFromSameNamedInlineValues()
    {
        var data = new Fld("value", 0x04);
        var element = new Cls("Element", new NoRef(), 1, [], []);
        var source = Doc(element, new Cls("EnergyAnalysisMaterial", new SchemaStreamEditorTests.Back(12), 2, [data], []));
        var target = Doc(element, new Cls("EnergyAnalysisMaterial", new NoRef(), 1, [data], []));
        var transcoder = new R22Transcoder(source, target, sourceIdWidth: 4);

        Assert.False(transcoder.CanWriteRecord(13, isElement: true));
        Assert.True(transcoder.CanWriteRecord(13, isElement: false));
        Assert.True(transcoder.CanWriteRecord(12, isElement: true));
        Assert.False(transcoder.CanWriteRecord(14, isElement: true));
        byte[] payload = [13, 0, .. I32(7)];
        Assert.Equal(payload, transcoder.Payload(payload, 0, payload.Length, out _));

        var legacy = new R22Transcoder(target, target, sourceIdWidth: 4);
        Assert.False(legacy.CanWriteRecord(13, isElement: true));
    }

    [Fact]
    public void NoPointer_DefaultAppended()
    {
        // No queue at all: R { a } -> R { a, e }. Pins down basic Default insertion.
        var source = Doc(
            new Cls("R", new NoRef(), 1, [new Fld("a", 0x04)], []));
        var target = Doc(
            new Cls("R", new NoRef(), 1, [new Fld("a", 0x04), new Fld("e", 0x04)], []));
        var transcoder = new R22Transcoder(source, target, sourceIdWidth: 4);
        byte[] full = [12, 0, 7, 0, 0, 0];
        byte[]? converted = transcoder.Payload(full, 0, full.Length, out string? failure);
        Assert.True(converted != null, "Payload failed: " + failure);
        Assert.Equal(new byte[] { 12, 0, 7, 0, 0, 0, 0, 0, 0, 0 }, converted);
    }

    [Fact]
    public void AddedElementIdInWideTarget_OccupiesEightBytes()
    {
        var source = Doc(new Cls("Root", new NoRef(), 1, [new Fld("tail", 0x04)], []));
        var target = Doc(
            new Cls("Identifier", new NoRef(), 1, [new Fld("m_id64", 0x0B)], []),
            new Cls("ElementId", new NoRef(), 1, [new Fld("m_id", 0x0E, 0, 0, null, new SchemaStreamEditorTests.Back(12))], []),
            new Cls("Root", new NoRef(), 1,
                [new Fld("id", 0x0E, 0, 0, null, new SchemaStreamEditorTests.Back(13)), new Fld("tail", 0x04)], []));
        var transcoder = new R22Transcoder(source, target, sourceIdWidth: 8);
        byte[] payload = [12, 0, .. I32(7), 0xAA];
        byte[]? converted = transcoder.PayloadWithTail(payload, 0, payload.Length, out string? failure);
        Assert.Null(failure);
        Assert.Equal(new byte[] { 14, 0, 0, 0, 0, 0, 0, 0, 0, 0, 7, 0, 0, 0, 0xAA }, converted);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void MissingMepBaseElementIdUsesTheTargetWidth(int width)
    {
        var field = new Fld("tail", 0x04);
        var source = Doc(new Cls("MEPAnalyticalModelCell", new NoRef(), 1, [field], []));
        var id = width == 8 ? new Fld("m_id64", 0x0B) : new Fld("m_id", 0x04);
        var target = Doc(
            new Cls("Identifier", new NoRef(), 1, [id], []),
            new Cls("ElementId", new NoRef(), 1, [new Fld("m_id", 0x0E, 0, 0, null, new SchemaStreamEditorTests.Back(12))], []),
            new Cls("MEPAnalyticalModelCell", new NoRef(), 1,
                [new Fld("m_baseElementId", 0x0E, 0, 0, null, new SchemaStreamEditorTests.Back(13)), field], []));
        var transcoder = new R22Transcoder(source, target, sourceIdWidth: 8);
        byte[] sourceCell = [12, 0, .. I32(321)];
        byte[] targetCell = [14, 0, .. Enumerable.Repeat((byte)0xFF, width), .. I32(321)];

        Assert.Equal(targetCell, transcoder.PayloadWithTail(sourceCell, 0, sourceCell.Length, out var failure));
        Assert.Null(failure);
    }

    [Fact]
    public void AddedInlineRevisionSettings_HaveValidDefaults()
    {
        var tail = new Fld("tail", 0x04);
        var source = Doc(new Cls("AllProjectRevisions", new NoRef(), 1, [tail], []));
        var target = Doc(
            new Cls("NumericRevisionSettings", new NoRef(), 1,
                [new Fld("m_incrementSize", 0x04), new Fld("m_startNumber", 0x04)], []),
            new Cls("AlphanumericRevisionSettings", new NoRef(), 1, [new Fld("m_sequence", 0x08, 0x50)], []),
            new Cls("AllProjectRevisions", new NoRef(), 1,
                [new Fld("m_numericRevisionSettings", 0x0E, 0, 0, null, new SchemaStreamEditorTests.Back(12)),
                 new Fld("m_alphanumericRevisionSettings", 0x0E, 0, 0, null, new SchemaStreamEditorTests.Back(13)), tail], []));
        var transcoder = new R22Transcoder(source, target, sourceIdWidth: 4);
        byte[] payload = [12, 0, .. I32(7)];
        byte[]? converted = transcoder.PayloadWithTail(payload, 0, payload.Length, out string? failure);
        Assert.Null(failure);
        Assert.NotNull(converted);
        Assert.Equal(new byte[] { 14, 0, 1, 0, 0, 0, 1, 0, 0, 0, 26, 0, 0, 0 }, converted[..14]);
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(converted.AsSpan(14)));
        Assert.Equal((ushort)'A', BinaryPrimitives.ReadUInt16LittleEndian(converted.AsSpan(18)));
        Assert.Equal((ushort)'Z', BinaryPrimitives.ReadUInt16LittleEndian(converted.AsSpan(14 + 25 * 6 + 4)));
        Assert.Equal(I32(7), converted[^4..]);
    }

    [Theory]
    [InlineData("AnalyticalMember", "AnalyticalMemberGStep")]
    [InlineData("AnalyticalPanel", "AnalyticalPanelGStep")]
    public void DowngradeClearsBothGeometryPointersWhenAnalyticalStepIsUnavailable(string elementClass, string stepClass)
    {
        var element = new Cls("Element", new NoRef(), 1,
            [new Fld("m_geomSteps", 0x0E, 1), new Fld("m_pGeomTable", 0x0E, 1), new Fld("m_other", 0x0E, 1)], []);
        var analytical = new Cls(elementClass, new SchemaStreamEditorTests.Back(12), 1, [new Fld("coordinate", 0x04)], []);
        var steps = new Cls("GeomStepList", new NoRef(), 1, [new Fld("step", 0x0E, 1)], []);
        var table = new Cls("GeomTable", new NoRef(), 1, [new Fld("count", 0x04)], []);
        var other = new Cls("Other", new NoRef(), 1, [new Fld("value", 0x04)], []);
        var source = Doc(element, analytical, steps, table, other,
            new Cls(stepClass, new NoRef(), 1, [new Fld("id", 0x04)], []));
        var target = Doc(element, analytical, steps, table, other);
        byte[] payload = [13, 0, .. U32(1), 14, 0, .. U32(2), 15, 0, .. U32(3), 16, 0, .. I32(7),
            .. U32(4), 17, 0, .. I32(9), .. I32(10), .. I32(11)];

        var downgrade = new R22Transcoder(source, target, sourceIdWidth: 4, downgradeRelease: 2026);
        byte[]? converted = downgrade.Payload(payload, 0, payload.Length, out string? failure);
        Assert.Null(failure);
        byte[] expected = [13, 0, .. U32(0), .. U32(0), .. U32(3), 16, 0, .. I32(7), .. I32(10)];
        Assert.Equal(expected, converted);

        var current = new R22Transcoder(source, source, sourceIdWidth: 4, downgradeRelease: 2026);
        Assert.Equal(payload, current.Payload(payload, 0, payload.Length, out _));
    }

    [Fact]
    public void IncompatibleContextualMemberIsOmittedWithoutDroppingLegacyAnalyticalClass()
    {
        var schema = Doc(
            new Cls("AnalyticalMember", new NoRef(), 1, [], []),
            new Cls("AnalyticalModelBeam", new NoRef(), 1, [], []));
        var legacy = new R22Transcoder(schema, schema, sourceIdWidth: 4, downgradeRelease: 2022);
        byte[] contextualMember = [12, 0];
        byte[] legacyBeam = [13, 0];
        Assert.Null(legacy.Payload(contextualMember, 0, contextualMember.Length, out _));
        Assert.Equal(legacyBeam, legacy.Payload(legacyBeam, 0, legacyBeam.Length, out _));

        var current = new R22Transcoder(schema, schema, sourceIdWidth: 4);
        Assert.Equal(contextualMember, current.Payload(contextualMember, 0, contextualMember.Length, out _));
    }

    [Theory]
    [InlineData(2020, 78)]
    [InlineData(2021, 81)]
    [InlineData(2022, 83)]
    [InlineData(2023, 85)]
    public void LegacyUniqueSettingsKeepIndicesAndTrimNewSlots(int release, int slots)
    {
        var schema = Doc(
            new Cls("ElementId", new NoRef(), 1, [new Fld("m_id", 0x04)], []),
            new Cls("UniqueElementsTracking", new NoRef(), 1,
                [new Fld("m_elemIds", 0x0E, 0x50, 0, null, new SchemaStreamEditorTests.Back(12)), new Fld("tail", 0x04)], []));
        var transcoder = new R22Transcoder(schema, schema, sourceIdWidth: 4, downgradeRelease: release);
        transcoder.SetDroppedElementIds(new HashSet<ulong> { 19 });
        byte[] ids = Enumerable.Range(0, slots + 1).SelectMany(i => I32(i == 1 ? 19 : 11)).ToArray();
        byte[] payload = [13, 0, .. I32(slots + 1), .. ids, .. I32(777)];

        byte[]? result = transcoder.Payload(payload, 0, payload.Length, out string? failure);

        Assert.Null(failure);
        Assert.NotNull(result);
        Assert.Equal(slots, BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(2)));
        Assert.Equal(-1, BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(10)));
        Assert.Equal(11, BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(14)));
        Assert.Equal(777, BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(6 + 4 * slots)));
        Assert.Equal(10 + 4 * slots, result.Length);
    }

    [Fact]
    public void PreservesContourLabelVectorsWhenRewritingLegacyLists()
    {
        string[] fields = ["m_textPos", "m_textDir", "m_textDirPerp"];
        var source = Doc(
            new Cls("XYZ", new NoRef(), 1, [new Fld("m_xyz", 7, 0x10, Fixed: 3)], []),
            new Cls("ContourLabelingElemCurveData", new NoRef(), 2, fields
                .Select(name => new Fld(name + "XYZ", 14, 0x50, Target: new SchemaStreamEditorTests.Back(12))).ToArray(), []));
        var target = Doc(new Cls("ContourLabelingElemCurveData", new NoRef(), 1, fields
            .Select(name => new Fld(name, 13, 0x50, Args: [new Fld("", 7, 0x10, Fixed: 3)])).ToArray(), []),
            new Cls("XYZ", new NoRef(), 1, [new Fld("m_xyz", 7, 0x10, Fixed: 3)], []));
        byte[] vectors = [.. I32(1), .. BitConverter.GetBytes(1.25), .. BitConverter.GetBytes(2.5), .. BitConverter.GetBytes(-3.75)];
        byte[] payload = [13, 0, .. vectors, .. vectors, .. vectors];
        var transcoder = new R22Transcoder(source, target, sourceIdWidth: 4);

        byte[]? result = transcoder.Payload(payload, 0, payload.Length, out var failure);

        Assert.Null(failure);
        Assert.Equal(new byte[] { 12, 0 }.Concat(payload.Skip(2)), result);
    }

    [Fact]
    public void MovesDeferredSurfaceContourPolylinesToLegacyInlineArrays()
    {
        var source = Doc(
            new Cls("XYZ", new NoRef(), 1, [new Fld("m_xyz", 7, 0x10, Fixed: 3)], []),
            new Cls("ContourPolylineWrapper", new NoRef(), 2,
                [new Fld("m_arrXYZ", 14, 0x50, Target: new SchemaStreamEditorTests.Back(12))], []),
            new Cls("SurfaceContourData", new NoRef(), 1,
                [new Fld("m_arr", 14, 0x50, Target: new SchemaStreamEditorTests.Back(13))], []),
            new Cls("ContourWrapper", new NoRef(), 2, [new Fld("m_pData", 14, 1), new Fld("m_facets", 4, 0x50)], []),
            new Cls("SiteSurface", new NoRef(), 1,
                [new Fld("contours", 14, 0x50, Target: new SchemaStreamEditorTests.Back(15))], []));
        var target = Doc(
            new Cls("ContourPolylineWrapper", new NoRef(), 1,
                [new Fld("m_arr", 13, 0x50, Args: [new Fld("", 7, 0x10, Fixed: 3)])], []),
            new Cls("ContourWrapper", new NoRef(), 1,
                [new Fld("m_arr", 14, 0x50, Target: new SchemaStreamEditorTests.Back(12)), new Fld("m_facets", 4, 0x50)], []),
            new Cls("SiteSurface", new NoRef(), 1,
                [new Fld("contours", 14, 0x50, Target: new SchemaStreamEditorTests.Back(13))], []));
        byte[] lines = [.. I32(1), .. I32(1), .. BitConverter.GetBytes(1.25), .. BitConverter.GetBytes(2.5), .. BitConverter.GetBytes(-3.75)];
        byte[] payload = [16, 0, .. I32(2), .. I32(0), .. I32(0), .. U32(3), 14, 0, .. I32(1), .. I32(19), .. lines];
        var transcoder = new R22Transcoder(source, target, sourceIdWidth: 4);

        byte[]? result = transcoder.Payload(payload, 0, payload.Length, out var failure);

        Assert.Null(failure);
        byte[] expected = [14, 0, .. I32(2), .. I32(0), .. I32(0), .. lines, .. I32(1), .. I32(19)];
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("BoundaryConditions", 2022, true)]
    [InlineData("AreaLoad", 2022, true)]
    [InlineData("AreaLoad", 2021, false)]
    [InlineData("LineLoad", 2021, true)]
    [InlineData("PointLoad", 2023, false)]
    public void LegacyAnalyticalLoadIsOmittedOnlyWhenItsHostWasOmitted(string name, int release, bool omit)
    {
        var schema = Doc(
            new Cls("ElementId", new NoRef(), 1, [new Fld("m_id", 0x04)], []),
            new Cls("ElemPick", new NoRef(), 1,
                [new Fld("m_elemId", 0x0E, 0, 0, null, new SchemaStreamEditorTests.Back(12))], []),
            new Cls("LoadBCBase", new NoRef(), 1,
                [new Fld("pick", 0x0E, 0, 0, null, new SchemaStreamEditorTests.Back(13))], []),
            new Cls(name, new SchemaStreamEditorTests.Back(14), 1, [], []));
        var transcoder = new R22Transcoder(schema, schema, sourceIdWidth: 4, downgradeRelease: release);
        transcoder.SetDroppedElementIds(new HashSet<ulong> { 19 });
        byte[] dangling = [15, 0, .. I32(19)];
        byte[] kept = [15, 0, .. I32(11)];
        byte[] unhosted = [15, 0, .. I32(-1)];

        var rewritten = transcoder.Payload(dangling, 0, dangling.Length, out var failure);
        if (omit)
        {
            Assert.Null(rewritten);
            Assert.Contains("no host in the target", failure);
        }
        else Assert.Equal(unhosted, rewritten);
        Assert.Equal(kept, transcoder.Payload(kept, 0, kept.Length, out _));
        Assert.Equal(unhosted, transcoder.Payload(unhosted, 0, unhosted.Length, out _));
    }

    [Theory]
    [InlineData("NOBLE_SecondaryDataStorage", "m_data")]
    [InlineData("NobleDocWarnings", "m_nobleWarningsMap")]
    public void DroppedMapKeyRemovesItsQueuedValueAndKeepsOtherItems(string owner, string map)
    {
        var schema = Doc(
            new Cls("ElementId", new NoRef(), 1, [new Fld("m_id", 0x04)], []),
            new Cls("MapEntry", new NoRef(), 1,
                [new Fld("key", 0x0E, 0, 0, null, new SchemaStreamEditorTests.Back(12)), new Fld("value", 0x0E, 1)], []),
            new Cls("Value", new NoRef(), 1, [new Fld("data", 0x04)], []),
            new Cls(owner, new NoRef(), 1,
                [new Fld(map, 0x0E, 0x50, 0, null, new SchemaStreamEditorTests.Back(13)), new Fld("tail", 0x04)], []));
        var transcoder = new R22Transcoder(schema, schema, sourceIdWidth: 4);
        transcoder.SetDroppedElementIds(new HashSet<ulong> { 19 });
        byte[] payload = [15, 0, .. I32(2), .. I32(19), .. U32(uint.MaxValue), 14, 0,
            .. I32(20), .. U32(uint.MaxValue), 14, 0, .. I32(5), .. I32(100), .. I32(200)];
        byte[] expected = [15, 0, .. I32(1), .. I32(20), .. U32(uint.MaxValue), 14, 0, .. I32(5), .. I32(200)];

        Assert.Equal(expected, transcoder.PayloadWithTail(payload, 0, payload.Length, out var failure));
        Assert.Null(failure);
    }

    [Fact]
    public void WideDowngradeClearsReferencesToOmittedElements()
    {
        var schema = Doc(
            new Cls("Identifier", new NoRef(), 1, [new Fld("m_id64", 0x0B)], []),
            new Cls("ElementId", new NoRef(), 1,
                [new Fld("m_id", 0x0E, 0, 0, null, new SchemaStreamEditorTests.Back(12))], []),
            new Cls("Root", new NoRef(), 1,
                [new Fld("setting", 0x0E, 0, 0, null, new SchemaStreamEditorTests.Back(13)),
                 new Fld("dependencies", 0x0E, 0x50, 0, null, new SchemaStreamEditorTests.Back(13))], []));
        const long omitted = (long)uint.MaxValue + 49;
        const long retained = omitted + 1;
        var transcoder = new R22Transcoder(schema, schema, sourceIdWidth: 8, downgradeRelease: 2025);
        transcoder.SetDroppedElementIds(new HashSet<ulong> { (ulong)omitted });
        byte[] payload = [14, 0, .. BitConverter.GetBytes(omitted), .. I32(2),
            .. BitConverter.GetBytes(omitted), .. BitConverter.GetBytes(retained)];
        byte[] expected = [14, 0, .. BitConverter.GetBytes(-1L), .. I32(1), .. BitConverter.GetBytes(retained)];
        Assert.Equal(expected, transcoder.Payload(payload, 0, payload.Length, out var failure));
        Assert.Null(failure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BrowserOrganizationMapKeepsItsLegacySelections(bool omitSheets)
    {
        var identifier = new Cls("Identifier", new NoRef(), 1, [new Fld("m_id64", 0x0B)], []);
        var elementId = new Cls("ElementId", new NoRef(), 1,
            [new Fld("m_id", 0x0E, 0, 0, null, new SchemaStreamEditorTests.Back(12))], []);
        var item = new Cls("std::pair< int, ElementId >", new NoRef(), 0,
            [new Fld("first", 0x04), new Fld("second", 0x0E, 0, 0, null, new SchemaStreamEditorTests.Back(13))], []);
        var tail = new Fld("m_lastUsedId", 0x04);
        var source = Doc(identifier, elementId, item,
            new Cls("BrowserOrganizationTracking", new NoRef(), 6,
                [tail, new Fld("m_currentBrOrgTypeToBrOrgMap", 0x0E, 0x50, 0, null, new SchemaStreamEditorTests.Back(14))], []));
        var target = Doc(identifier, elementId, item,
            new Cls("BrowserOrganizationTracking", new NoRef(), 5,
                [new Fld("m_currentBrOrgSchedules", 0x0E, 0, 0, null, new SchemaStreamEditorTests.Back(13)),
                 new Fld("m_currentBrOrgSheets", 0x0E, 0, 0, null, new SchemaStreamEditorTests.Back(13)),
                 new Fld("m_currentBrOrgViews", 0x0E, 0, 0, null, new SchemaStreamEditorTests.Back(13)), tail], []));
        var transcoder = new R22Transcoder(source, target, sourceIdWidth: 8);
        if (omitSheets) transcoder.SetDroppedElementIds(new HashSet<ulong> { 200 });
        byte[] payload = [15, 0, .. I32(777), .. I32(4), .. I32(0), .. BitConverter.GetBytes(100L),
            .. I32(4), .. BitConverter.GetBytes(400L), .. I32(3), .. BitConverter.GetBytes(300L),
            .. I32(1), .. BitConverter.GetBytes(200L)];
        byte[] expected = [15, 0, .. BitConverter.GetBytes(300L), .. BitConverter.GetBytes(omitSheets ? -1L : 200L),
            .. BitConverter.GetBytes(100L), .. I32(777)];
        Assert.Equal(expected, transcoder.Payload(payload, 0, payload.Length, out var failure));
        Assert.Null(failure);
    }

    [Theory]
    [InlineData(2021)]
    [InlineData(2020)]
    public void LegacyRebarSystemRekeysSurvivingArchiveObjectsAndTheirReferences(int release)
    {
        var curve = new Cls("GLine", new NoRef(), 1, [new Fld("m_coord", 0x04)], []);
        var root = new Cls("RebarSystem", new SchemaStreamEditorTests.Back(13), 1,
            [new Fld("m_curveRef", 0x0E, 3), new Fld("m_documentRef", 0x0E, 3), new Fld("m_curve", 0x0E, 1)], []);
        var source = Doc(curve, new Cls("RebarSystemLayer", new NoRef(), 1, [new Fld("m_uncutCurves", 0x0E, 1)], []), root);
        var target = Doc(curve, new Cls("RebarSystemLayer", new NoRef(), 1, [], []), root);
        var transcoder = new R22Transcoder(source, target, sourceIdWidth: 4, downgradeRelease: release);
        byte[] payload = [14, 0, .. U32(3), 12, 0, .. U32(4), .. U32(1), .. U32(4), 12, 0, .. I32(100), .. I32(200)];
        byte[] expected = [14, 0, .. U32(3), .. U32(1), .. U32(3), 12, 0, .. I32(200)];

        Assert.Equal(expected, transcoder.Payload(payload, 0, payload.Length, out var failure));
        Assert.Null(failure);

        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(8), 3);
        Assert.Null(transcoder.Payload(payload, 0, payload.Length, out failure));
        Assert.Contains("unresolved archive key 3", failure);
    }

    [Fact]
    public void LegacyRebarSystemWritesVolumeInItsGeometryStep()
    {
        var field = new Fld("m_totalVolume", 0x07);
        var step = new Fld("step", 0x0E, 1);
        var source = Doc(
            new Cls("RebarSystemBase", new NoRef(), 2, [step, field], []),
            new Cls("RebarSystemGStep", new NoRef(), 2, [], []));
        var target = Doc(
            new Cls("RebarSystemBase", new NoRef(), 1, [step], []),
            new Cls("RebarSystemGStep", new NoRef(), 1, [field], []));
        var transcoder = new R22Transcoder(source, target, sourceIdWidth: 4, downgradeRelease: 2021);
        byte[] volume = BitConverter.GetBytes(0.1875);
        byte[] payload = [12, 0, .. U32(1), 13, 0, .. volume];

        byte[]? converted = transcoder.Payload(payload, 0, payload.Length, out string? failure);

        Assert.Null(failure);
        Assert.Equal(payload, converted);
        var walk = new WideBlockWalker(target, (d, f) => d.Name + "." + f.Name, [])
            .Run(converted!, 0, converted!.Length, 12);
        Assert.True(walk.Exact, walk.Error);
        Assert.Equal(0.1875, Assert.Single(walk.Captures, c => c.Key == "RebarSystemGStep.m_totalVolume").Real);
    }

    [Fact]
    public void LegacyRebarBarTypeKeepsModelDiameter()
    {
        var source = Doc(new Cls("RebarBarType", new NoRef(), 2,
            [new Fld("m_barModelDiameter", 0x07), new Fld("m_barNominalDiameter", 0x07)], []));
        var target = Doc(new Cls("RebarBarType", new NoRef(), 1, [new Fld("m_barDiameter", 0x07)], []));
        byte[] model = BitConverter.GetBytes(0.075);
        byte[] payload = [12, 0, .. model, .. BitConverter.GetBytes(0.0625)];

        var downgrade = new R22Transcoder(source, target, sourceIdWidth: 4, downgradeRelease: 2026);
        byte[]? converted = downgrade.Payload(payload, 0, payload.Length, out string? failure);
        Assert.Null(failure);
        byte[] expected = [12, 0, .. model];
        Assert.Equal(expected, converted);

        var current = new R22Transcoder(source, source, sourceIdWidth: 4, downgradeRelease: 2026);
        Assert.Equal(payload, current.Payload(payload, 0, payload.Length, out _));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public void LegacyRebarKeepsInclusionOfFirstAndLastBars(byte first, byte last)
    {
        var count = new Fld("m_numberOfBarPositions", 0x04);
        var source = Doc(new Cls("RebarInstBase", new NoRef(), 2,
            [new Fld("m_includedBars", 0x01, 0x50), count], []));
        var target = Doc(new Cls("RebarInstBase", new NoRef(), 1,
            [count, new Fld("m_includeFirstBar", 0x01), new Fld("m_includeLastBar", 0x01)], []));
        var transcoder = new R22Transcoder(source, target, sourceIdWidth: 4);
        byte[] payload = [12, 0, .. U32(3), first, 1, last, .. I32(3)];

        byte[]? converted = transcoder.Payload(payload, 0, payload.Length, out string? failure);
        Assert.Null(failure);
        byte[] expected = [12, 0, .. I32(3), first, last];
        Assert.Equal(expected, converted);
    }

    [Fact]
    public void DroppedQueuedObjectAlone_Transcodes()
    {
        // R { a, p->X }, X missing in target: p nulled, X payload cut, no defaults involved.
        var source = Doc(
            new Cls("R", new NoRef(), 1, [new Fld("a", 0x04), new Fld("p", 0x0E, 1)], []),
            new Cls("X", new NoRef(), 1, [new Fld("x", 0x04)], []));
        var target = Doc(
            new Cls("R", new NoRef(), 1, [new Fld("a", 0x04), new Fld("p", 0x0E, 1)], []));
        var transcoder = new R22Transcoder(source, target, sourceIdWidth: 4);
        var root = new byte[2 + 4 + 4 + 2];
        BinaryPrimitives.WriteUInt16LittleEndian(root.AsSpan(0, 2), 12);
        BinaryPrimitives.WriteInt32LittleEndian(root.AsSpan(2, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(root.AsSpan(6, 4), 45);
        BinaryPrimitives.WriteUInt16LittleEndian(root.AsSpan(10, 2), 13);
        byte[] full = [.. root, .. I32(3)];
        byte[]? converted = transcoder.Payload(full, 0, full.Length, out string? failure);
        Assert.True(converted != null, "Payload failed: " + failure);
        var expected = new MemoryStream();
        void Tag(int id) { var t = new byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(t, (ushort)id); expected.Write(t); }
        Tag(12); expected.Write(I32(1)); expected.Write(new byte[4]);
        Assert.Equal(expected.ToArray(), converted);
    }

    [Fact]
    public void PointerQueueAlone_Transcodes()
    {
        // Sanity: R { a, pv->V }, V { d } round-trips with tag remap and no edits.
        var source = Doc(
            new("R", new NoRef(), 1, [new Fld("a", 0x04), new Fld("pv", 0x0E, 1)], []),
            new("V", new NoRef(), 1, [new Fld("d", 0x04)], []));
        var target = Doc(
            new("R", new NoRef(), 1, [new Fld("a", 0x04), new Fld("pv", 0x0E, 1)], []),
            new("V", new NoRef(), 1, [new Fld("d", 0x04)], []));
        var transcoder = new R22Transcoder(source, target, sourceIdWidth: 4);
        var root = new byte[2 + 4 + 4 + 2];
        BinaryPrimitives.WriteUInt16LittleEndian(root.AsSpan(0, 2), 12);
        BinaryPrimitives.WriteInt32LittleEndian(root.AsSpan(2, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(root.AsSpan(6, 4), 44);
        BinaryPrimitives.WriteUInt16LittleEndian(root.AsSpan(10, 2), 13);
        byte[] full = [.. root, .. I32(2)];
        byte[]? converted = transcoder.Payload(full, 0, full.Length, out string? failure);
        Assert.True(converted != null, "Payload failed: " + failure);
        Assert.Equal(2 + 4 + 4 + 2 + 4, converted.Length);
    }

    [Fact]
    public void TruncatedInputsFailAndFullObjectTranscodes()
    {
        var source = Doc(SourceModel);
        var target = Doc(TargetModel);
        var transcoder = new R22Transcoder(source, target, sourceIdWidth: 4);
        var root = new byte[2 + 4 + 4 + 2 + 4 + 2];
        BinaryPrimitives.WriteUInt16LittleEndian(root.AsSpan(0, 2), 12);
        BinaryPrimitives.WriteInt32LittleEndian(root.AsSpan(2, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(root.AsSpan(6, 4), 44);
        BinaryPrimitives.WriteUInt16LittleEndian(root.AsSpan(10, 2), 13);
        BinaryPrimitives.WriteUInt32LittleEndian(root.AsSpan(12, 4), 45);
        BinaryPrimitives.WriteUInt16LittleEndian(root.AsSpan(16, 2), 14);
        var queuedV = I32(2);
        var queuedX = I32(3);
        byte[] full = [.. root, .. queuedV, .. queuedX];
        // Prefixes end inside the object: the walk stops, either short of the end or past it.
        foreach (int size in new[] { 6, 10, 12, 16, 18, 22 })
            Assert.Null(transcoder.Payload(full, 0, size, out _));
        // The whole object transcodes: dropped pointer nulled, queued V kept with its default tail, X cut.
        byte[]? converted = transcoder.Payload(full, 0, full.Length, out string? failure);
        Assert.True(converted != null, "Payload failed: " + failure);
        Assert.Equal(24, converted.Length);
    }

    [Fact]
    public void LeadingDefaultStaysWithTheQueuedObjectThatDeclaresIt()
    {
        var root = new Cls("R", new NoRef(), 1, [new Fld("first", 0x0E, 1), new Fld("second", 0x0E, 1)], []);
        var value = new Cls("V", new NoRef(), 1, [new Fld("value", 0x04)], []);
        var source = Doc(root, value);
        var target = Doc(root, value with { Fields = [new Fld("before", 0x04), new Fld("value", 0x04)] });
        byte[] header = [12, 0, .. U32(44), 13, 0, .. U32(45), 13, 0];
        byte[] input = [.. header, .. I32(4), .. I32(8)];

        var converted = new R22Transcoder(source, target, sourceIdWidth: 4).Payload(input, 0, input.Length, out var failure);

        Assert.Null(failure);
        byte[] expected = [.. header, .. I32(0), .. I32(4), .. I32(0), .. I32(8)];
        Assert.Equal(expected, converted);
    }

    [Theory]
    [InlineData(1, 31, true)]
    [InlineData(2, 31, false)]
    [InlineData(1, 30, false)]
    public void LegacyDailyScheduleRequiresTheWholeCalendarYear(int firstDay, int lastDay, bool supported)
    {
        var start = new DateTimeOffset(2024, 1, firstDay, 12, 0, 0, TimeSpan.Zero);
        var end = new DateTimeOffset(2024, 12, lastDay, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal(supported, LegacyEnergySchedules.IsCalendarYear(start.ToUnixTimeSeconds(), end.ToUnixTimeSeconds()));
    }

    [Fact]
    public void TrailingDefaultSurvivesTheCutOfTheNextQueuedObject()
    {
        var source = Doc(SourceModel);
        var target = Doc(TargetModel);
        // Class ids: source R=12 V=13 X=14, target R=12 V=13.
        var transcoder = new R22Transcoder(source, target, sourceIdWidth: 4);

        // Root R: a=1, pv=(handle 44)->V, p=(handle 45)->X; queued V { d=2 }, queued X { x=3 }.
        // Root inline bytes: tag R, a, pv-handle, pv-tag, p-handle, p-tag; queued payloads carry no leading tag.
        var root = new byte[2 + 4 + 4 + 2 + 4 + 2];
        BinaryPrimitives.WriteUInt16LittleEndian(root.AsSpan(0, 2), 12);
        BinaryPrimitives.WriteInt32LittleEndian(root.AsSpan(2, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(root.AsSpan(6, 4), 44);
        BinaryPrimitives.WriteUInt16LittleEndian(root.AsSpan(10, 2), 13);
        BinaryPrimitives.WriteUInt32LittleEndian(root.AsSpan(12, 4), 45);
        BinaryPrimitives.WriteUInt16LittleEndian(root.AsSpan(16, 2), 14);
        var queuedV = I32(2);
        var queuedX = I32(3);
        byte[] full = [.. root, .. queuedV, .. queuedX];

        // Payload() takes one object: feed the root object alone is not how the queue works,
        // so instead build a single object whose queued V is followed by a dropped X.
        // Root2 { a, pv->V } with V { d } + X dropped right after V:
        // use the same R: pv->V known (queued), p->X dropped (queued right after V's payload).
        byte[]? converted = transcoder.Payload(full, 0, full.Length, out string? failure);
        Assert.True(converted != null, "Payload failed: " + failure);

        // Expected: tag R'(12), a=1, pv-handle 44, pv-tag V'(13), p-handle 0 (nulled),
        // V payload d=2 plus the default e=0; the X payload is cut out.
        var expected = new MemoryStream();
        void Tag(int id) { var t = new byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(t, (ushort)id); expected.Write(t); }
        Tag(12); expected.Write(I32(1)); expected.Write(U32(44)); Tag(13); expected.Write(U32(0));
        expected.Write(I32(2)); expected.Write(I32(0));
        Assert.Equal(expected.ToArray(), converted);

        // And the result walks to its last byte under the target schema.
        var walker = new WideBlockWalker(target, (d, f) => d.Name + "." + f.Name, []);
        var walk = walker.Run(converted, 0, converted.Length, 12);
        Assert.True(walk.Exact, walk.Error + " @ " + walk.StopField);
    }
}
