using System.Globalization;
using System.Runtime.InteropServices;
using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Geometry.Meshing;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Meshes;

/// <summary>
/// Triangle meshes of the drawable model elements of an opened document, in feet, in the coordinates of the document (Revit
/// internal coordinates, Z up). The document is not read again: the meshes are made from the decoded faces it holds.
/// </summary>
/// <remarks>
/// <para>An element is drawable when the IFC export of the current profile would consider it a product by these of its rules:
/// it is not a symbol or type definition (a record kept only for its geometry, an element that other elements name as their type
/// and that names no project phase), not a group template, not in a secondary design option,
/// not outside the last project phase (demolished or not yet created), not a reveal, not a rectangular wall opening (a void), not
/// the container of a stacked wall (its member walls are drawn), not a record outside an exact element table, not owned by a
/// family, not of a non-physical category (annotations, rooms, spaces, ...), names its project phase (walls and family instances
/// of a generic category excepted), and not a void helper whose faces are all unfilled. An authored body in a standalone family
/// has no project phase and can be drawn when it passes the other product rules. An element whose geometry is exactly
/// other drawable elements placed (a stair of its runs and landings, a model group of its members) is left out, as those
/// elements are listed themselves; a placement of a drawable element is likewise left out of an element's placements. A
/// drawable element is listed when it has a geometry record, or, in a document whose geometry was not decoded, a bounding box.
/// Other product rules of the IFC export are not applied, so the meshes can include elements that the IFC leaves out: the
/// "export to IFC" flag, IFC site assembly, walls that are not visible, curtain panels that are walls, family instances whose level is
/// not a project level, curtain children without bounds, openings of hidden walls, and the rebar rules.</para>
/// <para>Faces of Geometry nodes that Revit does not take (another detail level) are left out when the element has faces of
/// nodes it takes and no ghost node (a node Revit exports that has no decoded polygon, which also makes the element
/// <see cref="MeshCoverage.Partial"/>). Planar faces with holes are triangulated in their plane; curved surfaces are the dense polygons the reader
/// decoded for them. Every triangle is counter-clockwise around the normal of its face.</para>
/// <para>The material of a face is its own material, else the material of the symbol face it was placed from, else the material
/// of the graphics style of its Geometry node, else none (0). Only elements of the Materials category count as materials.</para>
/// </remarks>
public static class ElementMeshes
{
    private const int MaterialsCategoryId = -2000700;
    private const int RevealsCategoryId = -2000182;
    private const int WallsCategoryId = -2000011;
    private const double RigidTolerance = 1e-6;
    private const double ArcChordErrorFeet = 0.001 / 0.3048;

    /// <summary>The meshes of the drawable elements of <paramref name="document"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static MeshSet Extract(RvtDocument document, ElementMeshOptions? options = null) =>
        ExtractCore(document, options, null);

    internal static MeshSet ExtractCore(RvtDocument document, ElementMeshOptions? options,
        Func<IReadOnlyList<TriangleMesh>, IReadOnlyList<TriangleMesh>>? store,
        IProgress<(int Completed, int Total)>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        options ??= new ElementMeshOptions();
        var info = document.RawData;
        // A family document shows the content of its own family: no project rules, lines or datums apply to it.
        (List<(Element Element, GeometryData? Body)> Listed, HashSet<int> Hidden, string[] Gaps)? familyShape =
            info.Family is { } family ? FamilyElements(info, family) : null;
        bool smooth = familyShape != null && options.SmoothFamilySurfaces;
        if (familyShape != null) options = new ElementMeshOptions { UseSymbolPlacements = options.UseSymbolPlacements };
        bool reinforcement = options.IncludeModelLinesAndReinforcement || options.IncludeReinforcementMeshes;
        bool reinforcementOnly = options.IncludeReinforcementMeshes && !options.IncludeModelLinesAndReinforcement;
        var drawable = familyShape?.Listed ?? DrawableElements(info, options.IncludeModelLinesAndReinforcement, reinforcement,
            options.ListStairs);
        var drawableIds = drawable.Select(item => item.Element.Id).ToHashSet();
        var symbolCache = new Dictionary<int, SymbolMeshes?>();
        var placedSymbols = new Dictionary<int, IReadOnlyList<TriangleMesh>>();
        // ToMesh copies its arrays. Reuse one set of buffers across elements and symbols,
        // without retaining a separate high-water mark for every material in the document.
        var firstBuilder = new MeshBuilder(0);

        IReadOnlyList<TriangleMesh> Keep(IReadOnlyList<TriangleMesh> meshes) =>
            store != null && meshes.Count > 0 ? store(meshes) : meshes;

        // Whether the body can draw something: a placed symbol, or a face that is drawn (not unfilled, retired or a void form).
        static bool SuppliesSurfaces(GeometryData body) =>
            body.ExactMappedInstances is { Count: > 0 }
            || body.ReadFaces.Any(face => !face.DisplayFace.EarlierState && !face.VoidForm && !face.DisplayFace.KnownUnfilled);

        int MaterialOf(GeoFace face) => ElementMeshes.MaterialOf(document, face);

        (List<TriangleMesh> Meshes, int Failed) Draw(GeometryData geometry, bool cut, bool filledOnly = false)
        {
            var faces = geometry.ReadFaces;
            bool ghosts = geometry.GhostNodes is { Count: > 0 };
            // Refinement can drop the only face of a taken node, so refined faces are asked. Other faces have the fact
            // recorded and are not read twice from scratch storage.
            if (smooth && cut)
            {
                var refined = SurfaceRefinement.Refine(faces, out bool hasTakenNode);
                return TriangulateCore(refined, MaterialOf, !ghosts && hasTakenNode, smooth, firstBuilder, filledOnly);
            }
            return TriangulateCore(faces, MaterialOf, !ghosts && geometry.HasTakenFaceNode, smooth, firstBuilder, filledOnly);
        }

        SymbolMeshes? SymbolOf(int symbolId)
        {
            if (symbolCache.TryGetValue(symbolId, out var cached)) return cached;
            SymbolMeshes? symbol = null;
            // The symbol element holds the symbol in the frame of its family; it is the placed symbol only when its own nested
            // symbols were placed whole.
            if (document.GetElement(symbolId) is { Geometry: { PlacedSymbolClipped: false, PlacedSymbolBox: false } geometry } of)
            {
                bool ghosts = geometry.GhostNodes is { Count: > 0 };
                bool dropsUntaken = !ghosts && geometry.HasTakenFaceNode;
                var (meshes, failed) = Draw(geometry, of.RootClassName != FamilyRules.ImportSymbolClass);
                if (meshes.Count > 0)
                    symbol = new SymbolMeshes(Keep(meshes), failed + geometry.UntriangulatedFaces, geometry.UntriangulatedFaces,
                        dropsUntaken, geometry.HasUntakenFaceNode, ghosts, reinforcementOnly && meshes.Exists(HasArea));
            }
            symbolCache[symbolId] = symbol;
            return symbol;
        }

        // The placements of an element whose geometry is exactly its symbols placed, or null.
        (List<SymbolPlacement> Placements, int Failed, int UntriangulatedInSymbols, bool Ghosts)? PlacementsOf(GeometryData geometry, bool filledOnly)
        {
            if (geometry.ExactMappedInstances is not { Count: > 0 } mapped || geometry.PlacedSymbolClipped || geometry.PlacedSymbolBox)
                return null;
            bool dropsUntaken = geometry.GhostNodes is not { Count: > 0 } && geometry.HasTakenFaceNode;
            var placements = new List<SymbolPlacement>(mapped.Count);
            int failed = 0;
            int untriangulatedInSymbols = 0;
            bool ghosts = false;
            foreach (var instance in mapped)
            {
                if (drawableIds.Contains(instance.SymbolId)) continue;   // drawn as an element of its own
                if (!ElementBuilder.IsRigidPlacement(instance.Transform)) return null;
                var transform = MeshTransform.FromRowMajor(instance.Transform);
                if (Math.Abs(Math.Abs(transform.Determinant) - 1) > RigidTolerance) return null;
                if (SymbolOf(instance.SymbolId) is not { } symbol) return null;
                // The hidden nodes of the symbol must be dropped in the element exactly when they are in the symbol alone.
                if (symbol.HasHiddenNode && symbol.DropsUntakenNodes != dropsUntaken) return null;
                if (filledOnly)
                {
                    // One shared mesh per symbol also serves non-bars. Use the expanded instance faces if the bar must filter it.
                    symbol.HasDrawnUnfilledFaces ??= document.GetElement(instance.SymbolId)!.Geometry!.ReadFaces.Any(source =>
                        IsDrawnFace(source.DisplayFace, symbol.DropsUntakenNodes) && source.DisplayFace.KnownUnfilled);
                    if (symbol.HasDrawnUnfilledFaces == true) return null;
                }
                placements.Add(new SymbolPlacement(instance.SymbolId, transform));
                failed += symbol.Failed;
                untriangulatedInSymbols += symbol.UntriangulatedFaces;
                ghosts |= symbol.HasGhostNodes;
            }
            return placements.Count > 0 ? (placements, failed, untriangulatedInSymbols, ghosts) : null;
        }

        var stairCopies = StairCopyRises(document);
        var elements = new List<ElementMesh>();
        var clock = progress == null ? null : System.Diagnostics.Stopwatch.StartNew();
        progress?.Report((0, drawable.Count));
        foreach (var (element, body) in drawable)
        {
            if (clock?.ElapsedMilliseconds >= 500 && elements.Count > 0)
            {
                progress!.Report((elements.Count, drawable.Count));
                clock.Restart();
            }
            // Hidden by the saved type: listed without geometry, so that another type has the element to show.
            if (familyShape?.Hidden.Contains(element.Id) == true)
            {
                elements.Add(new ElementMesh { ElementId = element.Id, Coverage = MeshCoverage.Complete });
                continue;
            }
            if ((options.ListStairs || options.IncludeModelLinesAndReinforcement) && IsStairContainer(element, body, drawableIds))
            {
                elements.Add(new ElementMesh
                {
                    ElementId = element.Id,
                    ComponentIds = body!.ExactMappedInstances!.Select(instance => instance.SymbolId).Distinct().ToArray(),
                    Coverage = MeshCoverage.Complete,
                });
                continue;
            }
            // With only the triangle meshes asked for, a bar whose body gives no triangle is drawn from its centre lines. The
            // legacy option keeps the body as it was. A body that supplies no surface is not triangulated at all: that would
            // draw the unfilled faces of a computed symbol.
            var centrelineBars = reinforcementOnly ? element.ViewerRebarBars : null;
            if (body == null || centrelineBars != null && !SuppliesSurfaces(body))
            {
                var curve = options.IncludeModelLinesAndReinforcement ? ModelCurve(element) : null;
                var line = ModelLine(curve);
                var arc = curve is { CurveType: "Arc" } && GridAxis.Tessellate([curve], ArcChordErrorFeet) is { } samples
                    ? samples.Select(p => new MeshVector(p[0], p[1], p[2])).ToArray() : null;
                var linePairs = options.IncludeModelLinesAndReinforcement && AreaReinforcementBounds(element) is { } bounds
                    && element.SerializedHostId is int hostId && document.GetElement(hostId)?.Geometry is { } host
                    ? AreaReinforcementOutline(element.AreaReinforcementPlane!, host, bounds) : null;
                var rebar = reinforcement && element.ViewerRebarBars is { } bars ? ReinforcementMeshes.Build(bars) : null;
                // the bars and sheets of an area are elements of their own; the outline of an area reinforcement is drawn with the model lines only
                bool ownsNoShape = element.RootClassName == "FabricArea"
                    || element.RootClassName == "RebarSystem" && !options.IncludeModelLinesAndReinforcement;
                elements.Add(new ElementMesh
                {
                    ElementId = element.Id,
                    Line = line,
                    Arc = arc,
                    LinePairs = linePairs,
                    Meshes = rebar == null ? [] : Keep([rebar]),
                    Coverage = line != null || arc != null || linePairs != null || rebar != null || ownsNoShape ? MeshCoverage.Complete
                        : info.WideLayoutNotRewritten && !info.SourceSchemaSceneGeometry ? MeshCoverage.Undecoded : MeshCoverage.NoGeometry,
                });
                continue;
            }
            if (options.UseSymbolPlacements && ReferenceEquals(body, element.Geometry)
                && PlacementsOf(body, centrelineBars != null) is var (placements, failedInSymbols, untriangulatedInSymbols, symbolGhosts)
                // These placements are rigid, so area is checked once in the shared symbol's frame.
                && (centrelineBars == null || placements.Exists(placement => symbolCache[placement.SymbolId]!.HasUsableArea)))
            {
                foreach (var placement in placements)
                    placedSymbols.TryAdd(placement.SymbolId, symbolCache[placement.SymbolId]!.Meshes);
                int ownUntriangulated = Math.Max(0, body.UntriangulatedFaces - untriangulatedInSymbols);
                int totalFailed = failedInSymbols + ownUntriangulated;
                if (stairCopies.TryGetValue(element.Id, out var storeys))
                {
                    totalFailed *= storeys.Length + 1;
                    placements.AddRange([.. storeys.SelectMany(rise => placements.Select(placement => placement with
                    {
                        Transform = placement.Transform with
                        {
                            Origin = placement.Transform.Origin with { Z = placement.Transform.Origin.Z + rise },
                        },
                    }))]);
                }
                elements.Add(new ElementMesh
                {
                    ElementId = element.Id,
                    Placements = placements,
                    Coverage = CoverageOf(true, body, totalFailed, symbolGhosts),
                    UntriangulatedFaces = totalFailed,
                });
                continue;
            }
            var (meshes, failed) = Draw(body, element.RootClassName != FamilyRules.ImportClass, filledOnly: centrelineBars != null);
            // Faces that supply a surface can still give nothing to see: they have no area, or cannot be triangulated.
            if (centrelineBars != null && !meshes.Exists(HasArea) && ReinforcementMeshes.Build(centrelineBars) is { } tube)
            {
                elements.Add(new ElementMesh { ElementId = element.Id, Meshes = Keep([tube]), Coverage = MeshCoverage.Complete });
                continue;
            }
            // A face left out of the reader's triangulation of its trim loops (see GeometryData.UntriangulatedFaces).
            failed += body.UntriangulatedFaces;
            if (stairCopies.TryGetValue(element.Id, out var rises))
            {
                failed *= rises.Length + 1;
                meshes.AddRange([.. rises.SelectMany(rise => meshes.Select(mesh => Moved(mesh, [], [], [0, 0, rise])))]);
            }
            // A body with nothing but earlier states (a curtain wall) or voids has nothing to draw: it is not missing geometry.
            var bodyFaces = body.ReadFaces;
            bool nothingToDraw = bodyFaces.Count > 0 && bodyFaces.All(face => face.DisplayFace.EarlierState || face.DisplayFace.VoidForm);
            elements.Add(new ElementMesh
            {
                ElementId = element.Id,
                Meshes = Keep(meshes),
                Coverage = CoverageOf(meshes.Count > 0 || nothingToDraw, body, failed, false),
                UntriangulatedFaces = failed,
            });
        }
        if (drawable.Count > 0) progress?.Report((drawable.Count, drawable.Count));
        if (options.IncludeDatumGeometry)
        {
            var existing = elements.Select(element => element.ElementId).ToHashSet();
            double lowestLevel = info.Elements.Where(element => BuildingStoreyResolver.IsProjectLevel(element) && element.LevelPlane != null)
                .Select(element => element.LevelPlane!.Origin[2]).Where(double.IsFinite).DefaultIfEmpty(double.NaN).Min();
            foreach (var element in info.Elements)
                if (!existing.Contains(element.Id) && DatumLinePairs(element, lowestLevel) is { } linePairs)
                {
                    elements.Add(new ElementMesh
                    {
                        ElementId = element.Id, LinePairs = linePairs, IsDatum = true, Coverage = MeshCoverage.Complete,
                    });
                }
        }
        return new MeshSet
        {
            Elements = elements,
            Symbols = placedSymbols,
            GeometryUndecoded = info.WideLayoutNotRewritten && !info.SourceSchemaSceneGeometry,
            FamilyGaps = familyShape?.Gaps ?? (info.IsStandaloneFamily ? ["owner"] : []),
        };
    }

    /// <summary>How far above (feet) the runs, landings and supports of a stair stand again on each level a multistory stair repeats
    /// it on, by element id. The file stores their geometry at the base level only. Railings are elements of their own, stored on
    /// every level. A level whose elevation is unknown or only estimated repeats nothing.</summary>
    private static Dictionary<int, double[]> StairCopyRises(RvtDocument document)
    {
        var rises = new Dictionary<int, double[]>();
        foreach (var stair in document.RawData.Elements)
        {
            if (stair.StairSceneCopiesUnverified || stair.SerializedStairCopyLevelIds is not { Length: > 0 } levels
                || stair.SerializedStairCore is not { } core
                || stair.LookupParameter(BuiltInParameter.STAIRS_BASE_LEVEL_PARAM) is not
                    { StorageType: StorageType.ElementId, HasRevitValue: true, Value: int baseLevel }
                || Elevation(baseLevel) is not double bottom) continue;
            double[] ofStair = [.. levels.Select(level => Elevation(level) - bottom).OfType<double>().Where(rise => rise != 0)];
            if (ofStair.Length == 0) continue;
            rises[stair.Id] = ofStair;
            foreach (var component in core) rises[component.Id] = ofStair;
        }
        return rises;

        double? Elevation(int id) => document.GetElement(id) is { CategoryId: (int)BuiltInCategory.OST_Levels } element
            && !document.RawData.InferredLevelElevationIds.Contains(id)
            && element.LookupParameter(BuiltInParameter.LEVEL_ELEV) is
                { StorageType: StorageType.Double, HasRevitValue: true, Value: double feet } ? feet : null;
    }

    /// <summary>The material of a face: its own, else that of the symbol face it was placed from, else that of the graphics
    /// style of its Geometry node, else none (0).</summary>
    private static int MaterialOf(RvtDocument document, GeoFace face)
    {
        if (face.RenderStyleId is > 0 and int own && IsMaterial(document, own)) return own;
        if (face.NestedRenderStyleId is > 0 and int nested && IsMaterial(document, nested)) return nested;
        if (face.GeometryStyle > 0 && document.RawData.GraphicsStyles?.TryGetValue(face.GeometryStyle, out var style) == true
            && style.Material > 0 && IsMaterial(document, style.Material))
            return style.Material;
        return 0;
    }

    private static bool IsMaterial(RvtDocument document, int id) => document.GetElement(id)?.CategoryId == MaterialsCategoryId;

    // Whether a triangle of the mesh is wider than a rounding error: corners of one line that round apart still give a
    // triangle, of no area.
    private static bool HasArea(TriangleMesh mesh)
    {
        const double flatFeet = 1e-6;
        Pt3 At(int index) => new(mesh.Positions[3 * index], mesh.Positions[3 * index + 1], mesh.Positions[3 * index + 2]);
        for (int i = 0; i + 2 < mesh.Indices.Length; i += 3)
        {
            var corner = At(mesh.Indices[i]);
            Pt3 first = At(mesh.Indices[i + 1]) - corner, second = At(mesh.Indices[i + 2]) - corner;
            double longest = Math.Max(Math.Max(first.Norm, second.Norm), (second - first).Norm);
            if (Pt3.Cross(first, second).Norm > flatFeet * longest) return true;
        }
        return false;
    }

