using RvtIO.BuiltIns;
using RvtIO.Geometry;
using RvtIO.Internal;
using RvtIO.Meshes;
using RvtIO.Model;

namespace RvtIO.Parsing;

internal static partial class ElementBuilder
{
    private const ushort CutoutStepClassId = 4137;
    private const double SlabLevelTolerance = 1e-6;

    /// <summary>The volume of a framing member or column at the Medium detail level, where its section can differ from the drawn one.
    /// That level comes from the decoded blocks, which are at hand only while the element is built.</summary>
    internal static void ReadMediumVolume(Element element, ParsingState state)
    {
        if (!IsMember(element)) return;
        var medium = GeometryAtDetailLevel(element, state, 2);
        if (!ReferenceEquals(medium, element.Geometry))
            state.MediumMemberVolumes[element.Id] = (ClosedBodyVolume(medium), medium?.ExactMappedInstances is { Count: > 0 });
        // The detail condition is read from the decoded blocks, which a later measurement may no longer have.
        else if (SkippedMemberDetail(element, state))
            state.MediumMemberVolumes[element.Id] = (null, false); // another shape that was not read
    }

    /// <summary>
    /// The volume (feet³, the internal unit) of a whole body whose closed solids cover every face of its geometry: the sum of its node
    /// integrals, or, where those are not stored, the volume of its shell of flat faces. Null otherwise. Both detail levels are measured
    /// this way, so the Medium level is not taken from the shells that are left of an incomplete body.
    /// </summary>
    internal static double? ClosedBodyVolume(GeometryData? geometry)
    {
        if (geometry == null || !IsWholeClosedBody(geometry)) return null;
        var faces = geometry.ReadFaces;
        var solids = geometry.BrepSolids!;
        bool planar = faces.All(face => face.PlaneSurface && !face.CurvedSurface);
        // An own wall GRep without Geometry node ids is node 0, which keeps no integrals: its one shell of flat faces gives the volume.
        // Several shells may be a body and a void in it, and a negative node or measure is not a body Revit takes.
        return BrepMeasures.NodeSolidTotalsCurrent(geometry, requireUnassignedMeasure: true) is { } total
            ? total.Volume / BrepMeasures.CubicFeetToCubicMetres
            : planar && solids.Count == 1 && geometry.GhostNodes is not { Count: > 0 } && faces.All(face => face.GeometryNode >= 0)
                && geometry.NodeMeasures?.Any(measure => measure.Volume < 0) != true ? SolidQuantities.OfAllSolids(geometry)?.Volume : null;
    }

    // Whether closed solids cover every face of a body that was built whole: no part of it is missing, left out, clipped or
    // replaced by a box.
    private static bool IsWholeClosedBody(GeometryData geometry)
    {
        if (geometry is not { BrepSolids.Count: > 0, UntriangulatedFaces: 0, FacesOnDemand: null, PlacedSymbolClipped: false,
                PlacedSymbolBox: false, UnresolvedSymbol: false }) return false;
        return geometry.BrepSolids.All(solid => solid.IsClosed)
            && geometry.BrepSolids.SelectMany(solid => solid.FaceIndices).Distinct().Count() == geometry.ReadFaces.Count;
    }

    private static bool IsMember(Element element) => (BuiltInCategory?)element.CategoryId is
        BuiltInCategory.OST_StructuralFraming or BuiltInCategory.OST_StructuralColumns;

    private static bool SkippedMemberDetail(Element element, ParsingState state)
    {
        // Standalone source reads only build Fine. A planar component can still be filtered by detail level.
        if (!state.ReadSourceSceneGeometry || !state.SceneOnly || element.Id <= 0) return false;
        uint id = (uint)element.Id;
        var visited = new HashSet<uint> { id };
        const GRepBlockStore.DetailAlternatives conditional = GRepBlockStore.DetailAlternatives.Conditional;
        return state.GrepBlocks.HasDetailAlternative(id, conditional, visited)
            || state.FamilyInstanceTransforms.TryGetValue(id, out var placement) && placement.SymbolId > 0
                && visited.Add((uint)placement.SymbolId) && state.GrepBlocks.HasDetailAlternative((uint)placement.SymbolId, conditional, visited);
    }

