namespace RvtIO;

/// <summary>Configuration for RVT file reading.</summary>
public class RvtReaderOptions
{
    /// <summary>Path to an optional text dump of the model for CompoundStructure layer extraction. Null to skip.</summary>
    public string? ExternalDumpPath { get; set; }

    /// <summary>Regular expression for the prefix that class names in the external dump carry in front of the class name proper.
    /// Null uses the default shape (capital, lowercase, capital, lowercase, followed by a capital).</summary>
    public string? ExternalDumpClassPrefix { get; set; }

    /// <summary>Ignored: the localized system family names are built into the library. Kept so that existing callers still compile.</summary>
    [Obsolete("Ignored: texts are built in.")]
    public string? RevitLocalizationDirectory { get; set; }

    /// <summary>Locale code (such as "ENU" or "RUS") of the built-in texts that name system families, instead
    /// of the locale the file was saved in. The current profile names them in English whatever the file's locale. Null keeps
    /// the saved locale.</summary>
    public string? SystemFamilyNameLocale { get; set; }

    /// <summary>Keep two faces that share their outline but not their openings as two faces (the decoded geometry merges faces by the
    /// corners of their outline only). The current profile has them as two faces: the cap of a window frame and the cap of the glazing bar behind it
    /// are one rectangle with different holes. Off by default, which keeps the geometry the legacy profile export is built on.</summary>
    public bool SeparateFacesWithDistinctOpenings { get; set; }

    /// <summary>Has no effect. Every release is read by the class numbers and field lists its own file stores, with the 4-byte or the
    /// 8-byte identifiers it uses; no stream is rewritten into the Revit 2022 layout any more.</summary>
    [Obsolete("Has no effect: every file is read by the layout it stores.")]
    public bool R22Layout { get; set; }

    /// <summary>Has no effect. A file is read once, by the layout it stores.</summary>
    [Obsolete("Has no effect: every file is read by the layout it stores.")]
    public bool PreserveWideLayout { get; set; }

    /// <summary>When several partition streams hold a copy of the same element, keep the current copy named by the file's document
    /// increment table and drop the superseded ones before decoding (see <see cref="Parsing.RecordRouting"/>). On by default; set it to false
    /// to decode every copy, as releases before this default did. A file with one partition stream is read the same either way.</summary>
    public bool ResolveCurrentCopies { get; set; } = true;

    /// <summary>Raise the limits that cut a stream while it is recovered from damage: the output of the element table recovery
    /// (256 MiB) and its loop guard (4096 iterations) become the platform array length and unbounded.
    /// For very large models. Off by default.</summary>
    public bool RaiseLimits { get; set; }

    /// <summary>Release the decompressed partition streams before the element model is built instead of keeping them to the end of
    /// the read, so that the model is built with less memory in use. For a caller that keeps only the result of the read, such as a
    /// document opened with <see cref="RvtDocument.Open"/>; the model that is read is the same. It applies to a file read in the
    /// layout the reader ships (a file of Revit 2022 or of an unknown release) and to a file that is read by the class schema it
    /// stores; a file whose class schema cannot be read keeps its streams as without the option.
    /// With the option the reader also drops, for a file of any layout, the geometry blocks it decoded and its per-element
    /// tables as soon as the elements hold what was read from them. Where <see cref="ProjectElementsOnly"/> leaves records
    /// unbuilt, it drops what it holds for them as well. Off by default.</summary>
    public bool ReleasePartitions { get; set; }

