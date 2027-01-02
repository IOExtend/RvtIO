using System.Globalization;
using RvtIO.BuiltIns;
using RvtIO.Compact;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Writing;

namespace RvtIO.Scene;

// Values that follow from facts the reader keeps beside the parameters of an element.
internal sealed partial class SceneParameters
{
    /// <summary>The release that saved the file; 0 when the file does not say.</summary>
    private int Release => int.TryParse(_document.RawData.Metadata?.RevitVersion, out int year) ? year : 0;

    /// <summary>The values themselves, with the caption where Revit's differs from the label of the parameter.</summary>
    private IEnumerable<(int Id, string? Caption, string Text)> Derived(Element element, bool isType, string? recordClass, List<Parameter> parameters)
    {
        var values = isType ? TypeValues(element, recordClass)
            : InstanceValues(element, recordClass, parameters).Concat(SolidValues(element, recordClass, parameters)).Concat(StairValues(element))
                .Concat(PanelValues(element)).Concat(AssemblyValues(element)).Concat(ModelSwitch(element, recordClass, parameters))
                .Concat(PlacementValues(element, parameters)).Concat(WallHeight(element, recordClass, parameters))
                .Concat(RebarValues(element)).Concat(BearingWall(element, recordClass, parameters)).Concat(UndefinedSystem(element, recordClass, parameters))
                .Concat(HostNames(element, recordClass, parameters)).Concat(ElectricalData(element, recordClass))
                .Concat(MiddleElevation(element, parameters)).Concat(RoofValues(element, recordClass, parameters));
        return values.Concat(CoverValues(element)).Concat(AssemblyDescription(element)).Concat(KeyValues(parameters));
    }

    /// <summary>A parameter of a key schedule shows the name of the row it refers to. One without a row is not listed.</summary>
    private IEnumerable<(int Id, string? Caption, string Text)> KeyValues(List<Parameter> parameters)
    {
        foreach (var parameter in parameters)
            if (parameter is { Id: > 0, StorageType: StorageType.ElementId, Value: int row, HasRevitValue: true }
                && _document.RawData.KeyNames?.GetValueOrDefault(row) is { Length: > 0 } name
                && _document.GetElement(parameter.Id) is { Name: { Length: > 0 } caption } definition
                && RecordClass(definition) == "ParamElemRefTableEntry")
                yield return (parameter.Id, caption, name);
    }

    /// <summary>The description the file's assembly code table gives the stored code.</summary>
    private IEnumerable<(int Id, string? Caption, string Text)> AssemblyDescription(Element element)
    {
        if (element.ParameterById((int)BuiltInParameter.UNIFORMAT_CODE) is { Value: string code, HasRevitValue: true } stored && IsStored(stored)
            && _document.RawData.AssemblyDescriptions?.GetValueOrDefault(code) is { Length: > 0 } description)
            yield return ((int)BuiltInParameter.UNIFORMAT_DESCRIPTION, null, description);
    }

    private IEnumerable<(int Id, string? Caption, string Text)> TypeValues(Element type, string? recordClass)
    {
        if (type.IsCornerMullion is { } corner) yield return ((int)BuiltInParameter.MULLION_CORNER_TYPE, "Corner Mullion", corner ? "Yes" : "No");
        foreach (var (id, text) in HostTypeValues(type, recordClass)) yield return (id, null, text);
        foreach (var value in RailValues(type).Concat(StairTypeValues(type)).Concat(SweepTypeValues(type))) yield return value;
        if (type.SymbolFamilyId is not int familyId || _document.GetElement(familyId) is not { } family) yield break;
        // The code of a family is listed with each of its types.
        if (family.FamilyOmniClassCode is { } code)
            yield return ((int)BuiltInParameter.OMNICLASS_CODE, Release is 0 or > 2022 ? "Classification Number" : "OmniClass Number", code);
        if (Release == 2022 && family.FamilyStructuralCodeName is { } standard)
            yield return ((int)BuiltInParameter.STRUCTURAL_FAMILY_CODE_NAME, "Code Name", standard);
        if ((CompactHeaderCategory.Of(type) ?? type.CategoryId) == (int)BuiltInCategory.OST_LightingFixtures
            && family.FamilyLightSourceBits is int bits && LightSources.TryGetValue(bits, out string? light))
            yield return ((int)BuiltInParameter.FBX_LIGHT_PHOTOMETRICS_FAM, null, light);
    }

    /// <summary>The top rail and the handrails of a railing type: a rail that names no type is off, at no height and offset.</summary>
    private static IEnumerable<(int Id, string? Caption, string Text)> RailValues(Element type)
    {
        if (type.RailingRails is not { } rails) yield break;
        if (rails.NoTopRail) yield return ((int)BuiltInParameter.RAILING_SYSTEM_HAS_TOP_RAIL, "Use Top Rail", "No");
        if (rails.TopRailHeight is double height && StoredLength(height) is { } top)
            yield return ((int)BuiltInParameter.RAILING_SYSTEM_TOP_RAIL_HEIGHT_PARAM, "Height", top);
        if (Length(0) is not { } zero) yield break;
        if (rails.NoHandrail)
        {
            yield return ((int)BuiltInParameter.RAILING_SYSTEM_HANDRAILS_HEIGHT_PARAM, "Height", zero);
            yield return ((int)BuiltInParameter.RAILING_SYSTEM_HANDRAILS_LATTERAL_OFFSET, "Lateral Offset", zero);
            yield return ((int)BuiltInParameter.RAILING_SYSTEM_HANDRAILS_POSITION_PARAM, "Position", "None");
        }
        if (rails.NoSecondHandrail)
        {
            yield return ((int)BuiltInParameter.RAILING_SYSTEM_SECONDARY_HANDRAILS_HEIGHT_PARAM, "Height", zero);
            yield return ((int)BuiltInParameter.RAILING_SYSTEM_SECONDARY_HANDRAILS_LATTERAL_OFFSET, "Lateral Offset", zero);
            yield return ((int)BuiltInParameter.RAILING_SYSTEM_SECONDARY_HANDRAILS_POSITION_PARAM, "Position", "None");
        }
    }

