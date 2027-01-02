# Scene adapter

`RvtIO.Scene` turns a Revit project read by RvtIO into a scene of the `IOScene` package: a `SceneDocument` with one
model, the drawable elements, their triangle meshes in metres, their names and parameters, the building storeys, and
the decoded grid axes. A viewer or another consumer of the scene reads it without knowing Revit. The scene itself is specified in the contract of the `IOScene`
repository (`docs/contract.md`), and the property keys it writes are registered there in `docs/keys.md`.

The adapter is a preview. It is published as the package `RvtIO.Scene` on each RvtIO release tag, depends on exactly
the same RvtIO version and needs IOScene 0.1.0 or a later 0.1 release.

## Usage

```csharp
using IOScene;
using RvtIO.Scene;

var result = RvtSceneReader.Read("project.rvt");
foreach (var diagnostic in result.Diagnostics)
    Console.WriteLine($"{diagnostic.Severity} {diagnostic.Code}: {diagnostic.Message}");
SceneJson.Save(result.Document, "project.ioscene.json");
```

`Read(path)` opens the file as the command line tool opens it for an IFC export (English system family
names, faces with distinct openings kept apart). `Read(document, options)` takes a document you opened yourself; it
needs `RvtSceneOptions.ModelKey`, because a document does not know its file name. `Read(document, meshes, options)` also
takes the meshes you extracted from that document yourself, for example with `ElementMeshes.Extract` and options of your
own. A file whose own class schema cannot be read has no geometry, and the result has the error `geometry-undecoded`.
`Read(path)` and `ReadStream(stream, options)` report the diagnostics of the read (`read-cut`, `failed-members`,
`recovered-members`, `unverified-members`, `stopped-early`), because they read the file themselves; if you open the document yourself, read
them from the `RvtReaderOptions.Diagnostics` you opened it with.

`ReadStream(stream, options)` reads from the beginning of a readable, seekable stream (whatever its position) with the same
reader options as `Read(path)`. It needs `RvtSceneOptions.ModelKey`, because a stream has no file name. The stream is only
read: the call never writes to it, shortens it or closes it, also when it is writable. A stream that is empty, is not a
compound file, or is cut or damaged is an `RvtInputException`, as for a path read; a failure of the stream itself (an `IOException`, a cancellation) reaches
you as the stream threw it, not as a damaged file. A null stream is an `ArgumentNullException`; an unreadable, non-seekable or
closed one is an `ArgumentException`.

Set `RvtSceneOptions.ReadSourceSceneGeometry` to read geometry using the file's class schema in either file-opening
overload. This skips conversion to the Revit 2022 layout. The default retains the existing conversion.

Set `RvtSceneOptions.ReadProgress` to observe the reader phases and work counts during `Read(path)`; it is the
`RvtReaderOptions.Progress` of that read (see [the public API](public-api.md)), including its guarantees on order and thread.
Pass an `IProgress<RvtReadProgress>` of your own when order matters, as `Progress<T>` can deliver updates late and out of order.
The final reader update, `complete`, marks the end of the file read. Mesh extraction and scene mapping follow it and report nothing.

Set `RvtSceneOptions.IncludeModelLinesAndReinforcement` to include straight model lines as line primitives and reinforcement with decoded bar paths as triangles. An arc has no line when the geometry is read from the source records (`RvtSceneOptions.ReadSourceSceneGeometry`). The native RVT-to-NWC tool enables this option.

Set `RvtSceneOptions.IncludeReinforcementMeshes` to include that reinforcement alone. It adds no lines, neither model lines nor the outlines of area reinforcement, so a scene of triangles stays one. A viewer that pages triangles sets it.

With either option a reinforcement element without bars to draw (area reinforcement, a fabric area, a fabric sheet, a bar whose path is not decoded) is listed without geometry. In a file of Revit 2022 the scene also draws the bars of area reinforcement that the host cuts into parts and those of sets whose bars vary in length.

Set `RvtSceneOptions.FineCircularEdges` to draw the circular edges of cylinders with the points the file stores. By default a circle
is sampled as Revit's low detail level samples it, about eight points for a pipe of the size of a hand, so the scene equals what the IFC
export builds; with the option the circle looks round and more triangles are built. A viewer of one family file sets it.

