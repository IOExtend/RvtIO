using RvtIO.BuiltIns;
using RvtIO.Internal;
using System.Text;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary>
/// The readings <see cref="WideNativeParams"/> takes from the walk of a block with 64-bit ids (Level elevation, project phase order, room
/// phase, system discriminator, the stored demolished phase, the room calculation point) and the capture of a whole counted array (<see cref="WideBlockWalker.AllItemsKeyPrefix"/>),
/// on hand-made blocks of a schema that has the class and field names of the Revit 2025 files; then the phase pass that consumes them.
/// </summary>
public class WideNativeParamsTests
{
    private const int IdentifierId = 1, ElementIdId = 2, PlaneId = 3, LevelId = 4, PhasesId = 5, RoomId = 6, RootId = 7, SubRootId = 8, HolderId = 9,
        NamedParamId = 10, FamilyParamsId = 11, InlineParamsId = 12, QueuedParamsId = 13, XyzId = 14, CalculationPointId = 15, RegenHolderId = 16,
        PlainPointId = 17, PlanePointId = 18, BaseRailingAttrId = 19, StairsRailingAttrId = 20, OtherAttrId = 21,
        SymbolId = 23, MullionTypeId = 24, SweepTypeId = 25, PanelTypeId = 26,
        SpacingInstanceId = 27, WallGridDriverId = 28, OtherGridDriverId = 29, SpacingRuleId = 30, DrivenId = 31, ArcWallGridDriverId = 32,
        RectMullionProfileId = 33, CornerMullionProfileId = 34, BaseRailingSymId = 35, MullionRefId = 36, LineId = 37,
        FamilySymbolId = 38, CurveId = 39, MullionTrimId = 40;

    private static SchemaField Field(string name, byte type, byte mods = 0, int? reference = null, int? fixedCount = null) =>
        new(name, type, mods, 0, fixedCount, reference, null, null);

    private static SchemaDocument Schema(int xyzSize = 3, bool spacingOrigin = true, bool spacingRuleFields = true) => new()
    {
        Classes =
        [
            new(IdentifierId, "Identifier", 0, 2, [Field("m_id64", 11)], []),
            new(ElementIdId, "ElementId", 0, 1, [Field("m_id", 14, 0, IdentifierId)], []),
            new(PlaneId, "Plane", 0, 1, [Field("m_origin", 7, 16, null, 3)], []),
            new(LevelId, "Level", 0, 1, [Field("m_plane", 14, 0, PlaneId)], []),
            new(PhasesId, "AllProjectPhases", 0, 1, [Field("m_phaseIds", 14, 80, ElementIdId)], []),
            new(RoomId, "RoomElem", 0, 1, [Field("m_phaseId", 14, 0, ElementIdId)], []),
            new(RootId, "SystemRoot", 0, 1, [Field("m_footingType", 4)], []),
            new(SubRootId, "SystemSubRoot", RootId, 1, [Field("m_constructionMethod", 4)], []),
            new(HolderId, "Holder", 0, 1, [Field("m_createdPhaseId", 14, 0, ElementIdId), Field("m_demolishedPhaseId", 14, 0, ElementIdId)], []),
            new(NamedParamId, "NamedParam", 0, 1, [Field("m_value", 7), Field("m_paramId", 14, 0, ElementIdId)], []),
            new(FamilyParamsId, "FamilyParams", 0, 1, [Field("m_params", 14, 80, NamedParamId)], []),
            new(InlineParamsId, "InlineParams", 0, 1, [Field("m_subInstParams", 14, 0, FamilyParamsId)], []),
            new(QueuedParamsId, "QueuedParams", 0, 1, [Field("m_pParams", 14, 2)], []),
            new(XyzId, "XYZ", 0, 1, [Field("m_xyz", 7, 16, null, xyzSize)], []),
            new(CalculationPointId, "SpatialElementCalculationPointRegenData", 0, 1, [Field("m_position", 14, 0, XyzId)], []),
            new(RegenHolderId, "RegenHolder", 0, 1, [Field("m_arrFamSymRegenData", 14, 81)], []),
            new(PlainPointId, "PlainPoint", 0, 1, [Field("m_position", 14, 0, XyzId)], []),
            new(PlanePointId, "PlanePoint", 0, 1, [Field("m_position", 14, 0, PlaneId)], []),
            new(BaseRailingAttrId, "BaseRailingAttr", 0, 6,
                [Field("m_baseRailingAttrVersion", 4), Field("m_topRailHeight", 7), Field("m_topRailTypeId", 14, 0, ElementIdId),
                    Field("m_primaryHandRailTypeId", 14, 0, ElementIdId), Field("m_secondaryHandRailTypeId", 14, 0, ElementIdId)], []),
            new(StairsRailingAttrId, "StairsRailingAttr", BaseRailingAttrId, 1, [], []),
            new(BaseRailingSymId, "BaseRailingSym", 0, 1, [Field("m_approxLength", 7), Field("m_baseRailingId", 14, 0, ElementIdId)], []),
            new(OtherAttrId, "OtherAttr", 0, 1, [Field("m_topRailHeight", 7)], []),
            new(SymbolId, "Symbol", 0, 1, [Field("m_renderStyleId", 14, 0, ElementIdId)], []),
            new(RectMullionProfileId, "SysRectMullionProfile", 0, 1, [], []),
            new(CornerMullionProfileId, "SysLMullionProfile", 0, 1, [], []),
            new(MullionRefId, "MullionSymFamRef", 0, 1,
                [Field("m_pCurve", 14, 1), Field("m_trimEnd0", 14, 1), Field("m_trimEnd1", 14, 1)], []),
            new(MullionTrimId, "MullionTrimNeighbor", 0, 1, [], []),
            new(CurveId, "GCurve", 0, 1, [Field("m_endParams", 7, 16, fixedCount: 2)], []),
            new(LineId, "GLine", CurveId, 1, [Field("m_dirVec", 7, 16, fixedCount: 3)], []),
            new(FamilySymbolId, "FamilySymbol", SymbolId, 1, [Field("m_refs", 14, 81)], []),
            new(MullionTypeId, "SysMullionFamSym", FamilySymbolId, 1,
                [Field("m_sysProfile", 14, 1), Field("m_profileId", 14, 0, ElementIdId), Field("m_position", 1)], []),
            new(SweepTypeId, "CorniceAttr", SymbolId, 1, [], []),
            new(PanelTypeId, "SysPanelFamSym", SymbolId, 1, [], []),
            new(SpacingInstanceId, "SpacingRuleInst", 0, 1,
                [Field("m_fixedNum", 4), Field("m_justify", 4), Field("m_angle", 7), .. (spacingOrigin ? new[] { Field("m_origin", 7) } : [])], []),
            new(WallGridDriverId, "WallCGDriver", 0, 1, [Field("m_vertical", 14, 0, SpacingInstanceId), Field("m_horizontal", 14, 0, SpacingInstanceId)], []),
            new(ArcWallGridDriverId, "ArcWallCGDriver", WallGridDriverId, 1, [], []),
            new(OtherGridDriverId, "OtherCGDriver", 0, 1, [Field("m_vertical", 14, 0, SpacingInstanceId), Field("m_horizontal", 14, 0, SpacingInstanceId)], []),
            new(SpacingRuleId, "SpacingRule", 0, 1,
                spacingRuleFields ? [Field("m_layoutType", 4), Field("m_adjustBorder", 4), Field("m_spacing", 7)] : [], []),
            new(DrivenId, "Driven", 0, 1, [Field("m_pDriver", 14, 2)], []),
        ],
    };