    // Shape and distribution of a light source by FamilyBase.m_lightSourceDefBits; only the numbers seen with their text.
    private static readonly Dictionary<int, string> LightSources = new()
    {
        [17] = "Point+Spherical", [18] = "Line+Spherical", [34] = "Line+HemiSpherical", [136] = "Circle+Photometric Web",
    };

    /// <summary>Mullions, curtain panels, framing members and columns.</summary>
    private IEnumerable<(int Id, string? Caption, string Text)> InstanceValues(Element element, string? recordClass, List<Parameter> parameters)
    {
        if (element.MullionAxisLength is { } axis && Length(axis) is { } length)
            yield return ((int)BuiltInParameter.CURVE_ELEM_LENGTH, "Length", length);

        // Where the reader holds an exact length of the location curve itself, it stays.
        if ((element.LocationLength ?? element.ValidatedRailingLengthFeet) is { } line
            && !HasExactQuantity(element, recordClass, parameters, BuiltInParameter.CURVE_ELEM_LENGTH) && Length(line) is { } curveLength)
            yield return ((int)BuiltInParameter.CURVE_ELEM_LENGTH, "Length", curveLength);

        if (element.CurtainCellSize is var (cellWidth, cellHeight))
        {
            if (Length(cellWidth) is { } width) yield return ((int)BuiltInParameter.CURTAIN_WALL_PANELS_WIDTH, "Width", width);
            if (Length(cellHeight) is { } height) yield return ((int)BuiltInParameter.CURTAIN_WALL_PANELS_HEIGHT, "Height", height);
            // A door that fills a cell takes its Width and Height, but Revit lists an Area only for a panel.
            // The cell is the opening, not the finished face: a measured area that the file stores stays as it is.
            if (element.CategoryId == (int)BuiltInCategory.OST_CurtainWallPanels
                && !parameters.Exists(parameter => parameter is { Id: (int)BuiltInParameter.HOST_AREA_COMPUTED, HasRevitValue: true } && IsStored(parameter))
                && Measure(cellWidth * cellHeight, "autodesk.spec.aec:area") is { } area)
                yield return ((int)BuiltInParameter.HOST_AREA_COMPUTED, "Area", area);
        }

        // A wall in a cell of a curtain wall is categorized as a panel, as its header says. Compared in files of Revit 2022 only.
        if (recordClass == "SWall" && Release == 2022 && CompactHeaderCategory.Of(element) == (int)BuiltInCategory.OST_CurtainWallPanels)
            yield return (CategorizeAs, "Categorize as", "Panel");

        var category = (BuiltInCategory)(element.CategoryId ?? 0);
        // The family stores the shape of its section, and Revit lists it on each framing member and column.
        if (recordClass == "FamilyInstance" && category is BuiltInCategory.OST_StructuralFraming or BuiltInCategory.OST_StructuralColumns
            && FamilyOf(element)?.ParameterById((int)BuiltInParameter.STRUCTURAL_SECTION_SHAPE) is { Value: int shape } held && IsStored(held)
            && Choices.TryGetValue(((int)BuiltInParameter.STRUCTURAL_SECTION_SHAPE, shape), out string? shapeName))
            yield return ((int)BuiltInParameter.STRUCTURAL_SECTION_SHAPE, null, shapeName);

        // The length of the drive curve, not of the symbol, which differs on some sloped members. The caption was compared in these releases only.
        if (recordClass == "FamilyInstance" && category == BuiltInCategory.OST_StructuralFraming && Release is 2022 or 2027
            && (element.CurveDriverLineLength ?? element.WideDriveLength) is { } drive && Length(drive) is { } driveText)
            yield return ((int)BuiltInParameter.INSTANCE_LENGTH_PARAM, Release == 2027 ? "System Length" : "Length", driveText);

        // A framing member placed on a sketch plane lists its Orientation, and says so when the plane is on no datum.
        if (recordClass == "FamilyInstance" && element.CategoryId == (int)BuiltInCategory.OST_StructuralFraming
            && element.AssocSketchPlaneId is > 0 and var planeId && _document.GetElement(planeId) is { } plane && RecordClass(plane) == "SketchPlane")
        {
            if (plane.SketchPlaneDatumId == -1 && !parameters.Exists(parameter => parameter is { Id: (int)BuiltInParameter.SKETCH_PLANE_PARAM, Value: string }))
                yield return ((int)BuiltInParameter.SKETCH_PLANE_PARAM, "Work Plane", "<not associated>");
            // A beam on an arc drive curve lists no Orientation; a curve of another class is not observed, so it is not listed either.
            // A driver whose curve was not decoded is unknown (the empty class), not a null curve.
            if ((element.FamilyDriverCurveClass is null or "GLine") && parameters.Find(parameter => parameter.Id == (int)BuiltInParameter.STRUCTURAL_BEAM_ORIENTATION) is { Value: (0 or 1) and var side } orientation
                && IsStored(orientation))
                yield return ((int)BuiltInParameter.STRUCTURAL_BEAM_ORIENTATION, "Orientation", side is 0 ? "Normal" : "Horizontal");
        }

        if (element.InstanceIsVertical == true && element.ColumnLevels is { } column)
        {
            // The unset sentinel of a double is a finite number too.
            static bool IsSet(double offset) => Math.Abs(offset) < 1e29;
            yield return ((int)BuiltInParameter.SLANTED_COLUMN_TYPE_PARAM, "Column Style", "Vertical");
            if (IsSet(column.BaseOffset) && Length(column.BaseOffset) is { } offset)
                yield return ((int)BuiltInParameter.FAMILY_BASE_LEVEL_OFFSET_PARAM, "Base Offset", offset);
            // Seen for files of Revit 2027; a file of Revit 2022 lists it as "Length", and only for some columns.
            if (Release >= 2027 && IsSet(column.BaseOffset) && IsSet(column.TopOffset)
                && Elevation(column.BaseLevel) is { } bottom && Elevation(column.TopLevel) is { } top
                && Length(top + column.TopOffset - bottom - column.BaseOffset) is { } height)
                yield return ((int)BuiltInParameter.INSTANCE_LENGTH_PARAM, "System Length", height);
        }
    }

    // BuiltInParameter does not name it.
    private const int CategorizeAs = -1001124;

