namespace RvtIO.Meshes;

/// <summary>Options of <see cref="ElementMeshes.Extract"/>.</summary>
public sealed class ElementMeshOptions
{
    /// <summary>Returns an element that is exactly its symbols placed as <see cref="ElementMesh.Placements"/> of shared symbol meshes
    /// (true, the default). False gives every element its own triangles and leaves <see cref="MeshSet.Symbols"/> empty.</summary>
    public bool UseSymbolPlacements { get; set; } = true;

    /// <summary>Includes decoded straight model lines and meshes of reinforcement described by its centre lines.</summary>
    public bool IncludeModelLinesAndReinforcement { get; set; }

    // The scene lists a stair, which has no geometry of its own, as the group of its runs, landings and supports.
    internal bool ListStairs { get; set; }

    /// <summary>Includes the meshes of reinforcement described by its centre lines, without any lines: no model lines and no outlines of
    /// area reinforcement. <see cref="IncludeModelLinesAndReinforcement"/> includes these meshes too. A reinforcement element without
    /// bars to draw is listed without geometry.</summary>
    public bool IncludeReinforcementMeshes { get; set; }

    /// <summary>Includes the finite reference lines of grids and levels for native cache export.</summary>
    public bool IncludeDatumGeometry { get; set; }

    /// <summary>For a family file, shows the round faces round: cylinders, cones and surfaces of revolution are cut finer on the
    /// surfaces the file gives them and carry their normals. Other documents are not changed; default false, which keeps the flat
    /// patches the file stores.</summary>
    public bool SmoothFamilySurfaces { get; set; }
}