    private static readonly WideNativeParams Params = new(Schema());

    [Fact]
    public void Build_ReusesTheDeclaredNameOnlyWhenTheBareKeyMatches()
    {
        string field = new string("m_id".ToCharArray());
        var walk = new WideBlockWalker.Walk { RootRead = true };
        walk.Captures.Add(new("0:m_id", WideBlockWalker.CaptureKind.Integer, 11, 0, null, true, -1, "Element", field));
        walk.Captures.Add(new("scene:m_assocLevelId", WideBlockWalker.CaptureKind.Integer, 22, 0, null, true, -1, "Element", field));
        walk.Captures.Add(new("m_masterSymbolId", WideBlockWalker.CaptureKind.Integer, 33, 0, null, true, -1, "Element", field));

        var fields = Params.Build(walk)!.Fields;
        Assert.Same(field, fields.Keys.First());
        Assert.Equal(11, fields["m_id"]);
        Assert.Equal(22, fields["m_assocLevelId"]);
        Assert.Equal(33, fields["m_masterSymbolId"]);
    }

    [Fact]
    public void Build_PreservesArraySuffixesForKeyedAndBareFields()
    {
        var walk = new WideBlockWalker.Walk { RootRead = true };
        walk.Captures.Add(new("0:m_id#@2", WideBlockWalker.CaptureKind.Integer, 12, 0, null, true, -1, "Element", "m_id"));
        walk.Captures.Add(new("0:m_id@3#", WideBlockWalker.CaptureKind.Real, 0, 3.25, null, true, -1, "Element", "m_id"));
        walk.Captures.Add(new("0:m_id@4", WideBlockWalker.CaptureKind.Text, 0, 0, "item", true, -1, "Element", "m_id"));
        string key = WideNativeParams.GroupTypeKey + "@5#";
        walk.Captures.Add(new(key, WideBlockWalker.CaptureKind.Text, 0, 0, "group", true, -1, "ParamDef", "m_groupTypeId"));

        var parameters = Params.Build(walk)!;
        Assert.Equal(12, parameters.Fields["m_id#@2"]);
        Assert.Equal(3.25, parameters.DoubleFields["m_id@3#"]);
        Assert.Equal("item", parameters.StringFields["m_id@4"]);
        Assert.Equal("group", parameters.StringFields[key]);
        Assert.False(parameters.Fields.ContainsKey("m_id"));
        Assert.False(parameters.StringFields.ContainsKey(WideNativeParams.GroupTypeKey));
    }