    /// <summary>A wall with rebar cover settings in use is structural, also where its significance flag is stored off; a structural
    /// wall is not "Non-bearing". Compared in Revit 2022 only.</summary>
    private IEnumerable<(int Id, string? Caption, string Text)> BearingWall(Element element, string? recordClass, List<Parameter> parameters)
    {
        if (Release != 2022 || recordClass is not ("SWall" or "ArcWall") || !Covers(element).Any(cover => cover.TypeId != -2)
            || !parameters.Exists(parameter => parameter is { Id: (int)BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT, Value: 0 } && IsStored(parameter)))
            yield break;
        yield return ((int)BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT, null, "Yes");
        // The reader puts the flag in place of a usage of 0 or 1; another usage stays.
        if (parameters.Exists(parameter => parameter is { Id: (int)BuiltInParameter.WALL_STRUCTURAL_USAGE_PARAM, Value: 0 }))
            yield return ((int)BuiltInParameter.WALL_STRUCTURAL_USAGE_PARAM, null, "Bearing");
    }

    /// <summary>The "System Type" of a plumbing fixture without a piping system: one without connectors, or whose connectors are in
    /// none, which leaves the reader the type -1 and an empty system name. Compared in Revit 2022 only.</summary>
    private IEnumerable<(int Id, string? Caption, string Text)> UndefinedSystem(Element element, string? recordClass, List<Parameter> parameters)
    {
        if (Release == 2022 && recordClass == "FamilyInstance"
            && (CompactHeaderCategory.Of(element) ?? element.CategoryId) == (int)BuiltInCategory.OST_PlumbingFixtures
            && (element.InstanceHasNoConnectors
                || parameters.Exists(parameter => parameter is { Id: (int)BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM, Value: -1 })
                && parameters.Exists(parameter => parameter is { Id: (int)BuiltInParameter.RBS_SYSTEM_NAME_PARAM, Value: "" })))
            yield return ((int)BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM, null, "Undefined");
    }

    /// <summary>The "Host" of an instance on a level or on a part, and the "Work Plane" on a part. Compared in Revit 2022 only.</summary>
    private IEnumerable<(int Id, string? Caption, string Text)> HostNames(Element element, string? recordClass, List<Parameter> parameters)
    {
        if (Release != 2022 || recordClass != "FamilyInstance") yield break;
        if (element.AssocSketchPlaneId is > 0 and var ownPlane && IsPart(PlaneDatum(ownPlane)))
            yield return ((int)BuiltInParameter.SKETCH_PLANE_PARAM, "Work Plane", "Part");
        if (element.SerializedHostId is not (> 0 and var hostId)
            || parameters.Exists(parameter => parameter is { Id: (int)BuiltInParameter.INSTANCE_FREE_HOST_PARAM, Value: string })
            // The categories the reader gives no host text.
            || element.CategoryId is (int)BuiltInCategory.OST_Columns or (int)BuiltInCategory.OST_StructuralFraming
                or (int)BuiltInCategory.OST_StructuralColumns) yield break;
        string? host = null;
        var category = (BuiltInCategory?)(CompactHeaderCategory.Of(element) ?? element.CategoryId);
        // Only plumbing fixtures were compared on a level itself, and lighting fixtures on the plane of one.
        if (category == BuiltInCategory.OST_PlumbingFixtures && LevelName(hostId) is { } direct) host = LevelHost(hostId, direct);
        else if (IsFaceBased(element) && PlaneDatum(hostId) is int datum)
        {
            if (IsPart(datum)) host = "Part";
            else if (category == BuiltInCategory.OST_LightingFixtures && LevelName(datum) is { } planeLevel) host = LevelHost(datum, planeLevel);
        }
        if (host != null) yield return ((int)BuiltInParameter.INSTANCE_FREE_HOST_PARAM, "Host", host);

        string? LevelHost(int level, string name) =>
            _document.GetElement(level)?.SerializedUiFamilyLabel is { } family ? family + " : " + name : null;
    }

    /// <summary>A face based family: one with a host template that neither stands alone nor is in place.</summary>
    private bool IsFaceBased(Element element) => FamilyOf(element) is { UnhostedFamilyIsInPlace: null, FamilyAllowsRawHost: true };

    private int? PlaneDatum(int id) => _document.GetElement(id) is { SketchPlaneDatumId: > 0 and var datum } plane
        && RecordClass(plane) == "SketchPlane" ? datum : null;

    private bool IsPart(int? id) => id is int part && _document.GetElement(part) is { CategoryId: (int)BuiltInCategory.OST_Parts };

    private string? LevelName(int id) => _document.GetElement(id) is { CategoryId: (int)BuiltInCategory.OST_Levels, Name: { Length: > 0 } name }
        ? name : null;

    /// <summary>The middle elevation of an MEP curve is the offset of the end it refers to; the reader takes that of the start.
    /// Compared in Revit 2022 only.</summary>
    private IEnumerable<(int Id, string? Caption, string Text)> MiddleElevation(Element element, List<Parameter> parameters)
    {
        if (Release == 2022 && element.MiddleElevationAtEnd
            && parameters.Find(parameter => parameter.Id == (int)BuiltInParameter.RBS_END_OFFSET_PARAM) is { HasRevitValue: true, Value: double end }
            && Length(end) is { } text)
            yield return ((int)BuiltInParameter.RBS_OFFSET_PARAM, null, text);
    }

