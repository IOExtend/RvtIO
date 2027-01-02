namespace RvtIO.Scene;

/// <summary>Options of <see cref="RvtSceneReader"/>.</summary>
public sealed class RvtSceneOptions
{
    /// <summary>The key of the model in the scene (<c>SceneModel.Key</c>). With the <c>SourceId</c> of an element it identifies the
    /// element outside the scene, so it must stay the same for every conversion of one file. Null takes the file name without its
    /// directory (with the extension) when a path is read; a stream, or a document passed as it is, has no file name and needs this key.</summary>
    public string? ModelKey { get; set; }

    /// <summary>Receives file-read progress for <see cref="RvtSceneReader.Read(string, RvtSceneOptions?)"/>.
    /// Applies when the adapter opens the file. It is <see cref="RvtReaderOptions.Progress"/> of that read, with the same guarantees on
    /// order and thread; the last update, <c>complete</c>, ends the file read, and the meshes and the scene are built after it.</summary>
    public IProgress<RvtReadProgress>? ReadProgress { get; set; }

    /// <summary>Receives completed and total drawable element counts during mesh extraction, on the calling thread.
    /// Starts at zero and ends when the drawable elements are processed, before mapping them into the scene.</summary>
    public IProgress<(int Completed, int Total)>? MeshProgress { get; set; }

    /// <summary>Opens scratch storage for inflated partitions when the scene reader opens a file.
    /// The factory follows the contract of <see cref="RvtReaderOptions.CreatePartitionScratch"/>.</summary>
    public Func<Stream>? CreatePartitionScratch { get; set; }

    /// <summary>Includes straight model lines and reinforcement described by its centre lines.</summary>
    public bool IncludeModelLinesAndReinforcement { get; set; }

    /// <summary>Includes reinforcement described by its centre lines as triangles, without any lines: no model lines and no outlines of area
    /// reinforcement. For a viewer that draws triangles alone; <see cref="IncludeModelLinesAndReinforcement"/> includes this
    /// reinforcement too. A reinforcement element without bars to draw is listed without geometry.</summary>
    public bool IncludeReinforcementMeshes { get; set; }

    /// <summary>Includes reference geometry for project grids and levels.</summary>
    public bool IncludeDatumGeometry { get; set; }

    /// <summary>Takes the elements and their geometry from the records of the project alone when <see cref="RvtSceneReader"/> opens a
    /// file that has its own class schema, which reads less than the full read. Off by default.</summary>
    public bool ReadSourceSceneGeometry { get; set; }

    /// <summary>Receives at most one partial scene while source project geometry is still being decoded.
    /// It contains a bounded selection of real geometry without element properties. Some files produce
    /// only the complete scene. The callback runs on the calling thread.</summary>
    public Action<IOScene.SceneDocument>? EarlyGeometryPreview { get; set; }

    /// <summary>Draws the circular edges of cylinders with the points the file stores, so a circle looks round instead of a polygon
    /// of about eight sides. It is <see cref="RvtReaderOptions.FineCircularEdges"/> of the read, and for a family file it also cuts
    /// the curved faces finer on their surfaces (<see cref="RvtIO.Meshes.ElementMeshOptions.SmoothFamilySurfaces"/>); default false,
    /// which keeps the scene equal to Revit's low detail level, except in a family file whose saved type is computed: its scene
    /// takes the computed meshes of that type, whose round forms are cut fine with the option or without. More faces are built,
    /// so a viewer of a single family asks for it and a viewer of a large project leaves it off.</summary>
    public bool FineCircularEdges { get; set; }

    /// <summary>Gives the types of a family file other than its saved one as a program a page computes them with
    /// (<see cref="RvtSceneFamilyTypes.Program"/>) instead of computing their instances here; default false. A scene does not
    /// grow with the number of types then, and the consumer runs JavaScript to show them.</summary>
    public bool FamilyTypeProgram { get; set; }

    /// <summary>The bytes of the type catalogue of a family file (<see cref="RvtReaderOptions.FamilyTypeCatalog"/>), for the path
    /// and stream reader methods; its types are listed in <see cref="RvtSceneResult.CatalogTypes"/>. Null (default) for none. A
    /// caller who opens the document passes it to the reader options.</summary>
    public byte[]? FamilyTypeCatalog { get; set; }
}