    [Fact]
    public void Build_RespectsNestedFieldsCountsAndPointerClassRules()
    {
        var walk = new WideBlockWalker.Walk { RootRead = true };
        walk.Captures.Add(new("0:m_docAccess", WideBlockWalker.CaptureKind.Integer, 100, 0, null, false, 0, "Element", "m_docAccess"));
        walk.Captures.Add(new("0:m_id", WideBlockWalker.CaptureKind.Integer, 200, 0, null, false, 0, "Element", "m_id"));
        walk.Captures.Add(new("0:m_famId", WideBlockWalker.CaptureKind.PointerClass, -1, 0, null, true, -1, "Element", "m_famId"));
        string key = WideNativeParams.ViewerViewKey;
        walk.Captures.Add(new(key, WideBlockWalker.CaptureKind.Integer, 300, 0, null, false, 0, "Viewer", "m_dbViewId"));
        walk.Captures.Add(new(key + "#", WideBlockWalker.CaptureKind.Integer, 400, 0, null, false, 0, "Viewer", "m_dbViewId"));

        var fields = Params.Build(walk)!.Fields;
        Assert.Equal(100, fields["m_docAccess"]);
        Assert.Equal(300, fields[key]);
        Assert.False(fields.ContainsKey("m_id"));
        Assert.False(fields.ContainsKey("m_famId"));
        Assert.False(fields.ContainsKey(key + "#"));
    }

    [Theory]
    [InlineData("Symbol", "Symbol")]
    [InlineData("", "Family")]
    [InlineData("SecretInternalStyle", "Family")]
    public void OwnName_PrefersTheHighestRankedFieldAndOnlyItsFirstText(string symbol, string expected)
    {
        var walk = new WideBlockWalker.Walk();
        void Name(string declaring, string text) => walk.Captures.Add(new("name", WideBlockWalker.CaptureKind.Text,
            0, 0, text, false, 0, declaring, "m_name"));
        Name("Material", "Material");
        Name("SymbolInfo", symbol);
        Name("SymbolInfo", "Second symbol");
        Name("FamilyBase", "Family");
        Assert.Equal(expected, Params.OwnName(walk, RootId));
    }

    [Fact]
    public void OwnName_UsesAParameterCaptionOnlyForAParameterElement()
    {
        var schema = Schema();
        schema.Classes.Add(new(22, "ParamElem", 0, 1, [], []));
        var reader = new WideNativeParams(schema);
        var walk = new WideBlockWalker.Walk();
        walk.Captures.Add(new("caption", WideBlockWalker.CaptureKind.Text, 0, 0, "Caption", false, 0, "ParamDef", "m_caption"));
        Assert.Null(reader.OwnName(walk, RootId));
        Assert.Equal("Caption", reader.OwnName(walk, 22));
    }

    [Fact]
    public void SceneLevelNameComesFromTheRootDatumText()
    {
        var reader = new WideNativeParams(Schema(), captureSceneMetadata: true);
        var walk = new WideBlockWalker.Walk { RootRead = true };
        walk.Captures.Add(new("0:m_text", WideBlockWalker.CaptureKind.Text, 0, 0, "Nested", false, 0, "DatumPlane", "m_text"));

        Assert.DoesNotContain("m_text", reader.Build(walk, LevelId)!.StringFields.Keys);
        walk.Captures.Add(new("0:m_text", WideBlockWalker.CaptureKind.Text, 0, 0, "Ground", true, -1, "DatumPlane", "m_text"));

        var level = reader.Build(walk, LevelId)!;
        Assert.Equal("Ground", level.StringFields["m_text"]);
        Assert.Equal(1, level.Fields["__isLevel"]);
        Assert.DoesNotContain("m_text", reader.Build(walk, RootId)!.StringFields.Keys);
    }

    private static byte[] Block(int classId, Action<BinaryWriter> body)
    {
        var stream = new MemoryStream();
        var w = new BinaryWriter(stream, Encoding.Unicode);
        w.Write((ushort)classId);
        body(w);
        return stream.ToArray();
    }

    private static WideBlockWalker.Walk Walk(int classId, Action<BinaryWriter> body) => Walk(Params, classId, body);

    private static WideBlockWalker.Walk Walk(WideNativeParams parameters, int classId, Action<BinaryWriter> body)
    {
        var block = Block(classId, body);
        var walk = parameters.Walker.Run(block, 0, block.Length, classId);
        Assert.True(walk.Exact, walk.Error);
        return walk;
    }

    [Fact]
    public void LevelElevation_IsTheZOfThePlaneOrigin_AndOnlyOfALevel()
    {
        var walk = Walk(LevelId, w => { w.Write(1.5); w.Write(2.5); w.Write(10.25); });
        Assert.Equal(10.25, Params.LevelElevation(walk, LevelId));
        Assert.Null(Params.LevelElevation(walk, RoomId));
    }

