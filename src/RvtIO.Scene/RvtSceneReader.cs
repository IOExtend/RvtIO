using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using IOScene;
using RvtIO.BuiltIns;
using RvtIO.Compact;
using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;

namespace RvtIO.Scene;

/// <summary>
/// Turns a Revit document into a scene (<see cref="SceneDocument"/>): one model, one element per drawable element of the document
/// with its triangle meshes (<see cref="ElementMeshes"/>), its names and its parameters, plus building storeys and decoded grid axes.
/// </summary>
/// <remarks>
/// <para>Lengths are converted from feet to metres (x 0.3048) into the internal coordinates of the document, Z up. A symbol that
/// elements place whole (<see cref="MeshSet.Symbols"/>) is one geometry per mesh, in the frame of its family, and each placement
/// is one instance per mesh with the placement's transform; a mirrored placement keeps its transform, so the winding of the
/// symbol's triangles is not changed. A mesh of an element's own is a geometry used once: its vertices are relative to the
/// lowest corner of the element's own meshes, which is the translation of its instances. Normals and indices are those of
/// the meshes. A mesh with a material has the instance material of that material element: its name and, where the file
/// gives it, its colour (else a neutral grey).</para>
/// <para>An element's <c>SourceId</c> is its Revit UniqueId, <c>IfcGuid</c> the GlobalId Revit's IFC export gives it (its valid
/// built-in IfcGUID parameter, else the export id of its UniqueId), <c>Category</c> the English name of its built-in category (else the
/// category the reader gives), <c>TypeName</c> the name of its type element; a
/// reinforcing bar has the name of its stored bar type as both its name and its type name. Its parameters are the property set
/// <c>revit:instance</c>; the parameters of its type are the property set <c>revit:type</c>, one set shared by every element of
/// the type. A parameter whose value the reader only estimates (<see cref="Parameter.IsApproximate"/>) is left out. The key of
/// a built-in parameter is <c>revit:bip:&lt;id&gt;</c>, other parameters have no key.</para>
/// <para>The name of a parameter is the caption Revit shows in English. Its value is the text Revit shows, with the invariant culture and
/// a metric unit, and only where that text is known: a string is the stored text; a double is its value in the unit of the parameter's
/// spec and the unit symbol (<c>3200.4 mm</c>); an integer is Yes or No, a number, or the text of a choice; a reference is the name of the
/// level, material or phase. A built-in number, integer or reference that the reader only fills in, neither stored in the file nor derived exactly from
/// it, is left out, and so is a stationing, distance, roughness of a duct, reinforcement area, site angle or rotation,
/// whose label follows the document's format. Typed property values are not written.</para>
/// </remarks>
public static class RvtSceneReader
{
    private const double MetresPerFoot = 0.3048;
    private const int ModelId = 1;

    /// <summary>Reads the Revit file at <paramref name="path"/> with the options the RvtIO command line tool reads it with for an
    /// IFC export (the Revit 2022 layout, English system family names, faces with distinct openings kept apart) and turns it
    /// into a scene. The read builds the elements of the project only (<see cref="RvtReaderOptions.ProjectElementsOnly"/>) and
    /// releases the partition streams (<see cref="RvtReaderOptions.ReleasePartitions"/>). The diagnostics also report the read:
    /// a stream a reader limit cut (<c>read-cut</c>) and the members of a stream that failed to decode, were rebuilt by
    /// structural recovery or decoded without a matching checksum (<c>failed-members</c>, <c>recovered-members</c>,
    /// <c>unverified-members</c>), and a partition stream whose structure ended early (<c>stopped-early</c>).</summary>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty, or <see cref="RvtSceneOptions.ModelKey"/> is empty.</exception>
    public static RvtSceneResult Read(string path, RvtSceneOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string key = options?.ModelKey ?? Path.GetFileName(path);
        if (key.Length == 0) throw new ArgumentException("The model key is empty.", nameof(options));
        var readDiagnostics = new RvtReadDiagnostics();
        var document = RvtDocument.Open(path, ReaderOptions(readDiagnostics, options));
        return Map(document, ExtractSceneMeshes(document, options), key, options, ReadDiagnostics(readDiagnostics));
    }

    /// <summary>Reads a scene and its diagnostics from a readable, seekable RVT stream with the same
    /// reader options as <see cref="Read(string, RvtSceneOptions?)"/>. The stream is read from its beginning, whatever its position,
    /// and only read: it is never written to, shortened or closed, also when it is writable.</summary>
    /// <remarks>A failure of the stream itself, such as an <see cref="IOException"/> or a cancellation, is thrown as the stream threw
    /// it; it is not reported as a file that is cut or damaged.</remarks>
    /// <param name="stream">The RVT input stream, which the caller keeps.</param>
    /// <param name="options">Scene options with a nonempty <see cref="RvtSceneOptions.ModelKey"/>: a stream has no file name to take it from.</param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> or <paramref name="options"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="stream"/> is not readable or not seekable, or is closed, or
    /// <see cref="RvtSceneOptions.ModelKey"/> is null or empty.</exception>
    /// <exception cref="RvtInputException">The stream is empty, is not a compound file, or is cut or damaged.</exception>
    /// <exception cref="RvtLimitException">A stream that requires an array is longer than one array can hold, or a file
    /// with no project partitions contains a source element ID above the range of document-local keys.</exception>
    public static RvtSceneResult ReadStream(Stream stream, RvtSceneOptions options) =>
        ReadStreamCore(stream, options, null);

    /// <summary>Reads a scene and keeps its triangle buffers, intermediate faces, waiting geometry records and
    /// element parameters in a separate temporary stream.
    /// The caller owns that stream and keeps it open until the scene is no longer needed.</summary>
    /// <param name="stream">The readable, seekable RVT input.</param>
    /// <param name="options">The options of the read, including the required model key.</param>
    /// <param name="triangleScratch">An empty, readable, writable, seekable stream distinct from the input
    /// and any partition scratch stream. Its contents are written during conversion and read while rendering or exporting the scene.</param>
    /// <exception cref="ArgumentException">The triangle scratch stream is not empty or separate, or does not support
    /// reading, writing and seeking.</exception>
    public static RvtSceneResult ReadStream(Stream stream, RvtSceneOptions options, Stream triangleScratch)
    {
        ArgumentNullException.ThrowIfNull(triangleScratch);
        if (ReferenceEquals(stream, triangleScratch) || !triangleScratch.CanRead || !triangleScratch.CanWrite
            || !triangleScratch.CanSeek || triangleScratch.Length != 0)
            throw new ArgumentException("Use a separate, empty, readable, writable, seekable triangle scratch stream.", nameof(triangleScratch));
        return ReadStreamCore(stream, options, triangleScratch);
    }