    /// <summary>Quantities measured from the solids, where the reader holds no exact value of its own.</summary>
    private IEnumerable<(int Id, string? Caption, string Text)> SolidValues(Element element, string? recordClass, List<Parameter> parameters)
    {
        if (element.SolidSizes is not { } sizes) yield break;
        // Revit 2027 shows the volume of a framing member or column at the Fine detail level, also of a placed symbol and also where the
        // file keeps the one of the Medium level. Revit 2022 measures at Medium, and its symbols can be out of date.
        // For another release the volume is known only where both levels have the same one.
        bool showsFine = Release == 2027 && sizes.Member != null;
        double? volume = sizes.Member is not { } member || showsFine ? sizes.Volume
            : member.PlacedSymbol ? null
            : !member.MediumDiffers ? sizes.Volume
            : Release == 2022 ? member.MediumVolume
            : sizes.Volume is { } fine && member.MediumVolume is { } medium && Math.Abs(fine - medium) <= 1e-6 * fine ? fine : null;
        // Each kind of element has a thickness parameter of its own; a soffit is a ceiling.
        BuiltInParameter? thickness = recordClass switch
        {
            "Floor" => BuiltInParameter.FLOOR_ATTR_THICKNESS_PARAM,
            "Roof" or "ProfileRoof" => BuiltInParameter.ROOF_ATTR_THICKNESS_PARAM,
            "RoofSoffit" => BuiltInParameter.CEILING_THICKNESS,
            "BuildingPad" => BuiltInParameter.BUILDINGPAD_THICKNESS,
            _ => null,
        };
        // The perimeter of the sketch (RoofValues) stands before the one of the solid.
        bool sketched = Release is 2022 or 2027 && _document.RawData.RebarStoredValues?.GetValueOrDefault((uint)element.Id)
            ?.Any(value => value.ParameterId == (int)BuiltInParameter.HOST_PERIMETER_COMPUTED) == true;
        foreach (var (id, caption, value, spec) in new[]
        {
            (BuiltInParameter.HOST_VOLUME_COMPUTED, "Volume", volume, "autodesk.spec.aec:volume"),
            (BuiltInParameter.HOST_AREA_COMPUTED, "Area", sizes.Area, "autodesk.spec.aec:area"),
            (BuiltInParameter.HOST_PERIMETER_COMPUTED, "Perimeter", sketched ? null : sizes.Perimeter, "autodesk.spec.aec:length"),
            (thickness ?? BuiltInParameter.FLOOR_ATTR_THICKNESS_PARAM, "Thickness", thickness == null ? null : sizes.Thickness, "autodesk.spec.aec:length"),
            // Survey elevations use a different datum, even when the project base point sits at the internal origin.
            (BuiltInParameter.STRUCTURAL_ELEVATION_AT_TOP, "Elevation at Top", recordClass == "Floor" ? sizes.Top : null, "autodesk.spec.aec:length"),
            (BuiltInParameter.STRUCTURAL_ELEVATION_AT_BOTTOM, "Elevation at Bottom", recordClass == "Floor" ? sizes.Bottom : null, "autodesk.spec.aec:length"),
        })
            if (value is { } amount && !(sizes.Only2022 && Release != 2022 && (id is BuiltInParameter.HOST_AREA_COMPUTED or BuiltInParameter.HOST_PERIMETER_COMPUTED
                    || id == BuiltInParameter.HOST_VOLUME_COMPUTED && recordClass == "Floor"))
                && !(sizes.PrismArea && Release != 2022 && id == BuiltInParameter.HOST_AREA_COMPUTED)
                && (showsFine && id == BuiltInParameter.HOST_VOLUME_COMPUTED || !HasExactQuantity(element, recordClass, parameters, id))
                && Measure(amount, spec) is { } text)
                yield return ((int)id, caption, text);
    }

    // Match the ordinary mapper's exact-value gate for instance quantities, including its rule for derived values.
    private bool HasExactQuantity(Element element, string? recordClass, List<Parameter> parameters, BuiltInParameter id) =>
        parameters.Exists(parameter => parameter.Id == (int)id && parameter is { StorageType: StorageType.Double, HasRevitValue: true }
            && (IsStored(parameter) || !parameter.ReplacesNativeFields && IsDerived(element, recordClass, parameter.Id)
                && parameters.Count(other => other.Id == parameter.Id) == 1)
            && Caption(parameter) != null && BuiltInText(element, parameter, isType: false, hasPhase: false, isExact: true) != null);

    // A member of an assembly lists the name of that assembly, which is the one of its type. Without the type the reader names the
    // assembly after something else.
    private IEnumerable<(int Id, string? Caption, string Text)> AssemblyValues(Element element)
    {
        // The element of a bar does not hold its group in every layout; the record of the bar does.
        if ((element.SerializedGroupId ?? RebarGroup(element)) is int group && _document.GetElement(group) is { NativeRecordClass: 423 } assembly
            && _document.GetTypeElement(assembly) is { Name: { Length: > 0 } name } type && RecordClass(type) == "AssemblyType")
            yield return ((int)BuiltInParameter.ASSEMBLY_NAME, null, name);
    }

    private IEnumerable<(int Id, string? Caption, string Text)> PanelValues(Element element)
    {
        // Lighting fixtures and mechanical equipment keep the same record; Revit lists none of this for them.
        if (element.SerializedElectricalPanel is not { } panel
            || (CompactHeaderCategory.Of(element) ?? element.CategoryId) != (int)BuiltInCategory.OST_ElectricalEquipment) yield break;
        if (Choices.TryGetValue(((int)BuiltInParameter.RBS_ELEC_CIRCUIT_NUMBERING_TYPE, panel.CircuitNumbering), out string? numbering))
            yield return ((int)BuiltInParameter.RBS_ELEC_CIRCUIT_NUMBERING_TYPE, null, numbering);
        // Only panels without a load were compared. A loaded panel can store a current of zero, which is not its current.
        if (panel is { ApparentLoad: 0, DemandLoad: 0, ApparentCurrent: 0, DemandCurrent: 0 }
            && Measure(0, "autodesk.spec.aec.electrical:apparentPower") is { } power && Measure(0, "autodesk.spec.aec.electrical:current") is { } current)
        {
            yield return ((int)BuiltInParameter.RBS_ELEC_PANEL_TOTALLOAD_PARAM, null, power);
            yield return ((int)BuiltInParameter.RBS_ELEC_PANEL_TOTALESTLOAD_PARAM, null, power);
            yield return ((int)BuiltInParameter.RBS_ELEC_PANEL_TOTAL_CONNECTED_CURRENT_PARAM, null, current);
            yield return ((int)BuiltInParameter.RBS_ELEC_PANEL_TOTAL_DEMAND_CURRENT_PARAM, null, current);
        }
        // The panel's location is the room it is in, as Revit names a room: its name and its number.
        if (element.SerializedRoomId is > 0 and var roomId && _document.GetElement(roomId) is { } room
            && RoomText(room, BuiltInParameter.ROOM_NAME) is { } name && RoomText(room, BuiltInParameter.ROOM_NUMBER) is { } number)
            yield return ((int)BuiltInParameter.RBS_ELEC_PANEL_LOCATION_PARAM, null, name + " " + number);
    }

