using System.Buffers.Binary;

namespace RvtIO.Parsing;

internal sealed partial class NativeGRepReader
{
    private const string Profile1 = "profile1";
    private const string Profile2 = "profile2";
    private const string Apex1 = "profileApex1";
    private const string Apex2 = "profileApex2";
    private const string CurveParams = "curveParams";
    private const string CurveCenter = "curveCenter";
    private const string CurveX = "curveX";
    private const string CurveY = "curveY";
    private const string CurveRadius = "curveRadius";
    private const string CurveSecondRadius = "curveSecondRadius";

    private static string? CaptureProfileField(SchemaClass declaring, SchemaField field) => (declaring.Name, field.Name) switch
    {
        ("SurfRev", "m_pProfileCurve") or ("RuledSurf", "m_pProfileCurve1") => Profile1,
        ("RuledSurf", "m_pProfileCurve2") => Profile2,
        ("RuledSurf", "m_Point1") => Apex1,
        ("RuledSurf", "m_Point2") => Apex2,
        ("GCurve", "m_endParams") => CurveParams,
        ("GLine", "m_origin") or ("GArc" or "GEllipse", "m_center") => CurveCenter,
        ("GLine", "m_dirVec") or ("GArc" or "GEllipse", "m_xVec") => CurveX,
        ("GArc" or "GEllipse", "m_yVec") => CurveY,
        ("GArc", "m_radius") or ("GEllipse", "m_xLen") => CurveRadius,
        ("GEllipse", "m_yLen") => CurveSecondRadius,
        _ => null,
    };

    private static GRepParserV2.SurfaceRec? ReadProfileSurface(byte[] data, WideBlockWalker.Walk walk, int index,
        GRepParserV2.SurfKind kind, ReadOnlySpan<WideBlockWalker.Capture> fields)
    {
        int start = walk.QueueStart[index];
        const int envelopeBytes = 4 * sizeof(double);
        int originAt = start + envelopeBytes + sizeof(byte);
        if (ReadDoubles(data, start, 4) is not { } envelope
            || !TryValue(fields, Profile1, WideBlockWalker.CaptureKind.PointerClass, out var profile)) return null;

        var result = new GRepParserV2.SurfaceRec
        {
            Kind = kind, Env = envelope, Orient = data[start + envelopeBytes], ProfileHandle = Handle(data, profile),
        };
        if (kind == GRepParserV2.SurfKind.Ruled)
        {
            if (!TryValue(fields, Profile2, WideBlockWalker.CaptureKind.PointerClass, out var second)) return null;
            result.ProfileHandle2 = Handle(data, second);
            result.P1 = new double[3];
            result.P2 = new double[3];
            return ReadVector(fields, Apex1, result.P1) && ReadVector(fields, Apex2, result.P2) ? result : null;
        }

        const int vectorBytes = 3 * sizeof(double);
        if (profile.ValueOffset - originAt != 4 * vectorBytes
            || ReadDoubles(data, originAt, 3) is not { } origin
            || ReadDoubles(data, originAt + vectorBytes, 3) is not { } x
            || ReadDoubles(data, originAt + 2 * vectorBytes, 3) is not { } y
            || ReadDoubles(data, originAt + 3 * vectorBytes, 3) is not { } z) return null;
        result.O = origin;
        result.X = x;
        result.Y = y;
        result.Z = z;
        return result;
    }

