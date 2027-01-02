using RvtIO.BuiltIns;
using RvtIO.Geometry;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Scene;

// Values of structural framing members: the elevations of a level one, the length of the solid and what is stored for each end.
internal sealed partial class SceneParameters
{
    private IEnumerable<(int Id, string? Caption, string Text)> FramingValues(Element element, string? recordClass, List<Parameter> parameters)
    {
        if (recordClass != "FamilyInstance" || element.CategoryId != (int)BuiltInCategory.OST_StructuralFraming) yield break;

        // Revit gives a sloped member no elevation. The difference left in a level one is noise of the stored doubles.
        // Elevations are measured from the project base point, and only one at zero was compared.
        if (Release is 2022 or 2027 && element.CurveDriverLineZ is var (startZ, endZ) && Math.Abs(endZ - startZ) <= 1e-6
            && _document.RawData.ProjectBasePointElevationFeet is double baseZ && Math.Abs(baseZ) <= 1e-9)
        {
            var bounds = ElementBuilder.GeometryBox(element);
            bool validBounds = GeometryValidation.BoundsAreValid(bounds);
            foreach (var (id, caption, bound) in new[]
            {
                (BuiltInParameter.STRUCTURAL_ELEVATION_AT_TOP, "Elevation at Top", 5),
                (BuiltInParameter.STRUCTURAL_ELEVATION_AT_BOTTOM, "Elevation at Bottom", 2),
            })
            {
                double? elevation = parameters.Find(parameter => parameter.Id == (int)id
                    && parameter is { HasRevitValue: true, StorageType: StorageType.Double })?.Value as double?
                    ?? (validBounds ? bounds![bound] : null);
                if (elevation is double known && IsSetLength(known) && Length(known) is { } text)
                    yield return ((int)id, caption, text);
            }
        }

        // The level of the drive curve, else of the plane the member is on, else the one level it regenerates from
        // (its own or its joist system's). The offsets are the heights of the drive line's ends above it.
        if (Release is 2022 or 2027 && ReferenceLevel(element) is { } referenceLevel)
        {
            if (!parameters.Exists(IsStoredReferenceLevel)
                && NameOfReference(referenceLevel) is { } levelName)
                yield return ((int)BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM, "Reference Level", levelName);
            // A brace lists no offsets. Don't derive offsets from a different level than the stored reference.
            if (element.NativeStructuralType is { } kind && kind != BraceType
                && !parameters.Exists(parameter => IsStoredReferenceLevel(parameter)
                    && (parameter is not { HasRevitValue: true, StorageType: StorageType.ElementId, Value: int id } || id != referenceLevel))
                && Elevation(referenceLevel) is { } height)
            {
                var (lineStart, lineEnd) = element.CurveDriverEndZ;
                if (lineStart - height is { } fromStart && Length(fromStart) is { } startOffset)
                    yield return ((int)BuiltInParameter.STRUCTURAL_BEAM_END0_ELEVATION, "Start Level Offset", startOffset);
                if (lineEnd - height is { } fromEnd && Length(fromEnd) is { } endOffset)
                    yield return ((int)BuiltInParameter.STRUCTURAL_BEAM_END1_ELEVATION, "End Level Offset", endOffset);
            }
        }

        static bool IsStoredReferenceLevel(Parameter parameter) =>
            parameter.Id == (int)BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM && IsStored(parameter);

        // Revit cuts a member a structural connection joins by the fabrication of the connection, which the solid here lacks.
        // Compared in Revit 2022 and 2027; the justification of each end in 2022 only.
        // An independent justification with unequal ends tilts the solid against the drive line.
        bool sameEnds = Release == 2022 && element.FramingEnds is var (first, last)
            && first is { YJustification: not null, ZJustification: not null, YOffset: double yOffset, ZOffset: double zOffset }
            && IsSetLength(yOffset) && IsSetLength(zOffset)
            && (first.YJustification, first.ZJustification, first.YOffset, first.ZOffset)
                == (last.YJustification, last.ZJustification, last.YOffset, last.ZOffset);
        if (Release is 2022 or 2027 && _document.RawData.ConnectedMembers is { } connected && !connected.Contains(element.Id)
            && ElementBuilder.FramingSolidLength(element, sameEnds) is { } solid && Length(solid) is { } cut)
            yield return ((int)BuiltInParameter.STRUCTURAL_FRAME_CUT_LENGTH, "Cut Length", cut);

        // The fields of the ends were compared in Revit 2022 only.
        if (Release != 2022 || element.FramingEnds is not var (start, end)) yield break;

        bool independent = parameters.Exists(parameter => parameter is { Id: (int)BuiltInParameter.YZ_JUSTIFICATION, Value: 1 } && IsStored(parameter));
        foreach (var (stored, z, isStart) in new[] { (start, element.CurveDriverEndZ.StartZ, true), (end, element.CurveDriverEndZ.EndZ, false) })
        {
            if (independent)
                foreach (var (id, caption, value, choices) in new[]
                {
                    (isStart ? BuiltInParameter.START_Y_JUSTIFICATION : BuiltInParameter.END_Y_JUSTIFICATION, "y Justification", stored.YJustification, BuiltInParameter.Y_JUSTIFICATION),
                    (isStart ? BuiltInParameter.START_Z_JUSTIFICATION : BuiltInParameter.END_Z_JUSTIFICATION, "z Justification", stored.ZJustification, BuiltInParameter.Z_JUSTIFICATION),
                })
                    if (value is { } number && Choices.TryGetValue(((int)choices, number), out string? justification))
                        yield return ((int)id, (isStart ? "Start " : "End ") + caption, justification);

            var typeId = (int)(isStart ? BuiltInParameter.STRUCTURAL_BEAM_START_ATTACHMENT_TYPE : BuiltInParameter.STRUCTURAL_BEAM_END_ATTACHMENT_TYPE);
            // 1 is "Distance": a distance along a member, or an elevation above a level.
            if (!parameters.Exists(parameter => parameter.Id == typeId && parameter.Value is 1 && IsStored(parameter))) continue;
            double? aboveLevel = z - Elevation(stored.LevelReference);
            // An elevation is the end's height above the referenced level; a member attached to a member stores distance 0.
            bool onLevel = aboveLevel is { } height && Math.Abs(height - stored.Distance) < 1e-6;
            string side = isStart ? "Start" : "End";
            // A height of zero reads as either kind of attachment, so neither is listed.
            if (onLevel && stored.Distance != 0 && NameOfReference(stored.LevelReference) is { } level && Length(stored.Distance) is { } elevation)
            {
                yield return ((int)(isStart ? BuiltInParameter.STRUCTURAL_ATTACHMENT_START_LEVEL_REFERENCE : BuiltInParameter.STRUCTURAL_ATTACHMENT_END_LEVEL_REFERENCE),
                    side + " Attachment Level Reference", level);
                yield return ((int)(isStart ? BuiltInParameter.STRUCTURAL_ATTACHMENT_START_VALUE_ELEVATION : BuiltInParameter.STRUCTURAL_ATTACHMENT_END_VALUE_ELEVATION),
                    side + " Attachment Elevation", elevation);
            }
            // Where the height above a referenced level is not known, the end can be on it.
            else if (!onLevel && (aboveLevel != null || NameOfReference(stored.LevelReference) == null)
                && stored.Distance == 0 && stored.ReferencedEnd is 0 or 1)
                yield return ((int)(isStart ? BuiltInParameter.STRUCTURAL_BEAM_START_ATTACHMENT_REFCOLUMN_END : BuiltInParameter.STRUCTURAL_BEAM_END_ATTACHMENT_REFCOLUMN_END),
                    side + " of Attachment to Reference Element", stored.ReferencedEnd == 0 ? "Start" : "End");
        }
    }

    private const int BraceType = 2;

    private int? ReferenceLevel(Element element)
    {
        if (element.CurveDriverRefLevelId is > 0 and var curve && IsLevel(curve)) return curve;
        if (element.AssocSketchPlaneId is > 0 and var planeId && _document.GetElement(planeId)?.SketchPlaneDatumId is > 0 and var datum
            && IsLevel(datum)) return datum;
        return element.RegenOnlyParents?.Where(IsLevel).Distinct().Take(2).ToArray() is [var only] ? only : null;

        bool IsLevel(int id) => _document.GetElement(id) is { CategoryId: (int)BuiltInCategory.OST_Levels };
    }
}