    /// <summary>
    /// The quantities of walls, floors, ceilings, building pads, roofs, roof soffits, slab edges, framing members and columns
    /// that follow exactly from their own closed solids; every other shape gets none. Only the scene reads them.
    /// </summary>
    internal static void MeasureHostSolids(Element element, ParsingState state)
    {
        // The record class of a 2022 file is not on the element yet.
        string? recordClass = element.NativeRootClassName
            ?? (state.ElemClassIdx.TryGetValue((uint)element.Id, out ushort tag) && TfBlockDeserializer.TryGetClass(tag, out var schema) ? schema.Name : null);
        bool member = recordClass == "FamilyInstance" && IsMember(element);
        bool wall = recordClass == "SWall", slab = recordClass is "Floor" or "Ceiling" or "RoofSoffit" or "BuildingPad";
        bool roof = recordClass is "Roof" or "ProfileRoof";
        bool slabEdge = recordClass == "SweepHost" && element.CategoryId == (int)BuiltInCategory.OST_EdgeSlab;
        if (!member && !wall && !slab && !roof && !slabEdge) return;
        (double? Volume, bool PlacedSymbol) medium = default;
        bool hasMedium = member && state.MediumMemberVolumes.TryGetValue(element.Id, out medium);
        bool placedMember = member && (medium.PlacedSymbol || element.Geometry?.ExactMappedInstances is { Count: > 0 });
        var measured = element.Geometry;
        // The faces of a member that is one whole placement can be left to demand: they are built for the measurement only. A file
        // with 32-bit identifiers is of a release that lists no volume measured from a symbol.
        if (member && state.WideSchema != null && measured is { FacesOnDemand: not null, ExactMappedInstances.Count: > 0, UntriangulatedFaces: 0,
            PlacedSymbolClipped: false, UnresolvedSymbol: false })
            measured = new GeometryData
            {
                Faces = [.. measured.PeekFaces()], BrepSolids = measured.BrepSolids, NodeMeasures = measured.NodeMeasures,
                ExactMappedInstances = measured.ExactMappedInstances, GhostNodes = measured.GhostNodes,
            };
        // A placed symbol is not the body of this element: its solids miss the cuts of the instance. Of a member the scene decides by release.
        if (measured is not { } geometry || !IsWholeClosedBody(geometry) || !member && geometry.ExactMappedInstances is { Count: > 0 })
        {
            // The Medium level was measured from its own body, which stands where the drawn one cannot be measured.
            if (hasMedium && medium.Volume != null)
                element.SolidSizes = new(null)
                {
                    Member = new(placedMember, true, medium.Volume),
                };
            return;
        }
        var faces = geometry.ReadFaces;
        var solids = geometry.BrepSolids!;

        bool planar = faces.All(face => face.PlaneSurface && !face.CurvedSurface);
        // Null where the history was not decoded, and in a scratch read of the 64-bit layouts: what depends on the cuts stays unknown.
        var cuts = element.CutOutSteps;
        double? volume = ClosedBodyVolume(geometry);
        if (wall)
        {
            // Finalization assigns TypeId after archiving. The stored envelope need not equal the sum of vertically arranged layers.
            if (state.SystemOccurrenceTypeIds.GetValueOrDefault((uint)element.Id) is not { BlockCount: 1, TypeId: > 0 and int typeId }) return;
            double? width = OwnBasicWallTypeWidth(state, (uint)typeId);
            bool sweptWidth = state.OwnSourceSweptBasicWallTypes.Contains((uint)typeId);
            if (width == null && state.WallTypeSweptGridWidthFeet.TryGetValue((uint)typeId, out double swept))
                (width, sweptWidth) = (swept, true);
            // End planes can happen to be the type width apart, even for a basic wall.
            var axis = WallDriveDirection(state, element);
            // A curtain wall type has neither a basic wall width nor layers, and Revit lists no Volume for its wall.
            if (width != null || (state.CompoundLayers.GetValueOrDefault((uint)typeId)?.Sum(layer => layer.ThicknessFt) > 0))
            {
                (double Area, bool Uneven)? area = width is double validatedWidth && (!sweptWidth || axis != null)
                    ? WallArea(geometry, validatedWidth, axis,
                        evenSidesOnly: cuts == null || cuts.Exists(step => step.Cutout && step.ClassId == CutoutStepClassId),
                        cutsKnown: cuts != null) : null;
                element.SolidSizes = new(volume, area?.Area) { Only2022 = area?.Uneven == true };
            }
        }
        else if (slab)
        {
            bool elevations = (state.ProjectBasePointElevation() ?? state.SourceProjectBasePointElevation) is double z && Math.Abs(z) <= 1e-9;
            var sizes = SlabSizes(geometry, solids, volume, uncut: cuts is HostCutSteps { MayCutOutline: false }, floor: recordClass == "Floor",
                elevations);
            // Where the solid alone gives no thickness, its faces can still be the width of the type apart.
            if (sizes?.Thickness == null && SpacedThickness(element, state, geometry) is double spaced)
            {
                // A floor that is one tilted plate of that width has exact quantities too. Thickness is null here, so the
                // assembled caps are not level even when each split patch is within tolerance; partial quantities must not block the sloped path.
                if (recordClass == "Floor" && cuts is HostCutSteps { MayCutOutline: false })
                    sizes = SlopedSlabSizes(geometry, volume, spaced) ?? sizes;
                sizes = (sizes ?? new(null)) with { Thickness = spaced };
            }
            if (recordClass == "Floor")
            {
                // A body no higher than its layers is level, whatever is cut into it: its lowest and highest points are the
                // elevations of the floor.
                if (elevations && sizes?.Top == null && LevelElevations(element, state, geometry) is { } span)
                    sizes = (sizes ?? new(null)) with { LevelSpan = span };
                if (sizes?.Volume == null && volume != null) sizes = (sizes ?? new(null)) with { BodyVolume = volume };
            }
            element.SolidSizes = sizes;
        }
        else if (member) element.SolidSizes = new(volume)
        {
            // Do not use Fine as Medium when a different level is known or a detail condition was not evaluated (ReadMediumVolume).
            Member = new(placedMember, hasMedium || !planar && state.WideSchema != null, medium.Volume),
        };
        else if (slabEdge) element.SolidSizes = new(volume);
        else
        {
            // Curved roof surfaces are not reproduced by Revit's volume in every case, and a shell that does not orient as one
            // polyhedron has no exact volume of its own. The thickness of a roof is the one of the layers of its type;
            // a layer of unset width (1e30) leaves it unknown.
            double? layers = state.SystemOccurrenceTypeIds.GetValueOrDefault((uint)element.Id) is { BlockCount: 1, TypeId: > 0 and int roofType }
                ? state.CompoundLayers.GetValueOrDefault((uint)roofType)?.Sum(layer => layer.ThicknessFt) : null;
            element.SolidSizes = new(planar && SolidQuantities.OfAllSolids(geometry) != null ? volume : null,
                Thickness: layers is > 0 and < 1e29 ? layers : SpacedThickness(element, state, geometry));
        }
    }