    /// <summary>The shape of a family file in the type <paramref name="typeIndex"/> of <see cref="RvtDocument.FamilyTypes"/>,
    /// computed from the relations of the family, or why it is not computed. The relations are used only when they and the
    /// forms built from them reproduce what the file stores for the type it was saved at. Where they do not, the types that differ
    /// from the saved type in no parameter that the family reads, other than to show a form or give it a material, are the shape
    /// the file stores, with what each shows and the materials it gives; the other types are refused. Where they do, a type of that
    /// kind that they do not compute is the shape the file stores too.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The document has no family type of that index.</exception>
    public static RvtFamilyTypeMeshes ComputeFamilyType(RvtDocument document, int typeIndex) =>
        ComputeFamilyType(document, typeIndex, false);

    /// <summary>The facets a circle is cut into to be shown: the area of the polygon is less than that of the circle by
    /// (2 pi / n)^2 / 6, 1.3e-5 for 720 where the facets of the file lose a tenth. The ring of the valve is held to 1e-4 of the volume
    /// Revit gives, where the sizes solved from the file already differ by up to 5.2e-5: the facets may lose 4.8e-5 at most, which
    /// 370 facets do.</summary>
    internal const int SmoothFacets = 720;

    /// <summary>The shape of a family file in the type <paramref name="typeIndex"/>, as <see cref="ComputeFamilyType(RvtDocument, int)"/>.
    /// With <paramref name="smooth"/> the circles of the forms and of the loaded families are cut into facets of
    /// <see cref="SmoothFacets"/> facets, as a viewer shows them, where the file stores them as a few flat faces and the type is
    /// compared with those faces. The members of a combination are cut so too: Revit's combination of the valve is exact cylinders and
    /// planes, and its box is that of Revit's own coarse cut of them.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The document has no family type of that index.</exception>
    public static RvtFamilyTypeMeshes ComputeFamilyType(RvtDocument document, int typeIndex, bool smooth)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.RawData.Family is not { Types: { } types } family || typeIndex < 0 || typeIndex >= types.Types.Count)
            throw new ArgumentOutOfRangeException(nameof(typeIndex), typeIndex, "The document has no family type of this index.");
        return Compute(document, family, types, typeIndex, smooth);
    }

    /// <summary>The shape of a family file in the type of the row <paramref name="rowIndex"/> of
    /// <see cref="RvtDocument.FamilyCatalogTypes"/>, computed as <see cref="ComputeFamilyType(RvtDocument, int, bool)"/> computes a
    /// stored type, or why it is not computed.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The document has no catalogue row of that index.</exception>
    public static RvtFamilyTypeMeshes ComputeCatalogType(RvtDocument document, int rowIndex, bool smooth = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.RawData.FamilyCatalog is not { Types: { } rows } catalog || rowIndex < 0 || rowIndex >= rows.Count)
            throw new ArgumentOutOfRangeException(nameof(rowIndex), rowIndex, "The document has no catalogue row of this index.");
        if (rows[rowIndex].Refusal is { } refused) return new(null, refused);
        return Compute(document, catalog.Data!, catalog.Data!.Types!, catalog.TypeIndex[rowIndex], smooth);
    }

    private static RvtFamilyTypeMeshes Compute(RvtDocument document, FamilyData family, RvtFamilyTypes types, int typeIndex, bool smooth)
    {
        int facetsPerTurn = smooth ? SmoothFacets : 0;
        var prepared = family.Prepared ??= PrepareFamily(document, family, types);
        if (prepared.Refusal is { } refused) return new(null, refused);
        var computed = ComputeShape(prepared, family.Records, ValuesIn(prepared, types, typeIndex), face => MaterialOf(document, face),
            facetsPerTurn, prepared.MovedTexts.ElementAtOrDefault(typeIndex));
        // A type shaped as saved that the model does not compute is the shape the file stores.
        if (computed.Refusal == null || StoredFor(prepared, types, family.Records, typeIndex) is not { } stored) return computed;
        return ComputeShape(stored, family.Records, ValuesIn(stored, types, typeIndex), face => MaterialOf(document, face), facetsPerTurn);
    }

    /// <summary>What a page needs to compute the types <paramref name="typeIndexes"/> of <see cref="RvtDocument.FamilyTypes"/>
    /// itself, as <see cref="ComputeFamilyType(RvtDocument, int, bool)"/> computes them smooth, with corners in units of which
    /// <paramref name="unitsPerFoot"/> make a foot; or why no type of the family is computed. The page numbers the types as
    /// <paramref name="typeIndexes"/> lists them.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> or <paramref name="typeIndexes"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The document has no family type of one of the indexes, or
    /// <paramref name="unitsPerFoot"/> is not a positive number.</exception>
    public static RvtFamilyTypeProgram BuildFamilyTypeProgram(RvtDocument document, IReadOnlyList<int> typeIndexes, double unitsPerFoot)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(typeIndexes);
        ThrowUnlessPositive(unitsPerFoot);
        if (document.RawData.Family is not { Types: { } types } family
            || typeIndexes.Any(index => index < 0 || index >= types.Types.Count))
            throw new ArgumentOutOfRangeException(nameof(typeIndexes), "The document has no family type of an index.");
        return Programmed(document, family, types, typeIndexes, unitsPerFoot, null);
    }

    /// <summary>What a page needs to compute the types of the rows <paramref name="rowIndexes"/> of
    /// <see cref="RvtDocument.FamilyCatalogTypes"/> itself, as <see cref="BuildFamilyTypeProgram"/> does for stored types. The page
    /// numbers the types as <paramref name="rowIndexes"/> lists them; a refused row is refused there with its refusal.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> or <paramref name="rowIndexes"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The document has no catalogue row of one of the indexes, or
    /// <paramref name="unitsPerFoot"/> is not a positive number.</exception>
    public static RvtFamilyTypeProgram BuildCatalogTypeProgram(RvtDocument document, IReadOnlyList<int> rowIndexes, double unitsPerFoot)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(rowIndexes);
        ThrowUnlessPositive(unitsPerFoot);
        if (document.RawData.FamilyCatalog is not { Types: { } rows } catalog
            || rowIndexes.Any(index => index < 0 || index >= rows.Count))
            throw new ArgumentOutOfRangeException(nameof(rowIndexes), "The document has no catalogue row of an index.");
        // Without a row that was read there is nothing to compute: the refusal of the first one says why.
        if (catalog.Data is not { Types: { } types } family)
            return new(null, [], [], rowIndexes.Count > 0 ? rows[rowIndexes[0]].Refusal : new("not-computed"));
        // A refused row takes the place of the saved type in the data and is refused by its own refusal.
        return Programmed(document, family, types,
            [.. rowIndexes.Select(row => catalog.TypeIndex[row] is >= 0 and var at ? at : types.CurrentIndex)], unitsPerFoot,
            [.. rowIndexes.Select(row => rows[row].Refusal)]);
    }

    private static void ThrowUnlessPositive(double unitsPerFoot)
    {
        if (!(unitsPerFoot > 0 && double.IsFinite(unitsPerFoot)))
            throw new ArgumentOutOfRangeException(nameof(unitsPerFoot), unitsPerFoot, "Not a positive number.");
    }

    private static RvtFamilyTypeProgram Programmed(RvtDocument document, FamilyData family, RvtFamilyTypes types,
        IReadOnlyList<int> typeIndexes, double unitsPerFoot, IReadOnlyList<RvtFamilyRefusal?>? refusals)
    {
        var prepared = family.Prepared ??= PrepareFamily(document, family, types);
        if (prepared.Refusal is { } refused) return new(null, [], [], refused);
        Func<GeoFace, int> materialOf = face => MaterialOf(document, face);
        IReadOnlyList<IReadOnlyDictionary<long, double>> values = [.. typeIndexes.Select(index => ValuesIn(prepared, types, index))];
        // The page computes each type; one that may be the shape the file stores falls back to it where the model refuses it.
        var (fromStored, stored) = MayBeStored(prepared, types, family.Records, typeIndexes, values, materialOf);
        if (refusals != null) fromStored = [.. fromStored.Select((maybe, at) => maybe && refusals[at] == null)];
        string? storedData = null;
        IReadOnlyList<int> storedMaterials = [];
        if (stored != null)
            (storedData, storedMaterials) = FamilyTypeProgram.Describe(stored, family.Records,
                [.. typeIndexes.Select(index => ValuesIn(stored, types, index))], materialOf, id => IsMaterial(document, id),
                unitsPerFoot, SmoothFacets);
        var (data, materials) = FamilyTypeProgram.Describe(prepared, family.Records, values, materialOf,
            id => IsMaterial(document, id), unitsPerFoot, SmoothFacets,
            [.. typeIndexes.Select((index, at) => refusals?[at] ?? prepared.MovedTexts.ElementAtOrDefault(index))], storedData, fromStored);
        return new(data, prepared.Elements, [.. materials.Union(storedMaterials).Order()], null);
    }

    /// <summary>The types of a page that may be the shape the file stores, and that shape: those shaped as saved
    /// (<see cref="ShapedAsSaved"/>) that the model may not compute, because it does not solve the saved type, the type shows
    /// other forms than the saved type does or the values of the type alone refuse it. A page computes each type with the model
    /// and takes the stored shape where it refuses a type of those. None, with no shape, where the file does not give one.</summary>
    private static (bool[] Types, FamilyPreparation? Shape) MayBeStored(FamilyPreparation prepared, RvtFamilyTypes types,
        FamilyRecords? records, IReadOnlyList<int> typeIndexes, IReadOnlyList<IReadOnlyDictionary<long, double>> values,
        Func<GeoFace, int> materialOf)
    {
        var none = new bool[typeIndexes.Count];
        if (prepared.StoredShape == null || records == null) return (none, null);
        var saved = ValuesIn(prepared, types, types.CurrentIndex);
        // A cut that closes with the stored facets can fail with the finer circles the page draws.
        bool? unsolved = null;
        bool SavedUnsolved() => unsolved ??= ComputeShape(prepared, records, saved, materialOf, SmoothFacets,
            prepared.MovedTexts.ElementAtOrDefault(types.CurrentIndex)).Refusal != null;
        var maybe = typeIndexes.Select((index, at) => ShapedAsSaved(types, records, index)
            && (prepared.MovedPlane(values[at]) != null || prepared.MovedTexts.ElementAtOrDefault(index) != null
                || prepared.UnstoredCount(values[at]) != null || prepared.UnmadeTurn(values[at]) != null
                || !ShowsAsSaved(prepared.Model!, values[at], saved) || SavedUnsolved())).ToArray();
        if (!maybe.Contains(true) || prepared.StoredShape.Value is not { } shape) return (none, null);
        maybe = [.. maybe.Select((may, at) => may && Follows(shape, typeIndexes[at]))];
        return maybe.Contains(true) ? (maybe, shape) : (none, null);
    }

    /// <summary>Whether a type shows the forms and instances that the saved type does, and has the numbers that a form is shown
    /// or takes a material by, so that the model computes it as it computes the saved type.</summary>
    private static bool ShowsAsSaved(FamilyModel model, IReadOnlyDictionary<long, double> values, IReadOnlyDictionary<long, double> saved)
    {
        var forms = model.Extrusions.Select(form => (form.VisibilityParameterId, form.MaterialParameterId))
            .Concat(model.Revolutions.Select(form => (form.VisibilityParameterId, form.MaterialParameterId)))
            .Concat(model.Sweeps.Select(form => (form.VisibilityParameterId, form.MaterialParameterId)));
        bool Given(long? parameter) => parameter is not long id || values.ContainsKey(id) == saved.ContainsKey(id);
        return forms.All(form => Given(form.VisibilityParameterId) && Given(form.MaterialParameterId)
                && IsShown(form.VisibilityParameterId, values) == IsShown(form.VisibilityParameterId, saved))
            && model.Placements.All(placement => Given(placement.VisibilityParameterId)
                && IsShown(placement, values) == IsShown(placement, saved));
    }

    /// <summary>How far a place of a form kept as the file stores it may be from where the file has it (feet), as the solver takes a
    /// number for the one it is stored as.</summary>
    private const double StoredTolerance = 1e-6;

    /// <summary>The shape of a prepared family for the values of one type. Its twin in a page is <c>family_types.js</c>:
    /// a change here is made there too (FamilyTypeProgramTests compares them). <paramref name="movedText"/> is the refusal of a
    /// type that gives another text than the saved type to an input of a held plane (<see cref="FamilyPreparation.MovedTexts"/>);
    /// it is given after that of the numbers, as the data written for a page gives it.</summary>
    internal static RvtFamilyTypeMeshes ComputeShape(FamilyPreparation prepared, FamilyRecords? records,
        IReadOnlyDictionary<long, double> values, Func<GeoFace, int> materialOf, int facetsPerTurn, RvtFamilyRefusal? movedText = null) =>
        ComputeShapeWithPositions(prepared, records, values, materialOf, facetsPerTurn, movedText, out _);

    /// <summary>Compute the shape and expose the solved positions for comparing family preparations.</summary>
    internal static RvtFamilyTypeMeshes ComputeShapeWithPositions(FamilyPreparation prepared, FamilyRecords? records,
        IReadOnlyDictionary<long, double> values, Func<GeoFace, int> materialOf, int facetsPerTurn, RvtFamilyRefusal? movedText,
        out double[]? solvedPositions)
    {
        solvedPositions = null;
        var model = prepared.Model!;
        RvtFamilyTypeMeshes Refused(string code, long id) => new(null, new(code, id.ToString(CultureInfo.InvariantCulture)));
        if ((prepared.MovedPlane(values) ?? movedText ?? prepared.UnstoredCount(values) ?? prepared.UnmadeTurn(values)) is { } untaken)
            return new(null, untaken);
        var (shown, unshown) = ShownModel(model, values);
        if (shown == null) return new(null, unshown);
        var solution = FamilySolver.Solve(shown, values, keepStored: true, holdsOf: model);
        if (solution.Positions is not { } positions) return new(null, solution.Refusal);
        solvedPositions = positions;
        // A form kept as the file stores it is drawn so only where none of its places has moved and its parameters are as saved.
        if (shown.Stored.Values.FirstOrDefault(stored => stored.Variables.Any(variable =>
                    !(Math.Abs(positions[variable] - shown.Variables[variable].Stored) <= StoredTolerance))
                || stored.Parameters.Any(parameter => values[parameter] != prepared.SavedValues![parameter])) is { } shifted)
            return new(null, shifted.Why);
        // A saved measurement can feed a formula that amplifies even a tiny witness move. Allow reconstruction roundoff only
        // between the stored position and the saved solve, never between the saved solve and this type.
        if (shown.Measured.Count > 0)
        {
            var baseline = prepared.MeasurementBaseline?.Positions.Value;
            foreach (var measured in shown.Measured)
                foreach (int variable in measured.Variables)
                {
                    double stored = shown.Variables[variable].Stored;
                    double saved = prepared.MeasurementBaseline == null ? stored : baseline?[variable] ?? double.NaN;
                    if (!(Math.Abs(saved - stored) <= StoredTolerance) || positions[variable] != saved)
                        return new(null, measured.Why);
                }
        }
        if (FamilyContourChecks.Check(shown, positions, values) is { } degenerate) return new(null, degenerate);

        var material = MaterialIn(values);
        var built = shown.Extrusions.ToDictionary(extrusion => extrusion.ElementId);
        var turned = shown.Revolutions.ToDictionary(revolution => revolution.ElementId);
        var swept = shown.Sweeps.ToDictionary(sweep => sweep.ElementId);
        bool IsBuilt(int id) => built.ContainsKey(id) || turned.ContainsKey(id) || swept.ContainsKey(id) || shown.Frozen.ContainsKey(id);
        // The members of a combination are hidden only with it, so one hidden member is a hidden combination.
        var joined = shown.Combinations.Where(combination => combination.Members.All(IsBuilt))
            .ToDictionary(combination => combination.ElementId);
        var withVoids = model.Combinations.Where(combination => combination.Voids.Count > 0)
            .Select(combination => combination.ElementId).ToHashSet();
        var elements = new List<ElementMesh>();
        // The stand of an instance in this type: turned by the angles its parameters give, or why the type has none.
        (FamilyPlacement? Stood, IReadOnlyList<double>? At, RvtFamilyRefusal? Refusal) Stand(FamilyPlacement placement)
        {
            // The places the origin of the instance is read from: those the type solves, but for an instance off the axis of a
            // revolution, which stands where the turn takes it.
            IReadOnlyList<double> at = positions;
            // An instance on the cap of a revolution turns with the angle that this type gives it.
            if (placement.Turn is { } stand)
            {
                var (basis, origin, unturned) = stand.Turned(placement.Basis, placement.Origin, values, positions, model.Variables);
                if (basis == null) return (null, null, unturned);
                placement = placement with { Basis = basis };
                if (origin != null)
                {
                    var turnedAt = positions.ToArray();
                    for (int axis = 0; axis < 3; axis++) turnedAt[placement.Origin[axis]] = origin[axis];
                    at = turnedAt;
                }
            }
            // An instance turned by a labelled angle stands at the angle this type gives it.
            if (placement.Spin is { } spin)
            {
                var (spun, unspun) = spin.Turned(placement.Basis, values);
                if (spun == null) return (null, null, unspun);
                placement = placement with { Basis = spun };
            }
            // So does one that stands along a leg whose angle a label gives.
            if (placement.Leg is { } leg)
            {
                var (basis, unturned) = leg.Turned(placement.Basis, values);
                if (basis == null) return (null, null, unturned);
                placement = placement with { Basis = basis };
            }
            return (placement, at, null);
        }
        foreach (int id in prepared.Elements)
        {
            // An instance taken as the file stores it: the same shape, moved to where this type has the instance.
            if (prepared.Carried?.TryGetValue(id, out var carried) == true)
            {
                var placement = model.Placements.Single(item => item.ElementId == id);
                if (!IsShown(placement, values))
                {
                    elements.Add(new ElementMesh { ElementId = id, Coverage = MeshCoverage.Complete });
                    continue;
                }
                var (stoodCarried, carriedAt, unstoodCarried) = Stand(placement);
                if (stoodCarried == null) return new(null, unstoodCarried);
                if (!carried.TakesTheSame(values)) return new(null, carried.Why);
                var finished = materialOf;
                if (carried.Material is long chosenBy)
                {
                    if (!values.TryGetValue(chosenBy, out double chosen)) return Refused("underdetermined", chosenBy);
                    finished = face => materialOf(Finished(face, (int)chosen));
                }
                var (kept, keptFailed) = CarriedMeshes(carried, finished, facetsPerTurn > 0);
                if (keptFailed > 0) return Refused("degenerate-geometry", id);
                double[] moved = [.. placement.Origin.Select(variable => carriedAt![variable] - model.Variables[variable].Stored)];
                // A stand that turned is a rotation about the origin of the instance: the stored shape turns with it, from the stand
                // the file stores to the stand of this type.
                var turn = FamilyNested.RotationBetween(placement.Basis, stoodCarried.Basis);
                if (turn == null) return Refused("unsupported-construct", id);
                double[] from = [.. placement.Origin.Select(variable => model.Variables[variable].Stored)];
                elements.Add(new ElementMesh
                {
                    ElementId = id, Coverage = MeshCoverage.Complete,
                    Meshes = [.. kept.Select(mesh => Moved(mesh, turn, from, moved))],
                });
                continue;
            }
            // An instance of a family loaded into this one: the faces of that family, solved for what this type gives it.
            if (prepared.Nested?.TryGetValue(id, out var instance) == true)
            {
                var placement = model.Placements.Single(item => item.ElementId == id);
                if (!IsShown(placement, values))
                {
                    elements.Add(new ElementMesh { ElementId = id, Coverage = MeshCoverage.Complete });
                    continue;
                }
                var (stood, standAt, unstood) = Stand(placement);
                if (stood == null) return new(null, unstood);
                // A parameter that chooses the type may give the instance another loaded family in this type.
                (instance, placement) = instance.For(stood, records!, values);
                var (placed, why) = FamilyNested.Solve(instance.Shape, placement, records!, values, standAt!);
                if (placed == null) return new(null, why);
                if (DrawnInstance(instance, placed, placement, materialOf, facetsPerTurn) is not { } nestedFaces)
                    return Refused("degenerate-geometry", id);
                var (nestedMeshes, nestedFailed) = Triangulate(nestedFaces, materialOf);
                if (nestedFailed > 0) return Refused("degenerate-geometry", id);
                elements.Add(new ElementMesh { ElementId = id, Meshes = nestedMeshes, Coverage = MeshCoverage.Complete });
                continue;
            }
            // A form cut by instances of loaded families: whole, less the voids of the instances this type shows.
            if (model.CutForms.ContainsKey(id) && IsBuilt(id))
            {
                if (StyledFaces(id, shown, prepared.Faces!, values, positions, facetsPerTurn, cutting: true) is not { } plate)
                    return Refused("degenerate-geometry", id);
                var (cutters, why) = FamilyCutForms.VoidsOf(prepared, records!, id, values, positions, facetsPerTurn);
                if (cutters == null) return new(null, why);
                // Voids that leave nothing of the form are no shape Revit is known to give a type.
                if (FamilyCombine.Join([plate], [.. cutters.Select(cutter => cutter.Faces)], materialOf) is not { Count: > 0 } cutPlate)
                    return Refused("degenerate-geometry", id);
                var (cutMeshes, cutFailed) = Triangulate(cutPlate, materialOf);
                if (cutFailed > 0) return Refused("degenerate-geometry", id);
                elements.Add(new ElementMesh { ElementId = id, Meshes = cutMeshes, Coverage = MeshCoverage.Complete });
                continue;
            }
            joined.TryGetValue(id, out var combination);
            if (combination == null && !IsBuilt(id))
            {
                elements.Add(new ElementMesh { ElementId = id, Coverage = MeshCoverage.Complete });
                continue;
            }
            // Disabling the last void removes subtraction, not the union. Joining requires outward-facing member faces.
            bool join = combination != null && withVoids.Contains(id);
            // The faces of one form with their styles, or null where the stored face that gives one its style is not held.
            List<GeoFace>? Styled(int part, bool outward) => StyledFaces(part, shown, prepared.Faces!, values, positions, facetsPerTurn, outward);

            // Forms joined without voids are one solid, without the faces that lie inside it. Where the join gives no closed shape they
            // are drawn below, each whole: that shows the same outside. So are forms of more than one material: which of them gives a face
            // that two forms share its material is not known.
            if (!join && combination?.Members.Count > 1)
            {
                var whole = combination.Members.Select(part => Styled(part, outward: true)).ToList();
                if (whole.All(part => part != null) && whole.SelectMany(part => part!).Select(materialOf).Distinct().Count() == 1
                    && FamilyCombine.Join([.. whole.Select(part => part!)], [], materialOf) is { Count: > 0 } union
                    && Painted(union, whole!, combination, positions) is { } paintedUnion && Triangulate(paintedUnion, materialOf) is (var unionMeshes, 0))
                {
                    elements.Add(new ElementMesh { ElementId = id, Meshes = unionMeshes, Coverage = MeshCoverage.Complete });
                    continue;
                }
                // The painted pieces are those of the joined faces.
                if (combination.Paint.Count > 0) return new(null, FamilySplitPaint.Unknown);
            }

            var faces = new List<GeoFace>();
            var solids = new List<IReadOnlyList<GeoFace>>();
            if (join)
            {
                var joining = combination!.Members.Except(combination.Voids).ToList();
                foreach (int part in joining)
                {
                    if (Styled(part, outward: true) is not { } solid) return Refused("degenerate-geometry", part);
                    solids.Add(solid);
                }
                var voids = combination.Voids.Select(part => FamilyCombine.Shape(shown, part, positions, facetsPerTurn)).ToList();
                if (FamilyCombine.Join(solids, voids, materialOf, combination.SparedIn(joining, [.. combination.Voids])) is not { } cut) return Refused("degenerate-geometry", id);
                faces = cut;
            }
            else
            {
                foreach (int part in combination?.Members ?? [id])
                {
                    if (Styled(part, outward: false) is not { } own) return Refused("degenerate-geometry", part);
                    solids.Add(own);
                    faces.AddRange(own);
                }
            }
            if (combination != null)
            {
                if (Painted(faces, solids, combination, positions) is not { } painted) return new(null, FamilySplitPaint.Unknown);
                faces = painted;
            }
            var (meshes, failed) = Triangulate(faces, materialOf);
            if (failed > 0) return Refused("degenerate-geometry", id);
            elements.Add(new ElementMesh { ElementId = id, Meshes = meshes, Coverage = MeshCoverage.Complete });
        }
        return AddMembers(model, values, elements) is { } unalike ? new(null, unalike) : new(elements, null);
    }

    // The members a type gives an array of drawn instances beyond those the file stores: each is the second one moved on by the step
    // between the first two. Nothing says which member Revit copies, so the stored ones must draw alike, one step apart.
    private static RvtFamilyRefusal? AddMembers(FamilyModel model, IReadOnlyDictionary<long, double> values, List<ElementMesh> elements)
    {
        foreach (var array in model.Placements.Where(item => item.Array is { Cutter: false }).GroupBy(item => item.Array!.ArrayId))
        {
            var place = array.First().Array!;
            // A larger count of any other array is one only a type that hides every member keeps (UnstoredCount).
            if (place.Count(values) is not int count || count <= place.Stored || array.All(item => !IsShown(item.VisibilityParameterId, values)))
                continue;
            var members = array.OrderBy(item => item.Array!.Index)
                .Select(item => elements.FindIndex(element => element.ElementId == item.ElementId)).ToList();
            if (members.Count != place.Stored || members.Contains(-1)) return new("unsupported-construct", $"members of array {array.Key}");
            var drawn = members.Select(at => elements[at].Meshes).ToList();
            if (drawn[0].Count == 0 || drawn[1].Count == 0) return new("unsupported-construct", $"members of array {array.Key} differ");
            double[] step = [.. Enumerable.Range(0, 3).Select(axis => drawn[1][0].Positions[axis] - drawn[0][0].Positions[axis])];
            if (drawn.Where((meshes, index) => !MovedAlike(drawn[0], meshes, step, index)).Any())
                return new("unsupported-construct", $"members of array {array.Key} differ");
            var second = elements[members[1]];
            elements[members[1]] = new ElementMesh
            {
                ElementId = second.ElementId, Coverage = second.Coverage,
                Meshes = [.. second.Meshes, .. Enumerable.Range(place.Stored, count - place.Stored)
                    .SelectMany(index => drawn[1].Select(mesh => Moved(mesh, [], [0, 0, 0], [.. step.Select(by => by * (index - 1))])))],
            };
        }
        return null;
    }

    // Whether one list of meshes is the other moved by a number of steps.
    private static bool MovedAlike(IReadOnlyList<TriangleMesh> first, IReadOnlyList<TriangleMesh> other, double[] step, int steps) =>
        first.Count == other.Count && first.Zip(other).All(pair => pair.First.MaterialId == pair.Second.MaterialId
            && pair.First.Indices.SequenceEqual(pair.Second.Indices) && pair.First.Positions.Length == pair.Second.Positions.Length
            && pair.First.Positions.Select((value, at) => Math.Abs(value + steps * step[at % 3] - pair.Second.Positions[at])).All(off => off <= StoredTolerance));

    // The faces of a combination with its painted pieces; null where a type does not tell them.
    private static List<GeoFace>? Painted(List<GeoFace> faces, IReadOnlyList<IReadOnlyList<GeoFace>> solids, FamilyCombination combination,
        IReadOnlyList<double> positions)
    {
        List<GeoFace>? painted = faces;
        foreach (var paint in combination.Paint)
            if (painted != null) painted = FamilyCombine.Paint(painted, solids, paint, positions);
        return painted;
    }

    /// <summary>The faces of the form <paramref name="part"/> of <paramref name="shown"/> at the positions and values given, with the
    /// styles they have there: the material its parameter or its paint gives each, else that of the stored face it is computed for
    /// (<paramref name="stored"/>), whose graphics styles it takes. A cut takes the faces of a form to look out of it, whatever way the
    /// file has the ends of a circle or of a sweep. Null where the stored face that gives one its style is not held.</summary>
    private static List<GeoFace>? StyledFaces(int part, FamilyModel shown,
        IReadOnlyDictionary<(int ElementId, FamilyFaceKey Face), GeoFace> stored, IReadOnlyDictionary<long, double> values,
        IReadOnlyList<double> positions, int facetsPerTurn, bool cutting)
    {
        // A member the file stores whole is those faces, whatever the type.
        if (shown.Frozen.TryGetValue(part, out var frozen)) return [.. frozen];
        if (shown.Sweeps.FirstOrDefault(form => form.ElementId == part) is { } sweep)
        {
            // The faces of a sweep are all of one style: that of a stored face of it, with the material of the type.
            if (!stored.TryGetValue((part, FamilySweepBuilder.SideKey), out var style)) return null;
            int finish = sweep.MaterialParameterId is long chosenBy ? values.TryGetValue(chosenBy, out double chosen) ? (int)chosen : 0
                : Math.Max(style.RenderStyleId ?? 0, 0);
            var sides = FamilySweepBuilder.Faces(cutting ? sweep with { CapsTurned = FamilyEnds.None } : sweep, positions, facetsPerTurn);
            foreach (var face in sides)
            {
                face.RenderStyleId = finish;
                face.GeometryStyle = style.GeometryStyle;
                face.NestedRenderStyleId = style.NestedRenderStyleId;
            }
            return sides;
        }
        var keys = new List<FamilyFaceKey>();
        List<GeoFace> own;
        if (shown.Extrusions.FirstOrDefault(form => form.ElementId == part) is { } extrusion)
        {
            var material = MaterialIn(values);
            own = FamilyExtrusionBuilder.Faces(extrusion, positions, key =>
            {
                keys.Add(key);
                return material(extrusion, key);
            }, facetsPerTurn, cutting);
        }
        else
        {
            var turned = shown.Revolutions.First(form => form.ElementId == part);
            own = FamilyRevolutionBuilder.Faces(turned, positions, key =>
            {
                keys.Add(key);
                return turned.MaterialParameterId is long finish ? values.TryGetValue(finish, out double chosen) ? (int)chosen : 0
                    // No material is stored as nothing or as an id that is not one.
                    : stored.TryGetValue((part, key), out var held) ? Math.Max(held.RenderStyleId ?? 0, 0) : 0;
            }, facetsPerTurn);
        }
        foreach (var (face, key) in own.Zip(keys))
        {
            if (!stored.TryGetValue((part, key), out var held)) return null;
            // What gives a face without a material of its own one is that of the stored face it is computed for.
            face.GeometryStyle = held.GeometryStyle;
            face.NestedRenderStyleId = held.NestedRenderStyleId;
        }
        return own;
    }

    /// <summary>A mesh moved by <paramref name="moved"/>, after the rotation <paramref name="turn"/> (row by row; empty for none)
    /// about <paramref name="from"/>: where the instance it belongs to stands in a type, from where the file stores it.</summary>
    internal static TriangleMesh Moved(TriangleMesh mesh, double[] turn, double[] from, double[] moved) => new()
    {
        MaterialId = mesh.MaterialId, Indices = mesh.Indices,
        Normals = turn.Length == 0 ? mesh.Normals : Turned(turn, mesh.Normals, [0, 0, 0], [0, 0, 0]),
        Positions = turn.Length == 0 ? [.. mesh.Positions.Select((value, index) => value + moved[index % 3])]
            : Turned(turn, mesh.Positions, from, [.. from.Select((value, index) => value + moved[index])]),
    };

    // Points (or vectors, with both ends zero) taken through the rotation m (row by row) about from, to stand about to.
    private static double[] Turned(double[] m, double[] points, double[] from, double[] to)
    {
        var result = new double[points.Length];
        for (int at = 0; at + 2 < points.Length; at += 3)
            for (int i = 0; i < 3; i++)
                result[at + i] = to[i] + m[3 * i] * (points[at] - from[0]) + m[3 * i + 1] * (points[at + 1] - from[1])
                    + m[3 * i + 2] * (points[at + 2] - from[2]);
        return result;
    }

    /// <summary>The faces an instance taken from the file has: its curved ones refined where drawn smooth and the instance is one
    /// to cut finer (<see cref="CarriedInstance.Cut"/>).</summary>
    internal static IReadOnlyList<GeoFace> KeptFaces(CarriedInstance instance, bool smooth) =>
        smooth && instance.Cut ? SurfaceRefinement.Refine(instance.Faces) : instance.Faces;

    /// <summary>The triangles of an instance taken from the file, where the file has it; smooth as the saved shape of a family
    /// is drawn.</summary>
    internal static (List<TriangleMesh> Meshes, int Failed) CarriedMeshes(CarriedInstance instance, Func<GeoFace, int> materialOf,
        bool smooth)
    {
        bool refine = smooth && instance.Cut;
        bool hasTakenNode = false;
        var faces = refine ? SurfaceRefinement.Refine(instance.Faces, out hasTakenNode) : instance.Faces;
        var (meshes, failed) = TriangulateCore(faces, materialOf, refine ? hasTakenNode : DropsUntakenNodes(faces, false), smooth);
        return (meshes.ConvertAll(Welded), failed);
    }

    // An imported drawing is hundreds of thousands of small faces that repeat their points: one vertex for each point and
    // normal draws the same, and the page that holds these triangles is half the size.
    private static TriangleMesh Welded(TriangleMesh mesh)
    {
        var numberOf = new Dictionary<(double, double, double, double, double, double), int>();
        var positions = new List<double>();
        var normals = new List<double>();
        var number = new int[mesh.Positions.Length / 3];
        for (int vertex = 0, at = 0; vertex < number.Length; vertex++, at += 3)
        {
            var key = (mesh.Positions[at], mesh.Positions[at + 1], mesh.Positions[at + 2],
                mesh.Normals[at], mesh.Normals[at + 1], mesh.Normals[at + 2]);
            if (!numberOf.TryGetValue(key, out number[vertex]))
            {
                numberOf.Add(key, number[vertex] = numberOf.Count);
                positions.AddRange(mesh.Positions.AsSpan(at, 3));
                normals.AddRange(mesh.Normals.AsSpan(at, 3));
            }
        }
        return new()
        {
            MaterialId = mesh.MaterialId, Positions = [.. positions], Normals = [.. normals],
            Indices = [.. mesh.Indices.Select(index => number[index])],
        };
    }

    /// <summary>The faces of a body that the file holds whole, those Revit takes; null otherwise.</summary>
    internal static IReadOnlyList<GeoFace>? WholeFaces(GeometryData? body)
    {
        if (body == null || body.PlacedSymbolBox || body.UnresolvedSymbol || body.UntriangulatedFaces > 0
            || body.GhostNodes is { Count: > 0 }) return null;
        bool dropUntaken = DropsUntakenNodes(body.Faces, false);
        return body.Faces.Select(face => face.DisplayFace).Where(face => !dropUntaken || face.GeometryNode >= 0).ToList();
    }

    private static FamilyPreparation PrepareFamily(RvtDocument document, FamilyData family, RvtFamilyTypes types)
    {
        // Where nothing of the family draws in any type, its relations place nothing: none of them can refuse a type. A void, and
        // an instance that only cuts, count as drawn: they cut what the family is placed in.
        if (family.ElementRecordsRead && family.Elements.All(fact => !fact.Cutting && !fact.OnlyCuts
                && FamilyContent.Classify(fact).Kind == FamilyContentKind.Excluded))
            return new(new FamilyModel([new(0, true)], [], []), new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [], null);
        var modelled = Modelled(document.RawData, face => MaterialOf(document, face), family, types);
        // The model holds no face of a drawing that only the shape as saved takes.
        if (modelled.Refusal == null && family.DrawingFaces.Count > 0)
            modelled = new(null, null, [], new("unsupported-construct", "imported drawing with filled faces"));
        // Where the model refuses the saved type, the types shaped as saved are the shape the file stores and the others keep the
        // refusal.
        if (modelled.Refusal != null) return AsSaved(document, family, types, modelled.Refusal) ?? modelled;
        // Where it is built, it computes each type; one shaped as saved that it does not compute is the shape the file stores.
        var whole = new Lazy<FamilyPreparation?>(() => SavedShape(document, family, types) is { } saved
            && saved.Elements.SequenceEqual(modelled.Elements) ? saved : null);
        // A form kept as stored is joined by the facets the file has for it, coarser than the shape itself: a type shaped as saved
        // is left to the whole stored shape, where the file gives it.
        if (modelled.Model!.Stored.Values.FirstOrDefault() is { Why: var why } && family.Records is { } records
            && whole.Value is { } shape)
            modelled = modelled with
            {
                MovedTexts = [.. types.Types.Select((_, index) => ShapedAsSaved(types, records, index) && Follows(shape, index)
                    ? why : modelled.MovedTexts.ElementAtOrDefault(index))],
            };
        return modelled with { StoredShape = whole };
    }

    /// <summary>The shape the file stores, for the type at <paramref name="index"/> that the model does not compute, where the type is
    /// shaped as saved (<see cref="ShapedAsSaved"/>); null for any other type or where the file does not give that shape.</summary>
    private static FamilyPreparation? StoredFor(FamilyPreparation prepared, RvtFamilyTypes types, FamilyRecords? records, int index) =>
        prepared.StoredShape != null && records != null && ShapedAsSaved(types, records, index)
            && prepared.StoredShape.Value is { } shape && Follows(shape, index) ? shape : null;

    /// <summary>Whether there are types to switch between that differ in nothing the family reads: each parameter that its
    /// records name or that a loaded family follows is stored alike in all of them. An array takes its count from the
    /// parameter it is labelled with (BaseArray.m_labelId), which its record names; an array no parameter labels has the
    /// same count in every type.</summary>
    internal static bool ShapeAlike(RvtFamilyTypes types, FamilyRecords records)
    {
        if (types.Types.Count < 2 || records.UsedParameters is not { } used || Followed(records) is not { } followed)
            return false;
        return types.Types.SelectMany(type => type.Parameters).All(parameter => types.StoredAlike.Contains(parameter.Id)
            || !used.Contains(parameter.Id) && !followed.Contains(parameter.Id));
    }

    /// <summary>Whether the type at <paramref name="index"/> differs from the saved type in nothing the family reads (see
    /// <see cref="ShapeAlike"/>): its shape is then the one the file stores.</summary>
    internal static bool ShapedAsSaved(RvtFamilyTypes types, FamilyRecords records, int index)
    {
        if (records.UsedParameters is not { } used || Followed(records) is not { } followed
            || types.AlikeSaved.ElementAtOrDefault(index) is not { } alike) return false;
        return types.Types[index].Parameters.Concat(types.Types[types.CurrentIndex].Parameters)
            .All(parameter => alike.Contains(parameter.Id) || !used.Contains(parameter.Id) && !followed.Contains(parameter.Id));
    }

    // The parameters that the loaded families follow; null while a symbol of a drawn instance is not read, which could
    // follow any.
    internal static HashSet<long>? Followed(FamilyRecords records)
    {
        var symbols = records.Symbols ?? [];
        if ((records.Instances ?? []).Any(instance => instance.Shown
                && new[] { instance.SymbolId, instance.MasterSymbolId }.Any(id => symbols.All(symbol => symbol.Id != id))))
            return null;
        return symbols.SelectMany(symbol => symbol.Associations).Select(association => association.FamilyParameterId)
            .ToHashSet();
    }

    /// <summary>A family without a model of its relations: the types that differ in nothing that shapes it are the shape the
    /// file stores, each element taken as it is, shown where the type shows it and with the materials the type gives. The
    /// other types are refused with <paramref name="other"/>; with none, all types have to be alike (<see cref="ShapeAlike"/>).
    /// Null where the types are not such, the file does not hold that shape whole or what is shown or takes a material is not
    /// known to do so (<see cref="Switches"/>, <see cref="Finishes"/>).</summary>
    private static FamilyPreparation? AsSaved(RvtDocument document, FamilyData family, RvtFamilyTypes types,
        RvtFamilyRefusal? other)
    {
        if (family.Records is not { } records || other == null && !ShapeAlike(types, records)
            || SavedShape(document, family, types) is not { } saved) return null;
        return saved with
        {
            MovedTexts = other == null ? saved.MovedTexts
                : [.. types.Types.Select((_, index) => ShapedAsSaved(types, records, index) && Follows(saved, index) ? null : other)],
        };
    }

    // The stored shape holds a refusal for each row of a catalogue that it is not the shape of.
    private static bool Follows(FamilyPreparation shape, int index) => shape.MovedTexts.ElementAtOrDefault(index) == null;

    /// <summary>The family as the file stores it, for the types that differ from the saved type in nothing it reads
    /// (<see cref="ShapedAsSaved"/>): each element taken as it is, shown where the type shows it and with the materials the type
    /// gives. Null where there are no types to switch between, the file does not hold that shape whole or what is shown or takes a
    /// material is not known to do so (<see cref="Switches"/>, <see cref="Finishes"/>). A row of a catalogue that gives what is
    /// not known so is left out with a refusal (<see cref="Follows"/>) and does not take the shape from the other types.</summary>
    private static FamilyPreparation? SavedShape(RvtDocument document, FamilyData family, RvtFamilyTypes types)
    {
        // A drawing with filled faces counts as not read everywhere but here, where its faces are added as the file has them.
        if (!family.ElementRecordsRead && family.DrawingFaces.Count == 0 || family.Records is not { } records) return null;
        // There have to be types to switch between, unless a filled drawing is what the family shows: its faces are the same in the one
        // saved type. The saved type is not shaped as saved where what the family reads is unknown.
        if (types.Types.Count < 2 && family.DrawingFaces.Count == 0 || !ShapedAsSaved(types, records, types.CurrentIndex)) return null;
        var (listed, hidden, gaps) = FamilyElements(document.RawData, family);
        if (gaps.Length > 0) return null;
        var listedIds = listed.Select(item => item.Element.Id).ToHashSet();
        var shapes = new Dictionary<int, IReadOnlyList<GeoFace>?>();
        var taken = Taken(types);
        // The rows of a catalogue that give what cannot be followed: the shape is not theirs.
        var left = new HashSet<int>();
        if (taken == null && types.BeforeRows is { } stored && Taken(stored) is { } common)
        {
            // Judge each row against the stored types, not against switches or finishes added by another row.
            var bindings = records.Associations.Where(association => association.ElementPropertyId is
                (long)BuiltInParameter.IS_VISIBLE_PARAM or (long)BuiltInParameter.MATERIAL_ID_PARAM).ToList();
            var inputs = bindings.Select(association => association.FamilyParameterId).ToHashSet();
            var visibility = bindings.Where(association => association.ElementPropertyId == (long)BuiltInParameter.IS_VISIBLE_PARAM)
                .Select(association => association.FamilyParameterId).Distinct().Order().ToArray();
            // A shared placement or finish cannot choose between multiple associations to the same property.
            var ambiguous = bindings.GroupBy(association => (association.ElementId, association.ElementPropertyId))
                .Where(group => group.Select(association => association.FamilyParameterId).Distinct().Skip(1).Any())
                .SelectMany(group => group.Select(association => association.FamilyParameterId)).ToHashSet();
            var judged = new Dictionary<(string Changed, string Hidden), bool>();
            foreach (int index in Enumerable.Range(stored.Types.Count, types.Types.Count - stored.Types.Count)
                .Where(index => ShapedAsSaved(types, records, index)))
            {
                var changed = inputs.Where(id => stored.StoredAlike.Contains(id) && !types.AlikeSaved[index].Contains(id)).ToArray();
                if (changed.Length == 0) continue;
                var values = ValuesOf(types.Types[index]);
                var key = (string.Join(' ', changed.Order()), string.Join(' ', visibility.Where(id => !IsShown(id, values))));
                if (!judged.TryGetValue(key, out bool follows))
                {
                    var row = changed.Any(ambiguous.Contains) ? null
                        : Taken(stored with { StoredAlike = stored.StoredAlike.Except(changed).ToHashSet() }, values);
                    follows = row.HasValue;
                    if (row is { } more)
                    {
                        // Share the verified switches and visible faces, never a finish inferred from an empty body.
                        // For a row that shows the face without changing the finish, the binding reproduces the saved face.
                        foreach (var (id, parameter) in more.Switches) common.Switches.TryAdd(id, parameter);
                        foreach (var (id, body) in more.Carried)
                            if (body.Faces.Count != 0 && (common.Carried[id].Faces.Count == 0 || body.Material != null))
                                common.Carried[id] = body;
                    }
                    judged.Add(key, follows);
                }
                if (!follows) left.Add(index);
            }
            taken = common;
        }
        if (taken is not var (switches, carried)) return null;
        MeshBuilder? fill = null;
        foreach (var (id, drawn) in family.DrawingFaces)
        {
            // A parameter that shows, hides or paints the drawing is not followed.
            if (records.Associations.Any(association => association.ElementId == id)) return null;
            // Triangulation may accept a negligible polygon without drawing it. A saved fill must produce triangles in both outputs.
            fill ??= new MeshBuilder(0);
            foreach (var face in drawn)
            {
                fill.Reset(0);
                if (!AppendFace(face, fill) || fill.Indices.Count == 0) return null;
            }
            carried[id] = new(drawn, new Dictionary<long, double?>(), new("unsupported-construct", $"imported drawing {id}"), Cut: false, Drawing: true);
        }
        int[] elements = [.. listed.Select(item => item.Element.Id).Union(family.DrawingFaces.Keys)];
        // Each element stands where the file has it: the one variable is the place of them all, and nothing moves it.
        var model = new FamilyModel([new(0, true)], [], [])
        {
            Placements = [.. elements.Select(id => new FamilyPlacement(id, 0, 0, [0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
                switches.TryGetValue(id, out long shows) ? shows : null))],
        };
        return new(model, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), elements, null)
        {
            Carried = carried,
            MovedTexts = left.Count == 0 ? [] : [.. types.Types.Select((_, index) => left.Contains(index)
                ? new RvtFamilyRefusal("unsupported-construct", "what the type shows or paints on the stored shape") : null)],
        };

        // What shows and paints the elements, and their faces, for types that store alike what judged says; null where the file
        // does not give what one of those parameters does.
        (Dictionary<int, long> Switches, Dictionary<int, CarriedInstance> Carried)? Taken(RvtFamilyTypes judged,
            IReadOnlyDictionary<long, double>? values = null)
        {
            if (Switches(records, judged, family.Elements, listedIds, hidden) is not { } switches) return null;
            var carried = new Dictionary<int, CarriedInstance>();
            var invisible = values == null ? null : new HashSet<int>();
            foreach (var (element, body) in listed)
            {
                // What the saved type hides and another type can show is taken as what it shows is.
                bool savedHidden = hidden.Contains(element.Id);
                bool switched = switches.TryGetValue(element.Id, out long parameter);
                bool shown = switched ? values == null || IsShown(parameter, values) : !savedHidden;
                if (!shown) invisible?.Add(element.Id);
                bool unhidden = savedHidden && shown;
                IReadOnlyList<GeoFace>? faces = [];
                if ((!savedHidden || unhidden) && !shapes.TryGetValue(element.Id, out faces))
                    shapes.Add(element.Id, faces = WholeFaces(body) is { } whole
                        ? FamilyCombine.InRegions(whole, face => MaterialOf(document, face)) : null);
                if (faces == null || unhidden && (faces.Count == 0
                    || FromSymbol(body) && family.Elements.Any(facts => facts.ElementId == element.Id && facts.CutByOwnStep)))
                    return null;
                // No type gives it anything, so none is refused with this. Faces read without the stored points of their
                // circles are not cut finer: the cut can open them, and the shape here has to stay the one of the file.
                carried[element.Id] = new(faces, new Dictionary<long, double?>(), new("unsupported-construct", $"element {element.Id}"),
                    Cut: document.RawData.FineCircularEdges && element.RootClassName != FamilyRules.ImportClass,
                    Drawing: element.RootClassName == FamilyRules.ImportClass);
            }
            if (Finishes(records, judged, family.Elements, carried.ToDictionary(pair => pair.Key, pair => pair.Value.Faces),
                    face => MaterialOf(document, face), invisible) is not { } finishes) return null;
            foreach (var (id, parameter) in finishes) carried[id] = carried[id] with { Material = parameter };
            return (switches, carried);
        }
    }

    /// <summary>The parameter that shows and hides each element of <paramref name="listed"/>, for the parameters that the types
    /// store differently. Null where one of them is not known to do that to the shape the file stores: the file does not have
    /// the element shown or hidden as the saved type says, would not hold it whole if the type showed it, draws it only in
    /// combinations that do not take the same parameter, or draws shared parts of it that do not take it.</summary>
    internal static Dictionary<int, long>? Switches(FamilyRecords records, RvtFamilyTypes types,
        IReadOnlyList<FamilyElementFacts> facts, IReadOnlySet<int> listed, IReadOnlySet<int> hidden)
    {
        var saved = ValuesOf(types.Types[types.CurrentIndex]);
        var switches = new Dictionary<int, long>();
        var shows = records.Associations.Where(association =>
            association.ElementPropertyId == (long)BuiltInParameter.IS_VISIBLE_PARAM).ToList();
        foreach (var association in shows.Where(association => !types.StoredAlike.Contains(association.FamilyParameterId)))
        {
            // What has no facts is nothing that draws.
            if (facts.Where(fact => fact.ElementId == association.ElementId).ToList() is not [var element]) continue;
            if (!listed.Contains(element.ElementId))
            {
                if (element.CombinationMember && !DrawnAsCombined(association, shows, facts)) return null;
                continue;
            }
            if (!saved.TryGetValue(association.FamilyParameterId, out double value) || (value == 0) != hidden.Contains(element.ElementId)
                || FamilyContent.Classify(element with { HiddenBySavedType = false }) is not (FamilyContentKind.Shown, null)) return null;
            switches[element.ElementId] = association.FamilyParameterId;
        }
        // Whether Revit hides the shared parts of an instance with it is not established.
        bool apart = records.Referrers.Any(referrer => referrer.Field == FamilyRules.SuperInstanceField
            && listed.Contains(referrer.RecordId) && switches.TryGetValue(referrer.TargetId, out long whole)
            && !(switches.TryGetValue(referrer.RecordId, out long part) && part == whole));
        return apart ? null : switches;
    }

    /// <summary>Whether combinations list the element of <paramref name="member"/> and draw it, and each takes the same parameter
    /// for the same property as it does, so that what it gives the member is what it gives them.</summary>
    private static bool DrawnAsCombined(FamilyAssociation member, IReadOnlyList<FamilyAssociation> associations,
        IReadOnlyList<FamilyElementFacts> facts)
    {
        var combinations = facts.Where(fact => fact.Members?.Contains(member.ElementId) == true).ToList();
        return combinations.Count > 0
            && facts.Any(fact => fact.ElementId == member.ElementId && fact is { CombinationMember: true, MemberShownAlways: false })
            && combinations.All(combination => associations.Contains(member with { ElementId = combination.ElementId }));
    }

    /// <summary>A face that has nothing but what gives it its material: <paramref name="finish"/>, and where that is null or no
    /// material, what gives <paramref name="face"/> one without a material of its own.</summary>
    internal static GeoFace Finished(GeoFace face, int? finish) => new([0, 0, 0], [0, 0, 1])
    {
        RenderStyleId = finish, GeometryStyle = face.GeometryStyle, NestedRenderStyleId = face.NestedRenderStyleId,
    };

    /// <summary>A face of an instance whose material the host gives: <paramref name="material"/>, and where that is null or no
    /// material, none of its own, not even that of the symbol face, which holds what the saved type gives.</summary>
    internal static GeoFace Given(GeoFace face, int? material) => new([0, 0, 0], [0, 0, 1])
    {
        RenderStyleId = material, GeometryStyle = face.GeometryStyle,
    };

    /// <summary>The parameter that gives each element of <paramref name="drawn"/> its material, for the parameters that the types
    /// store differently. Null where one of them is not known to be what gives all the faces of an element their material: the
    /// element is neither drawn nor a member of combinations that take the same parameter, the family has paint, the faces of the
    /// saved type do not have the material the parameter gives it, or they would have different ones without it. When
    /// judging one catalogue row, <paramref name="invisible"/> lists elements it does not show and need not paint.</summary>
    internal static Dictionary<int, long>? Finishes(FamilyRecords records, RvtFamilyTypes types,
        IReadOnlyList<FamilyElementFacts> facts, IReadOnlyDictionary<int, IReadOnlyList<GeoFace>> drawn,
        Func<GeoFace, int> materialOf, IReadOnlySet<int>? invisible = null)
    {
        var saved = ValuesOf(types.Types[types.CurrentIndex]);
        var finishes = new Dictionary<int, long>();
        var materials = records.Associations.Where(association =>
            association.ElementPropertyId == (long)BuiltInParameter.MATERIAL_ID_PARAM).ToList();
        foreach (var association in materials.Where(association => !types.StoredAlike.Contains(association.FamilyParameterId)))
        {
            if (invisible?.Contains(association.ElementId) == true) continue;
            // Which faces the paint is on is not read here: paint on a part of a combination is in the record of the part.
            if (records.HasPaint) return null;
            if (!drawn.TryGetValue(association.ElementId, out var faces))
            {
                // The combinations that list the element draw it, each with a material of its own, checked as any other.
                if (!DrawnAsCombined(association, materials, facts)) return null;
                continue;
            }
            if (!saved.TryGetValue(association.FamilyParameterId, out double value)
                || faces.Any(face => materialOf(face) != materialOf(Finished(face, (int)value)))
                || faces.Select(face => materialOf(Finished(face, null))).Distinct().Count() > 1) return null;
            finishes[association.ElementId] = association.FamilyParameterId;
        }
        return finishes;
    }

    /// <summary>The first plane held as saved (<see cref="FamilyHeldPlane"/>) one of whose inputs the numbers of the types do not
    /// tell apart, as the refusal of the family; or null.</summary>
    internal static RvtFamilyRefusal? UntoldHeldPlane(FamilyModel model, RvtFamilyTypes types)
    {
        var numbers = types.Types.Select(ValuesOf).ToList();
        return model.HeldPlanes.FirstOrDefault(plane => plane.Inputs.Any(input =>
                !FamilyNested.TellsApart(types, numbers, input) && !FamilyNested.GivesText(types, input)))
            is { } held ? new("unsupported-construct", held.Detail) : null;
    }

    /// <summary>For each type of <paramref name="types"/>, the refusal of the type that gives a text input of a plane held as
    /// saved (<see cref="FamilyHeldPlane"/>) another text than the saved type does; null for a type that gives each the same.
    /// The numbers are compared by <see cref="FamilyPreparation.MovedPlane"/>. Only the inputs that every type gives a text are
    /// compared here; the others are told apart or refuse the family (<see cref="UntoldHeldPlane"/>).</summary>
    internal static IReadOnlyList<RvtFamilyRefusal?> MovedTexts(FamilyModel model, RvtFamilyTypes types, FamilyRecords records, bool hostTexts)
    {
        var saved = types.Types[types.CurrentIndex];
        // The texts a loaded family is given are told apart again once the held planes that stay are known (hostTexts).
        var texts = model.HeldPlanes.Select(plane => (Plane: plane, Inputs: plane.Inputs
                .Where(input => FamilyNested.GivesText(types, input) && records.HostTexts.ContainsKey(input) == hostTexts).ToList()))
            .Where(held => held.Inputs.Count > 0).ToList();
        return [.. types.Types.Select(type => texts.FirstOrDefault(held => held.Inputs.Any(input =>
                FamilyNested.TextOf(type, input) != FamilyNested.TextOf(saved, input))) is { Plane: { } moved }
            ? new RvtFamilyRefusal("unsupported-construct", moved.Detail) : null)];
    }

    /// <summary>The model of a family, once its saved state is reproduced, or why it has none. <paramref name="materialOf"/> is
    /// the material of a face in the file.</summary>
    internal static FamilyPreparation Modelled(RevitFileInfo info, Func<GeoFace, int> materialOf, FamilyData family, RvtFamilyTypes types,
        bool loaded = false)
    {
        static FamilyPreparation No(string code, string detail) => new(null, null, [], new(code, detail));
        var (listed, hidden, gaps) = FamilyElements(info, family);
        // A shape that is incomplete in the saved type cannot be computed complete in another.
        if (gaps.Length > 0) return No("unsupported-construct", "incomplete: " + string.Join(", ", gaps));
        if (family.Records is not { } records) return No("unrecognized-reference", "the records of the family");
        var (model, refusal) = FamilyModelBuilder.Build(records with { AssumedMeasured = family.AssumedMeasured, IsLoadedFamily = loaded });
        if (model == null) return No(refusal!.Code, refusal.Detail);
        // The formulas of loaded profile families that are calculated for each type replace the hold of those profiles as saved.
        var profile = FamilyProfileValues.Of(model, types);
        model = profile.Release(model);
        // A missing input cannot move a plane that stays at the instance origin, which the relations of a loaded family that is
        // not computed (its geometry has gaps, say) can show.
        model = FamilyHeldPlaces.WithoutFixedOrigins(model, family, types,
            data => FamilyNested.Prepare(data, info, materialOf).Shape ?? FamilyNested.PrepareRelations(data));
        if (UntoldHeldPlane(model, types) is { } untold) return No(untold.Code, untold.Detail);
        // A material a type gives a parameter that takes faces of a form is not read: which faces get it is not.
        RvtFamilyRefusal? FaceMaterial(IReadOnlyDictionary<long, double> values) =>
            model.FaceMaterialParameters.Any(parameter => !values.TryGetValue(parameter, out double material) || material != -1)
                ? new("unsupported-construct", "material of the faces of a form") : null;

        // The forms of the model are those the saved type lists, and its values show and hide them as the file does. The members
        // of a combination are not listed: the combination is.
        var saved = ValuesOf(types.Types[types.CurrentIndex]);
        if (FaceMaterial(saved) is { } unsupported) return No(unsupported.Code, unsupported.Detail);
        // Whether a void cuts in the saved type is told by the number it gives the parameter that decides it.
        if (model.VoidCutParameters.Values.FirstOrDefault(parameter => !saved.ContainsKey(parameter)) is var absent && absent != 0)
            return No("underdetermined", absent.ToString(CultureInfo.InvariantCulture));
        foreach (var (id, length) in profile.Values[types.CurrentIndex]) saved[id] = length;
        foreach (var (id, number) in TextNumbers(records, types.Types[types.CurrentIndex])) saved[id] = number;
        var joined = CombinationOf(model);
        // A void shows nothing of its own: the visibility of the saved type is that of the solids of its combination.
        var cutters = model.Combinations.SelectMany(combination => combination.Voids).ToHashSet();
        // An instance that cuts a form out is no listed element: the stored form holds what it does (FamilyCutForms).
        var cutting = model.CutForms.Values.SelectMany(ids => ids).ToHashSet();
        bool Differs(int id, long? visibility) => IsShown(visibility, saved) == hidden.Contains(joined.GetValueOrDefault(id, id));
        if (!listed.Select(item => item.Element.Id).Order()
                .SequenceEqual(model.Extrusions.Select(e => e.ElementId).Concat(model.Revolutions.Select(r => r.ElementId))
                    .Concat(model.Sweeps.Select(s => s.ElementId)).Concat(model.Stored.Keys)
                    .Where(id => !joined.ContainsKey(id)).Concat(model.Combinations.Select(combination => combination.ElementId))
                    .Concat(model.Placements.Select(placement => placement.ElementId).Where(id => !cutting.Contains(id))).Order())
            || model.Extrusions.Any(extrusion => !cutters.Contains(extrusion.ElementId) && Differs(extrusion.ElementId, extrusion.VisibilityParameterId))
            || model.Revolutions.Any(revolution => !cutters.Contains(revolution.ElementId) && Differs(revolution.ElementId, revolution.VisibilityParameterId))
            || model.Sweeps.Any(sweep => !cutters.Contains(sweep.ElementId) && Differs(sweep.ElementId, sweep.VisibilityParameterId))
            // A form kept as stored is followed only while it is shown, so the saved type has to show it.
            || model.Stored.Any(form => !IsShown(form.Value.VisibilityParameterId, saved)
                || !cutters.Contains(form.Key) && Differs(form.Key, form.Value.VisibilityParameterId)
                || form.Value.Parameters.Any(parameter => !saved.ContainsKey(parameter)))
            || model.Placements.Any(placement => !cutting.Contains(placement.ElementId) && Differs(placement.ElementId, placement.VisibilityParameterId)))
            return No("saved-state-mismatch", "the forms of the saved type");

        var storedFaces = StoredFaces(info, listed, model);
        // A member that no type moves is the faces the file stores for it, looking out of the shape.
        if (model.Frozen.Count > 0)
        {
            var frozen = new Dictionary<int, IReadOnlyList<GeoFace>>();
            foreach (int form in model.Frozen.Keys)
            {
                if (!storedFaces.TryGetValue(form, out var held) || FamilyCombine.Outward(held) is not { } outward)
                    return No("saved-state-mismatch", $"element {form}");
                frozen[form] = outward;
            }
            model = model with { Frozen = frozen };
        }
        // The arcs of the path of a sweep are cut as the file cuts them, which its faces say.
        var (cut, matched, mismatch) = FamilySavedState.Reproduce(model, saved, MaterialIn(saved), storedFaces,
            face => materialOf(Finished(face, null)), loaded: loaded);
        if (cut == null) return No(mismatch!.Code, mismatch.Detail);
        model = cut;
        if (FamilyCutForms.Styles(model, storedFaces, matched!, saved, face => materialOf(Finished(face, null))) is { } unstyled) return No(unstyled.Code, unstyled.Detail);
        // Join takes every cut face's material from a solid, so the cut is the shape the file stores only where the materials it
        // gives its faces at the saved size are those the file stores: paint on a solid goes to the cut, paint on the cut itself does not.
        if (records.HasPaint)
            foreach (var combination in model.Combinations.Where(item => item.Voids.Count > 0))
                if (!CutKeepsItsMaterials(model, combination, saved, matched!, storedFaces, materialOf))
                    return No("saved-state-mismatch", $"element {combination.ElementId}");
        if (model.Combinations.Any(combination => combination.Paint.Count > 0))
        {
            if (WithToldPaint(model, saved, matched!, storedFaces, materialOf) is not { } told)
                return No(FamilySplitPaint.Unknown.Code, FamilySplitPaint.Unknown.Detail);
            model = told;
        }
        IReadOnlyList<RvtFamilyRefusal?> texts = model.HeldPlanes.Count == 0 ? [] : MovedTexts(model, types, records, hostTexts: false);
        if (model.FaceMaterialParameters.Count > 0)
            texts = [.. types.Types.Select((type, index) => texts.ElementAtOrDefault(index) ?? FaceMaterial(ValuesOf(type)))];
        var preparation = new FamilyPreparation(model, matched!, listed.Select(item => item.Element.Id).ToArray(), null)
        {
            SavedValues = saved,
            // A type whose profile formulas are refused is refused as one whose text moves a held plane is: by C#, not by a page.
            MovedTexts = model.ProfileFormulas.Count == 0 ? texts
                : [.. profile.Refusals.Select((refusal, index) => texts.ElementAtOrDefault(index) ?? refusal)],
            ComputedValues = records.HostTexts.Count == 0 ? model.ProfileFormulas.Count == 0 ? [] : profile.Values
                : [.. types.Types.Select((type, index) => (IReadOnlyDictionary<long, double>)
                    (model.ProfileFormulas.Count == 0 ? new Dictionary<long, double>() : new Dictionary<long, double>(profile.Values[index]))
                        .Concat(TextNumbers(records, type)).ToDictionary(pair => pair.Key, pair => pair.Value))],
        };
        if (model.Placements.Count > 0 || model.HeldPlanes.Count > 0)
            preparation = PrepareInstances(info, materialOf, family, types, preparation, storedFaces);
        return preparation.Model is { Measured.Count: > 0 }
            ? WithMeasurementBaseline(preparation, ValuesIn(preparation, types, types.CurrentIndex)) : preparation;
    }

    internal static FamilyPreparation WithMeasurementBaseline(FamilyPreparation prepared, IReadOnlyDictionary<long, double> saved)
    {
        var model = prepared.Model!;
        return prepared with
        {
            MeasurementBaseline = (saved, new(() => ShownModel(model, saved).Shown is { } shown
                ? FamilySolver.Solve(shown, saved, keepStored: true, holdsOf: model).Positions : null)),
        };
    }

    /// <summary>The family with each instance placed in it: computed from its loaded family, or taken as the file stores it where
    /// that family is not computed; or why one of the instances is neither.</summary>
    private static FamilyPreparation PrepareInstances(RevitFileInfo info, Func<GeoFace, int> materialOf, FamilyData family, RvtFamilyTypes types,
        FamilyPreparation prepared, IReadOnlyDictionary<int, IReadOnlyList<GeoFace>> storedFaces)
    {
        static FamilyPreparation No(RvtFamilyRefusal refusal) => new(null, null, [], refusal);
        if (family.NestedError is { } why) return No(new("unsupported-construct", why));
        var model = prepared.Model!;
        var records = family.Records!;
        var saved = ValuesOf(types.Types[types.CurrentIndex]);
        foreach (var (id, number) in TextNumbers(records, types.Types[types.CurrentIndex])) saved[id] = number;
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var shapes = new Dictionary<long, (NestedShape? Shape, RvtFamilyRefusal? Refusal)>();
        var computed = new Dictionary<int, NestedPlacementState>();
        var carried = new Dictionary<int, CarriedInstance>();
        // The loaded families that are read for instances that are not computed from them.
        var unmatched = new Dictionary<int, NestedShape>();
        var cutting = model.CutForms.Values.SelectMany(ids => ids).ToHashSet();
        foreach (var placement in model.Placements)
        {
            // An imported drawing or a free form is the same in every type that shows it; so is a model text, whose words no parameter gives.
            bool text = records.Texts.Any(item => item.Id == placement.ElementId);
            if (text || records.Imports?.Contains(placement.ElementId) == true)
            {
                string kind = text ? "model text" : records.FreeForms.Contains(placement.ElementId) ? "free form" : "imported drawing";
                var drawing = new RvtFamilyRefusal("unsupported-construct", $"{kind} {placement.ElementId}");
                if (!storedFaces.TryGetValue(placement.ElementId, out var whole) || FamilyCombine.InRegions(whole, materialOf) is not { } drawn) return No(drawing);
                // A free form is cut finer as any other form of the family is.
                carried[placement.ElementId] = new(drawn, new Dictionary<long, double?>(), drawing,
                    Cut: info.FineCircularEdges && records.FreeForms.Contains(placement.ElementId),
                    Drawing: !records.FreeForms.Contains(placement.ElementId));
                continue;
            }
            var families = records.Symbols!.Where(symbol => symbol.Id == placement.SymbolId || symbol.Id == placement.MasterSymbolId)
                .Select(symbol => symbol.FamilyId).Distinct().ToList();
            if (families.Count != 1) return No(new("unrecognized-reference", $"the family of instance {placement.ElementId}"));
            long familyId = families[0];
            if (family.Nested?.SingleOrDefault(candidate => candidate.Link.HostFamilyId == familyId) is not { } data)
                return No(new("unrecognized-reference", $"the document of family {familyId}"));
            if (!shapes.TryGetValue(familyId, out var shape)) shapes[familyId] = shape = FamilyNested.Prepare(data, info, materialOf);
            // An instance that cuts a form out stores no faces of its own: what it does is the cut of that form.
            bool cuts = cutting.Contains(placement.ElementId);
            if (cuts || shape.Shape is { IsCutter: true })
            {
                // A cut form is read with cutters whose shape is prepared as a cutter's, or it is not read at all.
                if (shape.Shape == null)
                    return No(new("unsupported-construct", $"cutter {placement.ElementId}: {shape.Refusal!.Code} {shape.Refusal.Detail}"));
                if (!cuts || !shape.Shape.IsCutter)
                    return No(new("unsupported-construct", $"instance {placement.ElementId} {(cuts ? "cuts with a family that does not" : "cuts a form that is not read")}"));
                computed[placement.ElementId] = new NestedPlacementState(shape.Shape, new Dictionary<(int, FamilyFaceKey), GeoFace>())
                    { Given = FamilyNested.GivenByHost(shape.Shape, placement, records) };
                continue;
            }
            var held = storedFaces.GetValueOrDefault(placement.ElementId);
            // Its profile is turned before it is compared with what the host stores.
            var standing = shape.Shape == null ? placement : FamilyNested.Turned(shape.Shape, placement, records);
            if (standing != placement)
            {
                model = model with { Placements = [.. model.Placements.Select(item => item == placement ? standing : item)] };
                prepared = prepared with { Model = model };
            }
            var (state, refusal) = shape.Shape == null ? (null, shape.Refusal)
                : Computed(shape.Shape, standing, records, saved, positions, held, materialOf,
                    model.HeldPlanes.All(plane => plane.ElementId != placement.ElementId));
            if (state == null && shape.Shape != null) unmatched[placement.ElementId] = shape.Shape;
            if (state != null)
            {
                computed[placement.ElementId] = FamilyNested.WithStyleOfCategory(state, data.Data.Records!, info.GraphicsStyles) with
                {
                    Variants = Variants(placement, records, types, family, familyId,
                        CutOrJoined(family, placement.ElementId) ? null : state.Shape, info, materialOf),
                };
                if (model.HeldPlanes.Any(plane => plane.ElementId == placement.ElementId))
                {
                    model = FamilyNested.WithoutInputs(model, placement.ElementId, FamilyNested.MaterialsOf(data, info, standing, records).OnlyMaterial);
                    prepared = prepared with { Model = model };
                }
            }
            // What a revolution cap or a labelled angle turns is the shape the file stores, turned (see Stand). What stands along a leg
            // is placed by planes the loaded family calculates, which are not proven to turn with it: it is not carried.
            else if (held != null && placement.Leg == null
                         && FamilyNested.MaterialsOf(data, info, standing, records) is var materials
                         && FamilyNested.Carry(standing, records, types, held, refusal!, CutOrJoined(family, placement.ElementId), materials, materialOf)
                         is { } kept)
            {
                carried[placement.ElementId] = kept;
                // What only gives the faces a material does not move the planes of the instance that the host holds.
                model = FamilyNested.WithoutInputs(model, placement.ElementId, materials.OnlyMaterial);
                prepared = prepared with { Model = model };
            }
            // A type that hides an instance draws nothing of it, so one the saved type hides refuses only the types that show it:
            // it is kept without faces, for the number that hides it, which they do not give it.
            else if (placement.VisibilityParameterId is long shows && !IsShown(shows, saved))
                carried[placement.ElementId] = new([],
                    new Dictionary<long, double?> { [shows] = saved.TryGetValue(shows, out double hides) ? hides : null }, refusal!);
            else return No(refusal!);
        }
        // An instance no type shows is neither computed nor carried: its loaded family is read only for the planes of it that are held.
        foreach (var held in model.HeldPlanes.Where(plane => plane.Offsets.Count > 0 && model.Placements.All(item => item.ElementId != plane.ElementId)))
            if (FamilyHeldPlaces.UnshownDocument(family, records, held.ElementId) is { } hiddenData
                && (FamilyNested.Prepare(hiddenData, info, materialOf).Shape ?? FamilyNested.PreparePlanes(hiddenData)) is { } hiddenShape)
                unmatched[held.ElementId] = hiddenShape;
        prepared = prepared with { Nested = computed, Carried = carried };
        // A form cut by instances is stored cut: the cut they make must be the stored one.
        if (FamilyCutForms.CheckSaved(prepared, records, saved, storedFaces) is { } wrong) return No(wrong);
        // What the loaded families place of the planes held as saved is calculated for each type.
        return FamilyHeldPlaces.Calculate(prepared, family, types, unmatched, materialOf);
    }

    /// <summary>Whether the file may store an instance cut or joined by other forms of its host: its element is no one the file lists
    /// alone, or it records a cut of its own, which the host's own voids cannot be told from (a loaded family's own voids cut it too).
    /// An element the facts do not name once is taken so.</summary>
    internal static bool CutOrJoined(FamilyData family, int element) =>
        family.Elements.Where(facts => facts.ElementId == element).ToList() is not [var only]
        || only.CombinationMember || only.CutByOwnStep;

    /// <summary>What a parameter choosing the type of an instance gives it in some type, instead of what its loaded family is, by
    /// the symbol chosen: imported drawings, which are what their document stores and need no proof against the file, or the plain
    /// forms of another loaded family that takes the place of <paramref name="shape"/> (<see cref="FamilyNested.Swapped"/>). A symbol
    /// of any other family is left out, and the type that chooses it is refused where the numbers of the instance are taken.</summary>
    private static Dictionary<int, NestedPlacementState> Variants(FamilyPlacement placement, FamilyRecords records, RvtFamilyTypes types,
        FamilyData family, long familyId, NestedShape? shape, RevitFileInfo info, Func<GeoFace, int> materialOf)
    {
        var variants = new Dictionary<int, NestedPlacementState>();
        foreach (var association in FamilyNested.TypeSelectors(placement, records))
            foreach (var type in types.Types)
                if (type.Parameters.FirstOrDefault(item => item.Id == association.FamilyParameterId)?.Value is int symbolId
                    && !variants.ContainsKey(symbolId) && records.Symbols!.FirstOrDefault(item => item.Id == symbolId) is { } symbol
                    && symbol.FamilyId != familyId
                    && (family.Nested ?? []).Where(item => item.Link.HostFamilyId == symbol.FamilyId).ToList() is [var data]
                    && FamilyNested.Prepare(data, info, materialOf).Shape is { } other)
                {
                    if (other.Imports.Count > 0)
                        variants[symbolId] = new NestedPlacementState(other, other.Imports.SelectMany(import => other.Stored[import]
                            .Select((face, index) => (Key: (import, FamilyNested.ImportKey(index)), Face: face)))
                            .ToDictionary(item => item.Key, item => item.Face));
                    else if (shape != null
                        && (family.Nested ?? []).Where(item => item.Link.HostFamilyId == familyId).ToList() is [var saved]
                        && FamilyNested.Swapped(other, shape, saved, data, symbol, placement, records, info.GraphicsStyles) is { } swapped)
                    {
                        var standing = placement with { SymbolId = symbolId, MasterSymbolId = symbolId };
                        variants[symbolId] = FamilyNested.WithStyleOfCategory(new(swapped, swapped.Matched
                                .GroupBy(face => (face.ElementId, face.Key)).ToDictionary(group => group.Key, group => group.First().Face))
                            { Given = FamilyNested.GivenByHost(swapped, standing, records) }, data.Data.Records!, info.GraphicsStyles);
                    }
                }
        return variants;
    }

    /// <summary>The faces an instance of a loaded family draws, each with its style: the faces the family builds, cut by the
    /// combinations it joins, and the instances inside it drawn the same way and placed where they stand. Null where a face has no
    /// stored face to take its style from, or a join gives no closed shape.</summary>
    private static List<GeoFace>? DrawnInstance(NestedPlacementState instance, NestedSolution placed, FamilyPlacement placement,
        Func<GeoFace, int> materialOf, int facetsPerTurn)
    {
        var nestedFaces = new List<GeoFace>();
        var drawn = new List<(int ElementId, GeoFace Face)>();
        var cutters = placed.Shown.Combinations.SelectMany(combination => combination.Voids).ToHashSet();
        // The forms the instances inside it cut are drawn whole first, and cut below.
        var cutForms = instance.Shape.Inner?.Prepared.Model!.CutForms;
        var plates = new Dictionary<int, List<GeoFace>>();
        foreach (var (elementId, key, face) in FamilyNested.Faces(placed, placement, facetsPerTurn))
        {
            // The faces of the instances inside are drawn as those instances are, below.
            if (elementId < 0) continue;
            // A void has no style: it only cuts.
            if (cutters.Contains(elementId))
            {
                drawn.Add((elementId, face));
                continue;
            }
            if (!instance.Stored.TryGetValue((elementId, key), out var held)) return null;
            // The style of a face of the instance is that of the stored face it is computed for, unless a parameter of
            // the loaded family gives its material.
            long? chosenBy = instance.FinishOf(elementId, key);
            face.RenderStyleId = chosenBy is long parameter ? (int)placed.Values[parameter] : held.RenderStyleId;
            face.GeometryStyle = held.GeometryStyle;
            face.NestedRenderStyleId = chosenBy == null ? held.NestedRenderStyleId : null;
            nestedFaces.Add(face);
            drawn.Add((elementId, face));
            if (cutForms?.ContainsKey(elementId) == true)
            {
                if (!plates.TryGetValue(elementId, out var plate)) plates[elementId] = plate = [];
                plate.Add(face);
            }
        }
        foreach (var (form, plate) in plates)
        {
            // shortcut: a form cut by instances in a family that also joins forms is not drawn; upgrade when one is met.
            if (FamilyNested.Joining(placed).Any()) return null;
            var inside = instance.Shape.Inner!;
            if (FamilyCutForms.VoidsOf(inside.Prepared, inside.Records, form, placed.Values, placed.Positions, facetsPerTurn).Voids is not { } voids
                || FamilyCombine.Join([plate], [.. voids.Select(cutter => (IReadOnlyList<GeoFace>)[.. cutter.Faces.Select(face =>
                    FamilyNested.Place(placement.Basis, placed.Origin, face.Normal, face.OuterVertices!, face.InnerVertices))])],
                    materialOf) is not { Count: > 0 } cut)
                return null;
            nestedFaces.RemoveAll(face => plate.Contains(face));
            nestedFaces.AddRange(cut);
        }
        if (FamilyNested.Joining(placed).ToList() is { Count: > 0 } joining)
        {
            if (FamilyNested.Joined(placed, drawn, materialOf) is not { } cutFaces) return null;
            // What the combinations do not hold is drawn as it is.
            var held = joining.SelectMany(combination => combination.Members).ToHashSet();
            nestedFaces = [.. cutFaces, .. drawn.Where(face => !held.Contains(face.ElementId) && !cutters.Contains(face.ElementId))
                .Select(face => face.Face)];
        }
        foreach (var (_, own, within) in placed.Inner)
        {
            var outer = instance.Shape.Inner!.Prepared.Nested![own.ElementId];
            var state = outer.Variants.Values.FirstOrDefault(variant => variant.Shape == within.Shape) ?? outer;
            if (DrawnInstance(state, within, own, materialOf, facetsPerTurn) is not { } inside) return null;
            foreach (var face in inside)
            {
                var moved = FamilyNested.Place(placement.Basis, placed.Origin, face.Normal, face.OuterVertices!, face.InnerVertices);
                moved.RenderStyleId = face.RenderStyleId;
                moved.GeometryStyle = face.GeometryStyle;
                moved.NestedRenderStyleId = face.NestedRenderStyleId;
                nestedFaces.Add(moved);
            }
        }
        foreach (var (inner, carried, finish) in instance.Shape.Kept)
        {
            if (!IsShown(inner, placed.Values)) continue;
            int chosen = 0;
            if (finish is long parameter)
            {
                if (!placed.Values.TryGetValue(parameter, out double given)) return null;
                chosen = (int)given;
            }
            var stored = instance.Shape.Inner!.Prepared.Model!.Variables;
            double[] by = [.. inner.Origin.Select(variable => placed.Positions[variable] - stored[variable].Stored)];
            double[] Shift(double[] point) => [point[0] + by[0], point[1] + by[1], point[2] + by[2]];
            foreach (var face in KeptFaces(carried, facetsPerTurn > 0))
            {
                var moved = FamilyNested.Place(placement.Basis, placed.Origin, face.Normal, [.. face.OuterVertices!.Select(Shift)],
                    face.InnerVertices?.Select(ring => ring.Select(Shift).ToList()).ToList());
                moved.RenderStyleId = finish == null ? face.RenderStyleId : chosen;
                moved.GeometryStyle = face.GeometryStyle;
                moved.NestedRenderStyleId = face.NestedRenderStyleId;
                nestedFaces.Add(moved);
            }
        }
        return nestedFaces;
    }

    /// <summary>An instance computed from its loaded family, once the instance at the saved type is the faces the file stores for
    /// it (<paramref name="held"/>): each face the loaded family gives, placed, is one of those and no stored face is left. The
    /// stored face that each face of the loaded family is gives the style of that face in every type. <paramref name="holdsNothing"/>:
    /// no plane of the host is held by the instance.</summary>
    private static (NestedPlacementState? State, RvtFamilyRefusal? Refusal) Computed(NestedShape shape, FamilyPlacement placement,
        FamilyRecords records, IReadOnlyDictionary<long, double> saved, IReadOnlyList<double> positions, IReadOnlyList<GeoFace>? held,
        Func<GeoFace, int> materialOf, bool holdsNothing)
    {
        var (solution, refusal) = FamilyNested.Solve(shape, placement, records, saved, positions);
        if (solution == null) return (null, refusal);
        var given = FamilyNested.GivenByHost(shape, placement, records);
        // The faces the file stores for an instance the saved type hides are not those it draws: its faces are the document's of
        // its loaded family, which a face of its symbol (placed by the file) must be one of. A plane of the host held by the
        // instance is placed by those stored faces, so such an instance is not taken so.
        (NestedPlacementState?, RvtFamilyRefusal?) Mismatch() =>
            shape.Inner == null && holdsNothing && !IsShown(placement, saved)
            && FromDocument(shape, solution, placement, records, given, materialOf) is { } fromDocument
                ? (new NestedPlacementState(shape, fromDocument) { Given = given }, null)
                : (null, new("saved-state-mismatch", $"element {placement.ElementId}"));
        if (shape.Inner != null) return ComputedInner(shape, solution, placement, given, held, materialOf) is { } whole
            ? (whole, null) : Mismatch();
        if (held == null) return Mismatch();
        // A shared key has one stored material and, when the host can clear it, one graphics-style fallback.
        bool SameFinish(int element, FamilyFaceKey key, GeoFace first, GeoFace next) =>
            materialOf(first) == materialOf(next)
            && (shape.FinishOf(element, key) is not long parameter || !given.Contains(parameter)
                || materialOf(Given(first, null)) == materialOf(Given(next, null)));
        // The faces the loaded family builds are one for one those the host holds; else, when the loaded family is solved as it is
        // saved, those its document stores are; else those the host holds lie on the surfaces of a round one.
        var built = FamilyNested.Faces(solution, placement);
        var matchesSurface = FamilyNested.SurfaceCheck(solution, placement, built);
        // A void only cuts: it is no face of the instance.
        var voids = solution.Shown.Combinations.SelectMany(combination => combination.Voids).ToHashSet();
        Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace> stored;
        if (FamilyNested.Joining(solution).ToList() is { Count: > 0 } joining)
        {
            // A form beside the combinations is stored as it is built, one face for one. What is left is the combinations, stored cut
            // as one shape and in the one style every solid face of them takes.
            var members = joining.SelectMany(combination => combination.Members).ToHashSet();
            var beside = built.Where(face => !members.Contains(face.ElementId)).ToList();
            var rest = new List<GeoFace>();
            if (BuiltFaces(beside, held, SameFinish, matchesSurface, rest) is not { } own
                || FamilyNested.Joined(solution, [.. built.Select(face => (face.ElementId, face.Face))], _ => 0) is not { } cut
                || rest.Count == 0 || !FamilySavedState.SameCut(cut, rest, refaceted: true) || !CornersOnDrawnCut(solution, placement, rest)
                || rest.Select(face => (materialOf(face), face.GeometryStyle, face.NestedRenderStyleId)).Distinct().Count() != 1)
                return Mismatch();
            stored = own;
            foreach (var group in built.Where(face => members.Contains(face.ElementId) && !voids.Contains(face.ElementId))
                         .GroupBy(face => (face.ElementId, face.Key)))
                stored[group.Key] = rest[0];
        }
        else if ((BuiltFaces([.. built.Where(face => !voids.Contains(face.ElementId))], held, SameFinish, matchesSurface)
                ?? (voids.Count > 0 ? null : FamilyNested.SavedFaces(solution, placement, held, SameFinish, matchesSurface))
                ?? (voids.Count > 0 ? null : FamilyNested.RevolvedFaces(solution, placement, held, SameFinish, matchesSurface))) is { } found)
            stored = found;
        else return Mismatch();
        // A face that takes its material from a parameter is drawn in the one the saved type gives it.
        var state = new NestedPlacementState(shape, stored) { Given = given };
        foreach (var ((element, key), face) in stored)
            if (state.FinishOf(element, key) is long parameter
                && materialOf(face) != materialOf(Given(face, (int)solution.Values[parameter])))
                return Mismatch();
        return (state, null);
    }

    /// <summary>A loaded family that holds instances only: what the host stores for it at the saved type is the cut of the
    /// instances it shows, which it draws as one shape (<see cref="DrawnInstance"/>). The shape drawn is the shape stored,
    /// plane by plane with the materials, and its corners are on the cut at the fine facets. Null where it is not; the host then
    /// holds no face to name the style of any face of the loaded family.</summary>
    private static NestedPlacementState? ComputedInner(NestedShape shape, NestedSolution solution, FamilyPlacement placement,
        IReadOnlySet<long> given, IReadOnlyList<GeoFace>? held, Func<GeoFace, int> materialOf)
    {
        if (held == null || held.Count == 0) return null;
        var own = new NestedPlacementState(shape, new Dictionary<(int, FamilyFaceKey), GeoFace>(shape.Inner!.Prepared.Faces ?? new Dictionary<(int, FamilyFaceKey), GeoFace>())) { Given = given };
        if (DrawnInstance(own, solution, placement, materialOf, 0) is not { Count: > 0 } drawn
            || !FamilySavedState.SameCut(drawn, held, materialOf)
            || DrawnInstance(own, solution, placement, materialOf, SmoothFacets) is not { } smooth
            || FamilySavedState.Farthest(smooth, held) > FamilySavedState.CornerSlack
            || FamilySavedState.FarthestBeyond(smooth, held) > FamilySavedState.CornerSlack)
            return null;
        return own;
    }

    /// <summary>The stored face each face of an instance that the saved type hides is, taken from the document of its loaded family:
    /// the faces it builds must be those the document stores for its forms, once for each patch, and every plane of the shape the
    /// file stores for its symbol must hold a face it builds. Null where they are not.</summary>
    private static Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>? FromDocument(NestedShape shape, NestedSolution solution,
        FamilyPlacement placement, FamilyRecords records, IReadOnlySet<long> given, Func<GeoFace, int> materialOf)
    {
        if (shape.Inner != null || shape.IsCutter || shape.Matched.Count == 0
            || solution.Shown.Revolutions.Any(turn => shape.Model.Revolutions.Single(form => form.ElementId == turn.ElementId) is var kept
                && (turn.StartAngle != kept.StartAngle || turn.EndAngle != kept.EndAngle))
            || !solution.Positions.Zip(shape.Model.Variables).All(pair => Math.Abs(pair.First - pair.Second.Stored) <= FamilyNested.SavedTolerance))
            return null;
        var stored = new Dictionary<(int, FamilyFaceKey), GeoFace>();
        foreach (var (element, key, patch) in shape.Matched) stored.TryAdd((element, key), patch);
        // A void only cuts: it is no face of the instance. The solids of a combination are cut as one shape in the one style every
        // face of them takes (see Computed), which the document stores for those of them that it holds a face of.
        var voids = solution.Shown.Combinations.SelectMany(combination => combination.Voids).ToHashSet();
        var solids = FamilyNested.Joining(solution).SelectMany(combination => combination.Members.Except(combination.Voids)).ToHashSet();
        var styles = stored.Where(pair => solids.Contains(pair.Key.Item1)).Select(pair => pair.Value)
            .GroupBy(face => (materialOf(face), face.GeometryStyle, face.NestedRenderStyleId)).ToList();
        if (solids.Count > 0 && styles.Count != 1) return null;
        var built = FamilyNested.Faces(solution, placement).Where(face => !voids.Contains(face.ElementId)).ToList();
        var result = new Dictionary<(int, FamilyFaceKey), GeoFace>();
        foreach (var (element, key, _) in built)
        {
            if (stored.TryGetValue((element, key), out var patch)) result[(element, key)] = patch;
            else if (solids.Contains(element)) result[(element, key)] = styles[0].First();
            else return null;
            if (shape.FinishOf(element, key) is long parameter && given.Contains(parameter)) return null;
        }
        // The planes of the symbol are in the frame of the loaded family.
        var local = FamilyNested.Faces(solution with { Origin = [0, 0, 0] },
            new FamilyPlacement(placement.ElementId, 0, 0, [], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], null));
        var symbol = records.Symbols!.Single(item => item.Id == placement.SymbolId);
        bool Lies(FamilyLocalPlane plane, GeoFace face) => face.OuterVertices!.All(point => Math.Abs(Enumerable.Range(0, 3)
                .Sum(i => plane.Normal[i] * (point[i] - plane.Origin[i]))) <= FamilyNested.SavedTolerance)
            && Math.Abs(Math.Abs(Enumerable.Range(0, 3).Sum(i => plane.Normal[i] * face.Normal[i])) - 1) <= FamilyNested.SavedTolerance;
        return symbol.Faces.Values.All(plane => local.Any(face => Lies(plane, face.Face))) ? result : null;
    }

    // The planes of the cut at the facets of the file do not tell a curved face that another form shapes from one it does not: a
    // chamfer lost between 24 chords leaves the corners of the file on the cut. The corners of the file are on the curves, so they
    // are on the cut at the facets it is drawn with; and the cut has nothing that the file does not.
    private static bool CornersOnDrawnCut(NestedSolution solution, FamilyPlacement placement, IReadOnlyList<GeoFace> stored)
    {
        var identities = new List<FamilyFaceKey>();
        var faces = FamilyNested.Faces(solution, placement, SmoothFacets, identities);
        return FamilyNested.Joined(solution, [.. faces.Select(face => (face.ElementId, face.Face))], _ => 0)
                is { } cut
            && FamilySavedState.Farthest(cut, stored, seams: true,
                new FamilyFormSeam(faces.Zip(identities, (face, identity) => (face.ElementId, identity, face.Face)))) <= FamilySavedState.CornerSlack
            && FamilySavedState.FarthestBeyond(cut, stored) <= FamilySavedState.CornerSlack;
    }

    /// <summary>The face of <paramref name="held"/> that each face the loaded family builds is, placed; null when they are not one
    /// for one.</summary>
    private static Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>? BuiltFaces(
        IReadOnlyList<(int ElementId, FamilyFaceKey Key, GeoFace Face)> built, IReadOnlyList<GeoFace> held,
        Func<int, FamilyFaceKey, GeoFace, GeoFace, bool> sameFinish, Func<int, FamilyFaceKey, GeoFace, bool> matchesSurface,
        List<GeoFace>? rest = null)
    {
        var left = held.ToList();
        var stored = new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>();
        foreach (var (elementId, key, face) in built)
        {
            int found = left.FindIndex(candidate => FamilySavedState.SameShape(face, candidate));
            if (found < 0 || !matchesSurface(elementId, key, left[found])) return null;
            // The flat faces of one curved side share a key: the first gives the style.
            if (!stored.TryAdd((elementId, key), left[found])
                && !sameFinish(elementId, key, stored[(elementId, key)], left[found])) return null;
            left.RemoveAt(found);
        }
        if (rest != null) rest.AddRange(left);
        return rest == null && left.Count > 0 ? null : stored;
    }

    private static (Element Element, GeometryData? Body) Held(Element element) =>
        (element, element.SerializedComputedSymbolGeometry ?? element.Geometry);

    /// <summary>The combination each form is joined into: the first of those that hold it, for a void that cuts the solids of
    /// several.</summary>
    internal static Dictionary<int, int> CombinationOf(FamilyModel model) => model.Combinations
        .SelectMany(combination => combination.Members.Select(member => (member, combination.ElementId)))
        .GroupBy(pair => pair.member).ToDictionary(group => group.Key, group => group.First().ElementId);

    /// <summary>The faces the saved state of a model is compared with, by element: those of the listed elements, and those of
    /// the members of its combinations and of its forms no type draws, which the saved type does not list. Faces the file holds
    /// only in part cannot be compared.</summary>
    internal static Dictionary<int, IReadOnlyList<GeoFace>> StoredFaces(RevitFileInfo info,
        IEnumerable<(Element Element, GeometryData? Body)> listed, FamilyModel model)
    {
        var unlisted = model.Combinations.SelectMany(combination => combination.Members)
            .Concat(model.UnseenExtrusions.Select(form => form.ElementId))
            .Concat(model.UnseenRevolutions.Select(form => form.ElementId))
            .Concat(model.UnseenSweeps.Select(form => form.ElementId)).ToHashSet();
        var faces = new Dictionary<int, IReadOnlyList<GeoFace>>();
        foreach (var (element, body) in listed.Concat(info.ElementsWithLoadedFamilies
                     .Where(element => !element.IsBlockOnly && unlisted.Contains(element.Id)).Select(Held)))
            if (WholeFaces(body) is { } whole) faces[element.Id] = whole;
        return faces;
    }

    /// <summary>The numbers of the type <paramref name="index"/> that a prepared family computes it from: its own
    /// (<see cref="ValuesOf"/>) and those calculated for it (<see cref="FamilyPreparation.ComputedValues"/>).</summary>
    internal static Dictionary<long, double> ValuesIn(FamilyPreparation prepared, RvtFamilyTypes types, int index)
    {
        var values = ValuesOf(types.Types[index]);
        if (prepared.ComputedValues.ElementAtOrDefault(index) is { } calculated)
            foreach (var (id, length) in calculated) values[id] = length;
        return values;
    }

    /// <summary>The number a type gives each text parameter a loaded family uses (<see cref="FamilyRecords.HostTexts"/>): the place
    /// of its text among those of all the types.</summary>
    internal static IEnumerable<KeyValuePair<long, double>> TextNumbers(FamilyRecords records, RvtFamilyType type) =>
        records.HostTexts.Select(item => new KeyValuePair<long, double>(item.Key, item.Value.ToList().IndexOf(FamilyNested.TextOf(type, item.Key))));

    /// <summary>The numbers of a type by parameter: lengths and other measures, yes/no as 1 or 0, and element keys.</summary>
    internal static Dictionary<long, double> ValuesOf(RvtFamilyType type)
    {
        var values = new Dictionary<long, double>();
        foreach (var parameter in type.Parameters)
            if (parameter.StorageType is StorageType.Double or StorageType.Integer or StorageType.ElementId)
            {
                if (parameter.Value is double real) values[parameter.Id] = real;
                else if (parameter.Value is int whole) values[parameter.Id] = whole;
            }
        return values;
    }

    internal static bool IsShown(long? visibilityParameterId, IReadOnlyDictionary<long, double> values) =>
        visibilityParameterId is not long parameter || values.TryGetValue(parameter, out double value) && value != 0;

    /// <summary>Whether a type shows a placed instance: its visibility parameter, and the count of the array it is a member of.</summary>
    internal static bool IsShown(FamilyPlacement placement, IReadOnlyDictionary<long, double> values) =>
        IsShown(placement.VisibilityParameterId, values) && placement.Array?.Shows(values) != false;

    /// <summary>The model of what the values of a type show: the forms they do not hide, each revolution turned to the angles they
    /// give; or why one cannot be taken: a visibility or material parameter without a value, or a turn that cannot be made.</summary>
    internal static (FamilyModel? Shown, RvtFamilyRefusal? Refusal) ShownModel(FamilyModel model, IReadOnlyDictionary<long, double> values)
    {
        static (FamilyModel?, RvtFamilyRefusal?) Missing(long parameter) =>
            (null, new("underdetermined", parameter.ToString(CultureInfo.InvariantCulture)));
        foreach (long visibility in model.Extrusions.Select(extrusion => extrusion.VisibilityParameterId)
            .Concat(model.Revolutions.Select(revolution => revolution.VisibilityParameterId))
            .Concat(model.Sweeps.Select(sweep => sweep.VisibilityParameterId))
            .Concat(model.Placements.Select(placement => placement.VisibilityParameterId)).OfType<long>()
            .Concat(model.Stored.Values.SelectMany(stored => stored.Parameters)))
            if (!values.ContainsKey(visibility)) return Missing(visibility);
        // A void that the type does not let cut is no part of its combination and shows nothing.
        // By void, as the page takes them, so that both name the same parameter of a type that lacks several.
        foreach (long cuts in model.VoidCutParameters.OrderBy(pair => pair.Key).Select(pair => pair.Value).Distinct())
            if (!values.ContainsKey(cuts)) return Missing(cuts);
        var uncut = model.VoidCutParameters.Where(pair => values[pair.Value] == 0).Select(pair => pair.Key).ToHashSet();
        if (uncut.Count > 0)
            model = model with
            {
                Extrusions = [.. model.Extrusions.Where(form => !uncut.Contains(form.ElementId))],
                Revolutions = [.. model.Revolutions.Where(form => !uncut.Contains(form.ElementId))],
                Sweeps = [.. model.Sweeps.Where(form => !uncut.Contains(form.ElementId))],
                Combinations = [.. model.Combinations.Select(combination => combination with
                {
                    Members = [.. combination.Members.Where(member => !uncut.Contains(member))],
                    Voids = [.. combination.Voids.Where(member => !uncut.Contains(member))],
                })],
            };
        // A void shows nothing of its own: its geometry is required only while a combination that cuts with it is shown.
        var visible = model.Extrusions.Select(extrusion => (extrusion.ElementId, extrusion.VisibilityParameterId))
            .Concat(model.Revolutions.Select(revolution => (revolution.ElementId, revolution.VisibilityParameterId)))
            .Concat(model.Sweeps.Select(sweep => (sweep.ElementId, sweep.VisibilityParameterId)))
            .Where(form => IsShown(form.VisibilityParameterId, values)).Select(form => form.ElementId)
            .Concat(model.Frozen.Keys).ToHashSet();
        var cutters = model.Combinations.SelectMany(combination => combination.Voids).ToHashSet();
        var required = model.Combinations.Where(combination => combination.Members.All(visible.Contains))
            .SelectMany(combination => combination.Voids).ToHashSet();
        bool Shown(int id, long? visibility) => IsShown(visibility, values) && (!cutters.Contains(id) || required.Contains(id));
        var revolutions = new List<FamilyRevolution>();
        foreach (var revolution in model.Revolutions.Where(revolution => Shown(revolution.ElementId, revolution.VisibilityParameterId)))
        {
            var (turned, untaken) = revolution.TurnedBy(values);
            if (turned == null) return (null, untaken);
            revolutions.Add(turned);
        }
        var shown = model with
        {
            Extrusions = [.. model.Extrusions.Where(extrusion => Shown(extrusion.ElementId, extrusion.VisibilityParameterId))],
            Revolutions = revolutions,
            Sweeps = [.. model.Sweeps.Where(sweep => Shown(sweep.ElementId, sweep.VisibilityParameterId))],
        };
        foreach (long finish in shown.Extrusions.Select(extrusion => extrusion.MaterialParameterId)
            .Concat(shown.Revolutions.Select(revolution => revolution.MaterialParameterId))
            .Concat(shown.Sweeps.Select(sweep => sweep.MaterialParameterId)).OfType<long>())
            if (!values.ContainsKey(finish)) return Missing(finish);
        return (shown, null);
    }

    /// <summary>The material of each face in a type: that of the parameter that gives it, unless the face is painted, else
    /// the stored one.</summary>
    internal static Func<FamilyExtrusion, FamilyFaceKey, int> MaterialIn(IReadOnlyDictionary<long, double> values) =>
        (extrusion, key) => extrusion.MaterialParameterId is not long parameter ? extrusion.Materials.GetValueOrDefault(key)
            : extrusion.Paint != null && extrusion.Paint.TryGetValue(key, out int paint) ? paint
            : values.TryGetValue(parameter, out double material) ? (int)material : 0;

    /// <summary>Whether the cut of <paramref name="combination"/>, joined from its solids styled as they are at the saved type (as
    /// <see cref="ComputeShape"/> styles them), has the materials of the faces the file stores for it: the same in each plane of a flat
    /// face, over the same extent, and in all.</summary>
    internal static bool CutKeepsItsMaterials(FamilyModel model, FamilyCombination combination, IReadOnlyDictionary<long, double> saved,
        IReadOnlyDictionary<(int ElementId, FamilyFaceKey Face), GeoFace> matched,
        IReadOnlyDictionary<int, IReadOnlyList<GeoFace>> storedFaces, Func<GeoFace, int> materialOf)
        => SavedJoin(model, combination, saved, matched, materialOf) is (_, { } cut)
            && FamilySavedState.SameCut(cut, storedFaces[combination.ElementId], materialOf);

    /// <summary>The model with what tells the painted pieces of its combinations in the saved state (<see cref="FamilyCombine.Told"/>);
    /// null where a mark or a region that looks unlike its face is not told.</summary>
    internal static FamilyModel? WithToldPaint(FamilyModel model, IReadOnlyDictionary<long, double> saved,
        IReadOnlyDictionary<(int ElementId, FamilyFaceKey Face), GeoFace> matched,
        IReadOnlyDictionary<int, IReadOnlyList<GeoFace>> storedFaces, Func<GeoFace, int> materialOf)
    {
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var combinations = new List<FamilyCombination>();
        foreach (var combination in model.Combinations)
        {
            var told = new List<FamilySplitPaint>();
            if (combination.Paint.Count > 0)
            {
                // Where a void spares a solid, which of two that lie in one another bounds a piece is not known.
                if (combination.Spared.Count > 0 || !storedFaces.TryGetValue(combination.ElementId, out var stored)
                    || SavedJoin(model, combination, saved, matched, materialOf) is not (var solids, { } joined)) return null;
                foreach (var paint in combination.Paint)
                {
                    // A wall of a void bounds no solid that would tell it from the wall of another.
                    if (FamilyCombine.Told(paint, joined, solids, stored, positions, materialOf) is not { } known
                        || known.Regions.Any(region => region.Along[^1] < 0)) return null;
                    told.Add(known);
                }
                // A region no mark names, in a plane without marks.
                if (stored.Any(face => face.SurfaceRegions?.Any(region => materialOf(Finished(face, region.MaterialId)) != materialOf(face)) == true
                        && !told.Exists(paint => FamilyCombine.InPlane(face, paint, positions)))) return null;
            }
            combinations.Add(combination with { Paint = told });
        }
        return model with { Combinations = combinations };
    }

    // A combination joined from its solids styled as they are at the saved type.
    private static (IReadOnlyList<IReadOnlyList<GeoFace>> Solids, List<GeoFace>? Faces) SavedJoin(FamilyModel model, FamilyCombination combination, IReadOnlyDictionary<long, double> saved,
        IReadOnlyDictionary<(int ElementId, FamilyFaceKey Face), GeoFace> matched, Func<GeoFace, int> materialOf)
    {
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var solids = new List<IReadOnlyList<GeoFace>>();
        var joining = combination.Members.Except(combination.Voids).ToList();
        foreach (int id in joining)
        {
            if (StyledFaces(id, model, matched, saved, positions, 0, cutting: true) is not { } solid) return (solids, null);
            solids.Add(solid);
        }
        var cutting = combination.Voids.Where(part => !model.VoidCutParameters.TryGetValue(part, out long parameter)
                || saved.TryGetValue(parameter, out double cuts) && cuts != 0).ToList();
        var voids = cutting.Select(part => FamilyCombine.Shape(model, part, positions, 0)).ToList();
        return (solids, FamilyCombine.Join(solids, voids, materialOf, combination.SparedIn(joining, cutting)));
    }

    /// <summary>The elements of a family document that are listed (shown or hidden by the saved type), in document order, each
    /// with the geometry that is its body, and why the shape is incomplete.</summary>
    internal static (List<(Element Element, GeometryData? Body)> Listed, HashSet<int> Hidden, string[] Gaps) FamilyElements(
        RevitFileInfo info, FamilyData family)
    {
        var cutAway = family.Elements.Where(facts => CutAwayWhole(info, facts, family.Elements)).Select(facts => facts.ElementId).ToHashSet();
        var classified = family.Elements.ToDictionary(facts => facts.ElementId,
            facts => cutAway.Contains(facts.ElementId) ? (Kind: FamilyContentKind.Shown, Gap: (string?)null) : FamilyContent.Classify(facts));
        var listed = new List<(Element, GeometryData?)>();
        var hidden = new HashSet<int>();
        var cut = family.Elements.Where(facts => facts.CutByOwnStep).Select(facts => facts.ElementId).ToHashSet();
        bool uncut = false;
        foreach (var element in info.ElementsWithLoadedFamilies)
        {
            if (element.IsBlockOnly || !classified.TryGetValue(element.Id, out var content)) continue;
            if (content.Kind == FamilyContentKind.Hidden) hidden.Add(element.Id);
            else if (content.Kind != FamilyContentKind.Shown) continue;
            var body = element.SerializedComputedSymbolGeometry ?? element.Geometry;
            if (cutAway.Contains(element.Id)) body = new GeometryData();
            // The reader draws a large imported drawing it places scaled as its box: here it is placed again, whole.
            if (body is { PlacedSymbolBox: true } && element.RootClassName == FamilyRules.ImportClass) body = PlacedWhole(info, body) ?? body;
            listed.Add((element, body));
            uncut |= content.Kind == FamilyContentKind.Shown && cut.Contains(element.Id) && FromSymbol(body);
        }
        return (listed, hidden, classified.Values.Select(content => content.Gap).Append(uncut ? FamilyContent.VoidGap : null)
            .OfType<string>().Distinct().Order(StringComparer.Ordinal).ToArray());
    }

    // A combination the file stores no faces for is shown as nothing only when the cut of its solids by its voids, computed from
    // the faces of its members, leaves nothing.
    private static bool CutAwayWhole(RevitFileInfo info, FamilyElementFacts combination, IReadOnlyList<FamilyElementFacts> facts)
    {
        if (combination.HasGeometry || combination.Members is not { Count: > 0 } members
            || FamilyContent.Classify(combination) is not (FamilyContentKind.Gap, FamilyContent.MissingGeometryGap)) return false;
        var (solids, voids) = (new List<(int Id, IReadOnlyList<GeoFace> Faces)>(), new List<(int Id, IReadOnlyList<GeoFace> Faces)>());
        foreach (int id in members)
        {
            var element = info.ElementsWithLoadedFamilies.FirstOrDefault(item => item.Id == id && !item.IsBlockOnly);
            if (element == null || facts.FirstOrDefault(fact => fact.ElementId == id) is not { ElementId: > 0 } member
                || WholeFaces(element.SerializedComputedSymbolGeometry ?? element.Geometry) is not { Count: > 0 } faces) return false;
            (member.Cutting ? voids : solids).Add((id, faces));
        }
        var spared = new FamilyCombination(combination.ElementId, members) { Spared = combination.Spared ?? [] }
            .SparedIn(solids.ConvertAll(solid => solid.Id), voids.ConvertAll(cutter => cutter.Id));
        return solids.Count > 0 && voids.Count > 0
            && FamilyCombine.Join(solids.ConvertAll(solid => solid.Faces), voids.ConvertAll(cutter => cutter.Faces), _ => 0, spared) is { Count: 0 };
    }

    // A body the symbol gives, placed or clipped, does not have a cut of the element's own.
    private static bool FromSymbol(GeometryData? body) =>
        body is { ExactMappedInstances.Count: > 0 } or { PlacedSymbolClipped: true };

    /// <summary>The faces of the drawings a body places, each placed whole, or null when one of them is not held whole.</summary>
    private static GeometryData? PlacedWhole(RevitFileInfo info, GeometryData body)
    {
        if (body is not { PlacedSymbolClipped: false, UnresolvedSymbol: false, ExactMappedInstances: { Count: > 0 } mapped }) return null;
        var faces = new List<GeoFace>();
        foreach (var instance in mapped)
        {
            var symbol = info.ElementsWithLoadedFamilies
                .FirstOrDefault(element => element.Id == instance.SymbolId && !element.IsBlockOnly)?.Geometry;
            if (symbol is { PlacedSymbolClipped: true } || WholeFaces(symbol) is not { } whole
                || ElementBuilder.TransformGeometry(new GeometryData { Faces = [.. whole] }, instance.Transform, areaOnly: false)
                    is not { } placed || placed.Faces.Count != whole.Count) return null;
            faces.AddRange(placed.Faces);
        }
        return new GeometryData { Faces = faces };
    }

    private static MeshVector[]? DatumLinePairs(Element element, double lowestLevel)
    {
        var plane = element.CategoryId switch
        {
            (int)BuiltInCategory.OST_Levels when BuildingStoreyResolver.IsProjectLevel(element) => element.LevelPlane,
            (int)BuiltInCategory.OST_Grids => element.GridPlane,
            _ => null,
        };
        if (plane?.Envelope is not [var u0, var v0, var u1, var v1]
            || plane.Origin.Length != 3 || plane.XVector.Length != 3 || plane.YVector.Length != 3
            || !plane.Envelope.Concat(plane.Origin).Concat(plane.XVector).Concat(plane.YVector).All(double.IsFinite)
            || !(u1 > u0 && v1 > v0)) return null;

        MeshVector Point(double u, double v) => new(
            plane.Origin[0] + u * plane.XVector[0] + v * plane.YVector[0],
            plane.Origin[1] + u * plane.XVector[1] + v * plane.YVector[1],
            plane.Origin[2] + u * plane.XVector[2] + v * plane.YVector[2]);

        if (element.CategoryId == (int)BuiltInCategory.OST_Grids)
        {
            double bottom = plane.YVector[2] >= 0 ? v0 : v1;
            if (double.IsFinite(lowestLevel) && plane.YVector[2] != 0)
                bottom = Math.Clamp((lowestLevel - plane.Origin[2]) / plane.YVector[2], v0, v1);
            return [Point(u0, bottom), Point(u1, bottom)];
        }
        // Level outlines follow the west and north bounds in project coordinates.
        MeshVector[] corners = [Point(u0, v0), Point(u0, v1), Point(u1, v0), Point(u1, v1)];
        double west = corners.Min(point => point.X);
        double north = corners.Max(point => point.Y);
        double z = plane.Origin[2];
        MeshVector corner = new(west, north, z);
        return [new(west, corners.Min(point => point.Y), z), corner, corner, new(corners.Max(point => point.X), north, z)];
    }

    // A ghost node is a Geometry node Revit exports that has no polygon here (display surfaces, or a duplicate of another node).
    private static MeshCoverage CoverageOf(bool drawn, GeometryData geometry, int failed, bool symbolGhosts) =>
        !drawn ? MeshCoverage.NoGeometry
        : geometry.PlacedSymbolBox ? MeshCoverage.BoxSubstitute
        : failed > 0 || geometry.UnresolvedSymbol || symbolGhosts || geometry.GhostNodes is { Count: > 0 } ? MeshCoverage.Partial
        : MeshCoverage.Complete;

    private sealed record SymbolMeshes(IReadOnlyList<TriangleMesh> Meshes, int Failed, int UntriangulatedFaces, bool DropsUntakenNodes, bool HasHiddenNode,
        bool HasGhostNodes, bool HasUsableArea)
    {
        public bool? HasDrawnUnfilledFaces { get; set; }
    }

    /// <summary>Whether the faces of untaken Geometry nodes are left out: when a face of a taken node is there and the geometry has
    /// no ghost node, the rule of the IFC export of the current profile.</summary>
    internal static bool DropsUntakenNodes(IReadOnlyList<GeoFace> faces, bool hasGhostNodes) =>
        !hasGhostNodes && faces.Any(face => face.HasTakenNode);

    /// <summary>Whether a display face contributes to the mesh before triangulation.</summary>
    internal static bool IsDrawnFace(GeoFace face, bool dropUntakenNodes) =>
        !face.EarlierState && !(dropUntakenNodes && face.GeometryNode < 0)
        && (!face.VoidForm || !dropUntakenNodes && face.VoidFormForUntakenNode);

    /// <summary>The drawable elements (see <see cref="ElementMeshes"/>) in document order, each with the geometry that is its body:
    /// the geometry of its computed symbol for a void helper that has one, its own geometry otherwise (null in a document whose
    /// geometry was not decoded, and for an outline-only bar listed for its centre lines).</summary>
    internal static List<(Element Element, GeometryData? Body)> DrawableElements(RevitFileInfo info, bool includeModelLines = false,
        bool includeReinforcement = false, bool listStairs = false)
    {
        var designOptions = DesignOptions.Of(info.Elements);
        var phaseFilter = ProductRules.BuildExportPhaseFilter(info, exportPhaseId: null, lastPhaseByDefault: true);
        var typeElementIds = ProductRules.TypeElementIds(info.Elements);
        var elementsById = new Dictionary<int, Element>();
        foreach (var element in info.Elements) elementsById.TryAdd(element.Id, element);
        var drawable = new List<(Element, GeometryData?)>();
        foreach (var element in info.Elements)
        {
            var curve = includeModelLines ? ModelCurve(element) : null;
            bool modelLine = curve?.CurveType == "Arc" || ModelLine(curve) != null;
            bool areaReinforcement = includeModelLines && AreaReinforcementBounds(element) != null;
            bool rebar = includeReinforcement && element.ViewerRebarBars is { Bars.Count: > 0 } or { Items.Count: > 0 };
            // A reinforcement element without bars to draw is listed all the same.
            bool listed = includeReinforcement && element.RootClassName
                is "Rebar" or "RebarInSystem" or "RebarContainer" or "RebarSystem" or "FabricSheet" or "FabricArea";
            if (element.IsBlockOnly || element.IsGroupTemplate || IsSystemRecord(element) || LeftOut(element)
                || element.CategoryId == RevealsCategoryId || ProductRules.IsWallRectangularOpening(element)
                || ProductRules.IsValidatedStackedWallContainer(element, elementsById)
                || ProductRules.IsGroupDefinitionTopography(element, elementsById)
                || info.ElemTableIsExact && element.IsDiscovered
                || element.SerializedFamilyId is > 0
                    && (!info.IsStandaloneFamily || element.SerializedFamilyId != info.FamilyOwnerId)
                || (!modelLine && !areaReinforcement && !listed && ProductRules.IsNonPhysicalCategory(element.Category)))
                continue;
            bool namesPhase = ProductRules.HasProjectPhaseReference(element) || ProductRules.IsTransformOnlyFamily(element);
            bool standaloneBody = info.IsStandaloneFamily && element.Geometry?.ReadFaces is { Count: > 0 };
            if (!namesPhase && !modelLine && !rebar && !areaReinforcement && !listed
                && (typeElementIds.Contains(element.Id) || (!standaloneBody && element.CategoryId != WallsCategoryId)))
                continue;
            GeometryData? body = element.Geometry;
            if (element.SerializedComputedSymbolGeometry is { } computed) body = computed;
            // The faces of model text never have the fill bit.
            else if (ProductRules.HasOnlyUnfilledFaces(element) && !element.RootClassIs("Text3dElem"))
            {
                // An outline-only bar, in either mode, is listed for its centre lines, without its outline as a body.
                if (!rebar && !listed) continue;
                body = null;
            }
            if (body != null || modelLine || rebar || areaReinforcement || listed
                || info.WideLayoutNotRewritten && !info.SourceSchemaSceneGeometry && element.BoundingBox != null)
                drawable.Add((element, body));
        }
        // A stair places its runs and landings, a model group its members: those are drawn as elements of their own.
        var ids = drawable.Select(item => item.Item1.Id).ToHashSet();
        return drawable.Where(item => item.Item2?.ExactMappedInstances is not { Count: > 0 } mapped
            || !mapped.All(instance => ids.Contains(instance.SymbolId))
            || (listStairs || includeModelLines) && IsStairContainer(item.Item1, item.Item2, ids)).ToList();

        // A stair or railing that is left out takes its parts with it: they store no phase of demolition of their own.
        bool LeftOut(Element? element)
        {
            // A baluster is two owners away from its railing; the limit also ends a chain that loops.
            for (int step = 0; step < 4 && element != null; step++)
            {
                if (designOptions.InNonPrimaryOption(element) == true || phaseFilter?.Excludes(element) == true) return true;
                element = ViewPhaseVisibility.IsPartWithOwner(element) ? elementsById.GetValueOrDefault(element.SerializedOwningElementId!.Value) : null;
            }
            return false;
        }
    }

    /// <summary>A record of the document with a category, a phase and even geometry, which is not an element of the model.</summary>
    private static bool IsSystemRecord(Element element) => element.RootClassName is "AllPlanTopologies" or "KeynotingSystem";

    private static bool IsStairContainer(Element element, GeometryData? body, HashSet<int> drawableIds)
    {
        if (element.CategoryId != (int)BuiltInCategory.OST_Stairs || !element.RootClassIs("StairsElement")
            || element.SerializedStairCore is not { Length: > 0 } core
            || body?.ExactMappedInstances is not { Count: > 0 } mapped) return false;
        // A drawable placement can be a railing or another element that is not a verified stair component.
        var members = mapped.Select(instance => instance.SymbolId).ToHashSet();
        // A support that has no geometry is neither mapped nor drawable, so only the components that can be drawn must match.
        return !members.Contains(element.Id) && members.IsSubsetOf(drawableIds)
            && members.SetEquals(core.Select(component => component.Id).Where(id => members.Contains(id) || drawableIds.Contains(id)));
    }

    private static LocationCurve? ModelCurve(Element element)
    {
        if (element.CategoryId is not ((int)BuiltInCategory.OST_Lines or (int)BuiltInCategory.OST_RoomSeparationLines
            or (int)BuiltInCategory.OST_MEPSpaceSeparationLines) || element.OwnerViewId != null
            || !element.RootClassIs("CurveElem")
            || !element.ReadParameters.Any(p => p.Id == (int)BuiltInParameter.CURVE_IS_DETAIL && p.Value is 0))
            return null;
        return element.NativeModelArc ?? (element.Location is { CurveType: "Line" } line ? line : null);
    }

    private static double[]? AreaReinforcementBounds(Element element) =>
        element.CategoryId == (int)BuiltInCategory.OST_AreaRein && element.RootClassIs("RebarSystem")
        && element.AreaReinforcementPlane != null && element.SerializedHostId is > 0
        && element.BoundingBox is [var x0, var y0, var z0, var x1, var y1, var z1] bounds
        && bounds.All(double.IsFinite) && x0 < x1 && y0 < y1 && z0 < z1
        ? bounds : null;

    private static MeshVector[]? AreaReinforcementOutline(AreaSketchPlane plane, GeometryData host, double[] bounds)
    {
        const double tolerance = 1e-5; // Feet. The source envelope and face coordinates can round independently.
        var direction = Pt3.Cross(Pt3.From(plane.XAxis), Pt3.From(plane.YAxis));
        double length = direction.Norm;
        if (!(length > 0 && double.IsFinite(length))) return null;
        var normal = direction / length;
        var origin = Pt3.From(plane.Origin);
        var faces = host.ReadFaces.Where(face => face.OuterVertices is { Count: >= 3 } loop &&
            loop.All(point => point.Length == 3 && Math.Abs(normal.Dot(Pt3.From(point) - origin)) <= tolerance))
            .Take(2).ToArray();
        if (faces.Length != 1) return null;

        // The host face supplies the outline. The area's own bounds locate its two parallel copies.
        var points = faces[0].OuterVertices!.Select(Pt3.From).ToArray();
        double[] axis = normal.ToArray();
        int dominant = Math.Abs(axis[0]) >= Math.Abs(axis[1]) ? 0 : 1;
        if (Math.Abs(axis[2]) > Math.Abs(axis[dominant])) dominant = 2;
        var profileBounds = Bounds(points);
        double first = (bounds[dominant] - profileBounds[dominant]) / axis[dominant];
        double second = (bounds[dominant + 3] - profileBounds[dominant + 3]) / axis[dominant];
        if (!double.IsFinite(first) || !double.IsFinite(second) || Math.Abs(first - second) <= tolerance) return null;
        var front = points.Select(point => point + normal * first).ToArray();
        var back = points.Select(point => point + normal * second).ToArray();
        if (Bounds(front.Concat(back)).Zip(bounds).Any(pair => Math.Abs(pair.First - pair.Second) > tolerance))
            return null;
        var pairs = new List<MeshVector>(4 * points.Length);
        AddOutline(front);
        AddOutline(back);
        return pairs.ToArray();

        void AddOutline(Pt3[] loop)
        {
            for (int i = 0; i < loop.Length; i++)
            {
                var a = loop[i];
                var b = loop[(i + 1) % loop.Length];
                pairs.Add(new(a.X, a.Y, a.Z));
                pairs.Add(new(b.X, b.Y, b.Z));
            }
        }

        static double[] Bounds(IEnumerable<Pt3> source)
        {
            var bounds = new double[] { double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity,
                double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity };
            foreach (var point in source)
            {
                bounds[0] = Math.Min(bounds[0], point.X);
                bounds[1] = Math.Min(bounds[1], point.Y);
                bounds[2] = Math.Min(bounds[2], point.Z);
                bounds[3] = Math.Max(bounds[3], point.X);
                bounds[4] = Math.Max(bounds[4], point.Y);
                bounds[5] = Math.Max(bounds[5], point.Z);
            }
            return bounds;
        }
    }

    private static (MeshVector Start, MeshVector End)? ModelLine(LocationCurve? curve)
    {
        if (curve is not { CurveType: "Line" } line
            || line.StartPoint is not [var x0, var y0, var z0] || line.EndPoint is not [var x1, var y1, var z1])
            return null;
        var start = new Pt3(x0, y0, z0);
        var end = new Pt3(x1, y1, z1);
        return start.IsFinite && end.IsFinite && (end - start).Norm is > 0 and < double.PositiveInfinity
            ? (new(x0, y0, z0), new(x1, y1, z1)) : null;
    }

    /// <summary>The triangles of <paramref name="faces"/>, one mesh per material in the order the materials first appear, and the
    /// number of faces that could not be triangulated. The faces of untaken Geometry nodes (a negative node id) are left out when
    /// a face of a taken node is there, unless the geometry has ghost nodes (<paramref name="hasGhostNodes"/>). The faces of an
    /// earlier state of a solid are left out always.</summary>
    internal static (List<TriangleMesh> Meshes, int Failed) Triangulate(IReadOnlyList<GeoFace> faces, Func<GeoFace, int> materialOf,
        bool hasGhostNodes = false, bool smoothNormals = false) =>
        TriangulateCore(faces, materialOf, DropsUntakenNodes(faces, hasGhostNodes), smoothNormals);

    private static (List<TriangleMesh> Meshes, int Failed) TriangulateCore(IReadOnlyList<GeoFace> faces,
        Func<GeoFace, int> materialOf, bool dropUntakenNodes, bool smoothNormals, MeshBuilder? reusable = null, bool filledOnly = false)
    {
        MeshBuilder? first = null;
        int firstMaterial = 0;
        List<MeshBuilder>? others = null;
        Dictionary<int, MeshBuilder>? byMaterial = null;
        int failed = 0;
        foreach (var source in faces)
        {
            var face = source.DisplayFace;
            if (!IsDrawnFace(face, dropUntakenNodes) || filledOnly && face.KnownUnfilled) continue;
            int material = materialOf(face);
            if (first == null)
            {
                firstMaterial = material;
                first = reusable ?? new MeshBuilder(material);
                reusable?.Reset(material);
            }
            var builder = first;
            if (material != firstMaterial)
            {
                byMaterial ??= [];
                if (!byMaterial.TryGetValue(material, out builder))
                {
                    builder = new MeshBuilder(material);
                    byMaterial.Add(material, builder);
                    (others ??= []).Add(builder);
                }
            }
            if (!AppendFace(face, builder, smoothNormals ? face.Surface : null)) failed++;
        }
        var meshes = new List<TriangleMesh>(first == null ? 0 : 1 + (others?.Count ?? 0));
        if (first?.Indices.Count > 0) meshes.Add(first.ToMesh());
        if (others != null)
            foreach (var builder in others)
                if (builder.Indices.Count > 0) meshes.Add(builder.ToMesh());
        return (meshes, failed);
    }

    /// <summary>Appends the triangles of one polygon face with its holes; false when the face has no polygon, its triangles do not
    /// cover its area, or (for a face with holes) they cover more than its area: a hole that is filled. A face of no area is drawn
    /// as nothing and counts as triangulated.</summary>
    internal static bool AppendFace(GeoFace face, MeshBuilder target, ExactSurface? surface = null)
    {
        if (face.OuterVertices is not { Count: >= 3 } outer) return false;
        ReadOnlySpan<List<double[]>> rings = face.InnerVertices is { Count: > 0 } holes
            ? [outer, .. holes.Where(ring => ring is { Count: >= 3 })] : [outer];
        foreach (var ring in rings)
            foreach (var point in CollectionsMarshal.AsSpan(ring))
                if (point.Length < 3 || !double.IsFinite(point[0]) || !double.IsFinite(point[1]) || !double.IsFinite(point[2]))
                    return false;

        // The plane of the face: the Newell normal of its outer ring (relative to its first corner, so that large coordinates keep
        // their precision), turned to the side of the face normal.
        var origin = outer[0];
        double nx = 0, ny = 0, nz = 0;
        for (int index = 0; index < outer.Count; index++)
        {
            var a = outer[index];
            var b = outer[(index + 1) % outer.Count];
            double ay = a[1] - origin[1], az = a[2] - origin[2], ax = a[0] - origin[0];
            double by = b[1] - origin[1], bz = b[2] - origin[2], bx = b[0] - origin[0];
            nx += (ay - by) * (az + bz);
            ny += (az - bz) * (ax + bx);
            nz += (ax - bx) * (ay + by);
        }
        double length = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        if (!(length > 0)) return true;
        nx /= length; ny /= length; nz /= length;
        if (face.Normal is { Length: >= 3 } given && nx * given[0] + ny * given[1] + nz * given[2] < 0)
        {
            nx = -nx; ny = -ny; nz = -nz;
        }

        // In-plane axes u, v with u x v = n.
        double hx = 0, hy = 0, hz = 0;
        if (Math.Abs(nx) <= Math.Abs(ny) && Math.Abs(nx) <= Math.Abs(nz)) hx = 1;
        else if (Math.Abs(ny) <= Math.Abs(nz)) hy = 1;
        else hz = 1;
        double ux = hy * nz - hz * ny, uy = hz * nx - hx * nz, uz = hx * ny - hy * nx;
        double uLength = Math.Sqrt(ux * ux + uy * uy + uz * uz);
        ux /= uLength; uy /= uLength; uz /= uLength;
        double vx = ny * uz - nz * uy, vy = nz * ux - nx * uz, vz = nx * uy - ny * ux;

        (double X, double Y) Project(double[] point)
        {
            double dx = point[0] - origin[0], dy = point[1] - origin[1], dz = point[2] - origin[2];
            return (dx * ux + dy * uy + dz * uz, dx * vx + dy * vy + dz * vz);
        }

        void AddRing(List<double[]> ring)
        {
            foreach (var point in CollectionsMarshal.AsSpan(ring))
            {
                // Turn a curved surface normal to the side of the face.
                if (surface?.NormalAt(point) is { } own)
                {
                    double side = own[0] * nx + own[1] * ny + own[2] * nz < 0 ? -1 : 1;
                    target.AddVertex(point, side * own[0], side * own[1], side * own[2]);
                }
                else target.AddVertex(point, nx, ny, nz);
            }
        }

        double AddTriangle(ReadOnlySpan<(double X, double Y)> vertices, int first, int a, int b, int c,
            ReadOnlySpan<int> remap = default)
        {
            var (pa, pb, pc) = (vertices[a], vertices[b], vertices[c]);
            double cross = (pb.X - pa.X) * (pc.Y - pa.Y) - (pb.Y - pa.Y) * (pc.X - pa.X);
            if (!remap.IsEmpty) (a, b, c) = (remap[a], remap[b], remap[c]);
            // Counter-clockwise in (u, v) is counter-clockwise around n.
            if (cross < 0) target.AddTriangle(first + a, first + c, first + b);
            else target.AddTriangle(first + a, first + b, first + c);
            return Math.Abs(cross) / 2;
        }

        if (rings.Length == 1 && outer.Count is 3 or 4)
        {
            Span<(double X, double Y)> corners = stackalloc (double, double)[outer.Count];
            for (int i = 0; i < corners.Length; i++) corners[i] = Project(outer[i]);
            if (GeTess.TrySimpleFan(corners, out double area))
            {
                int first = target.VertexCount;
                AddRing(outer);
                // Reverse keeps vertex zero at the head of the clockwise fan.
                double covered = 0;
                for (int j = 1; j < corners.Length - 1; j++)
                {
                    int b = area < 0 ? j : corners.Length - j;
                    int c = area < 0 ? b + 1 : b - 1;
                    covered += AddTriangle(corners, first, 0, b, c);
                }
                double expected = Math.Abs(area);
                return covered >= expected - (1e-6 * expected + 1e-12);
            }
        }

        int pointCount = outer.Count;
        for (int i = 1; i < rings.Length; i++) pointCount = checked(pointCount + rings[i].Count);
        var points = new (double X, double Y)[pointCount];
        var loops = new List<int[]>(rings.Length);
        int offset = 0;
        double expectedArea = 0, outerArea = 0;
        for (int ringIndex = 0; ringIndex < rings.Length; ringIndex++)
        {
            var ring = rings[ringIndex];
            var loop = new int[ring.Count];
            var projected = rings.Length == 1 ? points : new (double X, double Y)[ring.Count];
            for (int index = 0; index < ring.Count; index++)
            {
                projected[index] = Project(ring[index]);
                loop[index] = offset + index;
            }
            if (rings.Length != 1) projected.CopyTo(points, offset);
            offset += ring.Count;
            loops.Add(loop);
            double ringArea = Math.Abs(GeTess.SignedArea(projected));
            expectedArea += ringIndex == 0 ? ringArea : -ringArea;
            // the points of the first loop are the projected points of the first ring
            if (ringIndex == 0) outerArea = ringArea;
        }

        var triangles = GeTess.TriangulateFace(points, loops, out var rejected);
        double coveredArea = 0;
        if (triangles.Count > 0)
        {
            int first = target.VertexCount;
            Span<int> remap = rejected == null ? default : new int[points.Length];
            int next = 0;
            for (int i = 0; i < rings.Length; i++)
            {
                if (rejected != null)
                {
                    if (rejected[i]) continue;
                    foreach (int index in loops[i]) remap[index] = next++;
                }
                AddRing(rings[i]);
            }
            foreach (var (a, b, c) in CollectionsMarshal.AsSpan(triangles))
                coveredArea += AddTriangle(points, first, a, b, c, remap);
        }
        // Without holes, more area than the outline is a fold of a polygon that is not quite planar (the dense polygons of a curved
        // surface), which still covers the face.
        double tolerance = 1e-6 * outerArea + 1e-12;
        return rejected == null && coveredArea >= expectedArea - tolerance && (rings.Length == 1 || coveredArea <= expectedArea + tolerance);
    }

    /// <summary>The vertices and triangles of one material.</summary>
    internal sealed class MeshBuilder(int materialId)
    {
        private readonly List<double> _positions = [];
        private readonly List<double> _normals = [];

        public List<int> Indices { get; } = [];

        public int VertexCount => _positions.Count / 3;

        internal void Reset(int material)
        {
            materialId = material;
            _positions.Clear();
            _normals.Clear();
            Indices.Clear();
        }

        public void AddVertex(double[] point, double nx, double ny, double nz)
        {
            _positions.Add(point[0]); _positions.Add(point[1]); _positions.Add(point[2]);
            _normals.Add(nx); _normals.Add(ny); _normals.Add(nz);
        }

        public void AddTriangle(int a, int b, int c)
        {
            Indices.Add(a); Indices.Add(b); Indices.Add(c);
        }

        public TriangleMesh ToMesh() => new()
        {
            Positions = _positions.ToArray(),
            Indices = Indices.ToArray(),
            Normals = _normals.ToArray(),
            MaterialId = materialId,
        };
    }
}