    /// <summary>"Electrical Data" of a lighting fixture: voltage, poles and load of the one connector of its family. Compared in
    /// Revit 2022 and 2027, with one pole and whole volts and volt-amperes only.</summary>
    private IEnumerable<(int Id, string? Caption, string Text)> ElectricalData(Element element, string? recordClass)
    {
        if (Release is not (2022 or 2027) || recordClass != "FamilyInstance"
            || (CompactHeaderCategory.Of(element) ?? element.CategoryId) != (int)BuiltInCategory.OST_LightingFixtures
            || FamilyOf(element) is not { } family
            || _document.RawData.RebarStoredValues?.GetValueOrDefault((uint)family.Id) is not { } connector) yield break;
        var type = _document.GetTypeElement(element);
        if (Driving(BuiltInParameter.RBS_ELEC_NUMBER_OF_POLES) is 1
            && Driving(BuiltInParameter.RBS_ELEC_VOLTAGE) is double potential and > 0 && Whole(potential, "autodesk.spec.aec.electrical:potential") is { } voltage
            && Driving(BuiltInParameter.RBS_ELEC_APPARENT_LOAD_PHASE1) is double apparent && Whole(apparent, "autodesk.spec.aec.electrical:apparentPower") is { } load)
            yield return ((int)BuiltInParameter.RBS_ELECTRICAL_DATA, "Electrical Data", voltage + "/1-" + load);

        object? Driving(BuiltInParameter property)
        {
            var stored = connector.FirstOrDefault(value => value.ParameterId == (int)property);
            if (stored.Type != StorageType.ElementId) return stored.Value;
            return stored.Value is int driver ? Held(element, driver) ?? (type == null ? null : Held(type, driver)) : null;
        }
        static object? Held(Element owner, int id) =>
            owner.ReadParameters.FirstOrDefault(parameter => parameter.Id == id && parameter.HasRevitValue && IsStored(parameter))?.Value;
        static string? Whole(double value, string spec)
        {
            double shown = value * Units[UnitSchemaEvaluator.DisplayNameKey(spec)].Factor;
            return shown >= 0 && Math.Abs(shown - Math.Round(shown)) < 1e-6 ? Measure(value, spec) : null;
        }
    }

    private readonly Dictionary<int, double?> _wallLevelElevations = new();

    /// <summary>The height of a wall up to a level, which is the distance between its constraints. Attaching the wall does not change it.</summary>
    private IEnumerable<(int Id, string? Caption, string Text)> WallHeight(Element element, string? recordClass, List<Parameter> parameters)
    {
        // The base of a wall is the level it is associated with, which another parameter store need not agree with. Where that
        // field was not read, some reads keep the stored one of an arc wall only as its Level.
        if (IsWallUpToLevel(element, recordClass, parameters)
            && (element.SerializedWallBaseLevelId ?? Held(BuiltInParameter.WALL_BASE_CONSTRAINT) ?? Held(BuiltInParameter.LEVEL_PARAM)) is int baseLevel
            && UpToLevel(element, parameters) is int topLevel
            && Held(BuiltInParameter.WALL_BASE_OFFSET) is double baseOffset && Held(BuiltInParameter.WALL_TOP_OFFSET) is double topOffset
            && WallLevelElevation(baseLevel) is { } bottom && WallLevelElevation(topLevel) is { } top
            && WallHeightWriter.ConstrainedHeight(bottom, baseOffset, top, topOffset) is > 0 and var height && Length(height) is { } text)
            yield return ((int)BuiltInParameter.WALL_USER_HEIGHT_PARAM, null, text);

        object? Held(BuiltInParameter id) => parameters.Find(parameter => parameter.Id == (int)id && parameter.HasRevitValue && IsStored(parameter))?.Value;
    }

    private double? WallLevelElevation(int id)
    {
        if (_wallLevelElevations.TryGetValue(id, out double? elevation)) return elevation;
        // Walls share levels. Remember missing elevations too, so each level's archived parameters are decoded at most once here.
        // A sketch plane can store an elevation under the same parameter, but is not a level.
        elevation = _document.GetElement(id) is { CategoryId: (int)BuiltInCategory.OST_Levels } ? Elevation(id) : null;
        _wallLevelElevations.Add(id, elevation);
        return elevation;
    }

    /// <summary>The top a wall is up to, as the file stores it: the decoded m_upToLevelId (-1 when unconnected), which an export
    /// rule cannot change. The parameter store is consulted only where the field could not be read.</summary>
    private int? UpToLevel(Element element, IEnumerable<Parameter> parameters) =>
        element.SerializedUpToLevelId ?? parameters.FirstOrDefault(parameter => parameter is { Id: (int)BuiltInParameter.WALL_HEIGHT_TYPE, HasRevitValue: true }
            && IsStored(parameter))?.Value as int?;

    /// <summary>Whether a straight or arc wall is up to a level, so the height the file stores is not its height. The test
    /// needs only the top constraint: the stored height is hidden even where the offsets or elevations cannot be read.
    /// A wall that fills an opening takes its height from the opening. The authored top constraint counts even where an export
    /// rule replaced it with another level, so the stored height stays hidden; the height is then not derived from that level.</summary>
    private bool IsWallUpToLevel(Element element, string? recordClass, IEnumerable<Parameter> parameters) =>
        recordClass is "SWall" or "ArcWall" && !FillsAnOpening(element)
        && (element.SerializedUpToLevelId is int upTo ? upTo > 0
            : parameters.Any(parameter => parameter is { Id: (int)BuiltInParameter.WALL_HEIGHT_TYPE, HasRevitValue: true } && IsStored(parameter)));

    private static string? RoomText(Element room, BuiltInParameter id) =>
        room.ReadParameters.FirstOrDefault(parameter => parameter.Id == (int)id && IsStored(parameter))?.Value is string { Length: > 0 } text ? text : null;

