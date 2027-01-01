# Public API

The `RvtIO` package is the supported surface listed here. Everything else (parsers, geometry carriers, schema classes,
census types, the stream decoders) is `internal`; it can change in any release and is visible only to the test and tool
projects through `InternalsVisibleTo`.

## Reading a file

| Type | Use |
|---|---|
| `RvtDocument` | Opens a file (`Open`) or a readable, seekable stream (`OpenStream`), saves a verified lossless copy (`SaveAs`), and gives the elements, project information, file metadata and category lookups. `FamilyOwnerId` is the id of the family that owns a family document, null for a project. `FamilyTypes` lists the types of such a family as its records store them, null for a family that stores none; `FamilyTypesError` says why a stored table was not read. `FamilyCatalogTypes` lists the types of the rows of the type catalogue given in `RvtReaderOptions.FamilyTypeCatalog` (see [type catalogues](scene.md#type-catalogues)), and `FamilyCatalogError` says why a catalogue was not read as a whole. A document opened from a stream has no `SourcePath`: `SaveAs` throws `InvalidOperationException`, and printing cannot read the images it takes from the file (the title block logo and the picture of a rendering view). |
| `RvtFamilyRefusal` | Why a type of a family has no geometry: a stable `Code` and the `Detail` it names. The `RvtIO.Scene` package lists the types of a scene with their value texts (`RvtSceneResult.FamilyTypes`, see [the scene mapping](scene.md#families)). |
| `RvtFamilyTypes`, `RvtFamilyType` | The types of the family of a family document: `CurrentIndex` is the type the file was saved at, and each type has its stored name (blank for the type Revit keeps for a family without named types) and the parameter values it stores, in Revit's internal units. A parameter of the family carries its name, the key of its definition element, its storage type and, for a number, its spec and display unit. A built-in parameter has a value only when its kind is established (the family width and height and the built-in fields the writer edits); any other is listed without one. A definition that is not read exactly keeps only its id. |
| `RvtFileReader` | Lower level read that returns the `RevitFileInfo` behind a document (`Read`, `ReadStream`), or reads only container metadata without opening `Partitions/*` or decoding geometry (`ReadMetadata`, `ReadMetadataStream`). `Read` and `ReadMetadata` take a path and `ReadStream` / `ReadMetadataStream` read from the beginning of a readable, seekable stream, whatever its position. The stream is only read: it is never written to, shortened or closed, also when it is writable. A failure of the stream itself is thrown as the stream threw it. |
| `RvtFileMetadataSummary`, `RvtMetadataOptions`, `RvtDocumentKind` | Lightweight container metadata summary returned by `ReadMetadata` / `ReadMetadataStream`: Revit version, build, file/template/backup kind (`.rvt`, `.rfa`, `.rte`, `.rft`), worksharing and cloud state, available save fields, aligned `FileMetadata` / `ProjectInfo` / `TransmissionData`, and optional personal-data redaction (`RedactPersonalData` / `Redact`). |
| `RvtReaderOptions` | Options of a read, including `DiagnosticOutput`, `Progress` (see below), `ResolveCurrentCopies` (keeps only the current copy of an element that several partition streams hold; default true, set it to false to decode every copy), `ReleasePartitions` (drops the decompressed partition streams before the model is built, for a caller that keeps only the result; the model is the same and the read needs less memory; a file whose own class schema cannot be read keeps its streams, and of a file read by its own class schema the streams of the file itself go once its element records are read; the decoded geometry blocks and per-element tables of the reader go as soon as the elements are built; where `ProjectElementsOnly` leaves records unbuilt, what the reader holds for them goes as well), `ProjectElementsOnly` (builds the elements of the element table that are no content of a loaded family's document, the definitions that exist as a geometry block alone, and of the rest only what a built element refers to, and decodes no geometry for what is not built; the rest is the content of the loaded families' documents, which a file of Revit 2022 holds as records outside the table and as elements of the table whose record names their family, most of the elements and of the memory of a large read; a family listing its own content is no reference to it, the content of a family modelled in place is built as before, and an element of the table that is not built stays as an element without category or geometry; a value a rule derives from all the elements is then derived from the built ones; applies when the element table was read exactly; it has no effect on a family document, whose elements are the content of its family; default false, `RvtSceneReader.Read(path)` and `ReadStream` set it), `DetailLevelQuantities` (the measures of doors, windows and structural columns at the Coarse and Medium detail levels, which only the IFC export reads; default true, a scene read turns it off and then also drops the decoded geometry blocks before the finalization passes), `PlacedFacesOnDemand` (an element whose geometry is exactly its symbols placed, an instance of a family, does not keep the placed faces, and `GeometryData.Faces` builds the same faces when it is first read; for a consumer that draws an instance from its symbol and its placement; default false, a scene read sets it), `ShareEqualVertices` (the vertices of one geometry block that are equal bit for bit are one array shared by its faces; coordinates, faces and vertex lists are the same; for a consumer that only reads the geometry, because writing into a vertex in place then moves it in every face that shares it; default false, a scene read sets it), `UndrawnFacesOnDemand` (an element that a mesh extraction never draws and that no element which may be drawn places whole does not keep the faces of its own geometry block, when the block is faces alone and small beside them and the element is not a wall, a floor, a curtain panel or a mullion; `GeometryData.Faces` decodes the block again from a copy of its bytes and builds the same faces when it is first read; with `DetailLevelQuantities` off a block that no placement reads gives its faces up inside the read itself, which lowers its peak memory; with `PlacedFacesOnDemand` on as well such an element gives up the faces of the symbols it places also where they were cut to its bounding box; default false, a scene read sets it), `FineCircularEdges` (the circular edge where a cylinder meets a plane square to its axis keeps the points the file stores, where the default samples it as Revit's low detail level does; more faces; for a consumer that shows the geometry and does not export it; default false, `RvtSceneOptions.FineCircularEdges` sets it for a scene read), `FamilyTypeCatalog` (the bytes of the type catalogue of a family file, the .txt of the same name; its rows are read beside the stored types, which stay as without it; see [type catalogues](scene.md#type-catalogues); null, the default, for none; `RvtSceneOptions.FamilyTypeCatalog` sets it for a scene read), `RaiseLimits` and `Diagnostics`. `RevitLocalizationDirectory` is `[Obsolete]` and ignored: the texts are built in. |
| `RvtReadDiagnostics`, `StreamRecord`, `ReaderLimitHit` | What a read collects when `RvtReaderOptions.Diagnostics` is set: the partition and metadata streams read (stored and inflated byte sizes and member decode counts) and the streams cut by a limit. |
| `RvtReadProgress` | File-reading updates delivered through `RvtReaderOptions.Progress`. |
| `ExportReport`, `SkipLog`, `GeometryQualityClass`, `ElementGeometryQuality` | The machine-readable report of a run (`ToJson`), the per-element geometry quality classification and totals, and the elements an export left out; see [the export report](export-report.md). |
| `RvtExitCodes`, `RvtInputException`, `RvtLimitException`, `RvtContainerCheck` | The exit codes 0 to 4 and 6 of the command line tool (code 5 is returned by `downgrade` and `save-as` when refused), the exceptions `RvtFileReader.Read` and `ReadStream` throw for input they cannot read (`ReadStream` also throws `ArgumentNullException` and `ArgumentException` for a missing, unreadable or non-seekable stream), and the check that raises them. |
| `FilteredElementCollector` | Query over the elements of a document (`OfCategory`, `WhereElementIsNotElementType`, `Where`, ...). |
| `RvtRevisionDiffer`, `RvtDiffOptions`, `RvtRevisionDiffResult` | `RvtIO.Diff`: compares two RVT files or opened `RvtDocument` revisions by persistent `UniqueId`, reporting additions, removals, parameter/type/placement/geometry/relationship/link changes, affected-instance impacts, ambiguous matches, and partial-decode gaps as deterministic JSON. See [revision comparison](diff.md). |
| `BuildingStoreyCatalog`, `BuildingStorey` | `RvtDocument.GetBuildingStoreyCatalog()` lists native project building storeys in order of elevation and Revit ID. Each storey carries its ID, name and resolved elevation in internal feet. `GetStoreyId(elementId)` uses the current IFC storey rules and returns null for an unknown element or one assigned to the building itself. Obtain a new catalog after editing levels. |
| `GridAxis` | `RvtDocument.GetGridAxes()` lists decoded project axes in Revit ID order. A circular or multi-segment axis has ordered analytic segments. `GridAxis.Tessellate(maxErrorFeet)` returns path points in internal feet. |

`RvtReaderOptions.Progress` observes one `RvtFileReader.Read` or `ReadStream`. The reader calls `IProgress<RvtReadProgress>.Report`
synchronously on the thread that calls `Read` or `ReadStream`, one call at a time and in phase order, and does not catch an exception the
observer throws: it ends the read and reaches the caller as it was thrown, so an observer can cancel by throwing.
The standard `Progress<T>` does not give these guarantees: it posts each update to the `SynchronizationContext` it captured
when it was created, or to the thread pool when there is none, so its handler can run after `Read` or `ReadStream` has returned and, on the
thread pool, out of order. Implement `IProgress<RvtReadProgress>` to receive the updates in order on the reading thread.

The phases are `metadata`, `partitions`, `class-schema`, `element-records`, `element-blocks`,
`parameter-stream`, `recover-geometry`, `element-properties`, `build-model`, `finalize-model` and `complete`, and a read
reports them in this order and never returns to an earlier phase. A file can skip phases it does not need.
`class-schema` covers reading the file's own class schema, its element table records and the episode table.
`Completed` and `Total` count partition streams (`partitions`), block scan
passes (`element-blocks`) or decoded stream bytes (`parameter-stream`). `Completed` does not decrease within a phase.
A zero total means the reader has no work count for that update. A second `metadata` update carries `Elements`, the number of
elements in the file's element table, as soon as the table is read. Counts describe units within one phase. `complete`
(1 of 1) is the last update of a read.

`CompactJsonExporter.Export` passes `Progress` to its first read only. The second read of a wide-layout file uses
the file's schema to measure solids and curves. It reports one `quantities` update after the first read's `complete`.
The JSON writer prepares properties in bounded parallel batches for large models and writes rows in element ID order.

The reader reuses a family's local symbol geometry across its placements. Each placement retains its own transformed
coordinates. Parameters can share immutable definition metadata internally and materialize their own mutable
`Definition` on access.

## Model

`Element`, `Parameter`, `Definition`, `ParameterDefinition`, `StorageType`, `RevitFileInfo`, `FileMetadata`, `ProjectInfo`,
`TransmissionInfo`, `ExternalFileRef`, `ClassSchema`, `ClassField`, `MaterialLayer` and the geometry types (`GeometryData`,
`GeoFace`, `GeoEdge`, `GeoSolid`, `GeoBrepSolid`, `GeoOpening`, `GeoInstance`, `LocationCurve`, `DimensionData`,
`InstanceTransform`) are the data a read returns. `GeoBrepSolid.FaceIndices` is a `FaceIndexList` (read and change it like a
`List<int>`; a run of faces is kept as its first index and length) and `GeoInstance.Transform` is a `PlacementMatrix` (the 12
numbers of the placement, never changed, shared by instances at the same place; `ToArray()` gives a copy to change, `With`
gives the placement with one number replaced); `LocationCurve.Direction` is a `DirectionVector` (the three numbers of the direction, never
changed, shared by curves that run the same way, with the same `ToArray()` and `With`). `ParameterListConverter` is the `System.Text.Json` converter that writes
the parameter lists of a `RevitFileInfo`: full JSON keeps every `Parameter` entry (`Parameter.HasValue` is `Value != null`),
including default slots synthesized for API parity, while `CompactJsonExporter`, `IfcExporter` and `RvtSceneReader` leave out
parameters that carry no value in Revit (`Parameter.HasRevitValue` is `false` for `Double` with `|v| >= 1e29` or non-finite,
unresolved `ElementId` sentinels `-1`, uninitialized `0` without a resolved id-0 target, or non-positive pointers on unhosted host-id parameters, `-1` placeholders on
non-integer built-in parameters, unstored reader placeholders and `Parameter.IsApproximate` estimates; stored `0`, `0.0`,
`false`, `""`, valid resolved id-0 references such as project phase `0`, and valid negative `ElementId` option or category values are kept).

Compact JSON formats numeric user parameters using the specification's document format options, unit conversion,
accuracy, symbol and suppression settings. If the document settings, specification's format or required unit/symbol
data cannot be recovered, the numeric property is omitted. This does not change raw parameter values in full JSON.
An unavailable format does not mean zero or an unset value: a stored zero is formatted normally when its format is
known, while a known unset bound user parameter is written as an empty string. A missing family value record is omitted.

`Element.ExtensibleStorage` gives the public Extensible Storage entities decoded from the element's own cell, including
files with 32-bit element IDs. Full JSON includes the same data. Each entity has a schema GUID, a schema name and a field dictionary.
Values can include nested entities, arrays, or maps represented as lists of key/value pairs. Integers outside the exact
JavaScript integer range are decimal strings. An entity is omitted if any of its values cannot be recovered completely.
The field dictionary is separate from Revit's normal parameter list.

`RevitFileInfo.EmbeddedFamilyExtensibleStorage` lists the same data for elements in loaded family documents.
Each entry identifies its owner by the saved content-key GUID and the exact decimal element ID in that block.
Element ID fields inside an entity use the IDs saved in that document. Opening an RFA directly exposes its own data through
`Element.ExtensibleStorage`.

`Element.BoundingBox` is the axis-aligned outline stored in the element header, as the Revit API bounding box (null for elements with no stored outline, such as grids and levels). The tight box of the decoded geometry is `Element.Geometry.BoundingBox`; before 0.3.0 `Element.BoundingBox` held that decoded value, which also changes the result of `FilteredElementCollector.WhereBoundingBoxIsNotNull`.

`Element.ViewportViewId` and `Element.ViewportOffset` are the view a viewport displays and the offset of that view
on the sheet (feet), decoded from the viewport's own block.

`Element.Text`, `Element.TextPosition` and `Element.TextFontSizePoints` are the plain text of a text note, the
position the file stores for it (feet) and the font size its RTF declares; they are null for every other element.

`Element.ViewportScale` is the view scale (the denominator) decoded from a viewport record; `Element.ViewportViewId` and `Element.ViewportOffset` are what that record places on the sheet. `Element.ViewCrop` is the crop frame of a view (origin, right/up/look axes, rectangle in view feet, on/off): the bounded space of its viewer record, joined through the stored viewed element id; `SheetComposer.TryCropFrame` maps it onto the sheet, and `SheetComposer.ViewBasisMatches` checks the collection used the view's own axes. `Element.OwnerViewId` is the stored `m_ownerDBViewId` of the element: the view or sheet whose annotations and view-specific graphics hold it (a text note on a sheet names the sheet), null when no view owns it. `SheetCatalog` uses it for the elements a sheet owns.

In a non-workshared Revit 2027 file, the default workset is represented by 0 in `Element.WorksetId`
and by -1 in the built-in `ELEM_PARTITION_PARAM` value. A property set element has a `WorksetId`
and omits `ELEM_PARTITION_PARAM` in these files. The schema-driven reader uses the stored header
category for Revit 2027 elements with a decoded category.

For Revit 2027, the reader follows the stored links from stair runs and landings to their stair's
type. Elevation views without a direct type use their linked elevation marker's type when the
view and arrow point to each other.

The Revit 2027 reader recovers the `Type Name` of tile patterns from the owned pattern and
uses the built-in English labels for conceptual constructions, site data and internal stair symbols.
It derives `Area` in square feet from the linked filled-region sketch when it contains one closed
line loop and `Volume` in cubic feet from the stored dimensions and drive line of a straight
rectangular duct.
For supported Revit 2027 categories the reader also measures closed bodies from the project's
saved geometry, including geometry reused at rigid placements. Mullion and lighting fixture area is
half the summed solid surface area. Lighting fixture quantities include the closed bodies saved for
different viewing directions at Coarse detail. Curtain panel area is the largest planar face.
Straight basic wall area is the larger net area of its two finish sides. Straight curtain wall
area comes from the stored closed wall profile.

The reader integrates supported circular and straight profiles of revolution along the saved trim
loops. Pipe fitting volume uses the detailed solids and excludes coarse proxies when their complete
source faces are reused. Supported MEP center lines get quantities from their linked physical owner.

The reader measures horizontal floors, ceilings, and foundations at their saved cap faces, with trim
loops applied. Door area uses the coarse source bodies for ordinary wall-hosted doors and the opening
spanned by the rectangular leaves for curtain wall doors. For 2D components the reader measures the
filled faces of the instance's geometry symbol, including stretched variants. Filled regions use the
area of their own loops.

Duct fitting volume integrates ruled faces with a collapsed end and excludes complete reused coarse
bodies. For the supported trimmed structural framing, volume uses the closed body retained by the cut.
For supported single-body masses, area comes from matching horizontal caps or from the planar faces
of a body with a horizontal base and no horizontal top.

The schema-driven reader uses the owned compound structure of host types to populate `Element.Layers` in stored
order. It also resolves `Element.TypeId` for decoded reinforcement when the stored target is a rebar bar type.

## Built-in identifiers

`BuiltInCategory`, `BuiltInParameter`, `BuiltInParameterGroup`, `ParameterType`, `UnitType`, `DisplayUnitType`,
`UnitSymbolType`, `UnitGroup`, `MEPSystemClassification`, `FlowDirectionType`, `PipeFlowConfigurationType` and their
extension and label helpers carry the ids and names stored in the file format.

## Export

| Type | Use |
|---|---|
| `IfcExporter` | Writes IFC from a `RevitFileInfo` (`Export`). Accepts an optional unified `IfcExportConfiguration` (`Configuration` property or constructor). Properties: `Schema`, `ModelView`, `Profile`, `BaseQuantities`, `OpeningQuantitiesSwapped` (true writes the legacy Width and Height of door and window openings; default false), `OpeningQuantitiesInHostAxes` (the opposite of it, kept for compatibility), `ExportPhaseId`, `ExportAllPhases`, `RoomExportPhaseId`, `ExportRoomsOfAllPhases`, `ExportRoomsAsSpaces`, `RevitParameterGroups`, `LengthUnit`, `Timestamp`, `SkipLog`, `ExportedProducts`, `ExportedElementQualities`, `DiagnosticOutput`. |
| `IfcSchema` | Target IFC release: `Ifc2x3` (`IFC2X3`, the default) or `Ifc4` (`IFC4`, ISO 16739-1:2018 / ADD2 TC1), independent of `IfcProfile`. |
| `IfcModelView` | Model View Definition (`FILE_DESCRIPTION`): `Default`, `CoordinationView`, `CoordinationView20` (`IFC2X3`), `ReferenceView12` (IFC4 default), `DesignTransferView10` (`IFC4`). |
| `IfcExportConfiguration`, `IfcExportPresetKind` | Unified JSON-serializable export configuration shared by the library and CLI, named presets (`FromPreset`), `Merge`, `Resolve`, `Validate`, and `IfcExportCapabilities.All`. See [IFC export and configuration](ifc-export.md). |
| `IfcProfile` | `Legacy` or `Current` (the default) output profile, independent of schema and MVD. |
| `IfcUnitFamily` | Set `IfcExporter.LengthUnit` to `Millimetre`, `Centimetre`, `Metre`, `Inch` or `Foot`. `Centimetre` and `Inch` are explicit overrides only. `Inch` declares inch-based area and volume units; `Centimetre` declares the length as `CENTI` `METRE` and the area and volume as the conversion-based units `SQUARE CENTIMETRE` (factor 0.0001) and `CUBIC CENTIMETRE` (factor 0.000001) of the square and cubic metre, and writes square and cubic centimetres. Without an override, the current profile maps the stored project format to millimetres, metres or feet as before; the legacy profile defaults to millimetres. |
| `CompactJsonExporter` | `Export(rvtPath, outputPath, readerOptions, options)` reads a file and writes the compact JSON. |
| `CompactJsonExportOptions` | `JsonClassNamePrefix`: text put in front of every class name in the `name` field. |
| `GlbExporter`, `GlbExportOptions`, `GlbExportResult` | `RvtIO.Gltf`: reads a Revit file or uses an opened `RvtDocument` / `MeshSet` (`ElementMeshes`) and writes a binary glTF 2.0 (`.glb`) asset in Y-up metres with shared symbol meshes, linear PBR materials, and element/material metadata in `extras`. See [GLB export](glb-export.md). |

**Compact JSON unit policy.** `IfcExporter.LengthUnit` and `--ifc-length-unit` never affect JSON. Any future compact JSON
override must be a separate opt-in setting. Convert only values with a resolved length, area or volume specification
from their raw stored value and identify the resulting unit; do not parse or relabel the project's formatted strings.
Values with unknown specs or no stored value keep their existing behavior. Other specs and full JSON are out of scope.
No compact JSON override is implemented.

## Sheets and viewports

| Type | Use |
|---|---|
| `SheetCatalog` | `Extract(document)` (or a `RevitFileInfo`) returns the sheets of the file, the viewports placed on them and the limits of this release: `Sheets`, `Viewports` and `Issues`. Nothing is read from the file again. |
| `SheetRecord` | A sheet: `ElementId`, `SourceElementId`, `OwnedElementSourceIds`, `Number`, `Name`, `IssueDate`, `Scale`, `DrawnBy`, `DesignedBy`, `CheckedBy`, `ApprovedBy`, `ViewportIds`, `OwnedElementIds`, `Parameters` (text/whole-number project/shared params; Yes/No params read as `Yes`/`No`) and `YesNoParameters` (their names). |
| `ViewportRecord` | A placed view: `ElementId`, `SourceElementId`, `SheetId`, `SourceSheetId` and `DetailNumber`; `DisplayedViewId` is null until the viewer element is decoded. |
| `SheetIssue`, `SheetIssueKind` | What this release does not decode: page size, view placement, displayed view, view content and crop region. |
| `SheetFilter` | A `--where` filter (`NAME=VALUE`, `!=`, `~`, `*`/`?` wildcards; `true`/`false`/`1`/`0` aliases apply only to Yes/No params); `SheetCatalog.FromFiltered` keeps matching sheets. |

See [sheets and viewports](sheets.md) for what is decoded, what the limits are and why no page coordinate is exposed yet.

## Printing

| Type | Use |
|---|---|
| `PlanPrinter` | `Levels(document)` lists the printable levels. `Render(document, levelId, scale, options)` returns a `PdfDocument` with the plan of one level, including walls with their stored width, column footprints, and clipped grids. `RenderSvg(document, ...)` returns the same level plan as SVG text. `WriteSvg(document, output, ...)` writes it as UTF-8 to a stream. |
| `PlanPrintOptions` | `PaperSize` (null picks the smallest paper that holds the drawing), `MarginMillimetres`, `FallbackWallWidthMillimetres`, `DrawFrame`. |
| `PlanLevel`, `PlanView` | A printable level (id, name, elevation) and a printable plan view (id, name, level, scale); `SourceElementId` and `PlanView.SourceLevelId` hold renumbered 64-bit Revit ids. |
| `ViewPrinter` | `Render(document, viewIds, options)` prints views into one PDF document, one page per view: a plan, an elevation or a section (`PlanPrinter.Views`, `ElevationPrinter.Views`), a 3D view (an isometric massing page) and a rendering (its image page). `OtherViews(document)` lists the 3D views and the renderings. |
| `ElevationPrinter` | `Views(document)` lists the elevations and the building sections (North, South, East, West, Section, Stair Section) with their scale; `Collect(document, direction, stairsOnly, planeView)` projects the model faces on the plane of the view when the reader decoded it (a section is cut at that plane: the geometry in front of it is removed and the crossing polygons are clipped) or on the plane of the direction taken from the name; a stair section projects the stairs alone. `DrawContent` writes them. |
| `ElevationView` | An elevation view: id, name, direction (north, south, east, west, section, iso), scale and `SourceElementId`. |
| `SheetComposer` | `Sheets(document)` lists the numbered sheets with the page their title block spans; `Render(document, sheetId, options)` and `RenderSheets` compose pages: each placed viewport draws its plan at the stored offset and view scale, labelled with the view name and scale, and the sheet's own text notes are written. |
| `SheetComposeOptions` | `PaperSize` (null takes the title block extent, snapped to A4-A0), `DrawViewLabels`, `DrawRoomLegend` (the room legend under a plan), `ViewMarginMillimetres`, `DrawPageFrame` (the page border and the sheet number and name at its lower right), `ViewportImages` (optional rendered images keyed by viewport element id). |
| `SheetViewportImage` | An `IPdfImage` and its bounds in millimetres from the sheet's lower left. The viewport must belong to a selected sheet. Coordinates and dimensions must be finite, and both dimensions must be positive. `SheetComposer.RenderSheets` throws `ArgumentException` for an entry that is not a viewport of the selected sheets, has no image, or breaks the bounds rules. |
| `ComposedSheet` | A composed sheet: id, number, name, page, placed viewport count, text count and `SourceElementId`. |
| `SheetPrinter` | `Sheets(document)` lists the sheets with page-sized decoded linework; `Render(document, sheetId, options)` and `RenderSheets` print one page per sheet from the lines the sheet owns, on the paper the linework spans. |
| `SheetPrintOptions` | `PaperSize` (null uses the linework extent, snapped to A4-A0), `MarginMillimetres`, `PaperToleranceMillimetres`, `DrawSheetFields`. |
| `PrintableSheet` | A printable sheet: id, number, name, linework extent, curve and text counts, and `SourceElementId`. |

See [printing a plan](printing.md) for what is drawn, what is not, and the roadmap to sheet printing.

## PDF output

| Type | Use |
|---|---|
| `PdfDocument` | `AddPage(size)` and `Save(path | stream)`; writes PDF 1.4 with vector lines, polygons, rectangles and text, without a third-party library. |
| `PdfPage` | `DrawLine`, `DrawPolyline`, `DrawRectangle`, `DrawText` and `DrawImage` in millimetres from the lower-left corner, y up; `OutlineTitle` puts the page in the document outline (one bookmark per titled page, used for sheet numbers). |
| `IPdfImage`, `PdfRasterImage`, `PdfJpegImage` | An image the writer embeds: RGB pixels (`PdfRasterImage`, Flate) or a JPEG as it is (`PdfJpegImage`, DCTDecode, size and components read from its header). |
| `PdfPageSize` | Paper sizes A4 to A0 in millimetres, `Landscape` for the turned page. |
| `PdfTextAlignment` | `Left`, `Center`, `Right`: where the text anchor sits. |
| `PdfTrueTypeFont` | A TrueType font parsed for embedding (`UnitsPerEm`, `GlyphOf`, `AdvanceOf`), drawn as a Type0 font with Identity-H encoding and a ToUnicode map, so text in the scripts it covers (Cyrillic included) is real, selectable PDF text. |
| `PdfFonts` | `TryFind` returns the font for the text of a print: the first supported file in the folders `RVTIO_FONTS` names, or else the bundled Liberation Sans, for which `path` is null. It always returns a font and never reads the fonts installed on the machine. |

Without `PdfDocument.Font` the writer uses the standard Helvetica font, which holds printable ASCII only, and a text with
another character is refused. With it, every text is written with the embedded font.

## Triangle meshes

| Type | Use |
|---|---|
| `ElementMeshes` | `Extract(document, options)` returns the triangle meshes of the drawable model elements of an opened `RvtDocument`, from the geometry the document already holds (the file is not read again). Coordinates are in feet, in the coordinates of the document (Revit internal coordinates, Z up). `ComputeFamilyType(document, typeIndex)` returns the shape of a family file in one of the types of `RvtDocument.FamilyTypes`, computed from the relations of the family; see [the scene mapping](scene.md#families) for what is computed and for the refusal codes. It throws `ArgumentOutOfRangeException` for a document without a type of that index. `ComputeCatalogType(document, rowIndex)` does the same for a row of `RvtDocument.FamilyCatalogTypes`, and `BuildCatalogTypeProgram(document, rowIndexes, unitsPerFoot)` is `BuildFamilyTypeProgram` for rows. |
| `RvtFamilyTypeMeshes` | What `ComputeFamilyType` returns: `Elements`, one `ElementMesh` per form of the family in document order (a form the type hides has no meshes), or null with the `Refusal` that says why the type is not computed. |
| `ElementMeshOptions` | `UseSymbolPlacements` (default true): an element that is exactly its family symbols placed rigidly is returned as placements of shared symbol meshes; false gives every element its own triangles. `IncludeModelLinesAndReinforcement` (default false) adds straight model lines and triangulated reinforcement where decoded bar paths supply the geometry. `IncludeReinforcementMeshes` (default false) adds that reinforcement without any lines. With either a reinforcement element without bars to draw is listed without geometry. |
| `MeshSet` | `Elements` (one `ElementMesh` per drawable element, in document order), `Symbols` (symbol element id to its triangle meshes in the frame of the family, only for placed symbols), `GeometryUndecoded` (a file whose own class schema could not be read: its elements are listed as `Undecoded`) and `FamilyGaps` (a family file only: why its shape at the saved type is incomplete, as the codes `void`, `visibility`, `missing-geometry`, `unknown-geometry` and `owner`). For a family document, `Elements` holds the forms and nested families of its shape; one hidden by the saved type has neither meshes nor placements. |
| `ElementMesh` | `ElementId`, `Meshes` (the element's own triangles, one mesh per material), `Placements`, `Coverage`, `UntriangulatedFaces` and optional `Line` endpoints in feet. |
| `TriangleMesh` | `Positions` (x, y, z per vertex), `Indices` (three per triangle, counter-clockwise around the normals), `Normals` (one unit normal per vertex, flat per face: vertices are not shared between faces) and `MaterialId` (the material element id, 0 for none). |
| `SymbolPlacement`, `MeshTransform`, `MeshVector` | A symbol id with its transform. `MeshTransform` maps a family point p to `Origin + BasisX * p.X + BasisY * p.Y + BasisZ * p.Z`; the basis vectors are the columns of the row-major 3x3 matrix of `GeoInstance.Transform` (`BasisX = (t[0], t[3], t[6])`, `Origin = (t[9], t[10], t[11])`, see `FromRowMajor`). A negative `Determinant` is a mirror image. |
| `MeshCoverage` | `Complete`, `Partial` (some faces did not triangulate, a placed symbol or a symbol nested in one has no geometry, or a Geometry node that Revit exports has no decoded polygon), `BoxSubstitute` (a symbol placed at a rescaled placement was replaced by its box), `NoGeometry` (a geometry record with nothing to draw) and `Undecoded`. |

A placement is given only when it is shown that the element is exactly its symbols placed: the element's geometry record holds
no face of its own, the tight box of the element cut nothing off the placed symbols, every symbol resolved, no box was put in
the place of a component, and every transform is rigid (orthonormal, determinant 1 or -1). Any other element, a cut or clipped
instance included, gets its own triangles. The shared symbol triangles keep the winding of the family: a consumer that culls back
faces reverses the winding of a placement with a negative determinant. The own triangles of an element, those of a mirrored
instance included, are wound around the normals of their faces.

The drawable elements follow a subset of the product rules of the current IFC profile, including exclusion of topography stored
in model-group definitions. `ElementMeshes` documents these rules, its material and hidden Geometry node handling, and IFC
rules specific to export, such as the export flag and assembly of the site. Curved surfaces are the dense polygons the reader
decodes for them.

## Writing and save-as

| Type | Use |
|---|---|
| `RvtWriter` | Inspects write capabilities (`InspectCapabilities`), writes lossless copies (`SaveAs`), and persists targeted stream and partition-record edits (`Rewrite`). For supported parameters in local Revit 2020–2027 files it provides single assignments (`SetParameter`, `SetFamilyParameter`) and atomic batches (`SetParameters`, `SetFamilyParameters`). `SwapSharedParameters` gives shared parameters a new GUID, name and description (see [shared parameter swap](shared-parameter-swap.md)). See [writing and save-as](writing.md) for edit records, `long` IDs and supported clears. |
| `RvtWriteCapabilities`, `RvtOperationSupport`, `RvtFileKind`, `RvtWriteOperation` | Capability classification by file kind (`Project`, `Family`), release (`2020` to `2027`), element ID width (`4` or `8` bytes), worksharing/cloud flags, and operation (`SaveAs`, `PagedStreamRewrite`, `PartitionRecordRewrite`). |
| `RvtWriteRequest`, `RvtPagedStreamEdit`, `RvtPartitionRecordEdit`, `RvtWriteResult` | Edit specifications for `Formats/Latest`, `Global/*`, and `Partitions/<n>` records, and the verified write summary. |
| `RvtParameterEdit`, `RvtFamilyParameterEdit` | One entry of a `SetParameters` batch: the element ID, parameter ID and value (`null` clears), or the family type name, parameter ID and value for `SetFamilyParameters`. |
| `RvtSharedParameterSwap` | One entry of a `SwapSharedParameters` batch: the model's GUID, the new GUID, name and description, and the data type and category the parameter must already have. |
| `RvtWriteRefusedException` | Thrown with a stable `Kind` code when a file state or edit request is outside the supported write scope. |

## Diagnostics

The library never writes to the console. A diagnostic message is written only when the caller gives a `TextWriter`:
`RvtReaderOptions.DiagnosticOutput` for a read (and for `CompactJsonExporter.Export`), `IfcExporter.DiagnosticOutput` (or the
constructor argument) for an IFC export. The default is `null`, which is silent. The writer is scoped to the call that
received it, so concurrent calls with different writers do not mix.

The `rvtio` command line tool sets the writer to standard error.
