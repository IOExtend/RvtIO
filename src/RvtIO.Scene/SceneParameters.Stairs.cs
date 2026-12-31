using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Scene;

// The runs and landings of a stair, from their own records and the ones of their stair and type.
internal sealed partial class SceneParameters
{
    private IEnumerable<(int Id, string? Caption, string Text)> StairValues(Element element)
    {
        if (element.SerializedStairRunInput is { } run)
        {
            foreach (var value in PhaseValues(run.CreatedPhaseId, run.DemolishedPhaseId)) yield return value;
            if (run.Numbers is not { } numbers) yield break;
            bool sketched = run.Style == TfBlockDeserializer.StairRunStyle.Sketched;
            // A sketched run has no width, tread depth or location line in Revit, whatever its record keeps.
            Element? stair = _document.GetElement(run.StairsId);
            if (StoredLength(sketched ? 0 : numbers.ActualRunWidth) is { } width)
                yield return ((int)BuiltInParameter.STAIRS_RUN_ACTUAL_RUN_WIDTH, null, width);
            if ((sketched ? 0 : stair?.SerializedActualTreadDepthFeet) is { } depth && StoredLength(depth) is { } tread)
                yield return ((int)BuiltInParameter.STAIRS_RUN_ACTUAL_TREAD_DEPTH, null, tread);
            // Only the straight runs are read as far as the cell that holds the line; 2 is the one number seen.
            if (run.Style == TfBlockDeserializer.StairRunStyle.Straight && run.LocationJustification == 2)
                yield return ((int)BuiltInParameter.STAIRS_RUN_LOCATIONPATH_JUSTFICATION, null, "Run: Right");

            int begin = numbers.BeginWithRiser, end = numbers.EndWithRiser, span = numbers.TopRiserIndex - numbers.BaseRiserIndex;
            if (begin is 0 or 1) yield return ((int)BuiltInParameter.STAIRS_RUN_BEGIN_WITH_RISER, null, begin == 1 ? "Yes" : "No");
            if (end is 0 or 1) yield return ((int)BuiltInParameter.STAIRS_RUN_END_WITH_RISER, null, end == 1 ? "Yes" : "No");
            // Seen: runs that begin with a riser, and sketched ones only without one at the end, which then counts one less.
            if (begin != 1 || end is not (0 or 1) || sketched && end == 1 || span <= 0) yield break;
            int risers = span - (sketched ? 1 : 0);
            // Arithmetic can bring an unset elevation back into the range of a length, so the stored ones are checked.
            double riser = IsSetLength(numbers.BottomElevation) && IsSetLength(numbers.TopElevation)
                ? (numbers.TopElevation - numbers.BottomElevation) / span : double.NaN;
            yield return ((int)BuiltInParameter.STAIRS_RUN_ACTUAL_NUMBER_OF_RISERS, null, Count(risers));
            yield return ((int)BuiltInParameter.STAIRS_RUN_ACTUAL_NUMBER_OF_TREADS, null, Count(risers - end));
            if (StoredLength(riser) is { } riserHeight) yield return ((int)BuiltInParameter.STAIRS_RUN_ACTUAL_RISER_HEIGHT, null, riserHeight);
            if (StoredLength(riser * risers) is { } height) yield return ((int)BuiltInParameter.STAIRS_RUN_HEIGHT, null, height);
            if (StairBase(stair) is not { } floor) yield break;
            double bottom = IsSetLength(numbers.BottomElevation) ? numbers.BottomElevation - floor : double.NaN;
            if (Length(bottom) is { } low) yield return ((int)BuiltInParameter.STAIRS_RUN_BOTTOM_ELEVATION, null, low);
            if (Length(bottom + riser * risers) is { } high) yield return ((int)BuiltInParameter.STAIRS_RUN_TOP_ELEVATION, null, high);
            // Listed for a run that starts at the base of its stair only.
            if (Math.Abs(bottom) < 1e-6 && StoredLength(numbers.ExtendBelowBase) is { } below)
                yield return ((int)BuiltInParameter.STAIRS_RUN_EXTEND_BELOW_RISER_BASE, null, below);
        }
        else if (element.SerializedStairLandingInput is { } landing)
        {
            foreach (var value in PhaseValues(landing.CreatedPhaseId, landing.DemolishedPhaseId)) yield return value;
            if (StairBase(_document.GetElement(landing.StairsId)) is { } floor && IsSetLength(landing.BaseElevation)
                && Length(landing.BaseElevation - floor) is { } height)
                yield return ((int)BuiltInParameter.STAIRS_LANDING_BASE_ELEVATION, null, height);
            // The total thickness of a monolithic landing is the one of its type; only that kind was compared.
            if (_document.GetTypeElement(element)?.SerializedStairLandingType is { Monolithic: true } type && StoredLength(type.Thickness) is { } thickness)
                yield return ((int)BuiltInParameter.STAIRS_LANDING_THICKNESS, null, thickness);
        }
    }

    /// <summary>A stored dimension as a length; none for the unset value of a record, which is a finite number.</summary>
    private static string? StoredLength(double feet) => IsSetLength(feet) ? Length(feet) : null;

