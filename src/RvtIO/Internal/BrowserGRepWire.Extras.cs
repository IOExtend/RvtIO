// The records the geometry data refers to for drawing: the strokes below the Fine level, the lines that face the view, the
// pipe elbow, the material regions and the pattern of a face. A field added to GRepData, GRepFace or GRepInstance must be added
// to the writers and readers of the wire, or a read through scratch storage or workers loses it.
using RvtIO.Internal;

namespace RvtIO;

internal sealed partial class BrowserGRepWire
{
    private void WriteStyledModelLine(StyledModelLine value)
    {
        WriteDoubles(value.Start);
        WriteDoubles(value.End);
        Writer.Write(value.StyleId);
    }

    private StyledModelLine ReadStyledModelLine() => new(ReadDoubles()!, ReadDoubles()!, Reader.ReadInt32());

    private void WriteViewFacingLine(ViewFacingLine value)
    {
        WriteDoubles(value.Start);
        WriteDoubles(value.End);
        WriteDoubles(value.Axis);
        Writer.Write(value.StyleId);
        WriteNullable(value.DetailCondition, condition => { Writer.Write(condition.Comparison); Writer.Write(condition.Level); });
        WriteList(value.HiddenAlong, direction => { WriteDoubles(direction); });
    }

    private ViewFacingLine ReadViewFacingLine() => new(ReadDoubles()!, ReadDoubles()!, ReadDoubles()!, Reader.ReadInt32(),
        ReadNullable(() => (Reader.ReadInt32(), Reader.ReadInt32())), ReadList(() => ReadDoubles()!) as double[][]);

    private void WriteCoarsePipeElbow(CoarsePipeElbow value)
    {
        WriteDoubles(value.Corner);
        Writer.Write(value.Radius);
        WriteDoubles(value.Start);
        WriteDoubles(value.End);
        WriteList(value.Strokes, stroke => { WriteRef(stroke, WriteStyledModelLine); });
    }

    private CoarsePipeElbow ReadCoarsePipeElbow() => new(ReadDoubles()!, Reader.ReadDouble(), ReadDoubles()!, ReadDoubles()!,
        ReadList(() => ReadRef(ReadStyledModelLine)!)!);

    private void WriteSurfaceRegion(SurfaceMaterialRegion value)
    {
        Writer.Write(value.MaterialId);
        WriteList(value.Outer, point => { WriteDoubles(point); });
        WriteList(value.Holes, hole => { WriteList(hole, point => { WriteDoubles(point); }); });
        Writer.Write(value.Tag.HasValue);
        if (value.Tag is int tag) Writer.Write(tag);
    }

    private SurfaceMaterialRegion ReadSurfaceRegion() => new(Reader.ReadInt32(),
        (ReadList(() => ReadDoubles()!) as List<double[]>)!,
        (ReadList(() => (ReadList(() => ReadDoubles()!) as List<double[]>)!) as List<List<double[]>>)!)
    {
        Tag = Reader.ReadBoolean() ? Reader.ReadInt32() : null,
    };

    private void WriteModelPattern(ModelFacePattern value)
    {
        Writer.Write(value.PatternId);
        WriteDoubles(value.Origin);
        WriteDoubles(value.U);
        WriteDoubles(value.V);
        Writer.Write(value.Color);
    }

    private ModelFacePattern ReadModelPattern() =>
        new(Reader.ReadInt32(), ReadDoubles()!, ReadDoubles()!, ReadDoubles()!, Reader.ReadInt32());
}