    [Fact]
    public void LevelElevation_IsNullForANonFiniteZ()
    {
        var walk = Walk(LevelId, w => { w.Write(0.0); w.Write(0.0); w.Write(double.NaN); });
        Assert.Null(Params.LevelElevation(walk, LevelId));
    }

    [Fact]
    public void ProjectPhaseOrder_KeepsEveryIdInTheAuthoredOrder()
    {
        // not sorted by value: the order of the array is the order of the phases
        var walk = Walk(PhasesId, w => { w.Write(3u); w.Write(50L); w.Write(0L); w.Write(7L); });
        Assert.Equal([50, 0, 7], Params.ProjectPhaseOrder(walk, PhasesId));
        Assert.Null(Params.ProjectPhaseOrder(walk, LevelId));
    }

    [Fact]
    public void ProjectPhaseOrder_IsNullForAnEmptyArray_AndDropsIdsOutsideTheIntRange()
    {
        Assert.Null(Params.ProjectPhaseOrder(Walk(PhasesId, w => w.Write(0u)), PhasesId));
        var walk = Walk(PhasesId, w => { w.Write(3u); w.Write(4L); w.Write(-1L); w.Write(1L << 40); });
        Assert.Equal([4], Params.ProjectPhaseOrder(walk, PhasesId));
    }

    [Fact]
    public void RoomPhase_IsTheStoredId_AndNullForNoPhaseOrAnotherClass()
    {
        Assert.Equal(86961, Params.RoomPhase(Walk(RoomId, w => w.Write(86961L)), RoomId));
        Assert.Equal(0, Params.RoomPhase(Walk(RoomId, w => w.Write(0L)), RoomId));
        Assert.Null(Params.RoomPhase(Walk(RoomId, w => w.Write(-1L)), RoomId));
        Assert.Null(Params.RoomPhase(Walk(LevelId, w => { w.Write(0.0); w.Write(0.0); w.Write(0.0); }), LevelId));
    }

    [Fact]
    public void SystemDiscriminator_IsTheValueOfTheFieldTheRootClassItselfDeclares()
    {
        Assert.Equal(3, Params.SystemDiscriminator(Walk(RootId, w => w.Write(3)), RootId));
        // a derived root reads its own field (m_constructionMethod), not the one of its base class
        Assert.Equal(9, Params.SystemDiscriminator(Walk(SubRootId, w => { w.Write(4); w.Write(9); }), SubRootId));
        // a class without a field of the set has no discriminator
        Assert.Null(Params.SystemDiscriminator(Walk(RoomId, w => w.Write(5L)), RoomId));
    }

    // The railing quantity reads the keyed names, the scene the bare ones that the Revit 2022 walk gives.
    [Fact]
    public void Build_KeepsTheLengthAndTheRailingOfARailingSymbolUnderBothNames()
    {
        var np = Params.Build(Walk(BaseRailingSymId, w => { w.Write(19.5); w.Write(700L); }), BaseRailingSymId);
        Assert.NotNull(np);
        Assert.Equal((19.5, 19.5), (np.DoubleFields["492:m_approxLength"], np.DoubleFields["m_approxLength"]));
        Assert.Equal((700, 700), (np.Fields["492:m_baseRailingId"], np.Fields["m_baseRailingId"]));
    }

    [Fact]
    public void Build_KeepsADemolishedPhaseOfMinusOneOfA64BitId()
    {
        var np = Params.Build(Walk(HolderId, w => { w.Write(86961L); w.Write(-1L); }));
        Assert.NotNull(np);
        Assert.Equal(86961, np.Fields["m_createdPhaseId"]);
        Assert.Equal(-1, np.Fields["m_demolishedPhaseId"]);
    }

    [Fact]
    public void Build_KeepsTheRoomCalculationPointOfAQueuedRegenDataObjectAsThreeDoubles()
    {
        // one owned pointer in the counted array (handle, class tag), then the queued object: the XYZ of its m_position
        var np = Params.Build(Walk(RegenHolderId, w =>
        {
            w.Write(1u); w.Write(7u); w.Write((ushort)CalculationPointId);
            w.Write(-0.5); w.Write(0.25); w.Write(5.375);
        }));
        Assert.NotNull(np);
        Assert.Equal(-0.5, np.DoubleFields["3639:m_position@0"]);
        Assert.Equal(0.25, np.DoubleFields["3639:m_position@1"]);
        Assert.Equal(5.375, np.DoubleFields["3639:m_position@2"]);
    }

    [Fact]
    public void Build_KeepsTheTopRailHeightOfARailingTypeBare_AndOnlyFromBaseRailingAttr()
    {
        // A railing type of a file read by its own schema (Revit 2020, 2024, ...): StairsRailingAttr inherits
        // BaseRailingAttr.m_topRailHeight, which ElementBuilder reads as DoubleFields["m_topRailHeight"].
        var np = RailingType(4);
        Assert.NotNull(np);
        Assert.Equal(4.0, np.DoubleFields["m_topRailHeight"]);

        var other = Params.Build(Walk(OtherAttrId, w => w.Write(4.0)));
        Assert.False(other?.DoubleFields.ContainsKey("m_topRailHeight") ?? false);
    }