    /// <summary>Volume, area and plan perimeter of a tilted flat slab: two parallel caps without holes between vertical sides.
    /// Revit measures the perimeter of a sloped floor in plan.</summary>
    private static HostSolidSizes? SlopedSlabSizes(GeometryData geometry, double? volume, double spacing)
    {
        if (volume == null || geometry.BrepSolids is not { Count: 1 }) return null;
        bool dropUntaken = geometry.GhostNodes is not { Count: > 0 } && geometry.HasTakenFaceNode;
        double[]? axis = null, firstOrigin = null, secondOrigin = null;
        List<(List<double[]> Ring, bool Reverse)> first = [], second = [];
        double firstArea = 0, secondArea = 0;
        double minZ = double.PositiveInfinity, maxZ = double.NegativeInfinity;
        foreach (var face in geometry.ReadFaces)
        {
            // A partly drawn shell cannot supply both complete caps.
            if (!ElementMeshes.IsDrawnFace(face.DisplayFace, dropUntaken)) return null;
            if (!face.PlaneSurface || face.CurvedSurface || BrepMeasures.FaceUnitNormal(face) is not { } normal) return null;
            if (Math.Abs(normal[2]) <= 1e-7) continue;
            if (face.InnerVertices is { Count: > 0 } || face.OuterVertices is not { Count: >= 3 } loop
                || BrepMeasures.NetFaceArea(face) is not double area || !double.IsFinite(area)) return null;
            axis ??= normal;
            firstOrigin ??= loop[0];
            double parallel = normal[0] * axis[0] + normal[1] * axis[1] + normal[2] * axis[2];
            if (!(Math.Abs(parallel) > 1 - 1e-10)) return null;

            double offset = Offset(loop[0], firstOrigin, axis);
            bool onFirst = Math.Abs(offset) <= SlabLevelTolerance;
            if (!onFirst && Math.Abs(Math.Abs(offset) - spacing) > SlabLevelTolerance) return null;
            var origin = onFirst ? firstOrigin : (secondOrigin ??= loop[0]);
            // Check all vertices against one representative plane, not just each face's normal or first vertex.
            foreach (var point in loop)
                if (!(Math.Abs(Offset(point, origin, axis)) <= SlabLevelTolerance)) return null;
            if (onFirst)
            {
                first.Add((loop, normal[2] < 0));
                firstArea += area;
                ExtendZ(loop, ref minZ, ref maxZ);
            }
            else
            {
                second.Add((loop, normal[2] < 0));
                secondArea += area;
            }
        }
        if (axis == null || Math.Abs(axis[2]) > 1 - 1e-7 && maxZ - minZ <= SlabLevelTolerance
            || !(Math.Abs(firstArea - secondArea) <= 1e-6)
            || BrepMeasures.PlanBoundaryLength(first) is not double perimeter
            || BrepMeasures.PlanBoundaryLength(second) is not double other
            || !(Math.Abs(perimeter - other) <= 1e-6)) return null;
        return new(volume, firstArea, perimeter) { Only2022 = true };

        static double Offset(double[] point, double[] origin, double[] axis) =>
            (point[0] - origin[0]) * axis[0] + (point[1] - origin[1]) * axis[1] + (point[2] - origin[2]) * axis[2];
    }

    // The highest and lowest point of a body that is as high as the layers of its type.
    private static (double High, double Low)? LevelElevations(Element element, ParsingState state, GeometryData geometry)
    {
        if (state.SystemOccurrenceTypeIds.GetValueOrDefault((uint)element.Id) is not { BlockCount: 1, TypeId: > 0 and int typeId }
            || !state.HostTypeCompoundStructures.TryGetValue((uint)typeId, out var type)
            || type is not { BlockCount: 1, Layers.Length: > 0 }) return null;
        bool dropUntaken = geometry.GhostNodes is not { Count: > 0 } && geometry.HasTakenFaceNode;
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        foreach (var face in geometry.ReadFaces)
            if (ElementMeshes.IsDrawnFace(face.DisplayFace, dropUntaken) && face.OuterVertices is { } loop)
                ExtendZ(loop, ref low, ref high);
        double width = type.Layers.Sum(layer => BitConverter.Int64BitsToDouble(layer.LayerWidthBits));
        return Math.Abs(high - low - width) <= SlabLevelTolerance ? (high, low) : null;
    }

    // The stored width of the layers of the type, where the parallel faces of the body are exactly that far apart.
    private static double? SpacedThickness(Element element, ParsingState state, GeometryData geometry)
    {
        if (state.SystemOccurrenceTypeIds.GetValueOrDefault((uint)element.Id) is not { BlockCount: 1, TypeId: > 0 and int typeId }
            || !state.HostTypeCompoundStructures.TryGetValue((uint)typeId, out var type)
            || type is not { BlockCount: 1, Layers.Length: > 0 } || CapSpacing(geometry) is not double spacing) return null;
        double width = type.Layers.Sum(layer => BitConverter.Int64BitsToDouble(layer.LayerWidthBits));
        return Math.Abs(width - spacing) <= 1e-6 ? spacing : null;
    }

