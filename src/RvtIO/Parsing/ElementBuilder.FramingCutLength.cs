using RvtIO.Meshes;
using RvtIO.Model;

namespace RvtIO.Parsing;

internal static partial class ElementBuilder
{
    /// <summary>
    /// yz Justification (StructuralFramingJustification m_yzJustification): 0 Uniform, 1
    /// Independent.
    /// </summary>
    private const int IndependentJustificationParamId = -1152361;

    /// <summary>
    /// The extent of the solids of a straight framing member along its drive line (CurveDriver.m_pCrv GLine
    /// direction), in feet: its Cut Length while no end is coped and both ends share one justification
    /// (<paramref name="sameEnds"/>: an independent justification with equal ends).
    /// </summary>
    internal static double? FramingSolidLength(Element e, bool sameEnds = false)
    {
        if (e.CurveDriverLineDirection is not { } direction || e.FramingCopingDistance != -1
            || e.Geometry is not { PlacedSymbolClipped: false, PlacedSymbolBox: false, UnresolvedSymbol: false, UntriangulatedFaces: 0 } geometry
            || !sameEnds && e.ParameterById(IndependentJustificationParamId)?.Value is not (null or 0))
            return null;
        // Only the faces that the drawing takes count, as in the mesh: an untaken node's faces are not drawn.
        bool dropUntaken = geometry.GhostNodes is not { Count: > 0 } && geometry.HasTakenFaceNode;
        double min = double.MaxValue, max = double.MinValue;
        foreach (var face in geometry.PeekFaces())
            if (ElementMeshes.IsDrawnFace(face.DisplayFace, dropUntaken))
                foreach (var vertex in face.DisplayFace.OuterVertices ?? [])
            {
                double along = vertex[0] * direction.X + vertex[1] * direction.Y + vertex[2] * direction.Z;
                if (along < min) min = along;
                if (along > max) max = along;
            }
        return max > min ? max - min : null;
    }

    internal static void ApplyFramingCutLength(RevitFileInfo info)
    {
        foreach (var e in info.Elements)
            if (e.CategoryId == -2001320 && e.NativeMasterSymbolId != null && FramingSolidLength(e) is double length)
                SetParam(e, -1001384, "STRUCTURAL_FRAME_CUT_LENGTH", StorageType.Double, length);
    }

    private static FramingEndFacts? FramingEnd(TfBlockDeserializer.NativeParams np, IReadOnlyDictionary<string, double> doubles, int end)
    {
        string suffix = end == 0 ? "@0" : "@1";
        if (!np.Fields.TryGetValue("705:m_endOfReferencedElement" + suffix, out int referencedEnd)
            || !np.Fields.TryGetValue("705:m_levelReferenceId" + suffix, out int level)
            || !doubles.TryGetValue("705:m_attachmentDistance" + suffix, out double distance))
            return null;
        return new(referencedEnd, level, distance,
            np.Fields.TryGetValue("2080:m_yJustification" + suffix, out int y) ? y : null,
            np.Fields.TryGetValue("2080:m_zJustification" + suffix, out int z) ? z : null,
            doubles.TryGetValue("2080:m_yOffsets" + suffix, out double yOffset) ? yOffset : null,
            doubles.TryGetValue("2080:m_zOffsets" + suffix, out double zOffset) ? zOffset : null);
    }

    internal static void ApplyFramingCopingDistance(RevitFileInfo info)
    {
        foreach (var e in info.Elements)
            if (e.CategoryId == -2001320 && e.FramingCopingDistance is >= 0 and double distance)
                SetParam(e, -1001559, "STRUCTURAL_FRAME_COPING_DISTANCE", StorageType.Double, distance);
    }

    /// <summary>
    /// Attachment of a column end (AttachInfo 699, m_baseOrTop 1 = top, 0 = base): the offset, the
    /// justification and the "attached" flag of that end, as Offset From Attachment At Top/Base,
    /// Attachment Justification At Top/Base and Top/Base is Attached.
    /// </summary>
    internal static void ApplyColumnAttachments(RevitFileInfo info)
    {
        foreach (var e in info.Elements)
        {
            if (e.CategoryId != -2001330 || e.ColumnAttachment is not { } attachment) continue;
            var (offset, justification, attached, otherOffset, otherJustification) = attachment.IsTop
                ? (-1002557, -1002555, -1002559, -1002558, -1002556)
                : (-1002558, -1002556, -1002560, -1002557, -1002555);
            e.Parameters.RemoveAll(p => p.Id == otherOffset || p.Id == otherJustification);
            SetParam(e, offset, attachment.IsTop ? "COLUMN_TOP_ATTACHMENT_OFFSET_PARAM" : "COLUMN_BASE_ATTACHMENT_OFFSET_PARAM", StorageType.Double, attachment.Offset);
            SetParam(e, justification, attachment.IsTop ? "COLUMN_TOP_ATTACH_JUSTIFICATION_PARAM" : "COLUMN_BASE_ATTACH_JUSTIFICATION_PARAM", StorageType.Integer, attachment.Justification);
            SetParam(e, attached, attachment.IsTop ? "COLUMN_TOP_ATTACHED_PARAM" : "COLUMN_BASE_ATTACHED_PARAM", StorageType.Integer, 1);
        }
    }

    /// <summary>
    /// Moves With Grids (INSTANCE_MOVES_WITH_GRID_PARAM) of the instances that have it (structural
    /// and architectural columns, structural foundations): FamilyInstance.m_useOffsetPos.
    /// </summary>
    internal static void ApplyMovesWithGrids(RevitFileInfo info)
    {
        foreach (var e in info.Elements)
            if (e.CategoryId is -2001330 or -2000100 or -2001300 && e.NativeMasterSymbolId != null && e.InstanceUsesOffsetPosition is bool keeps)
                SetParam(e, -1001371, "INSTANCE_MOVES_WITH_GRID_PARAM", StorageType.Integer, keeps ? 1 : 0);
    }
}