/// <summary>The meshes of the shape of a family in one of its types.</summary>
/// <param name="Elements">The elements of the shape in document order, those the type hides without geometry; null for a
/// type that is not computed.</param>
/// <param name="Refusal">Why the type is not computed; null for one that is.</param>
public sealed record RvtFamilyTypeMeshes(IReadOnlyList<ElementMesh>? Elements, RvtFamilyRefusal? Refusal);

/// <summary>What a page needs to compute the types of a family itself, so that it does not hold the meshes of every type.
/// The script <see cref="Script"/> assigns <c>globalThis.familyTypeProgram</c>: called with <see cref="Data"/> it gives a
/// promise of <c>{ count, compute(index) }</c>, and <c>compute</c> gives either <c>{ elements: [{ id, meshes: [{ material, positions,
/// normals, indices }] }] }</c> — the elements of the shape in document order, a mesh for each material (its Revit id, 0 for
/// none) — or <c>{ refusal: { code, detail } }</c>.</summary>
/// <param name="Data">What the script reads about the family; null when no type of it is computed.</param>
/// <param name="ElementIds">The elements of the shape, by element key.</param>
/// <param name="MaterialIds">The materials a mesh of the types can have, by Revit id.</param>
/// <param name="Refusal">Why no type of the family is computed; null with <see cref="Data"/>.</param>
public sealed record RvtFamilyTypeProgram(string? Data, IReadOnlyList<int> ElementIds, IReadOnlyList<int> MaterialIds,
    RvtFamilyRefusal? Refusal)
{
    /// <summary>The script that computes the types; the same for every family. It holds no <c>&lt;!--</c>.</summary>
    public static string Script => FamilyTypeProgram.Script;
}