    [Theory]
    [InlineData(4, "1219.2 mm")]
    [InlineData(0, "0 mm")]
    [InlineData(1e30, null)]
    [InlineData(double.NaN, null)]
    [InlineData(double.PositiveInfinity, null)]
    public void SceneListsOnlyASetTopRailHeightAndKeepsTheRailStates(double height, string? expected)
    {
        var native = RailingType(height);
        Assert.Equal(height, native.DoubleFields["m_topRailHeight"]);
        var type = new Element { Id = 1, NativeRootClassName = "StairsRailingAttr" };
        ElementBuilder.ApplySceneCurveFacts([type], new FastMap<uint, TfBlockDeserializer.NativeParams> { [1] = native });
        var properties = new SceneParameters(RvtDocument.FromInfo(new RevitFileInfo { Elements = [type] })).Read(type, isType: true);
        Assert.Equal(expected, Text(BuiltInParameter.RAILING_SYSTEM_TOP_RAIL_HEIGHT_PARAM));
        Assert.Equal("No", Text(BuiltInParameter.RAILING_SYSTEM_HAS_TOP_RAIL));
        Assert.Equal("None", Text(BuiltInParameter.RAILING_SYSTEM_HANDRAILS_POSITION_PARAM));
        Assert.Equal("None", Text(BuiltInParameter.RAILING_SYSTEM_SECONDARY_HANDRAILS_POSITION_PARAM));

        string? Text(BuiltInParameter id) => properties.SingleOrDefault(property => property.Key == $"revit:bip:{(int)id}")?.Value.Text;
    }

    private static TfBlockDeserializer.NativeParams RailingType(double height) => Params.Build(Walk(StairsRailingAttrId, w =>
    {
        w.Write(6); w.Write(height); w.Write(-1L); w.Write(-1L); w.Write(-1L);
    }))!;

    [Fact]
    public void Build_KeepsTheMaterialTheProfileAndThePositionOfAMullionType_TheMaterialOfAPanelType_AndNoMaterialOfAnotherType()
    {
        var fields = Params.Build(Walk(MullionTypeId, w =>
        {
            w.Write(77L); w.Write(0u); w.Write(1u); w.Write((ushort)RectMullionProfileId); w.Write(-3L); w.Write((byte)1);
        }), MullionTypeId)!.Fields;
        Assert.Equal(77, fields["106:m_renderStyleId"]);
        Assert.Equal(TfClassNames.IdOf("SysRectMullionProfile"), fields["3910:m_sysProfile"]);
        Assert.Equal(-3, fields["3910:m_profileId"]);
        Assert.Equal(1, fields["3910:m_position"]);
        Assert.Equal(78, Params.Build(Walk(PanelTypeId, w => w.Write(78L)), PanelTypeId)!.Fields["106:m_renderStyleId"]);
        Assert.DoesNotContain(Params.Build(Walk(SweepTypeId, w => w.Write(77L)), SweepTypeId)!.Fields.Keys, key => key.Contains("m_renderStyleId"));
    }

    [Theory]
    [InlineData(WallGridDriverId, true)]
    [InlineData(ArcWallGridDriverId, true)]
    [InlineData(OtherGridDriverId, false)]
    public void Build_KeepsTheGridPairOfTheDriverOfACurtainWall(int driver, bool kept)
    {
        var np = Params.Build(Walk(DrivenId, w =>
        {
            w.Write(1u); w.Write((ushort)driver);
            w.Write(4); w.Write(1); w.Write(0.5); w.Write(2.0);
            w.Write(7); w.Write(2); w.Write(0.25); w.Write(3.0);
        }))!;
        Assert.Equal(kept, np.Fields.ContainsKey("368#0:m_fixedNum"));
        if (!kept) return;
        Assert.Equal((4, 1, 0.5, 2.0), Grid(0));
        Assert.Equal((7, 2, 0.25, 3.0), Grid(1));

        (int, int, double, double) Grid(int i) => (np.Fields[$"368#{i}:m_fixedNum"], np.Fields[$"368#{i}:m_justify"],
            np.DoubleFields[$"368#{i}:m_angle"], np.DoubleFields[$"368#{i}:m_origin"]);
    }

    [Fact]
    public void Build_KeepsTheSpacingRuleOfACurtainWallType()
    {
        var np = Params.Build(Walk(DrivenId, w => { w.Write(1u); w.Write((ushort)SpacingRuleId); w.Write(2); w.Write(1); w.Write(5.5); }))!;
        Assert.Equal((2, 1, 5.5), (np.Fields["1169#0:m_layoutType"], np.Fields["1169#0:m_adjustBorder"], np.DoubleFields["1169#0:m_spacing"]));
    }