    private static string? Length(double feet) => Measure(feet, "autodesk.spec.aec:length");

    private double? Elevation(int level) => _document.GetElement(level)?.ReadParameters
        .FirstOrDefault(parameter => parameter.Id == (int)BuiltInParameter.LEVEL_ELEV && IsStored(parameter))
            is { HasRevitValue: true, Value: double elevation } ? elevation : null;

    /// <summary>"Enable Analytical Model" of a wall that is not structural, and of a floor or slab foundation.</summary>
    private IEnumerable<(int Id, string? Caption, string Text)> ModelSwitch(Element element, string? recordClass, List<Parameter> parameters)
    {
        const int id = (int)BuiltInParameter.STRUCTURAL_ANALYTICAL_MODEL;
        // From Revit 2023 on a host lists it only where it stores it.
        bool listed = Release is > 0 and < 2023;
        if (parameters.Find(parameter => parameter.Id == id) is not { } held) yield break;
        if (recordClass == "SWall" && (listed || IsStored(held))
            // Not structural: no analytical model, whatever the flag of the wall stores.
            && parameters.Exists(parameter => parameter is { Id: (int)BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT, Value: 0 } && IsStored(parameter)))
            yield return (id, null, "No");
        if (listed && recordClass == "Floor"
            && parameters.Find(parameter => parameter.Id == (int)BuiltInParameter.FLOOR_PARAM_IS_STRUCTURAL && IsStored(parameter))?.Value is int structural
            && (structural == 0 ? false : element.FloorAnalyticalModel) is { } on)
            yield return (id, null, on ? "Yes" : "No");
    }

    private IEnumerable<(int Id, string? Caption, string Text)> CoverValues(Element element)
    {
        foreach (var (id, coverType) in Covers(element))
            if (_document.GetElement(coverType) is { Name.Length: > 0, RebarCoverDistance: { } distance } cover && Length(distance) is { } text)
                yield return (id, null, $"{cover.Name} <{text}>");
    }

    // The walk of the whole record, where the reader made one, over the element walk that can end inside the cover settings.
    private IEnumerable<(int ParamId, int TypeId)> Covers(Element element)
    {
        var whole = _document.RawData.RebarStoredValues?.GetValueOrDefault((uint)element.Id)?
            .Where(value => IsCover(value.ParameterId) && value.Value is int)
            .Select(value => (value.ParameterId, (int)value.Value!)).ToList();
        return whole is { Count: > 0 } ? whole : element.RebarCovers ?? [];
    }

    private static bool IsCover(int id) =>
        id is >= (int)BuiltInParameter.CLEAR_COVER and <= (int)BuiltInParameter.CLEAR_COVER_EXTERIOR;

    /// <summary>Whether a wall takes its height from what it fills: a cell of a curtain wall, or the opening of a removed door or window.</summary>
    private static bool FillsAnOpening(Element wall) => wall.FillsRemovedOpening
        || (CompactHeaderCategory.Of(wall) ?? wall.CategoryId) == (int)BuiltInCategory.OST_CurtainWallPanels;

    /// <summary>An unhosted family on a work plane names the element of that plane "Work Plane", not "Host".</summary>
    private bool HostIsWorkPlane(Element element) => element.Placement is { OnWorkPlane: true, HostId: int host and > 0 }
        && FamilyOf(element)?.UnhostedFamilyIsInPlace == false
        && _document.GetElement(host) is { CategoryId: not (int)BuiltInCategory.OST_Levels };

    /// <summary>"Moves With Nearby Elements", "Offset from Host" and "Elevation from Level" of a family instance, where they follow
    /// from its stored placement.</summary>
    private IEnumerable<(int Id, string? Caption, string Text)> PlacementValues(Element element, List<Parameter> parameters)
    {
        if (element.Placement is not { } placement || FamilyOf(element) is not { } family) yield break;
        // Listed for an unhosted instance that refers to no element, and for one of a family in place.
        if (element.InstanceIsUnanchored is { } unanchored && family.UnhostedFamilyIsInPlace is { } inPlace && (inPlace || unanchored))
            yield return ((int)BuiltInParameter.INSTANCE_OFFSET_POS_PARAM, null, "No");

        // A work plane based instance has a schedule level: the one it stores for that, else its own. One that was not read is not none.
        if (placement is { OnWorkPlane: true, ScheduleLevelId: int ownSchedule } && parameters.Find(parameter => parameter.Id == (int)BuiltInParameter.INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM)
                is null or { Value: not (int and > 0) }
            && (ownSchedule > 0 ? ownSchedule
                : parameters.Find(parameter => parameter.Id == (int)BuiltInParameter.FAMILY_LEVEL_PARAM && IsStored(parameter))?.Value as int?) is > 0 and int levelId
            && _document.GetElement(levelId) is { CategoryId: (int)BuiltInCategory.OST_Levels, Name.Length: > 0 } scheduleLevel)
            yield return ((int)BuiltInParameter.INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM, "Schedule Level", scheduleLevel.Name);

        // A plane on no datum is not associated with one. Framing says so by its own sketch plane.
        if (placement is { OnWorkPlane: true, HostId: > 0 and var planeHost } && element.CategoryId != (int)BuiltInCategory.OST_StructuralFraming
            && _document.GetElement(planeHost) is { SketchPlaneDatumId: -1 } free && RecordClass(free) == "SketchPlane"
            && !parameters.Exists(parameter => parameter is { Id: (int)BuiltInParameter.SKETCH_PLANE_PARAM, Value: string }))
            yield return ((int)BuiltInParameter.SKETCH_PLANE_PARAM, "Work Plane", "<not associated>");

        // Only the categories whose values were compared with Revit's.
        var category = (BuiltInCategory)(CompactHeaderCategory.Of(element) ?? element.CategoryId ?? 0);
        bool hasBoth = category is BuiltInCategory.OST_Casework or BuiltInCategory.OST_Furniture or BuiltInCategory.OST_GenericModel
            or BuiltInCategory.OST_LightingFixtures or BuiltInCategory.OST_MechanicalEquipment or BuiltInCategory.OST_PlumbingFixtures
            or BuiltInCategory.OST_SpecialityEquipment;
        // The instance's own offset is its origin, in the frame of its host; a curve driven one stores it instead. An instance
        // whose driver was not decoded gives neither.
        if ((hasBoth || category is BuiltInCategory.OST_Doors or BuiltInCategory.OST_Windows or BuiltInCategory.OST_ElectricalEquipment
                or BuiltInCategory.OST_Entourage or BuiltInCategory.OST_Parking or BuiltInCategory.OST_Planting)
            && IsListed(element, (int)BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM, hasListedLevel: false)
            && (element.FamilyCurveDriver == FamilyCurveDriverKind.Generic ? placement.Elevation
                : placement.CurveDriverIsNull ? element.InstanceOriginZ : null) is { } own
            && IsSetLength(own) && Length(own) is { } offset)
            yield return ((int)BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM, null, offset);

        // Listed for a family with a fixed elevation, else where an offset or a sill is possible. A value the instance stores stays.
        // Planting was compared only on a toposurface, and there no other category was.
        // Not electrical equipment: the rule holds for one file of Revit 2022 and not for another.
        if ((hasBoth || category == BuiltInCategory.OST_Planting && placement.HostId is > 0 and var ground
                && _document.GetElement(ground) is { } surface && RecordClass(surface) == "SiteSurface")
            && placement.CurveDriverIsNull && family.UnhostedFamilyIsInPlace != true
            && (family.FamilyElevationIsFixed || family.FamilyInstancesHaveHostOffset == true || family.FamilyInstancesHaveSill == true)
            && !parameters.Exists(parameter => parameter.Id == (int)BuiltInParameter.INSTANCE_ELEVATION_PARAM && IsStored(parameter))
            && ElevationFromLevel(element, placement, family) is { } feet && IsSetLength(feet) && Length(feet) is { } elevation)
            yield return ((int)BuiltInParameter.INSTANCE_ELEVATION_PARAM, null, elevation);
    }