    /// <summary>Build only the elements of the project: those of its element table that are no content of the document of a
    /// loaded family, the definitions that exist as a geometry block alone, and of the rest only the ones a built element
    /// refers to (its type, an id among its references or integer parameters, a symbol its geometry places, the material of a
    /// face). The rest is the content of the documents of the loaded families and records that are no longer in the document.
    /// A file of Revit 2022 holds it in two places: as records outside the element table, and as elements of the table whose
    /// own record names their family (the family id). Without the option all of it is built, which on a large project is most
    /// of the elements and of the memory of the read. A family lists the content of its document; that is what it owns and
    /// does not count as a reference to it. The content of a family modelled in place is the body of its instance and is
    /// built as before. With the option the geometry of what is not built is not decoded either, and an
    /// element of the table that is not built stays in the model the way an id of the table without a record does: without
    /// category or geometry. The other elements of the table keep their geometry and the values read from their own
    /// records. A value that a rule derives from all the elements of the model (which element is a type,
    /// the type given to an element whose own one was not decoded) is derived from the built elements only, as it is for a
    /// project read by its own class schema, where the records outside the table are never built. For a consumer that draws or
    /// lists the project, such as a scene. It applies when the element table of the file was read exactly; otherwise every
    /// element is built. It has no effect on a family document (<see cref="RvtDocument.FamilyOwnerId"/>), whose elements are
    /// the content of its family. Off by default.</summary>
    public bool ProjectElementsOnly { get; set; }

    /// <summary>Measure doors, windows and structural columns at the detail levels the IFC export measures them at: the surface of
    /// a door or a window at the Coarse level, the solids of a column at the Medium level. The pass also keeps the Medium geometry
    /// of a column, a framing member and a cable tray fitting for the views a print draws at that level. Only the IFC export and the print read
    /// these, and a document read without them exports other areas and volumes for those elements (from the Fine geometry
    /// or the dimensions) and prints them with the Fine geometry: turn the option off only for a consumer that exports no IFC
    /// and prints nothing, such as a scene. The reader then skips
    /// the pass, and with <see cref="ReleasePartitions"/> it drops the geometry blocks it decoded as soon as the elements are
    /// built, before the finalization passes instead of after them. The elements, their parameters and their geometry are the
    /// same. On by default.</summary>
    public bool DetailLevelQuantities { get; set; } = true;

    /// <summary>An element whose geometry is exactly its symbols placed (an instance of a family) carries the faces of those
    /// symbols placed in the model. With the option they are not kept: <see cref="Model.GeometryData.Faces"/> of such an element
    /// builds them again, the same faces, when it is first read. A consumer that draws the instance from the symbol and its
    /// placement, as a scene does, never reads them, and on a model of many instances they are most of the faces in memory.
    /// An element whose symbols were cut to its bounding box is drawn from the faces that are left and keeps them, unless
    /// <see cref="UndrawnFacesOnDemand"/> is on and the element is never drawn. A consumer that reads the faces of every
    /// element pays for building them twice. Off by default.</summary>
    public bool PlacedFacesOnDemand { get; set; }

    /// <summary>The faces a surface is tessellated into repeat the corners of their neighbours, and each face holds its corners
    /// as arrays of its own. With the option the vertices of one geometry block that are equal bit for bit are one array, which
    /// the faces share: the coordinates, the faces and their vertex lists are the same, and on a model of pipes many of the
    /// vertex arrays are not kept twice. For a consumer that only reads the geometry, as a scene does: writing into a vertex
    /// of one face in place then moves it in every face that shares it. Off by default.</summary>
    public bool ShareEqualVertices { get; set; }

    /// <summary>The circular edge where a cylinder meets a plane square to its axis is sampled for the faces of a body the way Revit's
    /// low detail level samples it: about eight points to the circle of a pipe of the size of a hand. The file stores finer points for
    /// the same edge. With the option the faces take the stored points, so a circle looks round where the default shows a polygon. A
    /// consumer that shows the geometry asks for it; an export that has to equal the low level leaves it off, which is the default.
    /// More faces are built, and the faces of the other kinds of surface do not change.</summary>
    public bool FineCircularEdges { get; set; }

    /// <summary>The bytes of the type catalogue of a family file (the .txt of the same name); null (the default) for none. Its
    /// rows are read into <see cref="RvtDocument.FamilyCatalogTypes"/>; the stored types are read as without it. The text is taken
    /// as UTF-16 or UTF-8 by its byte order mark, else as UTF-8, else as code page 1251, which is an assumption: a caller whose
    /// catalogue is in another code page passes it converted to UTF-8. It has no effect on a project.</summary>
    public byte[]? FamilyTypeCatalog { get; set; }