    [Fact]
    public void Build_KeepsAMissingGridFieldApartFromAStoredZero()
    {
        var zero = Params.Build(Walk(DrivenId, w =>
        {
            w.Write(1u); w.Write((ushort)WallGridDriverId);
            w.Write(4); w.Write(1); w.Write(0.5); w.Write(0.0);
            w.Write(7); w.Write(2); w.Write(0.25); w.Write(0.0);
        }))!;
        Assert.Equal(0.0, zero.DoubleFields["368#0:m_origin"]);
        Assert.Equal(0.0, zero.DoubleFields["368#1:m_origin"]);

        var withoutOrigin = new WideNativeParams(Schema(spacingOrigin: false));
        var np = withoutOrigin.Build(Walk(withoutOrigin, DrivenId, w =>
        {
            w.Write(1u); w.Write((ushort)WallGridDriverId);
            w.Write(4); w.Write(1); w.Write(0.5);
            w.Write(7); w.Write(2); w.Write(0.25);
        }))!;
        Assert.Equal((4, 1, 0.5), (np.Fields["368#0:m_fixedNum"], np.Fields["368#0:m_justify"], np.DoubleFields["368#0:m_angle"]));
        Assert.Equal((7, 2, 0.25), (np.Fields["368#1:m_fixedNum"], np.Fields["368#1:m_justify"], np.DoubleFields["368#1:m_angle"]));
        Assert.False(np.DoubleFields.ContainsKey("368#0:m_origin"));
        Assert.False(np.DoubleFields.ContainsKey("368#1:m_origin"));

        var withoutRuleFields = new WideNativeParams(Schema(spacingRuleFields: false));
        var rule = withoutRuleFields.Build(Walk(withoutRuleFields, DrivenId, w => { w.Write(1u); w.Write((ushort)SpacingRuleId); }))!;
        Assert.False(rule.Fields.ContainsKey("1169#0:m_layoutType"));
        Assert.False(rule.Fields.ContainsKey("1169#0:m_adjustBorder"));
        Assert.False(rule.DoubleFields.ContainsKey("1169#0:m_spacing"));
    }