    /// <summary>Whether a placement length is one Revit stores: the unset sentinel of a double is 1e30, a finite number, and a
    /// non-finite value is no length either. The same bound as <c>Parameter.HasRevitValue</c>.</summary>
    private static bool IsSetLength(double feet) => Math.Abs(feet) < 1e29;

    private static double? WorldOriginZ(Element element) =>
        element.Transform?.Origin is { Length: 3 } origin ? origin[2] : element.PlacementOriginZ;

    private double? ElevationFromLevel(Element element, InstancePlacement placement, Element family)
    {
        // On a work plane without a level it is the height of the origin above the schedule level, whatever the plane belongs to.
        if (placement is { LevelId: <= 0, ScheduleLevelId: int scheduleLevel and > 0, OnWorkPlane: true })
            return WorldOriginZ(element) is { } z && Elevation(scheduleLevel) is { } scheduled ? z - scheduled : null;
        // The host decides first: an unread or unresolved host gives nothing, and a host that is not a level keeps its own offset.
        if (placement.HostId is not int hostId) return null;
        var host = hostId > 0 ? _document.GetElement(hostId) : null;
        if (hostId > 0 && host is null) return null;
        // An unread level is not known to be none either.
        if (placement.LevelId is not int levelId) return null;
        if (host is { CategoryId: not (int)BuiltInCategory.OST_Levels })
        {
            // On the work plane of a level the origin is stored from that level.
            if (levelId <= 0)
                return placement is { OnWorkPlane: true, ScheduleLevelId: <= 0 } && RecordClass(host) == "SketchPlane"
                    && host.SketchPlaneDatumId is int datum && _document.GetElement(datum) is { CategoryId: (int)BuiltInCategory.OST_Levels }
                        ? element.InstanceOriginZ : null;
            return RecordClass(host) switch
            {
                // On a floor the origin is stored from the top the floor's own offset gives; offset and level must both be stored.
                "Floor" when host.ParameterById((int)BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM) is { HasRevitValue: true, Value: double shift } offset
                    && IsStored(offset) && IsSetLength(shift)
                    && host.ParameterById((int)BuiltInParameter.LEVEL_PARAM) is { HasRevitValue: true, Value: int level } levelParameter && IsStored(levelParameter)
                    && level == levelId => shift + element.InstanceOriginZ,
                // On a toposurface the stored origin is measured from the surface, so the placement's own height is taken.
                // Only planting was compared there.
                "SiteSurface" when (BuiltInCategory)(CompactHeaderCategory.Of(element) ?? element.CategoryId ?? 0) == BuiltInCategory.OST_Planting => WorldOriginZ(element) is { } top && Elevation(levelId) is { } ground ? top - ground : null,
                // An instance in a wall keeps its elevation above the level of the wall.
                "SWall" when family.FamilyInstancesHaveSill == true => placement.Elevation,
                _ => null,
            };
        }
        // Without a level it is the height of the origin, unless the schedule names one; with one, the origin is the height.
        if (levelId <= 0) return placement.ScheduleLevelId is <= 0 ? element.InstanceOriginZ : null;
        return element.InstanceOriginZ;
    }

