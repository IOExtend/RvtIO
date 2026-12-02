using System.Globalization;
using RvtIO.Meshes;
using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>The model of a family loaded into another, once it reproduces what its document stores: the model, the formulas and
/// size tables that give its parameters, and the numbers the only type of the loaded family stores.</summary>
internal sealed class NestedShape
{
    internal required LoadedFamily Link { get; init; }

    internal required FamilyModel Model { get; init; }

    internal required FamilyFormulas Formulas { get; init; }

    internal required IReadOnlyDictionary<long, double> TypeValues { get; init; }
}

/// <summary>A placed instance of a loaded family solved for the values of a type of the host: the variables of the loaded family
/// and the point of the host the instance stands at.</summary>
internal sealed record NestedSolution(NestedShape Shape, double[] Positions, double[] Origin);

/// <summary>Computes the shape of an instance of a family loaded into the family: the loaded family is solved for the parameters
/// that the host's type gives it through the associations of the instance, and its faces are placed where the instance stands.
/// Anything the code does not know how to do is refused, never approximated.</summary>
internal static class FamilyNested
{
    private const double Tolerance = 1e-9;

    /// <summary>The loaded family as a model, or why it is not computed. The loaded family must have one type and only forms that
    /// are always shown, and what it stores of its forms and its parameters must be reproduced by the model and by its
    /// formulas; a loaded family with more than that is refused until it is read.</summary>
    internal static (NestedShape? Shape, RvtFamilyRefusal? Refusal) Prepare(NestedFamilyData nested, RevitFileInfo info)
    {
        string family = nested.Link.OwnerId.ToString(CultureInfo.InvariantCulture);
        (NestedShape?, RvtFamilyRefusal?) No(string code, string detail) => (null, new(code, $"nested family {family}: {detail}"));
        var data = nested.Data;
        if (data.Types is not { Types.Count: 1 } types)
            return No("unsupported-construct", data.Types == null ? data.TypesError ?? "no types read" : $"{data.Types.Types.Count} types");
        if (data.Records is not { } records) return No("unrecognized-reference", "its records are not read");
        var (listed, hidden, gaps) = ElementMeshes.FamilyElements(info, data);
        if (gaps.Length > 0) return No("unsupported-construct", "incomplete: " + string.Join(", ", gaps));
        if (hidden.Count > 0) return No("unsupported-construct", "forms that a parameter hides");
        var (model, refusal) = FamilyModelBuilder.Build(records);
        if (model == null) return No(refusal!.Code, refusal.Detail);
        if (model.Revolutions.Count > 0 || model.Combinations.Count > 0 || model.Placements.Count > 0)
            return No("unsupported-construct", "revolutions, combinations or instances of its own");
        if (model.Extrusions.Any(extrusion => extrusion.VisibilityParameterId != null || extrusion.MaterialParameterId != null))
            return No("unsupported-construct", "forms with a visibility or a material parameter");
        if (!listed.Select(item => item.Element.Id).Order().SequenceEqual(model.Extrusions.Select(extrusion => extrusion.ElementId).Order()))
            return No("saved-state-mismatch", "the forms of its type");

        var saved = ElementMeshes.ValuesOf(types.Types[types.CurrentIndex]);
        var stored = new Dictionary<int, IReadOnlyList<GeoFace>>();
        foreach (var (element, body) in listed)
        {
            if (body == null || body.PlacedSymbolBox || body.UnresolvedSymbol || body.UntriangulatedFaces > 0
                || body.GhostNodes is { Count: > 0 }) continue;
            bool dropUntaken = ElementMeshes.DropsUntakenNodes(body.Faces, false);
            stored[element.Id] = body.Faces.Where(face => !dropUntaken || face.GeometryNode >= 0).ToList();
        }
        var (matched, mismatch) = FamilySavedState.Match(model, saved,
            (extrusion, key) => extrusion.Materials.GetValueOrDefault(key), stored);
        if (matched == null) return No(mismatch!.Code, mismatch.Detail);
        if (nested.Formulas.CheckStored() is { } wrong) return No("unsupported-construct", "formulas: " + wrong);
        return (new NestedShape { Link = nested.Link, Model = model, Formulas = nested.Formulas, TypeValues = saved }, null);
    }

