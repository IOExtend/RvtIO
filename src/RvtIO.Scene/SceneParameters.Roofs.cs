using RvtIO.BuiltIns;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Scene;

// Values of roofs, of the slope of sketched floors and of the areas of toposurfaces.
internal sealed partial class SceneParameters
{
    private IEnumerable<(int Id, string? Caption, string Text)> RoofValues(Element element, string? recordClass, List<Parameter> parameters)
    {
        // A toposurface stores that its material is the one of its category. Compared in this release only.
        if (recordClass == "SiteSurface" && Release == 2027 && element.CategoryId == (int)BuiltInCategory.OST_Topography
            && element.ReadParameters.Any(parameter => parameter is { Id: (int)BuiltInParameter.MATERIAL_ID_PARAM, Value: -1 } && IsStored(parameter)))
            yield return ((int)BuiltInParameter.MATERIAL_ID_PARAM, "Material", "<By Category>");

        // Compared in this release only.
        if (recordClass == "SiteSurface" && Release == 2027 && element.CategoryId == (int)BuiltInCategory.OST_Topography
            && TerrainAreas(element.Geometry) is var (projected, surface))
        {
            if (Measure(projected, "autodesk.spec.aec:area") is { } plan) yield return ((int)BuiltInParameter.PROJECTED_SURFACE_AREA, "Projected Area", plan);
            if (Measure(surface, "autodesk.spec.aec:area") is { } area) yield return ((int)BuiltInParameter.SURFACE_AREA, "Surface Area", area);
        }

        if (recordClass is not ("ProfileRoof" or "Roof" or "FaceRoof" or "Floor" or "Ceiling")) yield break;
        // The thickness of a roof or floor is the one of the layers of its type, also where its solids give no quantity.
        // A variable layer takes the thickness of the shape, once the shape of a floor is edited (compared in Revit 2022 only).
        var type = _document.GetTypeElement(element);
        bool variable = type?.SerializedVariableLayerIndex is >= 0 || type?.SerializedHostTypeFields?.VariableLayer is >= 0;
        var stored = _document.RawData.RebarStoredValues?.GetValueOrDefault((uint)element.Id);
        int? edited = stored?.FirstOrDefault(value => value.ParameterId == RebarReader.SlabShapeEdited).Value as int?;
        if (recordClass is "ProfileRoof" or "Roof" or "Floor" && Release is 2022 or 2027 && element.SolidSizes?.Thickness == null
            && type?.SerializedHostTypeFields?.Layers is { Length: > 0 } layers && (!variable || edited == 0 && Release == 2022) && layers.All(layer => IsSetLength(layer.Width))
            && layers.Sum(layer => layer.Width) is > 0 and var width && Length(width) is { } thickness)
            yield return ((int)(recordClass == "Floor" ? BuiltInParameter.FLOOR_ATTR_THICKNESS_PARAM : BuiltInParameter.ROOF_ATTR_THICKNESS_PARAM),
                "Thickness", thickness);

        if (stored == null) yield break;
        // Compared in this release only.
        if (Release == 2022 && element.SolidSizes is { } sizes && edited != null)
        {
            // The body of a shape edited floor of constant thickness is not what Revit measures: it gives the area times the thickness.
            if (sizes.BodyVolume is { } body && (edited == 0 || variable)
                && !HasExactQuantity(element, recordClass, parameters, BuiltInParameter.HOST_VOLUME_COMPUTED)
                && Measure(body, "autodesk.spec.aec:volume") is { } volume)
                yield return ((int)BuiltInParameter.HOST_VOLUME_COMPUTED, "Volume", volume);
            if (edited == 0 && sizes.LevelSpan is var (top, bottom))
            {
                // Each end is judged on its own: a stored elevation stays, and the other end can still be filled from the shape.
                if (!HasExactQuantity(element, recordClass, parameters, BuiltInParameter.STRUCTURAL_ELEVATION_AT_TOP) && Length(top) is { } high)
                    yield return ((int)BuiltInParameter.STRUCTURAL_ELEVATION_AT_TOP, "Elevation at Top", high);
                if (!HasExactQuantity(element, recordClass, parameters, BuiltInParameter.STRUCTURAL_ELEVATION_AT_BOTTOM) && Length(bottom) is { } low)
                    yield return ((int)BuiltInParameter.STRUCTURAL_ELEVATION_AT_BOTTOM, "Elevation at Bottom", low);
            }
        }

        foreach (var value in stored)
        {
            int id = value.ParameterId;
            string? text = (BuiltInParameter)id switch
            {
                // Compared in these releases only. The outline of the solid can hold openings that Revit does not count.
                BuiltInParameter.HOST_PERIMETER_COMPUTED when Release is 2022 or 2027 && value.Value is double around
                    && !HasExactQuantity(element, recordClass, parameters, BuiltInParameter.HOST_PERIMETER_COMPUTED) =>
                    Measure(around, "autodesk.spec.aec:length"),
                // Compared in these releases only; of an extrusion roof and of a roof by face in one of them.
                BuiltInParameter.ROOF_SLOPE when Release is 2022 or 2027 && value.Value is double slope =>
                    Measure(slope, "autodesk.spec.aec:angle"),
                BuiltInParameter.FASCIA_DEPTH_PARAM or BuiltInParameter.ROOF_LEVEL_OFFSET_PARAM or BuiltInParameter.ROOF_UPTO_LEVEL_OFFSET_PARAM
                    or BuiltInParameter.ACTUAL_MAX_RIDGE_HEIGHT_PARAM when value.Value is double length && IsSetLength(length) => Length(length),
                BuiltInParameter.ROOF_EAVE_CUT_PARAM when value.Value is int cut => Choices.GetValueOrDefault((id, cut)),
                BuiltInParameter.ROOF_UPTO_LEVEL_PARAM when value.Value is int level => level == -1 ? "None" : NameOfReference(level),
                BuiltInParameter.EXTRUSION_START_PARAM or BuiltInParameter.EXTRUSION_END_PARAM or BuiltInParameter.ROOF_CONSTRAINT_OFFSET_PARAM
                    when Release == 2022 && value.Value is double length => Length(length),
                BuiltInParameter.ROOF_CONSTRAINT_LEVEL_PARAM when Release == 2022 && value.Value is int level => NameOfReference(level),
                BuiltInParameter.SKETCH_PLANE_PARAM when Release == 2022 && value.Value is int plane => SketchPlaneText(plane),
                BuiltInParameter.FACEROOF_LEVEL_PARAM when Release == 2027 && value.Value is int level => NameOfReference(level),
                // The other choice was not seen.
                BuiltInParameter.ROOF_FACES_LOCATION when Release == 2027 && value.Value is 1 => "Faces at Top of the Roof",
                _ => null,
            };
            if (text != null) yield return (id, id == (int)BuiltInParameter.SKETCH_PLANE_PARAM ? "Work Plane" : null, text);
        }
    }