    private static RvtSceneResult ReadStreamCore(Stream stream, RvtSceneOptions options, Stream? triangleScratch)
    {
        ArgumentNullException.ThrowIfNull(options);
        string key = RequiredKey(options);
        var readDiagnostics = new RvtReadDiagnostics();
        var readerOptions = ReaderOptions(readDiagnostics, options);
        if (triangleScratch != null && readerOptions.CreatePartitionScratch is { } createPartitionScratch)
            readerOptions.CreatePartitionScratch = () =>
            {
                var partitionScratch = createPartitionScratch();
                if (ReferenceEquals(partitionScratch, triangleScratch))
                    throw new ArgumentException("Partition scratch must be separate from triangle scratch.", nameof(options));
                return partitionScratch;
            };
        var scratch = triangleScratch == null ? null : new SceneMeshScratch(triangleScratch,
            Environment.GetEnvironmentVariable("RVTIO_REUSE_STORED_SCENE_ARRAYS") is { } reuse
                ? reuse == "1" : OperatingSystem.IsBrowser());
        if (scratch != null)
        {
            readerOptions.ArchiveSceneGeometry = scratch.ArchiveGeometry;
            readerOptions.SceneStorage = scratch.Storage;
            readerOptions.ArchiveSceneParameters = scratch.ArchiveParameters;
        }
        var document = RvtDocument.OpenStream(stream, readerOptions);
        var meshes = ExtractSceneMeshes(document, options, scratch);
        bool traceScratch = OperatingSystem.IsBrowser() && scratch != null;
        if (traceScratch)
            Console.WriteLine($"IOExtend parameter scratch reused {scratch!.ReusedParameterCapacity} bytes of capacity, shared texts saved {scratch.SavedParameterTextBytes} encoded bytes");
        long mapStart = traceScratch ? Stopwatch.GetTimestamp() : 0;
        long mapAllocated = traceScratch ? GC.GetAllocatedBytesForCurrentThread() : 0;
        long mapOffset = traceScratch ? triangleScratch!.Length : 0;
        var scene = Map(document, meshes, key, options, ReadDiagnostics(readDiagnostics), scratch);
        if (traceScratch)
            Console.WriteLine($"IOExtend scene mapping: {(long)Stopwatch.GetElapsedTime(mapStart).TotalMilliseconds} ms, "
                + $"{GC.GetAllocatedBytesForCurrentThread() - mapAllocated} allocated bytes, {triangleScratch!.Length - mapOffset} appended bytes");
        return scene;
    }

    internal static RvtReaderOptions ReaderOptions(RvtReadDiagnostics diagnostics, RvtSceneOptions? options)
        => new()
        {
            SceneOnly = true,
            ReadSceneHostQuantities = true,
            ReadSourceSceneGeometry = options?.ReadSourceSceneGeometry == true,
            SystemFamilyNameLocale = "ENU",
            SeparateFacesWithDistinctOpenings = true,
            // The scene is mapped from the document alone, so the raw partitions would only raise the peak memory of the read.
            ReleasePartitions = true,
            // A scene draws the project: the records outside its element table and the content of the documents of its loaded
            // families are not built for it, unless an element refers to them.
            ProjectElementsOnly = true,
            // Only the IFC export and the print read the measures and the geometry at the other detail levels.
            DetailLevelQuantities = false,
            // An instance is drawn from its symbol and its placement: the faces of the symbol placed in the model are not kept.
            PlacedFacesOnDemand = true,
            // A scene reads the vertices and writes none: the equal ones of a block need not be kept apart.
            ShareEqualVertices = true,
            // An element that is never drawn and that nothing places whole keeps no faces of its own, and none of the
            // symbols it places.
            UndrawnFacesOnDemand = true,
            FineCircularEdges = options?.FineCircularEdges ?? false,
            FamilyTypeCatalog = options?.FamilyTypeCatalog,
            Diagnostics = diagnostics,
            Progress = options?.ReadProgress,
            CreatePartitionScratch = options?.CreatePartitionScratch,
            PreviewOwnGeometry = CreateGeometryPreview(options),
        };

    private static Func<int, int, Internal.GRepData, bool>? CreateGeometryPreview(RvtSceneOptions? options)
    {
        if (options?.EarlyGeometryPreview is not { } report || !options.ReadSourceSceneGeometry) return null;

        const int elementBudget = 24;
        const int faceBudgetPerElement = 256;
        const int vertexBudgetPerElement = 2048;
        string key = options.ModelKey ?? "RVT";
        var preview = new SceneDocument { Title = key };
        preview.Models.Add(new SceneModel { Id = ModelId, Key = key, Name = key, SourceFormat = "rvt", SourceLengthUnit = "ft" });
        var included = new HashSet<int>();
        bool reported = false;
        return (owner, category, source) =>
        {
            // The first preview uses project structures whose own meshes do not depend on a resolved symbol.
            if (reported) return false;
            if (!ProductRules.IsGeometryPreviewCategory(category)
                || included.Contains(owner) || source.Faces.Count > faceBudgetPerElement) return true;
            int vertices = 0;
            foreach (var face in source.Faces)
            {
                vertices += face.Vertices?.Count ?? 4;
                if (face.InnerVertices is { } holes)
                    foreach (var hole in holes) vertices += hole.Count;
                vertices += face.InnerLoops.Count * 4;
                if (vertices > vertexBudgetPerElement) return true;
            }

            if (Parsing.ElementBuilder.BuildGeometryData(source, separateFacesWithDistinctOpenings: true)
                is not { HasOnlyUnfilledFaces: false } body)
                return true;
            var (meshes, _) = ElementMeshes.Triangulate(body.ReadFaces, static _ => 0, body.GhostNodes is { Count: > 0 });
            if (meshes.Count == 0 || meshes[0].Positions.Length < 3) return true;
            var positions = meshes[0].Positions;
            var origin = new MeshVector(positions[0], positions[1], positions[2]);
            preview.Elements.Add(new SceneElement { Id = owner, ModelId = ModelId, Kind = SceneNodeKind.Element });
            foreach (var mesh in meshes)
            {
                var geometry = Geometry(preview.Geometries.Count + 1, mesh, origin);
                preview.Geometries.Add(geometry);
                preview.Instances.Add(new SceneInstance
                {
                    ElementId = owner,
                    GeometryId = geometry.Id,
                    Transform = Transform3d.Translate(Vector(origin) * MetresPerFoot),
                });
            }
            included.Add(owner);
            if (included.Count != elementBudget) return true;
            reported = true;
            report(preview);
            return false;
        };
    }

    /// <summary>The scene diagnostics of a read: <c>read-cut</c> for each stream a reader limit cut, then for each stream read, in
    /// the order read, the members that failed to decode, were rebuilt by structural recovery or decoded without a matching
    /// checksum, and where its structure ended early, by the rules of the issues of the export report.</summary>
    internal static IEnumerable<SceneDiagnostic> ReadDiagnostics(RvtReadDiagnostics diagnostics)
    {
        // A cut read is what the command line tool refuses to export; here the scene is made and the cut is an error.
        foreach (var hit in diagnostics.LimitHits)
            yield return new(SceneSeverity.Error, "read-cut",
                $"The stream {hit.Stream} was cut by the reader limit {hit.Limit}: {hit.Detail}. Elements may be missing.");
        foreach (var stream in diagnostics.Streams)
        {
            // A member that failed to decode is lost, as a cut is: an error.
            if (stream.Failed > 0)
                yield return new(SceneSeverity.Error, "failed-members",
                    $"The stream {stream.Name}: {stream.Failed} of {stream.Members} member(s) failed to decode. Elements may be missing.");
            if (stream.Recovered > 0)
                yield return new(SceneSeverity.Warning, "recovered-members",
                    $"The stream {stream.Name}: {stream.Recovered} of {stream.Members} member(s) were rebuilt by structural recovery. Elements may be incomplete or wrong.");
            // A rebuilt member is also counted unverified; it is reported once, as rebuilt.
            int unverified = stream.Unverified - stream.Recovered;
            if (unverified > 0)
                yield return new(SceneSeverity.Warning, "unverified-members",
                    $"The stream {stream.Name}: {unverified} of {stream.Members} member(s) decoded without a matching checksum. Elements may be incomplete or wrong.");
            if (stream.StoppedEarly != null)
                yield return new(SceneSeverity.Warning, "stopped-early",
                    $"The stream {stream.Name}: {stream.StoppedEarly}. Elements may be missing.");
        }
    }

