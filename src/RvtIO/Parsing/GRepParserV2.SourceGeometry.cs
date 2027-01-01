using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static partial class GRepParserV2
{
    /// <summary>Feeds decoded source-schema objects to the same model selection and tessellation as the serialized reader.</summary>
    internal sealed class SourceGeometry(int elementId, ushort rootClass, NativeGRepReader.Geometry primitives, int nodeCount)
    {
        private readonly Cur cursor = new()
        {
            ElementId = elementId,
            RootClass = rootClass,
            RootBoundingBox = primitives.BoundingBox,
            RootTightBoundingBox = primitives.TightBoundingBox,
            Queue = new(nodeCount),
            QueueLinks = new(nodeCount),
        };

        internal void AddNode(ushort type, uint handle, int parent, string field) =>
            Enqueue(cursor, type, unchecked((int)handle), field, parent);

        internal void SetNodeInfo(uint handle, int tag, int control, int category, uint flags) =>
            cursor.ObjectGInfo[unchecked((int)handle)] = (tag, control, category, flags);

        internal void SetFace(uint handle, bool hasFirstLoop, int? material, uint? flags, SurfaceRec? surface)
        {
            cursor.FaceOrder.Add(handle);
            cursor.FaceHasFirstLoop[handle] = hasFirstLoop;
            if (material is int materialId) cursor.FaceRenderStyle[handle] = materialId;
            if (flags is uint storedFlags) cursor.FaceFlagsV9[handle] = storedFlags;
            if (surface is { } decoded) cursor.DirectSurfaceByFace[handle] = decoded;
        }

        internal void AddLoop(int index, uint face, uint first, uint last, byte open, bool isLastLoop)
        {
            cursor.SpaceEdgeLoops.Add(index, new() { Face = face, Next = first, Prev = last, Open = open });
            if (isLastLoop) cursor.LastLoops.Add(index);
        }

        internal void AddEdge(EdgeRec edge) => cursor.Edges.Add(edge);

        internal void AddCurve(uint handle, ArcRec curve) => cursor.Curves[handle] = curve;

        internal void AddConditionValue(int index, string field, int value)
        {
            if (field == "m_negateDirCondition")
            {
                cursor.QueueBytes[index] = new() { [field] = [(byte)value] };
                return;
            }
            if (!cursor.QueueInts.TryGetValue(index, out var fields)) cursor.QueueInts[index] = fields = new();
            fields[field] = value;
        }

        internal GRepData? Build(Func<long, int> runtimeId, bool includeDetailLevels, bool fineCircularEdges = false, bool keepSurfaces = false)
        {
            foreach (var instance in primitives.Instances)
            {
                int symbol = runtimeId(instance.SymbolId);
                if (symbol > 0 && ShouldAttachSymbolGeometry(cursor.Queue[instance.NodeIndex].Cls))
                    cursor.Instances.Add(new(symbol, instance.Transform, instance.NodeIndex));
            }
            foreach (var mesh in primitives.Meshes)
            {
                cursor.PolyMeshes.Add(mesh.Topology);
                if (mesh.MaterialId is long material)
                    cursor.QueueInts[mesh.Topology.OwnerQueueIndex] = new() { ["m_materialID"] = runtimeId(material) };
            }
            bool priorFineEdges = t_fineCircularEdges, priorKeepSurfaces = t_keepSurfaces;
            t_fineCircularEdges = fineCircularEdges;
            t_keepSurfaces = keepSurfaces;
            try
            {
                var geometry = BuildRepresentation(cursor);
                if (geometry is { HasDetailLevelAlternatives: true })
                {
                    if (includeDetailLevels) PopulateVisibleDetailLevels(cursor, geometry, replay: null);
                    // Medium is left unbuilt here: a condition that treats it like Fine gives no other body.
                    else geometry.HasDetailLevelAlternatives = !SameDetailFilters(cursor, FineDetailLevel, MediumDetailLevel);
                }
                return geometry;
            }
            finally
            {
                t_fineCircularEdges = priorFineEdges;
                t_keepSurfaces = priorKeepSurfaces;
            }
        }
    }
}
