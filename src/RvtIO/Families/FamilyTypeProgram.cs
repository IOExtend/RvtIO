using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using RvtIO.Meshes;
using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>What a page needs to compute the types of a family itself: the script that computes them and what it reads about one
/// family. The script is the twin of <see cref="ElementMeshes.ComputeShape"/> and of what that uses. Reading the file, building the
/// model, checking the saved type and calculating the formulas of the loaded families stay here.</summary>
internal static class FamilyTypeProgram
{
    public static string Script { get; } = ReadScript();

    /// <summary>The data of a prepared family for the types with the values <paramref name="types"/>, in their order, and the
    /// materials a mesh of those types can have. <paramref name="moved"/> is, in the same order, the refusal of a type that gives
    /// another text than the saved type to an input of a held plane, or that differs from the saved type in a family taken as
    /// saved (<see cref="FamilyPreparation.MovedTexts"/>), which a page does not compute; null or short for none.
    /// <paramref name="stored"/> is the data of the shape the file stores, as this describes it for the same types, and
    /// <paramref name="fromStored"/>, in the same order, whether a type of them is taken from it where the model refuses it
    /// (<see cref="FamilyPreparation.StoredShape"/>).</summary>
    public static (string Data, IReadOnlyList<int> MaterialIds) Describe(FamilyPreparation prepared, FamilyRecords? records,
        IReadOnlyList<IReadOnlyDictionary<long, double>> types, Func<GeoFace, int> materialOf, Func<int, bool> isMaterial,
        double unitsPerFoot, int facetsPerTurn, IReadOnlyList<RvtFamilyRefusal?>? moved = null, string? stored = null,
        IReadOnlyList<bool>? fromStored = null)
    {
        var model = prepared.Model!;
        var nested = prepared.Nested ?? new Dictionary<int, NestedPlacementState>();
        // The shapes of the instances, and of the instances inside a loaded family that holds some.
        var shapes = new List<NestedShape>();
        var collectedShapes = new HashSet<NestedShape>();
        var visited = new HashSet<NestedPlacementState>(ReferenceEqualityComparer.Instance);
        void Collect(NestedPlacementState state)
        {
            // The drawings a parameter that chooses the type of an instance gives it in some type are shapes of the family too.
            // Two placements sharing the saved shape can have different variants.
            if (!visited.Add(state)) return;
            bool firstShape = collectedShapes.Add(state.Shape);
            if (firstShape) shapes.Add(state.Shape);
            foreach (var variant in state.Variants.Values) Collect(variant);
            if (firstShape)
                foreach (var inner in state.Shape.Inner?.Prepared.Nested?.Values ?? []) Collect(inner);
        }
        foreach (var state in nested.Values) Collect(state);
        var forms = model.Extrusions.Select(form => (form.ElementId, form.MaterialParameterId, form.VisibilityParameterId))
            .Concat(model.Revolutions.Select(form => (form.ElementId, form.MaterialParameterId, form.VisibilityParameterId)))
            .Concat(model.Sweeps.Select(form => (form.ElementId, form.MaterialParameterId, form.VisibilityParameterId)))
            .ToList();
        // The parameters that give instances taken from the file their material.
        var finishing = (prepared.Carried?.Values.Select(instance => instance.Material) ?? []).OfType<long>().Distinct().ToList();
        // The parameters of the host a page reads.
        var read = model.Equations.SelectMany(equation => new[] { equation.ParameterId, equation.SlopeParameterId, equation.TrigParameterId })
            .Concat(forms.SelectMany(form => new[] { form.MaterialParameterId, form.VisibilityParameterId }))
            .Concat(model.Placements.SelectMany(placement => new[]
            {
                placement.VisibilityParameterId, placement.Array?.CountParameterId, placement.Turn?.StartParameterId, placement.Turn?.EndParameterId, placement.Turn?.LineParameterId, placement.Leg?.ParameterId, placement.Leg?.LengthParameterId, placement.Leg?.RunParameterId, placement.Leg?.OffLegParameterId, placement.Spin?.ParameterId,
            }))
            .Concat(model.Revolutions.SelectMany(revolution => new[] { revolution.StartAngleParameterId, revolution.EndAngleParameterId }))
            .OfType<long>().Concat(model.VoidCutParameters.Values).Concat(model.Stored.Values.SelectMany(stored => stored.Parameters)).Concat(finishing).Distinct().Order().ToList();

        // The stored face of each face of a form: the material it has without a parameter or the paint no parameter changes, and
        // what gives it one without its own.
        var extrusions = model.Extrusions.ToDictionary(extrusion => extrusion.ElementId);
        var finishes = forms.ToDictionary(form => form.ElementId, form => form.MaterialParameterId);
        var faces = prepared.Faces!.Select(pair =>
        {
            var ((element, key), held) = (pair.Key, pair.Value);
            bool extruded = extrusions.TryGetValue(element, out var extrusion);
            int paint = 0;
            bool painted = extruded && extrusion!.Paint?.TryGetValue(key, out paint) == true;
            int own = painted ? paint
                : extruded ? extrusion!.Materials.GetValueOrDefault(key) : Math.Max(held.RenderStyleId ?? 0, 0);
            int fallback = materialOf(ElementMeshes.Finished(held, null));
            return (Element: element, Key: key, Own: own, Fallback: fallback, Painted: painted,
                Parameter: painted ? null : finishes[element]);
        }).ToList();
        var candidates = faces.SelectMany(face => face.Parameter is long parameter
                ? types.Where(values => values.ContainsKey(parameter)).Select(values => (int)values[parameter])
                : [face.Own])
            .Concat(finishing.SelectMany(parameter => types.Where(values => values.ContainsKey(parameter))
                .Select(values => (int)values[parameter])))
            .Distinct().Where(id => id > 0 && isMaterial(id)).Order().ToList();
        // A face of a loaded family that takes its material from a parameter of that family has the parameter and what gives the
        // face one without a material of its own; every other one has the material of the stored face it is computed for.
        static List<((int ElementId, FamilyFaceKey Face) Key, long? Parameter, int Material, int Fallback)> PlacedFaces(
            NestedPlacementState state, Func<GeoFace, int> materialOf) =>
            [.. state.Stored.Select(face => (face.Key, Parameter: state.FinishOf(face.Key.ElementId, face.Key.Face),
                Material: materialOf(face.Value), Fallback: materialOf(ElementMeshes.Given(face.Value, null))))];
        var placed = nested.ToDictionary(pair => pair.Key, pair => PlacedFaces(pair.Value, materialOf));
        // A parameter that chooses the type of an instance may give it another loaded family: the state it has then. It needs the
        // matched faces of that state, even when its geometry is shared. Write those faces once for all types using it.
        var variantIndexes = new Dictionary<NestedPlacementState, int>(ReferenceEqualityComparer.Instance);
        (NestedPlacementState State, int? Variant, (IReadOnlyDictionary<long, double>? Values, RvtFamilyRefusal? Refusal) Given) Chosen(
            NestedPlacementState state, FamilyPlacement placement, FamilyRecords host, IReadOnlyDictionary<long, double> values)
        {
            var (chosen, standing) = state.For(placement, host, values);
            int? variant = null;
            if (!ReferenceEquals(chosen, state))
            {
                if (!variantIndexes.TryGetValue(chosen, out int index))
                    variantIndexes.Add(chosen, index = variantIndexes.Count);
                variant = index;
            }
            return (chosen, variant, FamilyNested.Values(chosen.Shape, standing, host, values));
        }
        // What the host gives each instance of a loaded family in each type that shows it, or why it gives it nothing.
        var given = types.Select(values => model.Placements
            .Where(placement => nested.ContainsKey(placement.ElementId) && ElementMeshes.IsShown(placement, values))
            .ToDictionary(placement => placement.ElementId,
                placement => Chosen(nested[placement.ElementId], placement, records!, values))).ToList();
        // The instances inside a loaded family that holds some: their stored faces, by the instance and the one inside it.
        IEnumerable<(int Outer, int Inner, NestedPlacementState State)> Insides() => nested.SelectMany(pair =>
            (pair.Value.Shape.Inner?.Prepared.Nested ?? new Dictionary<int, NestedPlacementState>())
                .Select(inside => (Outer: pair.Key, Inner: inside.Key, State: inside.Value)));
        var insidePlaced = Insides().ToDictionary(item => (item.Outer, item.Inner), item => PlacedFaces(item.State, materialOf));
        // What an instance with instances inside it gives each of them in each type, or why it gives nothing: for those that the
        // numbers of the instance show.
        // The instances inside a chosen variant are none: a variant of a computed family holds plain forms only.
        var insideGiven = given.Select(type => Insides().Where(item => type.TryGetValue(item.Outer, out var own) && own.Given.Values != null
                && nested[item.Outer].Shape.Model.Placements.Any(inner => inner.ElementId == item.Inner && ElementMeshes.IsShown(inner, own.Given.Values)))
            .ToDictionary(item => (item.Outer, item.Inner), item => Chosen(item.State,
                nested[item.Outer].Shape.Model.Placements.Single(inner => inner.ElementId == item.Inner),
                nested[item.Outer].Shape.Inner!.Records, type[item.Outer].Given.Values!))).ToList();
        var variantFaces = variantIndexes.OrderBy(pair => pair.Value).Select(pair => PlacedFaces(pair.Key, materialOf)).ToList();
        candidates = candidates.Concat(placed.SelectMany(instance => instance.Value.Where(face => face.Parameter != null)
                .SelectMany(face => given.Select(type => type.TryGetValue(instance.Key, out var item)
                    && item.Variant == null && item.Given.Values != null
                    ? (int)item.Given.Values[face.Parameter!.Value] : 0))))
            .Concat(insidePlaced.SelectMany(instance => instance.Value.Where(face => face.Parameter != null)
                // A drawing variant supplies its own face materials through variantFaces, not the saved state's parameters.
                .SelectMany(face => insideGiven.Select(type => type.TryGetValue(instance.Key, out var item)
                    && item.Variant == null && item.Given.Values != null
                    ? (int)item.Given.Values[face.Parameter!.Value] : 0))))
            // The instances inside a loaded family that are taken from its document have the material of their faces, or take one
            // by a parameter of that family.
            .Concat(shapes.SelectMany(shape => shape.Kept).SelectMany(kept => kept.Instance.Faces.Select(face =>
                materialOf(kept.Finish == null ? face : ElementMeshes.Finished(face, null)))))
            .Concat(given.SelectMany(type => type.Values).Where(item => item.Variant == null && item.Given.Values != null)
                .SelectMany(item => item.State.Shape.Kept.Where(kept => kept.Finish != null && item.Given.Values!.ContainsKey(kept.Finish.Value))
                    .Select(kept => (int)item.Given.Values![kept.Finish!.Value])))
            // The faces of another loaded family take their materials by the parameters of that family.
            .Concat(given.SelectMany(type => type.Values).Concat(insideGiven.SelectMany(type => type.Values))
                .Where(item => item.Variant != null && item.Given.Values != null)
                .SelectMany(item => item.State.Stored.Keys.Select(face => item.State.FinishOf(face.ElementId, face.Face)).OfType<long>()
                    .Select(parameter => (int)item.Given.Values![parameter])))
            .Distinct().Where(id => id > 0 && isMaterial(id)).Order().ToList();
        // An instance taken from the file has its triangles already: a page only moves them. One that takes a material has them
        // by what gives its faces one without, in whose place a page puts that of the type.
        var carried = (prepared.Carried ?? new Dictionary<int, CarriedInstance>()).ToDictionary(pair => pair.Key,
            pair => ElementMeshes.CarriedMeshes(pair.Value, pair.Value.Material == null ? materialOf
                : face => materialOf(ElementMeshes.Finished(face, null)), facetsPerTurn > 0));
        var used = candidates.Concat(faces.Select(face => face.Fallback))
            .Concat(placed.Values.SelectMany(instance => instance.SelectMany(face =>
                face.Parameter == null ? new[] { face.Material } : [face.Fallback])))
            .Concat(insidePlaced.Values.SelectMany(instance => instance.SelectMany(face =>
                face.Parameter == null ? new[] { face.Material } : [face.Fallback])))
            .Concat(carried.Values.SelectMany(instance => instance.Meshes.Select(mesh => mesh.MaterialId)))
            .Concat(model.Frozen.Values.SelectMany(held => held.Select(materialOf)))
            .Concat(model.Combinations.SelectMany(combination => combination.Paint).SelectMany(paint => paint.Regions).Select(region => region.Material))
            .Concat(variantFaces.SelectMany(instance => instance.Select(face => face.Parameter == null ? face.Material : face.Fallback)))
            .Where(id => id > 0).Distinct().Order().ToList();

        var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            Number("scale", unitsPerFoot);
            json.WriteNumber("facets", facetsPerTurn);
            Integers("materials", candidates.Select(id => (long)id));
            json.WritePropertyName("model");
            WriteModel(model);
            if (prepared.MeasurementBaseline is { } baseline)
                Values("measurementInputs", read.Where(baseline.Values.ContainsKey).Select(id => KeyValuePair.Create(id, baseline.Values[id])));
            Integers("elements", prepared.Elements.Select(id => (long)id));
            json.WriteStartObject("faces");
            foreach (var element in faces.GroupBy(face => face.Element))
            {
                json.WriteStartObject(Id(element.Key));
                // A third number marks a painted face.
                foreach (var face in element)
                    Integers(Key(face.Key), face.Painted ? [face.Own, face.Fallback, 1] : [face.Own, face.Fallback]);
                json.WriteEndObject();
            }
            json.WriteEndObject();
            json.WriteStartArray("shapes");
            foreach (var shape in shapes) WriteModel(shape.Model, shape);
            json.WriteEndArray();
            if (variantFaces.Count > 0)
            {
                json.WriteStartArray("variantFaces");
                foreach (var variant in variantFaces) Faces(variant, null);
                json.WriteEndArray();
            }
            json.WriteStartObject("nested");
            foreach (var (id, state) in nested)
            {
                json.WriteStartObject(Id(id));
                json.WriteNumber("shape", shapes.IndexOf(state.Shape));
                Faces(placed[id]);
                // The instances inside it, each as an instance of a loaded family is.
                if (state.Shape.Inner != null)
                {
                    json.WriteStartObject("inner");
                    foreach (var (within, inside) in state.Shape.Inner.Prepared.Nested ?? new Dictionary<int, NestedPlacementState>())
                    {
                        json.WriteStartObject(Id(within));
                        json.WriteNumber("shape", shapes.IndexOf(inside.Shape));
                        Faces(insidePlaced[(id, within)]);
                        json.WriteEndObject();
                    }
                    json.WriteEndObject();
                }
                json.WriteEndObject();
            }
            foreach (var (id, (meshes, failed)) in carried)
            {
                json.WriteStartObject(Id(id));
                if (prepared.Carried![id].Material is long finish) json.WriteNumber("material", finish);
                if (failed > 0) json.WriteNull("meshes");
                else Meshes(meshes);
                json.WriteEndObject();
            }
            json.WriteEndObject();
            json.WriteStartArray("types");
            foreach (var (values, index) in types.Select((values, index) => (values, index)))
            {
                json.WriteStartObject();
                Values("values", read.Where(values.ContainsKey).Select(id => KeyValuePair.Create(id, values[id])));
                if ((prepared.MovedPlane(values) ?? moved?.ElementAtOrDefault(index) ?? prepared.UnstoredCount(values)
                        ?? prepared.UnmadeTurn(values)) is { } untaken)
                    Refusal(untaken);
                if (stored != null && fromStored?.ElementAtOrDefault(index) == true) json.WriteBoolean("fromStored", true);
                json.WriteStartObject("nested");
                foreach (var placement in model.Placements)
                {
                    if (!ElementMeshes.IsShown(placement, values)) continue;
                    json.WriteStartObject(Id(placement.ElementId));
                    if (nested.TryGetValue(placement.ElementId, out var state))
                    {
                        var (chosenState, chosenVariant, (own, refusal)) = given[index][placement.ElementId];
                        // The shape a parameter that chooses the type gives the instance, where it is not the stored one.
                        if (chosenState.Shape != state.Shape) json.WriteNumber("shape", shapes.IndexOf(chosenState.Shape));
                        if (chosenVariant is int other) json.WriteNumber("variant", other);
                        if (own == null) Refusal(refusal!);
                        else
                        {
                            Values("values", ReadBy(chosenState.Shape.Model).Concat(chosenState.Shape.Kept.Select(kept => kept.Finish).OfType<long>())
                                .Distinct().Where(own.ContainsKey).Select(id => KeyValuePair.Create(id, own[id])));
                            // What it gives the instances inside it.
                            if (state.Shape.Inner != null)
                            {
                                json.WriteStartObject("inner");
                                foreach (var ((outer, within), (chosen, variant, (innerValues, innerRefusal))) in insideGiven[index].Where(item => item.Key.Outer == placement.ElementId))
                                {
                                    json.WriteStartObject(Id(within));
                                    // The shape a parameter that chooses the type gives the instance, where it is not the stored one.
                                    if (chosen.Shape != nested[outer].Shape.Inner!.Prepared.Nested![within].Shape)
                                        json.WriteNumber("shape", shapes.IndexOf(chosen.Shape));
                                    if (variant is int alternate) json.WriteNumber("variant", alternate);
                                    if (innerValues == null) Refusal(innerRefusal!);
                                    else Values("values", ReadBy(chosen.Shape.Model)
                                        .Where(innerValues.ContainsKey).Select(id => KeyValuePair.Create(id, innerValues[id])));
                                    json.WriteEndObject();
                                }
                                json.WriteEndObject();
                            }
                        }
                    }
                    else if (!prepared.Carried![placement.ElementId].TakesTheSame(values)) Refusal(prepared.Carried[placement.ElementId].Why);
                    json.WriteEndObject();
                }
                json.WriteEndObject();
                json.WriteEndObject();
            }
            json.WriteEndArray();
            // The shape the file stores, for the types that fall back to it: a program as this one, for the same types.
            if (stored != null)
            {
                json.WritePropertyName("stored");
                json.WriteRawValue(stored);
            }
            json.WriteEndObject();

            // JSON has no number for the values that are not finite: they are written as the text a page reads back as the number.
            void Number(string? name, double value)
            {
                if (name != null) json.WritePropertyName(name);
                if (double.IsFinite(value)) json.WriteNumberValue(value);
                else json.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
            }
            void Integers(string name, IEnumerable<long> values)
            {
                json.WriteStartArray(name);
                foreach (long value in values) json.WriteNumberValue(value);
                json.WriteEndArray();
            }
            // The faces of an instance of a loaded family with the material each has, or the parameter that gives it and what the face has
            // without one.
            void Faces(List<((int ElementId, FamilyFaceKey Face) Key, long? Parameter, int Material, int Fallback)> list, string? name = "faces")
            {
                if (name == null) json.WriteStartObject();
                else json.WriteStartObject(name);
                foreach (var face in list)
                {
                    string key = $"{Id(face.Key.ElementId)} {Key(face.Key.Face)}";
                    if (face.Parameter is long parameter) Integers(key, [parameter, face.Fallback]);
                    else json.WriteNumber(key, face.Material);
                }
                json.WriteEndObject();
            }
            // A list of points, each as three numbers; "normal" holds the one.
            void Ring(string? name, IEnumerable<double[]> points)
            {
                if (name == "normal")
                {
                    json.WritePropertyName(name);
                    json.WriteStartArray();
                    foreach (double value in points.First()) Number(null, value);
                    json.WriteEndArray();
                    return;
                }
                if (name != null) json.WriteStartArray(name);
                else json.WriteStartArray();
                foreach (var point in points)
                {
                    json.WriteStartArray();
                    foreach (double value in point) Number(null, value);
                    json.WriteEndArray();
                }
                json.WriteEndArray();
            }
            void Optional(string name, long? value)
            {
                if (value is long present) json.WriteNumber(name, present);
                else json.WriteNull(name);
            }
            void Values(string name, IEnumerable<KeyValuePair<long, double>> values)
            {
                json.WriteStartObject(name);
                foreach (var (id, value) in values) Number(id.ToString(CultureInfo.InvariantCulture), value);
                json.WriteEndObject();
            }
            void Refusal(RvtFamilyRefusal refusal)
            {
                json.WriteStartObject("refusal");
                json.WriteString("code", refusal.Code);
                json.WriteString("detail", refusal.Detail);
                json.WriteEndObject();
            }
            // Absolute positions need double precision until the page subtracts the instance's centre of rotation.
            // Normals are unit vectors; indices are stored as differences, which repeat in a mesh of small faces.
            void Meshes(IReadOnlyList<TriangleMesh> meshes)
            {
                json.WriteStartArray("meshes");
                foreach (var mesh in meshes)
                {
                    json.WriteStartObject();
                    json.WriteNumber("material", mesh.MaterialId);
                    json.WriteNumber("vertices", mesh.Positions.Length / 3);
                    var steps = new int[mesh.Indices.Length];
                    for (int i = 0; i < steps.Length; i++) steps[i] = mesh.Indices[i] - (i > 0 ? mesh.Indices[i - 1] : 0);
                    var packed = new MemoryStream();
                    using (var gzip = new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true))
                    {
                        gzip.Write(MemoryMarshal.AsBytes<double>(Array.ConvertAll(mesh.Positions, value => value * unitsPerFoot)));
                        gzip.Write(MemoryMarshal.AsBytes<float>(Array.ConvertAll(mesh.Normals, value => (float)value)));
                        gzip.Write(MemoryMarshal.AsBytes<int>(steps));
                    }
                    json.WriteBase64String("triangles", packed.ToArray());
                    json.WriteEndObject();
                }
                json.WriteEndArray();
            }
            void Corners(IEnumerable<FamilyVertex> vertices)
            {
                json.WriteStartArray();
                foreach (var vertex in vertices)
                {
                    json.WriteStartArray();
                    json.WriteNumberValue(vertex.X);
                    json.WriteNumberValue(vertex.Y);
                    json.WriteNumberValue(vertex.Z);
                    json.WriteEndArray();
                }
                json.WriteEndArray();
            }
            void Loops(IReadOnlyList<IReadOnlyList<FamilyVertex>> loops)
            {
                json.WriteStartArray("loops");
                foreach (var loop in loops) Corners(loop);
                json.WriteEndArray();
            }
            void Arcs(IReadOnlyList<IReadOnlyList<FamilyArcSegment?>>? arcs)
            {
                if (arcs == null)
                {
                    json.WriteNull("arcs");
                    return;
                }
                json.WriteStartArray("arcs");
                foreach (var loop in arcs)
                {
                    json.WriteStartArray();
                    foreach (var segment in loop)
                    {
                        if (segment is not { } arc) json.WriteNullValue();
                        else
                        {
                            json.WriteStartArray();
                            foreach (int item in new[] { arc.CenterU, arc.CenterV, arc.Radius, arc.Way, arc.StartQuarter, arc.Quarters, arc.Facets })
                                json.WriteNumberValue(item);
                            // The semi-axis along V of a part of an ellipse.
                            if (arc.RadiusV is int across) json.WriteNumberValue(across);
                            json.WriteEndArray();
                        }
                    }
                    json.WriteEndArray();
                }
                json.WriteEndArray();
            }
            void Extrusion(FamilyExtrusion extrusion)
            {
                json.WriteStartObject();
                json.WriteNumber("id", extrusion.ElementId);
                Loops(extrusion.Loops);
                json.WriteNumber("axis", extrusion.Axis);
                json.WriteNumber("start", extrusion.Start);
                json.WriteNumber("end", extrusion.End);
                Arcs(extrusion.Arcs);
                // The profile at the end of a blend, as the loops of an extrusion are written; an extrusion has none.
                if (extrusion.Blend is { } blend)
                {
                    json.WriteStartObject("blend");
                    Loops([blend.Loop]);
                    Arcs(blend.Arcs == null ? null : [blend.Arcs]);
                    json.WriteBoolean("startInward", blend.StartInward);
                    json.WriteBoolean("endInward", blend.EndInward);
                    if (blend.Steps is { } steps)
                    {
                        json.WriteStartArray("steps");
                        foreach (var step in steps)
                        {
                            json.WriteStartArray();
                            json.WriteBooleanValue(step.OnStart);
                            json.WriteNumberValue(step.Segment);
                            json.WriteNumberValue(step.Apex);
                            json.WriteNumberValue(step.Across);
                            json.WriteEndArray();
                        }
                        json.WriteEndArray();
                    }
                    json.WriteEndObject();
                }
                // The angle a leaning branch is turned back by (FamilyTurnedFrame.Back); only for a form of one.
                if (extrusion.Lean != 0) Number("lean", extrusion.Lean);
                Optional("material", extrusion.MaterialParameterId);
                Optional("visibility", extrusion.VisibilityParameterId);
                json.WriteEndObject();
            }
            // A loaded family that cuts what it is placed on draws nothing: its voids are written apart from its forms, with the
            // variables C# asks the relations to determine for them besides those of its forms (FamilyCutForms).
            void WriteModel(FamilyModel written, NestedShape? cutter = null)
            {
                json.WriteStartObject();
                // The family a shape is of, which a refusal names.
                if (cutter != null) json.WriteNumber("owner", cutter.Link.OwnerId);
                // The form that stands for the face the family is placed on is not drawn (NestedShape.StandIn).
                if (cutter?.StandIn is int standIn) json.WriteNumber("standIn", standIn);
                // The instances inside it that are taken as its document stores them, each with its faces and their material.
                if (cutter?.Kept.ToList() is { Count: > 0 } keeping)
                {
                    json.WriteStartArray("taken");
                    foreach (var (inner, instance, finish) in keeping)
                    {
                        json.WriteStartObject();
                        json.WriteNumber("id", inner.ElementId);
                        Optional("finish", finish);
                        json.WriteStartArray("faces");
                        foreach (var face in ElementMeshes.KeptFaces(instance, facetsPerTurn > 0))
                        {
                            json.WriteStartObject();
                            json.WriteNumber("material", materialOf(finish == null ? face : ElementMeshes.Finished(face, null)));
                            Ring("outer", face.OuterVertices!);
                            if (face.InnerVertices is { } holes)
                            {
                                json.WriteStartArray("inner");
                                foreach (var hole in holes) Ring(null, hole);
                                json.WriteEndArray();
                            }
                            else json.WriteNull("inner");
                            Ring("normal", [face.Normal]);
                            json.WriteEndObject();
                        }
                        json.WriteEndArray();
                        json.WriteEndObject();
                    }
                    json.WriteEndArray();
                }
                json.WriteStartArray("stored");
                foreach (var variable in written.Variables) Number(null, variable.Stored);
                json.WriteEndArray();
                json.WriteStartArray("anchored");
                foreach (var variable in written.Variables) json.WriteBooleanValue(variable.Anchored);
                json.WriteEndArray();
                json.WriteStartArray("equations");
                foreach (var equation in written.Equations)
                {
                    json.WriteStartObject();
                    json.WriteStartArray("terms");
                    foreach (var term in equation.Terms)
                    {
                        json.WriteStartArray();
                        json.WriteNumberValue(term.Variable);
                        json.WriteNumberValue(term.Coefficient);
                        json.WriteEndArray();
                    }
                    json.WriteEndArray();
                    Optional("parameter", equation.ParameterId);
                    json.WriteNumber("sign", equation.Sign);
                    Number("constant", equation.Constant);
                    json.WriteNumber("source", equation.SourceElementId);
                    json.WriteBoolean("weak", equation.IsWeak);
                    if (equation.WorkPlane) json.WriteBoolean("workPlane", true);
                    if (equation.SlopeParameterId is long slope)
                    {
                        json.WriteNumber("slope", slope);
                        json.WriteBoolean("obtuse", equation.SlopeObtuse);
                        if (equation.SlopeFunction != FamilySlopeFunction.Tangent) json.WriteNumber("fn", (int)equation.SlopeFunction);
                    }
                    if (equation.TrigParameterId is long trig)
                    {
                        json.WriteNumber("trig", trig);
                        json.WriteBoolean("sine", equation.TrigSine);
                    }
                    json.WriteBoolean("offset", equation.IsOffset);
                    json.WriteBoolean("mustHold", equation.MustHold);
                    if (equation.Level) json.WriteBoolean("level", true);
                    if (equation.KeepsShape) json.WriteBoolean("keepsShape", true);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                // [first, second, source]: two variables a type may not give one value
                if (written.Apart.Count > 0)
                {
                    json.WriteStartArray("apart");
                    foreach (var apart in written.Apart)
                    {
                        json.WriteStartArray();
                        json.WriteNumberValue(apart.First);
                        json.WriteNumberValue(apart.Second);
                        json.WriteNumberValue(apart.SourceElementId);
                        json.WriteEndArray();
                    }
                    json.WriteEndArray();
                }
                // [[[variable, coefficient]], constant, source], and the variables of the groups that stay, which no guide moves
                if (written.Guides.Count > 0)
                {
                    json.WriteStartArray("guideHeld");
                    foreach (int variable in written.Stays.SelectMany(stay => stay.Variables).Distinct()) json.WriteNumberValue(variable);
                    json.WriteEndArray();
                    json.WriteStartArray("guides");
                    foreach (var guide in written.Guides)
                    {
                        json.WriteStartArray();
                        json.WriteStartArray();
                        foreach (var term in guide.Terms)
                        {
                            json.WriteStartArray();
                            json.WriteNumberValue(term.Variable);
                            json.WriteNumberValue(term.Coefficient);
                            json.WriteEndArray();
                        }
                        json.WriteEndArray();
                        Number(null, guide.Constant);
                        json.WriteNumberValue(guide.SourceElementId);
                        json.WriteEndArray();
                    }
                    json.WriteEndArray();
                }
                // [u, v, centre u, centre v, radius, angle or null, source, and where a span places it: [variable, base, factor]]
                json.WriteStartArray("arcEnds");
                foreach (var end in written.ArcEnds)
                {
                    json.WriteStartArray();
                    foreach (int item in new[] { end.U, end.V, end.CenterU, end.CenterV, end.Radius }) json.WriteNumberValue(item);
                    if (end.Angle is double angle) Number(null, angle);
                    else json.WriteNullValue();
                    json.WriteNumberValue(end.SourceElementId);
                    if (end.Span is { } span)
                    {
                        json.WriteStartArray();
                        json.WriteNumberValue(span.Variable);
                        Number(null, span.Base);
                        Number(null, span.Factor);
                        json.WriteEndArray();
                    }
                    json.WriteEndArray();
                }
                json.WriteEndArray();
                // [u, v of the two ends of the leading side, the same of the side it holds, offset, source]
                if (written.Parallels.Count > 0)
                {
                    json.WriteStartArray("parallels");
                    foreach (var parallel in written.Parallels)
                    {
                        json.WriteStartArray();
                        foreach (int item in parallel.Leader.Concat(parallel.Follower)) json.WriteNumberValue(item);
                        Number(null, parallel.Offset);
                        json.WriteNumberValue(parallel.SourceElementId);
                        json.WriteEndArray();
                    }
                    json.WriteEndArray();
                }
                // What the relations place that something not written here reads (FamilySolver.UsedUnseen).
                if (FamilySolver.UsedUnseen(written) is { Count: > 0 } unseen) Integers("used", unseen.Where(variable => variable >= 0).Order().Select(variable => (long)variable));
                // The places a host may read of a loaded family: one that depends on a choice nothing shows refuses it (FamilyNested.Solve).
                if (cutter != null) Integers("places", written.Places.Values.Distinct().Order().Select(variable => (long)variable));
                // [[variables], element]
                json.WriteStartArray("stays");
                foreach (var stay in written.Stays.Where(stay => !stay.Verified))
                {
                    json.WriteStartArray();
                    json.WriteStartArray();
                    foreach (int variable in stay.Variables) json.WriteNumberValue(variable);
                    json.WriteEndArray();
                    json.WriteNumberValue(stay.ElementId);
                    json.WriteEndArray();
                }
                json.WriteEndArray();
                // [variable]: the places held where they are stored for a type that moves what the places a model
                // leaves free are tied to (FamilySolver.Holds); the document asks for them, a loaded family does not.
                if (cutter == null && FamilySolver.Holds(written) is { Count: > 0 } holds)
                {
                    json.WriteStartArray("holds");
                    foreach (var hold in holds) json.WriteNumberValue(hold.Variable);
                    json.WriteEndArray();
                }
                json.WriteStartArray("extrusions");
                foreach (var extrusion in written.Extrusions) Extrusion(extrusion);
                json.WriteEndArray();
                if (cutter is { IsCutter: true })
                {
                    json.WriteStartArray("voids");
                    foreach (var form in cutter.Voids) Extrusion(form);
                    json.WriteEndArray();
                    Integers("asked", AskedOf(cutter).Select(variable => (long)variable));
                }
                json.WriteStartArray("revolutions");
                foreach (var revolution in written.Revolutions)
                {
                    json.WriteStartObject();
                    json.WriteNumber("id", revolution.ElementId);
                    Loops(revolution.Loops);
                    json.WriteNumber("axis", revolution.Axis);
                    json.WriteNumber("normal", revolution.Normal);
                    json.WriteNumber("axisPosition", revolution.AxisPosition);
                    json.WriteNumber("planePosition", revolution.PlanePosition);
                    // A revolution about an axis that leans: the angle and the place of the axis along it (FamilyRevolution.Lean).
                    if (revolution.Lean != 0)
                    {
                        Number("lean", revolution.Lean);
                        json.WriteNumber("axisAlong", revolution.AxisAlong);
                    }
                    if (revolution.Gaps.Count > 0)
                    {
                        json.WriteStartArray("gaps");
                        foreach (var gap in revolution.Gaps) Corners([gap.First, gap.Second]);
                        json.WriteEndArray();
                    }
                    bool driven = revolution.StartAngleParameterId != null || revolution.EndAngleParameterId != null;
                    if (!revolution.IsWholeTurn || driven)
                    {
                        json.WriteNumber("startAngle", revolution.StartAngle);
                        json.WriteNumber("endAngle", revolution.EndAngle);
                    }
                    // A type turns to the angles these give (FamilyRevolution.TurnedBy); C# refuses one that gives no turn.
                    if (driven)
                    {
                        Optional("startParameter", revolution.StartAngleParameterId);
                        Optional("endParameter", revolution.EndAngleParameterId);
                        json.WriteNumber("sense", revolution.Sense);
                    }
                    Arcs(revolution.Arcs);
                    Optional("material", revolution.MaterialParameterId);
                    Optional("visibility", revolution.VisibilityParameterId);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteStartArray("sweeps");
                foreach (var sweep in written.Sweeps)
                {
                    json.WriteStartObject();
                    json.WriteNumber("id", sweep.ElementId);
                    json.WriteNumber("normal", sweep.Normal);
                    json.WritePropertyName("path");
                    Corners(sweep.Path);
                    json.WriteStartArray("steps");
                    foreach (var step in sweep.Steps)
                    {
                        json.WriteStartArray();
                        json.WriteNumberValue(step.Axis);
                        json.WriteNumberValue(step.Way);
                        json.WriteEndArray();
                    }
                    json.WriteEndArray();
                    json.WriteBoolean("closed", sweep.Closed);
                    json.WriteNumber("on", sweep.On);
                    Loops(sweep.Loops);
                    Arcs(sweep.Arcs);
                    json.WriteStartArray("gaps");
                    foreach (var gap in sweep.Gaps) Corners([gap.First, gap.Second]);
                    json.WriteEndArray();
                    Integers("bends", sweep.Bends.Select(radius => (long)radius));
                    // Per step, the line a leg along no axis lies on and the axes that hold its corners; only for a sweep that has one.
                    if (sweep.Slants.Count > 0)
                    {
                        json.WriteStartArray("slants");
                        foreach (var slant in sweep.Slants)
                        {
                            if (slant == null)
                            {
                                json.WriteNullValue();
                                continue;
                            }
                            json.WriteStartArray();
                            Corners([slant.From, slant.To]);
                            json.WriteNumberValue(slant.HeldStart);
                            json.WriteNumberValue(slant.HeldEnd);
                            if (slant.Own) json.WriteBooleanValue(true);
                            else if (slant.Tangent is { } tangent)
                            {
                                // A leg tangent to a circle: no "own" flag, then the centre, the radius and the side.
                                json.WriteBooleanValue(false);
                                json.WriteStartArray();
                                json.WriteStartArray();
                                json.WriteNumberValue(tangent.Centre.X);
                                json.WriteNumberValue(tangent.Centre.Y);
                                json.WriteNumberValue(tangent.Centre.Z);
                                json.WriteEndArray();
                                json.WriteNumberValue(tangent.Radius);
                                json.WriteNumberValue(tangent.Side);
                                json.WriteEndArray();
                            }
                            json.WriteEndArray();
                        }
                        json.WriteEndArray();
                    }
                    json.WriteBoolean("ringsByRule", sweep.RingsByRule);
                    json.WriteNumber("capsTurned", (int)sweep.CapsTurned);
                    if (sweep.Lean != 0) Number("lean", sweep.Lean);
                    if (sweep.ProfileAt >= 0) json.WriteNumber("profileAt", sweep.ProfileAt);
                    if (sweep.Swing is { } swing)
                    {
                        json.WriteStartObject("swing");
                        json.WriteNumber("angle", swing.Angle);
                        json.WriteNumber("stored", swing.Stored);
                        json.WriteNumber("axis", swing.Axis);
                        json.WriteNumber("factor", swing.Factor);
                        json.WriteEndObject();
                    }
                    if (sweep.CapEdgeCaps is { } caps) Integers("capEdgeCaps", [caps.Start, caps.End]);
                    if (sweep.MaxSegment > 0) Number("maxSegment", sweep.MaxSegment);
                    if (sweep.Turn is { } turn)
                    {
                        json.WriteStartObject("turn");
                        json.WriteNumber("radius", turn.Radius);
                        json.WriteNumber("angle", turn.Angle);
                        json.WriteStartArray("centre");
                        json.WriteNumberValue(turn.Centre.Axis);
                        json.WriteNumberValue(turn.Centre.Way);
                        json.WriteEndArray();
                        if (turn.Mid) json.WriteBoolean("mid", true);
                        json.WriteEndObject();
                    }
                    Optional("material", sweep.MaterialParameterId);
                    Optional("visibility", sweep.VisibilityParameterId);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteStartArray("combinations");
                foreach (var combination in written.Combinations)
                {
                    json.WriteStartObject();
                    json.WriteNumber("id", combination.ElementId);
                    Integers("members", combination.Members.Select(id => (long)id));
                    Integers("voids", combination.Voids.Select(id => (long)id));
                    if (combination.Spared.Count > 0)
                        Integers("spared", combination.Spared.SelectMany(pair => new long[] { pair.Solid, pair.Void }));
                    if (combination.Paint.Count > 0)
                    {
                        json.WriteStartArray("paint");
                        foreach (var paint in combination.Paint)
                        {
                            json.WriteStartObject();
                            json.WriteNumber("axis", paint.Axis);
                            json.WriteNumber("looks", paint.Looks);
                            json.WriteNumber("pieces", paint.Pieces);
                            Integers("runs", paint.Runs.Select(run => (long)run));
                            Integers("order", paint.Order.Select(way => (long)way));
                            if (paint.Whole.Count > 0)
                            {
                                json.WriteStartArray("whole");
                                foreach (var along in paint.Whole)
                                {
                                    json.WriteStartArray();
                                    foreach (int number in along) json.WriteNumberValue(number);
                                    json.WriteEndArray();
                                }
                                json.WriteEndArray();
                            }
                            json.WriteStartArray("lines");
                            foreach (var line in paint.Lines)
                            {
                                json.WriteStartObject();
                                Integers("from", [line.Start.X, line.Start.Y, line.Start.Z]);
                                Integers("to", [line.End.X, line.End.Y, line.End.Z]);
                                json.WriteNumber("along", line.Along);
                                json.WriteNumber("way", line.Way);
                                json.WriteEndObject();
                            }
                            json.WriteEndArray();
                            json.WriteStartArray("regions");
                            foreach (var (material, along) in paint.Regions)
                            {
                                json.WriteStartObject();
                                json.WriteNumber("material", material);
                                Integers("along", along.Select(number => (long)number));
                                json.WriteEndObject();
                            }
                            json.WriteEndArray();
                            json.WriteEndObject();
                        }
                        json.WriteEndArray();
                    }
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                // The members the file stores whole, by the member: each face with its material, as the joins take them.
                if (written.Frozen.Count > 0)
                {
                    json.WriteStartObject("frozen");
                    foreach (var (id, held) in written.Frozen.OrderBy(pair => pair.Key))
                    {
                        json.WriteStartArray(Id(id));
                        foreach (var face in held)
                        {
                            json.WriteStartObject();
                            Ring("outer", face.OuterVertices!);
                            if (face.InnerVertices is { Count: > 0 } holes)
                            {
                                json.WriteStartArray("inner");
                                foreach (var hole in holes) Ring(null, hole);
                                json.WriteEndArray();
                            }
                            Ring("normal", [face.Normal]);
                            json.WriteNumber("material", materialOf(face));
                            json.WriteEndObject();
                        }
                        json.WriteEndArray();
                    }
                    json.WriteEndObject();
                }
                // The forms kept as stored: what a type may not move and the parameters it may not give another value.
                if (written.Stored.Count > 0)
                {
                    json.WriteStartArray("kept");
                    foreach (var (id, form) in written.Stored.OrderBy(pair => pair.Key))
                    {
                        json.WriteStartObject();
                        json.WriteNumber("id", id);
                        Integers("variables", form.Variables.Select(variable => (long)variable));
                        json.WriteStartArray("held");
                        foreach (long parameter in form.Parameters)
                        {
                            json.WriteStartArray();
                            json.WriteNumberValue(parameter);
                            json.WriteNumberValue(prepared.SavedValues![parameter]);
                            json.WriteEndArray();
                        }
                        json.WriteEndArray();
                        json.WriteString("code", form.Why.Code);
                        json.WriteString("detail", form.Why.Detail);
                        json.WriteEndObject();
                    }
                    json.WriteEndArray();
                }
                // What each measured parameter given as saved measures, which no type may move; data without any has none.
                if (written.Measured.Count > 0)
                {
                    json.WriteStartArray("measured");
                    foreach (var places in written.Measured)
                    {
                        json.WriteStartObject();
                        Integers("variables", places.Variables.Select(variable => (long)variable));
                        json.WriteString("code", places.Why.Code);
                        json.WriteString("detail", places.Why.Detail);
                        json.WriteEndObject();
                    }
                    json.WriteEndArray();
                }
                // The parameter that lets a void cut, by the void; data written before there were any has none.
                if (written.VoidCutParameters.Count > 0)
                {
                    json.WriteStartObject("cuts");
                    foreach (var (id, parameter) in written.VoidCutParameters.OrderBy(pair => pair.Key)) json.WriteNumber(Id(id), parameter);
                    json.WriteEndObject();
                }
                // The forms that instances of loaded families cut, by the elements of those instances.
                if (written.CutForms.Count > 0)
                {
                    json.WriteStartObject("cutForms");
                    foreach (var (form, cutters) in written.CutForms.OrderBy(pair => pair.Key)) Integers(Id(form), cutters.Select(id => (long)id));
                    json.WriteEndObject();
                }
                if (written.TurnedLegs.Count > 0)
                {
                    json.WriteStartArray("turnedLegs");
                    foreach (var (angle, length) in written.TurnedLegs)
                    {
                        json.WriteStartArray();
                        json.WriteNumberValue(angle);
                        json.WriteNumberValue(length);
                        json.WriteEndArray();
                    }
                    json.WriteEndArray();
                }
                if (cutter is { Imports.Count: > 0 }) json.WriteBase64String("imports", PackedImports(cutter, facetsPerTurn > 0));
                json.WriteStartArray("placements");
                foreach (var placement in written.Placements)
                {
                    json.WriteStartObject();
                    json.WriteNumber("id", placement.ElementId);
                    Integers("origin", placement.Origin.Select(variable => (long)variable));
                    json.WriteStartArray("basis");
                    foreach (var vector in placement.Basis)
                    {
                        json.WriteStartArray();
                        foreach (double component in vector) Number(null, component);
                        json.WriteEndArray();
                    }
                    json.WriteEndArray();
                    Optional("visibility", placement.VisibilityParameterId);
                    // A member of an array is shown while the count is more than its index; the count of a type the file does not
                    // store the members for refuses the type, as C# writes.
                    if (placement.Array is { CountParameterId: long count } member)
                    {
                        json.WriteStartObject("array");
                        json.WriteNumber("count", count);
                        json.WriteNumber("index", member.Index);
                        // An array goes on past the members the file stores (FamilyCutForms.VoidsOf, ElementMeshes.AddMembers).
                        json.WriteNumber("id", member.ArrayId);
                        json.WriteNumber("stored", member.Stored);
                        json.WriteBoolean("held", member.LastHeld);
                        json.WriteBoolean("cutter", member.Cutter);
                        json.WriteEndObject();
                    }
                    // An instance on a cap of a revolution whose angle a parameter gives turns with that angle (FamilyStandTurn).
                    // So does one that stands along a leg whose angle a label gives (FamilyLegTurn).
                    if (placement.Leg is { } leg)
                    {
                        json.WriteStartObject("leg");
                        json.WriteNumber("parameter", leg.ParameterId);
                        Number("stored", leg.Stored);
                        json.WriteNumber("across", leg.Across);
                        json.WriteNumber("normal", leg.Normal);
                        json.WriteNumber("factor", leg.Factor);
                        json.WriteNumber("length", leg.LengthParameterId);
                        Number("back", leg.Back);
                        if (leg.RunParameterId is long run) json.WriteNumber("run", run);
                        if (leg.OffLegParameterId is long offLeg) json.WriteNumber("off", offLeg);
                        json.WriteEndObject();
                    }
                    // An instance whose length the planes of the host stretch (FamilyFlex).
                    if (placement.Flex is { } flex)
                    {
                        json.WriteStartObject("flex");
                        json.WriteNumber("parameter", flex.ParameterId);
                        json.WriteNumber("variable", flex.Variable);
                        json.WriteEndObject();
                    }
                    if (placement.Turn is { } turn)
                    {
                        json.WriteStartObject("turn");
                        json.WriteNumber("revolution", turn.RevolutionId);
                        Optional("start", turn.StartParameterId);
                        Number("startStored", turn.StartStored);
                        Optional("end", turn.EndParameterId);
                        Number("endStored", turn.EndStored);
                        json.WriteBoolean("atEnd", turn.AtEnd);
                        json.WriteNumber("across", turn.Across);
                        json.WriteNumber("normal", turn.Normal);
                        json.WriteNumber("factor", turn.Factor);
                        Integers("fixed", turn.Fixed.Select(variable => (long)variable));
                        // An instance off the axis: where it, the axis and the sketch plane stand, and the line that turns with the cap.
                        if (turn.Frame is { } frame) Integers("frame", frame.Variables.Select(variable => (long)variable));
                        if (turn.LineParameterId is long lineParameter)
                        {
                            json.WriteNumber("lineParameter", lineParameter);
                            Number("lineStored", turn.LineStored);
                        }
                        if (turn.LineStart is { } lineStart) Integers("lineStart", [lineStart.Across, lineStart.Normal]);
                        json.WriteEndObject();
                    }
                    // An instance turned by a labelled angle to a line (FamilyAngleTurn).
                    if (placement.Spin is { } spin)
                    {
                        json.WriteStartObject("spin");
                        json.WriteNumber("parameter", spin.ParameterId);
                        Number("stored", spin.Stored);
                        json.WriteNumber("across", spin.Across);
                        json.WriteNumber("normal", spin.Normal);
                        json.WriteNumber("factor", spin.Factor);
                        if (spin.Directed) json.WriteBoolean("directed", true);
                        json.WriteEndObject();
                    }
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteEndObject();
            }
        }
        return (Encoding.UTF8.GetString(stream.ToArray()), used);

        static string Id(int id) => id.ToString(CultureInfo.InvariantCulture);
        static string Key(FamilyFaceKey key) => string.Create(CultureInfo.InvariantCulture, $"{(int)key.Kind} {key.Loop} {key.Segment}");
    }

    // Gzip of little-endian data: the face count, then each face's form, index, normal and rings. Keep the material slot for
    // compatibility with older data; -1 tells the page to use the placement's face table.
    private static byte[] PackedImports(NestedShape shape, bool smooth)
    {
        var faces = shape.ImportFaces(smooth).ToList();
        var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        using (var writer = new BinaryWriter(gzip))
        {
            writer.Write(faces.Count);
            foreach (var (form, number, face) in faces)
            {
                writer.Write(form);
                writer.Write(number);
                writer.Write(-1);
                foreach (double component in face.Normal) writer.Write(component);
                var rings = new[] { face.OuterVertices! }.Concat(face.InnerVertices ?? []).ToList();
                writer.Write(rings.Count);
                foreach (var ring in rings)
                {
                    writer.Write(ring.Count);
                    foreach (var corner in ring)
                        foreach (double coordinate in corner) writer.Write(coordinate);
                }
            }
        }
        return packed.ToArray();
    }

    /// <summary>The parameters of a loaded family that a page reads to compute it.</summary>
    internal static IEnumerable<long> ReadBy(FamilyModel loaded) => loaded.Equations
        .SelectMany(equation => new[] { equation.ParameterId, equation.SlopeParameterId, equation.TrigParameterId })
        .Concat(loaded.Extrusions.SelectMany(form => new[] { form.MaterialParameterId, form.VisibilityParameterId }))
        .Concat(loaded.Revolutions.SelectMany(form => new[]
        {
            form.MaterialParameterId, form.VisibilityParameterId, form.StartAngleParameterId, form.EndAngleParameterId,
        }))
        .Concat(loaded.Sweeps.SelectMany(form => new[] { form.MaterialParameterId, form.VisibilityParameterId }))
        .Concat(loaded.Placements.SelectMany(placement => new[] { placement.VisibilityParameterId, placement.Array?.CountParameterId }))
        .OfType<long>().Concat(loaded.VoidCutParameters.Values).Distinct();

    // The variables the relations of a cutter have to determine: those its voids stand on.
    internal static IReadOnlyList<int> AskedOf(NestedShape cutter) => [.. cutter.Voids.SelectMany(FamilySolver.UsedBy).Distinct()];

    private static string ReadScript()
    {
        var assembly = typeof(FamilyTypeProgram).Assembly;
        using var stream = assembly.GetManifestResourceStream("RvtIO.Resources.family_types.js")
            ?? throw new InvalidOperationException("The assembly lacks the script of the family types.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
