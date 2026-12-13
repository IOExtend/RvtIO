namespace RvtIO.Parsing;

internal sealed partial class WideNativeParams
{
    /// <summary>Dimension.m_refPnts: the counted points a dimension refers to, each a template of three doubles (captured as "@0/0".."@0/2"
    /// for the first point). Neither this key nor <see cref="LinearFormatKey"/> is a key of the Revit 2022 capture list, so
    /// <see cref="Build"/> keeps them out of the element's fields.</summary>
    private const string DimensionPointsKey = "dim:m_refPnts";

    /// <summary>DimensionStyle.m_oLinFormatOptions: the owned FormatOptions of the length format of a dimension type.</summary>
    private const string LinearFormatKey = "dimstyle:m_oLinFormatOptions";

    private const string DimensionSegmentsField = "Dimension.m_ArrSegInfo";

    /// <summary>The point and the saved values of a spot dimension (a root of the Revit 2022 class 3657, SpotElevation) as the Revit 2022
    /// walk keeps them: the point when Dimension.m_refPnts holds exactly one, and then the m_value of the three DimSegValues of the first
    /// DimSegInfo of Dimension.m_ArrSegInfo. The Revit 2022 walk reads DimSegInfo.m_leaderVisibility as the word in front of those values
    /// and keeps them only when it is 0..1000 and none of the three queued an object; the same holds here.</summary>
    private void AddSpotDimension(TfBlockDeserializer.NativeParams np, WideBlockWalker.Walk walk, int rootClassId)
    {
        if (rootClassId < 0 || R22Id(rootClassId) != 3657
            || walk.Captures.Where(c => c.AtRoot && c.Key == DimensionPointsKey + "#").Take(2).ToArray() is not [{ Integer: 1 }])
            return;
        var point = new double[3];
        for (int i = 0; i < 3; i++)
        {
            string key = DimensionPointsKey + "@0/" + i;
            if (walk.Captures.Where(c => c.AtRoot && c.Key == key).Take(2).ToArray()
                is not [{ Kind: WideBlockWalker.CaptureKind.Real, Real: var value }]) return;
            point[i] = value;
        }
        np.SpotPoint = point;

        // the items of an inline array are recorded after their own inline objects: three DimSegValues, then their DimSegInfo
        if (walk.Records.Where(r => r.QueueIndex < 0
                && r.Values.GetValueOrDefault(WideBlockWalker.RootFieldKey) as string == DimensionSegmentsField
                && _walker.Class(r.ClassId)?.Name is "DimSegInfo" or "DimSegValue").Take(4).ToArray()
            is not [var first, var second, var third, var segment]
            || _walker.Class(segment.ClassId)?.Name != "DimSegInfo"
            || segment.Values.GetValueOrDefault("m_leaderVisibility") is not (long and >= 0 and <= 1000))
            return;
        var values = new List<double>(3);
        foreach (var (classId, _, fields) in new[] { first, second, third })
        {
            if (_walker.Class(classId)?.Name != "DimSegValue" || fields.GetValueOrDefault("m_value") is not double value
                || fields.GetValueOrDefault("m_oTextFields") is not 0L || fields.GetValueOrDefault("m_pDimSegValueBase") is not 0L)
                return;
            values.Add(value);
        }
        np.SpotValues = values;
    }

    /// <summary>"174:linearFormatUsesDefault" of a dimension type or the type of a spot dimension (a root of the Revit 2022 class 174 or
    /// 173), as the Revit 2022 walk keeps it: FormatOptions.m_bUseDefault of the one FormatOptions that DimensionStyle.m_oLinFormatOptions
    /// queued.</summary>
    private void AddLinearFormatDefault(TfBlockDeserializer.NativeParams np, WideBlockWalker.Walk walk, int rootClassId)
    {
        if (rootClassId < 0 || R22Id(rootClassId) is not (173 or 174)
            || walk.Captures.Where(c => c.AtRoot && c.Key == LinearFormatKey).Take(2).ToArray()
                is not [{ Kind: WideBlockWalker.CaptureKind.PointerClass, TargetQueueIndex: int format }]
            || _walker.Class(walk.Queue[format])?.Name != "FormatOptions"
            || walk.Records.Where(r => r.QueueIndex == format && _walker.Class(r.ClassId)?.Name == "FormatOptions").Take(2).ToArray()
                is not [var options]
            || options.Values.GetValueOrDefault("m_bUseDefault") is not long useDefault)
            return;
        np.Fields["174:linearFormatUsesDefault"] = (int)useDefault;
    }
}