    /// <summary>The one distance that separates the parallel caps of a slab or roof in every direction its caps face, measured across
    /// the faces; null where a direction has another distance, as a slab shaped by points has, or a face is curved in plan and
    /// height. It proves a thickness only when it equals the width of the type.</summary>
    internal static double? CapSpacing(GeometryData geometry)
    {
        bool dropUntaken = geometry.GhostNodes is not { Count: > 0 } && geometry.HasTakenFaceNode;
        var faces = geometry.ReadFaces;
        double? spacing = null;
        // The body as a whole and then each shell by itself: caps of separate shells can lie a distance apart that is no shell's thickness.
        var shells = (geometry.BrepSolids ?? []).Select(solid => (IEnumerable<int>)solid.FaceIndices);
        foreach (var shell in shells.Prepend(Enumerable.Range(0, faces.Count)))
        {
            // Each group holds the offsets of its caps along the group normal: one per cap, once the cap is flat in that direction.
            var groups = new List<(double[] Normal, List<double> Offsets)>();
            foreach (int faceIndex in shell)
            {
                var face = faces[faceIndex];
                if (!ElementMeshes.IsDrawnFace(face.DisplayFace, dropUntaken)) continue;
                if (!face.PlaneSurface)
                {
                    if (face.AnalyticCylinderAxis is { Length: >= 3 } axis && Math.Abs(Math.Abs(axis[2]) - 1) <= 1e-9) continue;
                    return null;
                }
                if (BrepMeasures.FaceUnitNormal(face) is not { } normal) return null;
                if (Math.Abs(normal[2]) <= 1e-7) continue;
                if (normal[2] < 0) normal = [-normal[0], -normal[1], -normal[2]];
                int index = groups.FindIndex(group =>
                    group.Normal[0] * normal[0] + group.Normal[1] * normal[1] + group.Normal[2] * normal[2] > 1 - 1e-10);
                if (index < 0)
                {
                    groups.Add((normal, new List<double>()));
                    index = groups.Count - 1;
                }
                // An angular match alone lets a cap tilt against the group by a small angle, which the extrema would hide.
                // Every vertex of the cap must sit at one offset, so the cap lies on a single plane of the group.
                var groupNormal = groups[index].Normal;
                double low = double.MaxValue, high = double.MinValue;
                foreach (var point in face.OuterVertices!)
                {
                    double offset = point[0] * groupNormal[0] + point[1] * groupNormal[1] + point[2] * groupNormal[2];
                    (low, high) = (Math.Min(low, offset), Math.Max(high, offset));
                }
                if (high - low > 1e-6) return null;
                groups[index].Offsets.Add((low + high) / 2);
            }
            // Every cap of every group must lie on one of the two planes the group spans, and those planes must be the same
            // distance apart in all of them. A stepped or tapered body has caps in between or at another distance.
            foreach (var (_, offsets) in groups)
            {
                double low = offsets.Min(), high = offsets.Max(), gap = high - low;
                if (gap <= 1e-6 || offsets.Any(offset => Math.Min(offset - low, high - offset) > 1e-6)) return null;
                if (spacing is double known && Math.Abs(gap - known) > 1e-6) return null;
                spacing = gap;
            }
        }
        return spacing;
    }

