using RvtIO.BuiltIns;

namespace RvtIO.Parsing;

// What a scene lists of roofs and of the slope of sketched floors: fields of their own records and of their sketch lines.
internal static partial class RebarReader
{
    /// <summary>Not a parameter: 1 where the shape of a floor was edited, 0 where it was not.</summary>
    internal const int SlabShapeEdited = int.MinValue;

    /// <summary>A line of a sketch: whether it defines a slope, its angle in radians, whether it is a slope arrow, whether it is a
    /// line of the boundary (it holds a slope and an offset, unlike an arrow or a span direction) and its length in feet.</summary>
    internal readonly record struct SketchSlope(bool Defines, double Angle, bool Arrow, bool Boundary = false, double? Length = null);

    /// <summary>The perimeter Revit gives a sketched floor or ceiling: the lengths of all boundary lines of its sketch, openings drawn
    /// in it included and other openings not. Null where a line was not read or a boundary line has no length.</summary>
    internal static double? PerimeterOf(IEnumerable<SketchSlope?> lines)
    {
        double sum = 0;
        foreach (var read in lines)
        {
            if (read is not { } line) return null;
            if (!line.Boundary) continue;
            if (line.Length is not > 0) return null;
            sum += line.Length.Value;
        }
        return sum > 0 ? sum : null;
    }

    /// <summary>The length of the curve that drives a curve element: the straight line or arc of CurveDriver.m_pCrv on the driver of
    /// CurveElem.m_pCurveDriver, whatever else the element or the driver holds; an arc whose ends have one parameter is the whole
    /// circle. Null without both bounds and a readable line origin and direction or arc radius. The walk needs its queue links.</summary>
    internal static double? DriverCurveLength(WideBlockWalker walker, WideBlockWalker.Walk walk)
    {
        int driver = WideNativeParams.SingleLinkedObject(walk, -1, "m_pCurveDriver");
        int curve = driver >= 0 && walker.IsA(walk.Queue[driver], "CurveDriver")
            ? WideNativeParams.SingleLinkedObject(walk, driver, "m_pCrv") : -1;
        if (curve < 0) return null;
        double? Set(string key)
        {
            foreach (var capture in walk.Captures)
                if (capture.QueueIndex == curve && capture.Key == key && capture.Kind == WideBlockWalker.CaptureKind.Real)
                    return Model.Parameter.IsSetDouble(capture.Real) ? capture.Real : null;
            return null;
        }
        if (Set("GCurve.m_endParams@0") is not double start || Set("GCurve.m_endParams@1") is not double end) return null;
        return walker.Class(walk.Queue[curve])?.Name switch
        {
            "GLine" => LineLength(),
            "GArc" when Set("GArc.m_radius") is > 0 and double radius => radius * (end == start ? 2 * Math.PI : Math.Abs(end - start)),
            _ => null,
        };

        double? LineLength()
        {
            if (Set("GLine.m_origin@0") is not double ox || Set("GLine.m_origin@1") is not double oy || Set("GLine.m_origin@2") is not double oz
                || Set("GLine.m_dirVec@0") is not double dx || Set("GLine.m_dirVec@1") is not double dy || Set("GLine.m_dirVec@2") is not double dz)
                return null;
            // The bounds are parameters, not lengths; the stored direction sets their scale.
            double length = Math.Abs(end - start) * double.Hypot(double.Hypot(dx, dy), dz);
            return length > 0 && double.IsFinite(length) && (Distinct(ox, dx) || Distinct(oy, dy) || Distinct(oz, dz)) ? length : null;

            bool Distinct(double origin, double direction) => origin + start * direction != origin + end * direction;
        }
    }

    /// <summary>The one angle of the lines that define the slope of a sketch. Null without such a line, with lines of different
    /// angles, with a slope arrow, and with a line that was not read (null): none of these has one stored angle.</summary>
    internal static double? SlopeOf(IEnumerable<SketchSlope?> lines)
    {
        double? angle = null;
        foreach (var read in lines)
        {
            // a line that was not read may have another angle
            if (read is not { Arrow: false } line) return null;
            if (!line.Defines) continue;
            if (!Model.Parameter.IsSetDouble(line.Angle) || angle is double first && Math.Abs(first - line.Angle) > 1e-9) return null;
            angle ??= line.Angle;
        }
        return angle is double found && found != 0 ? found : null;
    }

    /// <summary>The CoverType of each cover parameter, of cover settings that are in use; -1 where its faces do not agree on one.</summary>
    internal static List<(int ParamId, int TypeId)> HostCovers(IReadOnlyList<WideBlockWalker.Capture> captures)
    {
        var types = new SortedDictionary<int, long>();
        if (captures.Any(c => c.Key == "CoverSettingsCell.m_active" && c.Integer != 0))
        {
            int? parameter = null;
            foreach (var c in captures)
                if (c.Key == "HostFaceInfo.m_paramId") parameter = (int)c.Integer;
                else if (c.Key == "HostFaceInfo.m_setting" && parameter is int id)
                    types[id] = !types.TryGetValue(id, out long seen) || seen == c.Integer ? c.Integer : -1;
        }
        return types.Where(t => t.Key < 0 && t.Value is -1 or (> 0 and <= int.MaxValue)).Select(t => (t.Key, (int)t.Value)).ToList();
    }