    [Theory]
    [InlineData(RectMullionProfileId, 0, -3)]
    [InlineData(RectMullionProfileId, 1, -2)]
    // a byte that names neither position
    [InlineData(RectMullionProfileId, 2, null)]
    [InlineData(RectMullionProfileId, 255, null)]
    [InlineData(CornerMullionProfileId, 0, null)]
    public void Build_KeepsTheOwnedProfilePointerAndItsPositionIsSetOnlyForANonCornerMullion(int profileClass, int stored, int? position)
    {
        var native = Params.Build(Walk(MullionTypeId, w =>
        {
            w.Write(77L); w.Write(0u); w.Write(1u); w.Write((ushort)profileClass); w.Write(-3L); w.Write((byte)stored);
        }), MullionTypeId)!;
        Assert.Equal(TfClassNames.IdOf(profileClass == RectMullionProfileId ? "SysRectMullionProfile" : "SysLMullionProfile"),
            native.Fields["3910:m_sysProfile"]);
        Assert.Equal(stored, native.Fields["3910:m_position"]);

        const int typeId = 30;
        var type = new Element { Id = typeId, CategoryId = -2000171 };
        var state = new ParsingState();
        state.NativeParams[typeId] = native;
        state.ElemClassIdx[typeId] = 3910;
        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [type] }, state);
        Assert.Equal(-3, type.Parameters.Single(p => p.Id == -1007361).Value);
        Assert.Equal(position, type.Parameters.SingleOrDefault(p => p.Id == -1007362)?.Value);
        if (position == null) Assert.DoesNotContain(type.Parameters, p => p.Id == -1007362);
    }

    // The axis of a mullion is its length only when both trims of its first reference are decoded as null; the trims of the
    // second reference do not count.
    [Theory]
    [InlineData(false, false, 10d)]
    [InlineData(false, true, 10d)]
    [InlineData(true, false, null)]
    [InlineData(true, true, null)]
    [InlineData(null, false, null)]
    public void AMullionAxisIsItsLengthOnlyWhenTheFirstReferenceIsUntrimmed(bool? firstTrimmed, bool secondTrimmed, double? length)
    {
        var block = Block(MullionTypeId, w =>
        {
            w.Write(77L); // Symbol.m_renderStyleId
            w.Write(2u);
            if (firstTrimmed.HasValue) Pointer(1, MullionRefId);
            else w.Write(0u);
            Pointer(2, MullionRefId);
            w.Write(0u); w.Write(-3L); w.Write((byte)1); // profile and position

            // Both references have their own line. The shorter one belongs to slot zero.
            if (firstTrimmed is bool trimmed) Reference(3, trimmed);
            Reference(4, secondTrimmed);
            if (firstTrimmed.HasValue) Line(10);
            Line(20);

            void Pointer(uint handle, int tag) { w.Write(handle); w.Write((ushort)tag); }
            void Reference(uint handle, bool trimmed)
            {
                Pointer(handle, LineId);
                if (trimmed) Pointer(handle + 2, MullionTrimId);
                else w.Write(0u);
                w.Write(0u);
            }
            void Line(double span) { w.Write(2d); w.Write(2 + span); w.Write(0d); w.Write(0d); w.Write(1d); }
        });
        var walk = SceneParams.Walker.Run(block, 0, block.Length, MullionTypeId, trackQueueLinks: true);
        Assert.True(walk.Exact, walk.Error);
        var np = Assert.IsType<TfBlockDeserializer.NativeParams>(SceneParams.Build(walk, MullionTypeId));
        var mullion = new Element { Id = 10, CategoryId = -2000171, InstanceSymbolId = 20 };
        ElementBuilder.ApplyMullionSymbolLength([mullion], new FastMap<uint, TfBlockDeserializer.NativeParams> { [20] = np });
        Assert.Equal(length, mullion.MullionAxisLength);
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [mullion] });
        var properties = new SceneParameters(document).Read(mullion, isType: false);
        Assert.Equal(length.HasValue ? "3048 mm" : null, properties.SingleOrDefault(property => property.Name == "Length")?.Value.Text);
    }

    private static readonly WideNativeParams SceneParams = new(Schema(), captureSceneMetadata: true);

    [Fact]
    public void Walker_CapturesAStructFieldAsThreeDoublesOnlyWhenItIsKeyedAndAnXyzOfThreeDoubles()
    {
        static string? Key(SchemaClass declaring, SchemaField field) => field.Name == "m_position" ? "point" : null;
        var point = Block(PlainPointId, w => { w.Write(1.0); w.Write(2.0); w.Write(3.0); });
        var captures = new WideBlockWalker(Schema(), Key, []).Run(point, 0, point.Length, PlainPointId).Captures;
        Assert.Equal(["point@0", "point@1", "point@2"], captures.Select(c => c.Key));
        Assert.Equal([1.0, 2.0, 3.0], captures.Select(c => c.Real));

        // not keyed
        Assert.Empty(new WideBlockWalker(Schema(), (_, _) => null, []).Run(point, 0, point.Length, PlainPointId).Captures);
        // a struct of three doubles that is no XYZ
        var plane = Block(PlanePointId, w => { w.Write(1.0); w.Write(2.0); w.Write(3.0); });
        Assert.Empty(new WideBlockWalker(Schema(), Key, []).Run(plane, 0, plane.Length, PlanePointId).Captures);
        // an XYZ of another size
        var flat = Block(PlainPointId, w => { w.Write(1.0); w.Write(2.0); });
        Assert.Empty(new WideBlockWalker(Schema(xyzSize: 2), Key, []).Run(flat, 0, flat.Length, PlainPointId).Captures);
    }

    [Fact]
    public void Build_KeepsTheNamedParamsOfTheQueuedFamilyParams_NotThoseReadInlineFromARootField()
    {
        // FamilySymbol.m_subInstData holds the parameters of the components nested in the family: not parameters of the symbol
        var inline = Params.Build(Walk(InlineParamsId, w => { w.Write(1u); w.Write(2.5); w.Write(764903L); }));
        Assert.NotNull(inline);
        Assert.Empty(inline.NamedParams);
        var queued = Params.Build(Walk(QueuedParamsId, w =>
        {
            w.Write(1u); w.Write((ushort)FamilyParamsId);
            w.Write(1u); w.Write(3.5); w.Write(764903L);
        }));
        Assert.NotNull(queued);
        var record = Assert.Single(queued.NamedParams);
        Assert.Equal(764903, record.ParamId);
        Assert.Equal(3.5, record.Value);
    }

    [Fact]
    public void AllItemsKey_CapturesEveryItemWhereOtherKeysCaptureTheFirstOnly()
    {
        var all = new WideBlockWalker(Schema(), (declaring, field) =>
            declaring.Name == "AllProjectPhases" ? WideBlockWalker.AllItemsKeyPrefix + "phases" : null, []);
        var first = new WideBlockWalker(Schema(), (declaring, field) => declaring.Name == "AllProjectPhases" ? "first" : null, []);
        var block = Block(PhasesId, w => { w.Write(3u); w.Write(10L); w.Write(20L); w.Write(30L); });

        var allCaptures = all.Run(block, 0, block.Length, PhasesId).Captures;
        Assert.Equal(["all:phases#", "all:phases@0", "all:phases@1", "all:phases@2"], allCaptures.Select(c => c.Key));
        Assert.Equal([3L, 10, 20, 30], allCaptures.Select(c => c.Integer));

        var firstCaptures = first.Run(block, 0, block.Length, PhasesId).Captures;
        Assert.Equal(["first#", "first@0"], firstCaptures.Select(c => c.Key));
    }
}

/// <summary>Which stores of a walk are the element's own (<see cref="WideNativeParams.Build"/>): the object the root queues for its parameter
/// values, and a store queued by a nested object, which a material has (the ParamSet of its physical properties).</summary>
public class WideParameterStoresTests
{
    private const int StoresId = 1, SetId = 2, MaterialId = 3, PropertySetId = 4;

    private static SchemaField Field(string name, byte type, byte mods = 0) => new(name, type, mods, 0, null, null, null, null);