    private static HostSolidSizes? SlabSizes(GeometryData geometry, IReadOnlyList<GeoBrepSolid> solids, double? volume,
        bool uncut, bool floor, bool elevations)
    {
        var faces = geometry.ReadFaces;
        bool dropUntaken = geometry.GhostNodes is not { Count: > 0 } && geometry.HasTakenFaceNode;
        HashSet<int>? undrawn = null;
        var caps = new HashSet<int>();
        bool curved = false;
        for (int index = 0; index < faces.Count; index++)
        {
            var face = faces[index];
            if (!ElementMeshes.IsDrawnFace(face.DisplayFace, dropUntaken))
            {
                (undrawn ??= []).Add(index);
                continue;
            }
            if (!face.PlaneSurface)
            {
                if (face.AnalyticCylinderAxis is not { Length: >= 3 } axis || Math.Abs(Math.Abs(axis[2]) - 1) > 1e-9) return null;
                curved = true;
                continue;
            }
            if (BrepMeasures.FaceUnitNormal(face) is not { } normal) return null;
            if (Math.Abs(normal[2]) > 1 - 1e-7)
            {
                // A long slab can have a near-vertical normal even though its cap rises appreciably.
                if (!IsLevelCap(face)) return null;
                caps.Add(index);
            }
            // A slab with a tilted face is shaped or sloped: Revit measures some of those by their top face, not by their solid.
            else if (Math.Abs(normal[2]) > 1e-7) return null;
        }

        var top = new List<GeoFace>();
        var bottom = new List<GeoFace>();
        var placed = new HashSet<int>();
        // Bound the ray tests for stepped shells across the whole element, including the scans of hole vertices.
        long remainingRayWork = 1_000_000;
        foreach (var solid in solids)
        {
            // Ignore shells the mesh leaves out. A partially drawn shell cannot certify its cap orientation or area.
            if (undrawn != null && solid.FaceIndices.Any(undrawn.Contains))
            {
                if (solid.FaceIndices.All(undrawn.Contains)) continue;
                return volume is double known ? new(known) : null;
            }
            var own = solid.FaceIndices.Where(caps.Contains).ToList();
            if (own.Count == 0) continue;
            // With vertical sides and exactly two cap levels, any upper cap faces up and any lower cap faces down,
            // regardless of subdivision or winding. Only stepping needs a ray through each face.
            double lowerCap = own.Min(CapElevation), upperCap = own.Max(CapElevation);
            bool twoLevels = upperCap > lowerCap + SlabLevelTolerance
                && own.All(index => CapElevation(index) == lowerCap || CapElevation(index) == upperCap);
            List<GeoFace>? steppedCaps = null;
            if (!twoLevels)
            {
                steppedCaps = own.Select(index => faces[index]).ToList();
                long vertices = steppedCaps.Sum(face => (long)face.OuterVertices!.Count
                    + (face.InnerVertices?.Sum(loop => (long)loop.Count) ?? 0));
                if (vertices > remainingRayWork / own.Count) return volume is double known ? new(known) : null;
                remainingRayWork -= vertices * own.Count;
            }
            foreach (int index in own)
            {
                if (!placed.Add(index)) continue;
                var face = faces[index];
                bool? up = steppedCaps == null ? CapElevation(index) == upperCap : LooksUp(face, steppedCaps);
                if (up == null) return null;
                (up.Value ? top : bottom).Add(face);
            }
        }
        if (top.Count == 0 || bottom.Count == 0) return null;

        double? area = null, perimeter = null, thickness = null, high = null, low = null;
        // A curved side leaves the flat faces with chords for arcs.
        if (!curved)
        {
            var areas = top.Select(BrepMeasures.NetFaceArea).ToList();
            if (areas.All(value => value.HasValue)) area = areas.Sum(value => value!.Value);
            // Loops of holes and of cutouts are not all counted by Revit.
            if (top is [var upper] && bottom is [var lower] && upper.InnerVertices is not { Count: > 0 }
                && lower.InnerVertices is not { Count: > 0 } && uncut
                && LoopLength(upper.OuterVertices) is double length && LoopLength(lower.OuterVertices) is double other
                && Math.Abs(length - other) <= 1e-6)
                perimeter = length;
        }
        if (Level(top) is double z1 && Level(bottom) is double z0 && z1 > z0)
        {
            thickness = z1 - z0;
            if (elevations) (high, low) = (z1, z0);
        }
        // The chords of a curved side miss the area, but an uncut floor between two levels is a prism.
        bool prismatic = floor && curved && uncut && volume != null && thickness != null;
        if (prismatic) area = volume / thickness;
        return new(volume, area, perimeter, thickness, high, low) { PrismArea = prismatic };

        double CapElevation(int index) => faces[index].OuterVertices![0][2];

        static double? Level(List<GeoFace> side)
        {
            double min = double.MaxValue, max = double.MinValue;
            foreach (var face in side)
                ExtendZ(face.OuterVertices!, ref min, ref max);
            return max - min <= SlabLevelTolerance ? max : null;
        }

        static double? LoopLength(List<double[]>? loop)
        {
            if (loop is not { Count: >= 3 }) return null;
            double length = 0;
            for (int i = 0; i < loop.Count; i++)
            {
                double[] a = loop[i], b = loop[(i + 1) % loop.Count];
                length += Math.Sqrt((b[0] - a[0]) * (b[0] - a[0]) + (b[1] - a[1]) * (b[1] - a[1]) + (b[2] - a[2]) * (b[2] - a[2]));
            }
            return length;
        }
    }

    private static bool IsLevelCap(GeoFace face)
    {
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        ExtendZ(face.OuterVertices!, ref min, ref max);
        if (face.InnerVertices is { } holes)
            foreach (var hole in holes) ExtendZ(hole, ref min, ref max);
        return max - min <= SlabLevelTolerance;
    }

    private static void ExtendZ(List<double[]> loop, ref double min, ref double max)
    {
        foreach (var point in loop)
            (min, max) = (Math.Min(min, point[2]), Math.Max(max, point[2]));
    }

    /// <summary>Whether a horizontal face of a solid whose other faces are vertical looks up: an even number of its horizontal faces
    /// is above a point inside the face. The winding of a decoded face does not say this. Null when no point inside is found.
    /// A wall gives its faces seen from the side and <paramref name="heightAt"/> for those that are not level there.</summary>
    private static bool? LooksUp(GeoFace face, List<GeoFace> caps, Func<GeoFace, double, double>? heightAt = null)
    {
        // A line along X through the middle of the widest band between two vertex rows of the face: no edge ends on it.
        double low = face.OuterVertices!.Min(point => point[1]), high = face.OuterVertices!.Max(point => point[1]);
        var rows = caps.SelectMany(Loops).SelectMany(loop => loop).Select(point => point[1])
            .Where(row => row >= low && row <= high).Order().ToList();
        double y = low, band = 0;
        for (int i = 1; i < rows.Count; i++)
            if (rows[i] - rows[i - 1] > band) (y, band) = ((rows[i] + rows[i - 1]) / 2, rows[i] - rows[i - 1]);

        // The point is in the middle of the widest stretch of that line that lies in the face and that no edge crosses.
        var cuts = caps.SelectMany(other => Crossings(other, y)).Order().ToList();
        var own = Crossings(face, y).Order().ToList();
        double x = 0, stretch = 0;
        int passed = 0;
        for (int i = 1; i < cuts.Count; i++)
        {
            double gap = cuts[i] - cuts[i - 1];
            if (!(gap > stretch)) continue;
            double mid = (cuts[i] + cuts[i - 1]) / 2;
            while (passed < own.Count && own[passed] <= mid) passed++;
            if ((own.Count - passed) % 2 == 1) (x, stretch) = (mid, gap);
        }
        if (stretch == 0) return null;
        // An oblique face is not level, so its height is taken where the ray starts.
        double height = (heightAt?.Invoke(face, x) ?? face.OuterVertices![0][2]) + 1e-6;
        return caps.Count(other => (heightAt?.Invoke(other, x) ?? other.OuterVertices![0][2]) > height
            && Covers(Crossings(other, y), x)) % 2 == 0;

        static IEnumerable<List<double[]>> Loops(GeoFace face) => (face.InnerVertices ?? []).Prepend(face.OuterVertices!);

        static IEnumerable<double> Crossings(GeoFace face, double y)
        {
            foreach (var loop in Loops(face))
                for (int i = 0; i < loop.Count; i++)
                {
                    double[] a = loop[i], b = loop[(i + 1) % loop.Count];
                    if (a[1] > y != b[1] > y) yield return a[0] + (b[0] - a[0]) * (y - a[1]) / (b[1] - a[1]);
                }
        }

        static bool Covers(IEnumerable<double> crossings, double x) => crossings.Count(cut => cut > x) % 2 == 1;
    }

