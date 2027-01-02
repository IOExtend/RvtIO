namespace RvtIO.Internal;

/// <summary>Stored fields of a wall, floor, roof or ceiling type that its parameters show: the fill of a coarse view (element id,
/// colour as BGR), the CompoundStructure's wrapping and structural layer, and the analytical properties of the type.</summary>
internal readonly record struct HostTypeFields(int PatternId, int Color, int? EndCap, int? OpeningWrapping, int? StructuralLayer)
{
    internal double? Absorptance { get; init; }
    internal int? Roughness { get; init; }
    /// <summary>The variable layer as the record walk of a file with its own schema reads it; a read for scene geometry keeps no
    /// <c>SerializedVariableLayerIndex</c> there.</summary>
    internal int? VariableLayer { get; init; }
    /// <summary>Width in feet and material id of each layer, exterior first.</summary>
    internal (double Width, int Material)[]? Layers { get; init; }
}