    private static readonly WideNativeParams Params = new(new SchemaDocument
    {
        Classes =
        [
            new(StoresId, "ParamValueSetDouble", 0, 1, [Field("m_n", 4)], []),
            new(SetId, "ParamSet", 0, 1, [Field("m_pStores", 14, 1)], []),
            new(MaterialId, "MaterialElem", 0, 1, [Field("m_pParamValueSetDouble", 14, 1), Field("m_pSet", 14, 1)], []),
            new(PropertySetId, "PropertySetElement", 0, 1, [Field("m_pParamValueSetDouble", 14, 1), Field("m_pSet", 14, 1)], []),
        ],
    });

    /// <summary>[class][stores pointer][set pointer], then the stores object, the set object and the store the set queued.</summary>
    private static WideBlockWalker.Walk Walk(int rootClass)
    {
        var stream = new MemoryStream();
        var w = new BinaryWriter(stream, Encoding.Unicode);
        w.Write((ushort)rootClass);
        w.Write(1u); w.Write((ushort)StoresId);
        w.Write(2u); w.Write((ushort)SetId);
        w.Write(7);                                   // the stores object
        w.Write(3u); w.Write((ushort)StoresId);       // the set object queues a store of its own
        w.Write(8);                                   // the nested store
        var block = stream.ToArray();
        var walk = Params.Walker.Run(block, 0, block.Length, rootClass);
        Assert.True(walk.Exact, walk.Error);
        Assert.Equal(3, walk.Queue.Count);
        return walk;
    }

    [Fact]
    public void AStoreQueuedByANestedObjectOfAMaterial_DoesNotMakeItsStoresIncomplete()
        => Assert.True(Params.Build(Walk(MaterialId), MaterialId)!.RootParameterStoresComplete);

    [Fact]
    public void AStoreQueuedByANestedObjectOfAnotherClass_MakesItsStoresIncomplete()
        => Assert.False(Params.Build(Walk(PropertySetId), -1)!.RootParameterStoresComplete);   // the class of the root is not given

    [Fact]
    public void AStoreQueuedByANestedObjectOfAPropertySet_IsOneOfItsOwnStores()
        => Assert.True(Params.Build(Walk(PropertySetId), PropertySetId)!.RootParameterStoresComplete);   // its asset values are read from those stores
}

/// <summary>The stored Phase Created / Phase Demolished pass (<see cref="ElementBuilder.ApplyStoredPhases"/>).</summary>
public class StoredPhasesTests
{
    private const int PhaseCreated = -1012100, PhaseDemolished = -1012101;
    private const ushort ProjectPhaseClass = 3065;

    private static Element Instance(int? created, int? demolished)
    {
        var e = new Element { Id = 1 };
        e.Parameters.Add(BipHelpers.MakeBipParam(PhaseCreated, "PHASE_CREATED", StorageType.ElementId, -1));
        e.Parameters.Add(BipHelpers.MakeBipParam(PhaseDemolished, "PHASE_DEMOLISHED", StorageType.ElementId, 99));
        e.SerializedCreatedPhaseId = created;
        e.SerializedDemolishedPhaseId = demolished;
        return e;
    }

    private static object? Value(Element e, int id) => e.Parameters.Single(p => p.Id == id).Value;

    private static void Apply(Element e, IReadOnlyCollection<int>? order = null)
    {
        var info = new RevitFileInfo();
        info.Elements.Add(e);
        ElementBuilder.ApplyStoredPhases(info, new FastMap<uint, ushort> { [86961] = ProjectPhaseClass, [5] = 100 }, order);
    }

    [Fact]
    public void DemolishedMinusOne_MeansNone_AndIsStored()
    {
        var e = Instance(86961, -1);
        Apply(e);
        Assert.Equal(86961, Value(e, PhaseCreated));
        Assert.Equal(-1, Value(e, PhaseDemolished));
    }

    [Fact]
    public void ADemolishedPhaseThatIsAProjectPhase_IsStored()
    {
        var e = Instance(86961, 86961);
        Apply(e);
        Assert.Equal(86961, Value(e, PhaseDemolished));
    }

    [Fact]
    public void AnIdOfAnotherClassOrAnUnknownId_LeavesTheParameterAlone()
    {
        var e = Instance(5, 77);
        Apply(e);
        Assert.Equal(-1, Value(e, PhaseCreated));
        Assert.Equal(99, Value(e, PhaseDemolished));
    }

    [Fact]
    public void AnEntryOfTheProjectPhaseOrder_IsAPhaseEvenWithoutAProjectPhaseRecord_AndZeroCounts()
    {
        var e = Instance(0, 2);
        Apply(e, [0, 2]);
        Assert.Equal(0, Value(e, PhaseCreated));
        Assert.Equal(2, Value(e, PhaseDemolished));
    }

    [Fact]
    public void WithoutTheClassTable_NothingChanges()
    {
        var e = Instance(86961, -1);
        var info = new RevitFileInfo();
        info.Elements.Add(e);
        ElementBuilder.ApplyStoredPhases(info, null);
        Assert.Equal(-1, Value(e, PhaseCreated));
        Assert.Equal(99, Value(e, PhaseDemolished));
    }
}