    private static (double X, double Y)? WallDriveDirection(ParsingState state, Element element)
    {
        uint id = (uint)element.Id;
        // The curve driver the file decoded for the wall is the drive line. Without one, the native curve direction and then the
        // location line of the element give it: the Revit 2022 layout stores no direction in its native parameters.
        if (state.OwnWallLocationLines.TryGetValue(id, out var driver))
            return driver is { IsArc: false, DirectionVector: [var x, var y, var z] } ? PlanDirection(x, y, z) : null;
        if (element.NativeModelArc != null || element.Location is { CurveType: "Arc" }) return null;
        var fields = state.NativeParams.GetValueOrDefault(id)?.DoubleFields;
        if (fields != null && fields.TryGetValue("87:m_pCrv.dirVec@0", out double dx) && fields.TryGetValue("87:m_pCrv.dirVec@1", out double dy)
            && fields.TryGetValue("87:m_pCrv.dirVec@2", out double dz)
            && Parameter.IsSetDouble(dx) && Parameter.IsSetDouble(dy) && Parameter.IsSetDouble(dz))
            return PlanDirection(dx, dy, dz);
        if (element.Location is { CurveType: "Line", StartPoint: [var x0, var y0, var z0], EndPoint: [var x1, var y1, var z1] })
            return PlanDirection(x1 - x0, y1 - y0, z1 - z0);
        return null;

        static (double X, double Y)? PlanDirection(double x, double y, double z)
        {
            double length = double.Hypot(x, y);
            return double.IsFinite(length) && length > 0 && Math.Abs(z / length) <= 1e-6 ? (x / length, y / length) : null;
        }
    }