    private static string Count(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The elevation a stair starts from: its base level and its offset from it, both stored.</summary>
    private double? StairBase(Element? stair) =>
        stair?.ReadParameters.FirstOrDefault(p => p.Id == (int)BuiltInParameter.STAIRS_BASE_LEVEL_PARAM && IsStored(p))?.Value is int level
        && stair.ReadParameters.FirstOrDefault(p => p.Id == (int)BuiltInParameter.STAIRS_BASE_OFFSET && IsStored(p))?.Value is double offset
        && IsSetLength(offset)
            ? Elevation(level) + offset : null;

    private IEnumerable<(int Id, string? Caption, string Text)> PhaseValues(int? created, int? demolished)
    {
        if (created is > 0 and var phase && NameOfReference(phase) is { } name)
            yield return ((int)BuiltInParameter.PHASE_CREATED, null, name);
        if (demolished == -1) yield return ((int)BuiltInParameter.PHASE_DEMOLISHED, null, "None");
        else if (demolished is > 0 and var gone && NameOfReference(gone) is { } removed)
            yield return ((int)BuiltInParameter.PHASE_DEMOLISHED, null, removed);
    }

    /// <summary>The profile and the material of a gutter, fascia or slab edge type, under the parameters of its category.</summary>
    private IEnumerable<(int Id, string? Caption, string Text)> SweepTypeValues(Element type)
    {
        if (type.SerializedSweepType is not var (profile, material)) yield break;
        (BuiltInParameter Profile, BuiltInParameter Material)? ids = (BuiltInCategory?)type.CategoryId switch
        {
            BuiltInCategory.OST_Gutter => (BuiltInParameter.GUTTER_PROFILE_PARAM, BuiltInParameter.GUTTER_MATERIAL_PARAM),
            BuiltInCategory.OST_Fascia => (BuiltInParameter.FASCIA_PROFILE_PARAM, BuiltInParameter.FASCIA_MATERIAL_PARAM),
            BuiltInCategory.OST_EdgeSlab => (BuiltInParameter.SLAB_EDGE_PROFILE_PARAM, BuiltInParameter.SLAB_EDGE_MATERIAL_PARAM),
            _ => null,
        };
        if (ids is not { } id) yield break;
        if (NameOfFamilyType(profile) is { } name) yield return ((int)id.Profile, null, name);
        if (material > 0 && NameOfReference(material) is { } text) yield return ((int)id.Material, null, text);
    }

    private IEnumerable<(int Id, string? Caption, string Text)> StairTypeValues(Element type)
    {
        if (type.SerializedStairRunType is { } run)
        {
            foreach (var value in Choice(BuiltInParameter.STAIRS_TRISERTYPE_NOSING_PLACEMENT, run.NosingPlacement)) yield return value;
            foreach (var value in Choice(BuiltInParameter.STAIRS_TRISERTYPE_NOSING_PROFILE, run.NosingProfile)) yield return value;
            foreach (var value in Choice(BuiltInParameter.STAIRS_TRISERTYPE_TREAD_PROFILE, run.TreadProfile)) yield return value;
            foreach (var value in Choice(BuiltInParameter.STAIRS_TRISERTYPE_RISER_PROFILE, run.RiserProfile)) yield return value;
            foreach (var value in Material(BuiltInParameter.STAIRS_TRISERTYPE_TREAD_MATERIAL, run.TreadMaterial)) yield return value;
            foreach (var value in Material(BuiltInParameter.STAIRS_TRISERTYPE_RISER_MATERIAL, run.RiserMaterial)) yield return value;
            if (StoredLength(run.TreadThickness) is { } tread) yield return ((int)BuiltInParameter.STAIRS_TRISERTYPE_TREAD_THICKNESS, null, tread);
            if (StoredLength(run.RiserThickness) is { } riser) yield return ((int)BuiltInParameter.STAIRS_TRISERTYPE_RISER_THICKNESS, null, riser);
            if (!run.Monolithic) yield break;
            foreach (var value in Choice(BuiltInParameter.STAIRS_RUNTYPE_UNDERSIDE_SURFACE_TYPE, run.Underside)) yield return value;
            foreach (var value in Material(BuiltInParameter.STAIRS_RUNTYPE_RUN_MATERIAL, run.Material)) yield return value;
            if (StoredLength(run.StructuralDepth) is { } depth) yield return ((int)BuiltInParameter.STAIRS_RUNTYPE_STRUCTURAL_DEPTH, null, depth);
        }
        else if (type.SerializedStairLandingType is { } landing)
        {
            yield return ((int)BuiltInParameter.STAIRS_LANDINGTYPE_USE_SAME_TRISER_AS_RUN, null, landing.SameAsRun ? "Yes" : "No");
            if (!landing.Monolithic) yield break;
            foreach (var value in Material(BuiltInParameter.STAIRS_LANDINGTYPE_LANDING_MATERIAL, landing.Material)) yield return value;
            if (StoredLength(landing.Thickness) is { } thickness) yield return ((int)BuiltInParameter.STAIRS_LANDINGTYPE_THICKNESS, null, thickness);
        }

        IEnumerable<(int, string?, string)> Choice(BuiltInParameter id, int stored)
        {
            if (Choices.TryGetValue(((int)id, stored), out string? text)) yield return ((int)id, null, text);
        }

        // An unset material of a stair was not seen.
        IEnumerable<(int, string?, string)> Material(BuiltInParameter id, int material)
        {
            if (material > 0 && NameOfReference(material) is { } name) yield return ((int)id, null, name);
        }
    }
}