    /// <summary>The loaded family solved for the instance <paramref name="placement"/> at the values of a type of the host
    /// (<paramref name="hostValues"/>) and the positions of the host (<paramref name="hostPositions"/>). A parameter of the loaded
    /// family that the instance or its symbols associate with a host parameter takes the value of that parameter; every other one
    /// is what the type of the loaded family stores, or what its formulas give from those.</summary>
    internal static (NestedSolution? Solution, RvtFamilyRefusal? Refusal) Solve(NestedShape shape, FamilyPlacement placement,
        FamilyRecords host, IReadOnlyDictionary<long, double> hostValues, IReadOnlyList<double> hostPositions)
    {
        (NestedSolution?, RvtFamilyRefusal?) No(string code, string detail) => (null, new(code, detail));
        string instance = placement.ElementId.ToString(CultureInfo.InvariantCulture);
        if (!IsRotation(placement.Basis)) return No("unsupported-construct", $"instance {instance} is not placed by a rotation or a mirror");

        var associations = host.Associations.Where(association => association.ElementId == placement.ElementId).ToList();
        foreach (int id in new[] { placement.SymbolId, placement.MasterSymbolId }.Distinct())
            associations.AddRange(host.Symbols!.Single(symbol => symbol.Id == id).Associations);
        var input = new Dictionary<long, double>();
        foreach (var association in associations.Distinct())
        {
            string parameter = association.FamilyParameterId.ToString(CultureInfo.InvariantCulture);
            if (!hostValues.TryGetValue(association.FamilyParameterId, out double value)) return No("underdetermined", parameter);
            // A parameter of the host that chooses the type of the loaded family gives the element the instance is of.
            if (association.ElementPropertyId == -1)
            {
                if (value != placement.SymbolId && value != placement.MasterSymbolId)
                    return No("unsupported-construct", $"parameter {parameter} chooses another type for instance {instance}");
                continue;
            }
            if (!shape.Link.HostToNested.TryGetValue(association.ElementPropertyId, out long target))
                return No("unrecognized-reference", $"association {association.ElementPropertyId} of instance {instance}");
            if (input.TryGetValue(target, out double known) && known != value)
                return No("unsupported-construct", $"two parameters of the host give parameter {target} of the loaded family");
            input[target] = value;
        }

        var reporting = shape.Formulas.Reporting;
        double? Given(long id) => input.TryGetValue(id, out double value) ? value
            : !reporting.Contains(id) && shape.TypeValues.TryGetValue(id, out double stored) ? stored : null;
        var (values, refusal) = shape.Formulas.Evaluate(Given);
        if (values == null) return (null, refusal);
        var solution = FamilySolver.Solve(shape.Model, values);
        if (solution.Positions is not { } positions) return (null, solution.Refusal);
        if (FamilyContourChecks.Check(shape.Model, positions, values) is { } degenerate) return (null, degenerate);
        return (new NestedSolution(shape, positions, [.. placement.Origin.Select(variable => hostPositions[variable])]), null);
    }

    /// <summary>The faces of the loaded family in the frame of the host, for each form and face of its model: the point of
    /// the loaded family <c>p</c> stands at <c>origin + Σ p[c]·basis[c]</c>. A mirror turns the corners of a face the other
    /// way round. <paramref name="facetsPerTurn"/> is as in <see cref="FamilyExtrusionBuilder.Faces"/>.</summary>
    internal static List<(int ElementId, FamilyFaceKey Key, GeoFace Face)> Faces(NestedSolution solution, FamilyPlacement placement,
        int facetsPerTurn = 0)
    {
        var basis = placement.Basis;
        bool mirrored = Determinant(basis) < 0;
        double[] Direction(double[] local) => [.. Enumerable.Range(0, 3).Select(axis => Enumerable.Range(0, 3).Sum(c => local[c] * basis[c][axis]))];
        double[] Point(double[] local) => [.. Direction(local).Select((value, axis) => solution.Origin[axis] + value)];
        List<double[]> Ring(IEnumerable<double[]> corners)
        {
            var ring = corners.Select(Point).ToList();
            if (mirrored) ring.Reverse();
            return ring;
        }

        var faces = new List<(int, FamilyFaceKey, GeoFace)>();
        foreach (var extrusion in solution.Shape.Model.Extrusions)
        {
            var keys = new List<FamilyFaceKey>();
            var built = FamilyExtrusionBuilder.Faces(extrusion, solution.Positions, key =>
            {
                keys.Add(key);
                return 0;
            }, facetsPerTurn);
            foreach (var (face, key) in built.Zip(keys))
            {
                var outer = Ring(face.OuterVertices!);
                faces.Add((extrusion.ElementId, key, new GeoFace(outer[0], Direction(face.Normal))
                {
                    OuterVertices = outer,
                    InnerVertices = face.InnerVertices?.Select(hole => Ring(hole)).ToList(),
                }));
            }
        }
        return faces;
    }

    private static double Determinant(double[][] b) =>
        b[0][0] * (b[1][1] * b[2][2] - b[1][2] * b[2][1]) - b[0][1] * (b[1][0] * b[2][2] - b[1][2] * b[2][0])
        + b[0][2] * (b[1][0] * b[2][1] - b[1][1] * b[2][0]);

    /// <summary>Whether the three vectors are unit vectors at right angles: a placement by a rotation or a mirror.</summary>
    private static bool IsRotation(double[][] b) => b.Length == 3 && b.All(vector => vector.Length == 3)
        && Enumerable.Range(0, 3).All(i => Enumerable.Range(0, 3).All(j =>
            Math.Abs(Enumerable.Range(0, 3).Sum(axis => b[i][axis] * b[j][axis]) - (i == j ? 1 : 0)) <= Tolerance));
}
