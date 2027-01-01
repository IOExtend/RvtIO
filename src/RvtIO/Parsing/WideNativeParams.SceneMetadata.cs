using RvtIO.Internal;

namespace RvtIO.Parsing;

internal sealed partial class WideNativeParams
{
    internal readonly record struct SceneMetadata((int Material, int Category)? Style, MaterialAppearance? Material,
        double? BasePointElevation = null);

    private const string BasePointKey = "scene:point";

    private static string? SceneMetadataKey(SchemaClass declaring, SchemaField field) => (declaring.Name, field.Name) switch
    {
        ("GStyleElem", "m_pGStyle") => "scene:style",
        ("GPoint", "m_coord") => BasePointKey,
        ("GStyleElem", "m_categoryId") => "scene:m_categoryId",
        ("MaterialElem", "m_pMaterial") => "scene:material",
        ("Material", "m_name") => "scene:m_name",
        ("GStyle", "m_materialElemId") => "scene:styleMaterial",
        ("Material", "m_color") => "scene:color",
        ("Material", "m_shininess") => "scene:shininess",
        ("Material", "m_transparency") => "scene:transparency",
        ("Material", "m_smoothness") => "scene:smoothness",
        _ => null,
    };

    internal SceneMetadata ReadSceneMetadata(WideBlockWalker.Walk walk, int rootClass)
    {
        if (!walk.Exact) return default;
        switch (_walker.Class(rootClass)?.Name)
        {
            case "BasePoint":
            {
                // The point in internal coordinates. More than one point tells nothing.
                double? z = null;
                foreach (var c in walk.Captures)
                    if (c.Key == BasePointKey + "@2" && c.Kind == WideBlockWalker.CaptureKind.Real)
                    {
                        if (z != null || !double.IsFinite(c.Real)) return default;
                        z = c.Real;
                    }
                return new(null, null, z);
            }
            case "GStyleElem":
            {
                int? node = OwnedSceneNode(walk, "scene:style", "GStyle");
                if (node is int style
                    && SceneValue(walk, -1, "scene:m_categoryId", WideBlockWalker.CaptureKind.Integer) is { AtRoot: true } category
                    && category.Integer is >= int.MinValue and <= int.MaxValue
                    && SceneValue(walk, style, "scene:styleMaterial", WideBlockWalker.CaptureKind.Integer) is { } material
                    && material.Integer is >= int.MinValue and <= int.MaxValue)
                    return new(((int)material.Integer, (int)category.Integer), null);
                break;
            }
            case "MaterialElem":
            {
                if (OwnedSceneNode(walk, "scene:material", "Material") is not int node
                    || SceneValue(walk, node, "scene:color", WideBlockWalker.CaptureKind.Integer) is not { } color
                    || color.Integer is < 0 or > 0xffffff) break;
                string? name = SceneValue(walk, node, "scene:m_name", WideBlockWalker.CaptureKind.Text)?.Text;
                long shininess = SceneValue(walk, node, "scene:shininess", WideBlockWalker.CaptureKind.Integer)?.Integer ?? 0;
                float transparency = FinishingFraction("scene:transparency");
                float smoothness = FinishingFraction("scene:smoothness");
                var appearance = new MaterialAppearance(name, (int)color.Integer, (int)shininess,
                    transparency < 0 ? -1 : (int)(transparency * 100), smoothness < 0 ? 0 : (int)(smoothness * 100), transparency);
                return new(null, appearance);

                float FinishingFraction(string key) =>
                    SceneValue(walk, node, key, WideBlockWalker.CaptureKind.Real)?.Real is >= 0 and <= 1 and double fraction
                        ? (float)fraction : -1;
            }
        }
        return default;
    }

    private int? OwnedSceneNode(WideBlockWalker.Walk walk, string key, string className)
    {
        var pointer = SceneValue(walk, -1, key, WideBlockWalker.CaptureKind.PointerClass);
        if (pointer is not { AtRoot: true, Integer: > 0, QueuePosition: >= 0 } owned
            || owned.QueuePosition >= walk.Queue.Count || walk.Queue[owned.QueuePosition] != owned.Integer
            || _walker.Class(walk.Queue[owned.QueuePosition])?.Name != className) return null;
        return owned.QueuePosition;
    }

    private static WideBlockWalker.Capture? SceneValue(WideBlockWalker.Walk walk, int node, string key,
        WideBlockWalker.CaptureKind kind)
    {
        WideBlockWalker.Capture? found = null;
        foreach (var field in walk.Captures)
        {
            if (field.QueueIndex != node || field.Key != key || field.Kind != kind) continue;
            if (found.HasValue) return null;
            found = field;
        }
        return found;
    }
}