    /// <summary>The larger side of a wall: the one pair of parallel vertical planes the width of its type apart. Uneven marks an
    /// area of two sides that differ around a cut, admitted where neither side has an opening.</summary>
    private static (double Area, bool Uneven)? WallArea(GeometryData geometry, double width, (double X, double Y)? axis,
        bool evenSidesOnly, bool cutsKnown)
    {
        bool dropUntaken = geometry.GhostNodes is not { Count: > 0 } && geometry.HasTakenFaceNode;
        var sides = new List<(double[] Normal, GeoFace Face, double Area)>();
        // Every check below sees the faces the mesh draws, and no others.
        var drawn = new List<GeoFace>();
        bool tilted = false;
        foreach (var face in geometry.ReadFaces)
        {
            if (!ElementMeshes.IsDrawnFace(face.DisplayFace, dropUntaken)) continue;
            drawn.Add(face);
            if (!face.PlaneSurface || face.CurvedSurface) return null;
            if (BrepMeasures.FaceUnitNormal(face) is not { } normal || BrepMeasures.NetFaceArea(face) is not { } area) return null;
            tilted |= Math.Abs(normal[2]) is > 1e-6 and < 1 - 1e-6;
            if (Math.Abs(normal[2]) <= 1e-6 && (axis is not { } along || Math.Abs(normal[0] * along.X + normal[1] * along.Y) <= 1e-6))
                sides.Add((normal, face, area));
        }

        var directions = new List<double[]>();
        (double Low, double High, int Planes, bool Open, double[] Direction, List<GeoFace> LowSide, List<GeoFace> HighSide)? found = null;
        foreach (var (direction, _, _) in sides)
        {
            if (directions.Exists(known => IsParallel(known, direction))) continue;
            directions.Add(direction);
            var planes = new List<(double Offset, double Area, bool Open, List<GeoFace> Faces)>();
            foreach (var (normal, face, area) in sides)
            {
                if (!IsParallel(normal, direction)) continue;
                var point = face.OuterVertices![0];
                double offset = point[0] * direction[0] + point[1] * direction[1];
                int index = planes.FindIndex(plane => Math.Abs(plane.Offset - offset) <= 1e-6);
                bool open = face.InnerVertices is { Count: > 0 };
                if (index < 0) planes.Add((offset, area, open, [face]));
                else
                {
                    var plane = planes[index];
                    plane.Faces.Add(face);
                    planes[index] = (plane.Offset, plane.Area + area, plane.Open || open, plane.Faces);
                }
            }
            var low = planes.MinBy(plane => plane.Offset);
            var high = planes.MaxBy(plane => plane.Offset);
            if (Math.Abs(high.Offset - low.Offset - width) > 1e-6) continue;
            if (found != null) return null;
            found = (low.Area, high.Area, planes.Count, low.Open || high.Open, direction, low.Faces, high.Faces);
        }

        // Sides that differ around a cutout are not all the larger one in Revit.
        if (found is not { } wall) return null;
        double larger = Math.Max(wall.Low, wall.High);
        bool uneven = evenSidesOnly && Math.Abs(wall.High - wall.Low) > 1e-6;
        if (uneven && (axis == null || !cutsKnown)) return null;
        // An oblique vertical face may be an end or a shaft; otherwise a side plane can miss part of the side.
        var mouths = new List<double[]>();
        foreach (var face in drawn)
            if (face.InnerVertices is { } holes && BrepMeasures.FaceUnitNormal(face) is { } up && Math.Abs(up[2]) > 1 - 1e-6)
                foreach (var hole in holes) mouths.AddRange(hole);
        bool OfShaft(GeoFace face) => face.OuterVertices!.All(point => mouths.Exists(mouth => Math.Abs(mouth[0] - point[0]) <= 1e-6
            && Math.Abs(mouth[1] - point[1]) <= 1e-6 && Math.Abs(mouth[2] - point[2]) <= 1e-6));
        double[] alongEnd = axis is { } lineAxis ? [lineAxis.X, lineAxis.Y] : [-wall.Direction[1], wall.Direction[0]];
        double Run(double[] point) => point[0] * alongEnd[0] + point[1] * alongEnd[1];
        double Across(double[] point) => point[0] * wall.Direction[0] + point[1] * wall.Direction[1];
        double runLow = double.PositiveInfinity, runHigh = double.NegativeInfinity;
        long endWork = 0;
        foreach (var face in drawn)
        {
            endWork += face.OuterVertices!.Count;
            foreach (var point in face.OuterVertices!) (runLow, runHigh) = (Math.Min(runLow, Run(point)), Math.Max(runHigh, Run(point)));
        }
        long remainingEndWork = 1_000_000;
        // Oblique faces that are neither an end nor a shaft: steps of a stepped wall, like those along it.
        var oblique = new List<GeoFace>();
        foreach (var face in drawn)
        {
            if (wall.Planes == 2) break;
            if (BrepMeasures.FaceUnitNormal(face) is not { } normal) return null;
            if (Math.Abs(normal[2]) > 1e-6 || IsParallel(normal, wall.Direction) || IsParallel(normal, alongEnd)) continue;
            if (OfShaft(face)) continue;
            if (endWork > remainingEndWork) return null;
            remainingEndWork -= endWork;
            if (!ClosesEnd(face, normal)) oblique.Add(face);
        }

        bool ClosesEnd(GeoFace face, double[] normal)
        {
            const double tolerance = 1e-6;
            var loop = face.OuterVertices!;
            double start = loop.Min(Run), end = loop.Max(Run);
            bool atStart = start <= runLow + tolerance;
            if (atStart == (end >= runHigh - tolerance)) return false;
            double low = loop.Min(Across), high = loop.Max(Across);
            double Boundary(double[] point) => atStart ? end - Run(point) : Run(point) - start;
            var origin = loop[0];
            double sign = Math.Sign(normal[0] * alongEnd[0] + normal[1] * alongEnd[1]) * (atStart ? -1 : 1);

            // A mitre supports the wall on its inward side. Even where a step meets the mitre, no wall in the
            // end zone may extend past the face's width: a bevel on one corner leaves a separate end beside it.
            foreach (var other in drawn)
            {
                var ring = other.OuterVertices!;
                var previous = ring[^1];
                double from = Boundary(previous);
                foreach (var point in ring)
                {
                    if (sign * (normal[0] * (point[0] - origin[0]) + normal[1] * (point[1] - origin[1])) > tolerance) return false;
                    double to = Boundary(point);
                    if (to > tolerance && Outside(Across(point))) return false;
                    if ((from > tolerance) != (to > tolerance)
                        && Outside(Across(previous) + (Across(point) - Across(previous)) * ((tolerance - from) / (to - from)))) return false;
                    (previous, from) = (point, to);
                }
            }
            return true;

            bool Outside(double offset) => offset < low - tolerance || offset > high + tolerance;
        }

        bool stepped = wall.Planes != 2;
        if (stepped && (tilted || drawn.Count < geometry.ReadFaces.Count || geometry.GhostNodes is { Count: > 0 })) return null;
        // A side counts only where material remains. Check for openings across the whole side even when the cut
        // history allows unequal sides, since coplanar patches can surround a hole without storing an inner ring.
        if ((uneven || stepped) && (wall.Open || Holed(wall.LowSide, wall.Direction) || Holed(wall.HighSide, wall.Direction))) return null;
        if (stepped)
        {
            // Without a stored drive line the sides give one, which the body has to prove below.
            var drive = axis ?? (-wall.Direction[1], wall.Direction[0]);
            var origin = sides[0].Face.OuterVertices![0];
            double Offset(double[] point) => (point[1] - origin[1]) * drive.X - (point[0] - origin[0]) * drive.Y;
            double low = double.PositiveInfinity, high = double.NegativeInfinity;
            double start = double.PositiveInfinity, end = double.NegativeInfinity;
            foreach (var face in drawn)
            {
                foreach (var point in face.OuterVertices!)
                {
                    double offset = Offset(point), run = point[0] * drive.X + point[1] * drive.Y;
                    (low, high) = (Math.Min(low, offset), Math.Max(high, offset));
                    (start, end) = (Math.Min(start, run), Math.Max(end, run));
                }
            }
            if (!(Math.Abs(high - low - width) <= 1e-6)) return null;
            // Ends that happen to be the width apart are not taken for the sides: the body runs farther than it is thick.
            if (axis == null && !(end - start > width + 1e-6)) return null;

            // A side is complete when every step of the wall looks away from it, and then its plane covers the whole side.
            // Steps that look both ways leave neither side complete; a shaft inside the thickness is no step of either.
            double bottom = Across(wall.LowSide[0].OuterVertices![0]), top = Across(wall.HighSide[0].OuterVertices![0]);
            bool lowStepped = false, highStepped = false;
            long remainingRayWork = 1_000_000;
            foreach (var solid in geometry.BrepSolids!)
            {
                // The winding of a decoded face says nothing about its side: a ray from a step across its shell does. The
                // faces such a ray can cross, and the steps among them, seen from the side of the wall.
                List<GeoFace> crossed = [], steps = [];
                long vertices = 0;
                foreach (int index in solid.FaceIndices.Distinct())
                {
                    var face = geometry.ReadFaces[index];
                    if (BrepMeasures.FaceUnitNormal(face) is not { } normal) return null;
                    // Only a vertical face that is not along the ray is crossed by it; the others of an untilted wall are level.
                    if (Math.Abs(normal[2]) > 1e-6 || Math.Abs(normal[0] * wall.Direction[0] + normal[1] * wall.Direction[1]) <= 1e-6)
                        continue;
                    var seen = new GeoFace
                    {
                        OuterVertices = face.OuterVertices!.Select(Seen).ToList(),
                        InnerVertices = face.InnerVertices?.Select(loop => loop.Select(Seen).ToList()).ToList(),
                    };
                    crossed.Add(seen);
                    vertices += seen.OuterVertices.Count + (seen.InnerVertices?.Sum(loop => loop.Count) ?? 0);
                    if (oblique.Exists(other => ReferenceEquals(other, face))) steps.Add(seen);
                    else if (IsParallel(normal, wall.Direction))
                    {
                        double offset = Across(face.OuterVertices![0]);
                        if (offset > bottom + 1e-6 && offset < top - 1e-6 && !OfShaft(face)) steps.Add(seen);
                    }
                }
                // Bound the ray tests, as for the caps of a stepped slab.
                if (steps.Count > 0 && vertices > remainingRayWork / steps.Count) return null;
                remainingRayWork -= vertices * steps.Count;
                foreach (var step in steps)
                {
                    if (LooksUp(step, crossed, OffsetAt) is not { } towardHigh) return null;
                    if (towardHigh) highStepped = true;
                    else lowStepped = true;
                }
            }
            bool lowComplete = !lowStepped && wall.Low >= larger, highComplete = !highStepped && wall.High >= larger;
            return lowComplete || highComplete ? (larger, false) : null;

            // Along the wall, up, and across it: the height a ray of LooksUp rises to is the offset from the low side.
            double[] Seen(double[] point) => [point[1] * wall.Direction[0] - point[0] * wall.Direction[1], point[2],
                point[0] * wall.Direction[0] + point[1] * wall.Direction[1]];

            // A mitred end crosses the wall at an angle, so its offset changes along the wall.
            static double OffsetAt(GeoFace face, double along)
            {
                var from = face.OuterVertices!.MinBy(point => point[0])!;
                var to = face.OuterVertices!.MaxBy(point => point[0])!;
                return from[2] + (to[2] - from[2]) * (along - from[0]) / (to[0] - from[0]);
            }
        }
        return (larger, uneven);

        static bool IsParallel(double[] a, double[] b) => Math.Abs(a[0] * b[0] + a[1] * b[1]) > 1 - 1e-6;

        static bool Holed(List<GeoFace> side, double[] direction) => BrepMeasures.BoundsOpening(
            side.Select(face => (face.OuterVertices!, BrepMeasures.FaceUnitNormal(face) is { } normal
                && normal[0] * direction[0] + normal[1] * direction[1] + normal[2] * direction[2] < 0)).ToList(), direction);
    }
}