    /// <summary>Turns an opened document into a scene.</summary>
    /// <remarks>The path and stream reader methods report input diagnostics. A caller who opens the document reads them from
    /// <see cref="RvtReaderOptions.Diagnostics"/>.</remarks>
    /// <param name="document">The document, opened by the caller; a file whose class schema cannot be read has no
    /// geometry in the scene.</param>
    /// <param name="options">The options; <see cref="RvtSceneOptions.ModelKey"/> is required, as a document has no file name.</param>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    /// <exception cref="ArgumentException"><see cref="RvtSceneOptions.ModelKey"/> is null or empty.</exception>
    public static RvtSceneResult Read(RvtDocument document, RvtSceneOptions? options)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Map(document, ExtractSceneMeshes(document, options), RequiredKey(options), options);
    }

    /// <summary>Turns an opened document into a scene with meshes the caller extracted from it, for example with
    /// <see cref="ElementMeshes.Extract(RvtDocument, ElementMeshOptions?)"/> and options of its own.</summary>
    /// <remarks>The supplied meshes define the geometry of the saved family type. The diagnostics of the read are reported
    /// only by <see cref="Read(string, RvtSceneOptions?)"/> and
    /// <see cref="ReadStream(Stream, RvtSceneOptions)"/>, which open the file; a caller who opens the document reads them from
    /// <see cref="RvtReaderOptions.Diagnostics"/>.</remarks>
    /// <param name="document">The document the meshes come from; the element facts are read from it.</param>
    /// <param name="meshes">The meshes of the drawable elements of <paramref name="document"/>.</param>
    /// <param name="options">The options; <see cref="RvtSceneOptions.ModelKey"/> is required, as a document has no file name.</param>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> or <paramref name="meshes"/> is null.</exception>
    /// <exception cref="ArgumentException"><see cref="RvtSceneOptions.ModelKey"/> is null or empty.</exception>
    public static RvtSceneResult Read(RvtDocument document, MeshSet meshes, RvtSceneOptions? options)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(meshes);
        return Map(document, meshes, RequiredKey(options), options);
    }

    private static MeshSet ExtractSceneMeshes(RvtDocument document, RvtSceneOptions? options, SceneMeshScratch? scratch = null) =>
        Smoothed(document, ElementMeshes.ExtractCore(document, MeshOptions(options), scratch == null ? null : scratch.Store, options?.MeshProgress));

    private static ElementMeshOptions MeshOptions(RvtSceneOptions? options) => new()
    {
        ListStairs = true,
        IncludeModelLinesAndReinforcement = options?.IncludeModelLinesAndReinforcement == true,
        IncludeReinforcementMeshes = options?.IncludeReinforcementMeshes == true,
        IncludeDatumGeometry = options?.IncludeDatumGeometry == true,
        // Who asks for round circles gets the other round faces of a family round too.
        SmoothFamilySurfaces = options?.FineCircularEdges == true,
    };

    private static string RequiredKey(RvtSceneOptions? options) => options?.ModelKey is { Length: > 0 } key ? key
        : throw new ArgumentException("A document has no file name: give the model key in RvtSceneOptions.ModelKey.", nameof(options));

    /// <summary>The scene of the meshes of <paramref name="document"/>; the element facts come from the document.</summary>
    internal static RvtSceneResult Map(RvtDocument document, MeshSet meshes, string modelKey, RvtSceneOptions? options = null,
        IEnumerable<SceneDiagnostic>? diagnostics = null, SceneMeshScratch? scratch = null)
    {
        var scene = new SceneDocument { Title = modelKey };
        scene.Models.Add(new SceneModel
        {
            Id = ModelId, Key = modelKey, Name = modelKey, SourceFormat = "rvt", SourceLengthUnit = "ft", Producer = Producer,
        });
        // A family file has no levels or grids of its own: those it holds come from its template.
        bool family = document.FamilyOwnerId != null || meshes.FamilyGaps.Count > 0;
        if (!family) AddGrids(scene, document);
        var storeys = family ? null : document.GetBuildingStoreyCatalog();
        foreach (var storey in storeys?.Storeys ?? [])
            scene.Levels.Add(new SceneLevel
            {
                Id = storey.Id,
                ModelId = ModelId,
                Name = storey.Name,
                Elevation = double.IsFinite(storey.ElevationFeet) ? storey.ElevationFeet * MetresPerFoot : null,
            });
        var report = new List<SceneDiagnostic>(diagnostics ?? []);
        if (meshes.GeometryUndecoded)
            report.Add(new(SceneSeverity.Error, "geometry-undecoded",
                "The geometry of the file was not decoded. Its elements have no geometry in the scene."));

        var materials = new HashSet<int>();
        int? MaterialOf(int id)
        {
            if (id <= 0) return null;
            if (materials.Add(id)) scene.Materials.Add(Material(document, id));
            return id;
        }

        var symbols = new Dictionary<int, List<(int GeometryId, int? MaterialId)>>();
        foreach (var (symbolId, symbolMeshes) in meshes.Symbols.OrderBy(symbol => symbol.Key))
            symbols[symbolId] = AddGeometries(scene, symbolMeshes, default, scratch)
                .Select(mesh => (mesh.GeometryId, MaterialOf(mesh.MaterialId))).ToList();

        var parameters = new SceneParameters(document, shareEqual: scratch != null);
        var typeSets = new Dictionary<int, int?>();
        var coverage = new Dictionary<MeshCoverage, int>();
        var incomplete = new List<string>(meshes.FamilyGaps);
        int withGeometry = 0, placements = 0, withoutUniqueId = 0;
        foreach (var mesh in meshes.Elements)
        {
            var element = document.GetElement(mesh.ElementId);
            string? uniqueId = element?.UniqueId;
            var sceneElement = new SceneElement
            {
                Id = mesh.ElementId,
                ModelId = ModelId,
                LevelId = mesh.IsDatum ? null : storeys?.GetStoreyId(mesh.ElementId),
                SourceId = uniqueId,
                IfcGuid = element != null ? IfcGuidOf(element, uniqueId) : null,
                Kind = SceneNodeKind.Element,
                Name = (mesh.Line != null || mesh.Arc != null) && string.IsNullOrWhiteSpace(element?.Name) ? "Model Lines" : NameOf(document, element),
                Category = CategoryName(element),
                TypeName = BarTypeName(document, element) ?? (element != null ? TypeOf(document, element)?.Name : null) ?? string.Empty,
            };
            if (sceneElement.SourceId == null) withoutUniqueId++;
            if (element != null)
            {
                if (AddPropertySet(scene, "Instance", "revit:instance", parameters.Read(element, isType: false), element) is int instanceSet)
                    sceneElement.PropertySetIds.Add(instanceSet);
                if (TypeOf(document, element) is { } type)
                {
                    if (!typeSets.TryGetValue(type.Id, out int? typeSet))
                        typeSets[type.Id] = typeSet = AddPropertySet(scene, "Type", "revit:type", parameters.Read(type, isType: true));
                    if (typeSet is int set) sceneElement.PropertySetIds.Add(set);
                }
            }
            scene.Elements.Add(sceneElement);

            int instancesBefore = scene.Instances.Count;
            if (mesh.Line is { } line)
            {
                var start = Vector(line.Start) * MetresPerFoot;
                var end = Vector(line.End) * MetresPerFoot;
                int geometryId = scene.Geometries.Count + 1;
                scene.Geometries.Add(new SceneGeometry
                {
                    Id = geometryId, Topology = SceneTopology.Lines, Vertices = [Vector3d.Zero, end - start], Indices = [0, 1],
                });
                scene.Instances.Add(new SceneInstance { ElementId = mesh.ElementId, GeometryId = geometryId, Transform = Transform3d.Translate(start) });
            }
            if (mesh.Arc is { } arc)
            {
                var start = Vector(arc[0]) * MetresPerFoot;
                var vertices = arc.Select(point => Vector(point) * MetresPerFoot - start).ToArray();
                int[] indices = new int[2 * (vertices.Length - 1)];
                for (int i = 0; i < vertices.Length - 1; i++)
                {
                    indices[2 * i] = i;
                    indices[2 * i + 1] = i + 1;
                }
                int geometryId = scene.Geometries.Count + 1;
                scene.Geometries.Add(new SceneGeometry
                {
                    Id = geometryId, Topology = SceneTopology.Lines, Vertices = vertices, Indices = indices,
                });
                scene.Instances.Add(new SceneInstance { ElementId = mesh.ElementId, GeometryId = geometryId, Transform = Transform3d.Translate(start) });
            }
            if (mesh.LinePairs is { } pairs)
            {
                var origin = Vector(pairs[0]) * MetresPerFoot;
                int geometryId = scene.Geometries.Count + 1;
                scene.Geometries.Add(new SceneGeometry
                {
                    Id = geometryId, Topology = SceneTopology.Lines,
                    Vertices = pairs.Select(point => Vector(point) * MetresPerFoot - origin).ToArray(),
                    Indices = Enumerable.Range(0, pairs.Count).ToArray(),
                });
                scene.Instances.Add(new SceneInstance { ElementId = mesh.ElementId, GeometryId = geometryId, Transform = Transform3d.Translate(origin) });
            }
            foreach (var placement in mesh.Placements)
            {
                placements++;
                var t = placement.Transform;
                var transform = new Transform3d(Vector(t.BasisX), Vector(t.BasisY), Vector(t.BasisZ), Vector(t.Origin) * MetresPerFoot);
                foreach (var (geometryId, materialId) in symbols[placement.SymbolId])
                    scene.Instances.Add(new SceneInstance { ElementId = mesh.ElementId, GeometryId = geometryId, Transform = transform, MaterialId = materialId });
            }
            if (mesh.Meshes.Count > 0)
            {
                var origin = (mesh.Meshes as SceneMeshScratch.MeshList)?.Origin ?? LowestCorner(mesh.Meshes);
                var transform = Transform3d.Translate(Vector(origin) * MetresPerFoot);
                foreach (var own in AddGeometries(scene, mesh.Meshes, origin, scratch))
                    scene.Instances.Add(new SceneInstance
                    {
                        ElementId = mesh.ElementId, GeometryId = own.GeometryId, Transform = transform, MaterialId = MaterialOf(own.MaterialId),
                    });
            }
            if (scene.Instances.Count > instancesBefore) withGeometry++;

            coverage[mesh.Coverage] = coverage.GetValueOrDefault(mesh.Coverage) + 1;
            if (CoverageDiagnostic(mesh, sceneElement.SourceId) is { } diagnostic)
            {
                report.Add(diagnostic);
                if (family && !incomplete.Contains(diagnostic.Code)) incomplete.Add(diagnostic.Code);
            }
        }
        if (incomplete.Count > 0)
            report.Add(new(SceneSeverity.Warning, "family-incomplete",
                $"The shape of the family may be incomplete: {string.Join(", ", incomplete)}."));
        AssignComponentParents(scene, meshes);
        if (withoutUniqueId > 0)
            report.Add(new(SceneSeverity.Warning, "no-source-id",
                $"{withoutUniqueId} elements have no Revit UniqueId: their SourceId is empty and they cannot be identified outside this scene."));

        var (familyTypes, catalogTypes) = FamilyTypesOf(document, scene, options?.FamilyTypeProgram == true, report);

        return new RvtSceneResult
        {
            Document = scene,
            FamilyTypes = familyTypes,
            CatalogTypes = catalogTypes,
            Diagnostics = report,
            ElementCount = scene.Elements.Count,
            ElementsWithGeometry = withGeometry,
            HiddenDatumIds = meshes.Elements.Where(mesh => mesh.IsDatum).Select(mesh => (long)mesh.ElementId).ToArray(),
            Coverage = coverage,
            GeometryCount = scene.Geometries.Count,
            InstanceCount = scene.Instances.Count,
            PlacementCount = placements,
        };
    }

    private static void AssignComponentParents(SceneDocument scene, MeshSet meshes)
    {
        var parents = new Dictionary<long, long>();
        foreach (var mesh in meshes.Elements)
            foreach (int component in mesh.ComponentIds)
                parents[component] = mesh.ElementId;
        if (parents.Count == 0) return;

        // Each child has one candidate parent. Reaching a node already visited by this walk closes a cycle;
        // reaching an earlier walk does not. Remove only the links in the cycle, not the path leading to it.
        var visited = new Dictionary<long, long>();
        foreach (long start in parents.Keys.ToArray())
        {
            long current = start;
            while (parents.TryGetValue(current, out long parent))
            {
                if (visited.TryAdd(current, start))
                {
                    current = parent;
                    continue;
                }
                if (visited[current] == start)
                    while (parents.Remove(current, out long next)) current = next;
                break;
            }
        }

        foreach (var element in scene.Elements)
            if (parents.TryGetValue(element.Id, out long parent)) element.ParentId = parent;
    }

    /// <summary>The meshes of a family file with the shape of its saved type drawn as the shape of its other types is: the circles
    /// cut into facets of a degree (<see cref="ElementMeshes.ComputeFamilyType(RvtDocument, int, bool)"/>), where the file stores a few.
    /// The shape of the saved type is the one the file stores, so the elements that have a shape of their own (meshes, or symbols
    /// placed) are given the computed meshes, which the check of the saved type has found to be the same shape; any other element,
    /// and every element of a family whose saved type is not computed, is left as it is.</summary>
    private static MeshSet Smoothed(RvtDocument document, MeshSet meshes)
    {
        if (document.FamilyTypes is not { } types || types.CurrentIndex < 0 || types.CurrentIndex >= types.Types.Count) return meshes;
        if (ElementMeshes.ComputeFamilyType(document, types.CurrentIndex, smooth: true).Elements is not { } computed) return meshes;
        var drawn = computed.Where(element => element.Meshes.Count > 0).ToDictionary(element => element.ElementId);
        var elements = meshes.Elements.Select(element =>
            (element.Meshes.Count > 0 || element.Placements.Count > 0) && drawn.TryGetValue(element.ElementId, out var smooth)
                ? new ElementMesh
                {
                    ElementId = element.ElementId, Meshes = smooth.Meshes, ComponentIds = element.ComponentIds,
                    Line = element.Line, Arc = element.Arc, LinePairs = element.LinePairs, IsDatum = element.IsDatum,
                    Coverage = element.Coverage, UntriangulatedFaces = element.UntriangulatedFaces,
                }
                : element).ToList();
        // A symbol that no element places any more is not part of the scene.
        var placed = elements.SelectMany(element => element.Placements).Select(placement => placement.SymbolId).ToHashSet();
        return new MeshSet
        {
            Elements = elements, GeometryUndecoded = meshes.GeometryUndecoded, FamilyGaps = meshes.FamilyGaps,
            Symbols = meshes.Symbols.Where(symbol => placed.Contains(symbol.Key)).ToDictionary(symbol => symbol.Key, symbol => symbol.Value),
        };
    }

    /// <summary>The types of the family and those of its catalogue, those computed with instances over the geometries of the scene
    /// and over geometries of their own, or with <paramref name="inPage"/> with the program that computes them in a page;
    /// <paramref name="scene"/> is complete and is not changed.</summary>
    private static (RvtSceneFamilyTypes? Stored, RvtSceneCatalogTypes? Catalog) FamilyTypesOf(RvtDocument document, SceneDocument scene,
        bool inPage, List<SceneDiagnostic> report)
    {
        if (document.FamilyTypesError is { } error)
            report.Add(new(SceneSeverity.Warning, "family-types-unreadable", $"The types of the family were not read: {error}"));
        if (document.FamilyCatalogError is { } unread)
            report.Add(new(SceneSeverity.Warning, "family-catalog-unreadable", $"The type catalogue was not read: {unread}"));
        var elementIds = scene.Elements.Select(element => element.Id).ToHashSet();
        // The elements only the catalogue shows: an instance that every stored type hides is not in the scene, but a row may turn it on.
        var catalogElements = new Dictionary<int, SceneElement>();
        var materialIds = scene.Materials.Select(material => (long)material.Id).ToHashSet();
        // Equal arrays have equal sums of their coordinates: only geometries of one key are compared value by value.
        var equalCandidates = scene.Geometries.GroupBy(Key).ToDictionary(group => group.Key, group => group.ToList());
        // Those of the list being made; the ids of one list follow those of the list before.
        var geometries = new List<SceneGeometry>();
        var materials = new List<SceneMaterial>();
        int earlier = scene.Geometries.Count;

        RvtSceneFamilyTypes? stored = null;
        if (document.FamilyTypes is { } types)
        {
            var listed = new List<RvtSceneFamilyType>();
            int saved = 0;
            // Revit keeps a type without a name for a family that has no named types.
            var indexes = Enumerable.Range(0, types.Types.Count)
                .Where(index => index == types.CurrentIndex || !string.IsNullOrWhiteSpace(types.Types[index].Name)).ToList();
            var (program, unavailable) = inPage && indexes.Count > 1
                ? Programmed(() => ElementMeshes.BuildFamilyTypeProgram(document, indexes, MetresPerFoot)) : default;
            foreach (int index in indexes)
            {
                var type = types.Types[index];
                bool current = index == types.CurrentIndex;
                if (current) saved = listed.Count;
                var (instances, refusal) = current ? (null, null)
                    : inPage ? (null, unavailable)
                    : Computed(ElementMeshes.ComputeFamilyType(document, index, smooth: true), catalog: false);
                listed.Add(Listed(type.Name, type, instances, refusal));
            }
            stored = new(saved, listed) { Geometries = geometries, Materials = materials, Program = program };
            earlier += geometries.Count;
            (geometries, materials) = ([], []);
        }

        if (document.FamilyCatalogTypes is not { Count: > 0 } rows) return (stored, null);
        var (catalogProgram, none) = inPage
            ? Programmed(() => ElementMeshes.BuildCatalogTypeProgram(document, [.. Enumerable.Range(0, rows.Count)], MetresPerFoot),
                catalog: true)
            : default;
        var cataloged = rows.Select((row, index) =>
        {
            var (instances, refusal) = row.Refusal != null ? (null, row.Refusal)
                : inPage ? (null, none)
                : Computed(ElementMeshes.ComputeCatalogType(document, index, smooth: true), catalog: true);
            return Listed(row.Name, row.Type, instances, refusal);
        }).ToList();
        return (stored, new(cataloged)
        {
            Geometries = geometries, Materials = materials, Program = catalogProgram,
            Elements = [.. catalogElements.OrderBy(element => element.Key).Select(element => element.Value)],
        });

        RvtSceneFamilyType Listed(string name, RvtFamilyType? type, IReadOnlyList<SceneInstance>? instances, RvtFamilyRefusal? refusal) =>
            new(name, type?.Parameters.Select(parameter => new RvtSceneFamilyValue(
                parameter.Definition?.Name ?? parameter.Id.ToString(CultureInfo.InvariantCulture),
                parameter.HasRevitValue ? FamilyText(document, parameter) : null)).ToArray() ?? [])
            {
                Instances = instances,
                Refusal = refusal,
            };

        // The program for the listed types, or why they are not computed.
        (RvtFamilyTypeProgram?, RvtFamilyRefusal?) Programmed(Func<RvtFamilyTypeProgram> build, bool catalog = false)
        {
            var built = build();
            if (built.Refusal is { } refused) return (null, refused);
            // The program names the elements of the shape: the scene, or for a row the catalogue, must hold them all.
            foreach (int id in built.ElementIds)
                if (!Resolvable(id, catalog)) return (null, new("not-computed", $"element {id} is not in the scene"));
            foreach (int id in built.ElementIds) Hold(id);
            foreach (int id in built.MaterialIds)
                if (materialIds.Add(id)) materials.Add(Material(document, id));
            return (built, null);
        }

        (IReadOnlyList<SceneInstance>?, RvtFamilyRefusal?) Computed(RvtFamilyTypeMeshes computed, bool catalog)
        {
            if (computed.Elements is not { } meshes) return (null, computed.Refusal);
            // Meshes the caller gave the scene may leave out elements: a type of them cannot be shown in this scene.
            if (meshes.FirstOrDefault(mesh => mesh.Meshes.Count > 0 && !Resolvable(mesh.ElementId, catalog)) is { } missing)
                return (null, new("not-computed", $"element {missing.ElementId} is not in the scene"));
            foreach (var mesh in meshes)
                if (mesh.Meshes.Count > 0) Hold(mesh.ElementId);
            var instances = new List<SceneInstance>();
            foreach (var mesh in meshes)
            {
                if (mesh.Meshes.Count == 0) continue;
                var origin = LowestCorner(mesh.Meshes);
                var transform = Transform3d.Translate(Vector(origin) * MetresPerFoot);
                foreach (var own in mesh.Meshes)
                {
                    if (own.MaterialId > 0 && materialIds.Add(own.MaterialId)) materials.Add(Material(document, own.MaterialId));
                    instances.Add(new SceneInstance
                    {
                        ElementId = mesh.ElementId, GeometryId = Shared(own, origin), Transform = transform,
                        MaterialId = own.MaterialId > 0 ? own.MaterialId : null,
                    });
                }
            }
            return (instances, null);
        }

        // A catalogue row may show an element that the scene leaves out; it is named by the catalogue, not added to the scene.
        bool Resolvable(int id, bool catalog) => elementIds.Contains(id) || catalogElements.ContainsKey(id)
            || catalog && document.GetElement(id) != null;

        void Hold(int id)
        {
            if (!elementIds.Contains(id) && !catalogElements.ContainsKey(id) && document.GetElement(id) is { } element)
                catalogElements[id] = CatalogElement(document, element);
        }

        // The id of the geometry of the mesh: that of an equal one of the scene or of another type, else a new one.
        int Shared(TriangleMesh mesh, MeshVector origin)
        {
            var geometry = Geometry(earlier + geometries.Count + 1, mesh, origin);
            if (!equalCandidates.TryGetValue(Key(geometry), out var candidates)) equalCandidates[Key(geometry)] = candidates = [];
            foreach (var candidate in candidates)
                if (Equal(candidate, geometry)) return candidate.Id;
            candidates.Add(geometry);
            geometries.Add(geometry);
            return geometry.Id;
        }

        static (int, int, double, double, double) Key(SceneGeometry geometry) => (geometry.Vertices.Count(),
            geometry.Indices.Count(), geometry.Vertices.Sum(v => v.X), geometry.Vertices.Sum(v => v.Y), geometry.Vertices.Sum(v => v.Z));

        static bool Equal(SceneGeometry a, SceneGeometry b) => a.Topology == b.Topology
            && a.Vertices.SequenceEqual(b.Vertices) && a.Indices.SequenceEqual(b.Indices)
            && (a.Normals == null ? b.Normals == null : b.Normals != null && a.Normals.SequenceEqual(b.Normals));
    }

    /// <summary>The text of a value in the list of types: the name of a material, the text the scene properties give, and for a
    /// length without such a text its millimetres, the conversion from feet being exact.</summary>
    private static string? FamilyText(RvtDocument document, Parameter parameter)
    {
        if (parameter.StorageType == StorageType.ElementId && parameter.Value is int key
            && document.GetElement(key) is { CategoryId: (int)BuiltInCategory.OST_Materials, Name: { Length: > 0 } material })
            return material;
        if (DisplayText(parameter) is { } text) return text;
        return parameter.Value is double length
            && (parameter.SpecType is { } spec && (spec == LengthSpec || spec.StartsWith(LengthSpec + "-", StringComparison.Ordinal))
                || (BuiltInParameter)parameter.Id is BuiltInParameter.FAMILY_WIDTH_PARAM or BuiltInParameter.FAMILY_HEIGHT_PARAM
                    or BuiltInParameter.FAMILY_FREEINST_DEFAULT_ELEVATION
                    // A linear dimension measures them: the saved type stores the length it has.
                    or BuiltInParameter.INSTANCE_LENGTH_PARAM or BuiltInParameter.FAMILY_LINE_LENGTH_PARAM)
            ? string.Create(CultureInfo.InvariantCulture, $"{length * 304.8:G6} mm") : null;
    }

    private const string LengthSpec = "autodesk.spec.aec:length";

    private static void AddGrids(SceneDocument scene, RvtDocument document)
    {
        const double GridChordErrorMetres = 0.001;
        var grid = new SceneGridSystem { ModelId = ModelId };
        foreach (var axis in document.GetGridAxes())
        {
            if (axis.Segments is [{ CurveType: "Line" } line])
            {
                if (ReadPoint(line.StartPoint) is not { } start || ReadPoint(line.EndPoint) is not { } end || start == end)
                    continue;
                grid.Lines.Add(new SceneGridLine { Name = axis.Name, Start = start, End = end, Elevation = start.Z });
                continue;
            }

            if (axis.Tessellate(GridChordErrorMetres / MetresPerFoot) is not { } samples) continue;
            var points = new List<Vector3d>(samples.Count);
            foreach (var sample in samples)
            {
                if (ReadPoint(sample) is not { } point) break;
                points.Add(point);
            }
            if (points.Count == samples.Count)
                (grid.Paths ??= []).Add(new SceneGridPath { Name = axis.Name, Points = points });
        }

        if (grid.Lines.Count > 0 || grid.Paths is { Count: > 0 }) scene.Grids.Add(grid);

        static Vector3d? ReadPoint(double[] point) =>
            point is [var x, var y, var z] && double.IsFinite(x) && double.IsFinite(y) && double.IsFinite(z)
                ? new Vector3d(x, y, z) * MetresPerFoot : null;
    }

    /// <summary>"RvtIO.Scene" and the version of this assembly without the source revision.</summary>
    private static string Producer { get; } = "RvtIO.Scene " + (typeof(RvtSceneReader).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(RvtSceneReader).Assembly.GetName().Version?.ToString(3));

    private static SceneDiagnostic? CoverageDiagnostic(ElementMesh mesh, string? sourceId)
    {
        var (code, text) = mesh.Coverage switch
        {
            MeshCoverage.Partial => ("partial-geometry",
                $"may miss parts of its geometry ({mesh.UntriangulatedFaces} faces not triangulated; a placed symbol or a Geometry node may have no decoded polygon)"),
            MeshCoverage.BoxSubstitute => ("box-substitute", "places a rescaled symbol, which is drawn as its bounding box"),
            MeshCoverage.NoGeometry => ("no-geometry", "has a geometry record with nothing that could be drawn; it has no geometry in the scene"),
            MeshCoverage.Undecoded => ("undecoded", "has no geometry in the scene: the geometry of the file was not decoded"),
            _ => (null, null),
        };
        return code == null ? null : new SceneDiagnostic(SceneSeverity.Warning, code, $"Element {mesh.ElementId} {text}.", sourceId);
    }

    /// <summary>An element a catalogue type shows that the scene does not hold: its facts, without the property sets the scene
    /// keeps for its own elements.</summary>
    private static SceneElement CatalogElement(RvtDocument document, Element element)
    {
        string? uniqueId = element.UniqueId;
        return new SceneElement
        {
            Id = element.Id, ModelId = ModelId, SourceId = uniqueId, IfcGuid = IfcGuidOf(element, uniqueId), Kind = SceneNodeKind.Element,
            Name = NameOf(document, element), Category = CategoryName(element),
            TypeName = document.GetTypeElement(element)?.Name ?? string.Empty,
        };
    }

    /// <summary>An instance without a name of its own has its type's name. Only a type link the element stores counts.</summary>
    private static string NameOf(RvtDocument document, Element? element)
    {
        if (element == null) return string.Empty;
        if (BarTypeName(document, element) is { } barTypeName) return barTypeName;
        if (!string.IsNullOrEmpty(element.Name)) return element.Name;
        int typeId = element.FamilyTypeId;
        return typeId > 0 && (typeId == element.NativeMasterSymbolId || typeId == element.SerializedSystemTypeId)
            ? document.GetElement(typeId)?.Name ?? string.Empty : string.Empty;
    }

    // The name a bar shows: the name its reinforcement record captured, else the name of the bar type it stores. Null for
    // other elements, and for a bar whose stored type is not in the file: its occurrence name then stays the name of the bar.
    // The name of the element can be a string found near its id, such as that of a hook.
    private static string? BarTypeName(RvtDocument document, Element? element)
    {
        if (element?.ViewerRebarBars is not { } bars) return null;
        if (bars.BarTypeName is { Length: > 0 } captured) return captured;
        return StoredBarType(document, element) is { Name.Length: > 0 } type ? type.Name : null;
    }

    // The bar type a bar stores. Its name and its properties come from this one element; no other type stands in for it.
    private static Element? StoredBarType(RvtDocument document, Element element) =>
        element.ViewerRebarBars is { BarTypeId: > 0 } bars ? document.GetElement(bars.BarTypeId) : null;

    // The type link of a stair run can name another element of its stair; the type of its element record is then the run type.
    // A bar stores the type it is made of, also where it has no type parameter.
    // A rebar container is not of a bar type; the type element found for it is one of its items' or another.
    internal static Element? TypeOf(RvtDocument document, Element element)
    {
        // A rebar container takes its container type only: the bar type of its items is not its type.
        if (element.RootClassName == "RebarContainer")
            return (element.SceneReinforcement?.ContainerTypeId is int stored ? document.GetElement(stored) : document.GetTypeElement(element))
                is { RootClassName: "RebarContainerType" } containerType ? containerType : null;
        if (element.RootClassName == "FabricSheet")
        {
            // A stored ID, including no-type, takes precedence over the generic link.
            var type = element.SceneReinforcement?.SheetTypeId switch
            {
                > 0 and int id => document.GetElement(id),
                null => document.GetTypeElement(element),
                _ => null,
            };
            return type is { RootClassName: "FabricSheetType" } ? type : null;
        }
        // The type a soffit or a railing stores: the type reference of the reader can name another element of theirs.
        if (element.RootClassName == "RoofSoffit" && document.RawData.Metadata?.RevitVersion == "2022"
            && document.GetElement(element.TypeId) is { RootClassName: "RoofSoffitType" } soffitType)
            return soffitType;
        if (element.RootClassName == "BaseRailing"
            && document.RawData.RebarStoredValues?.GetValueOrDefault((uint)element.Id)?
                .FirstOrDefault(value => value.ParameterId == (int)BuiltInParameter.ELEM_TYPE_PARAM).Value is int railing
            && document.GetElement(railing) is { RootClassName: "StairsRailingAttr" } railingType)
            return railingType;
        return element.ViewerRebarBars is { BarTypeId: > 0 } ? StoredBarType(document, element)
            : element.SerializedStairRunInput != null && document.GetElement(element.TypeId) is { SerializedStairRunType: not null } own
                ? own : document.GetTypeElement(element);
    }

    // The category of the element header is the one Revit shows. The record of a Revit 2022 element can give the one of its class
    // instead: a foundation slab reads as a floor, a wall used as a curtain panel as a wall.
    internal static string CategoryName(Element? element) =>
        element != null && CompactHeaderCategory.Of(element) is int header && ((BuiltInCategory)header).TryGetCategoryName(out string? shown) ? shown
        : element?.CategoryId is int id && ((BuiltInCategory)id).TryGetCategoryName(out string? name) ? name : element?.Category ?? string.Empty;

    /// <summary>Adds the set of the parameters that have a value the file stores; null when none has.</summary>
    private static int? AddPropertySet(SceneDocument scene, string name, string key, List<SceneProperty> parameters,
        Element? source = null)
    {
        var properties = new List<SceneProperty>(parameters.Count + (source == null ? 0 : 3));
        AddSourceId("Revit Element ID", source?.SourceElementId);
        AddSourceId("Revit Type ID", source?.SourceTypeId);
        AddSourceId("Revit Host ID", source?.SourceHostId);
        properties.AddRange(parameters);
        if (properties.Count == 0) return null;
        int id = scene.PropertySets.Count + 1;
        scene.PropertySets.Add(new ScenePropertySet { Id = id, Name = name, Key = key, Properties = properties });
        return id;

        void AddSourceId(string label, string? id)
        {
            if (id != null)
                properties.Add(new SceneProperty { Name = label, Value = SceneValue.FromText(id) });
        }
    }

    /// <summary>The display string of the value as <see cref="Parameter.AsValueString()"/> gives it, with the invariant culture;
    /// null when the public API gives no display string that is exactly the one Revit shows.</summary>
    internal static string? DisplayText(Parameter parameter) => parameter.StorageType switch
    {
        StorageType.String => parameter.Value as string,
        // The unit form of AsValueString, with a unit resolved from the parameter's measurement spec. Without a spec (every
        // built-in double) the reader guesses the unit from the parameter name, as for the factor TEXT_WIDTH_SCALE: left out.
        StorageType.Double when parameter.Value is double value && parameter.SpecType is { } spec
            && ListedSpecs.Contains(SpecName(spec)) && parameter.UnitSymbol is { } unit
            && ExactUnits.TryGetValue(unit, out double exact) && parameter.ConversionFactor == exact
            => string.Create(CultureInfo.InvariantCulture, $"{value * exact:G6} {unit}"),
        // A user parameter that stores an integer is an Integer or a Yes/No, both shown by AsValueString as the number.
        StorageType.Integer when parameter.Id > 0 && parameter.Value is int value => value.ToString(CultureInfo.InvariantCulture),
        StorageType.ElementId => parameter.SourceElementId,
        // An ElementId: the public API does not give the name Revit shows for the referenced element.
        _ => null,
    };

    /// <summary>The specs, by name, whose numbers are listed. The reader has one of the units below for other specs too, but
    /// that is not enough to list them: their label follows the document's format of the spec, such as a station
    /// 1+024.555, degrees, minutes and seconds for a site angle or inches for a roughness.</summary>
    private static readonly HashSet<string> ListedSpecs = new(StringComparer.Ordinal)
    {
        "length", "sheetLength", "decimalSheetLength", "cableTraySize", "conduitSize", "wireDiameter", "ductSize",
        "ductInsulationThickness", "ductLiningThickness", "pipeSize", "pipeDimension", "pipeInsulationThickness",
        "barDiameter", "crackWidth", "reinforcementCover", "reinforcementLength", "reinforcementSpacing", "displacement",
        "sectionDimension", "area", "crossSection", "volume", "reinforcementVolume", "angle", "current",
    };

    /// <summary>The name of a spec without its discipline and version, which a spec id may lack: "length" of
    /// autodesk.spec.aec:length-2.0.0.</summary>
    private static string SpecName(string spec)
    {
        string name = spec[(spec.LastIndexOf(':') + 1)..];
        int dash = name.IndexOf('-');
        return dash > 0 ? name[..dash] : name;
    }

    /// <summary>The display units whose factor converts Revit's internal unit (foot, square foot, cubic foot, radian, ampere) to
    /// them (the cubic one to ten digits, beyond the six the text shows). Values in the other units of the
    /// reader (W, V, K, Pa, ...) are left out: Revit may show them in another unit, such as °C for K.</summary>
    private static readonly Dictionary<string, double> ExactUnits = new(StringComparer.Ordinal)
    {
        ["mm"] = 304.8, ["m²"] = 0.09290304, ["m³"] = 0.0283168466, ["°"] = 180.0 / Math.PI, ["A"] = 1.0,
    };

    private const string IfcGuidAlphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz_$";

    /// <summary>The IFC GlobalId Revit's IFC export gives the element: the value of its built-in IfcGUID parameter (IFC_GUID)
    /// when it is a valid GlobalId, else the export id of its UniqueId (the episode GUID with its last 64 bits XORed with the
    /// element id the UniqueId ends with) in the IFC base-64 form; null without either.</summary>
    private static string? IfcGuidOf(Element element, string? uniqueId)
    {
        if (element.ReadParameters.Where(parameter => parameter.Id == (int)BuiltInParameter.IFC_GUID)
            .Select(parameter => parameter.Value as string).FirstOrDefault(IsIfcGuid) is { } stored) return stored;

        // The original element id has a minimum width of eight hex digits.
        if (uniqueId is not { Length: >= 45 and <= 53 } || uniqueId[36] != '-'
            || !Guid.TryParseExact(uniqueId.AsSpan(0, 36), "D", out var episode)
            || !long.TryParse(uniqueId.AsSpan(37), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out long originalId)
            || originalId < 0)
            return null;
        UInt128 bits = BinaryPrimitives.ReadUInt128BigEndian(episode.ToByteArray(bigEndian: true)) ^ (ulong)originalId;
        var text = new char[22];
        for (int index = 21; index >= 0; index--, bits >>= 6) text[index] = IfcGuidAlphabet[(int)(bits & 63)];
        return new string(text);
    }

    // 22 characters of the IFC base-64 alphabet; the first one carries two bits, so it is 0 to 3.
    private static bool IsIfcGuid(string? value) =>
        value is { Length: 22 } && value[0] is >= '0' and <= '3' && value.All(c => IfcGuidAlphabet.Contains(c));

    private static SceneMaterial Material(RvtDocument document, int id)
    {
        var element = document.GetElement(id);
        var color = RgbaColor.Gray;
        if (element?.LookupParameter(BuiltInParameter.MATERIAL_PARAM_COLOR)?.Value is int packed)
        {
            int transparency = element.LookupParameter(BuiltInParameter.MATERIAL_PARAM_TRANSPARENCY)?.Value is int percent ? Math.Clamp(percent, 0, 100) : 0;
            // Red is the low byte, as the IFC export of RvtIO reads the parameter.
            color = new RgbaColor((byte)packed, (byte)(packed >> 8), (byte)(packed >> 16), (byte)Math.Round(255 * (100 - transparency) / 100.0));
        }
        return new SceneMaterial { Id = id, Name = element?.Name ?? $"Material {id}", Color = color };
    }

    /// <summary>Adds meshes in metres, their vertices relative to <paramref name="origin"/> (feet).</summary>
    private static IEnumerable<(int GeometryId, int MaterialId)> AddGeometries(SceneDocument scene,
        IReadOnlyList<TriangleMesh> meshes, MeshVector origin, SceneMeshScratch? scratch)
    {
        if (scratch != null && meshes is SceneMeshScratch.MeshList stored)
        {
            foreach (var mesh in stored.StoredMeshes)
            {
                int id = scene.Geometries.Count + 1;
                scene.Geometries.Add(new SceneGeometry
                {
                    Id = id, Topology = SceneTopology.Triangles,
                    Vertices = scratch.StoreSceneVectors(mesh.Positions, origin),
                    Indices = mesh.Indices,
                    Normals = mesh.SceneNormals ?? scratch.StoreSceneVectors(mesh.Normals!),
                });
                yield return (id, mesh.Material);
            }
        }
        else
            foreach (var mesh in meshes)
            {
                var geometry = Geometry(scene.Geometries.Count + 1, mesh, origin, scratch);
                scene.Geometries.Add(geometry);
                yield return (geometry.Id, mesh.MaterialId);
            }
    }

    private static SceneGeometry Geometry(int id, TriangleMesh mesh, MeshVector origin, SceneMeshScratch? scratch = null)
    {
        var vertices = RelativeVertices(mesh.Positions, origin);
        var normals = SceneNormals(mesh.Normals);
        return new SceneGeometry
        {
            Id = id, Topology = SceneTopology.Triangles,
            Vertices = scratch == null ? vertices : scratch.Store(vertices),
            Indices = scratch == null ? mesh.Indices : scratch.Store(mesh.Indices),
            Normals = scratch == null ? normals : scratch.Store(normals),
        };
    }

    private static Vector3d[] RelativeVertices(double[] positions, MeshVector origin)
    {
        var vertices = new Vector3d[positions.Length / 3];
        for (int vertex = 0; vertex < vertices.Length; vertex++)
            vertices[vertex] = RelativeVertex(positions, 3 * vertex, origin);
        return vertices;
    }

    internal static Vector3d RelativeVertex(ReadOnlySpan<double> positions, int start, MeshVector origin) =>
        new((positions[start] - origin.X) * MetresPerFoot,
            (positions[start + 1] - origin.Y) * MetresPerFoot,
            (positions[start + 2] - origin.Z) * MetresPerFoot);

    internal static Vector3d[] SceneNormals(double[] values)
    {
        var normals = new Vector3d[values.Length / 3];
        CopyNormals(values, normals);
        return normals;
    }

    internal static void CopyNormals(ReadOnlySpan<double> values, Span<Vector3d> normals)
    {
        for (int vertex = 0; vertex < normals.Length; vertex++)
            normals[vertex] = new Vector3d(values[3 * vertex], values[3 * vertex + 1], values[3 * vertex + 2]);
    }

    /// <summary>The lowest x, y and z of the vertices of <paramref name="meshes"/>, in feet.</summary>
    internal static MeshVector LowestCorner(IReadOnlyList<TriangleMesh> meshes)
    {
        double x = double.PositiveInfinity, y = double.PositiveInfinity, z = double.PositiveInfinity;
        foreach (var mesh in meshes)
            for (int index = 0; index + 2 < mesh.Positions.Length; index += 3)
            {
                x = Math.Min(x, mesh.Positions[index]);
                y = Math.Min(y, mesh.Positions[index + 1]);
                z = Math.Min(z, mesh.Positions[index + 2]);
            }
        return double.IsFinite(x) ? new MeshVector(x, y, z) : default;
    }

    private static Vector3d Vector(MeshVector vector) => new(vector.X, vector.Y, vector.Z);
}