    /// <summary>The plan and true area, in square feet, of the drawn triangles of a toposurface that face up. Null where a drawn
    /// face is no triangle.</summary>
    internal static (double Projected, double Surface)? TerrainAreas(GeometryData? geometry)
    {
        if (geometry == null) return null;
        bool dropUntaken = geometry.GhostNodes is not { Count: > 0 } && geometry.HasTakenFaceNode;
        double projected = 0, surface = 0;
        foreach (var source in geometry.ReadFaces)
        {
            // Only what the mesh draws is measured.
            var face = source.DisplayFace;
            if (!ElementMeshes.IsDrawnFace(face, dropUntaken)) continue;
            if (face.OuterVertices is not { Count: 3 } v || face.InnerVertices is { Count: > 0 }) return null;
            double ax = v[1][0] - v[0][0], ay = v[1][1] - v[0][1], az = v[1][2] - v[0][2];
            double bx = v[2][0] - v[0][0], by = v[2][1] - v[0][1], bz = v[2][2] - v[0][2];
            double x = ay * bz - az * by, y = az * bx - ax * bz, z = ax * by - ay * bx;
            if (!(z > 0)) continue;
            projected += z / 2;
            surface += Math.Sqrt(x * x + y * y + z * z) / 2;
        }
        return projected > 0 ? (projected, surface) : null;
    }

    /// <summary>The datum a sketch plane lies on, where it is a named reference plane, else that it lies on none.</summary>
    private string? SketchPlaneText(int id)
    {
        if (_document.GetElement(id) is not { SketchPlaneDatumId: int datumId } plane || RecordClass(plane) != "SketchPlane") return null;
        if (datumId == -1) return "<not associated>";
        return _document.GetElement(datumId) is { Name: { Length: > 0 } name } datum && RecordClass(datum) == "RefPlane"
            ? "Reference Plane : " + name : null;
    }
}