/// <summary>The steps of a host's cut-out history that name another element, with the proof a scene needs about all of its
/// steps, also those the list leaves out.</summary>
internal sealed class HostCutSteps : List<(ushort ClassId, int ElementId, bool Cutout)>
{
    // Only a cleanup join is known to leave the outline of its host as it is.
    private const int CleanPairStepClassId = 677;

    /// <summary>True when a step of the cut-out phases is not known to leave the outline of the host as it is.</summary>
    public bool MayCutOutline { get; set; }

    /// <summary>Takes note of one step of the cut-out phases by its Revit 2022 class number, 0 for a class that has none.</summary>
    public void Classify(int classId) => MayCutOutline |= classId != CleanPairStepClassId;
}

/// <summary>Volume, area, perimeter, thickness and the elevations of the top and bottom faces, in internal units; null where unknown.</summary>
internal sealed record HostSolidSizes(double? Volume, double? Area = null, double? Perimeter = null, double? Thickness = null,
    double? Top = null, double? Bottom = null)
{
    /// <summary>Set for a framing member or column, whose <see cref="Volume"/> is the one of the drawn (Fine) detail level.</summary>
    internal MemberSolids? Member { get; init; }

    /// <summary>The volume of the body of a floor that <see cref="Volume"/> does not give; whether Revit shows it depends on the
    /// shape editing of the floor.</summary>
    internal double? BodyVolume { get; init; }

    /// <summary>The highest and lowest point of a floor as high as its layers, where <see cref="Top"/> is not known; a shape edited
    /// floor can be that high without being level.</summary>
    internal (double Top, double Bottom)? LevelSpan { get; init; }

    /// <summary>The area, and for a floor also the volume and perimeter, were compared with Revit's in files of Revit 2022 only.</summary>
    internal bool Only2022 { get; init; }

    /// <summary>The area is the volume over the height of a curved floor, compared in files of Revit 2022 only.</summary>
    internal bool PrismArea { get; init; }
}

/// <summary>Whether a framing member or column is drawn as a placed symbol, whether its shape can be another one at the Medium detail
/// level, and the volume of that level, null where unknown.</summary>
internal sealed record MemberSolids(bool PlacedSymbol, bool MediumDiffers, double? MediumVolume);
