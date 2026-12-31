using RvtIO.BuiltIns;
using RvtIO.Geometry;
using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Parsing;

internal static partial class ElementBuilder
{
    private const ushort CutoutStepClassId = 4137;

    /// <summary>
    /// The quantities of walls, floors, ceilings, roofs, framing members and columns that follow exactly from their own closed
    /// solids; every other shape gets none. Only the scene reads them.
    /// </summary>
    internal static void MeasureHostSolids(Element element, ParsingState state)
    {
        // The record class of a 2022 file is not on the element yet.
        string? recordClass = element.NativeRootClassName
            ?? (state.ElemClassIdx.TryGetValue((uint)element.Id, out ushort tag) && TfBlockDeserializer.TryGetClass(tag, out var schema) ? schema.Name : null);
        bool member = recordClass == "FamilyInstance" && (BuiltInCategory?)element.CategoryId is
            BuiltInCategory.OST_StructuralFraming or BuiltInCategory.OST_StructuralColumns;
        bool wall = recordClass == "SWall", slab = recordClass is "Floor" or "Ceiling";
        bool roof = recordClass is "Roof" or "ProfileRoof";
        if (!member && !wall && !slab && !roof) return;
        // A placed symbol is not the body of this element: its solids miss the cuts of the instance.
        if (element.Geometry is not { BrepSolids.Count: > 0, UntriangulatedFaces: 0, FacesOnDemand: null, PlacedSymbolClipped: false, UnresolvedSymbol: false } geometry
            || geometry.ExactMappedInstances is { Count: > 0 }) return;
        var faces = geometry.ReadFaces;
        var solids = geometry.BrepSolids;
        if (solids.Any(solid => !solid.IsClosed) || solids.SelectMany(solid => solid.FaceIndices).Distinct().Count() != faces.Count) return;

        bool planar = faces.All(face => face.PlaneSurface && !face.CurvedSurface);
        // Null where the history was not decoded, and in a scratch read of the 64-bit layouts: what depends on the cuts stays unknown.
        var cuts = element.CutOutSteps;
        double? volume = BrepMeasures.NodeSolidTotalsCurrent(geometry) is { } total ? total.Volume / BrepMeasures.CubicFeetToCubicMetres
            // An own wall GRep without Geometry node ids is node 0, which keeps no integrals: its one shell of flat faces gives the volume.
            // Several shells may be a body and a void in it, and a negative node or measure is not a body Revit takes.
            : planar && solids.Count == 1 && faces.All(face => face.GeometryNode >= 0)
                && geometry.NodeMeasures?.Any(measure => measure.Volume < 0) != true ? SolidQuantities.OfAllSolids(geometry)?.Volume : null;
        if (wall)
        {
            // Finalization assigns TypeId after archiving. The stored envelope need not equal the sum of vertically arranged layers.
            if (state.SystemOccurrenceTypeIds.GetValueOrDefault((uint)element.Id) is not { BlockCount: 1, TypeId: > 0 and int typeId }) return;
            // The extent of a grid with sweeps counts only because WallArea needs two sides of the wall exactly that far apart.
            double? width = OwnBasicWallTypeWidth(state, (uint)typeId)
                ?? (state.WallTypeSweptGridWidthFeet.TryGetValue((uint)typeId, out double swept) ? swept : null);
            // A curtain wall type has neither a basic wall width nor layers, and Revit lists no Volume for its wall.
            if (width != null || (state.CompoundLayers.GetValueOrDefault((uint)typeId)?.Sum(layer => layer.ThicknessFt) > 0))
                element.SolidSizes = new(volume, planar && width is double validatedWidth ? WallArea(faces, validatedWidth,
                    evenSidesOnly: cuts == null || cuts.Exists(step => step.Cutout && step.ClassId == CutoutStepClassId)) : null);
        }
        else if (slab) element.SolidSizes = SlabSizes(faces, volume, uncut: cuts != null && !cuts.Exists(step => step.Cutout),
            elevations: state.ProjectBasePointElevation() is double z && Math.Abs(z) <= 1e-9);
        // Curved roof surfaces and curved members are not reproduced by Revit's volume in every case.
        // A shell that does not orient as one polyhedron has no exact volume of its own.
        else if (planar && (member || SolidQuantities.OfAllSolids(geometry) != null)) element.SolidSizes = new(volume);
    }