    /// <summary>Voltage, poles and load of the one electrical connector of a family: the family parameter that drives a property
    /// (an ElementId value), else the value the connector itself holds. Empty without exactly one such connector: which one an
    /// instance shows is not known.</summary>
    internal static List<StoredRebarValue> ElectricalConnector(IReadOnlyList<WideBlockWalker.Capture> captures, Func<int, int> parentOf)
    {
        var values = new List<StoredRebarValue>();
        // Domain 2 is electrical.
        var cells = captures.Where(c => c.Key == "ConnectorDataCell.m_domain" && c.Integer == 2).Take(2).ToList();
        if (cells.Count != 1) return values;
        int cell = cells[0].QueueIndex;
        var drivers = new Dictionary<int, int>();
        int property = 0;
        foreach (var c in captures.Where(c => c.QueueIndex == cell))
            if (c.Key == "std::pair< ElementId, ElementId >.first") property = (int)c.Integer;
            else if (c.Key == "std::pair< ElementId, ElementId >.second") drivers[property] = (int)c.Integer;
        // The values of the connector are in the parameter list its cell queues.
        var own = new Dictionary<int, (double Real, int Integer)>();
        int id = 0;
        double real = 0;
        foreach (var c in captures.Where(c => c.QueueIndex >= 0 && c.Key.StartsWith("NamedParam.", StringComparison.Ordinal)
            && parentOf(c.QueueIndex) == cell))
            if (c.Key == "NamedParam.m_value") real = c.Real;
            else if (c.Key == "NamedParam.m_paramId") id = (int)c.Integer;
            else if (c.Key == "NamedParam.m_int") own[id] = (real, (int)c.Integer);
        void Add(BuiltInParameter parameter, Model.StorageType type)
        {
            int key = (int)parameter;
            if (drivers.TryGetValue(key, out int driver)) values.Add(new(key, Model.StorageType.ElementId, driver));
            else if (own.TryGetValue(key, out var held) && Model.Parameter.IsSetDouble(held.Real))
                values.Add(new(key, type, type == Model.StorageType.Integer ? held.Integer : (object)held.Real));
        }
        Add(BuiltInParameter.RBS_ELEC_NUMBER_OF_POLES, Model.StorageType.Integer);
        Add(BuiltInParameter.RBS_ELEC_VOLTAGE, Model.StorageType.Double);
        // One pole puts the load on the first phase.
        Add(BuiltInParameter.RBS_ELEC_APPARENT_LOAD_PHASE1, Model.StorageType.Double);
        return values;
    }

    /// <summary>The roof parameters of a footprint roof that its stores and its cut-off level hold. The element read of some layouts
    /// stops before them.</summary>
    internal static List<StoredRebarValue> FootprintRoofValues(List<StoredRebarValue> stored, List<WideBlockWalker.Capture>? root)
    {
        var values = stored.Where(value => (BuiltInParameter)value.ParameterId is BuiltInParameter.FASCIA_DEPTH_PARAM
            or BuiltInParameter.ROOF_EAVE_CUT_PARAM or BuiltInParameter.ROOF_LEVEL_OFFSET_PARAM
            or BuiltInParameter.ROOF_UPTO_LEVEL_OFFSET_PARAM or BuiltInParameter.ACTUAL_MAX_RIDGE_HEIGHT_PARAM).ToList();
        if (IntegerOf(root, "ProfileRoof.m_upToLevelId") is >= -1 and <= int.MaxValue and long level)
            values.Add(new((int)BuiltInParameter.ROOF_UPTO_LEVEL_PARAM, Model.StorageType.ElementId, (int)level));
        return values;
    }

    /// <summary>The fields an extrusion roof and a roof by face keep their constraints in.</summary>
    internal static List<StoredRebarValue> RoofFieldValues(List<WideBlockWalker.Capture>? root)
    {
        var values = new List<StoredRebarValue>();
        if (root == null) return values;
        void Real(BuiltInParameter parameter, double number)
        {
            // the unset sentinel of a double is a finite number too
            if (Math.Abs(number) < 1e29) values.Add(new((int)parameter, Model.StorageType.Double, number));
        }
        void Level(BuiltInParameter parameter, string field)
        {
            if (IntegerOf(root, field) is > 0 and <= int.MaxValue and long level)
                values.Add(new((int)parameter, Model.StorageType.ElementId, (int)level));
        }
        var depth = root.Where(c => c.Key.StartsWith("Roof.m_extrusionDepth@", StringComparison.Ordinal) && c.Kind == WideBlockWalker.CaptureKind.Real).Select(c => c.Real).ToList();
        if (depth.Count == 2)
        {
            Real(BuiltInParameter.EXTRUSION_START_PARAM, depth[0]);
            Real(BuiltInParameter.EXTRUSION_END_PARAM, depth[1]);
            Level(BuiltInParameter.ROOF_CONSTRAINT_LEVEL_PARAM, "Roof.m_baseLevelId");
            if (RealOf(root, "Roof.m_baseOffset") is double offset) Real(BuiltInParameter.ROOF_CONSTRAINT_OFFSET_PARAM, offset);
        }
        if (IntegerOf(root, "FaceRoof.m_facesOnTop") is long onTop)
        {
            Level(BuiltInParameter.FACEROOF_LEVEL_PARAM, "Element.m_assocLevelId");
            values.Add(new((int)BuiltInParameter.ROOF_FACES_LOCATION, Model.StorageType.Integer, (int)onTop));
        }
        return values;
    }

    /// <summary>A line of a sketch from the captures of its curve element; its length comes from <see cref="DriverCurveLength"/>.</summary>
    internal static SketchSlope SketchSlopeOf(List<WideBlockWalker.Capture> captures)
    {
        long? defines = null;
        double angle = 0;
        bool arrow = false;
        foreach (var capture in captures)
            if (capture.Key == "SlopeOffsetCurveData.m_definingCurve") defines = capture.Integer;
            else if (capture.Key == "SlopeOffsetCurveData.m_angle") angle = capture.Real;
            else if (capture.Key == "SlopeCurveData.m_useAngle") arrow = true;
        return new(defines is not (null or 0), angle, arrow, defines != null);
    }
}