`RvtSceneResult` holds the `Document`, the `Diagnostics` and counts: elements, elements with geometry, elements by
coverage, geometries, instances and symbol placements. For a family file it also holds `FamilyTypes` (see
[Families](#families)).

### Command Line

You can also export a scene document directly using `rvtio` via `--scene <path>`:

```sh
rvtio project.rvt --scene project.scene.json
```

It can be combined with other outputs to export IFC, JSON, and scene JSON from a single read of the RVT file:

```sh
rvtio project.rvt --ifc project.ifc --compact-json project.compact.json --scene project.scene.json
```

## What the scene holds

| Scene | From |
|---|---|
| `SceneModel.Key` | `RvtSceneOptions.ModelKey`, else, for `Read(path)`, the file name without its directory (`project.rvt`). `ReadStream` and the document overloads need `ModelKey`: a stream or a document has no file name. This derivation does not change. |
| `SceneModel` | `SourceFormat` `rvt`, `SourceLengthUnit` `ft`, `Producer` `RvtIO.Scene <version>`. |
| `SceneGridSystem`, `SceneGridLine` | One grid system named `Grids` when the model has decoded axes. Standalone straight axes use the element name and endpoints of the location curve, converted from feet to metres in the document's internal coordinates. Elevation is the start point's Z. |
| `SceneGridPath` | One path and datum label per standalone circular arc or complete multi-segment grid. Points follow the stored segment order at model Z=0, as in Revit's grid curves. Arcs are sampled with at most 1 mm of chord error. Viewers place the label only at the two outer endpoints. |
| `SceneLevel` | Project levels marked as building storeys, ordered by elevation and Revit element ID. Names and resolved elevations, including elevations inferred by the reader, use the same level selection as IFC. Elevations are written in metres. |
| `SceneElement.LevelId` | The building-storey assignment from `RvtDocument.GetBuildingStoreyCatalog()`, using the current IFC rules for stored level references and geometry fallback. Assignments to the building itself leave this field empty. The scene assigns a storey to each drawable element independently of IFC product aggregation. |
| `SceneElement` | One per drawable element of `ElementMeshes.Extract` (the elements the IFC export would consider products, see the remarks of `ElementMeshes`). `Id` is the element id. |
| `SourceId` | The Revit `UniqueId`. This derivation does not change; a golden test pins it on a fixture file. |
| `IfcGuid` | The GlobalId Revit's IFC export gives the element. A valid built-in IfcGUID parameter (`IFC_GUID`) takes precedence. Otherwise the episode GUID has its last 64 bits XORed with the original element ID from the `UniqueId` suffix, then is encoded as a 22-character IFC GlobalId. |
| `Name`, `Category`, `TypeName` | `Element.Name`, else the name of the type the element stores; the English name of the built-in category of the element header (else of `Element.CategoryId`, else `Element.Category`); the name of the type element. A reinforcing bar has the name of its stored bar type as both. |
| `SceneGeometry`, `SceneInstance` | A symbol placed whole is one geometry per mesh in the frame of its family, and each placement is one instance per mesh with the placement's transform. A mirrored placement keeps its transform as it is: the winding of the triangles is not changed. A mesh of an element's own is a geometry used once, with vertices relative to the lowest corner of the element's meshes, which is the translation of its instances. All lengths are feet x 0.3048, in the internal coordinates of the document, Z up. |
| `SceneMaterial` | One per material element that a mesh uses: its name and its colour (`MATERIAL_PARAM_COLOR`, alpha from `MATERIAL_PARAM_TRANSPARENCY`), else a neutral grey. |
| `ScenePropertySet` | `revit:instance`: the parameters of the element. `revit:type`: the parameters of its type, one set shared by every element of the type. A parameter that carries no value in Revit (`!parameter.HasRevitValue`, covering unset sentinels such as `Double` `>= 1e29`, `ElementId` `-1` or uninitialized `0` without a resolved id-0 target, and unhosted host-id pointers, as well as unstored default placeholders synthesized by the reader) is left out, and so is one whose value the reader only estimates (`Parameter.IsApproximate`). The thermal values of a wall, floor, roof or ceiling type are computed from the thermal assets of its layer materials in files of Revit 2022 layout, and left out where an asset cannot be told. References without a target that have a text of their own in Revit are written: a wall top without a level, a phase of demolition of an element that has a phase, a connection of a beam or column, the profile of a mullion type, the mullions of a curtain wall type, and a material parameter of the file. Stored `0`, `0.0`, `""`, valid resolved id-0 references such as project phase `0`, and valid negative `ElementId` option or category values are kept. |
| `SceneProperty` | Name: the caption Revit shows in English (`Unconnected Height`); a parameter defined by the file whose name is not known is left out. Key: `revit:bip:<id>` for a built-in parameter, none for the others. Value: the text Revit shows (see below). Built-in parameters can share a caption and a text (the level of an instance is stored under up to three of them); each is written under its own key. |

### Families

The scene of a family file (`.rfa`) is the family at its saved type, as a 3D view at the Fine detail level shows it: its
solid forms and nested families. The hosts of the family template, reference planes and lines, openings, void forms, and
annotations and detail items nested in the family are not part of it. A form that the family parameter driving its
visibility hides in the saved type is an element without instances. A combination of forms is shown in place of the forms
it combines. A family scene has no levels or grids, and its elements have no `LevelId`; `SourceFormat` stays `rvt`.

When something the saved type may show cannot be shown as Revit shows it, the scene has the `family-incomplete`
diagnostic. A family file whose owner family is not found, such as one whose records the reader cannot read, is read as a
project and is marked too.

`RvtSceneResult.FamilyTypes` lists the types of the family, next to the scene and not inside it: the scene holds the saved
type only, and a consumer that ignores the list has a correct scene. Each type has its name and all parameter values it
stores. The type Revit keeps without a name for a family without named types is listed only when the file was saved at
it. A family that stores no types has no list. The list is an `RvtSceneFamilyTypes`: `SavedIndex`, `Types`, and the
`Geometries` and `Materials` of the computed types that the scene does not hold. A type is an `RvtSceneFamilyType` with
`Name`, `Parameters` (each an `RvtSceneFamilyValue` of `Name` and `Text`), and `Instances` or `Refusal`.

A type that is not the saved one is computed from the relations of the family (`ElementMeshes.ComputeFamilyType`): it has
`Instances`, each over a geometry of the scene or of the list and over an element of the scene, or a `Refusal` that says
why it has none. A form a type hides has no instances in it. The geometries and materials of the list are those the scene
does not hold; their ids follow those of the scene. A family that is not computed from its relations still gives the types
that differ from the saved type in no parameter the family reads: each has the shape the file stores, and the others have
the refusal. A row of a catalogue whose finish or visibility that shape cannot take, such as another finish in a family with
paint, is refused alone and leaves the shape to the other rows. In a family that is computed, a type of that kind that the
relations do not solve (a cut whose void the sketch does not hold, which the type shows and the saved type hides) has that
shape as well; the page program of such a family carries it for those types.

What is drawn of a family is smoother than what the file stores: where the file keeps a circle or a round surface as a few flat
faces (eight facets for the circles of the flanges of the valve, 18 for a revolution), the scene and the computed types cut it
into 720 facets (`ElementMeshes.SmoothFacets`), so that the volume drawn differs from the exact one by 1.3e-5, where the file's
own facets leave it about a tenth below. When the scene reader extracts meshes for the saved type, it smooths the shape
after checking it against the file. The overload that accepts a `MeshSet` uses the supplied meshes for the saved type.
The members of a combination keep the 18 facets Revit itself draws them with. Faces are checked against the facets stored
in the file.

A family is computed only when it is made of extrusions whose profiles are straight sides in the plane of the sketch (the ends
of a side that runs along no axis of the family must each be held, where an unlabelled angle from the side to a plane across an
axis of the sketch, or to a line along one, or to another such side that holds its slope, holds its run across that axis at
the slope the file draws it at; a locked angle between two sides holds only while both keep their slopes, so a type that
turns one is refused; an angle of flags not checked against Revit only has to agree with the shape; no other angular
dimension may measure it; a length along a direction that runs along no axis, between the ends of such sides, or a whole side
that holds its slope in every type (one whose unlocked angle lets it turn is refused), and reference planes across an axis,
is the difference of their coordinates along that direction, the
plane taken as the point the file stores for the dimension, held where the plane is, so that a type that moves the plane is
refused; a line of a sketch that no form uses, such as a guide triangle, is solved in the same way when such a length measures
it or, in a family not loaded into another one, a locked angle holds it, where the other relations place every form without the
angle; such a line is checked once, on the places the other relations give, so that it never changes them, and a type in which it
would move an arc or a group that stays is refused) and
arcs whose centre and radius the family fixes and whose ends lie on the axes through their centre, a whole number of quarter
turns apart, or, in the profile of an extrusion that is not a blend and of a revolution, anywhere on their circle: at the
angle the sketch holds an end at, else where the line that meets the end cuts the circle, on the side of the centre where
the file has it (a circle is two such arcs, or one closed arc),
and of revolutions whose profile is closed loops of straight lines and such arcs about a line of the sketch along an axis of
its plane (each surface is cut into 18 facets; a part of a turn turns between the angles the file stores, or those family
parameters give a type),
and of combinations of such forms (drawn as the solid members joined, each less the void members the file says cut it; without voids, the faces the file
stores for the joined shape are compared by their box only, and where the join gives no closed shape or the members differ in material they are drawn whole;
with voids, their flat faces and openings are compared with the stored ones; if the saved type disables any void, the built and stored
boundaries must cover the same regions on each facet plane, but coplanar subdivisions are allowed), and of instances of a family
loaded into it (each solved from the document of the loaded family with the values its associations take from the type, and
placed by the origin and basis of the instance; a reference
plane of an instance that a dimension measures and that misses its origin, and a flat face of the shape the file stores for its
symbol or a reference line of it across the dimension that a dimension measures, stays as far from it as in the saved type, so
a type that gives the instance other values is not computed),
and of an extrusion or a blend that the file stores cut by instances of a loaded family that holds only voids and the form that
stands for the face it is placed on (the form is built whole and cut by the voids of the instances a type shows, as a combination
with voids is; the members of an array of such instances, and of an array of drawn members that look alike, stand at one step
and hold the second of them, beyond the members the file stores stand along the line of its first
two, which the output of Revit for this kind of file shows and the file does not say; the cut of the saved type must be the one
the file stores, in the same planes with as many faces in each, with each instance cutting something, and an instance that a
parameter hides, a void further than any model reaches, an array of more than 100 members, and voids that leave nothing of the
form are refused),
placed by reference planes (one drawn in the sketch of a form among them when it stands across the plane of that sketch, which
is not the sketch of the profile of a sweep), dimensions (the one labelled with the built-in length of the instance of a beam or
a line-based family among them, which takes the value each type stores), radius and diameter dimensions, alignments and joined sketch lines the
reader recognizes, with no cuts but those of a combination and of instances of loaded families, and no formula on a parameter that
moves the shape, and only when what
is computed for the saved type is what the file stores for it. A control icon (the arrow that flips a form) of the family
is not a relation; a dimension to it that no parameter labels is ignored. The code of a refusal says what stands in the way:

| Code | The type |
|---|---|
| `unsupported-construct` | The family has a construct that is not computed, or its saved shape is incomplete. |
| `unrecognized-reference` | An element or a record refers to the forms or their relations in a way that is not recognized, or the records were not read. |
| `unverified-anchor` | Nothing recognized holds a part of the family in place, and the type moves that part. |
| `underdetermined` | The relations and the values of the type leave a part of the shape free. No nearest shape is chosen. |
| `inconsistent` | The values of the type contradict each other in the relations. |
| `saved-state-mismatch` | What is computed for the saved type is not what the file stores: no type of the family is computed. |
| `degenerate-geometry` | The profile of a form is not a valid one in this type, as when a hole no longer fits inside it, or a cut of a combination cannot be made in it. |
| `not-computed` | The meshes the scene was made from leave out an element of the type. |

The text of a value is, in order: the name of a referenced material; a stored string; a number with its unit when its spec gives mm,
m², m³, ° or A; an integer of a parameter the file defines, in decimal (a Yes/No is `1` or `0`); for a length without such a
text (a parameter whose spec is length, and the family width, height and default elevation, and the length of
the instance of a beam or of a line-based family) its millimetres,
the conversion from feet being exact; otherwise none, and the parameter is still listed.

### Type catalogues

A family may have a type catalogue: a text file of the same name whose rows are types that Revit creates when it loads the
family. It is read only when its bytes are given (`RvtSceneOptions.FamilyTypeCatalog`, `RvtReaderOptions.FamilyTypeCatalog`).
`RvtSceneResult.CatalogTypes` then lists one type for each row, in the order of the file, as `FamilyTypes` lists the stored
ones: parameters, and instances or a program, or a refusal. The scene and the stored types are the same with and without it.
A row may show an element that the scene leaves out, an instance that every stored type hides: the row then names it in
`CatalogTypes.Elements` (its facts, without property sets), and the scene itself does not gain it.

The text is UTF-16 or UTF-8 by its byte order mark, else UTF-8, else it is taken to be in code page 1251. That is an
assumption: a caller whose catalogue is in another code page passes it converted to UTF-8. The first character of the header
is the delimiter (`,`, `;` or `|`), the first header cell is empty, and the others are `name##type##units`. Cells are quoted
as in CSV. Numbers are written with a point.

A column is the parameter of the family with exactly that name. A few built-in parameters are also known by their Russian and
English captions (section area, rough width and height, type comments, description). The type of a row is the current (saved)
type with the cells over it and the formulas of the family calculated. A formula gives its parameter the value, whatever value
the cell gives, and a text is stored without the blanks around it. A family saved without a type of its own takes the values its
parameters hold, and `FamilyTypes` stays empty. An image column is not read: the parameter has no value. A column that names no
parameter is passed over, as Revit does, where it cannot reach the geometry. A measured (reporting) parameter that shapes the
family keeps its saved value, and a row that moves what it measures is refused. What is not established is refused:

| Code | Meaning |
|---|---|
| `catalog-column` | A column names several parameters, or none and may still reach the geometry or be misread from its code page. Or its type is not that of the parameter or its unit does not measure that type. Every row is refused. |
| `catalog-value` | A cell of the row is not understood: not a number, neither 1 nor 0 for a yes or no, no single element of that name, empty where the family reads the value, or an element name or shaping text whose code page is not known. A number is too large to be stored, converted from the cell or given by a formula. Or the row has no name, another number of cells than the header, or the name of an earlier row that differs: Revit loads the first. |

The formulas refuse with their own codes: for every row where the family's formulas are not read or do not give the saved type
what it stores, and for one row where they cannot be calculated for its values. `RvtDocument.FamilyCatalogError` and the
`family-catalog-unreadable` diagnostic say why a catalogue was not read as a whole.

### Property text

A value is written as the text Revit shows, in English, with the invariant culture and metric units whatever units the project
shows, and only when that text is known; any other value is left out. A built-in number, integer or reference is written only when
the file stores it or the reader derives it exactly from what the file stores (the length of a wall, the thickness of a type): a default or an estimate of the
reader is left out. By storage type:

| Storage | Text |
|---|---|
| String | The stored text, also an empty one. |
| Double | The value converted from Revit's internal unit to the unit of its spec, six significant digits (whole from 100000 on), and the unit symbol (`3200.4 mm`). Units: mm, m², m³, °, V, A, VA, W, L/s, kN, cm to cm⁴ for the properties of a section, cm³ for the volume of reinforcement, m²/m, kgf/m, W/(m²·K), % for the slope of a pipe, kN·m for a moment, kg/m for a mass per length, and a plain number without a unit. Left out: a value of any other unit, and a stationing, stationing interval, distance, roughness of a duct, reinforcement area, site angle or rotation (the areas per length of a fabric sheet type, which the reader derives itself, are written in cm²/m), although the reader has a unit for it: its label follows the document's format of the spec, such as a station `1+024.555`, or degrees, minutes and seconds. |
| Integer | `Yes` or `No`; the number in decimal; for a built-in choice (`Location Line`, `Function`, ...) the text Revit shows, where it is known for the stored number. A parameter defined by the file whose definition is not read is the number. |
| ElementId | The name of the referenced level, material, phase, pipe segment, pipe schedule or piping system, or of the key schedule row a parameter refers to; `Up to level: <name>` or `Unconnected` for the `Top Constraint` of a wall; `None` for `Phase Demolished`, a connection of a beam or column and a mullion of a curtain wall type; `<By Category>` for a structural material, a pipe segment or a material parameter of the file without a material. The panel and the mullions of a curtain wall type are `<family> : <type>`. The `Profile` of a curtain wall mullion is `<family> : <type>` or `System Mullion Profile: Rectangular` (`Default` without one), and its `Position` is `Perpendicular to Face`; the other position, whose text is not known, is left out. Any other reference is left out, except one whose id in the file does not fit 32 bits, which is that id in decimal. |

The IFC parameters Revit adds to every element are listed too: `IfcGUID` (`Type IfcGUID`), and `Export to IFC` with `By Type`
(`Export Type to IFC` with `Default`) unless the file stores a choice.

A wall in a cell of a curtain wall lists `Categorize as` `Panel` (files of Revit 2022).

These values need more than their own field and are left out where it is missing: `Offset from Host` and `Elevation from Level` of a
family instance that does not store them (worked out only for the categories whose values were compared with Revit; neither from
the origin of an instance whose curve driver was not decoded; the elevation also not on a floor whose offset or level is not
stored or is another level, or on a kind of host that was not compared), the `Thickness` of a ceiling type (only a thick one without a vertical region grid or unset layer widths; a
decoded null structure or empty layer list gives zero), `Length` of a mullion (not where a neighbour trims an end), and
the border mullions of a curtain wall type (only when all four are the same).

`Reference Level` of structural framing (files of Revit 2022 and 2027) is the level of its drive curve, else of the plane it
is on, else the only level among the elements its header records it regenerates from; `Start Level Offset` and `End Level
Offset` are the heights of the decoded ends of its drive line above that level. These offsets are not derived for a brace or when
the stored reference level disagrees with the recovered one.

Names that follow from what the element refers to, for files of Revit 2022:

- A wall with rebar cover settings in use is `Structural` `Yes`, and `Bearing` rather than `Non-bearing`, also where its stored
  significance flag is off.
- A plumbing fixture without connectors, or with connectors in no piping system, has the `System Type` `Undefined`.
- A plumbing fixture on a level has the `Host` `<level family> : <level>`, and a face based lighting fixture on the plane of a
  level that of the level, without a `Work Plane`. A face based instance on a part has the `Host` `Part`, and an instance whose
  sketch plane lies on a part the `Work Plane` `Part`.
- The `Middle Elevation` of a pipe or another MEP curve that refers to its end is the offset of the end.
- A type lists the `Code Name` its family stores.
- A wall, a stair and a floor list the rebar covers that all faces of their record agree on.
- A roof soffit and a railing take the type their own record stores.
- Rebar sets whose varying bars store their lengths list `Total Bar Length` and `Reinforcement Volume`.

Where the file stores no quantity of a wall, floor, ceiling, building pad, roof, roof soffit, slab edge, framing member or column, the
scene measures it from the closed solids of the element. `Volume` is omitted when any contributing shell cannot be measured. Sloped and
shape-edited slabs and curved roofs have none (for floors see below). A framing member or column of Revit 2027 has the volume of the Fine detail level, also in
place of the stored one; where its solids cannot be measured the stored one stays, which can be that of another level. In other
releases a member drawn as a placed symbol has none, and one whose shape differs by detail level has the volume of the Medium level in
Revit 2022 and none in the rest.
`Area` needs flat faces, and a wall the thickness of its type between two sides: it is the larger side. Taking the larger side
around a cut requires a decoded drive direction and cut history, and no hole in the sides. A wall with intermediate side planes
also needs untilted faces and an extreme plane that is the larger one and that every intermediate face looks away from (the walls of a
shaft inside the thickness do not count; an oblique face that is neither an end nor a shaft counts as an intermediate face); without a drive direction it also has to run farther than it is thick. `Perimeter` needs a
slab without holes that nothing cuts: one whose cut history was not decoded, or holds a cut-out step other than a cleanup join, has
none. The `Thickness` of a roof is the one of the layers of its type, where they are read. A floor that is one tilted plate of the
width of its type, without openings or cuts, has its `Volume`, `Area` and the `Perimeter` measured in plan. These floors, and walls with
only two planes whose sides differ around a cut, were compared in Revit 2022 only and are measured for that release; walls with a third
plane were compared in Revit 2022 and 2027.
In files of Revit 2022 a flat fabric sheet lists `Cut Overall Length` and `Cut Overall Width`, the box around its stored cut
outline, and `Cut Sheet Mass`, the mass per area of its type times that box (only a stored sheet mass). A sheet or fabric area in
a floor lists its `Location`; the names of the sides in a wall were not compared. A sheet type with the actual spacing layout
lists its `Major` and `Minor Reinforcement Area`, the section of the wire over the spacing, and one without a material
`Physical Material Asset` `Unassigned`. A rebar set of varying length whose bars all store the shape dimensions of the set lists
its length, dimensions, total length and volume; a set whose bars differ lists only the totals above, where its bars store their
lengths. The totals and dimensions of a rebar container are left out. A rebar container lists its container type, which has no IFC
rows.
The `Length` of a mullion is its axis, also where its ends are mitred: every trim path a straight line oblique to it. A mullion with a
square or lengthwise trim, or another kind of trim, lists none.
Slab elevations derived from geometry require a project base point at elevation zero. For a stepped slab, the cap-derived values are
omitted when finding the upper and lower faces would exceed the measurement work limit. Stored survey elevations do not substitute
for project elevations.

The length of a framing member is listed for Revit 2022 (`Length`) and 2027 (`System Length`), the releases whose caption was compared.
In these releases a level framing member lists `Elevation at Top` and `Elevation at Bottom` when the project base point is at elevation
zero. In these releases a straight member with no coped end, one justification for both ends and no structural connection that joins it
lists its `Cut Length`, the extent of its solids along its drive line; a connection cuts the member by its fabrication, which the solids
lack. An independent justification counts as one for Revit 2022 where both ends have the same justification and offsets. For Revit 2022
a member with independent justification lists that of each end, and an end attached at a distance lists either the level and the
elevation above it or the end of the referenced member; an end exactly on its level lists neither.

A stair whose mapped geometry matches its verified runs, landings and supports is listed without geometry of its own: those
parts are drawn once, as elements whose `ParentId` is the stair (railings are not its children). It lists its desired height,
actual number of risers, riser height and tread depth and first tread number; its type names the run, landing, cut mark and
support types. The desired number of risers is not listed: the file holds one count. A stair whose surfaces are not elements
of their own keeps them itself. Meshes given to `Read(document, meshes, options)` decide what that call lists: those of
`ElementMeshes.Extract` with default options, which `rvtio --scene` uses too, hold no such stair.

In files of Revit 2022 and 2027 a sketched floor or ceiling lists as `Perimeter` the length of all boundary lines of its sketch:
openings drawn in the sketch count, opening elements and shafts do not, and it stands before the outline of the solid. A floor
lists the `Thickness` of the layers of its type (with a variable layer only in Revit 2022, on a floor whose shape is not edited).
In Revit 2022 a floor whose shape is not edited, or whose type has a variable layer, lists the `Volume` of its closed body also
where it is tilted or curved, and one whose shape is not edited and whose body is no higher than its layers lists the elevations
of its lowest and highest points, and an uncut floor between two levels with curved sides the `Area` of its volume over its height.

A footprint roof lists what its parameter stores hold (`Base Offset From Level`, `Cutoff Offset`, `Maximum Ridge Height`, `Rafter
Cut`, `Fascia Depth`) and its `Cutoff Level`; `Rafter or Truss` is not taken from the stores, as Revit shows the stored choice on
some roofs only. A footprint roof or a floor (files of Revit 2022 and 2027) lists `Slope` where all lines of its sketch that define a slope have one
angle and no slope arrow is drawn. In files of those releases a roof whose layers have no variable one lists their `Thickness`.
An extrusion roof lists its `Extrusion Start` and `End`, `Reference Level`, `Level Offset` and `Work Plane` (Revit 2022), a roof by face its `Reference Level`
and `Picked Faces Location` at the top (Revit 2027). A toposurface of Revit 2027 lists `Projected Area` and `Surface Area`, those of
its upward triangles, and `<By Category>` as `Material` where it stores no material of its own.

A lighting fixture of Revit 2022 or 2027 lists `Electrical Data` from the one electrical connector of its family, for a single pole
and whole volts and volt-amperes. A slab edge type of Revit 2027 lists the `Material` of its record.

The runs and landings of a stair are read in full from files of Revit 2022; with partition scratch other releases give only a part of
their values or none. The load totals of electrical equipment are listed only when all of them are zero.
A door or window type lists thermal values only when it stores how they are defined; its thermal resistance is the inverse of the stored
transmittance. The `Column Location Mark` needs straight grids and, in a project with another decimal symbol than the point, whole offsets.

The text a value is written with under a key is frozen with the key: changing it is a breaking release.

## Diagnostics

| Code | Severity | Meaning |
|---|---|---|
| `geometry-undecoded` | error | The geometry of the file was not decoded. |
| `read-cut` | error | A reader limit cut a stream while the file was read (`Read(path)` and `ReadStream` only); elements may be missing. |
| `failed-members` | error | Gzip members of a stream failed to decode (`Read(path)` and `ReadStream` only); elements may be missing. One per stream. |
| `recovered-members` | warning | Gzip members of a stream were rebuilt by structural recovery (`Read(path)` and `ReadStream` only); their elements may be incomplete or wrong. One per stream. |
| `unverified-members` | warning | Gzip members of a stream decoded without a matching checksum, not counting the rebuilt ones (`Read(path)` and `ReadStream` only); their elements may be incomplete or wrong. One per stream. |
| `stopped-early` | warning | The structure of a partition stream ended before the stream did (`Read(path)` and `ReadStream` only); elements may be missing. One per stream. |
| `undecoded` | warning | An element of such a file; it is in the scene without geometry. |
| `no-geometry` | warning | An element whose geometry record has nothing that could be drawn; it is in the scene without geometry. |
| `partial-geometry` | warning | Faces that could not be triangulated, or a placed symbol or Geometry node without a decoded polygon. |
| `box-substitute` | warning | A rescaled symbol drawn as its bounding box. |
| `no-source-id` | warning | Elements without a UniqueId; they cannot be identified outside the scene. |
| `family-incomplete` | warning | The shape of a family may be incomplete. The message lists the reasons: the codes of `MeshSet.FamilyGaps` and of the element diagnostics of this table. One per scene. |
| `family-types-unreadable` | warning | The type table of a family was not read exactly; the scene has no list of types. The message says why. One per scene. |
| `family-catalog-unreadable` | warning | The type catalogue was not read as a whole (see [type catalogues](#type-catalogues)). The message says why. One per scene. |

## Limits

- Values are text only, and only those whose text is known (see Property text). Typed values
  (numbers in SI units, booleans, element references) wait for public RvtIO API.
- Shared, project and family parameters have no key yet. Their formats (for example `revit:shared:<guid>`) are
  registered in the IOScene key registry when the adapter first writes them; that is an addition.
- Every element is a top-level element of its model. Linked models and views are omitted.
- The grid path reader accepts vertical cylindrical grid surfaces and complete, connected chains of straight and circular segments. It omits unsupported surfaces, incomplete chains and paths requiring more than 65,536 vertices at the documented tolerance.
- Materials have a name and a colour; no roughness, metalness or textures.
- Element names are those of `RvtDocument`; the validated names the IFC export applies to files read by their own class
  schema are not public API.