    private static HostSolidSizes? SlabSizes(IReadOnlyList<GeoFace> faces, double? volume, bool uncut, bool elevations)
    {
        var top = new List<GeoFace>();
        var bottom = new List<GeoFace>();
        const double levelTolerance = 1e-6;
        bool curved = false;
        foreach (var face in faces)
        {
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
                double min = double.PositiveInfinity, max = double.NegativeInfinity;
                ExtendZ(face.OuterVertices!, ref min, ref max);
                if (face.InnerVertices is { } holes)
                    foreach (var hole in holes) ExtendZ(hole, ref min, ref max);
                if (!(max - min <= levelTolerance)) return null;
                (normal[2] > 0 ? top : bottom).Add(face);
            }
            // A slab with a tilted face is shaped or sloped: Revit measures some of those by their top face, not by their solid.
            else if (Math.Abs(normal[2]) > 1e-7) return null;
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
        return new(volume, area, perimeter, thickness, high, low);

        static double? Level(List<GeoFace> side)
        {
            double min = double.MaxValue, max = double.MinValue;
            foreach (var face in side)
                ExtendZ(face.OuterVertices!, ref min, ref max);
            return max - min <= levelTolerance ? max : null;
        }

        static void ExtendZ(List<double[]> loop, ref double min, ref double max)
        {
            foreach (var point in loop)
                (min, max) = (Math.Min(min, point[2]), Math.Max(max, point[2]));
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

    /// <summary>The larger side of a wall: the one pair of parallel vertical planes the width of its type apart.</summary>
    private static double? WallArea(IReadOnlyList<GeoFace> faces, double width, bool evenSidesOnly)
    {
        var sides = new List<(double[] Normal, GeoFace Face, double Area)>();
        foreach (var face in faces)
        {
            if (BrepMeasures.FaceUnitNormal(face) is not { } normal || BrepMeasures.NetFaceArea(face) is not { } area) return null;
            if (Math.Abs(normal[2]) <= 1e-6) sides.Add((normal, face, area));
        }

        var directions = new List<double[]>();
        (double Low, double High, int Planes)? found = null;
        foreach (var (direction, _, _) in sides)
        {
            if (directions.Exists(known => IsParallel(known, direction))) continue;
            directions.Add(direction);
            var planes = new List<(double Offset, double Area)>();
            foreach (var (normal, face, area) in sides)
            {
                if (!IsParallel(normal, direction)) continue;
                var point = face.OuterVertices![0];
                double offset = point[0] * direction[0] + point[1] * direction[1];
                int index = planes.FindIndex(plane => Math.Abs(plane.Offset - offset) <= 1e-6);
                if (index < 0) planes.Add((offset, area));
                else planes[index] = (planes[index].Offset, planes[index].Area + area);
            }
            var low = planes.MinBy(plane => plane.Offset);
            var high = planes.MaxBy(plane => plane.Offset);
            if (Math.Abs(high.Offset - low.Offset - width) > 1e-6) continue;
            if (found != null) return null;
            found = (low.Area, high.Area, planes.Count);
        }

        // A third plane is a step of the layers. Sides that differ around a cutout are not all the larger one in Revit.
        if (found is not { Planes: 2 } wall) return null;
        return Math.Abs(wall.High - wall.Low) <= 1e-6 || !evenSidesOnly ? Math.Max(wall.Low, wall.High) : null;

        static bool IsParallel(double[] a, double[] b) => Math.Abs(a[0] * b[0] + a[1] * b[1]) > 1 - 1e-6;
    }
}

/// <summary>Volume, area, perimeter, thickness and the elevations of the top and bottom faces, in internal units; null where unknown.</summary>
internal sealed record HostSolidSizes(double? Volume, double? Area = null, double? Perimeter = null, double? Thickness = null,
    double? Top = null, double? Bottom = null);
