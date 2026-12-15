using System.Runtime.InteropServices;
using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static partial class GRepParserV2
{
    /// <summary>
    /// Makes the vertices of a decoded block that are equal bit for bit one array, at the Fine, the Coarse and the Medium
    /// level each by itself. The faces a surface is tessellated into repeat the corners of their neighbours, and the decoder
    /// gives every corner of every face an array of its own: on a model of pipes many of the vertex arrays repeat another one
    /// of their block. The outer ring and the hole rings of a face stay the lists they were, with the same vertices in the
    /// same order; only the arrays in them are shared, and the origin of a face that was one of its vertices stays that
    /// vertex. No other list is walked; where the decoder gave a face one list both as a ring and as a source loop, the
    /// source loop is that ring and holds what it holds.
    /// </summary>
    /// <remarks>For a block that is complete: after this, a write into a vertex would move it in every face that holds it.
    /// The decoder itself writes into a vertex only while it welds an exact space boundary, which is not decoded here.
    /// The quantity view of a block, which is decoded on demand, and the space boundaries are not shared.</remarks>
    internal static void ShareEqualVertices(GRepData block)
    {
        ShareEqualVerticesOfOneLevel(block);
        if (block.Coarse != null) ShareEqualVerticesOfOneLevel(block.Coarse);
        if (block.Medium is { } medium && !ReferenceEquals(block.Coarse?.Faces, medium.Faces))
            ShareEqualVerticesOfOneLevel(medium);
    }

    private static void ShareEqualVerticesOfOneLevel(GRepData level)
    {
        if (level.Faces.Count < 2) return;
        // by the bits of the three coordinates: a zero and a negative zero stay two vertices
        var first = new Dictionary<(long, long, long), double[]>(LongTripleComparer.Instance);
        foreach (var face in level.Faces)
        {
            if (face.Vertices is { } outer) Share(outer, face);
            if (face.InnerVertices is { } rings)
                foreach (var ring in rings) Share(ring, face);
        }

        void Share(List<double[]> ring, GRepFace face)
        {
            for (int i = 0; i < ring.Count; i++)
            {
                var vertex = ring[i];
                if (vertex is not { Length: 3 }) continue;
                var bits = (BitConverter.DoubleToInt64Bits(vertex[0]), BitConverter.DoubleToInt64Bits(vertex[1]),
                    BitConverter.DoubleToInt64Bits(vertex[2]));
                ref var shared = ref CollectionsMarshal.GetValueRefOrAddDefault(first, bits, out _);
                if (shared == null) shared = vertex;
                else if (!ReferenceEquals(shared, vertex))
                {
                    ring[i] = shared;
                    if (ReferenceEquals(face.OriginIfSet, vertex)) face.Origin = shared;
                }
            }
        }
    }
}