    private GRepParserV2.ArcRec? ReadProfileCurve(byte[] data, WideBlockWalker.Walk walk, int index, SchemaClass type,
        ReadOnlySpan<WideBlockWalker.Capture> fields)
    {
        if (!TryValue(fields, CurveParams + "@0", WideBlockWalker.CaptureKind.Real, out var t0)
            || !TryValue(fields, CurveParams + "@1", WideBlockWalker.CaptureKind.Real, out var t1)
            || !double.IsFinite(t0.Real) || !double.IsFinite(t1.Real)) return null;

        int end = index + 1 < walk.QueueStart.Count ? walk.QueueStart[index + 1] : walk.Position;
        if (type.Name == "GNurbSpline")
        {
            if (t0.ValueOffset < 0 || !HasNurbLayout(type)) return null;
            return GRepParserV2.TryDecodeNurbSplinePayload(data, t0.ValueOffset, end, out var spline, out int consumed)
                && consumed == end - t0.ValueOffset ? spline : null;
        }
        if (type.Name == "GHermiteSpline")
            return ReadHermiteCurve(data, type, t1.ValueOffset, end);

        if (type.Name is not ("GLine" or "GEllipse" or "GArc")) return null;
        var curve = new GRepParserV2.ArcRec { T0 = t0.Real, T1 = t1.Real };
        if (!ReadVector(fields, CurveCenter, curve.C) || !ReadVector(fields, CurveX, curve.X)) return null;
        if (type.Name == "GLine") return curve;
        if (!ReadVector(fields, CurveY, curve.Y) || !ReadCoordinate(fields, CurveRadius, out curve.R)
            || Math.Abs(curve.R) is <= 1e-9 or >= 1e5) return null;
        if (type.Name == "GEllipse" && (!ReadCoordinate(fields, CurveSecondRadius, out curve.RY)
            || Math.Abs(curve.RY) is <= 1e-9 or >= 1e5)) return null;
        return curve;
    }

    private bool HasNurbLayout(SchemaClass type) => type.Fields.Where(field => field.Stored).ToArray() is
        [
            { Name: "m_Degree", Type: 4, Mods: 0 },
            { Name: "m_Closed", Type: 1, Mods: 0 },
            { Name: "m_Rational", Type: 1, Mods: 0 },
            { Name: "m_ctrlPoints", Type: 14, Mods: 80, Ref: int pointId },
            { Name: "m_Knots", Type: 7, Mods: 80 },
        ]
        && walker.Class(pointId) is { Name: "WPoint", Base: 0 } point
        && point.Fields.Where(field => field.Stored).ToArray() is
            [{ Name: "m_w", Type: 7, Mods: 0 }, { Name: "m_Point", Type: 7, Mods: 16, Fixed: 3 }];

    private GRepParserV2.ArcRec? ReadHermiteCurve(byte[] data, SchemaClass type, int lastParameterAt, int end)
    {
        if (lastParameterAt < 0 || type.Fields.Where(field => field.Stored).ToArray() is not
            [{ Name: "m_Periodic", Type: 1, Mods: 0 }, { Name: "m_NodeArray", Type: 14, Mods: 80, Ref: int nodeId }]
            || walker.Class(nodeId) is not { Name: "SplineNode", Base: 0 } node
            || node.Fields.Where(field => field.Stored).ToArray() is not { Length: 3 } members) return null;
        // Revit 2027 stores the parameter of a node after its point and tangent, the earlier releases before them.
        int parameterAt, vectorsAt;
        if (members is [{ Name: "m_iParametr", Type: 7, Mods: 0 }, { Name: "m_iPoint", Type: 7, Mods: 16, Fixed: 3 },
                { Name: "m_iTangent", Type: 7, Mods: 16, Fixed: 3 }])
            (parameterAt, vectorsAt) = (0, sizeof(double));
        else if (members is [{ Name: "m_iPoint", Type: 7, Mods: 16, Fixed: 3 }, { Name: "m_iTangent", Type: 7, Mods: 16, Fixed: 3 },
                { Name: "m_iParametr", Type: 7, Mods: 0 }])
            (parameterAt, vectorsAt) = (6 * sizeof(double), 0);
        else return null;

        int countAt = lastParameterAt + sizeof(double) + sizeof(byte);
        if (end - (long)countAt < sizeof(uint)) return null;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(countAt));
        int at = countAt + sizeof(uint);
        const int nodeBytes = 7 * sizeof(double);
        if (count < 2 || count * (long)nodeBytes != end - at) return null;
        var nodes = new List<GRepParserV2.HermiteNode>((int)count);
        for (; at < end; at += nodeBytes)
        {
            double t = BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(at + parameterAt));
            if (!double.IsFinite(t) || ReadDoubles(data, at + vectorsAt, 3) is not { } position
                || ReadDoubles(data, at + vectorsAt + 3 * sizeof(double), 3) is not { } tangent) return null;
            nodes.Add(new() { T = t, Point = position, Tangent = tangent });
        }
        nodes.Sort((left, right) => left.T.CompareTo(right.T));
        return new GRepParserV2.ArcRec { T0 = nodes[0].T, T1 = nodes[^1].T, HermiteNodes = nodes };
    }
}