    /// <summary>What a wall, floor, roof or ceiling type shows of its stored fields, compound structure and layer materials.</summary>
    private IEnumerable<(int Id, string Text)> HostTypeValues(Element type, string? recordClass)
    {
        bool wall = recordClass == "BasicWallType", floor = recordClass == "FloorAttributes";
        // The width of a wall is the one read from its own record: a vertically compound wall's layers do not add up to it.
        // Where that width is not verified, no width is listed.
        if (wall && type.ValidatedBasicWallTypeWidthFeet is double wallFeet && IsSetLength(wallFeet))
            yield return ((int)BuiltInParameter.WALL_ATTR_WIDTH_PARAM, Number(wallFeet * 304.8, "mm"));
        if (recordClass == "CompoundCeilingType" && type.SceneCeilingTypeThicknessFeet is double ceilingFeet && IsSetLength(ceilingFeet))
            yield return ((int)BuiltInParameter.CEILING_THICKNESS, Number(ceilingFeet * 304.8, "mm"));
        if (type.SerializedHostTypeFields is not { } fields || fields.Layers is not { } layers) yield break;
        int? thickness = recordClass switch
        {
            "FloorAttributes" => (int)BuiltInParameter.FLOOR_ATTR_DEFAULT_THICKNESS_PARAM,
            "RoofAttributes" => (int)BuiltInParameter.ROOF_ATTR_DEFAULT_THICKNESS_PARAM,
            _ => null,
        };
        // A layer whose width is unset adds no thickness; the other rows below do not depend on it.
        if (thickness is int id && layers.All(layer => IsSetLength(layer.Width)))
            yield return (id, Number(layers.Sum(layer => layer.Width) * 304.8, "mm"));

        yield return ((int)BuiltInParameter.COARSE_SCALE_FILL_PATTERN_COLOR, fields.Color.ToString(CultureInfo.InvariantCulture));
        // A pattern without line grids is the solid fill, which Revit shows by this text whatever its name.
        if (_document.RawData.FillPatterns?.TryGetValue(fields.PatternId, out var pattern) == true)
            yield return ((int)BuiltInParameter.COARSE_SCALE_FILL_PATTERN_ID_PARAM, pattern.Grids.Count == 0 ? "<Solid fill>" : pattern.Name);
        else if (_document.RawData.FillPatternCaptions?.GetValueOrDefault(fields.PatternId) is { Length: > 0 } caption)
            yield return ((int)BuiltInParameter.COARSE_SCALE_FILL_PATTERN_ID_PARAM, caption);
        // Only the numbers seen with their text in Revit's output.
        if (wall && fields.EndCap is 0 or 1)
            yield return ((int)BuiltInParameter.WRAPPING_AT_ENDS_PARAM, fields.EndCap == 0 ? "None" : "Exterior");
        if (wall && fields.OpeningWrapping is 0 or 3)
            yield return ((int)BuiltInParameter.WRAPPING_AT_INSERTS_PARAM, fields.OpeningWrapping == 0 ? "Do not wrap" : "Both");
        if ((wall || floor) && fields.StructuralLayer is int index && index >= -1 && index < layers.Length
            && (index < 0 || layers[index].Material < 0 ? "<By Category>" : NameOfReference(layers[index].Material)) is { } material)
            yield return ((int)BuiltInParameter.STRUCTURAL_MATERIAL_PARAM, material);
        if (fields.Absorptance is double absorptance)
            yield return ((int)BuiltInParameter.ANALYTICAL_ABSORPTANCE, Number(absorptance, ""));
        if (fields.Roughness is int roughness)
            yield return ((int)BuiltInParameter.ANALYTICAL_ROUGHNESS, roughness.ToString(CultureInfo.InvariantCulture));

        if (ThermalValues(layers) is not var (resistance, mass)) yield break;
        yield return ((int)BuiltInParameter.ANALYTICAL_THERMAL_RESISTANCE, Number(resistance, "(m²·K)/W"));
        // Revit shows no transmittance for a type without any resistance.
        yield return ((int)BuiltInParameter.ANALYTICAL_HEAT_TRANSFER_COEFFICIENT, Number(resistance > 0 ? 1 / resistance : 0, "W/(m²·K)"));
        if (mass is double capacity) yield return ((int)BuiltInParameter.ANALYTICAL_THERMAL_MASS, Number(capacity / 1000, "kJ/(m²·K)"));
    }

    /// <summary>The resistance (m²·K/W) and heat capacity (J/(m²·K)) of the layers whose material has a thermal asset; the others add
    /// nothing. Null when the assets cannot be told: a layer by category, a material that is not read or has two, a bad number. A file
    /// of the newer layout does not give the assets of its materials.</summary>
    private (double Resistance, double? Mass)? ThermalValues((double Width, int Material)[] layers)
    {
        // Other layouts may omit asset references silently; the saving year does not say which layout was read.
        if (!_document.RawData.MaterialAssetsComplete || layers.Length == 0) return null;
        double resistance = 0, mass = 0;
        bool hasMass = true;
        foreach (var (width, id) in layers)
        {
            if (_document.GetElement(id) is not { CategoryId: (int)BuiltInCategory.OST_Materials } material) return null;
            // An asset the read does not hold may be the thermal one: the absence of a thermal asset is known only when every reference is read.
            var references = (material.References ?? []).Distinct().Select(_document.GetElement).ToList();
            if (references.Exists(asset => asset is null)) return null;
            // Only a thermal asset has an emissivity. A property set without one may still be it, its values unread, unless the file
            // says it is of the structural kind.
            var assets = references.Where(asset =>
                asset!.CategoryId == PropertySetCategory
                && (asset.PropertySetType != StructuralPropertySet || HasEmissivity(asset))).Take(2).ToList();
            if (assets.Count == 0) continue;
            if (assets.Count > 1 || !HasEmissivity(assets[0]!)) return null;
            // A value counts only when Revit stores it: the unset sentinel of a double is a finite number too.
            double? Asset(BuiltInParameter parameter) =>
                assets[0]!.ReadParameters.FirstOrDefault(p => p.Id == (int)parameter) is { HasRevitValue: true, Value: double v } && double.IsFinite(v) && v > 0 ? v : null;
            if (Asset(BuiltInParameter.PHY_MATERIAL_PARAM_THERMAL_CONDUCTIVITY) is not double conductivity) return null;
            // An unset width would give a huge resistance; without it the resistance and the mass are not known.
            if (!IsSetLength(width)) return null;
            // Feet over W/(m·K)/0.3048 is m²·K/W; feet times the stored density and specific heat is J/(m²·K).
            resistance += width / conductivity;
            if (Asset(BuiltInParameter.PHY_MATERIAL_PARAM_STRUCTURAL_DENSITY) is double density
                && Asset(BuiltInParameter.PHY_MATERIAL_PARAM_STRUCTURAL_SPECIFIC_HEAT) is double heat)
                mass += width * density * heat;
            else hasMass = false;
        }
        return (resistance, hasMass ? mass : null);
    }

    private const int PropertySetCategory = -2000924;
    // PropertySetElement.m_propertySetType of a structural asset; a thermal one stores 2.
    private const int StructuralPropertySet = 1;

    private static bool HasEmissivity(Element asset) =>
        asset.ReadParameters.Any(p => p.Id == (int)BuiltInParameter.THERMAL_MATERIAL_PARAM_EMISSIVITY);
}