    /// <summary>Some elements are never drawn by a mesh extraction: a group template and its members, an element outside an exact
    /// element table (a record found outside it, a definition that is a geometry block alone) and, with
    /// <see cref="ProjectElementsOnly"/>, the content of the document of a loaded family. Nothing on the way to a scene reads
    /// the faces of such an element unless an element that may be drawn places it whole: a symbol that is placed as its box
    /// only, or that nothing places, is read by no one. With the option such an element does not keep the faces of its own
    /// geometry block, when the block is faces alone, holds fewer than 128 bytes for each of them, and the element is not a
    /// wall, a floor, a curtain panel or a mullion (the read measures those from their faces). The element keeps a copy of the
    /// bytes of the block instead, and <see cref="Model.GeometryData.Faces"/> decodes it again and builds the same faces when
    /// it is first read. With <see cref="DetailLevelQuantities"/> off, a block of such an element that no placement reads
    /// gives its faces up inside the read itself (when all blocks are decoded, and a large one as soon as it is decoded), so
    /// the peak memory of the read is lower too, not only what the document holds. With <see cref="PlacedFacesOnDemand"/> on
    /// as well, such an element whose geometry is its symbols placed gives up those faces also where the symbols were cut to
    /// its bounding box, when they are at least as many as the faces of the blocks that build them again. On a model with
    /// drawings imported into its families those are most of the faces in memory. A consumer that reads the faces of every
    /// element pays for decoding those blocks twice. Off by default.</summary>
    public bool UndrawnFacesOnDemand { get; set; }

    /// <summary>Collects the streams read, how much of each decoded, and the limits that cut a stream. Null to collect nothing.</summary>
    public RvtReadDiagnostics? Diagnostics { get; set; }

    /// <summary>Opens a private, empty, readable, writable and seekable scratch stream for inflated partition segments.
    /// The reader owns the stream and disposes it when the read ends. Use storage outside managed memory to reduce the
    /// working set. Null keeps the segments in memory.</summary>
    public Func<Stream>? CreatePartitionScratch { get; set; }

    internal bool SceneOnly { get; set; }
    // Scene quantities are also needed in shared reads that cannot use the scene-only shortcuts.
    internal bool ReadSceneHostQuantities { get; set; }

    internal Func<int, int, RvtIO.Internal.GRepData, bool>? PreviewOwnGeometry { get; set; }
    internal bool ReadSourceSceneGeometry { get; set; }
    internal bool ReadSourceCurveLengths { get; set; }
    internal Action<Model.Element>? ArchiveSceneGeometry { get; set; }
    /// <summary>The storage of the scene: the decoded geometry blocks go there, and are read from it after the read as well.</summary>
    internal Parsing.PartitionChunks.Backing? SceneStorage { get; set; }
    internal Action<Model.Element>? ArchiveExportGeometry { get; set; }
    internal Action<Model.Element>? ArchiveSceneParameters { get; set; }

    /// <summary>Receives phase and work-count updates from <see cref="RvtFileReader.Read"/> in the order the phases run.
    /// The reader calls <see cref="IProgress{T}.Report"/> synchronously on the thread that calls <c>Read</c>, one call at a time, and
    /// does not catch an exception the observer throws: it ends the read. <see cref="Progress{T}"/> instead posts each update to the
    /// <see cref="System.Threading.SynchronizationContext"/> it captured when it was created, or to the thread pool when there is none, so
    /// its handler can run after <c>Read</c> has returned and, on the thread pool, out of order. Implement
    /// <see cref="IProgress{T}"/> to see the updates in order on the reading thread.</summary>
    public IProgress<RvtReadProgress>? Progress { get; set; }

    /// <summary>Write diagnostic/progress messages to this TextWriter. Null for silent operation.</summary>
    public TextWriter? DiagnosticOutput { get; set; }
}
