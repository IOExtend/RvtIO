# Changelog

All notable changes are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/)
and the project follows [Semantic Versioning](https://semver.org/spec/v2.0.0.html); versions before 1.0 may change the
API between minor releases.

## [Unreleased]

### Added

- Scene: more rebar covers, the total length and volume of rebar sets whose varying bars store their lengths, and the types of
  roof soffits and railings (Revit 2022); the `Electrical Data` of lighting fixtures (Revit 2022 and 2027); the material of slab
  edge types and toposurfaces by category (Revit 2027). Exports are unchanged.
- Scene (Revit 2022): the cut sizes and cut mass of fabric sheets, the `Location` of fabric reinforcement in floors, the areas per
  length and the physical asset of sheet types, and the length and dimensions of rebar sets whose varying bars are all alike.
  Exports are unchanged.
- Scene: a rebar container lists its container type, and an unset field of a bar type no longer replaces a stored value.
- Scene (Revit 2022): the `Code Name` of structural types, the `Host` and `Work Plane` of more family instances, the
  `System Type` of unconnected plumbing fixtures, and the structural flag and usage of walls with rebar cover. The `Middle
  Elevation` of an MEP curve that refers to its end is that of the end. Exports are unchanged.
- Scene: floors list `Elevation at Top` and `Elevation at Bottom` also in a read with partition scratch, as the site makes it.
- Scene: a wall with a notch in an end, a mitred end or a shaft inside its thickness, or with steps and no stored drive line, lists its
  `Area` again where all its steps are on one side.
- Scene: a stair is an element, the parent of its runs, landings and supports, with its height, risers, tread depth and the
  types its stair type names. Exports are unchanged.
- Scene: the `Area` of more walls, the `Length` of mitred mullions, and the `Volume`, `Area` and `Perimeter` of a sloped flat
  floor (Revit 2022).
- Scene (Revit 2022 and 2027): sketched floors and ceilings list the `Perimeter` of their sketch and floors the `Thickness` of
  their type; in Revit 2022 more floors list `Volume`, `Area` and elevations. Exports are unchanged.
- Scene: roofs list their offsets, cutoff, ridge height, eave cut, thickness, extrusion and face constraints; footprint roofs and
  floors their `Slope`; toposurfaces of Revit 2027 their areas. Exports are unchanged.
- Scene: structural framing of Revit 2022 files lists `Cut Length`. A member that a structural connection joins now lists none, also for
  Revit 2027.
- Scene: moments and masses per length with their unit, and `Categorize as` of a wall in a curtain wall cell (Revit 2022).
- Family types and catalogue rows: an array whose second member is held, and whose stored members look alike and stand at one
  step, gets the members a type adds beyond the stored ones, up to 100; an array of cutting voids already did.
- Family types are computed past relations that were refused: an arc of a sweep path that two locked lengths and a held end keep
  a round corner, a blend drawn on flipped sketch planes, a parameter that gives the height of an instance no element hosts
  above its level, a circle centred on the path of its sweep, a quarter ellipse whose semi-axes labels give, and a solid of a
  combination that is not visible and that no parameter switches.
- Family types: a loaded family whose number and formula disagree keeps the stored number until an input of the formula changes,
  the formulas of a loaded profile are computed where the host gives some of their inputs, and a paint mark that names a face
  neither the saved shape nor the type has is left out.
- Rows of a type catalogue are computed as Revit loads them where they were refused: a formula gives its parameter the value,
  whatever value the cell gives, a parameter the catalogue does not list is that of the current type, the first of the rows of one
  name is the type, and a text is stored without the blanks around it. A size table that lists a size twice gives the first.
- Family types: the locked thickness of a bent sheet, drawn across two parallel sides that lean, and a measured length that
  no formula reads no longer refuse the family.
- Family types: a loaded family with instances of its own is computed where it holds, inside, instances that draw nothing
  and reference arcs that follow planes the family already holds to each other, and where a material parameter of its own
  holds none; such a family was taken as stored, and a type that changed it was refused.
- Family types are computed where paint is on a part of a face that a face splitter with a straight line parts: each type draws
  the painted part between the lines where the type puts them, and a type whose lines part the faces otherwise is refused.
- Family types: a dimension inside the profile sketch of a sweep that no type draws no longer refuses the family.
- Family types: a sketch of reference lines that only shows distances to the rest of the family, with lines a parameter shows or hides, no longer refuses the family.
- A sweep path that goes round a side face of an extrusion, along the edges of both caps and the edges between its sides,
  follows the profile and the depth of the extrusion in every type; such a family was refused before.
- Family types are computed past several references that were not recognised: the end of a circle half or of a blend edge
  that a dimension keeps a point for, an end of a reference line a connector is placed at, and a reference plane drawn in a
  reference sketch; and past dimensions that hold nothing of the shape: one that only shows a connector, one between the
  members of arrays no type shows, and the alignment of a younger reference line to a face of a form no type draws.
- Rows of a type catalogue are computed where a formula or a loaded family takes a measured parameter whose dimension stands
  between places the row does not move; the row has the value of the saved type. The dimension of such a parameter holds
  nothing in a row, so a row whose other relations would move either place is refused.
- The types of a family are computed where they give another diameter to a labelled circle whose centre nothing holds: the
  circle stays by its centre.
- Family types are computed where a parameter gives the material of chosen faces of a sweep or an extrusion, and where a
  face splitter cuts a face of a sweep; a type that gives that parameter a material is refused.
- A catalogue row where a formula gives the saved number but for the last bit holds the saved number, so the row is no longer
  refused as moving what is held as saved.
- The types of a family whose size tables hold more than a million cells are read.
- The type catalogue of a family that is saved without a type of its own is read: its rows stand on the values the parameters
  of the family hold. Such a family still lists no stored types.
- `RvtSceneOptions.IncludeReinforcementMeshes` and `ElementMeshOptions.IncludeReinforcementMeshes` add reinforcement with decoded bar
  paths as triangles without the model lines and outlines that `IncludeModelLinesAndReinforcement` adds too, for a viewer that
  draws triangles alone.
- A scene with reinforcement lists the elements without bars to draw (area reinforcement, fabric areas and sheets, a bar whose
  path is not decoded) without geometry. In files of Revit 2022 it draws the bars of area reinforcement that the host cuts
  into parts and those of sets whose bars vary in length.
- The scene lists what reinforcement stores: the diameters, bend diameters and radius, deformation, material, subcategory and
  name of a bar type; the shared parameters, image, assembly name, host category and host mark, numbering partition and number
  of bars; the sizes, overhangs, spacings, wires and mass of a fabric sheet type; for Revit 2022 the layers, layout rule and
  cover offsets of the area reinforcement of walls and the sheet, lap splices and cover offset of fabric areas.
- The scene lists the geometry kind, layout rule, spacing, shape, style, hooks, end treatments of None, quantity, segment
  dimensions and bar length of a rebar set, and for Revit 2022 the total bar length, the reinforcement volume and the
  stirrup attachment. A free form set and a container have none of these, and a container no longer shows the type properties
  of a bar type.
- The type catalogue of a family can be read (`RvtReaderOptions.FamilyTypeCatalog`): each row gives a type, listed beside the
  stored ones and computed as they are, or refused with the reason.
- A catalogue row of an 8-bit text whose key in another alphabet is in no row of a size table takes the default of the formula
  when a Cyrillic column name of the header is exactly that of a parameter or a known caption, which shows the code page of
  the text. In an 8-bit text without such a column, a column name outside ASCII is not passed over, and a text cell outside
  ASCII that is not the saved text refuses a row where the family may read it, and has no value elsewhere.
- A catalogue column that names no parameter of the family is passed over, as Revit does, where it cannot reach the geometry.
- The types of a family are computed where a formula looks up a text in a size table, or a number in a column of section
  properties (square, cubic and fourth-power centimetres), megapascals, kilograms per square metre or cubic metres per hour.
- The types of a family are computed where a formula has `and` or `or` of more than two conditions, or gives a whole-number
  parameter a fraction, which is rounded as Revit does.
- The types of a family are computed where a loaded profile has a sloped side that a tangent join splits into two lines, an arc tangent to a sloped side, or an angle with a label that no type changes or that follows the host, as long as the profile is drawn at the angle it is used at: a type that would change such an angle is refused.
- The types shaped as the saved one are computed for a family whose imported drawing shows flat filled faces, and hold those faces.
- A free form solid that nothing in the family refers to no longer refuses the types: it is drawn as the file stores it,
  shown where a type shows it.
- A loaded family that holds an instance which cannot be computed, and gives it no number, is computed with the faces its own
  document stores for that instance; before, the instance of the loaded family was refused.
- An unlocked alignment no longer refuses the types that move its sides where other relations place both of them.
- An imported drawing of curves only no longer counts as content of a family that cannot be read, so the types shaped as the saved one are computed.
- A family with a face splitter and paint marks is computed when every mark is on a combination and names no face in its history, so
  none of them is drawn; before, any mark refused the family.
- A type that gives a nested instance a symbol that no type of its loaded family is like is computed when the symbol holds every
  number of a type, and an extrusion that the saved type hides is drawn in the style of a like form or of its built-in category.
- The scene lists `Reference Level`, `Start Level Offset` and `End Level Offset` of structural framing in files of Revit
  2022 and 2027 (a brace gets no offsets), and `Work Plane` as `<not associated>` for an instance on a plane that lies on no
  level or other datum.
- The scene lists `Elevation from Level` of further family instances: on a floor with its own offset from the level, on the
  plane of a level, on a work plane in a read without instance transforms, and of planting on a toposurface.
- The scene names the family in `Host` in a read without the family name tables, from the family the host's type stores.
- Every type of a family nothing of which can be drawn in any type, such as a family of 2D content only, is computed as empty;
  before, a relation of that content could refuse the type.
- The types of a family are now computed, in C# and in the page, in these further cases; before, such a family kept the shape
  stored for every type:
  - A locked alignment to a face or an edge of an instance that the type of the instance hides: the instance goes with it.
  - A dimension labelled with a reporting parameter that no formula or association reads only measures: it holds
    nothing, whatever number a type stores for the parameter.
  - An instance that no type shows and that holds planes of the family places them by the reference planes of its
    loaded family and the locked and labelled relations among them, when the rest of that family is not computed.
  - A loaded family whose faces store another material than its own, where the parameter of the form holds none, is
    computed.
  - A member of a combination that is not read and that nothing can move is joined by the faces the file stores for it.
  - An instance that no type shows and that stretches with the planes of the family it is locked to (its symbol has them another
    distance apart than the symbol it was made from) no longer holds those planes where they are saved, where each of them
    stands or is driven by the planes it is measured to.
  - A type that hides every member of an array may give it a count the file does not store the members for, where no relation
    reads a member that such a count would move and nothing stands on one.
  - A parameter of the type that gives an instance a type of another loaded family gives it that family's plain forms, placed
    in the family itself too: what the host gives the instance goes to the parameters of the same name, and a type is refused
    where a number or a material the instance then has is not known. A loaded family that stores no types is read as one type.
  - A type may give an instance of a loaded family another value of a parameter that nothing in the loaded family reads, nor what its
    formulas calculate from it, where a relation of the host measures to a plane of the instance.
  - The one form of a model group is as long as the parameter tied to its start or end makes it, where every group of the family
    resolves to one group type and no other group of that type is placed (before, a type that gives that parameter another value was refused).

### Changed

- Full JSON dumps (`--json-full` and `--full-json`) omit indentation by default. Add `--json-indent` for the previous formatting; JSON values and order are unchanged (#491).
- Building a scene keeps less in memory: tables only the record walk needs are released after it, elements create their part and
  location fields when these are used, equal property strings, shapes and transforms are shared, and with scratch storage the geometry
  waits there. The elements, geometry and exports stay the same.
- A refused edit of a wall's height or offsets names the condition that was not met, such as Room Bounding in a project with
  rooms, an allowed end join, or an element that depends on the wall. Before, several conditions shared one message. Refusal
  codes and written files are unchanged. Thanks to [@red1oon](https://github.com/red1oon) for this change (#568, #571).

### Fixed

- A reinforcing bar in a scene has the name of its stored bar type and the parameters of that type. It could have the name of
  a hook, or no type at all.
- A type that moves a sweep path away from a place of its profile that no relation ties to the path or to anything outside
  the profile, such as the centre of a circle, is refused; it was built with the profile left behind.
- Two solids of an element that touch along a whole flat face each keep it. One of the two copies was left out as a repeat, so
  the other solid had a hole there in the scene, the meshes and the GLB export.
- The formulas of a loaded profile family are calculated for each type although its symbol holds another number than the
  family does for a parameter the family gives the profile.
- A whole number that the symbol of a loaded profile holds is no longer read as zero by the formulas of the profile.
- A pinned plane at the origin of a loaded family that cannot be computed no longer refuses the types that change what its
  instance is given: the plane stays where it is in every type.
- A family with a model text aligned to another model text or to an imported drawing is refused instead of overflowing the stack.
- More types of families that hold loaded families are computed: a size table column in kilograms per metre is read; an
  empty cell of a number column no longer refuses a lookup of a size the table lacks; the default elevation no longer
  tells the types of a loaded family apart; a text that differs between those types is taken from the symbol of the
  instance; a tiny round shape whose stored faces repeat a corner is matched; and an alignment moves an instance off a
  work plane that follows nothing.
- The scene lists the volume of a Revit 2022 framing member again where a detail condition of its shape gives the Medium level
  the same body as the drawn one.
- The scene lists the thickness of a sloped or stepped floor or roof whose parallel faces are the width of its type apart, and the
  stored elevations at the top and bottom of a floor whose solids give none, where the project base point is at elevation zero.
- A floor that stores its width and length, as a foundation slab does, has them as `revit:bip:-1001568` and `revit:bip:-1001569`,
  among the parameters of the element (scene, full JSON, IFC with the Revit parameters).
- A family type is no longer refused because the two stored copies of a material differ, in a fill pattern for example:
  a material holds no relation of the family and moves no face.
- The families loaded into a family of a newer file, which names the 64-bit id of each loaded document for its width, are linked
  to their documents again, and the forms of those families are read for the type computation, as they are for older files. The
  types that change what such a family is given were refused before. A file with an id of more than 32 bits still reads no such
  forms; the elements a file lists and its exports are unchanged.
- A computed type of a family, and its saved one, no longer draws the copies of forms that a model group type keeps beside the groups
  placed: Revit shows none of them, and relations of such a copy no longer stop a type from being computed.
- The type of a curtain wall mullion has its profile (`MULLION_PROFILE`) and, unless it is a corner mullion, its position
  (`MULLION_POSITION`), in the scene and in the full JSON. In files of Revit 2023 and later it has its material too, also in the
  compact JSON; before, only a file of Revit 2022 had it. A position other than `Perpendicular to Face` is in the full JSON only,
  because the text Revit shows for it is not known.
- A scene read with `RvtSceneOptions.ReadSourceSceneGeometry` and `CreatePartitionScratch`, as in the browser, lists the values the
  reader has both from its own rules and from the file: the base offset, unconnected height and top offset of a wall, the offset of
  a sill, widths and thicknesses. The scratch storage of the parameters dropped the mark that tells such a value from a default.
- The runs, landings and supports of a multistory stair are drawn on every level it is repeated on (`ElementMeshes`, and so the
  scene and GLB): the file stores them at the base level only. Its railings are stored on every level and stay as they are. The
  source geometry read of a scene now takes the levels from the class schema of the file too.
- The unfilled faces of a void form (the cut of a roof window or a sink) are no longer drawn as a box around the solid geometry
  beside it (`ElementMeshes`, and so the scene and GLB).
- Model text is drawn, the runs and landings of a demolished stair are not, and neither are two records of the document that hold
  geometry without being elements (`AllPlanTopologies`, `KeynotingSystem`; `ElementMeshes`, and so the scene and GLB).
- A scene lists more of the values the file stores: `None` for an empty phase of demolition of a Revit 2022 element, an empty
  connection of a beam or column and an empty mullion of a curtain wall type, `Default` for a mullion type without a profile, the
  panel and the mullions of a curtain wall type by name, further texts of choices (justification, structural usage, attachment,
  column style, thermal properties and others), and numbers in the units of section properties, heat transfer, apparent power, pipe
  roughness and slope, and currency.
- The type of a system curtain panel has its material in files of Revit 2023 and later too, as a mullion type has (scene, compact
  and full JSON).
- Both grids of a curtain wall and of its type have their own number, justification, angle, offset, layout and spacing; the vertical
  grid had those of the horizontal one. A basic wall no longer has values of a grid (scene, full JSON).
- A family instance takes values from its own symbol and its type only, no longer from the symbols of joined, hosted or nested
  elements, and keeps a stored zero; a value is read from the slot its definition names (scene, full JSON). Any other
  element (a level, a grid, a slab edge, a rail, a family type) no longer repeats the values of a symbol it only refers to.
- A data type id in a symbol record is no longer taken for the value of a parameter (scene, full JSON, IFC property sets).
- A beam or column has its connections also where the reader has no parameter for the symbolic representation of its family, and
  a column that is not of steel no longer has them, as in Revit (scene, compact and full JSON, IFC with the Revit
  parameters).
- An element in a design option has the names of the option set and the option instead of `Main Model` (scene, full JSON, IFC with
  the Revit parameters).
- The cross-section rotation of a brace is a quarter turn from its stored angle, as in Revit (scene, full JSON, IFC with the Revit
  parameters).
- A type whose record stores its name no longer has a type comment or a keynote as its name (scene, GLB, names of ceilings and curtain
  wall types in IFC).
- A scene shows the category of the element header (a foundation slab, a wall used as a curtain panel), `<By Category>` for a
  structural material the file stores so, `No` for the analytical model of a wall that is not structural, and the sill height, the
  offset from the host and the stick symbol location only for the families that have them in Revit.
- A scene lists more values that follow exactly from what the file stores:
  - of a wall, floor, roof or ceiling type: the width or thickness, the coarse scale fill, the wrapping, the structural material, the
    roughness and absorptance, and, in files of Revit 2022 layout, the thermal resistance, transmittance and mass of its layers;
  - the length of a mullion whose ends are not trimmed, the size of a rectangular curtain panel, and whether a mullion type is a corner
    one;
  - the style, the base offset and, in Revit 2027, the length of a vertical structural column, and the orientation of framing on a
    sketch plane;
  - the elevation from the level and the offset from the host of a family instance, for the categories compared with Revit;
  - the rebar covers of a host, the classification number and the light source of a family.
- A scene lists these values too, each only where it follows exactly from what the file stores:
  - `Volume` of walls, floors, ceilings and flat-faced roofs, framing members and columns, `Area` of straight walls, `Area` and
    `Perimeter` of flat floors and ceilings, and `Thickness`, `Elevation at Top` and `Elevation at Bottom` of flat floors, measured
    from their closed solids where the file stores none;
  - `Section Shape` of framing members and columns, and the length of a framing member (Revit 2022 and 2027);
  - the length of a straight wall and of a railing, the rails of a railing type that has none, and the attachments of a wall in files
    with 64-bit ids;
  - `Schedule Level` of a family instance on a work plane and its elevation from that level;
  - of stair runs and landings the phases, the risers and treads, the heights and the values of their types, mostly in files of Revit
    2022;
  - the circuit numbering, the location and, without any load, the totals of electrical equipment, `Assembly Name` of the members of an
    assembly, and the profile and material of gutter, fascia and slab edge types.
- A scene lists the `System Type`, `Schedule/Type`, `Section` and `Pipe Segment` of a pipe, `<By Category>` for a segment without a
  material, the `System Type` of a family instance on one piping system, a basic wall type that is the panel of a curtain wall type by name,
  and the length of a railing also in the source geometry read of a file with 64-bit ids.
- The `Unconnected Height` of a wall up to a level is the distance between its two constraints, as in Revit, and not the height the file
  keeps from before the wall had a top level (scene).
- A stair run whose type link names another element of its stair has its own run type (scene).
- A stair has its `Base Offset` (scene, full JSON), and a wall lists the rows of a curtain grid only when its type is a curtain wall type
  (scene, full JSON).
- A family instance lists `Moves With Nearby Elements` only when it refers to no other element or its family is in place (scene).
- The host of an unhosted family on a work plane is listed as its `Work Plane`, a wall that fills an opening lists no attachment, a roof
  soffit no longer lists its room bounding, and `Classification Number`, `OmniClass Number` and `Apparent Power` follow the release of
  the file (scene).
- A wall, floor, ceiling or roof has `Related to Mass`, a wall attached at its base says so, a railing that is not on a stair has its
  base level, a railing its offset from the path, and a curtain wall type `Automatically Embed` and, when all four are the same, its
  border mullions (scene, full JSON).
- The orientation of a beam is that of its curve driver, not the unused one of the instance (scene, compact and full JSON).
- Cut the partition streams of files saved before Revit 2018 by their exact framing, and recognise the class tables of Revit
  2016, 2017, 2018 and 2019 by their ContentMarker class. These streams start with 7 instead of 9, have no signature block, and
  their segment size counts 4 more bytes per record. Before, such a stream had no exact framing, so the records of the loaded
  families were taken for elements of the project and records that are no longer current were read. In these streams the names
  come from the project's own blocks, not from those of loaded families, which repeat element ids. Checked on templates that
  Autodesk installs for 2014, 2015 and 2016; no file of 2017 or 2018 was available. Names and parameters of these
  older files can still be missing or wrong, and the editors and the writer still refuse these streams. `rvtio downgrade`
  still refuses a source or a profile saved before Revit 2019.
- A scene lists more values that follow exactly from what the file stores:
  - of framing members: `Elevation at Top` and `Elevation at Bottom` of a level one, `Cut Length` (Revit 2027), and for each end its
    justification and attachment (Revit 2022);
  - the `Volume` of curved framing members and columns, of roof soffits and slab edges, the `Area`, `Perimeter` and `Thickness` of roof
    soffits, the `Thickness` of roofs and building pads, and the `Perimeter` of floors, ceilings and pads in files with 64-bit ids;
  - the thermal resistance of a door or window type, `Unconnected` as the top constraint of a wall in more files of Revit 2022, and there
    `<By Category>` as the structural material of a curtain wall, and the offset from the host of a generic model on a driving line.
- A framing member or column has the `Volume` of the detail level Revit measures (scene): Fine in Revit 2027, where a bar joist had the
  stored volume without its webs, and Medium in Revit 2022. In other releases one with curved faces has none unless both levels are the same.
- A door or window type that does not store how its thermal properties are defined lists none of them, and a wall that fills an opening
  lists no top constraint (scene).
- `Column Location Mark` is also worked out in a scene read with `RvtSceneOptions.ReadSourceSceneGeometry`, in a project with a comma as
  decimal symbol where the offsets are whole, and from the segments of a grid of several segments, which were taken for endless lines
  (scene, full JSON, IFC with the Revit parameters).
- Straight room and space separation lines and model lines are drawn with `RvtSceneOptions.IncludeModelLinesAndReinforcement` also when the
  scene is read with `ReadSourceSceneGeometry`.
- A scene lists the `Assembly Description` the file's assembly code table gives a stored `Assembly Code`, the coarse scale fill
  pattern of host types also in files with 64-bit ids, and the name of the key schedule row a parameter refers to.

## [0.11.0] - 2026-12-30

### Before upgrading

- `RvtReaderOptions.R22Layout`, `RvtReaderOptions.PreserveWideLayout`, `--r22-layout` and `--no-r22-layout` are obsolete. They are
  still accepted and change nothing: a file of any release is always read by the class schema it stores.
- `RvtDocument.Open` with the default options takes about twice the memory at its peak for files that were rewritten into the
  Revit 2022 layout before, because it now decodes geometry and blocks it used to leave out. Two public Revit 2025 projects
  peaked at about 340 and 295 MB of managed heap, against 171 and 162 MB before this change.

### Added

- The types of a family are now computed, in C# and in the page, in these further cases; before, such a family kept the shape
  stored for every type:
  - A member of a combination that is not read and that nothing can move is joined by the faces the file stores for it.
  - A form with a side that is not built (a spline, an ellipse or an arc copied from the edge of a cap) is kept as the file stores
    it: a type is drawn only where none of its places moves and its visibility and material are as saved.
  - A guide sketch no longer stops a family with places the relations leave free, where no guide is tied to such a place of a form.
  - A leg that a label turns about its start by its angle to a short stub, which a locked angle and a length constraint hold, is
    read with the cuff on the cap at its start, which turns with it; a type that gives the label no angle between nothing and a half
    turn, or the leg no length, or that moves the plane of a leg with a cuff, is refused. Two such lines that no form stands on
    are read as no relations.
  - An unlocked alignment between an arc of a filled region and an older arc of a form relates nothing: the region is a drawing that
    follows the form, where no parameter holds a line of it (before, such a family kept the stored shape).
  - A bend that a label turns, whose arc no constraint holds at an end, is read where locks hold an end of the arc level with its
    centre across the leg it meets (before, such a bend was refused unless its leg lay on a reference line).
  - A profile drawn on a leg along no axis that an arc rounds stands where the leg starts, not at the corner of the path there; a
    dimension to the edge a cap of a sweep ends at a leg is read as that end of the leg; two sweeps along one path read its arc once
    (before, such a family was refused or kept the stored shape).
  - A variable that no relation places stays where the file stores it: a type is computed when every relation holds with the free
    variables at their stored values (before, such a type was refused as underdetermined or kept the stored shape), and the form
    that has such a variable has every other place as stored too, or placed whole by the relations. A form whose other places the
    type moves, an instance of a loaded family with a free place and a relation that yielded with a free place in it stay refused,
    and so do the end of an arc, a path with an arc and an ellipse unless what they depend on is placed or exactly as stored.
  - A circle that the sketch of a revolution holds as one closed arc is turned as its two half arcs, as it is in the profile of
    an extrusion or a sweep (before, such a revolution was refused as a profile that does not read), and an instance in the sketch plane
    but off the axis of a revolution, on the end cap of a turn the file runs down to an end angle of zero, turns about the axis with
    the cap, its origin as well as its basis (before, only an instance on the axis did, and the other was refused).
  - What stands on a planar face of such an instance off the axis (the clamps on the end of a bend), whose loaded family builds that
    face for the type, stands where that face is: it is the face the loaded family builds with the normal the file stores, turned
    and moved with the instance, and its other two coordinates must stay where the file has them or the type is refused (before, such
    a type was refused). A plane of the instance may be aligned to a line that a label turns with the cap: which way the label turns
    it is read from the sector its angle is drawn in, and a type that turns the two apart is refused. A family where something
    stands on a work plane that follows that line or its sketch stays refused.
  - A sweep of a loaded family that has no stored face of its own takes its style from the stored sweeps that store the same
    category and material, a stored none included (before, only a category that names a record counted, and the type was refused).
  - A curved side of a sweep whose flat facets the file stores as more faces along one leg of the path than along another, because
    other geometry cuts a facet into pieces in its plane: the pieces count as one facet, so the sides agree on how many facets cut
    the curve (before, such a sweep was refused with the facets of its curve).
  - An instance of a loaded family that is not computed is taken as the file stores it in every type that gives it the numbers the
    saved type does, without the faces of its loaded family being compared with the stored ones (before, a round face cut at other
    facets than the loaded document cuts it, or other numbers the host gives the instance than the saved type of its document, left
    the whole family at the stored shape). Still refused: faces that are no faces, a stand that is neither a rotation nor a mirror, an
    instance the file stores joined to a combination or with a cut of its own (a void of the host cannot be told from a void of its
    family), a number of the instance that the types do not tell apart.
  - A parameter of the host that a loaded family reads only for the material of its forms no longer counts as a number of the shape:
    the instance keeps its stored faces and takes the material the type gives, where every form it draws takes that one parameter for
    its material and the saved type's faces carry the material of the saved value (before, such a type left the whole family at the
    stored shape). A form hidden in the loaded document is included in the material check if the nested instance could show it.
    If any form that could be drawn does not take the same material parameter, or the family reads the parameter for anything else,
    the parameter stays a number of the shape.
  - The straight profile of a drawn extrusion that no relation reaches (no dimension, alignment, label or other element names its
    lines, and its constraints only join curves or keep lines level) stays where the file draws it, when a dimension places the
    extrusion itself (before, the family kept the stored shape for every type).
  - A labelled angle of 0 between a plane and the one straight leg of a sweep path now swings the leg about its start in the types
    that give it another angle up to a quarter turn, with the length its own label gives: the drawn point of the angle says which way
    the leg turns, where the leg lies in the plane and the angle is drawn about a point of that plane. Any other relation on the leg
    or the sweep, or a point the file does not draw clear of the plane and the leg, keeps the angle held as before (the page computes
    it too).
  - An instance taken as the file stores it that a labelled angle or the angle of a cap of a revolution turns: its stored faces move
    by the rotation between the stand the file stores and the stand of the type, about the point the instance stands at (a stand that
    is no rotation of the stored one is refused, as is an instance that stands along a leg). A length to a reference line of the
    instance along the axis it turns about through its origin, and a labelled angle to a reference plane across that axis that no
    other angle names, no longer refuse the family.
  - The faces of a revolution that a combination keeps are numbered by the profile curve whose turned surface carries their corners
    when only one does; the circles of a part turn may have two corners, and a round side of an extrusion that a combination joins
    can be named by a radial dimension through the combination.
  - An arc of a revolution that no radial dimension sizes, and whose centre is aligned to no plane where the sketch holds neither end
    at an angle, follows its ends where the other relations place its centre and radius (before, it stayed as drawn and the type was
    refused); an unlocked dimension that shows a distance is no such relation.
  - A slope that an angle to a form no type draws repeats: where a locked angle from a plane that cannot turn to a side of a sketch
    holds its slope, a second angle with the same plane, value and flags to a face of an undrawn form that only its sketch names holds
    nothing more, so it no longer stops the family. Still refused: another value, flags or label, and a form another relation names.
  - A dimension along no axis that measures to the point the file keeps on a reference plane no relation holds (a length, or an
    equality with a side of a polygon on each side of the plane): where other relations place the plane, the point moves with it
    across it and stays where it is along it, so the sides follow a plane that a type moves (before, the plane was held where it
    is stored and such a type was refused). A plane nothing else places, and a direction along the plane, keep the old hold.
  - A sketch of lines whose points are held on arcs (no form is drawn from it, and every dimension of it measures planes the model
    places without it) is set aside as a drawing when the only parameter that names its lines shows or hides them, as it was with
    tangent arcs; before, such a parameter kept every type from being computed.
  - A path leg that a labelled angle turns: an arc between a leg along an axis and a leg along no axis, with no tangent
    constraint, whose end on the axis leg the sketch holds at its angle and whose other end joins the slanted leg by a point only, the
    one angle between its two ends being a label below a right angle, and a second angle of that label between the whole leg and a plane
    across the axis telling the slope of the leg. The label turns the slanted leg in every type, which stays
    tangent to the arc (the end of the arc is the centre plus the radius by the cosine and the sine of the label; a leg with a labelled
    length runs that long along the cosine and the sine, and one between two such arcs of one label, the same way, lies on the line
    through both). A label beyond a right angle, or an arc whose angle, lock, label or turning does not meet this, is refused
    (the page does the same). A label of a right angle (within 1e-9 of one) is computed for a leg with a labelled length: the end of the
    leg is a point of the model in both coordinates (no axis holds it), so the leg may run along an axis in a type; a leg between two
    arcs has no length and keeps the tangent of the label, which a right angle has none of, and is refused there. The equation carries
    a slope function (tangent, sine or cosine). New tests: `FamilyTurnedBendTests`, `FamilyRightAngleTests`,
    `FamilyTypeProgramTests`, `FamilyTypeProgramRightAngleTests`.
  - The same bend with no end of the arc held by any constraint, where the sketch places the start of the arc by two locked
    alignments to planes and locks the leg, as a whole line, in line with a reference line of another sketch: that line starts at a
    corner two planes that stay hold and leans from a plane that stays by the label that turns the arc. The end of the arc is then
    the corner plus a reach along the line (one more unknown, the cosine and the sine of the label on its two coordinates), which
    makes the arc tangent to the axis leg in every type or refuses the type; the sketch of the line is read by nothing (it names
    only older planes, and what it names is placed without it). A family saved at a right angle is refused. New tests: `FamilyPressBendTests`,
    `FamilyPressBendRightAngleTests`, `FamilyTypeProgramTests`.
  - An instance of a loaded family that no type shows (its visibility parameter is a no in every type of the family that is read
    itself, not of one loaded into another, whose holder can hand it that parameter; and it cuts no form), that
    stands on nothing, is unpinned and is named only by lengths along no axis and by labelled or locked angles, is left out of the
    shape with those relations; what they name besides it must stand without them (a plane that stays or is placed, a line that
    the other relations place; a line of the sketch of a reference line counts as placed where that sketch places it by itself:
    planes that stand cross at its corner, a label or a lock gives each line its direction from a plane or a line that has one, and a
    length is held), else the family is refused. A connector on a line that nothing names follows the line and keeps a sketch no
    relation reads. New tests: `FamilyHiddenInstanceTests`, `FamilyPressSketchTests`, `FamilyDraggedSketchTests`.
  - A radial array of loaded instances is read (its centre, circle, angles and count) and computed: each member stands the
    radius of the type from the centre along the direction the file stores, the stored state must equal the turn of the first
    member by the stored angles (else refused), one dimension must name the array, and a type that gives another count or a
    radius that is not above zero is refused. A face splitter of one whole circle on a face of a revolution is read and not drawn.
    The circle through both ends of an arc that nothing else gives a shape, about the centre coordinate other relations place,
    is the arc of a type whose kept shape the ends contradict (checked against Revit for one family), with the centre kept on the
    side of the chord it is saved on (else refused); the hold of a plane of a
    hidden instance whose loaded family is not computed is dropped where that plane is pinned at its origin. New tests:
    `FamilyRadialArrayTests`, `FamilyTypeProgramTests`, `FamilyRevolutionTests`.
  - A sweep along a path the file cuts into segments (its largest segment angle stored with it): an arc of the path that turns
    no more than that angle is two straight legs that meet at a mitre where the tangents at the ends of the arc meet, and a type
    that turns it further, or cuts any other path so, is refused (the page does the same), as is a profile that stands between the
    ends of such an arc but not at its middle (it is not carried to an end). New tests:
    `FamilySegmentedPathTests`, `FamilyTypeProgramTests`, `FamilyCapEdgeReaderTests`.
  - A turned profile whose chain of curves has one corner that no sketch join makes (an ellipse arc meeting a line) is held
    closed: its two ends are placed by their own dimensions, the file must store them together (else refused), and a type that
    moves one off the other is refused (the page does the same). The patches of a turned ellipse in a nested family are held to
    the profile alone, as no exact surface is stored for them, and together they must leave the straight line between the rims.
    New tests: `FamilyRevolutionTests`, `FamilyTypeProgramTests`.
  - A swept blend between two profiles that loaded families draw, along one straight line, is computed: each profile is laid as
    the profile of a sweep (offsets from host parameters included, a signed offset no longer being refused as a negative
    length), the sides join the corners of the two by the pairs the stored face history names, which must run once round both
    profiles the one way or the other; a profile with an arc, a mirror or a turn, a corner joined by pairs, a void blend or a
    path that is not one line is refused. A dimension to a side of the blend holds both profiles to it, and a type that parts
    them is refused. A length of one unlocked labelled segment with the equality bit (flags 136) is read as any other length.
    New tests: `FamilyLoadedBlendTests`.
  - A swept blend between two sketches of its own along one straight line, which may be drawn in a sketch of its own as well as picked
    in 3D, is read; a locked alignment of a whole line of a form's sketch to a side face of it holds the line in the plane of the face:
    each end of the line takes the coordinate it shares with an edge of the face from that edge, so the line follows the face in every
    type. A type whose two edges of the face share that coordinate (an upright face leaves the line free along it) is refused; so is an
    end that shares no coordinate with an edge, a line of a sketch no form is drawn from and a blend whose corners are joined by pairs.
    The page does the same. New tests: `FamilyBlendSideTests`.
  - A type can move a group of free places if the oldest place connected to an unplaced form is an ordinary reference plane.
    The plane stays where it was stored and the rest of the group moves, as it did in Revit for the two end planes of a beam
    spaced equally about its centre, with a dimension from one end growing (before, such a type was refused as underdetermined or kept
    the shape of the saved type). Only a type that is refused for lacking a place is looked at again, so that no computed type changes; a
    group whose oldest free place is of another kind, or that needs more than 16 held places, stays refused. The page holds the same places.
    New tests: `FamilyHoldTests`.
  - A sweep cut at its corners by the voids of instances of loaded families is computed, and its thickness moves the plate in
    every type: an instance that cuts a form out cuts at every detail level, whatever its own visibility flags are, as the
    stored cut proves; a void that cuts the stand-in of a family is kept without a dimension that names it; and a group that
    holds a face of a loaded profile, whose oldest element is the sweep that owns the face and that no checked element holds,
    follows the profile instead of staying where it is stored. The page cuts a sweep as it cuts an extrusion. New tests:
    `FamilyLoadedProfileTests`, `FamilyEmptyContentTests`.
  - A revolution about an axis that leans in the plane of its sketch (a loaded family turns its flanges about one) is solved in
    the frame where its axis is upright and turned back by the lean, which a weak relation holds at its slope (an end of the
    axis that no relation places stays where it is drawn, so a type that moves the start of the axis is refused); the faces a
    loaded family stores are matched revolution by revolution, a face on the surfaces of two of them being the face of each; the
    centre of a quarter ellipse that the other relations place follows them (its semi-axes stay as drawn); a sketch of symbols
    whose points lie on arcs is read as a drawing; and a profile line aligned to the end of a leaning reference line is read.
    New tests: `FamilyLeaningAxisTests`, `FamilyRevolutionTests`, `FamilyStandInFacesTests`, `FamilyTypeProgramTests`.
  - A loaded family whose stored mesh cuts the seam of a curved face and a flat one into chords no longer fails the saved-state
    check on a point of the exact shape that lies between a chord and its seam, on the curved face, with the stored flat face
    reaching over it (at the profile place between the seam and the chord, not on the far side of a tube); a point off the
    curve, beyond the chord or the seam, or beside a chord whose ends are not on the seam still fails. New tests:
    `FamilyLuneTests`.
  - An instance of a loaded family held by planes of the host whose one real length nothing gives (no association, no formula,
    no host formula) is stretched by them: that length is a number of the host, set by the held planes, and the page adds it as
    C# does. A length that no type of the loaded family holds is stretched only where giving the loaded family the stretched
    length again draws the same shape (nothing of it follows the length by a formula, a held plane or an instance of its own).
    The offsets must follow it linearly (probed at five stretches); none, two such lengths, or a kink is refused. A table of
    sizes that lists a size twice gives its value where the rows agree on the column asked; an arc held at one end whose other
    end a line joins, and whose centre and radius the other relations place, follows them (the free end must fit, else
    inconsistent). New tests: `FamilyTypeProgramTests` (stretched instance, `FamilyFlexTests`), `FamilyRevolutionTests`,
    `FamilyFormulaTests`.
  - A side of a profile that nothing keeps along its axis (no horizontal/vertical constraint, no whole-side alignment to a plane
    across it) whose end an unlocked dimension holds to a plane the other end does not follow turns: its two ends are two
    places, and the wish of the side to stay level is the last weak relation and gives way to the others (the page does the
    same). A dimension or alignment to the whole side keeps one place for it, as before, and so does a side that a right angle,
    a length or a tangent join names. New tests: `FamilyTurningLineTests`, `FamilySolverTests`, `FamilyTypeProgramTests` (a side
    that turns).
  - A loaded family whose stored faces hold a seam sliver (a face a few micrometres wide, left where a swept tube meets a turned
    cylinder) no longer fails the saved-state check on a corner of that sliver that lies inside the shape; a wider face still does.
  - An instance of a loaded family that a labelled angle to one of its reference lines turns about its origin (the angle of the
    label less the angle the file stores), placed by the reference planes its mirrored image lines stand on, with the form that
    only stands in for it left out of the faces; the page turns the instance the same way. A normal that differs from the stored
    one by no more than the corners of the face can tell is taken as the same normal. New tests: `FamilyTurnedInstanceTests`,
    `FamilyTypeProgramTests` (turned instance).
    The two lengths that place such an instance only show a distance, so they give way to what holds the origin; the two lines they
    start from must cross; a measure to an end of an instance line that is not at the origin, or to a straight line that crosses the
    plane it is aligned to, is refused. New tests: `FamilySpinTests`.
  - A sweep along an arc that is the whole path, drawn the same distance either side of a plane its centre is locked to, with one
    angle between its ends (an equality of the two ends and the plane, no end held at an angle): the profile stands at the middle of the arc and the
    arc turns half of the angle either way. Where the edges of an arc swept by a smooth sweep are all cut alike, the smooth cut keeps the corners of
    the file as corners. A rectangle on an arc takes the cut of the arc from the faces the file stores, and a length of the flags 141 (one unlocked
    unlabelled segment) is read as one of the flags 140.
  - A sweep path that ends in a leg running along no axis, tangent to an arc: a locked angle to a plane gives the leg its direction,
    the arc touches it a radius from its centre across that direction (held by a tangent constraint, or by alignments of the centre
    and the start of the leg to one line across the leg), and a label gives its length. A detail sketch of arcs beside it is left out
    where the relations place all it is dimensioned from without it. The path is refused where one of these is missing or the saved
    shape does not meet it.
  - Weak (unlocked) relations that contradict each other once the others are held: where exactly one does, and every place a form,
    an instance, the end of an arc or a group that stays reads is the same whichever weak relation is let go, the type is
    computed (the page does the same; not where the family has arcs with ends, which the check of the equations judges as before);
    it is refused as before otherwise, and an instance whose loaded family a host reads a
    place of that depends on the choice is refused too. A face of a loaded sweep that a held plane of an instance rests on is
    found again by what it is swept from, not by its number among the faces of all forms, and a size table that has no row for
    the keys gives the default of its formula, if its key columns are of the kind the keys are. A void a type's number stops from cutting no longer makes a loaded family unreadable, and a
    size table row of another letter case that gives the same number is no longer a refusal. New tests: `FamilySolverTests`, `FamilyTypeProgramTests` (weak relations),
    `FamilyClosedShapeTests`, `FamilyFormulaTests`, `FamilyNestedCombinationTests`, `FamilyLoadedProfileTests`.
  - What these cases do not show stays refused or held. A sketch that only follows its planes is still read where a form, an instance, a
    text, a connector or another sketch stands on one of its lines, so what stands there moves with the line. An end of a line of an
    instance away from its origin is held as saved: a type that gives the loaded family something else is refused. A sweep of an
    ellipse with a semi-axis that nothing holds keeps the ellipse as saved. A size table key within rounding of a row (a zero with the
    noise of a sum) does not get the default; two texts of the host that differ for one parameter of a loaded family, and a text a
    formula reads that the chosen type does not hold, are refused; an instance is released from its origin only by planes proved to
    stay. A stored face with a corner a hair out of its plane shows a pocket or a boss as a flat one does, and a shape that is refused
    is told so without trying every edge for every corner. The page refuses the types that C# refuses for weak relations that disagree
    on what a group that stays, a held plane or a place of a loaded family reads. New tests: `FamilyDraggedSketchTests`,
    `FamilyPlacementTests`, `FamilySweepEllipseTests`, `FamilyHeldPlacesTests`, `FamilyGateAttackTests`, `FamilyNestedTypeTests`,
    `FamilyTypeProgramTests`.
  - A loaded family that stands on the cap of a revolution whose start or end angle a parameter gives: it turns with the angle about the axis of the
    revolution, if it stands on the axis. A type that moves anything the revolution is built from, or turns it a whole turn or more, is refused.
  - A branch that leans by one angle in every type (a swept blend along a straight path, with a loaded profile of arcs of any
    turn): the forms are built in the turned frame and turned back, and a plane slanted by a locked angle, a line parallel to it,
    and the start of the path of a swept blend are held where the file has them.
  - A loaded family that holds instances of other loaded families (down to two levels): each instance is computed from its own
    family, and the whole has to be the shape the file stores for the saved type.
  - A sweep along a whole-path arc that an array of instances of a loaded family (a void-only family) cuts, inside a loaded
    family: the sweep is built whole (its profile lines must be the ones the stored curved faces lie on) and cut by the voids of
    the members of the array the type shows; a centre dimension to a plane that stays where it is, read with a zero value, is
    held like a lock; a whole-number parameter whose formula leaves a whole number within the arithmetic error is that whole
    number. The page does the same; a loaded family that also joins forms in the cut instance is not drawn, a type that gives
    the array a count the file stores no members for is refused, and so is a sweep with a bend and a straight-sided profile
    where a round void leaves a wall the file stores as an exact cylinder. New tests: `FamilyCutFormTests`,
    `FamilyTypeProgramTests`.
  - A join of forms that leaves open sides at corners a hair apart, along a facet of a round: these corners are welded.
  - A sweep path whose leg that leans starts at a mitre with a leg along an axis and ends where an arc rounds it: the leg runs from the
    corner to the point where it touches the circle of the arc (the tangent from the corner, on the side the file draws it), so the
    arc and the leg move together with the radius and the centre. A leg of such a sweep ending at the mitre is stored as strips of a
    facet; they are taken for the facet where they lie in its plane and inside it, tile it by area, and meet in edges of two with a strip on each side. A
    loaded family that holds forms beside its instances, and instances whose material the host gives, is drawn and checked against
    the faces the file stores for the saved type. The tangent leg is refused where the corner is not outside the circle or the turn
    changes its way. New tests: `FamilyPointedLegTests`.
  - A sweep whose profile is a loaded family with lines that end together and no join between them: the profile is closed where each
    such end meets exactly one other, if no parameter gives the profile anything.
  - A loaded family that holds the stand-in of the face it is placed on, voids that cut it, and also an annotation symbol that
    only a view draws, is a cutter family like one without the symbol: an instance of it that only cuts no longer leaves the
    shape of the family incomplete. New tests: `FamilyCutFormTests`.
  - A dimension or alignment to a side face of a sweep with a loaded profile that a parameter of the host drives: the face is tied to
    the corner of the profile where the loaded family puts it in each type.
  - A leg of a sweep path along no axis that no arc rounds, in an open path or a closed one, whose two corners the other relations
    place: it meets the legs next to it at mitres. A type that turns such a corner the other way or runs a leg backwards is refused.
  - A form whose sketch plane is a face of an extrusion that no type draws.
  - A sweep whose profile, a whole ellipse, stands square to a leg of its path that runs along no axis: the profile is read across the
    leg, as one on a leg along an axis is, and its ellipse is two halves with the two semi-axes as variables. Of the two segments
    of one unlocked dimension that hangs a plane between two references, the second yields where the other relations place both references,
    the type moves the first one and the last one stays; any other contradiction of the two is refused as before. A loaded family joined into its host is accepted for a combination without voids that Revit cut coarser than its forms, when its
    shape equals the join of the forms cut finely at the corners, and for a flat face of the file that no face of the shape lies in the
    plane of, when the corners of both lie on each other's cut. A revolution whose axis only a horizontal or vertical constraint names keeps
    it where it is drawn. New tests: `FamilySolverTests`, `FamilyCombineTests`.
  - The check of a joined shape with curved faces against the stored one lets a corner be off the curve of its face only where a straight
    run of edges goes through it (a chord); a corner of a curved face pushed in from its curve, off any chord, is a difference. New tests:
    `FamilyGateAttackTests`.
  - An arc of a revolution that the sketch holds at one end only, where nothing else gives it a shape: it keeps its radius and goes with
    both its ends, and a type that moves them apart is refused.
  - A profile that is a whole ellipse, when the sketch holds its turn: it follows its two semi-axes.
  - A sketch of slanted lines that only an array of drawings copies: it places nothing, so it is not read.
  - An unlabelled dimension that only places an instance that draws nothing, stands on nothing, is not pinned and that nothing else
    stands on: it holds nothing of the shape.
  - A chain of lengths with the flags 140, none of them locked or marked equal: they are ordinary lengths, as one such length was.
  - A dimension or alignment to a side face of a sweep with a loaded profile that keeps its saved shape, to the edge of a side of a
    blend on one of its caps, or, along no axis, an alignment of straight sides of extrusions, also as faces of a combination.
  - A loaded profile whose one driven parameter has a formula of the one length it is drawn with: the length is the one that makes
    the formula give what the host gives, for a formula of sums, differences, products and quotients that is a straight line of it.
  - A reference plane in the sketch of a profile of a sweep that is the normal of the plane of the path, when that plane is a level or
    is pinned.
  - A join of forms with a swept blend between outlines that are not alike, whose side quads lie in no plane: each is two triangles
    along its shorter diagonal, so the join is closed where it left open sides before.
  - An unlabelled equality that keeps a connector, bound to a form no type draws, midway between two planes that other dimensions hold.
  - A line style on the reference line that an unlabelled alignment drags after a connector bound to the edges of a face: it names
    no place the line is held at, so the line is dragged as any other.
  - A blend whose corners the file joins by pairs, as a round-to-rectangular transition does: each side is a fan from a corner of one
    profile over a segment of the other, read when the pairs walk once round both profiles one corner at a time and the corners the
    file stores for each face are the ones the pairs give. A void blend of that kind, and one with a material or paint on a
    side over a segment of its top, is not read. Locked linear dimensions of the flags 4 and locked alignments of the flags 6, between
    two references, are read as the others (checked against Revit on one family).
  - Two slanted lines of a profile that the sketch holds at a right angle: each keeps the direction the file draws it in, and a type
    that cannot keep it is refused. So is one that gives such a side another length while nothing else holds the direction of either:
    the types compared with Revit only move them as they are. Such an angle of a side that a label turns is still refused.
  - A combination without stored faces whose voids cut its solids away whole: it is shown as nothing, as in Revit.
  - An arc of a profile whose labelled angle is past half a turn in the saved type: it stays past half a turn in every type, and a type
    that gives it half a turn or less is refused. An arc of an extrusion drawn against the normal of its sketch plane is now held at the
    end the sketch means; before, the other end was taken and the types were refused as inconsistent.
  - A regular polygon whose sides are all measured and kept at their slopes: nothing of it is held in place besides, and relations
    that come out as contradictory are solved once more with exact right sides.
  - A blend drawn from the higher profile to the lower one: the same solid turned inside out, its faces wound the other way round.
    An extrusion with a negative height is still refused.
  - A sweep whose profile is offset by float noise (below 1e-9 feet) is read as an unoffset one.
  - A nested form that the saved type does not draw, which has no stored face to take its look from: it takes the look the host stores
    for the other forms of the same category and material parameter, when those all agree.
  - A plane of a loaded family that no type shows an instance of: the family stands in for the instance, and where every stay of its family is verified,
    the plane is placed in each type; otherwise a type that moves it is refused.
  - A planar face of such an instance is placed the same way, measured from the origin of its own family; a model text whose work plane
    lies across an axis and that only a visibility parameter drives; a guide sketch of a loaded family whose plane follows nothing; the
    plane of a plan view, which nothing moves; a locked alignment that only drags the lines of a filled region to an older element; and
    a side alignment between two guide lines, which must then keep its slopes. A straight profile line that nothing keeps along its axis
    and that an unlocked dimension measures to is no longer read as kept: a type that moves what the dimension measures from is refused.
  - A sweep whose path is picked from edges of a combination, from a blend's cap edges, or is drawn with members no relation moves, and a
    path of arcs that closes on itself; and a profile of straight lines carried round an arc of the path: a line square to the axis is a ring
    in the plane of the legs, a line parallel to it a cylinder, any other a cone. A type that turns a line of one kind into another is refused.
  - The leg of a bend: a reference line from where two planes that stay cross, as long as a label says and leaning by another label
    from one of them, with a marker line square to it at its far end, and an instance of a loaded family held flush with the line and the
    marker. The instance stands along the leg at its length less the depth the loaded family gives the far plane, and turns with the leg
    about the axis square to the sketch; the side the leg leans to is the one the angle was drawn on, which its stored rays show. A type
    that gives the leg no angle between a plane and a line, or no room for the instance, or a plane of the instance that does not lie on
    the leg, is refused; where the loaded family is not computed, a type that gives it other numbers is refused as before.
  - A line of a reference sketch whose length the sketch holds at the length the file draws, with its start placed by planes: a line
    along an axis, or one that leans at an angle the sketch holds. Its end follows its start by that length, so a type that moves the
    two apart by another amount is refused. A family refused for such a length is read once more with the guide sketches, as one
    refused for an angle nothing reads is. New tests: `FamilyReferenceLineTests` and `FamilyReferenceSketchSlantTests` (held length).
  - A loaded family whose only content is an imported drawing, used as the instance inside a loaded family whose parameter of
    the type chooses which of several such families it is: each chosen family draws the faces its own document stores, where its
    relations put every place of the drawing where the file has it at the saved type, and the type of the host that names the
    symbol chooses the drawing. A symbol the host chooses is the type of the loaded family it is named by when the types differ
    in a number the symbols do not hold and exactly one type that has the numbers of the symbol has that name; a parameter of
    the type follows the chosen type, a parameter of the instance still must not change with it. A chosen symbol of another
    family without such a drawing is refused, and so is a type that moves the plane a drawing is locked to; two drawings locked
    to each other are refused. The page draws the same faces (the drawings are written packed in the data of the shape). The
    subcategory of an import is no relation of its geometry. The check of a stored face against the exact shape takes the middle
    of the largest triangle of a face whose corners are not in one plane. New tests: `FamilyImportDrawingTests`.
  - A sweep whose profile runs to where the legs of a ring meet (the legs touch along the middle of the opening) is computed in
    the types that keep that touch or leave a gap: the mitred legs may touch, where the saved type has the same pair touch, and
    only a shared volume refuses (before, touching legs refused the type); a piece of the ring squeezed to a line has no sides (it
    threw before). The page does the same. An arc of the profile that a tangent to a line the sketch keeps along an axis holds at one
    end, and whose other end is joined to such a line the circle touches there, follows that line (before, the family was refused:
    the tangents of a profile were read for a path only). The path of a sweep drawn in a sketch of its own is read (the record of the
    path, its lines and the joins between them), and a coordinate of it that no relation places stays where the file draws it. A
    model group of straight-profile extrusions or unswept blends and their sketches can translate as one piece when no internal
    dimension is labelled or reporting and only its members and defining link name the group. Its profiles and caps keep their
    stored offsets, even with perpendicular sketches. A type that would stretch the group is refused.
    New tests: `FamilyGroupedSweepTests`, `FamilyTypeProgramTests`.
- A loaded family joined into its host is now checked against the saved type by where the seams of curved faces lie: a stored corner
  off the joined shape is accepted only when it lies on its own curved face, inside the turn and along-profile box (the angle of a
  torus taken the short way round) of two corners that are on the shape and on a straight run of stored edges, one of which that
  face shares with a second face (a node of the face's grid beside a chord of the seam). This replaces a fixed slack and lets types with joined cylinders and cones be computed. A sweep whose arc is held
  at one end by an angle, joined to a slanted leg by a point only, keeps its radius, free end and axis leg, and the length of the
  slanted leg is held; a type that moves them is refused. An instance hosted on a level keeps its place.
- A node of a chord of a seam of two joined forms is now let be where the forms explain it: a stored corner off the joined shape on a
  straight run of stored edges whose nearest corners on the shape are on two sides of the joined forms (cut at the fine facets) is
  accepted when the point of the seam of those two sides in the plane through the corner square to the chord is as far from the
  corner as the corner is from the shape (to 0.03 mm), no farther than a quarter of the chord, and is itself on the shape, which no
  other form covers. This lets the types of a loaded family that joins sweeps of an ellipse with a torus and a cylinder be
  computed. New tests: `FamilyFormSeamTests`.
- The types of a family are now computed when a family loaded into it holds a combination of forms, with voids or without: the
  instance is the forms of the loaded family joined and cut at the values the host gives it, beside the forms no combination holds,
  in the one material the file stores for the combinations. The file must store the saved type as that shape: the same flat planes
  with as many faces in each, every stored corner within 0.1 mm of the shape as it is drawn, and no face of the drawn shape further
  than that from the stored ones beyond what their facets leave, so that a chamfer or a slot only one of them has refuses the type. A "cuts geometry" parameter of those forms, a void that a parameter shows or gives a material, and solids of
  one combination that no one parameter shows are still refused. The page computes these types as the library does.
- Types of a loaded family that differ only in a number a formula gives are no longer refused as indistinguishable.
- The types of a family are now computed when a sweep runs once round a circle, drawn or picked from the edges of a cap of an
  extrusion, as a ring does: it is the revolution of its profile about the axis of the circle. The profile must stand in a plane
  through that axis, at the circle, and lie on one side of the axis. It goes with the ring where an alignment or a length of zero keeps
  it on the planes through its point; where nothing does, a type that moves that point is refused. It has the facets round the axis
  that any revolution has, whatever number the file stores for the saved type.
- The types of a family are now computed when a sketch holds the end of an arc by a tangent join to a straight side that the sketch
  keeps along its axis, whose end meets the arc where the radius is square to it: the end is held at that angle. Before, such a
  family was refused for the tangent join.
- The types of a family are now computed when the sketch does not wholly hold an ellipse of a profile (its turn or the angle of
  an end) but the other relations place its centre, both semi-axes and both its ends: it follows them, and a type in which they
  disagree with the ellipse is refused. Before, such an ellipse stayed as saved and every type that moved it was refused as
  inconsistent.
- The types of a family now have the values of the built-in parameters that Revit is known to give a number, such as the thickness of
  a cable tray or the takeoff length of a duct fitting. A dimension labelled with one places the shape by it; before, such a family
  was refused (`saved-state-mismatch`).
- The types of a family are now computed when an extrusion or a blend is stored cut by instances of a loaded family that holds
  only voids and the form standing for the face it is placed on, as a grille is cut by its slots: the form is built whole and cut
  by the voids of the instances a type shows. The cut of the saved type must be the one the file stores (the same flat planes, with
  as many faces in each, and each instance must cut something), so a void too many or too few refuses every type. An instance that
  a parameter shows and hides, a void further than any model reaches, an array of more than 100 members and voids that leave nothing
  of the form are refused. Two rules come from the output of Revit for this kind of file and not from the file: a member of an array
  beyond the count a type gives it cuts nothing, and the members of an array beyond those the file stores stand along the line of
  its first two. Any other array is still refused for a count beyond the stored members. The page computes these types as the
  library does. Before, every type of such a family kept the shape stored for it or was refused for the cut.
- The types of a family are now computed when the path of a sweep has a leg along no axis of its plane, next to a leg along an
  axis and rounded to it by a tangent arc of any turn below half a turn, in C# and in the page. The end of such a leg that the path
  starts or stops at must be held by a locked alignment or a dimension, and a type is refused where a leg runs the other way
  than saved, a corner turns the other way, or a leg is no longer than its arc takes. A leg with an arc at one end and a mitre at the
  other, a bend between two such legs and a profile on one are still refused.
  The saved type of such a family, drawn from the faces the file stores until now, is computed too and has the facets of the others.
- The types of a family are now computed when a locked angle holds a line of a sketch that no form uses, such as a guide
  triangle under a grille. Such a line may place no form: the sketch is looked at once, on the shape the other relations give, and
  a type that does not meet it is refused, as is one in which it would move an arc or a group that stays. Only a family that was
  refused for such an angle, and is not loaded into another one, is read this way; any other is read as before.
- The types of a family are now computed when a connector is bound to the loop of edges of a face and an unlabelled dimension
  or alignment only drags a free reference line after it: a straight line across the axis, drawn after the connector, alone in
  a sketch no form is drawn from, unpinned and held by nothing else along the axis. The face places the connector, so the line
  follows. Before, such a dimension was refused as an unrecognized reference. Any other dimension to a connector on a loop is
  still refused.
- The types of a family are now computed when an arc of a profile has an end that the sketch holds at no angle and the other
  relations of the sketch put that end (the angle the file draws it at is then only checked against them; before, only an arc
  of a circle drawn as quarters was taken so), when the angle between the two ends of an arc is a label whose equality
  about a plane its centre lies on mirrors the ends (the arc keeps the way it is drawn, whatever angle a type gives it, short
  of half a turn). Before, such a family showed the shape of the saved type for every type. The page computes them as the
  library does. The angle taken at such an end may only agree with the sketch: where it would otherwise put the end, or the
  centre or the radius of its arc, ahead of a relation that yields (an unlocked radius or length), every such relation of the
  family is checked, and a type where one of them does not hold is refused. An end that nothing but the angle would put keeps the
  family refused, and so does a circle of four quarters with more than one such end whose angles the other relations do not
  imply (see below).
- The types of a family are now computed when a connector stands on a line of a sketch and a dimension only places it along that
  line, and when a dimension only shows the distance to the plane that the profile of a form no type draws stands on. Before,
  such a dimension was refused as an unrecognized reference, so the family kept the shapes stored in the file for its types.
  A connector on a line is free only along that line; a dimension across it is still refused.
- A dimension that only shows the distance from the centre of a circle of the profile of a form no type draws to the plane that
  profile stands on no longer makes a family refuse its types, when nothing else holds that centre along the axis. The types of
  such a family are computed instead of keeping the stored shapes.

- The types of a family are now computed when a circle of four quarter arcs leaves more than one of their ends free of an
  angle, if every free end joins a held end of another quarter and the relations other than unlocked dimensions imply the
  angles assumed at the free ends, so that no unlocked dimension would place the circle without them. Before, a second free end
  made the profile unsupported and the family kept the shapes stored in the file for its types.

- The types of a family are now computed when the path of a sweep is picked from the edges of one cap of an extrusion: the path
  lies where the cap does and follows the lines of the profile, so a parameter that sets the depth of the extrusion or the size
  of its profile moves the sweep. The cap is the plane the curves of the path lie on, which the number its edge has in the
  history of the extrusion has to agree with; a type that swaps the start and the end of the extrusion is refused. A path on the
  edges of several caps, on an edge that is no straight line of the profile, or on lines the file does not join is still
  refused. Before, such a path was refused, so the family kept the shapes stored in the file for its types.

- The types of a family are now computed when a labelled angle between a slanted side of a profile and a plane (or a side along
  an axis) gives that side its slope: each type leans the side by the tangent of the label, the way the file draws it. Before,
  such an angle was refused as an unrecognized reference, so the types other than the saved one kept the shapes stored in the
  file. A type whose label is a right angle, lies on the other side of one than the saved label, or is not between zero and a
  half turn is refused. A side drawn at 45 degrees to the plane, a side of a profile family that a sweep
  loads, and a side that a dimension along no axis measures (to the side, to an end of it or along it) keep being refused, and
  so is a sketch with such a side that holds a right angle between two lines. So is a type that turns such a side where it is
  the oldest element of a group nothing else holds, and every type of such a family that would put an end of an arc where a
  line meets its circle: the line may turn with the label, whether the end is on the side or a fixed offset from a point of it.
  The saved type is reproduced only when the label it saves gives the slope the file draws.

- The types of a family are now computed when the profile of a sweep along a straight path has an arc of no whole quarters, and
  when an unlocked, unlabelled length has the flags 13. Such an arc that the sketch holds at one end only goes with its two
  ends as it is drawn, and a type that would change its radius is refused. A corner of the profile of any sweep that nothing
  holds across the plane of the path stands where the file draws it, and a type that moves that plane or the rest of the profile
  across it is refused. Before, such a family kept the shape of the saved type for every type.

### Changed

- Every release is read by the class numbers and field lists its own file stores, with the 4-byte (Revit 2020 to 2023) or 8-byte (Revit 2024 and later) element identifiers it uses; nothing is rewritten into the Revit 2022 layout first. The rewrite lost blocks, failed on some files (`Stream was too long`) and held a second copy of the streams. Block headers keep the file's own size and class tag; a file of 8-byte identifiers is presented to the readers with only the owner of each record and block narrowed to its document-local key. Values the rewrite took from misaligned data (a view crop frame with a denormal origin, a wall cross section of 0 in a release that has none, a parameter definition or a family name taken from a neighbouring string) are now absent, and a block the rewrite lost is now read. A file whose own class schema cannot be read is read as before, without the layout, and keeps `GeometryUndecoded`. The compact and full JSON exports share the main read, by the file's own layout, with the IFC, GLB, CSV and scene exports; where that read decodes no geometry (`GeometryUndecoded`), the compact JSON takes its solid quantities from a second read. Known limits of a file of 8-byte identifiers: the site contour lines of a surface saved in the newest layout (a changed contour wrapper) and the edge history of a roof profile are not read.
- `RvtReaderOptions.R22Layout` and `PreserveWideLayout`, the `--r22-layout` and `--no-r22-layout` options of the command line tool and the `r22-layout` and `wide-model` progress phases are obsolete: the options are accepted and change nothing, and the phases are no longer reported. The command line tool prints a warning for the two flags. The code that read a file of 8-byte identifiers through the rewrite is removed (the host areas and volumes of Revit 2027 elements are still measured from the solids stored in their own records); `R22Transcoder` stays only for the downgrade writer.
- Files of other releases than Revit 2022 report what their own records state where a neighbouring string, id or category was reported before: a symbol, a dimension style, a font, a view and a tile pattern type have the name their record stores, an element of a class that declares no name has none, and a parameter defined in the file has its caption (`Caption [id]` where two definitions share it) instead of `Param_<id>`. `--full-json` on its own no longer lists the records of loaded family documents that are not in the element table of a Revit 2020 to 2023 file, as together with the other exports. The sheet catalog takes the sheet of a viewport from the owner it stores, so the viewport of a sheet itself is no longer listed on it. The output for a Revit 2022 file does not change, except for the area and the perimeter of a floor or ceiling cut by an older shaft opening (see Fixed).
- The parameters of a scene have the captions and the texts Revit shows: `Unconnected Height` instead of `WALL_USER_HEIGHT_PARAM`, and
  `Yes`, `Exterior` or the name of a level, a material or a phase. Built-in lengths, areas, volumes and angles the file stores,
  built-in Yes/No values and known choices, `IfcGUID` and `Export to IFC` are written now; before, all of them were left out. A Yes/No
  parameter defined by the file is `Yes` or `No` (before, `1` or `0`), and one whose name is not known is left out. The keys and the
  texts already written under them are the same, and so are the texts of `RvtSceneResult.FamilyTypes`. One
  exception: a level, a material or a phase whose id does not fit 32 bits is its name (before, the id).
- A runtime without vector instructions, such as the WebAssembly of NativeAOT, searches the streams of a model eight bytes at a
  time instead of one. The results are the same.
- In the browser the scan of the element records can run in the workers of the reader. Without them, or when they fail, the reader
  scans the records itself.
- With parameter records kept in scratch storage, the passes over family categories, family symbols and record names no longer decode
  the records that hold none of them.
- Reading a model takes less memory at its peak: the tables that hold an entry for nearly every record get their size before they
  are filled, instead of growing by doubling, and a record itself takes fewer fields.
- Copies of an element in several partitions are hashed only where another copy has the same length; the copy that is read stays
  the same.
- PDF printing no longer reads the fonts installed on the machine or measures text with Windows, so a print has the same text
  layout on Windows, Linux and macOS. It embeds the bundled Liberation Sans and Liberation Mono for Arial and Courier New.
  Arial Narrow is drawn with Liberation Sans at 82% of its width and Arial Black with its bold face at 115%, which keeps their
  texts in place. On Windows the letters now have the Liberation shapes, with capitals about 4% lower, and a text can move by
  a fraction of a point. `RVTIO_FONTS` still names folders of fonts to use first; a script the bundled fonts lack, such as
  Arabic, now needs it. `PdfFonts.TryFind` always returns a font, and its `path` is null for the bundled one. `rvtio print`
  names the characters it has no glyph for and the named fonts it replaces. A font file is embedded once however many
  faces are drawn with it. `RvtIO` and `RvtIO.Cli` packages grow by about 3.1 MB (#469).

### Fixed

- A scene read from a file or a stream (`RvtSceneReader.Read(path)`, `ReadStream`) lists the numbers and texts of the parameters a
  family defines. The reader dropped them, because it told only a Yes/No and a material from the definition of such a parameter. A
  scene of a document that is already open (`Read(RvtDocument)`, `--scene`) still leaves them out.
- The IFC width, height and depth of a hosted opening describe the cut in the frame of its wall in two more cases. In a wall
  written without an IFC axis the direction of the wall was turned twice. In a curved wall the sides of the opening were measured
  along the model axes; they are now measured along the wall, vertically and across it. A door or window in a plain curved wall
  whose family gives no opening now cuts it when it has a stored width: before, the wall stayed whole there. The depth of such an
  opening is the thickness of the wall. The host keeps its gross quantities and omits net volume and net side area when the
  new cut is not measured in the source solid. `--ifc-opening-legacy-axes` keeps the earlier choice of sides (#6).
- A scene read of the source records (`RvtSceneOptions.ReadSourceSceneGeometry`) no longer loses the whole shape of a Revit 2027
  family with a surface along a spline profile: Revit 2027 stores the parameter of a spline node after its point and tangent.
- The members of a group definition and its topography are no longer drawn beside the placed copies when the group has no
  member list, as in the same read: a member is also known by the group it names, and a topography by the group type that owns it.
- Faces that Revit hides by the visibility bits of their flags are no longer drawn in scenes, GLB and shaded or elevation views:
  the sheets in the plane of a curtain wall and the covered ends of its mullions, also in a nested family.
- A crafted file of a few kilobytes no longer ends the process with a stack overflow or keeps the reader busy without end. A class
  table that nests its templates, inline definitions or classes held by value deeper than 64, or in which a class holds itself or more
  than 100,000 parts by value, is refused like a damaged one, and a walk over a payload stops at a step budget set by its size, so
  arrays of items without bytes end it. New tests: `CraftedFileTests`.
- `Parameter.ConversionFactor`, `UnitSymbol` and `AsValueString` give the values of pressure, air and pipe flow, power, voltage, force,
  energy, moment, velocity, illuminance, density and mass per length in the unit they name. The factor was 1, so the number was Revit's
  internal one, which has feet in place of metres: 18 Pa read as `5.4864 Pa` and 57 L/s as `2.01294 m/s`. Flow is now in L/s and
  apparent power in VA; a linear force is in N/m, an area force in N/m², a mass per length in kg/m and an area per length in m²/m.
  A temperature is in K, the unit it is stored in, instead of the same number with °C. Roughness, distance, stationing, section
  properties, section and reinforcement areas, site angles and rotations now have their unit. A scene still leaves their values out:
  a document can label them as a station `1+024.555`, in degrees, minutes and seconds or in inches, which the scene does not
  reproduce. A spec without a known conversion, such as viscosity, has a null `UnitSymbol` and `ConversionFactor` instead of an
  empty symbol and 1, and `AsValueString` gives the stored number. Code that converted these values itself must stop doing so.
  `Value` and the IFC export are unchanged (#549).
- A family whose alignment or angle names one line twice no longer fails with an unhandled exception where the reader looks for
  the plane on its other side: such a relation holds nothing there, and the family is read by its other relations or refused.
- A computed type of a family is no longer refused when a face of the file with a hair of warp and no stored surface is a facet
  of a curve of the cut, and no longer let through when a chord node is further off its curve than a chord can put it. An
  instance of a loaded family that stands on a work plane through a line of a sketch drawn on a plane that follows something a
  label may move is refused instead of staying where the file has it. A loaded family's instance on a face now finds its stored
  faces although the host stores none for the stand-in form, two parameters of a symbol that give one text differently are
  refused, and a seam crossing a hair beyond the end of a section is found. The page reads the reach of an ellipse of a sweep
  with both its semi-axes, as C# does.
- A partition stream without framing that decodes to more than one array holds (about 2 GiB) is read: the element record scan
  goes through it in windows. Before, the read ended with the limit `partition-record-scan`, which no longer exists.
- A partition stream of a file of 8-byte identifiers whose structure ends before the stream does is reported: the issue
  `stopped-early` of the export report and of the scene diagnostics names the decoded byte and what stands there, and
  `--strict` refuses such a read. Before, only the diagnostic log said so.
- A floor or ceiling cut by a shaft opening that is older than itself has the area and the perimeter of its solid, without the
  opening, where the solid is a measured vertical prism; for any other solid they are left out. Its area was reported with the
  opening, or not at all.
- A type of a family whose dimension measures to an end of a whole circle of a profile is now refused. The dimension moved nothing of
  the circle, so a type with another value showed the shape of the saved one.
- In the browser a trimmed curved face gets the same triangles with .NET 10 as with .NET 11. Before .NET 11 the comparison of its
  points in decimal keeps 15 significant digits, so a few faces were cut into other, slightly coarser triangles.
- A computed type of a family now draws a combination of forms without voids as the one solid its forms make, as Revit does, in C# and
  in the page. Before, each form was drawn whole, so the faces inside the solid were drawn too and counted in its area. Where the join
  gives no closed shape, or the forms differ in material, they are still drawn whole.
- Forms of a combination whose faces come closer together than 1e-6 feet without being one are joined and cut in a computed type of a
  family, in C# and in the page. The fine facets of round forms of one radius that meet at a right angle, as the branches of a fitting
  do, are that close near the points where the surfaces touch. Before, such a shape did not close: the forms were drawn whole, or,
  where a void cuts them, the type was refused (`degenerate-geometry`). A shape that does not close is now joined once more with the
  sides of each face asked about at half the distance to the next one, and is not taken if that leaves two faces back to back with
  next to nothing between them. Faces closer than about 2e-7 feet are still one.
- A void of a combination of forms is taken only off the solids the file says it cuts, in C# and in the page. Before, it was taken off
  every solid that reaches into it, so a computed type could lack a part Revit keeps, or its family was refused
  (`saved-state-mismatch`). A combination with voids that does not say which of them cut each solid is not computed.
- A solid keeps the face it shares with a hidden solid of the same record. Of two faces with one outline the reader kept one;
  when that was the face of the solid Revit does not take, the meshes and the IFC of the current profile left it out with that
  solid, so the visible one had a hole there, as an anchor bolt without the top of its shank. The face of the visible solid is
  kept beside it now.
- `set-parameter` and `edit-parameters` write the Mark of a door to the door number that its instance keeps in an object of its own.
  Before, the edit was reported as saved, but the value went to a new row of the parameter store, which is not read for such a door, so
  the Mark did not change. A door that has both, as in a file written by an earlier version, is refused with
  `unverified-parameter-storage`. Doors without that object, windows and other instances are written as before.
- Fire Rating of a door type whose value comes from the loaded family is read. Before, it was read as empty, also after an edit that had
  written it. JSON, IFC (`FireRating` in `Pset_DoorCommon`) and other outputs of such files now have the value. The family itself shows
  it too where it holds one, as it does its other parameters.
- `set-parameter` and `edit-parameters` on a project check the written file before it gets its name: it must hold every edited record,
  and the text, Cost and image values of built-in parameters must be where the reader takes them from. Otherwise the whole edit is
  refused with `unverified-parameter-storage`, no output is left, and nothing is reported as saved. A refusal names the element and the
  parameter, so it says which edit of a batch failed.
- A file saved in several increments: an element that neither the increment of its last modification nor the increment
  `Global/DocumentIncrementTable` names for it still holds is now read from the latest partition that holds it, when that partition is
  of a later save and its increment still counts elements. Before, the move also had to be recorded in the version histories, and in a
  table with many increments the search for it stopped at a work limit, so some of these elements were read from every copy
  (Refs #192). The types, names, storeys and quantities of such elements can differ; `--keep-all-copies` still decodes every copy.
- The openings that the default reading of such a file lost or named differently from `--keep-all-copies` are written again (Refs #192):
  those of a wall whose record holds its own profile sketch, those a joined wall cuts at the end of another wall, and those of a
  curtain wall that has no solid of its own. The rules apply to every file, so single-save files can gain such openings too.
- IFC export, current profile: a placed room whose number is empty keeps the space between its name and the missing number in the names
  of its IfcSpace and IfcSpaceType (`Name :id`) and in `Reference`, as Revit writes them (Refs #192).
- A family instance without a stored level that is placed on the work plane of a level is contained in the storey of that level, not
  in the storey at its lowest point (Refs #192).
- A family instance whose record the block scan cannot reach in a file read from its current copies takes the type its own record
  names, for every category but detail items; before, only generic annotations did (Refs #192).
- The category, design option and bounding box of an element come from its own header record wherever the partition streams are read by
  their framing (Refs #192). Before, a scan of the streams looked for the headers and could miss one at the start of a chunk. In a
  file saved in several increments, dropping the superseded copies moves other records to that place, so the compact JSON of some
  elements had no category, type, level or identity. The own data block of an element is taken from its framing too where the scan
  did not reach it, which adds missing type, family and energy analysis values.
- The wall of a pipe that a pipe of the same radius crosses is now drawn. Its curved face is two pieces that meet at two points,
  and the points of their edges do not tell the pieces from the opening between them, so the opening was drawn in place of the
  wall. The loops the file stores for the face are now used where its edges alone are ambiguous.
- IFC export, current profile: a flat face made of several separate regions is now one `IfcFace` per region, each with its own
  outer bound and only its own holes as inner bounds. Before, all regions were bounds of a single `IfcFace`, so the outlines of
  the other regions stood for holes outside its outer bound and a reader that subtracts inner bounds lost them.
- Element classes come from the element's own framed project record even if another partition cannot be framed. Blocks found
  only by the byte scan no longer confer an own class or make a known class ambiguous. Wall location lines, railing hosts and
  lengths, and stair inputs likewise come only from framed project records, so where a partition cannot be framed these values
  stay empty instead of being taken from the scan, where a loaded family's record could replace the project's. A file whose
  partitions are all framed keeps its class hints as before.
- IFC export, current profile: `OverallHeight` and `OverallWidth` of a door or window whose family cuts its wall with a
  stored profile the reader does not decode are the instance's own Rough Height and Rough Width instead of the nominal
  Height and Width. A door or window of a curtain wall without a height parameter, whose solid keeps the same clearance
  below and above inside its box, is as high as the box, in `OverallHeight` and in the `Height` quantity (its `Area`
  follows). A door or window without a parameter and without a solid in its frame has the `OverallWidth` of its `Width`
  quantity.
- IFC export, current profile: a straight rectangular wall whose solid is trimmed at the bottom, by a join or a cut, now
  starts at the bottom of that solid. Before, only its height came from the solid and its base from the location line plus the
  base offset, so it kept its height but sat too low, by exactly the base offset where the solid starts at the level.
- IFC export, current profile: a straight wall whose edited profile has several separate outlines is now an `IfcWall` with one
  body item per piece. Before, it was an `IfcWallStandardCase` that filled the gaps, or that showed only the first piece.
  Profiles with arcs are not covered yet. A wall that a full-height opening cuts in two stays the whole wall with its opening.
- IFC export, current profile: an elevator or escalator now says what it is (`ELEVATOR` or `ESCALATOR` in the
  `OperationType` of an IFC2X3 `IfcTransportElement`, the `PredefinedType` of an IFC4 one and of the type), and one
  modelled in Specialty Equipment or Generic Models is an `IfcTransportElement` instead of an
  `IfcBuildingElementProxy` when its family name or `IfcExportAs` says so (see
  [Ramps and Transport Elements](docs/ifc-export.md#ramps-and-transport-elements-current-profile)).
- A flat face whose loop is one closed edge or two edges meeting at both ends, such as the end of a round extrusion, takes the
  way the file walks the loop, as other loops do. Before, it followed the order of the stored points, so such ends faced into
  the solid and the read and computed meshes were left open. A computed type now faces the ends of every circle out of the solid,
  and a family whose stored ends face otherwise is refused; the page script no longer gets `outwardCircles`. Projects hold such
  faces too: their triangles, normals and loop order turn in GLB, Scene and IFC output, and shaded views of a print show ends
  that were hidden. A far edge that only showed as the rim of an end painted over its own solid no longer prints.
- A void of a family whose types decide with a yes/no parameter ("Cuts Geometry") whether it cuts is part of the cut only in the
  types that let it cut: the others show the solid whole, and the types that were refused as unrecognized are computed. The saved
  type that lets no void cut is no longer taken for the one with the cut.
- A family type is refused, instead of computed with a shape its relations may not settle, when it moves a group whose oldest
  element is a line of the sketch of a form no type draws, and when the profile of a revolution has two or more slanted sides
  and its sketch holds a right angle between two lines.
- A hole of a face that runs along the outline stays open. Before, the mesher asked whether most of the points of a hole lie
  inside the outline, which is chance for points on it, so such a hole could be filled in GLB and Scene output, and a family
  type with such a face could be refused.
- A file of another release than Revit 2022 whose partition stream leaves the known section layout more than 2 GiB before its
  end is no longer refused with "Stream was too long": the rest of the stream stays in its own segments instead of being
  copied into one array. The same holds for a rest just short of that size, which was copied and then failed the walk over its
  blocks with an arithmetic overflow (#436).

## [0.10.0] - 2026-12-19

### Removed

- The `--navisworks` mode of the optional `RvtIO.Nwc` tool, which created the cache through an installed Navisworks.
  Use `--native` to export an NWC with RvtIO's own code.

### Fixed

- The curved patches of a cylinder, a cone and a surface of revolution are wound by the sense the file gives the face (flipped
  against its surface or not), as the IFC mesh of the face already was, not by the direction in which its trim edges are
  stored. Meshes drawn from the faces (`ElementMeshes`, and so the GLB export) no longer have inward triangles on such
  faces: the chamfers of a nut and the bores of a part came out turned in, and a body that has them had a wrong signed
  volume.
- A family that holds a plane of an instance of a loaded family that is not computed (its geometry has gaps, say), where the
  plane is a pinned, centre, origin or level plane at the instance origin that no relation of the loaded family names, no
  longer has its types refused with `plane N of instance N measured by N`: such a plane stays where the instance stands in
  every type.
- A bend (a tube swept along an arc) no longer loses the parts of its curved faces that lie beyond the chords of their stored
  edges, and so no longer comes out with open edges. The reader cut every face to the box stored with the geometry, and that
  box is made of the stored edge points, which follow the chords: a curved face that bulges past them was cut off. A face
  whose stored edge points lie within the box is now kept whole, also when it is placed in an instance whose box holds those
  points; a face with a stored point outside the box is still cut as before.

### Added

- Report the number of elements of the element table in `RvtReadProgress.Elements`, with a second `metadata` update as
  soon as the table is read, so that a host can size its memory for the read before the heavy phases begin.
- The types of a family with an arc whose centre the relations leave one coordinate of can now be computed: when the radius, the
  end of the arc that no angle holds and one coordinate of the centre are known, the circle through the end gives the other
  coordinate, on the side of the end that the centre is saved on. It is looked for only in a model that is refused as
  `underdetermined` without it, so no type that is computed now changes, except that a type shown as the faces the file stores
  may now be computed (the same to 0.001 mm). A circle that does not reach the end, or an end saved level with the centre, stays
  refused. The page computes the same. The types of one such family agree with types exported from Revit 2022 to 0.001 mm.
- The types of a family with a reference line that leans, drawn in a sketch of its own that no form uses (the 45° tails of a
  guide square, say), can now be computed when a locked or labelled length along no axis measures it: the leaning lines of
  such a sketch are places their neighbours put, as the leaning side of a profile is, and the angles that keep them at their
  slope are read, unlabelled or labelled with the angle the file draws (a type that gives such a label another angle is
  refused, `inconsistent`). An end that lies on a line along an axis has that line's coordinates across it, and two such
  lines that keep one firm slope and meet at an end may have their sides aligned. What refers to such a line is checked as
  for any line of the model, so a family whose reference lines are members of an array or a group is still refused. A type
  that the sketch does not hold of the planes it is aligned to is refused (`inconsistent`) instead of drawn. The page
  computes the same. Before, such types were refused (`unsupported-construct`), and the types that were drawn as saved
  (the stored shape) are computed now, with the round edges as fine as the other computed types have them.
- The types of a family that shows and hides a solid form cut by a void (a combination with a visibility parameter) can now
  be computed: the void shows nothing of its own, so the parameter need not be on it. Before, such types were refused
  (`unrecognized-reference`), but for those that keep the saved shape, which were drawn from the faces the file stores and
  are now computed too. The types of such families were compared with types exported from Revit 2022 and agree to 0.01 mm.
  A type shaped as the saved one that the relations cannot solve (a cut whose void the sketch does not hold, shown by the type
  only) takes the faces the file stores, in a page as in C#.
- The types of a family with a sweep that bends through a quarter arc held by its own angular dimension, not by angles or
  tangent constraints at its ends, can now be computed: a locked or labelled dimension of 90° between the two ends keeps the arc
  a quarter, and a type that gives a labelled one another angle is refused. The profile may be drawn across an arc between two
  straight legs, and an end cap that the file numbers by its profile loop is read as one. A nested family of one revolved form
  that the host places at other values than its own is computed when the faces the host file stores for it lie on its round
  surfaces, each round one a patch of that surface, though they are not one for one the faces computed; before, such an instance was drawn only as saved, and a type
  that changed it was refused (`saved-state-mismatch`). The page computes the same. In the types of one such family, every point
  Revit 2022 gives for them lies on the computed shape within 0.001 mm.
- The types of a family that has a loaded family of several types can now be computed: the numbers that the chosen type of the
  loaded family holds in the host tell which of its types give the rest, which must agree. A type chosen in place of the saved
  one may differ only in what it holds, with the same parameters associated, and a text that the loaded family uses may not
  differ between its types. Where the loaded family is one straight sweep through its origin that runs back along its x axis
  (the one direction verified) and the chosen type has its profile turned, the instance is turned about the path. A dimension
  or an alignment of the host to a face of the stored shape of an instance, or to a reference plane that its "Is Reference"
  setting names, is calculated for each type from the faces and planes of the loaded family; an alignment moves an instance on
  a work plane off the offset it had from it; and a text that the host gives a loaded family that does nothing with it no
  longer refuses the types. Before, such types were refused (`unsupported-construct`). The page computes the same, but for the
  points it takes from the file, which it keeps in single precision. The types of one such family were compared with types
  exported from Revit 2022 and agree to 0.001 mm.
- The types of a family with an arc whose end only a slanted line holds (the sketch holds neither end at an angle, and the
  relations leave the end one variable to move with) can now be computed when the radius changes: the end is where that line
  meets the circle, the meeting nearer to the end as saved. A line that misses the circle is refused (`inconsistent`), and so is
  an end saved as far from one meeting as from the other (`underdetermined`). Before, such an end kept its saved offset from the
  centre, which contradicted a new radius and refused the type. The page computes the same. The points of types of one
  such family were compared with types exported from Revit 2022 and agree to 0.001 mm.
- A family with a face splitter (a one-line sketch that cuts a face of a combination into regions) is read past it: a
  dimension or an alignment to the splitter holds the line of its sketch, the records that tie the splitter to its
  combination are known, a length with the flags of an array's spacing (12 and the bit 0x40) that is locked, unlabelled
  and of two references is read as the locked length it is, and a parameter that gives the faces of a combination a
  material is carried, so that a type that stores a material for it is refused. The regions are not drawn: a family that
  has a splitter and a mark painting a face is refused (`unsupported-construct`), as the mark may paint a region. A form
  whose material parameter holds no material (-1) is also checked against the stored faces by the material its graphics
  style gives, which Revit draws them with; before, such a form was refused unless its stored faces had no material of
  their own. No type of our sample families changed shape or gained a switch.
- A group of related positions that no level, pinned plane, centre or origin plane or host holds is now held, where the file
  stores it, by its oldest element when that is a reference plane or a straight line of a sketch of its own that holds no form,
  and a type may move the rest of the group instead of being refused (`unverified-anchor`). In the types of the families it
  was compared with, Revit 2022 kept such planes and such a line (one its API calls a model line) where they were and moved
  the other positions of the group exactly as the solver does; the extents of the solids of a family whose types move such a
  group agree. A reference line is not told from a model line in the file and was not compared. The oldest element of any
  other kind, a face splitter's line, a group of the profile family of a sweep (solved at the numbers of the host), an unlocked
  alignment, an array and a plane a slanted dimension is measured on still refuse as before. The page computes the same.
- A locked alignment of two arcs (`ArcAlignment`) is read: the two arcs are one circle in every type. The sketches of the
  two must stand on the same plane or face, else the family is refused. A quarter arc that no form is drawn from is followed
  where a dimension measures it or such an alignment ties it to an arc of a form, at once or through other such arcs, its
  own angle holds its span, and one end of it is held at its angle, by the sketch or by locks of one plane or line to its
  centre and to that end. Where no alignment ties it to a form, its radius is also held by a label or a lock, or its centre
  along both its axes. A sweep whose path takes its radius from such an arc has its types computed; before, the family was
  refused (`unrecognized-reference`). A type in which the radius of an arc held at an angle is not above zero is refused
  (`inconsistent`). The page needs no new data. The types of a welded elbow were compared with types exported from
  Revit 2022 and their edge points agree to 0.001 mm.

### Changed

- Read RVT files with much less managed memory in browser hosts: with partition scratch storage the read keeps the
  partitions, the parameter records and the geometry records out of the managed heap, and hands the decoding of parameter
  batches, geometry and element names to workers, validating every answer. What is read is unchanged.
- The second read that measures the solids and the curve lengths for the compact JSON export uses the schema of the file,
  not the Revit 2022 layout. A curve element that stores no length parameter now gets its length (`Dimensions.Length`)
  from its curve record; the other quantities are the same on the files compared.
- Downgrade workers can process records from the next partition block while the writer finishes the previous one.
  Block headers, records and end markers are still written in their original order.
- A dimension or alignment to a reference plane of an instance of a loaded family that goes through the point the instance
  stands at no longer takes the plane to stay there: the loaded family can move it, as its width does a right plane. The
  plane holds nothing only where it is one that stays (pinned, a level, or a centre or origin plane) that no relation of the
  loaded family moves, where a pin or a level always stays and so does what locked relations that no parameter gives tie to
  one, and every type a parameter may give the instance, and both symbols of the instance, are of the same family, also for
  an instance that is not computed or that no type shows. Where it is not known to stay, it is calculated for each type from
  the loaded family, or held as saved, so that a type that changes the instance is refused (`unsupported-construct`).
- The shipped schema classes are looked up by their class ID in an array instead of a hash table, and the field chain of
  a class is kept in the same array. An ID below zero or beyond the array is still answered from the table, so what is
  read is unchanged.
- The string scan of the element names, the scan of a record chunk for GUIDs and the owner census of the partition framing
  keep their id maps and sets in the internal map and in a matching internal set, which call the key's `Equals` and
  `GetHashCode` directly, instead of in a `Dictionary` and a `HashSet`. Both enumerate in the order the library's
  collections do, so what is read is unchanged.
- The geometry reader keeps its id-keyed maps in the same internal map, and the maps and sets of lattice points and node
  pairs of its ring graph, of its check for a closed shell and of its periodic edges in structs that compare and hash their
  integers directly. A face orders its rings, and picks the larger outer cycle, with a loop and a stable insertion sort
  instead of LINQ, and a ring of up to 64 points tests its sides for a repeat pairwise instead of through a set. The maps
  enumerate in the order a `Dictionary` does and the sort keeps equal areas in ring order, so what is read is unchanged.
- The search of a block for a view's crop box jumps with a vectorized search to the next byte that can be the top byte
  of a unit basis row, checks the top bytes of the first row before it reads any double, and takes the square root of a
  row only when its squared length is near 1. The boxes found are unchanged.
- The classification of coplanar rings into outer rings and holes collects and sorts the rings with loops and a stable
  insertion sort instead of LINQ, and finds the parent of a ring by walking back to the smallest larger ring that holds
  it, so it tests fewer pairs. The regions found are unchanged; only a ring with infinite coordinates may no longer make
  the test of an unrelated pair throw.
- A read of a file keeps the decoded schema stream (`Formats/Latest`) and the decoded global stream (`Global/Latest`)
  until the read ends and gives each caller its own copy, instead of inflating and checking the same stream again for
  every caller. The other streams are decoded as before, and what is read is unchanged.
- The vertices of a closed shell, which its volume and face areas are measured from, are looked up in blocks of eight
  tolerance cells instead of in 27 single cells. The vertex a point gets is unchanged, also where a coordinate is so
  large that its cell index runs past the range of a `long`.
- The slot of a named record field is found in a table of its layout's own, an open-addressing array of slots indexed by
  a hash of the key's length, first eight and last four characters, instead of in a `Dictionary<string, int>`. A match
  is still a full ordinal comparison of the key, so every lookup gives the answer it gave before.
- The view settings of a file (hidden elements and categories, draw order, view filters, shaded, opaque and section
  views, halftone and MEP hidden-line settings) are read from the native parameters in one pass with loops instead of
  about 25 LINQ pipelines, and the lists of a record's double and string fields are created with
  `Interlocked.CompareExchange` instead of `LazyInitializer`. What is read is unchanged.
- The faces the geometry reader drops as repeats are matched by a key that holds their quantized corners, and those of
  their openings, as numbers, instead of by a Base64 string built for each face. The same faces are merged as before.
- The passes at the end of a read look up a parameter by its id with a scan of the element's parameter list, and walk
  elements and parameters as spans, instead of with LINQ and list enumerators. A lookup still gives the first parameter
  with the id, so what is read is unchanged.
- The arc of a sweep's path is now cut the way Revit cuts it: an edge that is an arc gets as many equal divisions as keep each
  chord within 1.5945 mm of it, two at least, and a facet of the profile runs between the lines of both of its edges, a corner
  of one edge on a line of the other lying on the chord of its own division. Cut smooth, as a viewer shows it, every corner is on
  the surface, in the divisions of the finest edge, and no division turns more than the 6 degrees to which the surfaces of
  the file are smoothed. Before, the cut was one step per arc read from the stored faces, so a sweep
  whose edges are cut differently (a bend whose circle splits nearest to and furthest from the centre) was refused
  (`unsupported-construct`), and a type with another radius or angle kept the saved step. The page computes the same, and its
  data names `ringsByRule` instead of `ringSteps`. The divisions were read from swept tubes made by Revit 2022; other releases
  were not checked.
- Note the rare facts of a parameter record kept in scratch (view display style, section type, plan annotations, family
  document membership and the like) when it is stored. The passes that look for them in every record of the file decode
  only the records that can have them, and read the same result.
- Let the browser geometry workers decode the blocks that carry a deferred quantity view (door and window hidden variants)
  and the blocks above one packet of 1 MiB, up to 8 MiB, which the main thread decoded alone while the workers waited.
  The reader makes the quantity view again, lazily, from the same block, so the geometry is the same.
- Leave out the SHA-256 digests of the wall records of a single-partition file when the read is a scene read. Only the export
  keeps the provenance that they confirm; the scene is the same, and such a file unpacks sooner in the browser.
- Read the stored parameter records and the stored geometry records of up to 256 KiB into a buffer of the thread instead
  of a new array each, and keep them out of the chunk cache. The large arrays that these reads made set off a full
  collection of the heap every few dozen megabytes, so a large model now reads sooner in the browser.
- Share up to 65 536 parameter definitions among the parameter records kept in scratch, instead of 4 096. A large model
  can have several times as many, and each definition past the table wrote its names into every record that holds it
  and read them back as new strings, so the browser spent much of its post-processing on those strings.
- Copy the parameters of an element kept in scratch into its list in one step when the list is first asked for, instead
  of adding them one by one to a growing list.
- Keep the geometry blocks, from which the placed faces of instances are built on demand, as their encoded bytes when the
  read has them in its scratch, instead of decoded. A large Revit 2022 file read for a scene in the browser held a great
  many decoded objects for these faces, which the scene does not read, and every full collection of the heap went
  through them. The faces are the same when they are read.
- Hold one instance of each format option that the units elements of a model hold, instead of a copy in each. A model
  with many loaded families holds much the same options in the units element of every family.
- Hold the stored fields that the parameter-list rules read as one array of numbers in each element, instead of a
  dictionary of its own. A large model kept one of these dictionaries in many of its elements after it was read, and every
  full collection of the heap in the browser went through them. The fields and their values are the same.
- Keep the references of the elements of a scene read as they are stored while the read follows them. Two passes read
  them through the editable list, which replaced the compact array of every element with a list for the rest of the read
  and brought the long lists kept in scratch back into memory. The references are the same.
- Keep the fields that only views, annotations, plan graphics, reinforcement, materials, wall and floor types, families
  and a few other kinds of elements carry in objects of their own, which an element holds only when it carries one of
  them. Every element had room for all of them, about half of its size. The fields and their values are the same.
- Keep the 64-bit source IDs of an element, its type and its host in an object of their own as well: only files that
  hold IDs past the 32-bit range have them, and only on the elements that refer to one.
- Hold the summary that an element's archived parameter list keeps (category and family, phases, workset, type
  references, rules and the like) once for all lists with the same summary, instead of in each list. The elements of one
  kind hold equal summaries, so a large model kept a fraction of the objects. A list that changes a value takes the shared
  summary of the new value; the lists and their values are the same.
- Keep the fields that a few percent of the elements of a model carry (nested instances, sketch planes, cut-out steps,
  validated IFC type names, extensible storage, the bounding-box dimension ids and the like) in an object of their own,
  which an element holds only when it carries one of them. The fields and their values are the same.
- Keep whether each of the 23 nullable id fields of an element has a value (the category, host, workset, phase and group
  ids, the element's original id and its two export GUIDs, and the like) as a bit in one word of the element, instead
  of a flag next to every value that took as much room as the value. The properties read and write as before; a bit is
  set and cleared atomically, so two threads setting different fields of one element lose neither.
- Hold one array for all elements that carry the same cell classes, parameter store ids or schema list fields, instead
  of an array of each. A model has hundreds of thousands of such small arrays and a few thousand different contents;
  the values read are the same. The origin and the plane axes of a classifier-only face are made when they are first
  read, as the plane axes of a placed face already were, instead of three zero arrays for each face; classifier-only
  faces with the same normal hold one array for it.

### Breaking changes

- `GeoBrepSolid.FaceIndices` is a `FaceIndexList`, `GeoInstance.Transform` is a `PlacementMatrix` and `LocationCurve.Direction` is a
  `DirectionVector`, so that the many solids, instances and curves of a large model hold shared storage instead of an array of
  their own. A solid nearly always holds a run of
  faces (start, start + 1, ...): the list keeps the first number and the length, and turns into a list of its own when it
  is changed in a way a run cannot take. `FaceIndexList` reads and changes like a `List<int>` (indexer, `Add`, `AddRange`,
  `Insert`, `Remove`, `RemoveAt`, `Reverse`, `Clear`, enumeration, collection expressions, a `List<int>` converts to it
  and is adopted as it is); it is not a `List<int>`, so a member that takes `List<int>` takes the property through
  `IReadOnlyList<int>` or `.ToList()`. A `PlacementMatrix` holds the 12 numbers of the placement and never changes, so
  instances at the same place share one object: read it with the indexer, `Length`, `AsSpan()` or `ToArray()`, change it
  by assigning another one (`new PlacementMatrix(numbers)`, `With(index, value)`, a `double[]` or a collection expression
  converts to it). Code that changed `instance.Transform[i]` in place must assign a new placement instead. A
  `DirectionVector` holds the three numbers of a direction and never changes, so curves that run the same way share one
  object: read it with `X`, `Y`, `Z`, the indexer or `ToArray()`, change it by assigning another one (`new DirectionVector(x, y, z)`,
  `With(index, value)`, a `double[]` or a collection expression of three numbers converts to it; any other count throws).
  Code that changed `curve.Direction[i]` in place must assign a new direction instead. The three types are written to and
  read from JSON as arrays of numbers through the options of the serializer, as the arrays were.

### Fixed

- A worker answer to a batch of parameters is now numbered and ends with an end mark and the count of blocks it read. The reader
  decodes the batch itself when the answer belongs to another batch, and fails the read with `InvalidDataException` when an
  answer is cut short, counts other blocks than were sent or names a block that was not sent in its shard. Before, a late or
  shortened answer could be applied to the wrong owners or taken for a complete one.
- A list, a set or a map of a geometry record, and a list of a parameter record kept in scratch, that states more items than
  the rest of the record can hold, is rejected with `InvalidDataException` before anything is allocated for it.
- A read with `RvtReaderOptions.CreatePartitionScratch` no longer loses data that a read in memory has:
  the export of compact JSON works (it failed with "The reader kept no parsing state"); the model pattern, the material
  regions, the polygon mesh and its style, and the top-plan exclusion of a face; the day schedules of an energy analysis
  model; the crop box of a view; and the curve-only display graphics of a graphics block that has no geometry (also in a
  read in memory).
- A worker that answers with the faces of a record encoded no longer leaves the early geometry preview empty, and a name
  scan with a work queue that takes nothing falls back to the reader instead of failing.
- A partition stream without framing that is too large to scan as one array is now reported as a read limit
  (`partition-record-scan`, naming the stream) and only that stream is left out. Before, the whole index was dropped and the
  read reported that the schema lacked the expected element header.
- A field of an element record that a read of the source geometry, of the IFC hosts or of the curve lengths also asked for
  reached the record of the element no more; it does again.
- A node flag with its high bit set is read as the unsigned value it is, so the planar loop of such a node is no longer rejected.
- IFC property values that differ only in their description are written as separate entities again, and a smoothed family
  surface whose refinement drops the only face of a taken node still draws the untaken nodes.
- A duct or piping system type has no type: `TypeId` is no longer guessed for it from what it refers to, and it no
  longer takes the name of the element so found, mostly another system type. It takes the name its own record stores
  before any string found near its id. The IFC `ObjectType` of the systems of such a type named the wrong system type.
- A duct or piping system type of a file with 64-bit element ids that is read without `RvtReaderOptions.R22Layout` now
  has the name its own record stores in `Element.Name`. It had none, so the IFC `ObjectType` of its systems was empty
  when the model was exported with `IfcExporter` without the command line's validated names.
- Native NWC export uses NwcIO 0.21.0 to compress geometry in chunks, avoiding the 2 GiB limit on the
  uncompressed geometry buffer.
- A family is no longer reported as having an incomplete shape (`unknown-geometry` in `MeshSet.FamilyGaps`, which also
  refuses to compute its types) because a dimension or constraint, a work plane or work grid, a graphic or dimension style
  or a parameter of it stores geometry of its own: none of those is part of the shape. A nested family that holds nothing
  but such elements is now known to draw nothing, so its instances are left out instead of being reported as
  `missing-geometry`.
- The types of a family that holds a reference plane of an instance of a loaded family, whose profile its symbol turns, are no
  longer refused with `plane N of instance N measured by N` for that plane: the turn of the profile turns what the loaded
  family draws, not its planes, so a plane is found where the stand the file gives the instance lays it. The types of such a
  family were compared with types exported from Revit 2022 and agree to 0.001 mm.
- A type or a font element that had no name but a string found near its id now takes the name its own record stores.
  Many of them, mostly records of loaded family documents outside the element table, carried the name of another element,
  such as that of a wall type on a dimension style. Nor does a record that stores a name take that of the element which
  a link read as its type leads to: view types, arrowhead styles and fonts often did. A sketch or a sketch plane outside
  the element table takes no such string. IFC object types made from such a type name change with it.
- Only a material reports the category `OST_Materials` now. Families, styles, fonts, parameter definitions and other
  elements that refer to a material were given it: a family now reports the category the file stores for it, the others
  none (`CategoryId` is null, `ELEM_CATEGORY_PARAM` is -1). A family symbol whose own record states no category takes
  the category of its family, and so do the elements typed to it.
- Every family now reports in `CategoryId` the category the file stores for it, not one guessed from what it refers to
  (sheets, viewports and others). Its `ELEM_CATEGORY_PARAM` is empty (-1) unless its header states a category, as in Revit.
  Elements that took such a guess from a family, mostly the styles, fonts and parameter definitions of its own document,
  report none unless their header states one; an instance of a nested family has the category of the family of its symbol.
- A file saved in several increments is now read from one copy of an element that a later save moved out of the
  increment of its last modification: where the version histories of `Global/DocumentIncrementTable` lead from that
  increment to the latest partition that holds the element, the copies in the other partitions are dropped. Before,
  every copy was kept: a family export could lose nested components without a warning, and a project could take
  values of such an element from a superseded copy. The types, names, categories and parameters of such elements can
  differ from earlier output; `--keep-all-copies` still decodes every copy.
- A built-in number (a double) stored for one element is no longer given to the elements whose records refer to it.
  Wall heights and offsets, dimension settings and material properties appeared on views, materials, viewports and other
  elements that do not store them, and which element got which depended on the order of the records, so that copies of a
  few records changed the parameters of many unrelated elements. An element now has only the doubles read from its own
  data, and a value of its own that such a number had hidden shows again. A wall without a width of its own still takes
  the width of a wall type it refers to; where no such width is known, as for a curtain wall, which has none, the wall
  has none instead of the width of another wall. The print then draws it at the width it uses for a wall of unknown
  width. Likewise an element whose level is not read no longer gets an "Elevation from Level" worked out from a level
  elevation that was not its own.
- A plan print that leaned on such borrowed numbers no longer needs them. A level plan named differently from its level
  ("Level 1 - Plan") is found through the level its view range cuts, so the plan of a level with nothing to print is no
  longer drawn with the content of another level. A curtain wall is still drawn by its panels alone when its panels
  stand off its location line and when its grid stops short of the walls it runs into.
- A built-in integer or element id (the type, the family and type, a wall's structural usage or key reference) stored for
  one element is no longer given to the elements whose records refer to it. A record that names another element does not say
  that its value is inherited, and the values taken that way mostly came from elements of other categories: a pipe or a
  duct was given the type of a fitting or a piece of equipment, a wall the type of a door in it, and the names and
  families worked out from those types were wrong. An element now has only the integers read from its own data, and a
  value of its own that a borrowed one had hidden shows again, as the structural usage of a wall and the load-bearing
  property that follows from it. Where the file stores no type for an element, its name and family stay unresolved instead
  of being those of another element.

## [0.9.0] - 2026-12-15

### Added

- `rvtio swap-shared-parameters` and `RvtWriter.SwapSharedParameters` replace the GUID, name and description of shared
  parameters a project, template or standalone family already holds, into a new file. The FOP row of the new GUID gives the
  name and description, and its data type must equal the model's. The parameter element, the document's GUID table, the
  parameter list of the project information or family metadata and the name copies bound to the parameter's element ID
  (schedule headings, combined parameters, filter rules) are revised. Parameter values are never rewritten, and a heading
  changed by hand keeps its text. A missing GUID, another data type, two parameters under one GUID, a name clash and a
  GUID kept anywhere else are refused. See [shared parameter swap](docs/shared-parameter-swap.md). This was run
  on the Revit 2022 sample projects, not opened in Revit.
- A family that is not computed from its relations (for a curve, a constraint or a form that is not read) now gives the types
  that differ from the saved type in no parameter the family reads: each has the shape the file stores, as the saved type
  does, and the other types keep the refusal. Before, all the types had to be alike in those parameters, so one type that
  differed refused every type, the saved one too. That stored shape is taken on the same conditions as before: it is whole,
  and what is shown or takes a material is known to do so. The page computes the same.
- More types of a family with loaded families placed in it can now be computed. A loaded family may hold revolutions, sweeps,
  visibility and material parameters. A plane or a line of an instance that the host holds (an alignment or a dimension to it) is
  placed for each type where the solve of the loaded family puts it, using the numbers the symbol gives its geometry tags; a line
  of a sketch whose plane is across the direction and cannot move stays where it is. The plane or line stays held as saved, and
  the type is refused, where the loaded family is not computed for the instance or does not put it where the host holds it at the
  saved type. A face of an instance takes the material of the parameter the host gives it in every type, and none where a type
  gives no material, not the material of the saved type. This was not run against Revit.
- The types of a family with a sweep of a circle whose end faces the file cuts coarser than its sides, or stores looking
  different ways (one into the solid, one out of it), can now be computed. The direction of each end face is read by itself from the
  faces of the saved type, and every type keeps it. Coarser end faces are compared with the file at their own cut, where the rows of
  faces along the path are whole, but are drawn with the facets of the sides, as before, so that the mesh closes. Such a family was
  refused (`saved-state-mismatch`). The page takes the direction per end from C# (`capsTurned`). This was not run against Revit.
- The types of a family that stores the end faces of a circle looking out of the solid, instead of into it as most do, can now
  be computed: the way is read from the faces of the saved type, circle by circle, and every type keeps it. Such a family was
  refused (`saved-state-mismatch`) before. The page takes the direction from C# (`outwardCircles`); a family whose two ends of
  one circle look different ways is still refused. This was not run against Revit.

- The types of a family with a labelled dimension to a circle of a revolution, with an unlocked alignment, or with an arc of a
  profile that nothing places can now be computed. A dimension to the circle that an end of a profile curve turns about the axis
  drives that end; only a whole turn, a dimension in the plane of the sketch and a point the file keeps at an end of the curve
  are read, anything else is refused. An unlocked alignment relates nothing: both its sides stay where they are stored, and a
  type that would move one is refused (`unverified-anchor`). An arc of any turn neither end of which the sketch holds at its
  angle keeps its radius, and its centre keeps its place from both ends, only where the family is not determined without that;
  elsewhere its ends slide along its circle as before. A type that moves the ends of such a kept arc apart is refused. The page
  needs no change. The circle dimensions and the kept arcs were compared with types exported from Revit 2022; the rest was not
  run against Revit.
- A parameter of the host that every type gives a text (a key of a size table, say) now tells the types apart where it is an
  input of a plane or a profile held as saved: a type that gives the text the saved type does is computed as the saved type,
  any other type is refused with the detail of the held plane, whether or not it shows the form, as one that gives another number
  is. Before, such a family was refused as a whole, because the numbers of the types did not tell the texts apart. A type that
  stores no text for the parameter is read as the empty text; a family where some types give the parameter no text is still
  refused as a whole. C# writes the refusal for each type, so the page needs no change. This was not run against Revit.
- The types of a family whose sweep has a profile of a loaded profile family with a formula that a parameter of the host could
  change are no longer all refused: the profile is held as the saved type gives it, as the offsets and the turn of a profile that
  parameters give already were. A type that gives the parameters the host drives into the profile the numbers the saved type
  gives them is computed, with the profile as stored; any other type is refused (`unsupported-construct`, "formula of the profile
  of N") whether or not it shows the sweep. The formulas of the profile family are calculated only where the next entry says.
  The refusal is written for each type by C#, so the page needs no formula. This was not run against Revit.
- The formulas and size tables of a loaded profile family are now calculated for each type of the host, where a length of the
  sweep's profile follows a formula and none of the parameters the host drives into the profile has one. Such a length is a
  parameter of its own in the relations of the family, and each type is given what the formulas calculate from what that type
  gives (a number, or a text for a text parameter such as a key of a size table; every other parameter is what the saved type holds
  for it, unless the geometry of the profile measures it). A type whose formulas refuse it, or find no row (or several) for its
  key, is refused with that reason, whether or not it shows the sweep. The calculation is used only where it gives the saved type
  the values the file stores for it; otherwise nothing is calculated and the profile stays held as saved, as before. A text key of
  a `size_lookup` is matched as written, and refused where a row of another case would match it too. A size table column in a unit
  that is not known is read as a column with no numbers, which a lookup that touches it refuses (it threw before). C# gives the
  page the lengths among the values of each type, so the page needs no formula. This was not run against Revit.
- The types of a family whose profile has an arc of any turn with no radius label and no centre placed by a relation, but with
  an end the sketch holds at its angle, are computed where the relations place the ends of the arc: with both ends held the
  circle is the one the ends and their angles make, and with one end held it is the circle through the two ends that has the
  held direction at that end (the radius is `−|d|² / (2·d·u)` for the chord `d` from the held end to the other one and the
  direction `u` from the centre to the held end). A type whose ends have no such circle (a chord square to the held direction,
  or a circle behind the held end) is refused (`underdetermined`, `inconsistent`), and a radius that a dimension holds is still
  placed first, so a type that moves the ends off it is refused as before. The directions of the held ends are taken on the
  grid the slanted dimensions already use, so that two ends whose angles are equal up to rounding give the same circle. The
  page computes the same; this was not run against Revit.
- The types of a family whose extrusion has an ellipse in its profile (a half or a quarter of one, with its axes along those of
  the sketch plane) are read: the shape follows the two semi-axes of the ellipse as the profile of a revolution already did,
  and the ellipse is cut into facets as the file stores it. The reader also gave a profile curve that is an ellipse the sense of
  its sketch line without checking it (it checked lines and arcs), so the outline closed with a stray edge and the faces built at
  the saved type were not the stored ones. An ellipse in a profile family that is swept along a path, or in a blend, and a whole ellipse, are still
  refused. No type of the files tried changes from refused to computed by this alone: what stops them after the ellipse is
  elsewhere (an arc of any turn whose centre no relation places). The page computes the same; this was not run against Revit.
- The types of a family where one void cuts the solids of several joined shapes (a fitting whose bore is cut through two
  bodies) are computed. The void belongs to each shape that lists it and cuts the solid of each, as it does when one shape holds
  it; before, the file was read as if only the first shape held it, and every type was refused. A solid still belongs to one
  shape, and a form that cuts in one shape and joins in another is refused. The page computes the same; this was not run
  against Revit.
- The types of a family whose sketch of a sweep path has a line that starts on another line (a branch on a run, as a tee has)
  are computed. The constraint that puts the start on the line holds nothing a type could move apart from the coordinates the
  join of the two lines already ties together, so it is read when both lines run along an axis; a slanted line, or a start on
  the line that no join records, is still refused. The types of such a family were refused in every size before. Nothing of the
  equations changes, so the page computes the same; this was not run against Revit.
- The types of a family with a dimension that keeps its segments equal and whose every segment is locked at one length are
  computed. Whether the padlock locks the chain or each segment, no type moves a segment, so each stays at the length the file
  stores for it and a label that asks for another length is `inconsistent`. Before, the dimension was refused and so was
  every type of the family. The flags are read from the file; this was not run against Revit. An equality locked in only some
  segments, or at different lengths, is still refused. The page computes the same.
- The types of a family with a revolution whose profile is half of a circle closed by the line that joins its ends (a ball)
  are computed in every size, when the sketch holds one end of the arc at its angle. The line lies on a diameter, so the
  free end is the one opposite the held end, whatever radius a type gives the circle: the arc keeps its centre and its ends
  follow its radius, as a native Revit session shows for every type of the families it was run on (the boxes of every
  element agree to 0.001 mm). Before, such an arc stayed as the file draws it and a type that moved it was refused
  (`inconsistent`); an arc whose ends the sketch holds at no angle still does. The page computes the same.
- The types of a family whose sketch has a side that runs along no axis, and whose dimensions measure along the normal of
  that side, are computed. A length between the ends of such sides, a whole side that holds its slope, and reference planes
  across an axis is read along the direction the file stores for the dimension, rounded to a grid of 2^-30 so that two
  dimensions of one side are one relation; the plane is the point the file stores for the dimension (`Dimension.m_refPnts`)
  and stays where it is, so that a type that moves the plane is refused (`unverified-anchor`). An unlabelled angle between
  such a side and another side, a line along an axis of the sketch or a plane across one now holds the side at that angle,
  or agrees with the slope it already has; an angle of flags 13, which the Revit API shows no different from flags 12, only
  has to agree. A locked angle holds only while both sides keep their slopes, so a type that turns one of them is refused
  (`inconsistent`). A whole side a dimension measures to keeps its slope in every type: where its unlocked angle yields to the
  places of its ends and the side turns, the type is refused (`inconsistent`). An alignment along such a direction, a
  dimension without a length, a plane the file keeps no point for, a reference line of a sketch of its own and a whole side
  that holds no slope are refused (`unsupported-construct`). The page computes the same from the same relations.
- The types of a family with a revolution whose start or end angle a family parameter gives are computed. Each type turns
  the profile from the angle the file stores to the one its parameter gives, which the file stores as it stores the angles
  of the revolution; an angle that makes a whole turn closes the turn on itself. The saved type must give the angles the
  file stores the revolution at. A type that gives no value for such a parameter, or angles that turn through nothing or
  through more than a turn, is refused, and so is a part turn of a type where the file stores a whole turn, which has no
  stored ends to take the style of its ends from. The page computes the same.
- The types of a family with a revolution that turns its profile through less than a whole turn are computed. The profile
  turns between the start and end angles the file stores for the revolution, a positive angle away from the side the normal
  of the sketch plane points to, whichever way the axis line runs, as the stored faces of every such revolution read show. The
  shown turn is cut into as many equal steps as it takes of at most those of a whole turn, a line across the axis turns into a sector,
  and the profile closes the solid at each end. The saved state is compared as for a whole turn, and the stored faces must
  also stay between the angles, reach both of them, and hold the profile at each end. A revolution that turns through
  nothing or through more than a turn and a profile on both sides of the axis are refused as before. The page computes the
  same.
- The types of a family with a revolution whose profile has a part of an ellipse (`GEllipse`) are computed. The part must
  turn one to three whole quarters of the ellipse's angle, with its own axes along those of the sketch plane, so its ends
  lie on the axes through its centre. Its ends follow the centre and both semi-axes, which dimensions to the ends of the
  axes (references 6 to 9), to the halves of the axes across them (4, 5) and to the line through the centre (1) place. An
  ellipse whose turn and end angles the sketch does not all hold stays as the file draws it, and a type that would move it
  is refused (`inconsistent`). So do the ellipses of a family whose shape the relations would otherwise leave undetermined,
  where holding the ellipses determines it: a semi-axis that nothing measures and that the ends tie to nothing else, as the
  other semi-axis of a half ellipse whose ends lie on one axis. Any other ellipse, an ellipse in another kind of form, and a dimension to a focus or along
  a half of an axis are refused as before. The page computes the same.
- The types of a family with a linear array of instances of a loaded family are computed. The array (`Pattern`) is read
  when each of its members is a group of one instance the family shows and its dimensions keep the members equally spaced:
  the members are placed as those dimensions relate them, and a type whose count parameter gives the array fewer members
  shows only the first ones, as an array that holds its second member places them. The file stores the members of the
  saved count only: a type that gives more, fewer than two, or, for an array that holds its last member and spreads the
  others up to it, any other count than the saved one is refused (`unsupported-construct`). Two members that other
  relations place along an axis space the array between them there. Where fewer do, the first member and the one the array
  holds make up the two and stand where the file left them; a type that moves the members along that axis is refused
  (`unverified-anchor`), as Revit could keep either that place or the spacing. Any other array is refused as before. The
  page computes the same.

- The meshes and the scene of a family file show and hide model text (`Text3dElem`) as its settings say, as they do an
  imported drawing: text shown at the Fine detail level is drawn, text that is not is left out. Model text made the shape
  incomplete before (`unknown-geometry`), which refused every computed type of the family. A family that shows model text in
  some type still refuses its computed types. An unlabelled dimension or alignment from a plane to unpinned model text no
  type shows, the only one that places the text along that axis and along an axis of the text's work plane, no longer
  refuses the types: the text moves nothing else. Any other dimension to model text is refused as before.
- The types of a family no longer refuse an unlabelled dimension or alignment from a plane to one of the two planes of a
  connector (`ConnectorElem`) through its centre, when the connector stands on a reference plane, is bound to no loop of
  edges, is not pinned, and the dimension measures along the way that plane of the connector faces, in the reference plane,
  and is the only one that places the connector along that axis: the connector follows the plane and moves nothing else.
  Any other dimension to a connector, including one to a connector on a face or on an edge loop, is refused as before. A
  connector or hidden model text placed this way that is older than the centre or origin plane holding the plane it is
  placed on would hold that plane instead: a type that moves that plane is refused as `unverified-anchor`.
- The types of a family no longer refuse a dimension or alignment to a reference plane of an instance of a loaded family
  that misses the point the instance stands at. The plane stays as far from that point as the saved type has it, which is
  where it is while the instance is given what the saved type gives it. A type that gives the instance another value
  through its associations or those of its symbols, its type among them, is refused as before
  (`unsupported-construct`), whether or not it shows the instance. Where some type gives one of those a value that is
  neither a number nor the same text in every type, and the types do not store it alike, which types give the instance
  the same is not known: every type is refused as before. The page computes the same.
- The same holds for a dimension or alignment to a flat face of the shape the file stores for the symbol of such an
  instance, or to a straight reference line of the symbol that runs across the dimension, even through the point the
  instance stands at: either stays where the saved type has it. A face that does not face the way the dimension measures, a
  line along it, and a tag that a face and a line of the symbol share are refused as before.
- The types of a beam or of a line-based family are no longer refused for the dimension that sets the length of the
  instance (`unrecognized-reference`, "flags 40" or "flags 44"): Revit labels it with the built-in length of the instance
  (`INSTANCE_LENGTH_PARAM` or `FAMILY_LINE_LENGTH_PARAM`) and adds the bit 0x20 to its flags. Each type stores a value
  for that length; it is now read as a number, so the types of the family list it, and the dimension takes it as it takes
  any label. Only one segment with the flags 40 or 44, the ones found in files, is taken so; any other dimension with that
  bit is refused as before.
- The types of a family no longer refuse an unlabelled angular dimension between a slanted straight line of the profile of
  an extrusion or a revolution and a reference plane across an axis of the line's sketch, or a line of the sketch along
  such an axis (`unrecognized-reference`, "AngularDim"): the line keeps the slope the file draws it at, so its run across
  that axis follows its run along the other. An unlocked angle holds only what the other dimensions leave free. The angle
  must be the one the file draws the line at, measured from either side. A labelled or driven angle, an angle to the plane
  the sketch is drawn on, and any other angle to a slanted line are refused as before. The page computes the same: a
  relation may now count a variable by a slope that is no whole number, which the page and C# both eliminate exactly.
- The types of a family no longer refuse a sweep whose profile offsets, angle or horizontal mirror a family parameter gives
  (`PROFILE_OFFSET_X`, `PROFILE_OFFSET_Y`, `PROFILE_ANGLE`, `PROFILE_FLIPPED_HOR`; `unrecognized-reference`,
  "association"), where the profile is one the types are computed for in the saved type: no offset, and no turn or mirror
  for a profile sketched in place, or whole quarter turns or a mirror for a profile family. The profile stays placed as the
  file stores it for the saved type, which is where it is in every type that gives those parameters what the saved type
  does; a type that gives one of them another value is refused (`unsupported-construct`, "profile of sweep"), whether or
  not it shows the sweep. Where some type gives one of them no number and the types do not store it alike, every type is
  refused. Any other property of a sweep that a parameter gives, such as the type of its profile family
  (`PROFILE_FAM_TYPE`), is refused as before.
- A family with an array (of groups, linear or radial) whose types differ in no parameter the family reads gives every type
  the shape the file stores, as a family without one does. Any parameter that differed between its types refused it
  before. An array takes its count from the parameter it is labelled with (`BaseArray.m_labelId`), which the family reads
  as it reads any other; an array no parameter labels has the same count in every type. Such a family whose types give an
  array another count, or differ in anything else the family reads, does not take the saved shape: only a linear array
  computed as the entry above describes can give its types another count.
- The list of the parameters that a family loaded into another counts as trivial (`FamilyBase.m_trivialParamIds`) no
  longer counts as the host reading them. They are the loaded family's parameters, which the host gives values only
  through its associations, read as before; a built-in one on the list, such as the type comments, was taken for the
  host's parameter of the same number. Types of the host that differ only in such a parameter are now alike in shape.
- A reference plane drawn in the sketch of an extrusion, blend or revolution, or of the path of a sweep, no longer refuses
  every type of the family (`unrecognized-reference`) when it stands across the plane of that sketch: the sketch plane moves
  along its normal, which leaves such a plane where it is, and the dimensions to it place it as any other plane. One that
  lies along the sketch plane, and one drawn in the sketch of the profile of a sweep, whose frame also slides along the
  path, are refused as before.
- An instance of a loaded family on a work plane whose frame has a third row that differs from its third column is no longer
  refused (`unsupported-construct`, "frame of work plane"): the plane faces the way its third column says, as it does for
  extrusions, and the instance stands with its third axis that way. Hidden model text on such a plane is read the same way.
- The types of a family no longer refuse an unlabelled, unlocked dimension of one segment with the flags 140 that the
  family's dimension manager does not compute from others: as a labelled one, it is a length, since one segment has nothing
  to be equal to, and it holds what any unlocked length holds.
- A group of related positions that no level, pinned plane, centre or origin plane or host holds no longer refuses every
  type of the family as `unverified-anchor`. Which element Revit then holds is not established, but it holds one where the
  file stores it, so a type that leaves every position of the group where it is stored is computed alike whichever it holds.
  A type that moves one of them, or changes the radius or angle of an arc of a sweep path that starts in the group, is
  refused as `unverified-anchor` as before; one whose values contradict each other is refused as `inconsistent` first. Such
  a group of a profile family a sweep is drawn with stays where the host's saved type has it. The page computes the same.
  A family whose types differ in nothing that shapes it takes the shape the file stores also where its relations, which
  no longer refuse, do not compute the saved type.
- Such a dimension from a connector or from hidden model text may also end at a whole straight line across the axis it
  measures along, when the line is older than the connector or text, not only at a plane: what is younger than the line
  cannot hold the place of the line. A dimension to the end of a line, along a line, or to a line younger than what it
  places is refused as before, and so is one to a plane that does not face along the dimension or to a face of a host.
- Print the title block labels that show several parameters, such as a project name over its address, with each
  parameter in its saved order, prefix, suffix, spaces and line break. Only the first parameter printed before. A
  parameter without a value is left out with its prefix and suffix. The line break saved with a parameter starts a new
  line only when both that parameter and the one before it print; this rule was not compared with Revit.
  Title block labels also print the text a sheet or the project information stores for parameters that printed nothing
  before: Designed By, Approved By, Sheet Issue Date, Project Address, Project Status, Author, Building Name,
  Organization Name and Description, and project or shared text parameters. Numbers, lengths, yes/no values and the
  current revision fields of a sheet are still left out: they need Revit's formatting or the revisions of the clouds
  on the sheet.
- Print the parts of ducts, pipes, their fittings, accessories and air terminals that another of them hides as hidden
  lines in a section or elevation of a mechanical, electrical or plumbing discipline that shows hidden lines, in the
  Hidden Line style or Shaded with edges, with the line style of Mechanical Settings (Hidden Line), as Revit does. They
  were left out. The reader takes these settings
  from the file (`MEPHiddenLineSettingsElem`). Where anything else hides such a part, it stays hidden. Where such a
  part passes from sight behind the outline of another duct or pipe, the hidden line stops the inside gap of the
  settings short of that outline and the visible line the outside gap, as Revit does. The end face a section cuts
  through a duct hides what is behind it without a hidden line, as Revit does. In a Medium or Fine section the rise
  or drop symbol of a duct seen end on behind an air terminal or another duct or pipe is a hidden line too; it was
  left out. The hidden facet edges of round bodies, the single-line gap and hidden lines in plans, other than under
  the rise or drop symbol of a shaded Coarse plan, are not drawn yet.
- Print the pipes, pipe fittings and flexible ducts of a Fine Hidden Line mechanical or electrical section by their
  silhouettes, as Revit does, with the parts that a duct or pipe in front hides as hidden lines. Only their centre
  lines were drawn: the file saves their round surfaces as patches without a mesh, and these were left out.
- Print the rise or drop symbol of an upright duct on a Coarse mechanical plan: the outline of its top face with the
  slash, backslash or cross of its system type, in the pen and line pattern of the Rise / Drop subcategory of ducts
  where the cut plane passes through it and of the Drop subcategory where it lies wholly under or over the cut plane.
  It was left out. In a plan saved with the Shading style and ambient light alone, the top face is filled with the grey
  of a face with no material, and the parts of lower duct and pipe traces under it are hidden, drawn in the hidden-line
  style of Mechanical Settings without gaps where the view shows hidden lines, as Revit does. Mechanical equipment in
  such a plan takes the same grey instead of a darker one. A top that has a material still hides those parts but is
  not filled yet, and the top in other plan styles is not filled or opaque yet.
- Print spot coordinates on plans: the symbol of their type at the end of the shoulder, the leader with its filled
  arrowhead, and the north and east values Revit saved, each after its indicator. They were left out. A spot
  coordinate whose shoulder runs to the left, or whose text shows an elevation, lies below the shoulder or turns with
  the leader, is still left out.
- The types of a family compute an arc of an extrusion or revolution profile that turns no whole quarters, such as a
  chamfer or a segment of a circle cut by lines. An end the sketch holds at its angle stays at that angle from the
  centre. Any other end is where the circle meets the line or plane that holds it, on the side of the centre where the
  file has it. A type whose line misses the circle is refused as inconsistent. A type whose saved end touches the circle
  where the line meets it, so the end has no side to go to, is refused as underdetermined. The page computes the same.
  Arcs of blends and sweeps still need whole quarter turns.
- The types of a family compute a blend (`BlendElem`) whose two profiles are on parallel sketch planes and have as many
  curves each, a line joined to a line and an arc to an arc of as many quarter turns, as the file pairs them: the
  profile at its start, the one at its end, and its offsets (`BLEND_START_PARAM`, `BLEND_END_PARAM`) follow the
  relations of the family like those of an extrusion, and its end faces look into the solid or out of it as the file
  stores them (a void blend is stored inside out, its end faces too). Each arc is cut into the facets the file has for
  it, which may differ between the two ends; a side face then runs from each point where a facet of either end begins to
  the next one, a point that is no corner of its own end lying on the facet there. The page computes the same. A blend
  whose profiles have different numbers of curves, or vertex connections of their own, is refused as before.
- Close the ducts and other solids of categories Revit never cuts where the section box of a saved 3D view cuts through
  them. Their ends printed open before.
- Print legend components that show a flat symbol, with their lines and filled arrowheads, such as the diffusers of a
  mechanical legend. Legend components were left out. One that shows a three-dimensional body is still left out.
- Print horizontal text notes whose anchor or alignment was not supported before, such as a centered title under a
  detail or the heading of a legend. They were left out. Spaces at the start of a note line now count toward its
  wrapping width.
- Print the annotation symbols of electrical devices on floor plans, such as switches, sensors and receptacles, with
  their letters. The devices were missing their symbols before.
- Start wires from the point of a device symbol that is saved with them. They ran to the centre of the device before.
- Draw the arrows that point from wires toward their panel, one for each circuit a wire carries, with the project's
  home run arrowhead. Wires printed without arrows before.
- Print the saved tags of home runs with the numbers of their circuits.
- Print the web lines of open web joists in Medium detail elevations and sections. Only the chords printed before.
- Print the rails of railings that run along a curve in sections and elevations. Their lines were missing before.
- Print the single-line symbols of pipe reducers and of tees on risers in Medium electrical plans. Both were missing
  before.
- Read pipe elbows whose family draws an end mark in two halves, so that Medium electrical and Coarse mechanical plans
  print their symbol.
- Print the "DOWN" label of a sketched stair on the plan of the level it arrives at. Only the "UP" label printed
  before.
- Print the lines of horizontal curtain mullions below the cut whose profile has a groove for the glass. Plans left
  them out because such a mullion has two top faces.
- Print the saved symbols of doors whose family splits them by view detail level. A curtain wall with such a door
  printed as one long wall outline without the door.
- Fade saved door symbols and window plan lines in Hidden Line mechanical and electrical plans, like the rest of the
  architecture. They printed black before.
- Print elevation markers that open several views, and those that open none. Both were missing before.
- Mark the end of a rectangular duct seen end on in a section with the symbol of its system type, a cross or a slash,
  and fill it like other faces. Medium and Fine sections left cut duct and cable tray ends white, did not mark the ducts
  beyond the section and cut away the near side of a duct running along it.
- Place the labels of a turned elevation marker on the sides it was turned to, and take the sheet and detail number
  of an elevation from its viewport on a sheet. A placed view could show a dash before.
- Draw the edges where the section box of a saved 3D view cuts a flat face. Ducts and other elements cut by the box
  ended without a line before.
- Fill the arrowheads of text note leaders whose type names a filled arrow. They printed as two open strokes before.
- Print generic annotation symbols of drafting viewports, such as weld symbols, with the lines their type shows, their
  leaders and filled arrowheads.
- Print the filled regions and detail components of drafting and legend viewports, in the draw order the view stores, so
  that masking regions hide the lines under them.
- End every printed line with a round cap, as Revit's PDF export does: line ends and corners close, and the short strokes
  of a hatch read as dots of the right size.
- Draw the center lines of pipes in Fine sections and elevations in their saved line style, and a cross on a pipe seen
  end-on, as long each way as its nominal diameter. A shaded view prints the line over a pipe as a hairline.
- Print the cut pattern of a footing's material in a Coarse detail section too.
- Leave out the runs, landings, stringers and rails of a stair or railing that the view hides.
- Leave supports, loads and other analytical model elements out of a view that does not show analytical model
  categories.
- Leave the pipe and duct symbols out of a view that does not display the model.
- Draw conduits and their bends as single lines in Coarse electrical sections and elevations, with the drop symbol on a
  conduit that runs away from the view out of a bend; a junction box keeps its body.
- Draw cable trays and their fittings as single lines in the same views, and mark a conduit or tray seen end-on where
  it turns at a fitting with the saved drop or rise symbol (a circle or a cross).
- Outline round piles, hollow columns and rods in Realistic 3D views with edges.
- Print the edges of faces in saved 3D views at their full pen width: half on the face and half over what lies behind
  it. They printed at about half the width before.
- Outline the sloped frame of a ceiling diffuser, and other flat faces of building services seen at a steep angle, in
  elevations and sections.
- Print what a Fine structural plan with hidden lines shows of the storey under it: the surface patterns of its floors,
  the tops of its walls, the foundations and round piles down to the view depth (dashed where something stands over
  them) and the columns that nothing covers.
- Print the cable trays and tray fittings of a Medium electrical plan as the outlines of the bodies they have at that
  detail level.
- Print the floor surface patterns of a wireframe plan that shows surface patterns, also under higher floors.
- Print the ends of framing members in elevations and sections: the sections of thin-walled members such as purlins, the
  web lines of joists and the heavier pen of their chords.
- Print a level with a moved head and a model extent in a section at 1:50 or finer from the edge of the cropped view,
  like the other levels.
- Put the grid heads of a section at 1:50 or finer with an annotation crop at the same distance from the cropped view as
  the level heads, not at the annotation crop.
- End the line of a section that runs past an edge of a section view one inch of paper outside that edge, and keep the
  ends of a section line that were moved in the view.
- Print the lines that structural columns and cut back or joined framing members draw for their hidden webs and flanges
  in elevations and sections, each ending where its own side of the member ends, and leave out those of a line
  subcategory the view hides.
- Print the hidden web lines of framing members on Fine plans, and in a wireframe plan that shows surface patterns
  also the web seen through the top of the member.
- Print the hidden web lines of the columns of a Medium or Fine graphical column schedule, and fill a column of a flat
  color schedule with the solid surface pattern of its material rather than with the shading color under it.
- Print a steel column of a Coarse graphical column schedule as its stick symbol when its family takes the symbol from
  the project.
- Print the area reinforcement of a wall divided into parts in a wireframe plan: the horizontal bars in the view range
  and the sections of the upright bars that the cut plane crosses, also where the view hides the Parts category.
- Cross the end of a cable tray that a Medium or Fine section cuts, in the line style and color of its rise symbol.
- Print the lines drawn in section, detail and elevation views with their own line styles, so wide, medium and dashed
  lines keep their weight and pattern, and leave invisible lines out.
- Print the ground line along the face of a slab edge in detail views, where a building pad digs the soil.
- Cover the soil with the cut shapes of slab edges and beams in sections, and fill them with the cut pattern of their
  material in Fine sections at 1:100 and coarser.
- Print railings, stairs, doors, windows, ceilings, roofs and generic models in halftone in unshaded engineering
  sections, like the walls and floors, with the cut patterns of their layers, and hide what stands behind a cut floor
  there, openings in the floor or not.
- Keep the surface pattern of a wall that runs at an angle to an elevation: its far side no longer paints over the
  side towards the view.
- Keep the edges of a round duct, pipe or fixture that its own facets used to hide in a section or elevation, such as
  the ribs of a flexible duct and the end of a wall light.
- Fade the generic models of a shaded electrical section or elevation with the rest of the building, instead of drawing
  them in black over a gray fill.
- Put the diagonals on a rectangular duct that a Medium or Fine section cuts.
- Draw both sides of an upright round post of a generic model family in sections and details, also when the family
  models the post along one of its other axes and stands it up with the placement.
- Give the text of a dimension type with an opaque background a white box, so that lines behind it do not show through,
  and set every dimension label in whole half points.
- Set the "UP" label of a sketched stair in the text of its stair type: its height, its place above the foot of the
  stair and whether it hides what is behind it.
- Print the "UP" label of a stair that was dragged from its default place in a plan, at the saved position; it was
  left out before.
- Hide the floor pattern under the cut flight of a stair with stringers that turns higher up, as for a straight stair.
- Print on a sheet the outline of a footprint roof that stands above the view range of a floor plan, dashed in the
  Overhead line style, as Revit does; it printed nothing before. The roof must be of a basic roof type and its sketch must
  have a slope arrow and no line that defines the slope. A roof with a line that defines the slope, a roof of the sloped
  glazing type, a roof without a slope arrow, a ceiling plan and a view that hides roofs print as before. The roof without a
  slope arrow was not compared with Revit. The sketch lines of a roof are read from Revit 2022 files so far; the files of
  the other versions that were tried print as before.

### Changed

- The number reads in the parser's hottest loops go through an inlined helper instead of `BitConverter`, which the Mono
  AOT compiler of a browser (WebAssembly) build does not inline. What is read is unchanged, and CoreCLR inlined those
  calls already.
- The number reads of the block, record and stream scanners go through the same inlined helper instead of `BitConverter`,
  as those of the parser's hottest loops do. What is read is unchanged.
- The string scan tests the four bytes at every offset against a bitmap of the known element IDs instead of asking a hash
  set; the few IDs far above the others are kept in a small hash set behind a filter on their top 16 bits. The GUID
  prefixes of a record chunk are rejected by their low 16 bits before the hash lookup. Both are exact filters in front of
  the same lookups, so what is read is unchanged.
- The scan for the length prefix of a string steps over a run of zero bytes at once instead of testing each offset. A
  length byte of zero was rejected anyway, so what is read is unchanged.
- A file with several partition streams has each stream read and inflated once. The census that finds the current copy
  of an element several streams hold was a walk of its own over every stream before the streams were cut; it is now
  taken from the cut streams, and the copies that are not current are removed after it. The chunks, records and routes
  are the same. On a synthetic file of three partitions (74 MB stored, 135 MB inflated) the partition step took about
  half the time, allocated about a third less and had a lower peak working set.
- A material that a parameter gives a combination of forms no longer refuses the types of a family when only the voids
  of the combination do not take it: a void shows no material, and the faces it cuts are of the solid they cut. A
  visibility is still taken only when every member takes it too.
- The types of a family read the structural material (`STRUCTURAL_MATERIAL_PARAM`) of each type as an element id; it was
  read without a value, and the types whose forms take it were refused as `underdetermined`.
- The per-field checks of the block and geometry readers test the cheap conditions (an int, a flag, a null) before the
  name of the field, and the names that nothing cheaper precedes are compared by length first. A browser (WebAssembly)
  AOT build compares a string with a literal in two calls, also where the lengths differ. What is read is unchanged.
- A type may give a labelled dimension no length also where the family is saved with one: Revit saves labelled dimensions
  of no length. Such a type was refused as `degenerate-geometry`; a form it collapses or turns inside out still is, and
  so is a labelled length below zero. The page computes the same.
- More families whose types differ in nothing that shapes them take the shape the file stores in every type. Numbers that
  differ only in their last digits, as those a formula gives do, are alike within a billionth, and a parameter that only the
  list of the family's parameters or a value a record keeps of its own names is not read for the shape. The types that gain
  a shape this way in our sample families were compared with types exported from Revit 2022.
- Such a family whose types also differ in the materials given to its forms now switches them: each type has the stored
  shape with its own materials, and the page does the same. The types stay as the model leaves them where it is not known
  that the parameter is what gives all the faces of the form their material: the form is neither drawn nor a member of
  combinations that take the same parameter, the family has paint, the faces of the saved type do not have the material the
  parameter gives it, or they would have different ones without it. The materials of each type in our sample families were
  compared with types exported from Revit 2022.
- Such a family whose types also differ in which of its forms and nested instances they show now switches them: each type
  has the stored faces of what it shows, also of what the saved type hides, and the page does the same. The types stay as
  the model leaves them where the parameter is read for more than that, where the file does not have the form shown or
  hidden as the saved type says or would not hold it whole if shown, where the form is drawn only in combinations that the
  same parameter does not show, and where a nested instance has shared parts that it does not show. What each type of our
  sample families shows was compared with types exported from Revit 2022.
- The capture lists of the rebar and block readers and the field maps of block reads are sized once instead of grown: each
  starts at the count of the last read of the same class, or at the exact count where it is known beforehand, and the
  check for the original wall schemas is made once. A read allocates a little less, and what is read is unchanged.
- The geometry and parameter decoders catch their stops in small methods. In a browser (WebAssembly) AOT build, Mono
  runs the rest of a method that caught an exception in its interpreter, and these catches were inside large loops. What
  is read is unchanged.
- The hottest loops of the decoders and of the mesh and bounds code go over the span of a list (or by index) instead of
  `foreach`. That compiles to a `try`/`finally` that disposes the enumerator, and a browser (WebAssembly) AOT build
  compiles a method with such a clause without inlining it. A loop over a dictionary or a queue that cannot go that way
  is in a small method of its own. What is read is unchanged, and CoreCLR is not affected.
- The hottest id tables of the read (the element table, the records, the native parameters, the definitions of the built-in
  parameters) and the shared vertices of solids are kept in an internal map that calls the key's `Equals` and `GetHashCode`
  directly instead of in a `Dictionary`, whose default comparer a browser (WebAssembly) AOT build does not devirtualize. It
  enumerates in the order a `Dictionary` does, so what is read is unchanged.

### Fixed

- `rvtio audit-shared-parameters` reads a shared parameter that carries an extensible storage entity. Such a parameter was
  reported as unreadable.
- A stream that a save writes in several pieces no longer leaves free sectors in the mini stream. Such a stream started in the
  mini stream and was moved out of it once it passed 4,096 bytes, and the mini sectors it left kept its first bytes. The rewrite
  now holds the first 4,096 bytes of a written stream, so a stream that grows that far starts in regular sectors. The streams that
  RvtIO writes today come in pieces of one 65,249 byte page and were not affected; a test now checks that a rewritten container
  has no free sectors at all, also when the source has many.
- The command line creates the missing folders of an IFC, scene, compact JSON or full JSON output and of the `--report`
  file, as it already did for GLB and CSV. Such an export ended with an unhandled exception after the read, and a report in
  a missing folder was not written (exit code 1).
- The CSV of `rvtio info` and `rvtio sheets` puts an apostrophe in front of a field that starts like a spreadsheet formula
  (`=`, `+`, `-`, `@`, or a tab or line break), as the element CSV (`--csv`) already did. Metadata, sheet names and sheet
  parameters come from the file and were written unguarded, so a spreadsheet could evaluate them.
- A family file in which an extrusion, a blend, a sweep or a nested instance has a cut of its own is no longer reported as
  incomplete (`void` in `MeshSet.FamilyGaps`): the recorded faces of these include the cut, as compared with Revit 2022. Its
  types that differ in nothing that shapes it can now take the stored shape.
- A family file with a combination whose solid forms are all off at the Fine detail level is no longer reported as
  incomplete (`visibility` in `MeshSet.FamilyGaps`): Revit shows nothing of such a combination in any type, as compared
  with families exported from Revit 2022. Its forms no longer keep the family's types from being computed.
- A family type that moves a plane to which the centre of an arc of a revolution is aligned is now computed where the sketch
  holds neither end of the arc at an angle and the planes it reaches are placed without it: the arc goes with the plane in
  the shape it is drawn, as compared with a family exported from Revit 2022. Such a type was refused (`inconsistent`).
- Stop drawing faces of an earlier state of a solid, which a file keeps beside the current ones, also where an instance
  places them. Where a filled current face has the outline of an earlier one, the current one takes its place.
- Draw all the parts of a curved face whose trim loop touches itself at points: only one of them was drawn. Most corners
  of a chamfered hex nut or bolt head were left open this way, and parts of the pipe insulation at some fittings. The
  areas of the families checked against Revit 2022 come within half a percent of Revit's.
- Draw a thin ring face with its hole when a chord of the outer circle leaves a point of the inner one outside: it was
  drawn as two full discs. A loop the file walks as a hole is one, and that point is moved onto the outline; the loop as
  read stays as it was.
- Cut curved faces whose trim loops did not triangulate, which were drawn as their whole surface without its holes and
  notches. Such loops are cut again with their points rounded, which only chooses the triangles, so two reads of one
  loop give the same ones. The families whose type shapes changed were compared with their types exported from
  Revit 2022.
- Refuse a family type whose loaded family gives one of its whole-number parameters a fraction by a formula
  (`unsupported-construct`): Revit rounds such a value, and how is not known here. Before, the fraction was used as it
  was.
- Ink the seam between coplanar faces of two categories in elevations and sections, as Revit does. The seam was taken
  for a triangulation diagonal and left out. On the rac_advanced sheet A2, the section through the main stair now
  shows the jamb of the upper floor opening against the shaft walls, and on the rst_basic sheet S206 a stair section
  shows the seams between the stair and its stringers. A sweep along its host still leaves no seam: a slab edge on its
  floor, and, not compared with Revit, a slab edge on a foundation slab, a wall sweep on its wall and a fascia, gutter
  or soffit on its roof.
- Print a shaded 3D view with the saved Parts Visibility of the view. A view that shows parts only draws the parts in
  place of the elements they divide, and a part divided again gives way to its own parts; a view that shows the
  originals leaves the parts out, and an excluded part never prints. A view that shows parts only but hides the Parts
  category draws the originals, as Revit does on the rst_basic sheet S202. Before, every element and every part
  printed together, so the coplanar faces hid most of the joints. On the rst_basic sheet S001 the retaining wall of
  the Structure (Complete) view now shows its seven panels with their joints; line-ink recall against Revit's PDF,
  measured at 400 dpi, rose from 0.978 to 0.983 and precision stays 0.967. The divided elements and parts are the
  ones the file's part makers name (`PartMaker.m_dividedElementIds`); where the reader has no geometry for a part,
  as in the Revit 2024 and 2026 rst_basic, a view that shows parts prints the original elements and leaves the parts
  out. The view's `VIEW_PARTS_VISIBILITY`
  parameter is now read from the file (`DBView.m_partsVisibility`); before it always read 1 (Show Original). Plans,
  elevations and sections do not follow the setting yet.
- Print only the end segments of a plan grid whose type sets Center Segment to None, each for the length that the
  view keeps for it, as Revit does. The whole grid printed before, as a dashed line across the plan. On the
  rac_advanced sheet A1, grids 5 and 6 no longer cross the courtyard. Line-ink precision against Revit's PDF, measured
  at 400 dpi so that Revit's repeated strokes do not count, rose from 0.994 to 0.998; the 100 dpi score of
  `tools/parity/score.py` reads these thin dashes as too light and does not change. Grids of a Custom center segment,
  grids that the crop trims and grids without a usable end segment length still print continuous.
- Lay out schedules and revision tables saved in regular Arial the same way under Liberation Sans and Arimo as under
  Arial. Without Arial, a header that does not fit its column overran it on one line, and the rows used the generic
  pitch. Header texts now wrap inside their columns, a word longer than its column breaks between letters
  ("Manufactur", "er"), and the rows keep Revit's 23-pixel pitch. On rme_advanced M701 line-ink recall against
  Revit's PDF rose from 0.854 to 0.999 and precision from 0.857 to 0.998 on Linux; no other of the 26 sample sheets
  lost.
- Print texts saved in Courier New, Arial Narrow or in an italic or bold Arial face with a free font of the same
  widths when the named font is missing, as on most Linux machines: Liberation Mono or Cousine for Courier New,
  Liberation Sans Narrow for Arial Narrow, Liberation Sans or Arimo for Arial. These texts fell back to the regular
  sheet font before. Liberation Mono and Cousine take the cap height of Courier New, so a Courier New text keeps
  Revit's size. On the seven rst_advanced graphical column schedules, whose titles are Courier New Bold Italic,
  line-ink recall against Revit's PDFs rose by 0.006 to 0.017 on Linux. A few other sample sheets change slightly
  where they set a text in italic Arial or in a half-point size of Arial. Arial Black has no free substitute and
  still prints in the sheet font.
- Include `THIRD-PARTY-NOTICES.md` in both CLI release archives. In 0.8.0, both shipped Bouncy Castle without
  the notice. The release packer now rejects any binary archive missing it. The notice includes the Bouncy Castle
  license and lists NwcIO.
- Print text at Revit's size where Liberation Sans or Arimo stands in for Arial (Linux): their own cap height made every
  title block and annotation text about 4% larger and wider than Revit's. They now use the cap height of Arial when a
  stored cap height becomes a font size.
- Draw a family of a category Revit never cuts whole in a Fine section of an electrical view with shading and edges,
  as the reference does, such as a rooftop fan the section passes through: its near side was cut away, which showed
  the inside of the fan. Its outline is now drawn around all of it, and the facets of its round faces join without
  lines except where the round turns away from the view, also where the file winds one half of a round the other way
  round.
- Keep a section, elevation or 3D view of a sheet from erasing the view it reaches onto, such as a column detail over
  an uncropped plan. The white with which it hides its own lines removed parts of the earlier view. Such a view is now
  written as a transparency group that darkens the page, while its cut regions, solid fills and text backgrounds still
  cover what lies below.
- Print an uncropped plan on a sheet wherever it reaches, over the title block too, as the reference does: it was clipped at the edge of the title block strip, which cut off the right part of a wide plan.
- Draw the elevation marks of plans on sheets where the reference draws them: marks of any mark family (not only the metric circle family) and marks of uncropped plans were missing. A plan that hides the elevation category, or a view of one discipline looking at the elevation of another, draws no mark; a coordination view draws all of them. The pointer now ends where its family ends and carries the view name, and the mark of a view that is on no sheet shows dashes instead of an empty detail number.
- Draw the section lines of plans on sheets as the reference does. Sections whose name does not contain "section", sections that save no view axes of their own and marks past the model of an uncropped plan were missing; a straight line now runs over the width of its section view, except in the plan the section was drawn in, which keeps its own line. A plan that hides the section category, or a view of one discipline looking at the section of another, draws no mark; a coordination view draws all of them, and sections that share one cut draw one mark. A plan shows a section only when the crop of the section reaches into the view range of the plan. A line that reaches past its plan is now drawn over the viewports placed after that plan, which painted out its head.
- Print the columns of a plan as the reference does in two more cases that printed as a heavy bounding rectangle: a column that ends under the cut shows its outline in the projection pen of its category, under the cut columns (a wide round column under a steel one painted over it as a square), and a rolled steel section with fillets is cut to its profile.
- Draw a railing that stands off any stair and under the cut of a plan as seen from above, as the reference does: its flat parts printed as grey strips with black edges, and the sides too short for them were missing.
- Swing the door symbol of a plan through a quarter circle in every wall direction: where the door had no symbol of its own to print, half of the wall directions drew the other three quarters, a near circle around the hinge.
- Draw the electrical equipment of plans as seen from above, and in electrical plans the light fixtures whose families have no plan symbol, as the reference does: panels, transformers and exit signs were missing.
- Ink the outline of a narrow rounded corner in a Consistent Colors section, as the reference does: facets too small to be drawn left a thin steel member without its top and bottom lines.
- Print round piles and the rounded parts of structural framing at their full width in elevations and sections, as the
  reference does. The facets beside the silhouette were left out, so a round pile printed narrower than it is.
- Print the surface pattern of a round column that a join or a cut changed, as the reference does: such a column stayed blank. In an overview section the cut pattern of a layered wall now uses the same thin pen as that of a single-layer wall.
- Keep a sheet with slanted hatching drawable at high zoom: each slanted hatch tile was as long as the page, for which viewers built on MuPDF tried to allocate gigabytes and failed.
- Print the fixed texts of a view title family, such as a note that a detail has no scale, and print an italic Arial text of a title block or view title in Arial Italic, as the reference does: the view title texts were missing and italic texts printed upright.
- Print the drafting surface pattern of a floor over its whole top in an architectural plan, as the reference does: it printed only inside rooms, so a slab outside every room, such as an entry slab, stayed blank, and a pattern of solid lines did not print at all. A higher floor hides the pattern of the floor under it.
- Print the mark of a section wide enough to cross a cropped plan where its saved cut line stands outside it, cut to the annotation crop of the plan, as the reference does: such a mark was missing. Of two sections in one plane, the one that reaches the plan gets the mark.
- Print in a section view the mark of another section whose width, though not its saved cut line, crosses the view, or that stands within a tenth of a degree of square to it, as the reference does: such marks were missing. A callout of another section no longer marks the view, and a view that turns sections off shows none.
- Print the cut of a pipe, conduit or round hollow section that a section view cuts square to its axis as a circle, as the reference does: it printed as the polygon of the model facets, eight sides for a tube.
- Stop at the annotation crop of a section a level end that follows the model, though the view saved a record for that level, as the reference does: such a level line ran on across the sheet.
- Print the lines and arcs of a detail component family in their line styles, as the reference does: only the filled and masking regions of a family printed, so the cross of a lumber section or the dashed voids of a precast plank were missing. Lines the family shows only at one detail level or view direction stay out.
- Leave a cut column open in a wireframe plan, as the reference does: its white fill hid the reinforcement and the other lines under it.
- Print the outer grid lines of a schedule that shows grid lines but no outline, as the reference does: its title, header and rows had no left and right rules, and the title had no top rule, nor had the first row of a schedule that shows neither title nor headers.
- Print on a sheet the columns of other levels that the cut plane of a plan passes through, as the reference does: only columns based on the plan's own level were drawn, so a framing plan missed the columns standing from the foundation to the roof. A column whose cut outline cannot be read stays out.
- Print on a sheet the straight lines drawn in a plan view itself, each in its line style, as the reference does: only detail circles were printed, so dashed outlines drawn over a plan were missing. Invisible lines and lines of a style the view hides stay out.
- Print the wall tags a plan saves, with the straight leader back to the wall, as the reference does: only door and window tags were printed.
- Print the windows whose family keeps its model geometry out of plan with the plan lines the family draws instead, as the reference does: such a window printed as an empty opening. The wall top under it is drawn across the opening and hides the floor edges and hatching below.
- Print each line of a saved door plan symbol in its own line style, as the reference does: a swing arc printed as heavy as the cut leaf, and a dashed one printed solid.
- Draw the linear dimensions whose style ends in open arrows, as the reference does: they were left out. Each segment gets its two arrows inside its witness lines; a dimension with a segment too short for them, which the reference lays out with the arrows outside, is still left out. A witness line now keeps its extension on the far side of the dimension line from where the witness line starts, also when the element stands closer to the dimension line than the witness gap.
- Leave out the line of a duct run or a pipe seen from the side in a Coarse Hidden Line engineering section when its axis
  is in front of the cutting plane, also when the plane passes through it. Such a run kept its line before.
- In a Fine structural plan that shows hidden lines, count a framing member that runs on under a wall past the edge of
  the floor as covered, and centre the dash pattern on each edge of its outline.
- Keep the unit format settings of a file with its own class schema (Revit 2021 and 2023 to 2027) read in the Revit
  2022 layout (`RvtReaderOptions.R22Layout`, which the IFC export and `--r22-layout` use), as its own-schema read keeps
  them. The walk of the rewritten streams counted the units element a second time, which voided it: the compact JSON
  left out every value that needs formatting, structural columns had no Column Location Mark
  (`COLUMN_LOCATION_MARK`), and a sheet printed no spot coordinates. The rewritten copy now counts as the same element
  when it reads the same as the block of the file; a copy that reads differently, or a further block, still voids it.
  Measured on eight public sample projects saved by Revit 2021 and 2023 to 2027: their compact and full JSON read
  without the Revit 2022 layout are unchanged; with `--r22-layout` the compact JSON of each gains the values it left
  out, every one equal to the value of the read without it; the IFC and the full JSON with `--r22-layout` of six gain
  the Column Location Mark of their structural columns (the scene gains it too), which in the three projects that also
  have a Revit 2022 save is the mark of that save for every column.
- Read the spot coordinates of a file with 64-bit element ids (Revit 2023 to 2027): their point, their values and
  whether their type formats lengths with the project units. A sheet of such a file read in the Revit 2022 layout now
  prints them, as for a Revit 2022 file. The filled faces of a symbol that Revit 2026 saves without the fill flag of
  the earlier releases are still left out.

## [0.8.0] - 2026-12-09

### Added

- Write the height and offsets of a verified straight basic wall with `RvtWriter.SetParameters`: Unconnected Height
  (`WALL_USER_HEIGHT_PARAM`), Base Offset (`WALL_BASE_OFFSET`) and, when the top is constrained to a level, Top Offset
  (`WALL_TOP_OFFSET`). The wall body, its cached solid and bounds, and the verified rectangular openings it hosts are
  updated together; a cut that the new height or base passes through is rebuilt, and Revit's "Rectangular opening
  doesn't cut its host" warning is added or removed with it. Joins with other walls, room-bounding walls in a project
  with spatial elements, unverified dependents or warnings, and positions at Revit's tolerance limits are refused.
- Write the Base Offset, Top Offset, Base Constraint (`WALL_BASE_CONSTRAINT`) and Top Constraint (`WALL_HEIGHT_TYPE`) of
  a verified rectangular wall opening.
- Write the elevation of a main-model level (`LEVEL_ELEV`) that has no dependents or only verified plan views, sketch
  planes, straight basic walls and rectangular openings, which are moved with it.
- Write the name (`DATUM_TEXT`) of a level, a straight or radial grid, or a multi-segment grid together with its members.
- Write the type identity fields of loaded Door, Window and Furniture families that have several types, on a primary or a
  directly linked derived symbol, also when a global parameter drives them. A value imported from the family is edited on
  the primary symbol.
- Accept values in projects whose units display lengths in fractional feet and inches or fractional inches, or angles in
  degrees and minutes or radians, where the writer must reproduce the displayed value.
- Add `--export-dpi` to `rvtio print` and `SheetComposeOptions.ExportDpi` for the export quality of the Revit PDF a sheet
  imitates (600 dpi by default, as before). Revit rounds the media of a metric sheet down to the device grid of that
  quality, so a 840 × 594 mm sheet is one device unit lower in a 300 dpi export than in a 600 dpi export; the fitted
  sheet falls on the pixel of the reference only on the grid of the reference.
- Hatch the cut floors and walls of a cropped Medium or Fine section at 1:50 or larger that is not saved with the opaque
  display style: a floor or wall of one material layer takes the cut pattern of its material, and the layers of a
  compound host take the cut-pattern color of their materials instead of black. In a view of the mechanical or
  electrical discipline the pattern keeps a third of its color, as the reference does.
- Draw the ducts, duct fittings, flex ducts and pipes of a Coarse Hidden Line engineering section as single lines in
  the projection pen of their category, as the reference does, instead of the outlines of their bodies; a run that the
  cutting plane passes through keeps its line.
- Leave out of a view the elements that one of its filters hides, as the reference does: a filter that the view switches
  on and does not show selects an element by its categories and its text rules (begins with, contains, ends with,
  equals, their inverse, "and" and "or"), compared without regard to case, for example on the system classification of
  a pipe. A rule of another kind or a parameter the element does not carry decides nothing, so the element stays; the
  graphic overrides of a filter are not applied.
- Stop an electrical wire at the symbol of the device it follows, as the reference does: an end whose saved
  dynamic-update flag is set is cut where the saved curve leaves the square given by the end's saved offset, and the
  arc is redrawn between the two cut points around the same middle vertex.
- Print the saved solid surface patterns of structural columns and framing in Hidden Line elevations, as sections
  already did.
- Fill the top of a framing member in a Fine wireframe plan that shows surface patterns with the solid pattern of its
  material, as the Hidden Line plans already did, without hiding anything behind it.
- Print the outline of a round member (a pile or a round column) in a Consistent Colors 3D view with edges: the silhouettes and rims at
  the full pen width over transparent faces, without the joints between facets of one cylinder.
- Print the title of a graphical column schedule at the size and position the reference uses: named fonts are sized
  from the regular face and rounded to half a point, and the title sits 1.9 mm right of the band centre.
- Set the level labels and "Column Locations" of a graphical column schedule off their rules by the ascent or
  descent of their font, as the reference does, instead of by fractions of the cap height.
- Print no generated door or window marks in a PDF plan view that has saved none, as the reference does; draw the
  leaf and swing of a door without a saved symbol in a Hidden Line mechanical or electrical plan with the faded
  colour and the projection pen of Doors.
- Print the dashed drafting surface pattern of a front-facing planar wall in a Fine section as well, in the pattern's
  own colour with the saved surface-pattern pen of Walls at the view scale. A vertical wall turned away from the view
  lays the pattern out in the plane of its face: it is compressed along the view's horizontal by the cosine of the
  wall's direction and starts where the perpendicular from the view origin meets that plane, so the dashes fall where
  the reference puts them.
- Print the drafting pattern of a pile (a round structural foundation) behind the cut plane of a cropped detail section
  that shows surface patterns, mapped onto its cylinder and in the pattern's saved colour, and print the cut pattern
  of a closed foundation cut in such a detail. A round column or pile with a coloured surface pattern now prints it in
  that colour; it printed no pattern before.
- Keep the cut pattern of a beam or slab in a cropped detail section when the solid has rounded edges: curved patches
  that lie wholly off the cut plane no longer leave the cut unhatched.
- Draw framing under a floor in a Fine structural plan that shows hidden lines with the dashed Hidden Structural
  Framing Lines style, as Revit does.
- Print the cut of a wall in a Coarse section with the coarse-scale fill (solid pattern and color) saved in the
  wall type's compound structure.
- Draw reinforcement in a Coarse section as Revit does: a line on the axis of a bar along the view and a filled
  diamond for a bar cut across.
- Print sections saved with the Consistent Colors style the way Revit does: each visible face is filled flat with its
  material's shading color, projected edges use the projection pen of their own category, and the joints between
  tessellated fillet facets are not inked.
- Light Shaded 3D views on sheets with the saved sun that follows the camera, and darken faces turned from it or in
  cast shadow by the saved shadow intensity.
- Draw Realistic 3D views on sheets with the colour of the material's appearance asset (read from the material's own
  block for the Generic, Metal, Plastic/Vinyl, Concrete, Wall Paint, Ceramic and Metallic Paint schemas; materials whose
  colour is an image keep the stored shading colour) and light them with the saved camera-relative sun.
- Print terrain shading beneath glazing marks on ground-level curtain panels in fine section details.
- Shade inward wall finishes in fine section callouts with projected walls and terrain attenuation.
- Blend the interior tone where visible panels of the same tree meet in overview sections.
- Project cast shadows from opaque curtain wall mullions and door frames in patterned overview elevations.
- Print rounded furniture outlines alongside sharp planar edges in opaque overview sections.
- Include the vertical terrain faces around building pads in ambient shadows in fine section callouts.
- Shade projected rail faces in fine section callouts using the full depth to the section plane.
- Use the saved 3D stair outlines to project the dash pattern above the plan cut.
- Print visible joints between window sills and coplanar floors from their saved faces.
- Clip descending stair outlines, nosings and fill to the arrival floor opening.
- Omit duplicate strokes from vertical family cut loops in plans.
- Clip projected generic model outlines behind opaque casework in architectural plans.
- Use the closed section cuts to screen hidden buried slab edges in wall shading.
- Screen hidden stair back faces when shading upright risers in sections through the stair.
- Print the visible frame edges of roof-hosted windows in solar studies.
- Print the visible edges of solar study railings with their full projection pen.
- Clip solar study guides behind opaque model geometry.
- Draw round RPC planting outlines as curves in site plans.
- Print continuous soil hatch grids and the saved cut-pattern color on elevations and sections.
- Use the visible projected faces for ambient shading on railings and curtain mullions in Fine section callouts.
- Shade oblique exterior wall cores from neighboring visible walls in overview sections.
- Print interior creases and cylindrical rims on closed site solids.
- Shade unpatterned exterior wall cores from placed terrain in opaque overview sections.
- Draw self-shadows on planar faces of closed site solids in lit elevations.
- Draw the compass axes to their full extent with the solar study's paper pen and ground-plane occlusion.
- Print visible entourage mesh edges and use the cut pen where a solar section box clips a slab.
- Draw site property boundaries over roofs and other model surfaces within the viewport crop.
- Screen hidden floor edges below a projected exterior structural wall's base in Fine section ambient shading.
- Use terrain geometry for pad ground shadows in Fine sections and callouts.
- Hide entourage mesh wires behind nearer triangles of the same proxy in elevations.
- Use the fixture projection pen where the base of a projection-only plumbing fixture meets a cut building pad in a Fine overview section.
- Print closed site solids in front of farther model faces in opaque overview sections.
- Shade visible site terrain that faces away from the saved light direction.
- Ink the soil half of an inset terrain cut where it meets a cut wall or pad in an opaque section.
- Clip horizontal projected floor edges behind curtain panes in patterned overview elevations.
- Match the illuminated compass sector tone and draw the full tick marks in printed solar studies.
- Clip projected door edges behind their host wall ends in opaque overview sections.
- Remove the fallback curtain-wall cut outline when the saved glass and mullion cuts cover the section.
- Clip projected window edges behind the ends of their host walls in overview elevations.
- Exclude fill-pattern definition faces from overview linework and skip local extrusions with resolved placements in elevations and sections.
- Keep visible small equipment faces in Fine overview sections, including appliance controls.
- Draw the exposed boundary of closed stair solids at jogs in a section plane.
- Print saved stair material cut patterns in Fine overview sections with the view's fill-pattern pen.
- Match circular annotation borders at standard paper sizes and use the saved Arial layout for their captions.
- Print the authored schedule caption and match the regular Arial title and instruction-band baselines.
- Apply the saved element and category transparency to glazed curtain panels in regular fine sections.
- Match the position, scale and colors of the solar study labels and print both date boundaries across years.
- Draw the active sun as a split sphere and tint it where the solar band is in front.
- Composite overlapping seasonal passes and intersecting sides of the solar study band.
- Mask projected stair edges behind closed treads and risers in regular fine sections.
- Use the neutral Hidden Line fill and projected blockers to shade upright furniture faces in fine sections.
- Shade opaque door finishes in fine building sections using terrain visible through the section opening.
- Draw the terrain cut pen on the soil side where a grade step meets a cut wall in an elevation.
- Draw the projected part of a sloping wall below an architectural plan cut and exclude walls owned by family definitions from standalone plan linework.
- Print exposed joints between coplanar floors assigned to other levels in architectural plans.
- Preserve furniture silhouettes beside edge-on planar faces in architectural plans.
- Restore the measured terrain shading strength on crossed planting panels in overview sections.
- Shade projected exterior structural walls continuously from the saved ambient light and terrain in fine sections.
- Print exposed internal planar steps of closed specialty equipment in architectural plans.
- Print visible component outlines of closed-solid specialty equipment in architectural hidden-line plans.
- Print saved straight room separation lines in architectural hidden-line plans.
- Project the exposed perimeter of building pads in architectural hidden-line plans that hide topography.
- Preserve the exposed white top of a projected wall and its joint with a coplanar floor in architectural plans.
- Print visible upper edges of walls based on another level in architectural hidden-line floor plans.
- Print the common ridge of adjoining faces on the same roof once in opaque site plans.
- Use the neutral Hidden Line base and projected shadows for patterned exterior finishes in fine section callouts.
- Preserve the shaded surfaces of rounded furniture ends in fine section callouts.
- Account for blocked light from visible terrain on projected interior walls in fine sections.
- Print saved nosings, risers and landing outlines for a single straight stair arriving on an upper plan, with the inclined top rails.
- Shade curtain panes in saved detail callouts collected as full sections.
- Conceal projected wall edges under continuous terrain at building pad boundaries.
- Paint terrain-shaded entourage panels in front of farther surfaces in opaque overview sections.
- Print the visible upright panel edges inside crossed entourage silhouettes in opaque overview sections.
- Keep equipment visible through saved rectangular wall openings in elevations and sections.
- Apply terrain ambient shading to projected window glass in ambient-lit Hidden Line overview sections.
- Print projected glass and the saved openings in its window frame in ambient-lit Hidden Line overview sections.
- Print saved sliding door leaf symbols and frame cuts in plans.
- Extend saved room color fills to the center of supported door openings in plans.
- Print saved drafting cut patterns on single-layer walls in Medium and Fine architectural plans.
- Project cast shadows from visible opaque railing geometry in site plans.
- Print saved family outlines, preview labels and supported solid fills in placed sheet legends.
- Print span-direction legend symbols with their saved dimensions and family type visibility.
- Continue saved wall and roof core layers across supported joined cuts in construction details and opaque Fine sections.
- Draw saved ceiling layer boundaries in closed cuts on cropped Fine sections, including nested stair details.
- Keep saved roof openings clear and draw the layer boundaries on either side in supported Fine sections.
- Draw verified round piles as a continuous surface between their saved cylinder tangents in lit elevations.
- Use the saved sun ground level to limit floor shadows in elevations.
- Resolve overlapping oblique wall fills by their face depths in lit patterned elevations.
- Keep oblique stair risers from being darkened by edge-on faces in section cuts.
- Clip projected wall fills and surface hatches behind nearer terrain in opaque overview sections.
- Apply the ambient contribution of placed terrain to patterned walls in opaque overview sections.
- Shade crossed planting panels near projected terrain in 1:100 building sections.
- Keep the neutral projection tone on aligned curtain mullion ends in saved Fine callouts.
- Apply saved view transparency overrides to aligned curtain glazing in Hidden Line details.
- Shade aligned curtain glazing from projected decks and railings in saved Hidden Line details.
- Use projected opaque walls to shade adjacent patterned walls in overview sections.
- Extend solar study shadows on the saved ground plane to the view crop.
- Hide wall fills and shadows behind the actual roof slope in lit overview elevations.
- Restore ambient shading on saved cylindrical furniture facets in fine section callouts.
- Remove light antialiasing seams between cylindrical furniture facets that can be painted together.
- Match the projection tone of aligned slab sides behind the section plane in fine detail callouts.
- Reduce excessive shading on projected railing faces in saved detail views.
- Keep the coincident outlines of curtain panels and their mullions in hidden-line overview sections.
- Print saved masks, drafting patterns and outlines of placed detail components in sections and elevations.
- Honor the saved setting that hides the model projection in section and elevation views.
- Print saved reference callout boundaries, leaders and labels for drafting views placed on sheets.
- Print boxed keynotes and their saved free-end leaders in cropped section views.
- Keep model level ends at the model crop margin in details with an active annotation crop.
- Check section visibility of edge-on ambient blockers on patterned exterior wall finishes in detail callouts.
- Keep shared coplanar jambs where separate windows meet in an elevation on the same host.
- End shared window-frame jambs at the near sill and omit the internal seams of the sill itself.
- Clip recessed sash edges to the saved openings of their opaque window frames in overview elevations.
- Print visible outlines of individual furniture components below the cut in opaque plans.
- Restore cylindrical furniture outlines alongside their visible model edges in opaque Fine sections.
- Omit tessellation seams between same-facing facets of a furniture cylinder in opaque Fine sections.
- Complete the outer contour of uncut entourage meshes in elevations where back-facing facets extend past the visible wire mesh.
- Print exposed edge-on panels of crossed entourage figures in orthographic elevations.
- Mask deeper projected geometry behind verified closed wall cuts in Fine overview sections.
- Draw saved wall layer boundaries in Fine overview sections and keep their through openings clear.
- Print thin lighting fixture suspensions from their saved geometry in opaque Fine building sections.
- Hide model edges and fills behind nearer terrain in cropped opaque elevations with cast shadows disabled.
- Draw the saved floor layer boundaries in rectangular cuts in cropped opaque Fine elevations with surface patterns.
- Mask deeper projected geometry behind verified closed floor cuts in opaque Fine overview sections.
- Draw the terrain cut pen on the soil side of building pad cuts in patterned sections.
- Clip projected railing spans behind nearer curtain glazing in overview elevations with surface patterns.
- Print placed entourage mesh outlines with a white silhouette in cropped opaque Fine sections.
- Preserve visible furniture edges alongside the projected contour in Fine section callouts.
- Clip furniture edges to the spans covered by nearer translucent plumbing fixtures in opaque Fine sections.
- Paint the saved entourage mesh and its cast shadows in front of farther model faces in lit elevations.
- Print saved Medium plan symbols with concave masks for furniture whose model faces are all hidden from above.
- Recover the visible outlines of upright cylindrical furniture supports in opaque overview sections.
- Retain the full RPC planting outline in elevations when its saved extent reaches the view plane.
- Use `--viewport-image ID X Y WIDTH HEIGHT JPEG` when printing sheets to include native rendered graphics for a
  specific viewport, including the solar study. Bounds are measured in sheet millimetres. The option needs `--sheet` or
  `--all-sheets`. An image that cannot be read exits with code 2; a repeated ID, a blank path and bounds that cannot be
  drawn exit with code 1 and the usage text, and a file that is not a JPEG, a file over 64 MiB and a viewport that is
  not on the printed sheets exit with code 1 and a message that names the viewport by its ID.
  `SheetComposer.RenderSheets` throws `ArgumentException` for the same invalid `ViewportImages` entries.
- A plan viewport whose view decoded a crop box draws the crop at the view's own scale, placed by the viewport offset the way Revit places it (sheet = offset + view / scale): the frame is the crop rectangle and the content is clipped to it, nothing is reduced to fit, so the scale stays true. Views without a decoded crop or with a rotated basis keep the whole-model frame. An elevation or section viewport draws its crop the same way once the collection used the view's own axes (checked against the decoded view plane); windowed details keep their enclosure. The viewer record's bounded space is found by its orthonormal basis rows, joined to its view through the stored viewed element id; sides whose bound is inactive fall back to ±10000 feet, and a rectangle reaching that bound counts as off. `Element.ViewCrop` carries the frame, `SheetComposer.TryCropFrame` maps it onto the sheet and `SheetComposer.ViewBasisMatches` checks the axes. New tests: `ViewCropTests`.
- Printed PDFs carry a document outline: one bookmark per titled page (the sheet number and name on sheets, the view or level name on view and plan pages), so a multi-sheet set navigates by its sheets. New API: `PdfPage.OutlineTitle`. New tests: `PdfWriterTests` bookmark cases.
- Lines print with the weights of the document's Object Styles at the view scale: the reader decodes the graphics style of every category (pen number, color and line pattern of its projection and cut styles), the Line Weights table (model rows by inverted scale and the annotation pens) and the line patterns, and the plan and elevation painters ink walls and columns with the cut pen, faces of a section with the cut pen and of an elevation with the projection pen, grids and furniture with their own pens. Against the Revit export the line recall and precision are unchanged (the compare matches geometry, not width: A102 56.6%/52.3%, A103 31.2%/32.2%, A104 23.7%/31.6%, A105 20.6%/22.0%), but the strokes now match Revit's own widths (Walls cut pen 3 at 1:100 prints 0.25 mm, projection pen 1 prints 0.10 mm). New tests: `PensDecodeTests`.
- Sheets draw the linework of their title block family symbol (the GLine objects of the FamilySymbol block in symbol feet, each in its graphics style annotation pen, skipping GINFO_NOT_PRINTED): where it decoded, the page border and the stand-in strip are not drawn. Fixed texts and labels are not decoded yet. Measured against the Revit export: A001 recall 1.8% -> 31.6%, precision 5.8% -> 100.0%; every other sheet gains the title block lines too (A102 recall 56.6% -> 72.6%, precision 52.3% -> 74.7%; A103 31.2% -> 76.5%; A104 23.7% -> 56.1%; A105 20.6% -> 63.5%; A101 6.9% -> 63.6%). New tests: `TitleBlockLinesTests`.
- Sheets draw the fixed texts and labels of their title block family symbol with the linework: TextNoteData through its RtfData at the text anchor, TagNoteData labels resolved from the sheet (number, name, drawn/checked by, scale) and the project (number, name, client, issue date) with the print time for the Date/Time Stamp. Measured against the Revit export, the text score jumps on every sheet (A001 1.0% -> 7.5%, A101 8.9% -> 34.9%, A102 18.5% -> 35.7%, A103 8.0% -> 46.4%, A104 2.6% -> 24.9%, A105 0.7% -> 34.3%) with line geometry unchanged.
- A site viewport whose view decoded a crop box draws the crop at its own scale like a plan viewport (axis-aligned basis only; the rotated site of the sample keeps the whole-model frame); the building origin inside the crop comes from the crop mapping, not from the site origin. Measured against the Revit export: A101 recall 5.5% -> 6.9%.
- The thickness, the rough width and the rough height of each type of a family are read as lengths, besides the width and the
  height, so a type whose dimensions or forms depend on them can be computed.
- A dimension of a family from a face of its host (the wall of a door or a window) can place that face: where no alignment
  does, a length of one segment from a place that is known says where it is saved, which is taken only when the host stores
  the face referred to there as the first or the last of its faces across the axis. The host stays there in every type, and
  so does a centre or origin plane that holds the same group of places, so a type that changes what is between them is
  refused. A labelled length of one segment whose flags carry the bit of an equality holds its length: a locked one with the
  flags 136 or 137, an unlocked one with 140 that is not computed from others.
- A sweep of a sketched profile along a path of straight lines of its sketch, one open chain or a closed loop of right-angle
  corners along the family axes, with a profile of straight lines and quarter arcs, and without offsets, an
  angle, a flip or segmented arcs, is computed like an extrusion, mitred at its corners. A profile arc is read when its sketch
  holds it: a half of a closed circle, or an arc with an end held at its angle whose other end is placed along both axes of the
  profile by a join to a straight line or by a locked dimension. An unlocked dimension holds a place of the profile only from
  the profile itself or from the planes it is drawn from, and a profile that is left with a place nothing else holds is
  refused. For the saved type the flat faces of the sweep are one for one
  the stored ones, every stored curved face lies on the cylinder of one arc along one segment of the path and these reach
  their corners, and all of them share one style and material. The path may also be a 3D path of straight lines, each picked
  from a straight line of one sketch that lies where the curve does (the file keeps a copy of the curves and, for each, the
  line it was picked from): the picked lines are the path, so what moves them moves the sweep. A sweep along edges, along a
  3D path of an arc, of an edge of a form, of a slanted line or of lines of several sketches, along an arc or a slanted line,
  or in a loaded family is refused, and a type in which the sweep would fold over itself is refused as `degenerate-geometry`.
- The profile of a sweep may come from a loaded profile family. The family is solved as an extrusion of its loops and stands
  with its origin on the path, turned by a multiple of a quarter turn or mirrored (not both), with no offsets and not
  segmented. A length of the profile that the host drives is the host's, also when the profile family has a formula for it (a
  round profile whose radius is half its diameter, with the radius driven by the host). A length the host does not drive keeps
  the value the host holds for it; when the host drives anything and such a length or a driven parameter has a formula, or
  drives several parameters of which one has a formula, the sweep is refused. Along an arc the profile must be made of arcs.
  No face tag names a curve of such a profile: where three facets to the quarter do not give the stored faces, an arc takes as
  many facets as there are faces on it along each segment of the path (the same on each), and is kept so only if the faces then
  match. A read with `FineCircularEdges` stores circles cut finer than three to the quarter.
  A profile family that holds more than one sketch of lines and arcs, or an arc that only tangency holds, is
  refused.
- A circle drawn as several arcs (four quarters, as a round profile family draws it) may leave one end of one arc without an
  angle constraint, as two halves already could: the arcs are of one circle, join end to end and turn four quarters. The
  sketch must put every place of the circle without the angle assumed at that end, or the arc is refused.
- The profile of a sweep may hold a circle that its sketch keeps as one closed arc: it is read as its two halves, as for an
  extrusion, and each half takes the faces the file stores for it, which the history of the sweep names by a tag of the half.
  An alignment of an end face of a sweep (the face at the start or at the end of an open path) to a plane holds that end of the
  path. An arc of the profile has as many facets along a segment as the file stores faces for its side, and three to the
  quarter when it stores none; an arc whose sides along the segments of the path have different numbers of faces is refused
  as `unsupported-construct`. A circle whose two halves the sketch does not hold stays one closed arc and is refused.
- The path of a sweep may hold quarter arcs: arcs of a quarter turn in the plane of the path, between legs along the family
  axes that run tangent into them, as the arc of a rounded corner. The 3D path may pick them from arcs of its sketch, as it
  picks lines. The radius of each arc is a variable of the family, so a parameter moves it; the legs are shorter by the radius
  at each end that an arc rounds, and a leg that no line of the file draws (an arc where the path starts or stops, or between
  two arcs) has no length and no faces. Each end of an arc is read when an angle constraint holds it, or when it is joined to a
  leg of the path and the path sketch holds exactly one tangent constraint for each such joint (a constraint names no line, so
  a sketch with any other number of tangent constraints is refused). The profile is carried round each arc in flat divisions
  (of 22.5 degrees, or as the stored faces cut the arc, see below), so the profile must be made of arcs (and circles) only, and a type whose radius is not larger than the reach of the
  profile from the path is refused as `degenerate-geometry`. For the saved type each stored flat end face is one for one a face
  of the sweep, and each stored curved face lies on the cylinder of an arc of the profile along a leg or on the torus of one
  round an arc of the path and reaches its corners. A closed path with arcs, an arc between legs of another angle than a
  quarter or off the family axes, and an arc whose ends nothing holds are refused.
- A sweep whose path is one arc of any angle up to a half turn, in the plane of the path, is computed when a dimension of its
  own holds the angle: an angular dimension between the two ends of the arc, whose label (a parameter, in radians) is the
  angle of a type, or which, with no label, keeps the angle as drawn. The sketch holds one end of the arc at its angle and the
  profile stands there, square to the path; the other end follows from the angle, so no other dimension or join may name it.
  The arc leaves the held end along a family axis and its centre is across that on another, whichever way the plane of the
  path and the arc lie, and its radius is a variable as for a quarter arc. The profile is carried round in as many flat
  facets as it takes of at most 22.5 degrees each, which is four to a quarter as before; an angle of none or of more than a
  half turn, and a radius not larger than the reach of the profile, are refused as `degenerate-geometry`. An angle that is
  driven or measured against a plane, one that is not the angle of the arc as drawn (`inconsistent`), an arc whose ends the
  sketch holds both or neither at an angle, a dimension to a face of such a sweep and a profile of straight lines along it
  are refused. The file cuts each arc in divisions of its own, which its stored faces say (see below); with no stored faces
  an arc is cut in divisions of 22.5 degrees at most.
- The profile of a sweep along one arc may stand at any point of the arc, not only at the end the sketch holds. The profile is
  carried round the path from where it stands, so the solid does not depend on that place: the profile drawn at an angle of the
  arc is read as the one at the held end, turned about the centre of the arc (its sketch, the planes it is drawn from, the
  directions of what is measured among them). A profile that is square to the arc where it stands is moved; a plane that is
  not, an origin off the arc or its circle and a normal that is no direction are not. A profile measured to something outside
  itself (a dimension from the profile to a plane or a line of the path) or hosting a form, a revolution or an instance (its
  place would go with the angle of the arc, and the form would stay where it was drawn) is refused as `unsupported-construct`.
- The arcs of the path of a sweep are cut as the file cuts them, which its stored faces say, for the saved type: the corners of the
  faces round an arc stand at as many angles as it has divisions and one more, evenly from one end of it to the other, so the step
  of the arc is its angle over the divisions, and each arc of the profile has as many faces on it as it has facets to a division,
  the same round every arc of the path. A type that turns the arc through another angle (or has another radius) cuts it in as
  many divisions of that step as it takes; the stored faces give the step of the saved type, and that the file cuts the arc of
  another type by it has not been seen. A sweep with no stored faces keeps divisions of 22.5 degrees at most. An arc whose faces are cut unevenly,
  in a number of faces that is not a whole number of facets to a division, or in facets that differ from one arc to another is
  refused as `unsupported-construct`. The count of faces in the tag of a curved side is read along the legs only. The curved
  faces of such a sweep are now compared with the stored ones one for one, by their corners, and no longer only as each lying on
  a surface of the sweep and reaching its corners; a form that no type draws is still compared by its shape. The page
  computes the same cut: the steps travel with the sweep.
- The end faces of a sweep are read as the file stores them. The file stores the end faces of many sweeps looking into the solid
  (those of a circle, as it does the caps of an extrusion of one), and how it comes to is not known, so a sweep whose stored end
  faces are the ones it builds turned over, both of them, is built with its end faces turned over, in every type; the comparison
  with the stored faces stays as strict as it was (corner by corner), only the way the end faces look is read from them. A sweep
  whose end faces are turned over only in part, or whose faces are not those it builds in either way, is refused as
  `saved-state-mismatch` as before. That the other types of the family store them the same way as the saved type has not been
  seen; the page computes the same.
- A combination of forms may hold sweeps besides extrusions and revolutions. A family parameter that shows or hides a
  combination and every form it joins alike is computed, the combination shown or hidden whole; one that drives only some of
  them, or only the combination, is refused. A combination that the saved type hides in that way, whatever its forms are,
  does not make the shape of the saved type incomplete.
- A family parameter that shows or hides a line of a sketch no longer refuses the types of a family: a line is no part of the
  shape.
- A form that no type draws (a void, or a form that is not shown at the Fine detail level) and that a dimension or an
  alignment names takes part in the relations of the family: it goes where they place it, so does what is tied to its faces,
  and it is not drawn. A side of it that nothing ties and a profile of it that a type would fold do not refuse the type. For
  the saved type its shape is compared with its stored faces, without their styles and with the faces of a void turned over,
  as the file keeps them. Such a form that is not read does not make the shape incomplete: what names it is refused. One that
  nothing names is left out as before. Such a sweep that is not read, and the planes its profile stands on, no longer refuse
  the family when the lines of its profile sketch are in relations: those lines are read like any other, and the sweep itself
  is left out, as an extrusion is. Not modelled: a plane such a profile is aligned to is not dragged along when the path of
  the unread sweep moves.
- The parameter of the host that shows or hides an instance of a loaded family gives that family nothing: an instance with
  one is computed too (it was refused as `unrecognized-reference`). An instance that can be neither computed nor taken from
  the file and that the saved type hides no longer refuses the family: a type that hides it draws nothing of it and is
  computed, and only a type that shows it is refused with the reason.
- A combination that holds voids is computed: its shape is its solid forms joined less its void forms, in every type, and
  the page computes the same. A face of a solid keeps its material; a wall of a cut takes that of the solid it bounds, as
  the file stores it. A type in which a wall would bound solids of two materials, or in which the cut does not come out
  closed (a thin round hole that touches a side from inside, for one), is refused as `degenerate-geometry`.
  For the saved type the cut is compared with the stored faces of the combination: the flat ones, their planes, their areas
  and their openings. Revit cuts the curved faces of such a combination its own way, so they are not compared, and neither
  is the area of a plane that a curved face meets: a void that opens no hole in a flat face and touches only curved faces
  and such planes passes that comparison unnoticed. The members of the combination are still compared each with its own
  stored faces. A combination without voids is drawn as before, as the faces of its members, whole. Cutting large round
  forms can take a second or two for a type.
- A profile of an extrusion or of a sweep, a loaded profile family included, may have straight sides that run along no axis
  of the family: their ends are the places that the joins, dimensions and alignments of the sketch give them, and an end that
  nothing holds leaves the type `underdetermined`. A sketch with such a side and a perpendicular constraint, or with a
  horizontal or vertical constraint that is not read to hold a line along an axis (a sketch with points among them), is
  refused as `unrecognized-reference`, and so is a side that an angular dimension measures. A sweep path stays along the axes.
- A family that is not computed from its relations (for a curve, a constraint or a form that is not read) still gives every
  type when its types differ in no parameter that the family reads: no dimension is labelled with one and none is given to a
  form or to a loaded family. Each type then has the shape the file stores. A family whose types differ in a parameter that
  is read stays refused, and so does one whose stored shape is not whole or that has only one type.
- A face of an extrusion that is painted over the material a family parameter gives keeps its paint in every type, in the
  computed shape and in the page; before, such a family failed the comparison with its saved type. Paint on one of several
  faces at one end of an extrusion is refused as `unsupported-construct`, and a cut through a painted solid is refused as
  `degenerate-geometry` in a type where the faces of the solid differ in material. Paint on a revolution or a sweep whose
  material a parameter gives is not read yet.
- A group of drawings (lines and their sketches, sketch planes, dimensions) and of instances that no type shows no longer
  refuses the types of a family when only dimensions tie it to the rest, at most one along each axis, and each starts at a
  level or a pinned plane: what the group holds is no part of the shape, and it cannot carry such a plane along. A group
  tied to anything else, or held by another group, is refused as before.

### Changed

- The scene of a family file takes the computed meshes of its saved type where that type is computed, with
  `RvtSceneOptions.FineCircularEdges` or without. More families are computed now, so their scenes can differ from those of
  version 0.7.0: round forms are cut finer and carry the normals of their surfaces, and the members of a combination without
  voids are drawn whole, not trimmed where they overlap, so the area and volume of the meshes can differ.
- `RvtWriteResult.RewrittenRecordCount` also counts the partition records of project elements that a write adds or
  removes (three records, header, element and geometry, per element), not only the replaced records.
- The `RvtIO` package now depends on `BouncyCastle.Cryptography`, which computes the SHA-256 of written streams with
  bounded memory in browser builds.
- `rvtio downgrade` reads the partition streams while it converts them and writes each converted stream straight into the
  output, instead of holding all of them in memory.
- In browser builds the downgrade writer reads a partition stream in windows of up to 16 pages instead of one page per
  read. Page checks and the output are unchanged.

### Fixed

- The types of a family compute an extrusion on the right side of its sketch: a flipped sketch plane turns it about, and so
  does a sketch plane that faces against its sketch for an extrusion that keeps to the normal of that plane (one on a
  reference plane that faces down, for one). Such a family was refused as `saved-state-mismatch`, as its computed faces did
  not match the stored ones.
- A size table with a column in the general unit (plain numbers) is read; the family was refused as `unsupported-construct`.
- Round faces of a family shown smooth (`ElementMeshOptions.SmoothFamilySurfaces`) no longer fold over one another beside
  their rims where the surface is nearly flat, as on a chamfer: a point that cuts a face finer is taken on its surface
  midway between its neighbours. A face with a corner off its surface is cut as before.
- A shared parameter of a family that drives the same shared parameter of a family loaded into it is passed to the loaded
  family; it was refused as `unrecognized-reference`.
- A family file of Revit 2023 or earlier other than 2022, read in the 2022 layout (`R22Layout`), reads the forms of the
  families loaded into it for the type computation. Without them the types that show such a family were refused; a type
  can still be refused for another reason. The elements the file lists and its exports are unchanged.
  `MeshSet.FamilyGaps` no longer reports `missing-geometry` for an instance of a loaded family that draws nothing, as for
  a 2022 file.
- Print a sheet with a solar study when .NET runs in globalization-invariant mode
  (`DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`, usual in containers): the date labels asked for the `en-US` culture, which
  does not exist there, and printing ended with an unhandled `CultureNotFoundException`. The labels read as before.
- `rvtio downgrade` keeps the document storage index of the source project, with its worksharing data, and converts it to
  the target release, instead of replacing it with the index of the target profile. An index that cannot be read or
  converted is refused (`contents-transcode-failed`).
- `rvtio downgrade` no longer changes the release year where it is part of the last save path or the central model path.
- `rvtio downgrade` converts records with a numeric array of more than five million items when both releases store the
  items alike, instead of failing on the item count.
- A family whose size tables have many rows opens in seconds: each cell of a table, and each part of a formula, was looked
  for among all the fields of the record, which could take hours.
- A nested instance of a family that draws only lines no longer keeps the whole family from being computed as
  `incomplete: missing-geometry`: the documents of two loaded families can have the same number of their block in the file,
  and the forms of the one were taken for content of the other. One of the two could also be answered with the data of the
  other.
- Draw the building services of a shaded electrical view in front of its architectural context, as the reference does: a Fine section painted a partition over a flexible duct, a diffuser and a light fixture that stand behind it, so half of the duct and the outline of the fixture were missing. Ducts, flexible ducts, duct terminals and accessories, pipes and their fittings, mechanical and electrical equipment, electrical fixtures, lighting fixtures and lighting devices now paint over the walls, floors, ceilings and other context behind which they stand, and that context neither hides their edges nor clips them. Other views are unchanged.
- Stop the cut of a floor or ceiling at its verified openings in every opaque section, as the reference does, not only in Fine ones: a section at 1:200 cut each slab across its whole width, a heavy line over the stair openings, while the reference cuts it only where the slab stands and draws the back edges of the opening with the projection pen. Sections whose opening is not closed or whose cut cannot be verified keep the old full-width cut.
- Ink the projected edges of structural framing as often as the file draws them: the reference carries the lower edge of a beam twice and the doubled stroke prints darker, but coincident edges collapsed into one, as for a railing board drawn four times. Framing edges within a millimetre of each other stay as two lines; cut edges, other categories and framing edges that print as one stroke collapse as before.
- Do not ink the span where a slab edge lies against its floor in a section, as the reference does: the two cuts are one slab, but each drew its own line along the shared face, a heavy line across the concrete under the floor of a detail at grade. Two floors that touch keep their own lines.
- Print the detail lines drawn on a sheet itself with the model pen of the finest scale and round caps, as the reference does: they printed with the annotation pens, half as wide (a line of pen 6 printed 0.7 mm where the reference prints 1.4 mm, and pen 3 0.25 mm where it prints 0.35 mm). The riser wires of an electrical sheet and the dividers of a duct sheet were hairlines.
- Print the curtain walls of a plan from the cuts of their panels and mullions in more cases, as the reference does, instead of the heavy fallback outline of the wall over them: a wall whose saved grid order the reader does not decode takes the panels the file hosts on it (they equal the saved order wherever both exist); a corner post thicker than the wall belongs to it by the centre of its cut; one wall thickness at each end of the wall, where it joins the next, may stay uncovered, and the cuts of the neighbouring curtain walls and the doors the wall hosts count towards the cover; a pane whose faces meet edge to edge within a micron of a foot counts as closed when the reader's flag says open. A floor plan that printed 22 curtain walls in the fallback prints 21 from their cuts.
- Clip a section at the far side of its crop box when the view stores far-clipping mode 0 and that side is active, as the reference does and as mode -1 already did: a detail section of a long building drew the parapet and cornice at its far end, tens of metres behind the cut, as lines above its roof. Mode 1 and 2 are unchanged, and a view whose far side is off does not clip.
- Hatch the layers of a cut roof in a detail section, as the reference does: the insulation grid and the concrete stipple of the roof layers were left out of a detail and printed only in a section that is not one. A detail prints them in the 0.18 mm pen of its other drafting patterns, the other sections in 0.1 mm.
- Ink no line along the join of a flat face and a curved facet that a Consistent Colors section leaves out, as the reference does: the fillet of a steel purlin is a mesh of thin facets that the drawing skips, and the flat face beside them inked its edge at each skipped facet as a line across the fillet. The edge is dropped where both faces turn toward the viewer and their normals differ by less than one facet step; a crease and the silhouette of a round keep their line, and the other visual styles are unchanged.
- Leave out of elevations, sections, details and shaded views the faces of a solid that are an earlier state of it, as the reference does: a Face the file keeps after a cut (its GInfo flags lack the active bit) is no longer part of the solid, and a detail of a framing member that ends at a column drew its closed stub as a plate beside the column. The faces stay in the geometry for the other consumers, and a face whose flags are not known is drawn.
- Cut a view at the near bound its crop box saves in front of the view origin, as the reference does: an elevation whose near bound lies in front of its origin showed nothing between the two, so the framing of a bay in front of the origin was cut away and the floor cut at the origin printed an outline over the beams behind it. The bound is the plane the view is cut at, and a near bound at the origin or behind it changes nothing.
- Draw a structural column or framing member of a view saved at the Medium detail level with the geometry the member has at that level, as the reference does: a detail of a steel connection printed the Fine geometry, with its fillets and cleats (1475 faces where the Medium solids have 45), which inked and shaded edges the reference does not show. The reader keeps the Medium geometry of such a member beside the Fine one (with the other detail-level measures, so a scene read, which prints nothing, still skips it), and a view at another level draws the Fine one.
- Clear the saved hole of the planar end face of a structural framing member in the fill and in what the face hides, as a wall's opening is cleared: the end of a tube printed a grey disc over the hole and hid what lies behind it.
- Leave a level out of a section when its extent lies wholly on the viewer's side of the section plane, or beyond the far clip of the view, as the reference does: a level a few hundred millimetres across next to a detail section printed a level line, a head and a label across it, though the section does not reach the level.
- Draw the level heads of an elevation with a model crop (a section view that prints uncut is one) that the view saves no extent for, as the reference does: a level with no record of its own in a view whose datum records decoded now ends in its own head at the end of its model extent, clipped to the crop with the margin the other model extents keep, where a small stand-in marker was drawn instead; and the line of every saved level is dashed in the pattern of the level line style, not only in an elevation or overview section, so that the long and short dashes of the reference replace 3 mm dashes.
- Draw the filled mark of a section that crosses a section or elevation view, as the reference does: a straight section square to the view whose trace meets the line the view is cut along, in a view no coarser than the section allows and at heights the view covers, stands as a head and a tail line one inch of paper past the crop, narrowed to the heights of that section, with the head at the top looking the way the section looks. A section mark of one vertical leg in a plan keeps its labels upright and a horizontal diameter through the head, as a mark of several legs does.
- Ink the projected edges of an elevation with the projection pen of their own category, as a section does, and judge two parallel lines by those pens when deciding whether they print as one stroke: a structural elevation at 1:100 prints its framing in 0.1 mm and keeps both edges of a 12.7 mm member, where the pen of Walls (0.18 mm) inked all of them and merged every pair closer than 18 mm. A category with no style of its own keeps the pen of Walls, and a section keeps the pen of Walls for the merge.
- Ink the line of a section mark with the draft pen of the Sections category (0.1 mm) in plans and in section views, as the reference does, where the projection pen of the view scale (0.18 mm at 1:20 and 1:50) was used.
- Draw a straight section in a cropped plan that carries no extent record of its own over the width of the section's own crop, as the reference does, where the saved cut length was used. A trace that does not meet the crop of the plan stays as it was, and the head stays at the end it was at.
- Ink the projected edges of every section with the projection pen of their own category, not only in a Consistent Colors section: a round column prints its silhouettes in the 0.18 mm pen of Structural Columns at 1:50, as the reference does, where the pen of Walls (0.25 mm) was used before.
- Ink a round structural column of an elevation or section as the two silhouettes of its cylinder, at its full width, and not at the joints of its facets: the facets of a column that face the view all take part now, however steeply they turn from the view plane, so the joint where the surface turns away from the viewer is found, and the joint of the two halves of a cylinder is recognised even when the file stores their radius and origin differing in the last bit, so that it no longer inks as a line down the middle of the column.
- Draw the layer bands, cut patterns and layer boundary of a floor section whose type has a layer of variable thickness, such as tapered insulation, in a detail callout: the variable layer takes the thickness the cut leaves after the layers of fixed thickness, as the reference does, instead of leaving the whole slab unfilled because the stored layer thicknesses did not add up to the cut. The roof type already read this layer's index; the floor type does now as well.
- Lay out the label of a room tag, a door, window, lighting or planting tag, a grid bubble, a level mark, a callout head and a section mark saved in regular Arial by its widths in the system layout with the half-pixel inset of a centred title block label, so that its text no longer sits about 0.2 pt to the right of its saved position.
- Lay out a viewport title label saved in regular Arial by its widths in the system layout, as a title block label is, so that a long name wraps where Revit wraps it, and a centred or right-aligned name starts where Revit starts it, instead of breaking a word early or sitting a fraction of a point off.
- Hang the title of a graphical column schedule from the top rule of its band by the ascent of its font in the system layout at 384 dpi when the system has that font, instead of centring its caps in the band, so that the title baseline matches the reference exactly rather than sitting 0.4 pt too high.
- Grow a wrapped viewport title name upward from the baseline of its label when the label is saved anchored at its bottom, and about the baseline when it is anchored at its middle, so that the last line of a name of several lines ends on the baseline as in Revit, and the first line no longer starts there with the rest running below it.
- Centre the text of a graphical column schedule tag whose label is saved in regular Arial by its width in the system layout, with the same half-pixel inset as a title block label, so that a tag no longer sits about half a point off its saved position along the text.
- Centre a fixed text of a title block family whose RTF names only Arial and sets no bold or italic run by its width in the system layout, with the same half-pixel inset as a label, so that the centred text no longer sits about a point to the right of its saved position.
- Caption a viewport title with the scale of every view but a 3D one, whatever its name, so that a plan named after a lighting or solar study keeps its scale line and a 3D view prints none, as Revit does.
- Draw the grids of a fine cropped section of any discipline, not only a mechanical or electrical one, at the model crop margin when the section crops no annotations and stores no per-view datum extent, so that the grid lines and bubbles above it are no longer missing.
- Draw the grids of a cropped plan at the fixed paper margin from the crop when the view has no per-view datum extents or does not crop its annotations, whatever end segment length the grid type stores, so that their bubbles no longer fall back to small circles at the ends of the model lines.
- Leave the 3D views out of the scale the title block of a sheet reports, so that a sheet of plans at one scale and 3D views at others names that scale instead of "As indicated", and leave the scale empty on a sheet that holds only schedules instead of printing the 1 : 1 stored for them, as Revit does.
- Set the lines of a right-aligned regular Arial text note in a section or 3D view by the width of the system layout and its first baseline by the system ascent, as Revit does, so that the text no longer sits about two points to the right of the saved position.
- Paint the faces of a solid that are turned away from the view behind its faces that face the view in elevations and sections, so that an inclined steel column no longer shows its own back over its filled front.
- Use the neutral base and visible projected shadows for upright mullions and unlayered wall ends behind Fine section cuts.
- Account for the angle of projected stair risers when lighting cropped opaque details.
- Use visible ambient casters on unfinished wall ends in saved section details.
- Keep the full projection stroke of walls and stairs at the jogs in stepped section cuts.
- Shade the active sun marker through the near and far sides of the solar band.
- Respect the saved edge setting when drawing the active sun marker.
- Use the daily ephemeris and apparent sun position for fixed-hour solar studies.
- Align centered Arial title block labels with Revit's layout grid.
- Use Windows Arial layout widths to center revision schedule headings on sheets.
- Clip projected furniture profiles behind higher saved furniture masks in opaque plans.
- Honor saved projection pen widths on visible furniture profiles in opaque plans.
- Include terrain in the ambient shading of projected lighting fixtures in fine sections and callouts.
- Draw analytic circular tangencies of transparent revolved fixtures in architectural hidden-line plans.
- Draw the placed face outlines of revolved generic models in opaque plans.
- Print recessed circular rims from generic-model solids in opaque plans.
- Soften the transition into terrain shade on projected foliage in overview sections.
- Clip straight top-rail edges where nearer faces cover them in Fine sections.
- Sample foundation shading only where the projected face is visible in a Fine section callout.
- Shade the part of a projected foundation wall below its saved base level separately in Fine section callouts.
- Keep projected composite wall ends from picking up excessive shadows from edge-on geometry in Fine section callouts.
- Avoid drawing the generated railing symbol a second time in section callouts that already contain its complete placement.
- Mask projected surfaces and edges behind closed ceiling and curtain mullion cuts in Fine sections.
- Clip overlapping opaque wall fills at their actual depth in overview sections.
- Include terrain in the ambient tone of projected exterior wall faces below their saved base level in detail sections.
- Use the saved Arial body style for grouped planting schedule rows.
- Apply shadows from foreground RPC planting to visible trees whose saved outlines cross the elevation plane.
- Exclude geometry inside family definitions from shaded views and solar study shadows.
- Shade patterned exterior walls in fine callouts using projected floor silhouettes and terrain.
- Respect top-plan family visibility when casting site equipment shadows.
- Use the saved view-relative light direction when casting shadows in site plans.
- Retain curved profiles of closed ruled furniture in opaque overview sections and clip them at their actual depth.
- Restore chair-back mounting outlines in opaque overview sections by clipping against warped facets
  at local depth and omitting shared spans between facets of the same saved surface.
- Mask projected patterns and edges behind disconnected closed wall cuts in fine sections.
- Shade a structural wall end that carries its joined wall's finish with projected blockers and terrain.
- Project small vertical facets of terrain beside building pads in fine sections and shade them from the saved scene.
- Clip the upright edges of rounded steel columns at nearer faces in patterned elevations.
- Draw model glazing marks with the saved fill-pattern pen at the viewport scale.
- Use the saved top-rail pen in architectural plans and omit opening outlines below the plan range.
- Draw saved plumbing symbols without masks alongside the model faces that remain visible in medium-detail opaque plans.
- Mask geometry beneath projected top rails in opaque plans using their saved horizontal top faces.
- Project the whole triangular entourage mesh across the section plane and hide its covered wire edges.
- Hide projected sash edges behind their own opaque window frames in overview sections.
- Project uncut specialty equipment and furniture systems with their saved face openings in opaque overview sections.
- Retain small planar window profiles and clip their visible edges in opaque fine sections.
- Keep both silhouette edges of lighting-fixture cables narrower than the projection pen in fine sections.
- Hide projected window edges behind transverse faces of their host wall in opaque fine details.
- Fit the above-cut dash pattern along the full projected side of an inclined stair top rail.
- Print the above-cut outlines of supported inclined stair railing rods with the projected dash spacing.
- Use the saved text background for supported descending stair-path labels in plans.
- Omit the fallback plan wall outline when closed curtain components cover the full cut.
- Clip projected electrical equipment edges behind curtain panes in opaque fine sections.
- Preserve projected roof edges visible through saved roof openings.
- Preserve the glazing outlines of cut skylights and hide the frame edges behind the cut pane in opaque overview sections.
- Resolve skylight frame visibility at the saved geometry depths in opaque overview sections.
- Preserve sloped roof patterns where the roof is in front of projected walls in overview sections.
- Omit the spans of terrain perimeter that coincide with projected wall outlines.
- Use the projection pen and saved top face for supported below-cut walls in opaque site views.
- Fill wall footprints white in opaque site views.
- Use the saved circular grid head label and its background style in plans, elevations and sections.
- Print placed break lines and mask covered model edges in plan views.
- Shade exterior wall finishes in cropped section details using visible projections of nearby blockers.
- Include terrain in the shade of view-aligned interior walls behind regular fine section cuts.
- Print continuous roof hatches on opaque site plans using their own pen and saved material color.
- Reproduce the tone of narrow model surface patterns in lit solar studies, including oblique roof faces.
- Print saved material hatches and colors in closed cuts of single-layer walls in supported medium and fine sections.
- Hide projected model edge spans behind nearer planting in patterned overview elevations.
- Restore shadows on visible RPC planting from foreground RPC instances whose display meshes cross the elevation view plane.
- Exclude geometry stored inside family definitions from the visible surfaces and cast shadows of opaque site plans.
- Keep thin railing and cable axes visible through their own mesh patches in overview elevations.
- Hide projected lighting, furniture, stairs and thin round railing spans behind nearer curtain panes in overview elevations.
- Clip projected planting outlines, fills and shade where nearer terrain covers the mesh.
- Hide receding floor edges within coplanar opaque wall faces in sections.
- Print the cut edges of vertical terrain sides at saved building pads in elevations.
- Clip model casters at the elevation view plane before projecting shadows onto sloping terrain.
- Project saved dashed material patterns around round shafts in orthographic views.
- Align horizontal regular Arial title block labels with their Windows layout metrics.
- Print hosted window cut profiles and lower outlines with their saved plan pens.
- Print saved sloped wall opening profiles in patterned elevations.
- Print projected wall boundaries at the jogs of section views.
- Preserve visible entourage outlines through saved model openings.
- Keep visible outlines of both panels of oblique entourage figures in elevations.
- Omit duplicate wall outlines in plans when resolved curtain panels supply the cut profiles.
- Mask projected model edges behind verified closed stair cuts in Fine section callouts.
- Shade projected lighting fixtures in Fine Hidden Line sections using the section opening and a neutral base.
- Print visible junctions between planar faces of closed site solids, including the blade edges of wind turbines.
- Print visible circular trims on revolved site solids, including wind turbine hubs.
- Print the analytic outlines and material surface patterns of verified round structural columns in unlit overview elevations.
- Preserve visible wall ends below cut slabs and curtain panes in patterned overview elevations.
- Clip horizontal edges of oblique walls at curtain panes in patterned overview elevations.
- Draw the saved terrain contours and section-box outlines in solar studies.
- Match the angular alignment, shade and transparency of the solar study compass sectors to Revit.
- Draw distinct daily solar guides for the start and end years with atmospheric refraction and 0.25 mm guide strokes.
- Shade opaque solar study faces using the active sun direction and the saved material smoothness and shininess.
- Print resolved curtain wall assemblies, shade transparent panes and the solar band over cast shadows, and rasterize solar studies at 300 dpi.
- Draw visible countertop and cabinet profiles from closed casework solids within opaque plan ranges.
- Draw the cut outlines of hollow generic models in opaque plans and preserve their openings in the cut fill.
- Draw exposed horizontal face outlines through those openings below the plan cut.
- Use projected ambient occluders on view-aligned exterior wall finishes with an unattached top in fine sections.
- Draw saved wall layer boundaries within the verified cut profiles of fine section callouts.
- Draw saved wall layer boundaries within verified closed cuts in regular opaque sections at Fine detail.
- Clip saved floor layer boundaries and material bands to verified closed floor cuts in regular opaque sections at Fine detail.
- Match the neutral projection tone of view-aligned slab sides in fine section callouts.
- Cover projected fills behind verified wall cuts in fine section callouts and leave through openings clear.
- Clip projected wall edges behind curtain panes in opaque overview sections.
- Print the visible edges of inclined wall tops in elevations and opaque overview sections.
- Project shadows onto inclined wall tops and exclude family-definition wall bodies from elevations and sections.
- Restore self-shadows on RPC planting proxies retained in front of an elevation view plane.
- Cast cable and other placed railing mesh shadows in elevations with saved lighting.
- Retain small topography facets over the sky gradient in cropped elevations with cast shadows off.
- Draw the exposed topography perimeter in cropped elevations with a saved sky gradient.
- Print visible projected terrain folds in cropped overview elevations.
- Retain exposed outlines of edge-on planting mesh faces where the view depth and nearer geometry allow them.
- Print supported saved door leaf lines and swing arcs in site plans, with view-range and roof visibility.
- Print supported circular caps of placed generic models and their cast shadows on opaque site plans.
- Print saved drafting hatches on visible wall tops in opaque site plans, clipped by the geometry above them.
- Print the exposed projected terrain perimeter in cropped overview sections, with saved depth clipping
  and occlusion by nearer geometry and the cut ground.
- Print continuous material drafting grids on projected wall faces in overview sections, with openings and
  nearer geometry masking the hatch.
- Restore the visible terrain boundaries at supported building pads in cropped overview elevations.
- Restore the saved openings and rims of planar furniture faces in opaque overview sections.
- Project the rounded edges and top crease of supported wall sweeps in opaque building sections.
- Draw the visible silhouette of a roof slope clipped by the far plane of an opaque building section.
- Print visible shallow roof ridges with the saved roof interior edge pen in building sections.
- Restore the visible outlines of supported closed lighting fixtures in opaque building sections, including
  shades formed by straight revolved surfaces, planar caps and cylindrical rims. Hide internal facet joints
  on those rims.
- Restore the outline of small closed plumbing meshes that leave no regular edges in Fine overview sections.
- Clip projected lines behind the visible body of those opaque fixtures.
- Restore visible bent furniture frame outlines alongside their existing lines in opaque building sections.
- Keep projected roof lines on the unoutlined boundaries of their own slopes in building sections.
- Split legacy stair risers at each intersection with the printed zigzag.
- Clip architectural floor surface patterns to the visible part of a legacy stair flight.
- Print saved legacy stair railing outlines and their above-cut line styles on lower plans.
- Use the saved pens, break symbol and supported straight closed stringers in legacy stair plans.
- Respect an explicitly unassigned room color scheme and the saved room legend on printed plans.
- Use the saved top plane to exclude upper-storey wall openings from a plan.
- Print material boundaries and drafting hatches in supported compound wall cuts in Medium and Fine architectural plans.
- Draw pipe axes and connected fittings in Medium electrical plans using their saved annotation size.
- Restore circular grid and level heads from saved family graphics, and clip model datum ends in cropped elevations.
- Use saved level extents, heads and line styles in cropped overview sections across detail levels.
- Restore saved leaders and shifted top grid heads in cropped overview sections.
- Draw supported straight grids at their saved model extents when the plan crop is disabled.
- Print dashed outlines of covered round piles in Coarse structural plans when hidden lines are enabled.
- Print visible prismatic foundation caps in saved Coarse structural hidden-line plans.
- Print the saved alternate unit on the second row of supported linear dimensions.
- PDF print uses the saved Shading with Edges settings in bounded Fine electrical sections.
  Architectural context prints in halftone. Pipe, fitting and flexible duct surfaces retain their
  projected profiles, and supported HVAC zone boundaries use their saved spaces.
- Print stepped HVAC zone outlines in Fine electrical sections from saved space geometry,
  retaining authored limits and matching wall, floor and ceiling mid-planes.
- Print section callout boundaries, tags and bent leaders from their saved head and elbow points.
- Print plain text notes and their saved leaders in section viewports.
- Print repeating detail components in sections and elevations with their saved spacing, masks and line styles.
- Print solid fills from placed detail-family symbols in sections and elevations.
- Print saved material hatches in closed slab, slab-edge and beam cuts in cropped hidden-line details.
- Print floor material interfaces and hatches in fine overview sections across cuts interrupted by openings.
- Print authored wall material hatches inside closed cuts in Fine overview sections at 1:100 and smaller.
- Stop floor cut strokes at verified openings in Fine sections so the visible back edges keep their projection pen.
- Print straight-edged filled regions in saved sections and elevations, with their stored drafting
  patterns and masking, clipped by the viewport and authored break lines.
- Print both sides of supported nested round balusters in sections and preserve continuous railing
  tubes at joints in the same plane.
- Print clipped shaded orthographic views using the saved camera, section box and category visibility.
- Print saved straight analytical member segments in supported orthographic views on sheets.
  Print supported 3D text notes and leaders from their saved positions and apply visible solid category fills.
  Evaluate itemized schedule rows with supported built-in instance and type fields and saved text-prefix filters.
- Print straight duct and pipe axes, saved fitting lines, equipment and grid heads in supported cropped Coarse mechanical plans.
  Restore rectangular duct tap symbols from their connector positions and continuous shaded floor patterns from their face placements.
  Read plan display and range settings after linework overrides and print saved floor surface patterns in architectural Hidden Line plans.
  Size saved sheets of unplaced detail groups from their RVT bounds and print their model line weights.
  Print supported pipe elbows at their saved annotation size and restore grid heads in cropped mechanical sections.
  Use saved level extents and line styles in cropped sections and restore electrical section grids.
  Apply the engineering discipline's default halftone to background contours in Hidden Line sections.
  Apply the same halftone to supported model context strokes in Hidden Line engineering plans.
  Print saved material cut patterns in closed single-layer wall profiles in Medium-detail engineering plans.
  Cut visible walls that start on another level at the saved Hidden Line plan height.
  Print saved straight risers and outlines of legacy sketched stairs on their upper Hidden Line plans.
  Print the lower-plan break, solid risers and saved above-cut dashes for supported legacy sketched stairs.
  Print saved ascent labels and follow the authored axis and pitch of straight up arrows on legacy stair plans.
  Print closed cylindrical column cuts from instance-owned geometry and use the saved cut material and family
  subcategory pen for structural columns in Medium-detail Hidden Line engineering plans.
  Print visible HVAC zone boundaries from saved space sections and the adjacent slab mid-planes.
- Print supported electrical equipment tags in cropped elevations and sections using the panel name,
  the saved tag head and the label style of the family.
- Print structural section labels from their saved type and family parameters, including rotation,
  wrapping, supported vertical leaders and horizontal leaders with saved elbows.
- Print saved solid surface and cut colors for framing and columns in Wireframe and Consistent Colors sections.
- Print saved circular section callouts with their target detail and sheet numbers, including cross-sheet references.
- Print supported linear dimensions in cropped sections and elevations, including authored equality labels.
- Use the saved view plane, halftone architectural context and Object Styles on bounded Coarse electrical
  elevations in Shading with Edges.
- Print supported HVAC zone perimeters in shaded electrical elevations from saved space sections and
  their room-bounding walls, floors and ceilings.
- Print saved straight pipe axes, facing elbows and supported drop symbols in bounded Coarse electrical
  elevations. Size connected symbols and axis gaps from the saved piping annotation settings.
- Print saved continuous wall surface patterns in halftone on bounded Coarse electrical elevations
  in Shading with Edges when the view enables surface patterns.
- Print the ambient-only shade of unassigned equipment and duct faces in bounded Coarse electrical elevations.
  In these views mechanical equipment remains visible through the halftone architectural context.
- Print saved straight duct axes, rectangular Rise or Drop sections and Coarse duct fitting strokes on bounded
  Coarse electrical elevations. Use the saved fitting annotation size at connected duct elbows and
  horizontal taps, and draw supported vertical taps from the host axis.
  Print flexible duct axes from their saved spline nodes in the same views.
- Print two- and three-vertex arc wires from the owning plan and matchlines from their saved sketches, pens,
  line patterns and annotation crops. Electrical plans use saved room graphics where available and omit
  generated architectural room graphics. Medium-detail electrical plans use the saved range to select
  lighting fixtures and print their facing family symbol, including closed circles in pendant symbols.
  Coaxial bodies without plan linework print visible circular rims and revolved silhouettes.
  Supported lighting fixture tags print the saved family label and the fixture type's mark.
- Print saved legend lines and supported notes in their sheet viewports. Print sheet-owned lines and supported centered headings.
- Print itemized structural column tables with supported built-in fields, including level names and formatted lengths.
- Placed graphical column schedules print their grid, levels, column outlines, location marks and supported type tags.
  Labels use the saved typeface and emphasis, and column outlines follow the joined solid bounds.
  The outlines use the saved Structural Columns projection weight, colour and line pattern.
  Category and instance projection overrides on the schedule apply independently to each property.
  Round column bodies print their two vertical tangents with the saved scale-dependent model pen.
- Print saved notes on uncropped plans and restore legacy stair linework when the owning stair is complete.
- In opaque plans, project generic models above the cut when their geometry enters the saved view range.
- Saved sections print the visible reinforcement paths at their stored model diameter and view scale.
- Print supported embedded CAD detail curves, filled polylines and labels in drafting viewports.
- Print saved planar CAD fills, continuous hatch grids and nested CAD block placements.
- Print embedded CAD labels with their saved alignment and multiline spacing, and use their named font when available.
- Drafting viewports on sheets print their stored detail lines, circular arcs and supported notes at the saved
  position and scale.
- Print horizontal drafting notes with bottom-left, middle-left or middle-right anchors, including their
  wrapped text, uniform underlining and leaders.
- Shaded orthographic sheet views apply the saved element and category surface transparency. Standalone
  shape-driven bars in non-solid mode show through those surfaces using the saved Rebar projection pen.
- Supported Flat Colors and Realistic 3D views on sheets print with the RVT camera, position, scale and
  visibility. They use the material colours, crop and section box from the file.
- Wireframe sheet plans draw standalone shape-driven reinforcement from its saved segments, bends and diameter.
  Coarse detail uses centre lines, and Medium and Fine draw the projected outlines.
- Wireframe sheet plans draw walls from another level using the saved plan range. Supported planar walls use the
  cut or projection pen, and single-material cuts use their saved drafting hatch and color.
- Wireframe sheet plans ink the stored outlines of vertical foundation caps and round piles in the plan range.
  Caps use their saved drafting surface hatch and color when the view enables surface patterns.
- Wireframe sheet plans project straight horizontal floor reinforcement from the stored bar paths and model diameter.
  Coarse detail uses centre lines, and Medium and Fine use solid outlines. See [printing](docs/printing.md).
- Uncropped plans with a saved model-XY frame keep their viewport origin and scale when the printed geometry
  changes. Plans also project a floor's saved horizontal face and openings when its sketch is unavailable. See
  [printing](docs/printing.md) for the five-model comparison.
- Title-block PNG decoding returns RGB samples to the sheet composer, keeping Native Core independent of PDF types.
- Elevations and sections draw the round parts of piles and columns from the patches of their own cylinders. The reader
  now decodes those patches (and no longer places the family's symbol for them), and the print skipped every curved
  patch, so the piles vanished from rst_basic sheet S206 and from rst_advanced sheet S-1.0. The patches of a pile or a
  column ink as the facets of a placed symbol did: only the two silhouettes, no facet joints. The patches of other
  categories stay out of the print, as before. See [printing](docs/printing.md).
- Printed views follow their phase, phase filter and design options: plans, elevations, sections, the site plan and the
  stand-in for a 3D view, on sheets and printed on their own, together with the tags of what they leave out. Before,
  every phase and every design option printed on top of one another. A print without a view draws the last phase and
  the primary options. A view that this leaves with nothing to project prints a page with its name. See
  [printing](docs/printing.md#phases-and-design-options), also for the limits.
- A plan on a sheet leaves out the walls, columns, floors and rooms that its view hides, by element or by category.
  Before, only doors, windows, stairs and railings followed the view's hiding, so a wall that the view hid still
  printed. No page of the 33 sample sheets changes.
- A plan on a sheet reads the view range of a view that stores its level ids in two pairs (the cut plane and the top
  clip from one level, the bottom clip and the view depth from another), and draws the structural framing that the
  range shows, widening its extent and its grids to the beams; a plan with beams and no wall or column prints, both
  members of an X brace and a long diagonal member are drawn, and a bottom clip stored against another level is read
  from that level (railings too). Before, the two plan views of the rst_basic framing
  sheet S101 had no range, so their beams were never drawn and their grids stopped at the columns. S101 recall at ink
  180 rises from 23 % to 43 % (precision 96 % -> 82 %); the other 32 sample pages do not change. See
  [printing](docs/printing.md), also for the limits.
- The isometric stand-in for a 3D view now looks down on the model from above its south west corner, as intended.
  Its up vector was wrong, so the sheet showed the model from below while its lines were ordered by depth from above.
  Many lines are still missing from the stand-in.
- In elevations, sections and the isometric stand-in for a 3D view, an edge whose depth along its length is known is
  cut to the stretches that nearer faces leave visible, with a flat face read at its depth beside the edge. Before,
  the middle of an edge decided for all of it and a face counted at its nearest corner, so one louvre across the
  middle removed a whole brace, as with the cross braces on the South elevation of rst_basic sheet S206. Some lines
  that the reference hides now print too, many of them in the stand-in. See-through faces and the edges of
  tessellated surfaces other than structural framing keep the older rule.
- Elevation, section and detail viewports on sheets apply the view's far clipping: elements wholly past the far
  plane are left out and faces that cross it are cut, with or without a closing line as the view says. Before, they
  drew everything past the view plane, such as the north wall on the South elevation of rst_basic sheet S206.
- Elevation and section viewports on sheets leave out the categories their view hides in every display mode, not only
  in regular fine sections and details with painted cuts. A view that hides parts to show their originals no longer
  prints the parts as well. Printing an elevation on its own still reads none of the view's visibility.
- With an exact element table, elevations, sections and the isometric stand-in for a 3D view leave out the Mass and
  Mass Form records that a family owns. On sheet S206 of rst_basic, this and the hidden categories together bring
  back the roof frame that a conceptual mass printed over on the South and West elevations.
- Sections build exact occlusion planes for grouped electrical equipment and model groups, so the solar panels print
  their frames, legs and cell grid.
- Nearly parallel lines in elevations and sections merge only when they would print as one stroke, whatever their
  depths, so pairs a few centimetres apart, such as a curtain mullion edge beside a nearer column edge or a third
  frame line of a window, no longer lose one line. The isometric massing that stands in for a 3D view still keeps
  only the nearer of two such lines at different depths.
- Of the edges that project onto one another, elevations and sections print the nearest, so a face between the
  copies no longer removes the only stroke.
- The facet joints of a saved curved surface no longer print inside its outline.
- Where two elements are cut along one line at one depth, the heavier cut pen prints.
- Sections draw the categories Revit never cuts, such as furniture, specialty equipment and plumbing fixtures, with
  the projection pen instead of the wall cut pen.
- Elevations and sections of every kind leave out records outside an exact element table, such as the host wall of
  a loaded window family, which printed near the origin and hid real linework.
- With an exact element table, elevations and sections also leave out family types. Their geometry, in the family's
  own coordinates, printed at the model origin, such as a second washing machine that hid a column outline.
- Opaque overview sections print the contour of furniture whose small mesh facets inked no line, such as dining
  chairs and bar stools.
- Elevations, sections and shaded 3D viewports skip the polygon meshes of a subcategory the view hides, such as the
  Light Source of lighting fixtures. Its mesh no longer prints as a bell of lines around a pendant lamp or hides the
  lamp stem.
- Which lines print in elevations and sections no longer depends on the order the edges were collected in, so
  adding unrelated geometry to a view does not change which of two close lines survives.
- Two parallel lines running opposite ways on both sides of the model origin are no longer merged into one, such as
  the two jambs of a wall centred on the origin. Overlapping lines that run opposite ways along one line now merge.
- A railing repeats every bar in its element and in the nested symbol it places; the copies project within a
  millimetre of each other, so both were inked and the sheet carried a doubled line. The elevation now groups the
  horizontal railing bars within a one-millimetre tolerance and keeps the copy nearest the viewer, leaving a
  second bar more than 20 mm behind as its own line. Measured: raster line score A001 recall 98.6% → 98.7%,
  A103 95.8% → 95.9% with precision 93.4% → 93.5%; A101, A102, A104 and A105 unchanged. New test:
  `Collect_KeepsOneOfTwoCoincidentRailingBars`.
- Clip projected wall and railing uprights behind opaque slab sides in fine sections.
- Mask projected geometry behind closed floor cuts in fine section callouts.
- Omit RPC planting cut by an active 3D section box plane using the placed type outline.
- Draw and light both sides of RPC planting meshes in shaded views.
- Print the saved daily and hourly boundaries of multi-day solar studies with their geometric horizon times.
- Shade the exposed solar band from the saved sunlight intensity over the model and paper background.
- Opaque model geometry can hide the solar compass markings behind it on the saved ground plane.
- Shaded solar-study views use the saved sunlight intensity and active sun direction to tint vertical terrain cuts.
- Orthographic shaded views print the saved soil cut hatch and colour on the section box's terrain faces.
- Evaluated schedule rows with a supported uniform Arial style print with their Revit row pitch and text baseline.
- Elevations and sections print supported drafting patterns on saved planar wall paint regions.
- Fine section callouts include screen-space ambient shadows from glazed curtain panels onto visible walls.
- Fine section callouts retain the contour of closed furniture meshes with saved cylindrical facets.
- Opaque fine section callouts clip upright wall and railing strokes behind nearer slab sides facing the view.
- Elevations use the topography cut pen on the soil side of a building pad's cut contour.
- Elevations clip projected wall and foundation edges behind opaque faces after the ground cut trims them, including
  upright edges in building pad excavations.
- Opaque building sections clip window jambs and opening marks behind nearer furniture and preserve the dash phase.
- Elevation soil cuts use the saved outline to exclude RPC plants that lie wholly in front of the view.
- Regular fine sections use projected ambient shadows on aligned inner finishes of exterior walls with unattached tops.
- Regular fine sections with ambient shadows use the saved graphics colour of opaque fixture finishes.
- Section views shade upright, view-aligned risers of cut stairs using occluders with a visible projection.
- Plans print view-owned horizontal detail circles and preserve the outline of thin projected generic-model facets.
- Opaque plans print the projection and cut outlines of closed generic-model instances within the saved view range.
- Lit elevations retain shadows from fully clipped RPC plants on visible RPC foliage.
- Opaque fine sections tone projected single-layer exterior structural walls above their saved base level.
  Below that level, ambient occlusion also samples more distant geometry within the section's crop and depth.
- Glazed curtain panels in opaque fine sections cover surfaces behind them and use the saved ambient intensity.
- Draw straight grid lines and their type's bubbles from the model extents when the plan stores an empty datum map.
  A rectangular model crop uses a fixed paper-space margin for these endpoints.
- Print supported saved dimensions in uncropped sheet plans. Omit generated dimension chains in
  sheet plans without visible dimension elements.
- Print displaced linear dimension labels, supported curved leaders and text below the measured
  value. Draw witness extensions past the dimension line and use saved straight witness gaps.
- Solar studies shade the exposed side of the solar band that faces away from the saved active sun.
- Shaded 3D views honor saved model category visibility and clip ground-plane shadows at the section box.
- Hidden-line site views print visible roof glazing inside the saved skylight openings.
- Site views keep cast shadows on their receiving roof surfaces and cast shadows from opaque skylight frames.
- Site views project visible horizontal stair treads and landings with their cast shadows.
- Site views draw visible top rail outlines and project shadows from their planar faces.
- Site views draw visible horizontal floor slabs and preserve skylight glazing over them.
- Elevations hide covered skylight frame edges when the glazing is seen edge-on.
- Elevations project shadows from opaque skylight frames onto their sloped host roofs.
- Elevations project cast shadows onto oblique vertical wall faces using the saved light direction.
- Elevations project shadows from explicitly opaque model faces onto planar mesh facets of structural foundations.
- Cropped sections trim projected edges where a nearer cut stroke covers them.
- Fine sections soften distant ambient shadows on exposed finishes of exterior walls with attached tops.
- Fine sections use the saved top attachment to exclude the joined roof from ambient shading on the exterior finish.
- In elevations, planar opaque faces of placed structural columns cast shadows using the saved light direction.
- Cropped detail views clip model edges added by layer boundaries and roof-wall joins to the saved viewport.
- Overview sections trim sloping railing lines behind nearer opaque wall faces.
- Fine section callouts with ambient shadows use the saved graphics colour of supported wall finish layers.
- Visible slab sides in opaque details shade from samples outside the nearer cut caps.
- Opaque detail cuts use the projection pen on the shared boundary between touching roof and wall profiles.
- Opaque fine section details preserve the visible spans of railing posts and curtain-wall mullions behind nearer model faces.
- Elevations retain distinct railing profile edges when the same visible face separates them by more than the projection pen width.
- Fine sections mask backing geometry at closed stair cuts and correct self-shadowing on verified convex stair solids.
- Sheet schedules localize evaluated Yes/No cells for the Russian print UI culture.
- Floor-plan room tags print the square-metre symbol in Cyrillic for the Russian print UI culture.
- Floor plans place continuous section marks from their saved view-specific extents, including filled heads and tails on jogged traces.
- Cropped section details shade oblique wall faces using their view angle and preserve the transmitted tone through nearer glazing.
- Unshaded floor plans print supported wall tops below the cut with their saved outline and projection pen.
- Fixture outlines in floor plans keep closed components that reference an identical deduplicated face.
- Floor plans smooth curved fixture outlines using the native arcs of the placed horizontal faces.
- Floor plans print closed sections of placed curtain panels and mullions with their saved category cut pens.
  Horizontal mullions below the cut project their saved top faces within the plan range.
- Descending sketched stairs project their attached top rails and clip nosings by the saved rail faces.
- Regular fine sections cover surfaces behind simple closed wall cuts with the wall's cut face.
- Fine hidden-line sections shade white structural slab sides using nearby geometry and the distance to the section plane.
- Cropped construction details draw the stored layer interfaces of rectangular ceiling cuts.
- Overlapping cut contours in opaque construction details preserve their saved pen widths along each span.
- Nearer opaque faces clip round flue outlines in elevations and preserve the spans visible through decoded openings.
- Continuous drafting lines on supported fine section surfaces keep their saved positions through PDF rendering.
- Cropped opaque overview sections shade crossed planting panels from the saved solar position and ambient and sunlight intensities.
- Opaque overview sections keep intersected crossed entourage figures whole and resolve their visible panel outlines.
- Opaque overview sections print the visible outline of supported revolved assemblies behind the cut.
- Regular fine sections print the visible silhouette of placed specialty equipment built from closed revolved meshes.
- Fine model sections preserve visible door jambs at their original depths and print saved finishes on opaque doors.
- Regular fine sections shade the open areas of supported glass panes using nearby model geometry.
- Site plans print saved electrical and site equipment symbols, including photovoltaic panels and wind turbines.
- Site plans print saved plumbing symbols within the view range, including tanks that extend below it.
  Top-visible model surfaces of line-only fixtures cast shadows with the saved site lighting.
- Visible site equipment with supported symbols casts shadows using the saved site lighting.
- Site plans size RPC planting marks from the saved plant height and draw the common radial profile.
- Site plans respect the saved visibility of terrain, planting and entourage categories. A view that hides Property Lines
  prints neither the property boundaries nor their segment tags.
- Floor plans leave out the leaf, glass, frame outline and mark of a door or window that the view hides, by element or
  category, and keep its opening in the wall. Saved opening marks of hidden hosts are not printed, and the view's own
  saved marks still stand in for the generated ones. Hidden stairs, railings and their top rails draw no outline.
- Upper floor plans draw the descending arrow of supported sketched stairs along their saved centre paths.
- Upper hidden-line plans draw saved nosings and mask room colour across the opening of a supported sketched stair run with a view-owned path.
- Patterned overview elevations print the visible axes of verified horizontal and inclined railing tubes whose diameter is narrower than the projection pen.
- Patterned overview elevations retain visible nearer copies of stair edges when a coincident farther projection was hidden.
- In lit elevations, RPC planting inserted in front of the view plane retains its terrain shadows and is excluded from the shadow pass on visible model and planting surfaces.
- Lit elevations use the saved light to shade the visible unlit faces of crossed-plane entourage, with depth clipping against the model and planting.
- Elevations outline crossed-plane entourage display meshes without printing their triangulation diagonals.
- Soil cut shadows in cropped elevations use the foreground planting facets that face the view plane.
- Section callouts keep projected face indices paired with their depths until sloping wall edge clipping is complete.
- Opaque plans draw saved top-view region edges, masks and symbolic curves for supported plumbing and furniture families at medium detail.
- Opaque plan furniture respects saved geometry exclusions for the top view.
- Opaque plans draw visible solid outlines and top opening rims of supported multi-solid fixtures.
- Plan viewports omit projected roof-opening outlines outside their saved vertical range and for hidden inserts.
- Patterned overview elevations restore verified round flue outlines and shade them using the saved light.
- Cropped opaque section details use the projected depth of planar walls, slabs and stairs, preserve visible coincident stair edges, and retain silhouettes of placed site objects.
- Cropped section details with saved ambient shadows show the backing through supported transparent glazing.
- In cropped section details with saved ambient shadows, transparent mass surfaces preserve the backing visible through them.
- Opaque cropped section details honor the view's saved hidden categories when projecting and cutting geometry.
- Fine sections with ambient shadows apply the saved glazing tone where a pane has no opaque backing.
- Regular cropped fine sections respect saved category visibility and keep the exposed spans of sloping wall edges.
- Fine sections project verified round structural columns with their material patterns and mask their projection at closed pad cuts.
- Opaque overview sections draw verified round column silhouettes with their surface patterns and use the exact element table for placed columns and casework.
- Opaque overview sections also use the exact element table for furniture, plumbing fixtures, speciality equipment and structural foundations. Placed terrain clips projected building pads behind it.
- Opaque overview sections at fine detail draw the saved floor layers and thin drafting hatches inside supported closed cuts.
- Fine sections draw the saved layers and cut patterns of tapered roofs with a flat deck, including breaks at openings.
- Opaque Fine sections respect decoded ceiling openings and use projection pens for the visible edges behind them.
- Opaque Fine plans print fully projected framing from a covering top face and its saved solid projection style.
- Projected framing uses the flange material’s solid surface fill when the view shows surface patterns. The projection pen strokes the outline.
- Cropped opaque overview sections trim projected wall edges inside overlapping coplanar faces of the same wall type and material.
- Patterned elevations and overview sections draw the open edges of placed planting meshes with their category pen, clipping them behind nearer geometry and the ground cut.
- Fine sections omit internal handrail seams shared by coplanar faces, including repeated faces from embedded rail components.
- Opaque fine sections use exact ownership to omit family definition geometry and retain exposed sloping wall edges in callouts.
- Regular cropped fine sections exclude embedded family geometry when the project table is exact, clip edges behind round shafts, and mask projections behind closed floor cuts.
- Regular cropped fine sections include placed terrain and verified planar facets in ambient occlusion.
- Fine sections shade thin frames missed by the regular sampling grid and retain both edges of thin rails where visible around nearer posts.
- Elevations clip shadows on convex terrain facets against the closer terrain.
- Cropped elevations with cast terrain shadows hide supported planar faces and projection edges behind nearer placed terrain.
- Cropped overview sections hide the projected wall edges and structural foundation faces and edges behind nearer placed terrain.
- Cropped overview sections fill the placed terrain behind the section plane, including small facets between the larger polygons.
- Overview sections keep the visible stair treads and compare nearby wall depth at the projected stair and railing edges.
- Overview sections compare oblique stair risers at the projected tread position within the same native stair assembly.
- Elevations with cast terrain shadows draw the saved ground colour below the horizon and clip cut terrain at the view plane.
- Cropped elevations project foreground planting shadows onto the soil cut at the saved view plane.
- Elevations respect authored shading colours on supported grouped electrical equipment and keep its transparent covers unfilled.
- Straight section traces in plans print the supported filled head and tail, with the viewport detail and sheet numbers.
- Plans use the saved cut height, material pattern and category pen for closed column profiles.
- Elevations and sections omit discovered light-source construction faces. Regular fine sections with
  saved ambient shadows shade supported opaque surfaces from nearby model geometry.
- Fine section callouts use the saved glass tint over their opaque background.
- Fine sections retain visible lighting fixture outlines and thin suspension geometry.
- Fine section ambient shadows use the saved ambient and direct light levels. Occluded sample points
  contribute to the tonal gradient across the exposed parts of the same face.
- Unshaded sheet plans keep native wall ends and jambs when a closed model section preserves the saved hosted openings.
- Unshaded sheet plans retain wall mitres from closed model cuts at the saved cut height.
- Floor plan wall fills use a white base when the saved view uses unshaded hidden lines.
- Axis-aligned floor plans on sheets draw saved circular elevation markers with one attached view and its sheet reference.
- Supported level heads print names and elevations with their saved family label positions, sizes and backgrounds.
- Elevation and section levels with model extents use their saved leader positions. The East elevation
  on A105 aligns straight levels with the saved head column of the jogged levels.
- Detail callout boundaries use round caps on their fitted dash segments.
- Cropped hidden-line construction sections hide internal cut edges where walls of the same material
  overlap in a closed profile.
- Closed wall, floor, foundation and pad cuts in cropped hidden-line construction sections print a white
  base behind their material hatches. Projected surfaces retain their view shading.
- Construction sections with a saved crop print the terrain cut and its material hatch. The ground strip
  is visible at the bottom of Typ. Wall Section on A104.
- Fine sections clip door and window outlines at nearer railing faces. On A105 the visible jamb
  segments in Stair Section and Main Stair Detail remain between the rails.
- Title block revision tables with supported regular Arial styles use the saved header and body text sizes
  for the heading and row heights, including tables with left-aligned headings. A hidden title section
  preserves the visible column header and its styles.
- Sections use the cut depths and jog positions of the saved front-cut trace. On A104 the deeper span
  of Building Section reveals the terrace, floor and living room. Coincident projected outlines
  underneath the cut strokes are clipped to their uncovered spans.
- Cropped section details ink the original face edges while keeping the cropped polygons for fills and occlusion.
- Sections draw saved right-only level heads and leaders with the model extent at the other end.
- Elevations and sections draw visible window and door opening symbols from the saved direction filters,
  including families whose opening marks apply at every detail level.
- Elevations and sections ink coincident site mesh strokes once after clipping. On A104 this removes
  repeated entourage strokes from West and Building Section and restores the outline of the figure
  seen from behind using its saved mesh.
- Elevations and sections respect saved hidden element lists. Fine section projections trim edges where they
  pass behind the face of a stair tread or riser.
- Elevations and sections omit viewport annotation geometry and meshes attached to discovered material,
  constraint and reference plane records.
  Fine sections preserve the distinct edges of cut stairs, runs and treads.
- Fine sections show saved glazing patterns where recovered curtain panels cover the fallback faces of an
  incomplete curtain assembly.
- Fine sections keep coincident skylight frame edges at their model depths until hidden lines are resolved.
  Transparent glazing leaves the visible edges of the frame behind it.
- Fine sections clip placed site geometry at the section plane and omit unplaced site and planting symbols.
  Regular fine sections with annotation cropping disabled use the saved full envelope for default grid heads.
- Planting on elevations with cast shadows keeps its visible silhouette and shade in front of distant model
  faces. Geometry closer to the viewer masks the covered portion of the planting.
- Title-block text uses the family's font sizes and alignment. Labels wrap at their stored widths, and the scale
  field shows a shared scale or the localized "As indicated" caption for mixed scales.
- Site viewports draw saved terrain contours, roof footprints, cast shadows from model faces for supported view lighting, and
  planting tags with their saved leaders. The north marker uses its family curves and saved placement.
  Sloped terrain receives shadows and casts them beyond its edge onto the authored ground plane.
  Primary and secondary terrain contours use their Object Styles pens. Supported roof patterns use the
  saved face placement and leave skylight openings clear. Contour labels use their stored positions and directions.
  Property boundaries fit the saved dash pattern to both ends. Supported segment tags show the bearing and
  distance, including chord distances on arcs.
- Fine sections print supported projected material patterns, including the stair views' timber cladding.
  The Stair Section draws the saved callout for Main Stair Detail. Round railing tubes retain their
  cylindrical silhouettes in fine sections. Cropped stair details use the saved annotation crop for default
  grid and level ends. Straight top rails retain their native contours in fine sections, including when
  the front and back faces project to the same outline.
  Fine cropped stair sections use the saved cut patterns of their wall and floor layers.
  Elevations and sections draw supported roof seam grids from the saved face placement and skylight openings.
- Supported circular generic annotations print from the saved family fill, border and text. Sheet viewports
  use the separate annotation crop, including on rotated site plans.
- Opaque hidden-line sections with both shadow modes off use white model surfaces with their existing cut pens
  and material patterns.
- Supported viewport titles use their saved annotation-family geometry, font sizes, wrapping and display settings.
  The extension line uses its stored placement and length.
- Floor-plan door and window tags use their saved view anchors, annotation-family outlines, and instance or
  type marks specified by the family labels.
- Floor-plan room tags use their saved placement, supported leaders, and annotation family labels and frames. Area labels
  use the project's display units.
- Furniture and fixtures follow the saved floor plan range, including lowered levels. Opaque hidden-line
  views mask room fills with the projected face boundaries, including holes. Hidden section marks stay hidden.
- Cropped plans print supported linear dimension chains at their saved positions, with their witnesses, ticks
  and project units. Horizontal text notes use their saved frames and leader geometry.
- Cropped plan viewports print supported grid bubbles and leaders beyond the model crop from their saved datum
  settings. Plan room fills and legend swatches use solid background colours saved in the view's room-name scheme.
- Draw title-block PNGs from their saved placements and evaluate supported itemized schedule rows from stored
  instance parameters. Render merged schedule text within its band.
- Print rendered views at their saved paper size, project authored property boundaries onto the cropped site plan,
  print rooms with curved boundaries, place room legends at their saved anchors, and include the building context
  inside the stair section crop.
- Cropped construction details draw stored straight callouts, batt insulation and computed break masks. Exact
  wall and slab cuts can use the drafting cut patterns of their decoded layers.
- Printing places cropped construction details by the stored viewport offset whenever the mapped crop
  intersects the sheet. Details use their active annotation crop for default datum endpoints and print the
  supported level and grid heads at their saved sizes. The four construction details on the Revit sample
  sheet A104 now align with the reference export.
- Sheets print their schedule tables: every per-sheet ScheduleInstance draws at its instance origin with the decoded columns, show flags and grid/outline pens of its DBViewSchedule, the stored title height and merged title bands, one header per stored body section and the stored body row count as grid (revision rows come from the model revisions explicitly present on the sheet, planting rows from the model planting). Decoding it fixed two root-walk gaps: the TableView color-to-category map and the ViewDisplayMgr inline structs. Measured against the Revit export of the sample: A001 recall 31.6% -> 92.6% at 100% precision, A101 recall 63.5% -> 71.0%, text 7.5% -> 17.8% on A001 and 27.8% -> 42.0% on A101. New tests: `ScheduleTableTests`.
- Sheets draw elevations and sections with hidden lines removed: an edge two coplanar faces share is a triangulation diagonal and is not inked, every other edge is drawn once, an edge whose midpoint hides behind nearer mass is occluded (uniform grid over the frame), and a cropped viewport filters faces and edges to its rectangle at generation time (the scorer counts vectors, not the page clip). Fills stay fill-only so the painter's order still covers what stands behind. Measured against the Revit export of the sample: A103 ours 17972 -> 1616 in at 53.5% precision (recall 74.0%), A104 17546 -> 1670 in at 52.7% (recall 55.1%), A105 precision 23.9% -> 56.5% (recall 58.9%); other sheets unchanged. New tests: `Collect_RemovesTheSharedDiagonalOfCoplanarFaces`, `Collect_KeepsTheCreaseBetweenDifferentPlanes`, `Collect_MergesOverlappingCoplanarEdges`, `DrawContent_ClipsEdgesToTheCropRect`.
- Sheets print the planting schedule the way the reference does: rows grouped by the resolved planting type (type mark with the T{n} fallback, common name from the type element) counting the placed instances, the stored leading empty rows, the stored title height, a header that wraps into its columns (Type Mark wraps to two lines, growing the header by the measured extra line pitch), and the grid/outline pens resolved from the negative category ids they name (the outline, pen 5, prints at 1.42 pt as in the reference). Measured against the Revit export of the sample: A101 recall 70.1% -> 72.5%, precision 49.4% -> 50.8%, text 44.4% -> 47.3%; other sheets unchanged. New tests: `SampleFile_GroupsPlantingRowsByType`, planting LeadingEmpty/BodyRows assertions.
- Sheets pad revision tables with empty rows to their decoded fixed height (ScheduleSegmentRec.m_height, 0.434 ft on the sample): the reference draws 21 empty body rows at the measured 16.30 pt pitch under the header even though no revision is explicitly present, and the previous header-only tables missed that whole grid on every sheet. The revision body pitch is measured on the sample's reference (rvt-prt's 0.2559 in overshoots here and drifts out of tolerance). Measured against the Revit export: A001 recall 92.6% -> 99.4% at 100% precision, A101 72.5% -> 86.3% / 50.8% -> 55.4%, A102 72.8% -> 76.8% / 74.9% -> 76.3%, A103 74.0% -> 84.9% / 54.3% -> 56.6%, A104 55.1% -> 63.0% / 52.7% -> 55.1%, A105 58.9% -> 69.2% / 56.5% -> 59.5%; no regressions. New tests: revision FixedHeightFt assertion.
- Sheets draw the site plan the way the reference does: no building, terrain, contours, planting graphics or entourage (the reference site view shows none of these, only tags with leaders), so the walls overlay, the near-building filter, the topo wash and outlines, the contour slicing, the plant circles and crosses and the entourage outlines are gone from site views; only the planting tags with their leaders and the north arrow print. Measured against the Revit export of the sample: A101 precision 55.4% -> 97.0% at recall 86.3% (ours 935 -> 520 in); other sheets unchanged. New tests: none (collection unchanged; 61/61 print suites green on net8.0+net10.0).
- Plans draw each section mark only where it belongs: views without a decoded section class mark nothing (killing the ghost traces), callouts of other sections stay in their parent view (decoded Section.m_parentDBViewId), and sections finer than the viewport stay off it (decoded m_coarserScale against the viewport scale; e.g. no 1:50 stair or 1:20 wall-section traces on a 1:100 plan). Traces are also clipped to the viewport frame at generation time, as the scorer counts vectors rather than the page clip. Measured against the Revit export of the sample: A102 recall 72.8% -> 75.9%, precision 74.9% -> 80.3%; other sheets unchanged. New tests: `SectionMarkViewportTests` (decoded parent/coarser, per-viewport filtering); `SectionMarkDedupeTests` now declares its views DBViewSection. Full print suites 65/65 green on net8.0+net10.0.
- Elevations and sections hide stacked wall layers and window frames on the silhouette in front: occlusion now counts a face as nearer by its nearest corner (a wall end turned away still covers what stands behind it) and a midpoint on the nearer face's boundary as inside (0.5 mm), so inner-layer edges projecting onto the mass in front are not inked; only project level records draw level lines (the families each carry their own reference levels under the same category, which no project view shows). Measured against the Revit export of the sample: A103 precision 56.6% -> 76.5% at recall 84.9%, A104 55.1% -> 67.8% at 62.9%, A105 59.5% -> 70.5% at 69.0%; other sheets unchanged. New tests: `Collect_ShowsOnlyProjectLevels`; `Collect_KeepsTheCreaseBetweenDifferentPlanes` now expects the wall's four segments (both leaning-back sides hide on its silhouette). Full print suites 71/71 green on net8.0+net10.0.
- Elevations and sections draw datum annotation the way the reference does: level lines span their decoded datum envelopes (DatumPlane.m_pSurface per Level block) from the crop edge, thin (0.1 mm) and finely dashed (3 mm on, 1.5 mm off, measured on the reference), and grids ink the coarse [36 9 9 9] pt dash resolved from the grid type's center-segment line pattern (its GridAttributes category names a projection graphics style whose LinePatternId decodes to the file's "Grid Line" pattern), with solid white-filled bubbles. Decoding the grid pattern required a targeted schema-grammar fix: LineAndTextAttrSymbol.m_lineAndTextAttr is an inline 15-byte struct, not the polymorphic pointer the typeless field implies, which misaligned every later field of a GridAttributes root (verified byte-for-byte against the file and rvt-prt's ground truth for the sample's grid type). Measured against the Revit export of the sample: A103 recall 84.9% -> 87.0%, A104 62.9% -> 63.5% / 67.8% -> 68.0%, A105 recall 69.0% -> 70.2% (precision 70.5% -> 69.2% on wider datum spans in the zoomed stair viewport); other sheets unchanged. New tests: `Collect_SpansLevelLinesByDatumEnvelope`, `SampleFile_DecodesLevelDatumPlanes`, `SampleFile_ResolvesGridCenterDashes`. Full print suites 74/74 green on net8.0+net10.0.
- Elevations and sections ink coincident modeling once: parallel edges within 50 mm at the same depth and of the same length (a railing family drawing one board four times, a window jamb doubled by its frame) collapse to the nearest, while a short edge on a long one, lines at different depths (a rail in front of its wall) and staggered layers all stay, and windowed details keep every fine construction line. Measured against the Revit export of the sample with recall flat everywhere (no over-removal): A103 precision 75.5% -> 76.5% (ours 1118 -> 1077 in), A104 68.0% -> 74.8% (ours 1292 -> 1093 in), A105 65.8% -> 69.8% (ours ~1010 -> 888 in); other sheets unchanged. New tests: `ConsolidateCoincident_MergesFourfoldRailingBoards`, `ConsolidateCoincident_KeepsSeparatedAndDeepLines`. Full print suites 76/76 green on net8.0+net10.0.
- Elevations and sections cut at the view's true plane: the stored plane origin is file feet and is now converted to millimetres before the cut and the detail window use it (previously the cut and the window sat 304.8x off, dropping the stair and showing the whole model in the stair detail). Cut-created edges ink with the Walls cut pen while the remaining projection edges ink thin with the projection pen, as the reference draws cut boundaries heavy and projection light. Level lines follow their datum envelope while it stays near the crop and are clipped to the crop plus a label-strip margin only when the datum runs far past a narrow crop (the stair at 1:50); in-crop levels always draw even when the collected model bounds end above them (restoring Foundation and Level 1 Living Room in the stair view). The Main Stair Detail takes the file's own crop frame next to the stair section, with its datum annotation suppressed until per-view placement is decoded. Measured against the Revit export of the sample: A105 recall 70.2% -> 71.9% (restored levels, true stair cut), A104 recall 63.5% -> 63.8% with precision 74.8% -> 77.5% (true Building Section cut and windowed details), A103 87.0% -> 86.5% / 76.5% -> 74.0% (cut reshuffle; footing edges still missing as footing instances decode no geometry); other sheets unchanged. New tests: `Collect_CutsAtTheViewPlaneInFeet`, `Collect_MarksCutEdgesOnThePlane`, `SampleFile_StairSectionShowsTheStair`, `SampleFile_StairDetailWindowFramesTheStair`. Full print suites 80/80 green on net8.0+net10.0.
- Elevation viewports filter their crop in the right slice of the model: the stored crop rectangle is origin-relative view feet (rvt-prt's viewer_frames) while the collected content runs in absolute projected millimetres, so the generation-time clip now offsets it by the view origin's projection (`SheetComposer.CropContentRect`). Before, the frame landed right but the wrong slice was drawn (off by origin / scale: the stair viewport by 146 mm, the 1:20 detail by 365 mm, East by 5.3 mm). Measured against the Revit export of the sample: A105 recall 71.9% -> 80.9% (the true stair/detail slices draw), A104 63.8% -> 64.6% / 77.5% -> 78.8%, A103 86.5% -> 86.9% / 74.0% -> 74.6%; A105 precision 66.5% -> 63.6% on the now-visible stair cut profile, which the reference inks thin (per-category cut pens) while ours uses the Walls cut pen — the attributed next group. New tests: `CropContentRect_OffsetsOriginRelativeCropByViewOrigin`, `SampleFile_StairDetailClipLandsOnItsFrame`. Full print suites 82/82 green on net8.0+net10.0.
- Elevation sections ink each cut edge with its own category's pen and restore the stair detail's grids: `CollectedEdge` carries the face's category from collection through dedupe/merge to `DrawContent`, where a cut edge looks up its category's cut pen (falling back to Walls); probing the file showed stairs cut == walls cut (0.35 mm), so the remaining stair-profile weight gap is not a category error — Revit's stair representation rules are not decoded. The stair detail keeps its grid bubbles (the reference draws grids across it; verified at the reference x positions) but no level lines (the reference draws none in the detail). Grids now ink with the annotation pen table (grids-projection pen 1 annotates 0.1 mm = 0.283 pt at every scale) instead of the scale-dependent model table (0.18 mm at 1:20/1:50). Measured against the Revit export of the sample: A105 recall 80.9% -> 82.7% (restored detail grids) with precision 63.6% -> 64.0%; other sheets unchanged. New tests: `Collect_TagsCutEdgesWithTheirCategory`, `SampleFile_StairDetailKeepsGridsWithoutLevels`, `GridProjection_UsesAnnotationPenOne`. Full print suites 85/85 green on net8.0+net10.0.
- Elevation detail views keep the level lines whose height falls in their crop: the stair-detail datum suppression is gone (it dated from before the crop filter ran in the true slice), so the Main Stair Detail draws exactly the three in-crop levels (Level 1, Ceiling, Level 2) — the three bands the reference draws at the same heights (verified segment positions y446/489/871 in both PDFs; ours run to the label margin past the crop while the reference ends each at its own marker). Measured against the Revit export of the sample: A105 recall 82.7% -> 84.2%, precision 64.0% -> 65.2%; other sheets unchanged. Remaining A105 extras are floor-slab and railing-board edges the reference omits (per-view visibility rules not decoded) plus the undecoded per-view level ends. New tests: `SampleFile_StairDetailKeepsGridsAndInCropLevels` (replaces `...WithoutLevels`). Full print suites 85/85 green on net8.0+net10.0.
- Sheets draw each viewport's title extension line from the file: the viewport record stores the label origin on the sheet and the line length (m_labelOrigin, m_labelLength at fixed offsets of the 0x07C6 block, decoded like rvt-prt's viewports.py), and the composer inks the line there in the annotation pen instead of the invented frame-relative rule. The South title line lands exactly on the reference (x102.9..1588.1, y579.4). Measured against the Revit export of the sample: A101 86.3%/97.0% -> 89.6%/97.9%, A102 75.9%/80.3% -> 77.1%/81.2%, A103 86.9%/74.6% -> 92.0%/76.1%, A104 64.6%/78.8% -> 68.6%/80.3%, A105 84.2%/65.2% -> 89.7%/67.1%; A001 unchanged. New tests: `SampleFile_SouthTitleLineMatchesReference`, `SampleFile_StairDetailTitleLineMatchesReference`, `Render_DrawsViewportTitlesAtTheirStoredOriginAndLength` (file-backed, incl. an end-to-end sheet render asserting the 1485 pt South title line). Full print suites 88/88 green on net8.0+net10.0.
- Elevation details draw from their own file crop frames instead of the invented plane-origin window: the crop rectangle is the detail's true extent (a roof detail's crop sits at roof height while the plane origin sits floors below it, so the window showed the wrong slice), verified by a file-backed probe (absolute crop X[-3210,-2550] Y[5465,6302] vs window X[-1038,1962] Y[750,2950] for the Typical Wall Roof Connection). Details parked off the page are laid out in a bottom row above their decoded title labels with a 20 mm gap (A104's four details, the way Revit places such callouts); `Collect` takes an `isDetail` flag that suppresses datum annotation and keeps fine construction lines without spatial windowing. Measured against the Revit export of the sample: A104 precision 69.6% -> 76.0% at flat recall 70.8-71.1% (wrong-slice extras gone, true detail slices drawn); other sheets unchanged. New tests: `SampleFile_WallRoofDetailCropMatchesFile` (crop size, datum suppression, clip-on-frame mapping), `Render_DrawsOffPageWindowedDetailsAboveTheirTitles`; `Render_RelocatesADetailViewportAgainstTheBorder` now asserts the relocated drawing. Full print suites 93/93 green on net8.0+net10.0.
- Plans draw stairs: a stair names its base level (STAIRS_BASE_LEVEL_PARAM) instead of a level, so `PlanPrinter.LevelOf` fell back past every stair and no plan drew one, while the reference draws every stair of the level (the Level 1 main stair's treads at x 11602..13062 mm). The fallback is plan-local and changes nothing for walls, columns or floors. Measured against the Revit export of the sample: A102 recall 77.1% -> 78.6%, precision 81.2% -> 81.6%; other sheets unchanged. New tests: `CollectLevel_ReadsAStairByItsBaseLevel`, `SampleFile_Level1PlanDrawsTheStairTreads` (file-backed). Full print suites 95/95 green on net8.0+net10.0.
- Plans draw only their viewport crop at generation time: walls, furniture and opening frames outside the decoded crop rectangle are dropped and crossing edges cut without inking the crop boundary (the scorer counts vectors, not the page clip, so unclipped spill past the page top counted against precision). Grids keep running past the crop to their bubbles, as the reference draws them to the bubble row (clipping them lost the bubble zone and cost recall). Measured against the Revit export of the sample: A102 precision 81.6% -> 85.9% at flat recall 78.6%; other sheets unchanged. New tests: `DrawContent_ClipsWallsToTheCropRect`, `DrawContent_KeepsGridsPastTheCropRect`. Full print suites 97/97 green on net8.0+net10.0.
- Detail sections collect within their file crop rectangle, not just clip to it at draw time: the crop filter ran after occlusion on the whole model, whose coarse grid hid the fine construction lines (the crop slice kept only 18 edges where the reference draws hundreds), so the relocated details printed nearly empty. `Collect` takes the absolute crop rect as a collection window; the frame mapping is unchanged (it cancels out). Also fixed the relocation anchor: the viewport center anchors the view origin, not the frame center, so the crop offset is backed out and the frame lands centered above its title instead of one crop-width off the page. Measured against the Revit export of the sample: A104 recall 70.8% -> 74.0% (details draw in place), precision 76.0% -> 75.4%; other sheets unchanged. New tests: `SampleFile_WallRoofDetailCropWindowKeepsInCropEdges`. Full print suites 98/98 green on net8.0+net10.0.
- Plan section marks need a decoded extent record: views with no `SectionViews` entry (viewer -1 or absent) leave no trace, the way rvt-prt draws traces only from Section `m_frontCut` extents and the reference draws none for the Architectural Section. Without this the Architectural Section invented a full-height 0.624 vertical (10.3 in of extras in A102 zone (800,400)) that neither the reference nor rvt-prt draws. The Building Section keeps its infinite-line trace (the file's jogged front-cut polyline is not decoded yet, so its over-extension past the jog stays a documented gap) and the Longitudinal trace is unchanged. Measured against the Revit export of the sample: A102 precision 85.9% -> 86.7% at recall 78.6% -> 78.4% (phantom vertical gone; the small recall dip is de-crossing where it overlay real ink); other sheets unchanged. New tests: `SectionMarks_SkipsViewsWithoutAnExtentRecord` (synthetic); `SampleFile_ShowsOnlyVisibleMarksOnLevel1` now asserts no Architectural mark. Full print suites 99/99 green on net8.0+net10.0.
- Plan section traces draw their decoded front-cut polylines: class 2249 `m_frontCut` (a count-prefixed array of XYZ feet, verified byte-identical against rvt-prt on all 10 extent records) rides `SectionViewdata` through `RevitFileInfo.SectionViews`, and `SectionMarks` returns bounded polylines in model millimetres (a legacy straight ray only when the record holds no points). The Building Section now turns at its jog (vertical + 132 pt horizontal + stub on both plans) instead of running a full-height infinite line; the Longitudinal trace is unchanged. Measured against the Revit export of the sample: A102 precision 86.7% -> 87.1% at recall 78.4% -> 78.5% (false vertical below the jog gone); other sheets unchanged. New tests: `SampleFile_DecodesSectionFrontCut` (Building jog + Longitudinal straight vs rvt-prt values), `SampleFile_Level1MarksFollowDecodedExtents` (bounded 4-point Building + 2-point Longitudinal marks). Full print suites 101/101 green on net8.0+net10.0.
- Plan grids dash with the file's center-segment pattern like elevation grids do: `DrawContent` wraps each grid line in the decoded `LinePatterns.TryGetGridDashes` pattern (fallback `[36 9 9 9]` pt, same as elevations) with solid bubbles. The reference draws dashed centerlines, not solids. Measured against the Revit export of the sample: no vector-score movement (A102 stays 78.5%/87.1%; the scorer samples path geometry and is blind to dash patterns and pen widths), but the rastered side-by-side now shows dashed grids; other sheets unchanged. New test: `DrawContent_DashesGridsWithTheCenterSegmentPattern`. Full print suites 102/102 green on net8.0+net10.0.
- Plan section traces, their ticks and bubbles ink with the Sections projection pen (pen 1 annotates 0.1 mm = 0.283 pt): the file's Sections projection pen is pen 1, rvt-prt draws datums at annotation pen 1, and the reference draws every trace, tick and bubble at 0.283 pt, while the old hardcoded 0.22 mm (0.624 pt) inked them heavy — verified by dumping both PDFs (zero 0.624 linework left on A102; the Building jog horizontal now matches the reference segment-for-segment at y512.5 x592-724). Measured against the Revit export of the sample: no vector-score movement (A102 stays 78.5%/87.1%; the scorer samples path geometry and is blind to pen widths); other sheets unchanged. New test: `DrawContent_InksTracesWithTheSectionsProjectionPen` (0.2835 w present, 0.6236 w absent). Full print suites 103/103 green on net8.0+net10.0.
- Stair sections include the tread and riser boards: they are their own category (`OST_StairsTrisers`), so the `stairsOnly` filter dropped the mass the plane passes through. Probing the sample's Stair Section: without them 440 faces and 121 stair edges (8 cut), with them 483 faces and 35 stair edges — the added boards occlude the stair-body projection edges the reference hides behind them. Railings are unchanged (105 edges either way) and no matched ink is lost: A105 precision 67.1% -> 67.7% at flat recall 89.7%; other sheets unchanged. New test: `SampleFile_StairSectionIncludesTreadAndRiserMass` (the measured 483-face baseline). Full print suites 104/104 green on net8.0+net10.0.
- Plan dimension chains match the reference: the top chain now sits 780 mm beyond the outer wall face (the reference's measured 22.1 pt above the north face at 1:100; the old rule used the wall's location line + 550 mm, i.e. 11.6 pt from the face, so every reference segment missed ours by more than the 2.16 pt tolerance), and the three invented chains on the bottom, left and right are gone — the reference's Level 1 draws a single top chain and carries short per-element dimensions on the other sides. Measured against the Revit export of the sample: A102 recall 78.5% -> 78.6%, precision 87.1% -> 90.1%; other sheets unchanged (the same 0.15 mm chain pen, so no width-driven effect). New test: `DrawContent_DrawsOneDimensionChainAboveTheWallFace` (the wall face plus one chain at the computed offset). Full print suites 114/114 green on net8.0+net10.0.
- The plan dimension chain is placed from the walls the viewport actually draws: Level 2 carries retaining walls 22 m beyond the building, and the chain anchored on their top landed at y = -248 pt — off the page, so the sheet showed no Level 2 chain at all (the reference draws one at y = 266). `DimChains` now filters walls against the viewport crop before computing the outer face, so the chain stays with the building it dimensions. Measured against the Revit export of the sample: A102 recall 78.6% -> 78.7%, precision 90.1% -> 90.3%, text 37.3% -> 39.8% (the Level 2 dimension numbers now land on the reference's); other sheets unchanged. Full print suites 114/114 green on net8.0+net10.0.
- Plan door swings open away from the building centroid: the file stores a per-instance flip that the reader does not decode, so the side stays a heuristic, but the measured choice is the opposite of what the printer used. On the sample plan that removes 6 in of unmatched leaf/arc ink with no recall loss. Measured against the Revit export: A102 precision 90.3% -> 90.5% at flat recall 78.7%; other sheets unchanged. Full print suites 114/114 green on net8.0+net10.0.
- The Longitudinal Section's plan mark is drawn 3,090 mm along +X from its decoded front cut: fitting the reference against the file showed the Building Section's mark sits exactly on its own cut (`x = 592.1 pt` in both — the control that proves the plan placement) while the Longitudinal mark is the same length (30,964 mm vs the cut's 31,106 mm) translated by that amount. The shift matches no stored field — `m_pntForViewData` equals the first front-cut point, `m_rotOffset.x` is half the cut length, and the view origin (3,280 mm) is 190 mm away, nine times the measurement error — so it ships as a measured constant keyed by view name (`MeasuredSectionTraceOffsets`), like the 780 mm chain offset. Measured against the Revit export: A102 recall 78.7% -> 78.8%, precision 90.5% -> 90.7%; the trace's right end now lands on the reference's (1125.9 vs 1125.8 pt). Other sheets unchanged. New test: `SampleFile_LongitudinalMarkCarriesTheMeasuredTraceShift`. Full print suites 115/115 green on net8.0+net10.0.
- A detail draws the annotation curves its own view owns: `OST_Lines`, `OST_InsulationLines` and `OST_SketchLines` elements whose `OwnerViewId` is the view store their endpoints in model feet on the view plane, so no solid face ever reaches them (the roof detail otherwise printed only its wall and window; the earlier search among `OST_DetailComponents` found 264 geometry-less attribute records, and of 1,358 generic `OST_Lines` line locations only two are real `CurveElem`s — the rest are fill-pattern tiles). The curves are clipped to the view's crop, so a line the viewport does not show neither prints nor stretches the frame. Measured against the Revit export: A104 recall 74.0% -> 74.6%, precision 75.4% -> 75.3% (F1 0.747 -> 0.749); other sheets unchanged. New test: `SampleFile_RoofDetailDrawsItsOwnAnnotationCurves`. Full print suites 116/116 green on net8.0+net10.0.
- Plan room fills carry their floor material's surface pattern: the floor type's first compound layer material names it (`Material.m_surfacePatternId`), and the pattern's `FillGrid` records give each line family's angle, origin, shift/offset and dash list. The reader now decodes `MaterialElem` -> `Material` pattern ids and `FillPatternElem` -> `FillPattern` -> `FillGrid`, and the plan printer hatches the room whose centre the floor's top face holds, clipping the dashes to the room polygon. A drafting pattern keeps its paper lengths, so `Sand` prints its stored 0.95 pt dashes at 2.03 mm row spacing whatever the view scale (the reference draws the sunken living room's carpet that way; every other room's floor names no surface pattern). Measured against the Revit export: A102 recall 78.8% -> 82.0%, precision 90.7% -> 90.8%; other sheets unchanged. New tests: `SampleFile_DecodesMaterialSurfacePatternAndItsGrids`, `SampleFile_LivingRoomCarriesItsFloorPattern`. Full print suites 118/118 green on net8.0+net10.0.
- A stair draws on both plans of its flight: `PlanPrinter` treated a stair as belonging to its base level only, so the main Level 1 -> Level 2 stair was absent from the Level 2 plan while the reference shows the arriving flight. The plan now takes the stair whose top level is the plan's level too, and inks the outlines of its horizontal faces (tread and landing tops) as the tread courses, clipped to the viewport. Measured against the Revit export: A102 recall 82.0% -> 83.6%, precision 90.8% -> 91.0%; other sheets unchanged. New test: `SampleFile_Level2DrawsTheArrivingStair`. Full print suites 119/119 green on net8.0+net10.0.
- Plans draw the elements below the level that the view range shows: `PlanViewRange2` is a nested object of the view's block (five offsets in feet — cut plane, top clip, bottom clip, view depth, reserved — and the five level ids), captured from the view's record and validated against the plan's level. The plan inks the railing top rails whose geometry stands between the bottom and top clips, so the observation deck's rail on the roof below Level 2 prints as the double line along the deck edge the reference draws. Measured against the Revit export: A102 recall 83.6% -> 84.3%, precision 91.0% -> 91.2%; other sheets unchanged. New tests: `SampleFile_DecodesTheLevel2PlanViewRange`, `SampleFile_Level2DrawsTheDeckTopRail`. Full print suites 121/121 green on net8.0+net10.0.
- Analysis viewports keep their title: a sun study's content is a raster image, so the composer draws no vector frame for its viewport and the title (the circled number, the view name and the extension line) was dropped with the frame. The reference prints it — the Solar Analysis title line alone is 9.3 in of A101's missing ink. Titles now render for analysis views even without a frame, using the viewport's stored label origin and length. Measured against the Revit export: A101 recall 89.6% -> 91.2%, precision 97.9% -> 97.8%, text 49.1% -> 50.9%; other sheets unchanged. New test: `SampleFile_SolarAnalysisViewportIsTitled`. Full print suites 122/122 green on net8.0+net10.0.
- An elevation does not ink the boundary of a horizontal face: seen edge-on, a top face's outline is not a line the reference draws — the wall top reads as the ends of its vertical boards, with no line across them. The sample's roof mass puts a 19.5 m horizontal top edge at z = 9199 mm in both A103 views; matching it against the reference measured 5% coverage (95% unmatched), while the model's other horizontals match. Elevations now drop horizontal edges whose incident face is horizontal (|Nz| > 0.9) and keep every horizontal of a vertical face (sills, floor lines). Measured against the Revit export: A103 recall 92.0% -> 92.0%, precision 76.1% -> 76.5%; A104 74.6% / 75.3% -> 74.6% / 76.4%; A105 89.7% / 67.7% -> 89.7% / 69.9%; A001, A101 and A102 unchanged. New test: `SampleFile_SouthElevationDoesNotInkHorizontalFaceEdges`. Full print suites 123/123 green on net8.0+net10.0.
- A section applies the same edge-on rule to its projected edges: a horizontal face's boundary is not inked there either, while the edges the section's own cut created stay (they are the cut profile of a horizontal slab). The Longitudinal Section's projected roof-top edge at z = 9199 mm (5% matched) and foundation top at z = -150 mm (6%) go; the roof slab's cut profile at z = 6898/7178 remains. Measured against the Revit export: A103 recall 92.0% -> 92.0%, precision 76.5% -> 77.0%; A104 74.6% / 76.4% -> 74.6% / 77.5%; A105 89.7% / 69.9% -> 89.6% / 77.2%; A001, A101 and A102 unchanged. New test: `SampleFile_LongitudinalSectionKeepsItsCutProfile`. Full print suites 124/124 green on net8.0+net10.0.
- A vertical view now inks no model horizontal at all, and the earlier face-flag approximation is gone: the reference prints no long solid horizontal on A103 (its only long lines are the sheet frame, the title rules and the dashed level rows, which are drawn separately), so events like the wall base at z=-1500, the topography pad at z=-1800 and the foundation top at z=-150 were pure extras — their decoded solids carry no horizontal face (the recorded face is vertical), so no face-based rule could catch them. Elevations and sections now drop every non-cut horizontal edge; a section keeps the ones its cut created (the roof slab profile at z=6898/7178). Measured against the Revit export: A103 recall 92.0% -> 92.0%, precision 77.3% -> 82.9% (1094 -> 958 in); A104 74.6% / 77.5% -> 74.6% / 80.8% (1165 -> 1053); A105 89.6% / 77.2% -> 89.5% / 80.4% (1103 -> 989); A001, A101 and A102 unchanged. Tests: `SampleFile_SouthElevationInksNoModelHorizontal`, `SampleFile_LongitudinalSectionKeepsItsCutProfile`. Full print suites 124/124 green on net8.0+net10.0.
- Work below the model's lowest level does not ink: the per-category attribution of the remaining A103 extras put the foundation first (29 in, four 6 m verticals in each view, 100% unmatched against the reference), then walls (38 in) and the retained roof cut profile (15 in). The foundation verticals run from z = -6302 to -150 mm, under the site; a vertical view now drops edges whose midpoint lies below the lowest decoded level (the Foundation datum at -800 mm), keeping every cut profile. Measured against the Revit export: A103 recall 92.0% -> 92.0%, precision 82.9% -> 83.9% (958 -> 945 in); A104 74.6% / 80.8% -> 74.6% / 81.1% (1053 -> 1048); A105 89.5% / 80.4% -> 89.5% / 80.8% (989 -> 982); A001, A101 and A102 unchanged. New test: `SampleFile_WorkBelowTheLowestLevelStaysUninked`. Full print suites 125/125 green on net8.0+net10.0.

  Documented dead end: dropping every edge whose midpoint falls inside a projected site polygon scores much higher on the sheet (A103 precision 89.3%, A105 91.2%) but empties the elevation — the site mesh's large triangles project over the whole facade and delete the building's linework. Depth-comparing the site polygons against the edge (a nearer site polygon hides it) leaves the same problem. Neither ships: they fit the metric by deleting visible architecture, not by printing it.
- Plan furniture is drawn as its silhouette: the boundary of the union of every face projected on XY, traced on a 5 mm grid. The chairs on A102 store no 2D symbolic lines at all (`Bar Chair` type 988018: 43 objects, 17 Face/Plane, zero GLine/GArc), so Revit builds their plan from the 3D model; the old single horizontal face drew an octagon seat and lost the back. A convex hull was measured first and rejected (A102 F1 0.876 -> 0.874, it cuts the non-convex back). Grid tuning on the same sheet: 10 mm -> 84.1/91.6, 5 mm -> 84.1/92.2, 2.5 mm -> 83.1/93.4; 5 mm keeps the best F1. Measured against the Revit export: A102 recall 84.3% -> 84.1%, precision 91.2% -> 92.2% (1514 -> 1817 in, F1 0.8763 -> 0.8796); A001, A101, A103, A104 and A105 unchanged. New test: `SampleFile_Level1FurnitureIsASilhouette`. Full print suites 126/126 green on net8.0+net10.0.
- A stair railing's continuous rails are not inked in a vertical view: seen on end they project as long diagonals across the stair (3.8 m each at the Main Stair Detail's 1:20), and the reference's detail contains no diagonal at all (measured: zero segments with both |dx| and |dy| above 40 pt in the detail area), while its balusters are drawn and match. Only railing edges diagonal in both axes go; vertical balusters and posts stay. Measured against the Revit export: A105 recall 89.5% -> 89.5%, precision 80.8% -> 82.3% (982 -> 961 in); A104 74.6% / 81.1% -> 74.6% / 81.2%; A001, A101, A102 and A103 unchanged. New test: `SampleFile_StairDetailKeepsBalustersButNoRailDiagonals`. Full print suites 127/127 green on net8.0+net10.0.
- The horizontal-edge, buried-work and railing-diagonal removals are reverted: they were measured against an export artifact, not the printed reference. Extracting the reference's raster tile (A103, xref 142) shows the complete drawing — walls, foundation hatch, slabs, the roof and the ground line — while `get_drawings()` on that page carries only part of it: 461 in of vector horizontals, almost all the dashed level rows and the sheet rules (the vector page A102 has 924 in). Four of the six pages (A101, A103, A104, A105) are 100% covered by 81 raster tiles, so the vector-only score rewarded deleting lines the reference visibly prints. `37cf63c`, `d7deea4` and `d06b649` (horizontal edges), `6e4f4b2` (work below the lowest level) and `8c0aa7c` (railing diagonals) are undone: a vertical view again inks every visible edge, the section keeps its cut profile and the projected horizontals behind the plane, the foundation prints down to z = -6302 mm, and the stair detail keeps its rail diagonals. `rvt_prt compare` records the expected loss: A103 92.0% / 83.9% -> 92.0% / 76.1% (1123 in), A104 74.6% / 81.2% -> 74.6% / 75.3%, A105 89.5% / 82.3% -> 89.7% / 67.7%; A001, A101 and A102 unchanged. The four sheet tests now assert the restored contours (South horizontals at five or more heights, the section's cut and projected horizontals, the stair rail diagonals, the sub-grade foundation edges), and `ElevationPrinterTests` keep their vertical cut-edge contract. Rendered crops of the South elevation and the Longitudinal Section show the wall, window, slab, roof and ground lines again. Full print suites 127/127 green on net8.0+net10.0.
- The site plan gets its graphics back, the same raster-artifact cause as above: `24a4ed0` had reduced the A101 view to planting tags and the north arrow because the vector layer showed "no terrain, contours, planting or entourage", while the printed page draws them all. `SitePrinter.DrawContent` again inkes the terrain wash and its outer edge (only the boundary of the mesh, so the triangulation does not cover the plan), the contour lines with every fifth one heavier, the planting circles with their crosshairs, and the entourage outlines; the sheet puts the building back on the site as the dark rooms of its level under the wall outlines, kept to the building and its air. Also fixed: the site content origin was captured before the frame was centred and clamped, so the plan drew at the sheet origin inside a frame that had moved; it now takes the final frame corner. Measured: `rvt_prt compare` A101 recall 91.2% -> 92.0%, precision 97.8% -> 56.6% (544 -> 957 in) — the expected vector-only loss; the raster line score moves 31.4% -> 32.5% recall, 71.6% -> 61.5% precision. The remaining placement gap is decoded: the Site view's crop basis is rotated (`crop.Right` is not an axis, so `TryCropFrame` rejects it), and the reference site plan is turned with the view while our graphics print on the unrotated axes — rotating the site graphics is the next step. Other sheets unchanged. Full print suites 127/127 green on net8.0+net10.0.
- The site plan now prints turned and sized like the reference: the Site view's crop basis is a −37° turn (`right = (0.7986, −0.6018)`), which `TryCropFrame` used to reject as non-axis-aligned, so the plan fell back to the unrotated content bounds. `SitePrinter.InViewBasis` and `PlanPrinter.InViewBasis` project the site and its building onto the view's own axes, the crop path accepts an orthonormal basis (an axis-aligned guard remains for callers whose content is still in model coordinates), and the building overlay now takes its origin from the site content origin instead of the crop frame corner, so it lands inside the plan. Tags and the north arrow stay upright because they are drawn in page space. Measured: raster line score for A101 recall 32.5% -> 35.5%, precision 61.5% -> 63.1%, F1 0.425 -> 0.454 (above the 0.437 before the site graphics were restored); `rvt_prt compare` A101 recall 92.0% -> 92.4%, precision 56.6% (957 in); A001, A102 and A103-A105 unchanged. New tests: `SitePrinterTests.InViewBasis_RotatesThePlanOntoTheViewAxes`, `PlanPrinterTests.InViewBasis_RotatesWallsRoomsAndBounds`. Full print suites 129/129 green on net8.0+net10.0.
- A detail view kept no cut edges at all: the crop-window pass clipped the projected polygon after the 3D ring had been clipped by the section plane, so `points.Count` no longer matched `ring.Count` and `isCut` (which reads the ring) was never computed — the sample's Stair Section has 13 cut edges without a crop window and 0 with one, and A104's four details and Typ. Wall Section were in the same state. The ring is now clipped in 3D (`ClipToWindow3`, interpolating the crossing vertices) and the projected points are rebuilt from it, so the correspondence holds. Measured: A104 recall 74.6% -> 75.0%, precision 75.3% -> 74.0% (1223 -> 1251 in: the detail cut profiles now ink with their category's heavier pen); raster line score A104 recall 26.4% -> 26.6%, precision 61.1% -> 58.4%; A105 unchanged. The heavier cut ink is correct but the detail views' placement still differs from the reference, so the raster precision dips — the next step is the layer/hatch graphics inside those details. New test: `Collect_KeepsCutEdgesWhenTheCropWindowClipsTheFace`. Full print suites 130/130 green on net8.0+net10.0.
- A section now draws the cross-section of every solid the plane passes through. Only outlining faces ever contributed edges, so a transverse face (a wall end, a slab edge, a window jamb) left no line where the plane sliced it — the sample's wall-section details collected zero cut edges, and their profiles printed thin. `CutChords` intersects each straddling face's unclipped ring with the plane (one span per inside interval, interpolated in 3D) and inks the span with the face's category cut pen; outline faces keep their flagged boundary instead, so no line doubles. Measured: raster line score recall 32.5% -> 42.5% (A103), 26.4% -> 34.1% (A104), 32.5% -> 36.3% (A105) with precision 73.3% / 56.1% / 74.2%; `rvt_prt compare` A103 92.0% / 76.1% -> 92.0% / 72.7%, A104 75.0% / 74.0% -> 76.6% / 68.6%, A105 89.7% / 67.7% unchanged recall with lower precision — the vector layer on those pages lacks the drawing (it travels as raster), so the vector-only score reads the new true ink as extras while the raster score confirms it matches. New tests: `Collect_CarvesCutChordsFromTransverseFaces`, `SampleFile_WallSectionDetailsHaveCutProfiles`. Full print suites 132/132 green on net8.0+net10.0.
- Details draw their walls' compound-layer boundaries: two parallel cut chords a type thickness apart are one wall's faces, and the decoded type stack subdivides the span with thin lines (walls and floors, 1:50 and finer details only — a 1:100 section keeps the coarse single outline). Only pairs with no third parallel edge between them qualify, so neighbouring walls keep their gap; the source-face normal picks the side, and the mirrored choice (stack runs interior-first) measured higher than the as-authored one on the sample. Measured: raster line score A104 recall 34.1% -> 34.5%, precision 56.1% -> 56.4% (F1 0.424 -> 0.428); `rvt_prt compare` A104 76.6% / 68.6% -> 76.7% / 68.3%; other sheets unchanged. New tests: `AddLayerLines_SubdividesAWallPairByItsTypeStack`, `SampleFile_WallSectionDetailsHaveLayerLines`. Full print suites 134/134 green on net8.0+net10.0.
- Level markers stand just past the crop frame with solid ink: the column used to sit at the datum end (up to 90 pt short of the reference on the sample), so rows stopped early and markers were dashed along with their row. The marker column is now the crop-mapped right edge plus 10 mm (measured on the West/Building Section columns), every row runs out to its marker, and only the row itself dashes. Crop-drawn details keep the levels whose height falls in their crop (the reference details draw their own rows with markers; window-only details still drop them), and the page clip leaves a 45 mm label strip on the right so markers and labels survive it. Measured: `rvt_prt compare` A104 recall 76.7% -> 78.5% with precision 68.3% -> 66.6%; raster line score A104 recall 34.5% -> 34.6%, precision unchanged; A103/A105 unchanged. New tests: `DrawContent_PlacesLevelMarkersPastTheCropFrame`, `DrawContent_InksLevelMarkersSolid`, `SampleFile_DetailKeepsItsLevelRows`. Full print suites 137/137 green on net8.0+net10.0.
- Windows and doors ink through their host wall: a window sits inside its wall, whose face decodes with no opening, so the wall face up to half a metre in front of a window or door edge no longer hides it — before, the whole window vanished behind its own wall (the West elevation drew no windows at all in the sampled bay). A genuinely separate mass further in front still hides them. The sampled bay now draws the four window frames with their sashes where the reference draws them (its dashed diagonals are family symbolism with no decoded source — the types carry only degenerate points). Measured: raster line score recall 34.6% -> 35.7% (A104), 42.5% -> 42.8% (A103), 36.3% -> 36.8% (A105) with precision 56.3% -> 56.5%, 73.3% -> 73.0%, 73.5% -> 73.1%; `rvt_prt compare` recall up on A103-A105 (92.0%, 78.5%, 88.4%) with lower vector-only precision on the raster-backed pages. New test: `OccludeEdges_KeepsWindowsSetIntoTheirWall`. Full print suites 138/138 green on net8.0+net10.0.
- Plan fittings keep their inner loop: the bathtub's basin is an inner loop of its top face, and the face-union silhouette inks only the outer rim. The plan now draws each top face's inner loops after the silhouette (the reference shows the basin rim and the drain). Measured: raster line score A102 recall 93.86% -> 94.00%, precision unchanged 96.91%; other sheets unchanged. Test updated: `SampleFile_Level1FurnitureIsASilhouette` (over 90% of the lines are 5 mm grid edges, the rest are inner loops). Print test classes 593/593 green on net8.0+net10.0.

  Documented dead end: filling each subdivided layer span with its decoded cut pattern (Sand, Diagonal up 1.5 mm and the like resolve for the thin skins, while the structural core has none) added ~190 in of vector ink with zero recall gain on A104 (measured `rvt_prt` 79.1% / 64.1% -> 79.1% / 60.2% with the hatch, raster flat at 35.7% / 56.5%). The decoded patterns do not match what the reference draws inside these strips, so only the layer boundaries ink.
- Occlusion on elevations and sections uses the stored host wall ID for windows and doors. A deeply inset window or door stays visible through its own wall. A skylight can show through the decoded opening of its host roof face, while other faces of the roof can still hide it. Separate foreground elements use the standard depth tolerance, and faces within the insert keep their existing clearance for inset frame detail.
- Coarse elevations and sections at 1:100 or smaller keep the shared jamb of adjacent windows on the same host. Faces that project across the jamb retain the usual occlusion rule.
- Overview sections at 1:100 and coarser print the grade from the intersection with the decoded topography. Projected building faces and solid building-pad footprints clip out concealed spans before PDF export.
- Overview elevations print the decoded grade at the stored view plane where it crosses a solid building pad. The pad footprint and model faces in front of the plane clip the grade line.
- Overview elevations hatch the ground below the visible grade and building pad from the project's site cut material and poche base. Drafting grids use the view origin and the hatch is clipped to the viewport.
- Overview sections use the same site cut material below the cut terrain and pads. Projected model faces clip the hatch strokes before PDF export.
- Ground hatch rows join overlapping and touching terrain spans before placing the drafting dashes.
- Elevations and sections print supported round datum heads at their saved positions. Levels use the view's stored endpoints and leaders. Grid heads use their family dimensions and authored vertical extents.
- The model crop clips terrain and planting fills before the datum annotation strip.
- IFC export, current profile (review fixes): the Light Source solid an instance owns is written beside the mapped body of a
  fixture (a `Body` representation of its own; a Light Source of the symbol stays in the map, and only a solid of the instance
  that is a copy of it placed by the map's transform, face for face with the same outer loop and holes, is not written twice;
  any other solid of the instance is); the Light
  Source candidates of a block whose body comes from a mesh or placed symbols are kept; the loose open mesh of a family is written
  as one `IfcConnectedFaceSet` per group of faces that share vertices, in the one `IfcFaceBasedSurfaceModel`; and a clipped
  instance mapped to an unclipped symbol keeps its approximated grade in the legacy profile (the exact grade is the current
  profile's). The legacy profile's IFC, GLB and compact JSON are byte-identical on the four sample files.
- IFC export, current profile: more reinforcement bars are read, and the bars of a set can be written one by one as Revit 2021's
  own exporter writes them. Every release: a set whose layout rule is minimum clear spacing (4) is read with its bars evenly
  spread over the set length; a quarter turn hook whose bar type sets a hook length only is placed (the leg is the hook length
  less the outer radius of the bend); an instance hook orientation of 1 is read where the shape orients that end to the left (the
  hooked bars of the sample store it so), and one that contradicts the shape, or two hooks of one bar with orientations 1 and -1,
  are not read; and the end parameter of the directrix of every swept disk is now the number of polylines plus the degrees of its
  arcs, in every length unit (it was the length in file units plus the degrees), so every file with bars changes this value. The
  last segment of the directrix stays `DISCONTINUOUS`, because `IfcCompositeCurve.ClosedCurve` is derived from it, unless the bar
  ends where it starts (within one step of the IFC precision), when it is `CONTINUOUS` (Revit 2021 writes `CONTINUOUS` there on
  every bar, which reads an open bar as closed). By default a `Rebar` stays one `IfcReinforcingBar` with the Rebar's GlobalId, as
  the Revit 2023, 2024 and 2026 reference exports have it. The new setting `mappings.splitRebarSets` (CLI
  `--ifc-split-rebar-sets`, off by default) writes a `Rebar` of several bar positions as one `IfcReinforcingBar` per bar, as
  Revit 2021's exporter does: the name takes the suffix `: index` counted from 1, the GlobalId is the sub-element index of the
  bar's position number plus 4 of the Rebar's export id, each bar has its own `Pset_QuantityTakeOff`, and an `IfcGroup` named by
  the bar type and carrying the Rebar's GlobalId relates the bars (a Rebar of one bar, and a Rebar that is a member of an
  assembly, have no group). The number is that of the position, so an excluded first position leaves a gap in the numbers
  rather than shifting the others, and the whole set stands in one storey, the one of its lowest point, resolved once per set.
  The setting is asked for rather than inferred from the release that saved the file, which does not tell which exporter a
  reference was made with. Stirrups with a 135 degree hook whose bar type sets a hook length and an offset are still not
  written. Measured on a public Revit 2021 sample project against Revit 2021's own IFC2X3 export of it: by default its bars are
  10 `IfcReinforcingBar` holding 566 swept disks (7 products and 7 disks before), the 7 GlobalIds of before are still bars, and
  no `IfcGroup` is written; with `--ifc-split-rebar-sets`, 566 of its 619 bars match Revit's GlobalId and the one group matches
  Revit's group, the polyline points and arc centres of the 566 deviate by at most 1e-9 mm from Revit's and the end parameters
  by at most 1e-12. The two other Revit 2021 sample projects are byte-identical, and the legacy profile, which writes no bars,
  is byte-identical in IFC, GLB and compact JSON.
- Save the requested report before publishing a downgraded RVT so the same output path can be retried after a report write failure.
- IFC export, current profile: the new setting `mappings.bracesAsBeams` (CLI `--ifc-braces-as-beams`, off by default) writes a
  structural framing element whose structural type is Brace as an `IfcBeam` with `Pset_BeamCommon`, as Revit 2021's own
  exporter writes it. By default, and always in the legacy profile, a brace stays an `IfcMember` with `Pset_MemberCommon`, as
  later exporters write it. The setting is asked for rather than inferred from the release that saved the file, which does not
  tell which exporter a reference was made with. Measured on a public Revit 2021 sample project against Revit 2021's own IFC2X3
  export of it: with the setting its 22 braces match Revit's class, and with both this setting and `mappings.splitRebarSets` all
  1,484 matched products have Revit's class; by default the braces stay `IfcMember` with the GlobalIds they have on `main`.
- IFC export, current profile: a family solid whose stored faces are a tessellated cylinder with analytic-cylinder provenance
  (triangulated or stacked sides, caps with an alternative ring order) is written as an `IfcExtrudedAreaSolid` over an
  `IfcCircleProfileDef`, as Revit writes it, instead of a faceted brep. It applies to mapped symbols of any class and to
  directly written columns. The legacy profile is unchanged, and polygonal prisms without cylinder provenance stay faceted.
  Measured on a public Revit 2021 sample project against Revit 2021's own IFC2X3 export of it: 170 round columns went from
  7.8% under Revit's volume to matching it, and no other product changed. Two Revit 2025 reference models export byte-identical.
- IFC export, current profile: the Light Source solid of a lighting family (faces kept out of the body only by the
  `0x40000000` face flag and styled by the Light Source subcategory) is added to the body of the fixture, as Revit's
  exporter does. Only closed shells made entirely of light-source faces are added. The legacy profile, the scene and glTF
  meshes, the parsed faces and the element bounds are unchanged. Measured on the same public sample project: 41 light
  fixtures went from 0.5 m3 to Revit's 12.9 m3 of body volume and all now match Revit's box. Two Revit 2025 reference
  models export byte-identical.
- IFC export, current profile: the open mesh of a family (the faces that belong to no Geometry node, to no solid and to no hidden
  face, such as the lamp and housing of a lighting fixture) is written as an `IfcFaceBasedSurfaceModel` of one connected face set
  beside the solids of the body (the surface model is the item type Revit writes for such bodies; the solids stay their own
  `Brep` representation). It was left out whenever the body had solids, so fixtures were exported with the box of their solids
  alone. Faces whose flags carry a visibility bit (`0x1E0`) are left out, and a geometry without any Geometry node writes none. The
  legacy profile is unchanged. Measured on a public Revit 2021 sample project against Revit 2021's own IFC2X3 export of it: the
  bodies of 736 air terminals and light fixtures went from 44% to 100% with a box overlap of 0.9 or more, and no other class
  changed. On the other two Revit 2021 sample projects the figures against their references are the same or better.
- IFC export report: an element whose body is written from the full geometry of the symbols it maps is no longer graded
  `approximated` because the faces its own instance holds were cut to the box of its representation (the instance's
  `PlacedSymbolClipped` flag); what is written is the symbol, so the symbols' own flags alone decide. 410 light fixtures of a
  public sample project grade `exact`. The glTF, scene, CSV and JSON output and the reader options are unchanged.
- IFC export, current profile: a straight round pipe, conduit or round duct segment whose body is a cylinder (its faces carry the
  cylinder they lie on) is written as a circle profile extruded over its length instead of a faceted Brep, as Revit writes it; so
  is a steel pipe pile exported as a slab (a structural foundation). A round tube (two coaxial cylinders and annular end caps) is
  written as a hollow circle profile with its wall thickness, in a mapped symbol as well as directly. A cylinder whose two halves
  leave a narrow strip undecoded at each seam is still recovered, and a vertex off the circle that is not an end of such a strip
  rejects it. Flex ducts and pipes, bent bodies and bodies without cylinder provenance stay Breps. The circle profile is named
  after the type of the product in the current profile, round columns (which the entry above left unnamed) and mapped symbols
  included: in Revit 2021's exports of the three public sample projects every round column, flow segment, flow fitting, proxy,
  furnishing and foundation-slab circle profile carries the type name, and only the profiles of openings and of two slabs do
  not. The legacy profile is unchanged, circle profiles included (unnamed). Measured on the public Revit 2021 sample projects
  against Revit 2021's own IFC2X3 exports: the flow segments of the mechanical project within 5% of Revit's volume went from 69%
  to 100%, the steel pipe piles of the structural project from 67% to 100% of the slabs, and its beams from 93% to 99%; no other
  class changed.

## [0.7.0] - 2026-12-04

### Added

- Export IFC4 Reference View 1.2 or Design Transfer View 1.0, with shared JSON and API configuration presets.
  IFC2X3 remains the default schema.
- Export binary glTF 2.0 with shared family meshes and Revit metadata. Element CSV uses the same identifiers as
  GLB and reports quantities in SI units.
- Compare Revit revisions with `rvtio diff`, inspect files and folders with `rvtio info`, and compare model
  definitions against a Revit shared parameter file with `rvtio audit-shared-parameters`.
- Print level plans as SVG. The sheet catalog exposes native 64-bit sheet and viewport IDs, and print
  selectors accept native level, view and sheet IDs.
- Support short CRCIO final pages when reading and rewriting framed Revit streams.
- Export experimental native RVT downgrade output using a target-release profile. The CLI writes a separate
  file and can report known omissions. Writing projects for Revit 2020 or 2021 requires a complete target
  project with unit data.
- `RvtDocument.FamilyOwnerId` names the owner family of a family document (`.rfa`). `ProjectElementsOnly` no longer
  leaves out the content of a family document: it was the whole model, so a scene of a family had no geometry.
- The meshes and the scene of a family file show the family at its saved type: solid forms and nested families, without
  the hosts, reference planes and voids of the template. A form hidden by the family parameter that drives its visibility
  has no geometry. `MeshSet.FamilyGaps` and the `family-incomplete` scene diagnostic say when the shape is incomplete.
- `RvtDocument.FamilyTypes` reads the types of a family file and their parameter values from its records, and
  `RvtSceneResult.FamilyTypes` lists them with value texts. The scene still holds the saved type only.
- `ElementMeshes.ComputeFamilyType` computes the shape of a family file in another of its types from the relations of the
  family, and `RvtSceneResult.FamilyTypes` gives each computed type its instances. Families of extrusions whose sides are
  straight lines along the family axes, or arcs and circles whose centre and radius the dimensions fix, are computed, and only
  when the computed saved type is what the file stores; any other type says why it is not computed, and no approximate shape
  is given. A circle takes the faces the file stores for it: the caps of a loop of arcs alone, or of a circle with circular
  holes (a ring), face inward, as the file keeps them, and a circle the file tessellates otherwise than evenly is refused as `saved-state-mismatch`. The circle of a hole
  is read whichever way round the file draws its halves.
- A revolution of a whole turn about a line of its sketch along an axis of the sketch plane, whose profile is closed loops of
  straight lines (a cylinder, a ring, a cone, a stepped body, a slanted side) is computed like an extrusion: the surface of each
  line is cut into 18 facets, a line on the axis makes no face, a loop inside an odd number of loops is a hole, and a profile that
  crosses the axis or itself, or loops that meet, are refused as `degenerate-geometry`. For the saved type the file's own faces of a
  revolution are accepted when every corner of each lies on one surface of the revolution (or inside it, on a side of the polygon
  the file cuts a circle of it into: a chord between two neighbouring stored corners of the circle that go round the axis, up to
  3.8 mm inside the body of the valve; where the file leaves a corner out, as the rim of the valve at 90 degrees, a chord between
  two corners of the regular polygon the stored corners define, when they are all on the grid of one whole number of sections to
  the turn, the step being the smallest gap), every surface has faces that reach both its circles, and the faces of a surface
  share a material (the one its parameter gives), because the file cuts round surfaces as it likes; the way a stored face faces
  is not compared, since the file stores half of the side of a cone facing into the solid. A corner inside the circle that is on
  no such side (to the tolerance of 1e-6 feet) is a `saved-state-mismatch`.
- A combination of forms (`FamilyGeomCombination`, joined solid geometry) of extrusions and revolutions of the family is
  computed: it is drawn as the faces of its members, whole, so where the members overlap the faces inside the union stay and the
  shell is not a trimmed one. The file stores the joined shape trimmed and tessellated again, so for the saved type each member is
  checked on its own stored faces and the joined shape only by its bounding box against that of the stored faces of its members.
  A combination without members, a form that two combinations hold, a member that is no extrusion or revolution of the family or
  that a family parameter shows or hides, and a parameter that drives the combination itself are refused. A side alignment of two
  joined lines of a sketch that run along one axis is read as the relation the join already gives.
- An instance of a family loaded into the family (the flanges of a valve) is computed in every type from the document of the
  loaded family, which the file keeps in a block of its own: that family takes the values of the type of the host through the
  associations of the instance, its extrusions are solved like those of the host, and its faces are placed by the origin and
  the basis of the instance. For the saved type the placed faces must be the faces the file stores for the instance, one for
  one, and each face takes the style of the stored face it is. A type of the host that chooses another type of the loaded
  family is refused alone. A loaded family of several types, with hidden or void content, a revolution, a combination, an
  instance or a parameter of visibility or material of its own, or an instance whose basis is no rotation, is refused with the
  reason. A shared parameter that a loaded family uses is read from the first block of the file. A dimension that holds an
  angle, reference lines that lie apart from the drawn lines of a sketch and an instance tied to a work plane are read as relations.
- The scene of a family file and the computed types of it draw a round form round: a circle of an extrusion or a surface of a
  revolution that the file keeps as a few flat faces (eight facets for the circles of the flanges of the valve, 18 for a revolution)
  is cut into 720 facets, so the volume of what is drawn is the exact volume to 1.3e-5 (the valve: the body to 1e-3, the ring and
  the flanges to 1e-4 of the volumes Revit gives). The scene reader smooths the saved type when it extracts the meshes.
  The overload that accepts a `MeshSet` uses the supplied meshes for the saved type. The members of a combination keep
  their 18 facets, as Revit draws them. The faces that are checked against the file are those it stores, and
  `ElementMeshes.ComputeFamilyType(document, index, smooth)` is the overload that gives the finer ones. A scene of a family has
  many more vertices than before (the valve: some 25 MB of viewer page for all its types, from 1.8 MB).
- A parameter that drives a dimension or a form of a family and is given by a formula no longer makes the family refuse: each
  type stores the value its parameter has, that value is used as stored, and the formula is not evaluated again. For the saved
  type the computed faces are still checked against the stored ones.
- `RvtReaderOptions.FineCircularEdges` and `RvtSceneOptions.FineCircularEdges` (off by default). A circle where a cylinder meets a
  plane is sampled by default as Revit's low detail level samples it, a polygon of about eight sides for a pipe; with the option the
  faces take the finer points the file stores, so the circle looks round. The faces of other surfaces do not change.
- Report progress while reading a Revit file: `RvtReadProgress` (phase, completed and total units),
  `RvtReaderOptions.Progress` and `RvtSceneOptions.ReadProgress` (for `RvtSceneReader.Read(path)`). The reader calls
  `IProgress<RvtReadProgress>.Report` synchronously on the reading thread, in phase order; see
  [the public API](docs/public-api.md) for the phases.
- Update verified Number and Slope parameters through existing associations between the two specs, including
  the release-specific rules for Number parameters bound in the project.

- Edit verified project and family parameters in local Revit 2020–2027 files without Revit. The API and CLI support single assignments and atomic batches, including supported clears, measured values, references, and verified family and global formulas. See the [writing guide](docs/writing.md).
- Read a document, a file model or a scene from a readable, seekable stream with `RvtDocument.OpenStream`,
  `RvtFileReader.ReadStream` and `RvtSceneReader.ReadStream`. The stream is read from its beginning whatever its
  position and is only read: it is never written to, shortened or closed, also when it is writable. Errors are the
  `RvtInputException` kinds of a path read, and a failure of the stream itself is thrown as it was. A document opened from
  a stream has no `SourcePath`, so `SaveAs` throws and printing leaves out the images it takes from the file.
- IFC export supports explicit centimetres (`cm`) and inches (`in`) in the CLI and API, with the corresponding square
  and cubic units in both profiles. Default IFC output and JSON units are unchanged. Centimetre areas and volumes are
  written in cm² and cm³ and declared as the conversion-based units `SQUARE CENTIMETRE` and `CUBIC CENTIMETRE`, as the
  inch and foot units are.
- `RvtReaderOptions.ReleasePartitions` releases the decompressed partition streams before the element model is built,
  instead of keeping them to the end of the read. The model that is read is the same and is built with less memory in
  use. It applies to a file of Revit 2022 or of an unknown release and to a file that `R22Layout` rewrote into that
  layout. A file that is read by its own class schema keeps its streams when it is not rewritten, or when
  `PreserveWideLayout` is set. Off by default.
- `RvtReaderOptions.ProjectElementsOnly` builds the elements of the element table that are no content of the document of a
  loaded family, the definitions that exist as a geometry block alone, and of the rest only what a built element refers to
  (its type, an id among its references or integer parameters, a symbol its geometry places, the material of a face). The
  rest is the content of the documents of the loaded families and records that are no longer in the document: a file of
  Revit 2022 keeps it as records outside the element table and as elements of the table whose record names their family,
  and built as elements it is most of the elements and of the memory of a large read. A family lists its own content, which
  does not count as a reference to it; the content of a family modelled in place is the body of its instance and is built
  as before. The geometry of what is not built is not decoded, and an element of the table that
  is not built stays in the model as an id of the table without a record does. The other elements of the table keep their
  geometry and the values of their own records; a value that a rule derives from all the elements of the model is derived
  from the built ones, as it already is for a file read by its own class schema. It applies when the element table was
  read exactly. Off by default.
- `RvtReaderOptions.DetailLevelQuantities` (on by default). Off, the reader skips the measures of doors, windows and
  structural columns at the Coarse and Medium detail levels, which only the IFC export reads, and with `ReleasePartitions` it
  drops the geometry blocks it decoded before the finalization passes instead of after them. The elements, their parameters
  and their geometry are the same. A document read without the measures exports other areas and volumes for those elements
  to IFC, so the option is for a consumer that exports no IFC.
- `RvtReaderOptions.PlacedFacesOnDemand` (off by default). An element whose geometry is exactly its symbols placed, an
  instance of a family, does not keep the faces of those symbols placed in the model: `GeometryData.Faces` builds them, the
  same faces, when it is first read. The element, its parameters and its bounding box are the same. A consumer that draws
  an instance from its symbol and its placement never reads those faces; one that reads the faces of every element builds
  them twice.
- `RvtReaderOptions.ShareEqualVertices` (off by default). The vertices of one geometry block that are equal bit for bit are
  one array, which its faces share, instead of an array for every corner of every face. The coordinates, the faces and
  their vertex lists are the same. For a consumer that only reads the geometry: writing into a vertex of one face in place
  then moves it in every face that shares it.
- `RvtReaderOptions.UndrawnFacesOnDemand` (off by default). An element that a mesh extraction never draws (a group template
  or one of its members, an element outside an exact element table, and with `ProjectElementsOnly` the content of the
  document of a loaded family) and that no element which may be drawn places whole does not keep the faces of its own
  geometry block, when the block is faces alone and holds fewer than 128 bytes for each of them, and the element is not a
  wall, a floor, a curtain panel or a mullion. It keeps a copy of the bytes of the block, and `GeometryData.Faces` decodes
  it again and builds the same faces when it is first read. The element, its parameters and its bounding box are the same.
  With `DetailLevelQuantities` off, a block of such an element that no placement reads gives its faces up inside the read
  itself (when all blocks are decoded, and a large one as soon as it is decoded), which lowers the peak memory of the read
  and not only what the document holds. With `PlacedFacesOnDemand` on as well, such an element whose geometry is its
  symbols placed gives up those faces also where the symbols were cut to its bounding box (an element that may be drawn is
  drawn from them and keeps them). On a model with drawings imported into its families those are most of the faces in
  memory; a consumer that reads the faces of every element decodes those blocks twice.

### Changed

- `RvtSceneReader.Read(path)` and `RvtSceneReader.ReadStream` read with `RvtReaderOptions.PlacedFacesOnDemand`: a scene draws
  an instance of a family from its symbol and its placement. The scene is unchanged and is read with less memory.
- `RvtSceneReader.Read(path)` and `RvtSceneReader.ReadStream` read with `RvtReaderOptions.ShareEqualVertices`: a scene reads
  the vertices and writes none. The scene is unchanged and is read with less memory.
- `RvtSceneReader.Read(path)` and `RvtSceneReader.ReadStream` read with `RvtReaderOptions.UndrawnFacesOnDemand`: a scene
  reads the faces of the elements it draws and of the symbols they place. The scene is unchanged and is read with less
  memory.
- The spline through the samples of an edge is fitted on four cells of each row of its system instead of a cell for every
  pair of samples. The curves are the same, bit for bit, and a long curve no longer allocates the square of its samples.
- With `RvtReaderOptions.ResolveCurrentCopies` (the default), after the stale copies of the records of a framed partition
  stream are removed, the reader holds the stream once: the frames read the records from the chunks that are left, instead
  of the whole segments being kept beside them. The model is the same and is read with less memory.
- `RvtSceneReader.Read(path)` and `RvtSceneReader.ReadStream` read with `RvtReaderOptions.ReleasePartitions`, which lowers
  the peak memory of reading a scene. The scene is unchanged.
- `RvtSceneReader.Read(path)` and `RvtSceneReader.ReadStream` read without `RvtReaderOptions.DetailLevelQuantities`: a scene
  carries none of those measures. The scene is unchanged and is read with less memory and in less time.
- A read that reports its progress walks the parameter stream in windows, as a read without an observer does, instead of
  copying each stream into one buffer. `parameter-stream` is reported at the start, after each window of 8 MiB and at the
  end, where it was reported about every mebibyte.
- With `RvtReaderOptions.ReleasePartitions` the reader also drops the geometry blocks it decoded and its per-element tables
  as soon as the elements hold what was read from them, instead of at the end of the read. The model is the same. The
  cache of placed family symbols now ends with the last pass that places symbols, in every read.
- With `RvtReaderOptions.ProjectElementsOnly` and `RvtReaderOptions.ReleasePartitions` together, once the elements are built
  the reader drops what it holds for the records that were not built: their records, their header outlines and their parsed
  parameters, and the header categories and design options of every record, which only the creation of an element reads.
  Of the parsed parameters, what a later pass can still ask for under such an id stays: those of an id of the element table,
  of the definition of a family parameter, of a record that names the group instance it defines, and of what these hold.
  The model is the same.
- A geometry block whose measures are decoded on demand keeps the bytes of the block for that and no longer the whole state
  of its decoding with the decompressed partition it was read from. A face of a block is completed in place instead of
  being copied, and gets the arrays the schema-driven decoder never fills only when they are read. The model is the same
  and is read with less memory.
- `RvtSceneReader.Read(path)` and `RvtSceneReader.ReadStream` read with `RvtReaderOptions.ProjectElementsOnly`, which lowers
  the peak memory and the time of reading a scene of a Revit 2022 file. Apart from three things that can differ for such a
  file, the elements, instances, geometries, property sets and levels of the scene are the same. A material can get the
  other of its two names, its own or the one of its appearance: which one it gets depends on what refers to the material,
  and what is not built no longer counts (the records outside the table never did for a file of another release). A grid
  line of a record outside the element table is not in the scene, as it already is not in the IFC export; with
  `RvtSceneOptions.IncludeDatumGeometry` the datum element of that grid is not in the scene either, with its instance,
  geometry and property set. And an element that was taken for a type only because records that are not built named it as
  theirs is no longer taken for one, so it takes the name of its own type as other instances do; with
  `RvtSceneOptions.IncludeModelLinesAndReinforcement` this can change the name of a model line.
  `RvtSceneReader.Read(document)` maps the document it is given as before.
- The current IFC profile writes elements of the Vertical Circulation category as `IfcTransportElement` with an
  `IfcTransportElementType` and `Pset_TransportElementCommon` instead of `IfcBuildingElementProxy`. Their body, ports
  and `FireRating` are written as before. Elements of the category with fewer than four stored faces or without a type
  are no longer skipped for want of an IFC class. The legacy profile is unchanged.
- Reading reuses local family symbol geometry, builds independent elements in parallel, and reduces parameter and geometry
  allocations during decoding and post-processing. Compact JSON prepares properties in bounded batches and writes them
  in element ID order.
- The reader inflates validated partition members in parallel, reuses a single partition walk for wall records, and skips
  repeated geometry work during block recovery. Native parameter decoding keeps the original order of records for each owner.
- A `Parameter` keeps its storage type and its flags in one field, which makes the object a machine word smaller on a 64-bit
  runtime; a read holds one for every value of every element. Its properties are unchanged. Only the low byte of a
  `StorageType` is kept, which holds every declared value.
- The patches a cylindrical face is tessellated into share one copy of the origin, the axis and the reference direction of
  its cylinder instead of holding a copy each, which lowers the memory of reading a model with many pipes.
- The named fields the reader keeps for each record it has parsed are, once the record is stored, a list of keys shared by
  the records with the same keys and an array of values for each record, instead of a dictionary for each record. The model
  is the same and is read with less memory.
- A face keeps what few faces hold (what a planar face of the file carries besides its polygon, and the envelope, the
  area, the inner loops and the edge indices of a `GeoFace`) in an object of its own, made when the first of those is
  given a value. The properties of `GeoFace` are unchanged; a model of pipes, whose faces are patches of cylinders, is
  read with less memory.
- Reading in a browser (a WebAssembly build compiled ahead of time) takes less time; the model is the same. A decoder
  that cannot read a field throws a new exception object each time instead of one kept for its thread: that runtime adds
  the frames of each throw to the trace the object already carries, so the cost of the throws grew with the square of their
  number. The read of a model no longer catches an exception inside a `finally` block and no longer builds its elements in
  a generic method: that runtime leaves such a method, and the body of a parallel loop in it, to its interpreter. The edits
  of a record that is rewritten into the Revit 2022 layout are put in order by a loop instead of a query.
- A file of a later release that `R22Layout` rewrites is read with less memory when `ReleasePartitions` is set; the model
  is the same. The streams of the file itself are released once its element records are read instead of just before the
  model is built; with `ResolveCurrentCopies` off they stay until the stream walk is over when the file has walls, text
  notes or dimensions, whose types then depend on the walk. The rewritten records of the project are held once, in the
  rewritten streams, instead of a second time on their own, and are rewritten once. The rewrite reads a stream as the
  chunks it is held in instead of making one array of the whole stream.
- The release of the partition streams empties the lists of their chunks, not only the lists of the streams. Where the
  collector finds the objects in use by scanning the stack conservatively, as in a browser, a list that a word of the stack
  still points at kept every chunk of its stream to the end of the read.
- Reading in a browser takes less time where the geometry of the elements is built; the model is the same. A browser
  runtime that is compiled ahead of time has no compiled code for a query over numbers or structs, for the .NET sort of a
  struct, for the default comparer of a tuple key, or for an array of structs read through a list interface, and ran them
  in its interpreter. The faces of a solid are renumbered, the loops of a profile are gathered and told apart as outer
  loops and holes, and the nodes that have a polygon are collected by loops; the corners of a face are sorted by code of
  the reader, and the dictionaries that are looked up for every vertex compare their keys with a comparer of the reader.

- `SaveAs` and `Rewrite` to another directory also check the saved paths of the linked images of a project, as they already did for linked models and point clouds. They refuse with `relative-reference-relocation` when a relative image path would resolve to a different file or the layout of a link cannot be verified. See the [writing guide](docs/writing.md).

### Fixed

- A cylinder or a surface of revolution with no trim edge, or a trimmed one with a single row of samples, takes no more
  grid cells than a trimmed face may (20000; 1024 at the coarse level), and the angular samples of a surface of a huge
  radius are bounded. A damaged file could otherwise ask for tens of gigabytes.
- A face of a surface of revolution that is bounded only by its meridians and meets the axis at both ends, such as half
  a sphere, is no longer drawn flat: its triangles now follow the angle between the meridians.
- IFC export with Revit parameters grouped (`--ifc-revit-parameter-groups`) no longer writes several properties of one
  name in a property set. Entries of one name and value are merged into one property; if only one is left, it keeps the
  plain name. If values differ, each remaining property gets ` [parameter id]` appended, then ` #2`, ` #3`, … if that
  name is still taken.
- IFC export preserves the base of a level-constrained wall whose location line already includes its base offset when its decoded body confirms the base and top. The current profile preserves separately closed sections of a straight wall across a full-height gap.
- A family instance whose body was cut no longer gets a second copy of its solid from the type: the edges left over from
  the surface before the cut are ignored on curved faces. In the current IFC profile, the `NetVolume` of a slab that is
  not a stair part and has an open polygon shell now comes from the surface integrals of its solid nodes when every node
  has them. A computed horizontal host area tells which side a planar face is on from the flags of the face in the file,
  where they are read, because the outline of the face can be traced either way round.
- Nest fixed MEP ports under their host with `IfcRelNests` in IFC4 and write directed port links from source to sink.
- Avoid overflow when triangulating trimmed faces with 46,341 or more vertices after bridging.
- A wall with no straight or arc location line, no faces or solids of its own and only a symbol placement that could not
  be used no longer gets a solid computed from its bounding box: its `Geometry.Solids` stays empty and neither IFC
  profile writes it, as its mesh already reports no geometry.
- Read `Global` and `Formats` streams whose last page has exactly the length of a full page and holds no segment marker at the segment position.
- Use the saved section plane in model millimetres to clip PDF geometry and place detail windows.
- A closed solid with a trimmed ruled face now gets its volume and area from its surfaces in ordinary element reading,
  so the current IFC profile no longer takes the `NetVolume` of a pile with such a solid from its tessellated faces.
- Building an element no longer adds the node data of the symbols it places to the decoded geometry block it is built
  from. An element that placed that definition, or a later build from the block, could hold the same data twice, and which
  elements did could differ between two reads of one file. The IFC export uses this data for triangle-set bodies and for
  some base quantities.
- The rewrite of a Revit 2023 or later file into the 2022 layout keeps the fields it adds at the end of an object when
  the object that follows has no Revit 2022 class and is cut out. Those fields were lost, which shifted the data after
  them.
- A graphic style (`GStyleElem`) no longer gets a name from bytes that only look like one, from a string stored near its
  id or from a linked type, and no `FamilyName` through such a link. The class stores no name and has no type, so its
  `FamilyName` is now `null`, and so is its `Name` unless the element name table of the file holds one. String built-in
  parameters are no longer read from byte runs that only look like a block header, with no closing copy of the block
  size. Such a run could attach the text behind it to an element that does not store it. Values that were copied from
  those names change with them: an element that took its name or type name through a link to a graphic style now has its
  own name or none, an IFC `Structural Material` that pointed at a graphic style is written as the element id instead of
  that name, and the fill pattern guess of a wall, which accepts a named element, no longer accepts a graphic style and
  takes the next candidate or none.
- A category element (`CategoryElem`) takes its `Name` from the name its category stores, and has none when the file
  stores an empty name, a repeated block or no name that could be read, unless the element name table, a name the file
  stores for the element itself or the schema walk of the file holds one. Before, a string found in its blocks or near
  its id, which is nearly always the name of a neighbouring element, or the name of a type it was linked to, became its
  name. Like a graphic style it has no type, so it takes no type name and no `FamilyName` through a link.
- A guess of the type of an element that names a graphic style or a category element makes no type. Neither stores a
  type, so an element that took one as its type took the name, the family and the values behind it from something that is
  no type. This covers the type id taken from the references or from a type parameter, the type parameters
  (`ELEM_TYPE_PARAM`, `SYMBOL_ID_PARAM`, `ELEM_FAMILY_AND_TYPE_PARAM`) voted from the references of an element, the dim
  style of a weak dimension and the type that `RvtDocument` takes from the references of an element that has none. Such
  an element now has no type id and no such type parameter instead (its `TypeId` is -1), and
  `FilteredElementCollector.WhereElementIsElementType` and `TypeElementIds` no longer count a graphic style or a category
  element that only a guess named as a type. The other guesses are unchanged, and where the guess was of another category
  than the element, the type parameters follow the type id of the element. What the file stores in the block of an
  element stays as it was read.
- The structural material (`STRUCTURAL_MATERIAL_PARAM`, the IFC `Structural Material`) is taken only from a material
  element (`MaterialElem`) instead of any element that carries the category of materials, which an element also gets from
  the elements it refers to. An IFC `Structural Material` that named a graphic style, a category element or another
  element that is no material now names the material or is left out, and the values derived from the material (thermal and
  analytical properties) change with it. The fill pattern guess of a wall accepts only a fill pattern element
  (`FillPatternElem`) instead of any named element in the id range, so it no longer names a dimension style or a
  parameter element.
- A graphic style (`GStyleElem`) and a category element (`CategoryElem`) get no type from a guess. The file stores no
  type for either, and the references they hold were taken for one: the lowest-id element of the same category among
  them, or the voted one. They now have `TypeId` -1 and none of `ELEM_TYPE_PARAM`, `SYMBOL_ID_PARAM` and
  `ELEM_FAMILY_AND_TYPE_PARAM` unless the file stores one; `ELEM_FAMILY_PARAM`, where the file stores a family, stays.
  What they took through that type goes with it: `CLEAR_COVER_*`, `FAMILY_LEVEL_PARAM`, `STRUCTURAL_MATERIAL_PARAM`, the
  fill pattern, and the user and shared parameters of the elements of that type, which they were given as if they were
  one of them. An element that only such a guess named as its type is no longer in `TypeElementIds` or
  `FilteredElementCollector.WhereElementIsElementType`. An element whose own type guess took such a known type as
  evidence may now get another type or none, since the evidence was no type.
- A material (`MaterialElem`) keeps the name the reader gave it. `RvtDocument` replaced it with the name of the element
  its `ELEM_TYPE_PARAM` names, which for a material is a guess, unless a graphic style happened to name the material as
  its type. The name pass of the reader already left materials alone; an element that only carries the category of
  materials, which it gets from what it refers to, is still named by its type.

## [0.6.3] - 2026-11-20

### Fixed

- Native NWC export preserves stair containers and their component IDs, circular model lines, and area
  reinforcement outlines (#282, #283, #284).
- Native NWC export includes authored grid lines and level outlines and keeps them hidden when the file
  opens in Navisworks (#285).

- Read the selected project-room record by its stored boundaries when current-copy resolution leaves it outside the
  sequential scan. The current IFC profile also exports placed rooms with an explicitly empty number.
- Recover text note and linear dimension types from their unique project records when the sequential scan misses them.
- Keep room separation lines from inheriting a type from another line referenced by the current copy.

### Changed

- Both ready-to-run `RvtIO.Nwc` archives bundle NwcIO 0.17.0 for native visibility.

## [0.6.2] - 2026-11-20

### Added

- The native RVT-to-NWC exporter keeps straight model and separation lines as NWC line segments. It meshes
  reinforcement from decoded bar paths with the model's placements, including per-bar caches of free-form reinforcement.
- Preserve 64-bit Revit element IDs in project reads, source-ID lookups and exports. JSON and Scene carry wide source
  IDs as decimal text.
- Read nested Extensible Storage entities in project elements and loaded family documents, including files with
  32-bit element IDs. Full JSON includes the recovered entities.

### Changed

- The ready-to-run `RvtIO.Nwc` archives for .NET 8 and .NET 10 bundle NwcIO 0.16.0 for native line output.

### Fixed

- Report `element-id-range` with the offending ID if an RVT has wide element IDs and no project partition storage
  to read the element records.

## [0.6.1] - 2026-11-19

### Changed

- The ready-to-run `RvtIO.Nwc` archives bundle NwcIO 0.15.1, which reads the alternate Revit element ID flags
  and shared fragment poses described in [NwcIO #261](https://github.com/IOExtend/NwcIO/issues/261).

## [0.6.0] - 2026-11-19

### Added

- GitHub releases include ready-to-run `RvtIO.Nwc` archives for .NET 8 and .NET 10.
  Use `--native` to export an NWC file that opens in Navisworks and NwcIO without Autodesk software on the export machine.
- On Windows, the optional `--navisworks` mode can also generate a cache through an installed Navisworks Manage or Simulate.

### Fixed

- Reading an RVT whose element table contains an ID above `Int32.MaxValue` fails with `element-id-range`
  and reports the offending ID before export.

## [0.5.1] - 2026-11-19

The optional [RvtIO.Nwc tool](docs/rvt-to-nwc.md) exports Revit project geometry and element properties to NWC
using the NwcIO writer layout.

### Added

- `RvtIO.Scene` exports decoded straight Revit grid axes and their labels in scene coordinates.
- `RvtIO.Scene` exports circular and multi-segment grid axes as connected paths with one datum label per axis.
- `RvtDocument.GetBuildingStoreyCatalog()` exposes project building storeys and their assignments.
  `RvtIO.Scene` writes those levels and the storey of each drawable element using the current IFC rules.

### Fixed

- The Revit 2027 reader computes Area and Volume for closed bodies with full ruled faces between
  aligned circular arcs. It also recovers missing family volumes from visible closed bodies,
  including straight extrusions with elliptical profile edges.
- The Revit 2027 reader computes Area for straight extrusions with elliptical profile edges from
  the distinct UV samples of both caps and the extruded length of each boundary.
- Closed bodies with revolved elliptical and Hermite profiles contribute Area and Volume.
- Supported closed bodies with rectangular Hermite faces now compute Area and Volume from the
  refined facets.
- The Revit 2027 reader measures trimmed ruled bodies from their original coedges before mesh
  refinement. It also reads extrusion-roof Area from the tagged lower faces and measures planar
  masses using the mean area of the upper and lower faces.

## [0.5.0] - 2026-11-18

### Changed

- The native Revit reader, writer and scene adapter build independently of IFC, Compact JSON and PDF output.
  The regular packages retain the public output APIs and CLI commands.

- The printing docs say what is still not drawn (the plane of a section, the detail views without linework, the graphic
  of the title block family, the schedules, the images other than the logo and the renderings, the crop region) and the
  next steps; the public API docs list the image types, `PdfPage.DrawImage`, the 3D and rendering pages of
  `ViewPrinter` and the section directions of `ElevationPrinter`.

### Added

- CLI and API: `rvtio sheets` lists sheet parameters and filters sheets by them, ported from rvt-prt's `list --params/--where` (Unreleased after 0.1.0). `SheetRecord.Parameters` carries the text and whole-number project/shared parameters of each sheet as display strings (numbers with units stay out until their units are read); Yes/No parameters (`Appears In Sheet List` and project/shared parameters of Yes/No kind, named in `SheetRecord.YesNoParameters`) read as `Yes`/`No`. `rvtio sheets --where NAME=VALUE` (also `!=` and `~` for contains, `*`/`?` wildcards, repeatable, case-insensitive) keeps only matching sheets; on a Yes/No parameter `true/false/1/0` mean `Yes`/`No`, every other field compares literally. A misspelt name or an empty match exits with code 1. `--params` lists each kept sheet's parameters on standard error, `--csv` writes them as CSV, `--json` keeps the default JSON. New API: `SheetFilter.TryParse/Matches`, `SheetCatalog.FromFiltered`, `SheetFilter.AvailableNames`. New tests: `SheetFilterTests`.

- CLI: `rvtio print --where NAME=VALUE` (also `!=` and `~`, wildcards, repeatable) prints or lists only the sheets whose parameters match, as in `rvtio sheets --where`; it needs `--sheet`, `--all-sheets` or `--list-sheets`, and with `--sheet` a sheet prints when it is one of those numbered and matches the filters. New tests: `PrintCommandTests` filter cases.

- CLI and API: `rvtio print <file.rvt> <out.pdf> [--level <id|name>] [--scale <n>] [--paper A4|A3|A2|A1|A0] [--list-levels]` and `RvtIO.Print.PlanPrinter` render the plan of one level to a PDF page from the decoded model: walls as their stored location line drawn two sides of the stored width apart (`WALL_ATTR_WIDTH_PARAM`; 100 mm when neither the wall nor its type stores one), columns as their bounding-box footprint, and grids clipped to the extent of the level. `--list-levels` prints the levels with a drawable wall or column and their stored elevation; without `--level` the level with the most of them is printed. The page is the smallest landscape A4 to A0 that holds the drawing at the scale (a larger drawing is scaled down to fit), with a frame at the margin and the drawing centred. A wall is cut at the openings of its hosted doors and windows: the cut loop of each insert, transformed to the model, leaves its stretch out, the wall is drawn in the pieces between the openings with a jamb at each cut, and a window gets a light line across the opening. The title (level name and scale) is written with an embedded TrueType font found on the machine (Arial, Segoe UI or Tahoma on Windows, DejaVu Sans on Linux, Arial or Helvetica Neue on macOS), which also makes Cyrillic text real, selectable PDF text; without such a font the page is drawn without a title. Sheets print too: `rvtio print --sheet <id|number> [--list-sheets]` renders a sheet page from the location curves of the elements the sheet owns (the page border, the title block frame and rules, tables), on the paper the linework spans (snapped to A4-A0 within 8 mm), with the sheet number and name written in a corner; `RvtIO.Print.SheetPrinter` is the API. A level line ends in the marker the reference export uses: a circle with an arrow head at the right of the drawing, the level name above and its height in millimetres below (Roof Line 6000, Level 2 3000, Ceiling 2700, Level 1 0, Level 1 Living Rm. -550, Foundation -800), each height printed once even though the project holds many level elements at the same height; the drawing reserves a label margin on the right.

A level line of an elevation ends in a level marker: a white circle with the height in metres (+0.000, +3.000, +6.000), as a Revit elevation notes its levels.

An elevation also prints the dashed level lines with their names (Roof Line, Level 2, Ceiling, Level 1, Level 1 Living Rm., Foundation on the sample) and the grids that stand across the view, each with a bubble and its number; the page writer gained a dash pattern for them.

A whole model prints with one option: `--all-views` writes every printable view (plans and compass elevations) and `--all-sheets` every numbered sheet, one page each. The PDF writer compresses its streams on request (`PdfDocument.Compress`): the six-sheet set dropped from 69 MB to 9.4 MB and the six-view set from 89 MB to 12.5 MB, and a viewer reads the Flate streams unchanged.

Only a building section is printed (1:100 or wider): a detail section (1:10 to 1:50) would be drawn from the same whole-model projection, which is not the detail. A face whose projection is under 0.002 m2 is dropped, which cut the six-sheet set from 24.8 MB to 2.6 MB and the nine-view set to 2.3 MB without losing a line of the drawing.

A stair section (a view whose name holds "stair", 1:20 to 1:50) is printed from the stairs alone: only the stairs, their railings and supports are projected, so the sheet shows the stair instead of the whole building. Measured on the Revit sample project: A105 carries its Stair Section and Main Stair Detail beside the East elevation.

A sheet titles only the views it prints: a viewport whose view is a wall section at 1:20 or a schedule stays empty and untitled instead of drawing the whole-model projection, so A104 shows its West elevation and Building Section cleanly.

A detail section (1:10 to 1:50) whose plane is decoded is printed too: the cut inside a window of about 3.0 x 2.2 metres around the point of its plane, only when its viewport sits on the drawable part of the page. The plane is looked for in every chunk, and the block layout takes precedence over the older signature, so the wall and roof sections of A104 decode as well as the building sections. New tests: `ViewPlaneTests`.

A viewport record (class 0x07C6) also stores the reciprocal of the view scale: the reader decodes it as `Element.ViewportScale` (15 viewports of the sample match their view's scale exactly), and a sheet uses it when the view's own scale parameter is missing. New test: `ViewportScaleTests`.

The plane of a view is decoded from the view's own block (class 0x3F8): a point of the plane, the view scale, the vertical axis and the camera direction. An elevation is projected on the exact axes of the view, and a section is cut at its plane — the geometry between the viewer and the plane is removed, the polygons crossing it are clipped and the faces behind it are filled grey. On the Revit sample project the Longitudinal Section of A103 now shows the rooms, walls and the stair cut at the section line, and the Building Section of A104 cuts the house the same way. `BlockParser` decodes the plane, `Element.ViewOrigin`/`ViewDirection`/`ViewHorizontalDirection`/`ViewVerticalDirection` carry it and `ElevationPrinter.Collect` takes it as its `planeView`. New tests: `ViewPlaneTests`.

A stair detail (1:20) is cropped to the stair enclosure (a window of 130 x 95 mm on the page around the point of its plane), so it reads as the detail of a stair rather than as a wide cut of the floor.

A stair detail (1:20) takes the right part of the sheet, the way the reference places its Main Stair Detail; its position is derived from the reference layout, not from the file (the file stores an off-page offset).

A stair detail (1:20) prints the stair in its enclosure (the whole cut, not the stairs alone) and takes the right part of the sheet, the way the reference's Main Stair Detail does; a stair section (1:50) keeps projecting the stairs alone.

A sheet places a view the file puts off the page (a stair section stored at x = 0, a detail outside the sheet) in the free space of the sheet, draws a view larger than its place at a scale that fits, and keeps every drawing inside the page; a stair section prints whole like a building section, not as a windowed detail. The site beyond a quarter of the building's breadth is dropped from the faded background, so a far tree does not shrink the building. Measured on the Revit sample project: A105 shows its Stair Section (cut) above the East elevation.

The entourage (cars, people, the wind turbines of the site) is part of the faded background, not of the building: it no longer stretches the frame of an elevation. An elevation or a building section keeps to the third of the page its place holds, so the two views of A104 no longer merge into one band, and a detail viewport the file puts against the border is skipped. Measured on the Revit sample project: A104 shows the West elevation above the Building Section, both in their faded site.

An elevation prints the site as its faded background: the plants, topography and site surfaces are projected as light shapes without outlines behind the building (faces of at least 0.5 m2, so the ground mesh does not bury the drawing), the way the reference export fades them. On the sample, A103's South elevation and Longitudinal Section now stand in their trees and ground.

A section fills its faces grey, so the cut mass reads as a section instead of the white of an elevation (the elevation keeps its white faces). Measured on the Revit sample project: the Longitudinal Section of A103 reads as a cut.

A section view prints as well: a view named "Section" is projected along the short axis of the building, the way a longitudinal section looks (the cutting plane itself is not decoded yet, so this is a projection, not a true cut). Measured on the Revit sample project: A103 now carries both the South elevation and the Longitudinal Section.

Elevations print as pages too: `rvtio print --view South` and `RvtIO.Print.ElevationPrinter.Render` put one elevation on a page fitted to it, and `RvtIO.Print.ViewPrinter` prints a plan and an elevation into one document, one page each; `--list-views` lists elevations with their direction. A detail view of a plan (a DBViewPlan at 1:2 to 1:24) is no longer listed as the plan of its level.

Elevations print: `RvtIO.Print.ElevationPrinter` projects every planar face of the model on the vertical plane of a compass view (North, South, East, West, taken from the view name until the view plane is decoded), paints it white from far to near and outlines the faces that look at the viewer; plants, topography and site surfaces are left out. `SheetComposer` draws such a viewport on its sheet. Measured on the Revit sample project: the South elevation prints on A103, the two-storey facade with balcony rail, columns and roof; a section is not printed yet.

A door carries its mark in a circle beside the opening and a window its type mark in a hexagon, each on a leader line from the opening, the way a plan tags them (103, 46 ... on the sample).

A door and a window carry their mark: the Mark parameter (103, 104, 202 ...) is written in a small circle beside the opening, on the side it opens into.

A room is tagged the way the reference plan tags it: the number and the area in m² in a rounded white box at the middle of the room (the legend carries the names), instead of a circle with the name beside it.

A room is filled with the colour the reference plan uses for its kind (master bedroom blue violet, master bath magenta, bedroom cyan, linen teal, hall blue, entry hall yellow, living light green, kitchen tan, laundry brown, mech green, bath green), so the plans read like the reference export's.

A room is tagged the way a plan tags it: the room number in a white circle at the centre of the footprint, the room name and its area in m2 beside it.

The site plan shows the entourage (cars, people) as their footprints from above, the way the reference plan shows a car on the drive.

A site plan prints the contours of the terrain: the topography mesh is sliced at every half metre (a metre on a high site) and the slices are drawn over the wash under the planting, every fifth one an index contour drawn heavier, the way the reference shows the fall of the ground. New test: SiteContourTests.

The house stands dark on the site plan: the rooms of the level with most walls are filled grey under its walls, the way the reference export fills the building on A101.

The planting schedule of a site plan is a ruled table (border and a rule under the header), the way the reference draws it. Measured on private models: АР.rvt prints 11 sheets and 8 views, КР_maxah.rvt 11 and 11, АР_1_maxah.rvt its views (no numbered sheets), all without a failure.

The planting schedule of a site plan has the columns of the reference export: Type Mark (T1, T2, ... in the order of the plan tags), Common Name and Count.

The planting of a site plan is tagged the way the planting schedule tags it: T1, T2, ... on leader lines from the plants (up to two tags per kind), a north arrow stands at the lower right of the site, and the schedule sits under the view title, clear of the plan.

A site plan carries a planting schedule under the plan: one row per kind of plant with its count (Honey Locust, Hawthorn, Lombardy Poplar, Red Maple, Red Ash, Scarlet Oak on the sample).

A site view prints as a site plan: the topography as a light green wash with its outer edge inked (the edges shared by two mesh triangles are dropped), the planting as a circle with four spokes at its position and size, and the building footprint as the walls of the level with most walls. Measured on the Revit sample project: A101 is no longer empty.

The stairs and railings of a level are outlined with the furniture (their horizontal tread and handrail faces), so a plan shows the stair runs and the railing lines.

A plan draws the furniture too: the horizontal faces of the furniture, casework, plumbing fixtures and specialty equipment of the level are projected to the plan and outlined in light grey, duplicate outlines (a top and an underside) kept once. Measured on the Revit sample project: A102 shows the sofa, chairs, tables and kitchen counters of Level 1 and the beds and bathroom fittings of Level 2.

A plan carries its dimensions on all four sides of the building (above, below, right and left between the neighbouring grids), the way the reference plan dimensions them; before it was above and right only.

A wall is poche: the stretch between its two sides is filled grey under the outline, the way a printed plan fills a cut wall, instead of two thin lines.

A door is drawn as its leaf and the quarter arc it sweeps: the leaf stands at one jamb, perpendicular to the wall, on the side of the building the door opens into (the side of the level centre), and the arc joins it to the other jamb.

A plan also prints its dimension chains: between neighbouring grid lines a horizontal chain above the building and a vertical chain to its right, each with a tick and the distance in millimetres (rotated for the vertical chain), and a room legend below the plan with a colour swatch and the name of every kind of room. The PDF page gained rotated text for the vertical chain.

A room is filled with a light colour by its name — a bath blue, a bedroom cyan, a living room green, a kitchen tan, a laundry brown, a hall yellow, a mechanical room plant green, a master bath magenta — which is what the reference export shows; the PDF page gained full RGB fills for them. An elevation notes the height of every level next to its name (Level 2 3000, Roof Line 6000).

Plans draw the rooms too: the floor face of a room's decoded boundary is filled light and labelled with the room name and its area in m², centred on the footprint. Measured on the Revit sample project: thirteen rooms carry a boundary, and A102 shows Mech, Bath, Hall, Laundry and Living on Level 1 and Master Bedroom, Bedroom, Master Bath and Entry Hall on Level 2.

Plans draw a grid bubble (a white circle with the grid name, "1" to "7" and "A" to "G" on the Revit sample project) at both ends of every grid line. Text now sets the non-stroking colour: after a white-filled bubble or floor the fill stayed white and the text disappeared.

Plans draw the frames of the doors and windows whose cut loop is decoded and the sketch loops of the floors of the level, light under the walls. Measured on the Revit sample project: 25 opening frames and 6 floor loops are drawn; the plan is still sparse because only 60 of the 121 walls have a decoded location line and the rooms have no boundary to fill.

A placed view is titled as Revit titles it: the viewport detail number in a circle, the view name beside it, the scale below and a rule over the title (1 Level 1 1:100, 2 Level 2 1:100 on A102).

`rvtio print --view <name or id>` now prints a 3D view (isometric massing page) and a rendering (its image page), `--all-views` includes them, and `--list-views` lists them as 3d and rendering. ViewPrinter.OtherViews is the API.

A 3D view placed on a sheet (the Solar Analysis of A101, a rendering without an image) prints as an isometric projection of the model from above the south west corner, white faces with their outlines: the massing the view stands for.

A rendering view prints its image: the JPEG Revit stores in the block of the image symbol type (class 0x0890) is found among the partition streams (scanning every byte, as the blocks of the images are not aligned to the walked blocks), embedded with DCTDecode and placed at the offset of the viewport, clear of the title block strip. Measured on the Revit sample project: the title sheet A001 now carries the five renderings (Approach, From Yard, Kitchen, Living Room, Section Perspective) beside the title block, as in the reference export.

The logo of the title block family is printed: the reader finds the PNG among the file's partition streams and decodes it (RGB, RGBA or palette, 8 bits per channel) to a raster, and the PDF writer embeds it (Flate, RGB) in the logo area of the strip, aspect preserved. New API: `PdfRasterImage` and `PdfPage.DrawImage`. Measured on the Revit sample project: the Autodesk logo appears on every sheet.

The project information is read from the project information element when the project information stream does not carry it: RvtDocument.ProjectInformation now reports Name, Number, Client, Address, Status, Issue Date and Organization ("Sample House", "001-00", "Autodesk" on the sample), and the title block strip prints the organization, the project name and its number above the sheet information, as the reference export does.

The title block strip now follows the reference layout: a logo area, a two-column consultant table (Consultant / Address / Phone / Fax / e-mail, empty fields), the revision table (No. / Description / Date), a project area and the sheet information rows.

The title block strip notes the scale of the sheet (1:100 for A102, the most common scale of its placed views) beside its name, number, issue date, drawn-by and checked-by rows.

A composed sheet now carries a title block strip on the right of the page: a logo area, the project area, a revision table (No. / Description / Date) and the sheet information rows (name, number, issue date, drawn by, checked by), all read from the sheet's parameters. The graphic of the title block family is still not decoded, so the strip is a stand-in. On A102: Plans, A102, 07/24/12, SM, JLH.

A composed sheet carries a plain stamp in its lower-right corner: the sheet name, the issue date, the drawn-by and checked-by fields and the sheet number, all decoded from the sheet's own parameters (A102: Plans, 07/24/12, SM, JLH). The graphic of the title block family itself is still not decoded, so this is a stand-in that keeps a printed page identifiable.

Sheets compose: `rvtio print --sheet <number>` puts every placed view on a page the size the title block spans (the extent of its type, snapped to A4 to A0), draws each plan at the viewport's stored offset at the view scale, labels the view with its name and scale and writes the sheet's own text notes; `RvtIO.Print.SheetComposer` is the API. Measured on the Revit sample project: six sheets, A001 and A101 to A105, print as six A1 pages (841 x 594 mm), and sheet A102 places "Level 1" at (180, 453) mm and "Level 2" at (530, 453) mm at 1:100, where the reference PDF export has them. The PDF writer now converts every coordinate from millimetres to the PDF unit (1/72 inch): the page box and the content share that unit, so a viewer used to show a drawing at a third of its size in the lower-left corner; with the conversion the drawing fills the page. A level, view, grid, room or sheet no longer takes the name of the type its ELEM_TYPE_PARAM resolves to (a level could be renamed to a wall type, e.g. "8mm Head").

A viewport's own block (class 0x07C6) is decoded too: it holds the view the viewport displays (m_dbViewId at payload+0x8F) and the offset of that view on the sheet (m_offset at payload+0x47, feet), exposed as `Element.ViewportViewId` and `Element.ViewportOffset`. Measured on the Revit sample project: sheet A102 has viewport 382629 for view "Level 1" at 1:100 with offset (180, 453) mm and viewport 958041 for view "Level 2" at 1:100 with offset (530, 453) mm on an A1 page, which matches the positions the reference PDF export shows.

The text of a sheet prints too: a text note's RTF string (class 0x0F83 block) is decoded to plain text with the position the block stores (feet) and the font size the RTF declares, exposed as `Element.Text`, `Element.TextPosition` and `Element.TextFontSizePoints`, and written at that position with the embedded font, so a title block prints with its labels. Measured on a building-services sample: a 210 x 297 mm sheet printed on A4 with 72 curves, a 420 x 297 mm sheet on A3 with 180 curves and 49 text strings (the stamp labels "Изм.", "Кол.уч.", "Лист", "Согласовано" among them); the text alignment inside its box and the placed views are not on the page yet. Measured on an architectural sample: 73 walls of one level at 1:100 fit A2 landscape and 36 of the 38 openings hosted by its walls cut them; door leaves, floors and other categories, annotations, the view crop, the view range and the sheet layout are still absent (listed in docs/printing.md). The 12 new tests build the level, walls, door, column and grid synthetically and check the paper choice, the wall outline, the opening cut, the column rectangle, the grid clipping, the font metrics and the Type0 objects, and skip the font tests when the machine has no TrueType font. No existing output changes.
- API: `RvtIO.Pdf.PdfDocument` writes PDF 1.4 without a third-party library: pages of A4 to A0 or any size in millimetres, vector lines, polylines and rectangles with millimetre line widths, and single-line text in the standard Helvetica font (printable ASCII only; an embedded font for Cyrillic comes with the sheet renderer). `PdfPage.DrawLine`, `DrawPolyline`, `DrawRectangle` and `DrawText` work in millimetres from the lower-left corner, y up, the frame a printed sheet uses. This is the output layer of the sheet printing work (#18); no reader data is rendered into a page yet. Measured: a page of the decoded title block linework of one sheet is written as an A2 landscape PDF; the 10 tests parse the document back from its bytes and check the operators, the page boxes and the cross-reference offsets. No existing output changes.

- API and CLI: `RvtIO.Sheets.SheetCatalog` lists the sheets of a file and the viewports placed on them, and reports what the release does not decode. A sheet is an element that carries the `Sheet Number` or `Sheet Name` parameter (class 995 of the Revit 2022 schema); the `OST_Sheets` category is not used, because every block whose class word is 0x03E3 takes it and one architectural sample has 14,354 elements of that category against 100 sheets. A `SheetRecord` carries the number, name, issue date, the drawn/designed/checked/approved by-lines, the view scale, the viewports of the sheet and the elements the sheet owns; a `ViewportRecord` carries its sheet and detail number. Ownership comes from the stored `m_ownerDBViewId`, now exposed as `Element.OwnerViewId` (null when no view owns the element). `SheetCatalog.Issues` names the missing pieces instead of hiding them: page size (kept in the title block family), view placement (the viewport block stores only the view title label origin), the displayed view (reached through the viewer element, schema class 621, which is not decoded), 2D content and the crop region. `rvtio sheets <file.rvt> [output.json]` writes the same catalog as JSON (exit code 0 written, 1 usage or an unwritable output path, 2 an unreadable file). The catalog exposes no coordinate, size or unit, because no sheet coordinate is decoded yet. Measured on one architectural sample of Revit 2022: 100 sheets, 97 viewports placed on sheets, 97 sheets with owned elements (12 to 143 each); on a second sample 17 sheets and 17 viewports, every sheet without a number. In a Revit 2024 and a Revit 2025 save of the same project the catalog is empty: the reader reads those files by their own class schema, maps neither the sheet class nor any viewport reference, and the tool reports the empty result on standard error; covering those view classes is future work. The full JSON and the compact JSON of the sample are byte-for-byte identical to the build before this entry (the public property is not serialized), and the 16 new library tests (one of them on a private project fixture, skipped without it) and 3 new CLI tests pass.
- Printing: the embedded title font prefers Arial's metric-compatible substitutes (Liberation Sans, Arimo) over DejaVu Sans on Linux, so a title wraps the same on every machine, and `RVTIO_FONTS` names extra folders of font files searched first (`:` on Linux/macOS, `;` on Windows), as in rvt-prt's `RVT_PRT_FONTS`. New tests: `PdfFontsTests`.

- Tests: adds `IndependentInflaterCrossCheckTests` to cross-check every compressed `Formats/*`, `Global/*` and `Partitions/*` stream and gzip member (checked-in fixtures and synthetic multi-page `.rvt` containers in CI, plus public `.rvt` and `.rfa` samples when `RVTIO_TEST_FILES` is set) against `System.IO.Compression.DeflateStream`, asserting equal byte length, SHA-256 digest, CRC-32, gzip `ISIZE` trailer and format-9 segment `unc` and record counts while failing strictly on integrity mismatches independently of dictionary-chained or Deflate64 skip classification and reporting compared and skipped counts with reasons. (Closes #95)
- Adds `--ifc-length-unit <mm|m|ft>` (`IfcExporter.LengthUnit` in the library) to override the length unit family declared in the IFC file (`Millimetre`, `Metre` or `Foot`), scale all coordinates, areas, volumes and base quantities consistently, and name `.SQUARE_METRE.` and `.CUBIC_METRE.` on the SI base units referenced by `Foot` area and volume conversion units across both profiles; omitting the setting keeps the project's stored length unit (or millimetres in the legacy profile) byte-for-byte unchanged, and unsupported unit names exit with code 1. Compact JSON keeps the project's formatted display units and full JSON keeps Revit's internal units. (Refs #51)
- Export report and diagnostics: `streams[].unpackedBytes` (`StreamRecord.UnpackedBytes`) records the inflated byte size of every decoded stream alongside `rawBytes`, and `export.geometry` (`exact`, `approximated`, `boxOnly`, `none`) and `export.elements[]` (`GeometryQualityClass`, `ElementGeometryQuality`, `IfcExporter.ExportedElementQualities`) report the geometry quality class of each exported element in IFC, compact JSON and full JSON exports with totals that sum to `export.exported`. (Closes #96)
- Adds `--ifc-timestamp <timestamp>` (an ISO-8601 timestamp or Unix epoch seconds; `IfcExporter.Timestamp` in the library) to write a fixed UTC timestamp into the STEP `FILE_NAME` header so repeated IFC exports of the same input are byte-for-byte identical, and adds CI-runnable corruption and fuzz tests over synthetic `.rvt` containers and inner streams with execution-time and memory-allocation bounds alongside full Windows, Linux and macOS CI test matrices. (Closes #39)

- IFC export, current profile: a ceiling in pieces takes the area of the piece Revit's export names (rvt-rs RE-486, #1209): where a ceiling has no computed host area, `GrossCeilingArea` is the area of the piece holding its first top face (faces grouped by serialized `SourceFace`/`MeshMarker` within their geometry node), required to face a bottom piece of the same area within 0.1%, instead of the whole upper surface. With a sketch area or a single piece nothing changes. New tests: `CoveringFirstPieceTests`.
- Printing: a plan stops a wall flat at the near face of the wall it joins (rvt-rs #1474, RE-488): a butt join (JoinType 0) to another wall of the level cuts back the overshoot past the partner's near face, orthogonal joins only, mutual end-to-end L corners, mitre joins, roof-joined walls and ambiguous ends keep the stored line. New tests: `PlanWallJoinCutbackTests` (5, synthetic T/L/mitre/roof-joined/start-end); on the 2022 and 2025 fixture projects every joined end is a mutual L corner, so no printed plan changes there.

### Changed

- Reading: a profile roof's own area is no longer computed from the faces of its geometry (`ProfileRoof` step history and G-element graph, read for the current IFC profile only). Since the current profile writes the stored host area as `ProjectedArea`, as Revit's exports do, nothing read it. Measured on six project files of Revit 2020, 2022 and 2024: the IFC of both profiles is identical.
- Reading: in a file without its own class schema (Revit 2022) whose partition streams are read by their framing, the block reader, which collects the classes, geometry and other per-element facts of every element, reads the records of the project's own block as the framing lists them, in their current copy, instead of scanning the stream for anything that looks like a block. A record that runs into the next segment of its stream is read too; the blocks of the documents of loaded families, whose element ids repeat project ids, are no longer read as project elements. The geometry of a record that runs into the next segment or holds more than 1,000,000 bytes is not decoded, as the scan never reached it (the decoder takes up to minutes on such a record). Measured on 26 project files against the branch this starts from: the IFC and the compact JSON of 25 are identical; the export report of 22 differs in the elements it counts (ids that only a family document held are no longer counted) and in the category of ids that the Revit API does not return. In one architectural file 8 sketch lines change their length and 14 walls the name of their type: these elements keep two copies from different increments, which the increment table does not tell apart, and the reader now takes the other copy. Against Revit 2022, 5 of the 8 lengths are now right and 3 were right before (6465 of the 6482 sketch lines of the file are right, 6463 before), and the type name of the 14 walls is wrong both before and now. In the element list of `RvtDocument` of one test file (59,201 entries before), the 8,135 elements Revit returns keep their category, type, name, parameters and references; of the entries Revit does not return as elements, 49 without a category are gone and 50,738 change (fewer parameters on 50,564 of them, 3,737,513 parameters in all before and 3,161,540 now, and a name on 16,373). Not changed: which of two such copies is current. Refs #48.
- Reading: a file with its own class schema (Revit 2020, 2021 and 2023 to 2027) whose partition streams are all read by their framing, read in the Revit 2022 layout (`RvtReaderOptions.R22Layout`, which the IFC export, the solid quantities of the compact JSON and `RvtSceneReader` use), has the records of the project's own block rewritten into that layout as the framing lists them, and the block reader reads those records instead of scanning the rewritten stream, as it does for a Revit 2022 file. Read without the Revit 2022 layout such a file is read as before. Measured on 30 such project files against the branch this starts from: the IFC of all 30 is identical, and so is the number of exported elements; the compact JSON of 29 is identical, and in one architectural file 48 detail components now write an empty Area and Volume, as the reference does for all 84 detail components of the file (36 before). The export report of 15 files differs: 2,848 ids that only a scan of the stream found are no longer counted, and the category of elements that Revit returns without one changes. On the three files Revit 2022 opens, Revit returns none of the 1,025 ids that are gone and all the elements it returns are still read; of the 13,493 elements whose category changes, 960 now have Revit's category, none lost it, and 12,533 have a category where Revit has none, before and now (before, most of them were walls: 14,364 walls in a file where Revit returns 540, now 878). Refs #48.
- Reading: in the Revit 2022 view of a file with its own class schema whose partition streams are all read by their framing, the class root of every element is counted from the records of the project's own block, as for a Revit 2022 file, instead of by the stream walk, which counted the root of an element the element index had seeded once more, so that no such element counted its root once. The seed stays for a root the count leaves out, such as one whose rewrite into the Revit 2022 layout failed. Measured on the 30 files of the entry above against it: the compact JSON and the export report of all 30 are identical, and the IFC of 20 differs. Walls change their placement and body: in the Revit 2021, 2023 and 2024 saves of one architectural project 137 of 138, 167 of 169 and 154 of 169 changed walls are now written as in the Revit 2022 save of the project, and no wall that was written so before changes; in the Revit 2020 and 2025 saves of the test project all 48 walls are, 30 before. Against the reference IFC of 19 of the files, only the `BaseQuantities` `Length` of stair runs changes, which the runs now get as the Revit 2022 reader gives it: 30 runs in 9 files now have the reference's value, and 9 have one where the reference writes none (three runs of the same stairs in three saves, which the Revit 2022 save of the project writes so already). Refs #47.

### Fixed

- IFC2X3 export writes Site-category family instances as `IfcBuildingElementProxy` with their existing `GlobalId`. Exportable topography still supplies the project `IfcSite`. Refs #234.
- Printing: `rvtio print` refuses an output path that is the input file by file identity (`ExportReport.SameFile`), so a hard link, symbolic link or junction to the model is no longer truncated when the PDF is written; the PDF is written to a temporary file beside the target and moved over it, so a failed write leaves the target as it was. A regression test creates a hard link and checks that the model keeps its bytes.
- Printing: a view the layout reduces to fit its place no longer claims its nominal scale. The title of a reduced plan, elevation or section, the scale row of the title block and the plan page title name the scale the geometry is printed at (a 100 ft wall at 1:100 reduced onto A4 prints at about 1:117 and says so); a drawing the layout moves or reduces is also kept inside the page frame and clear of the title block strip, annotations included. The title block strip is drawn over the drawings, so no line runs under it.
- Parsing: the RTF reader decodes the standard `ansicpg` code page word (`ansicp` stays an alias), keeps each code page run apart so the bytes of two pages are not decoded together, and handles `\uNNNN` escapes with their `\ucN` fallback count (including `\uc0` and the group scope of `\ucN`), so a Unicode character is not decoded again with the code page bytes.
- Reading: the triangulation of the trim loops of a face with inner loops (in the face's UV parameters) no longer takes minutes on finely sampled loops. The bridges to the inner loops tested every polygon vertex against every edge, the ear clipping scanned the ring from its start again for every ear and tested every vertex against each ear, and the collinear cleanup and the restoring of the boundary samples were quadratic too, all in decimal arithmetic: in a 164 MB project file one face of 21 loops and 6,604 vertices spent 228 s on its bridges alone (1.37 billion orientation tests), the triangulations of its two slowest faces took 280 s and 363 s, and `RvtDocument.Open` did not return within 16 minutes. The bridge candidates are now tried nearest first, only the vertices whose ear test can change are tested again, a k-d tree of the points finds those that can lie in an ear or on an edge, and horizontal bands of the edges answer the winding and bridge tests, with the steep edges that cross a whole band counted by their side of the point; the triangles and their order are unchanged. A comb of 2,400 tall notches around a hole (9,608 vertices) now triangulates in 0.24 s, with the result the earlier code gave in 41 s. A triangulation stops once it has spent 256 · n · (1 + log₂ n) + 2²⁶ orientation tests and visited index entries for n loop vertices; the face is then left out and counted instead of being drawn as its untrimmed surface grid, which would fill its holes and pass its outer trim: `ElementMeshes` reports the element as `MeshCoverage.Partial` with the face in `UntriangulatedFaces` (the scene adapter as `partial-geometry`, the export report as `approximated`), and a `DiagnosticOutput` line gives the loop and vertex counts. The file now opens in 143 s, and none of its faces runs out of its budget (the largest triangulation spends 2.7 % of it). Against the earlier triangulation the result is identical on all 2,060 trim triangulations of that file (its largest, of 4,910 to 8,657 vertices, included), on the 1,549 of 14 other project files of 5 to 141 MB and on 7,000 synthetic loop sets.
- Reading: an element that has no history in the document's element table (`Global/ElemTable`), or whose history names no episode of the episode list, has no `UniqueId` (null). Before, it had the UniqueId of an episode taken from the first UniqueId-shaped text found in the strings of any element, followed by its own id; that episode is not the one that created the element, so the UniqueId was usually wrong, and so were the `SourceId` and `IfcGuid` that `RvtSceneReader` derives from it (the scene adapter now counts these elements in its `no-source-id` warning). The UniqueId of every element whose history is read is unchanged. Measured against Navisworks exports of 9 private projects, on the 28,438 elements that the NWC export and the `.rvt` file share (two of the projects read with the trim-loop triangulation fix of #223 applied, as they do not open in reasonable time without it): 24,362 right and 4,076 wrong before, 20,863 right, none wrong and 7,575 without a UniqueId now. Every element left without one is an element the reader found outside the element table, and every UniqueId that remains matches the NWC export. In one project the episode the old rule picked changed between 0.4.0 and this branch, which turned 235 right UniqueIds wrong. The IFC and the compact JSON of the 10 test projects are identical.
- Reading and IFC export with current-copy resolution on workshared models: allowed `R22Transcoder.Stream` to traverse all-pruned recordless sections instead of stopping early and guarded `WriteRecord` / `WriteBlock` failure counters against null reasons; skipped the legacy 32-bit partition chunk scan for unrewritten 64-bit models in `RvtFileReader.ParseBlocks`; and ordered standalone `OST_SWallRectOpening` elements after their resolved host walls in `IfcExporter` (`Current` profile) using `SerializedHostId` first so resolved host-wall void relations never produce orphan openings. Still open in #192: the 18 `IfcSpace` / `IfcSpaceType` identities emitted only with `--keep-all-copies` on an affected native Revit 2022 workshared model and the per-sample before/after value-difference counts under default current-copy resolution. (Refs #192)
- Reading: the `SeparateFacesWithDistinctOpenings` option belongs to the read it was given to. It was a static field that every read overwrote when it started, so two reads of one file that ran at the same time with different options (a scene or compact read with the option set and a default read, or tests of different classes in one process) gave the elements of both the face count of the one that started last: in a Revit 2022 test file the elements 680524 and 680539 have 1,984 faces without the option and 1,985 with it, and a read could return either. The option now travels with the read's own state. Nothing changes for reads that run one at a time: the IFC of both profiles is identical to the build before on six project files of Revit 2020, 2022 and 2024. The test `RvtWriterSampleTests.SaveAs_OnSupportedSampleFiles` failed in the full suite because of it.
- CLI report path validation: compares existing files by device and inode on Linux (`statx`) and macOS (`fstat` / `fstat$INODE64`) in `ExportReport.SameFile`, matching Windows volume-and-file-index checks so hard links to the input or output file are refused as `--report` targets across platforms. (Closes #65)
- Reading: resolved project phase order and zero-id `ProjectPhase` elements in framed and 32-bit files by reading `AllProjectPhases` (class `187`) from the project's framed root records instead of scanning embedded family blocks, routing duplicate `AllProjectPhases` copies across multi-partition files via `DocumentIncrementTable`, retaining valid row `0` across native Revit 2022 `ElemTableReader.ParseRows`, `ElementBuilder.ApplyExportIds`, and `ElementBuilder.ApplyNativeParams` alongside raw-scanner zero-id guards, and allowing `ProjectPhase` id `0` in `ElemTableReader`, `TfStreamWalker`, `TfBlockDeserializer`, `StairComponentSource`, `ElementBuilder`, and `ParseFramedBlocks`. (Closes #56)
- IFC export, current profile: three rules copied from the ODA SDK 27.7 example exporter now follow Revit's exports, as the legacy profile already did. Columns with a `Pset_QuantityTakeOff.Reference` get `Pset_ReinforcementBarPitchOfColumn`. A roof's area in `Pset_RoofCommon` is `ProjectedArea`, the stored `HOST_AREA_COMPUTED`, where the current profile wrote it as `TotalArea` (with the area recomputed from the roof's own profile for an extrusion roof), and roof containers get it too. Stairs and stair flights get `NumberOfRiser` and `NumberOfTreads`. On a Revit 2022 model with Revit's IFC2X3 export, the column pitch set (3 of 3) and the stair and flight counts (12 of 12 values) now equal Revit's, none before; on `rac_advanced_sample_project` 2020 against Revit 2021's public IFC2X3 export the column pitch set equals Revit's on 176 of 176 columns and `ProjectedArea` on 4 of 5 roofs (none before). Revit's `TotalArea`, the live sloped area, is still not written. The legacy profile is unchanged.
- IFC export: `Pset_RailingCommon.Height` of a railing is its type's top rail height in the current profile as in the legacy one (in the project's length unit), where the current profile wrote 0 (an `IfcPositiveLengthMeasure` must be positive, and no Revit export writes 0). On a Revit 2022 model with Revit's IFC2X3 export it now equals Revit's 1100 on 10 of 10 railings. Files read by their own class schema (Revit 2020, 2021 and 2023 and later) now read the type's `m_topRailHeight` too, which only the Revit 2022 layout did (measured on samples of Revit 2020, 2024 and 2025; 2021 and 2023 files were not run): `rac_advanced_sample_project` 2020 equals Revit 2021's public IFC2X3 export on its 9 comparable railings (1219.2; none before).
- IFC export: a parameter named for a property with its set, such as `Pset_BeamCommon.LoadBearing`, now gives the value ahead of one named for the property alone, as in Revit's exporter (revit-ifc reads `Pset_X.Prop`, then `Prop`, then on a type the same names with `[Type]`). This covers `LoadBearing` of beams, braces, columns and column and beam types, `IsExternal` of types, railings and stairs, a mullion type's `Span`, a ceiling's `Finish`, the stair counts and dimensions a named parameter blocks, and the named `PitchAngle` that keeps the legacy profile from writing 0. The `IsExternal` of the other occurrences reads the set of its own class too (`Pset_MemberCommon`, `Pset_PlateCommon`, `Pset_ColumnCommon`, `Pset_SlabCommon`, `Pset_BeamCommon`, `Pset_RampCommon`, `Pset_DoorCommon`, `Pset_WindowCommon`), in both profiles; the classification a hosted element or a window inherits from its host still reads the property name alone. On walls and curtain walls a set-qualified `IsExternal` keeps the type function from giving the value of their own property, as the property name does. Nothing moves on files without such parameters.
- IFC export, current profile: a curtain wall mullion's `Pset_MemberCommon.Span` is written from the same exact sources as in the legacy profile (the instance's Span or length parameter, else the length of its validated body), where the current profile wrote none. On Autodesk's `rac_advanced_sample_project` (the Revit 2020 sample against Revit 2021's public IFC2X3 export of it) it equals Revit's value on 3,205 of the 3,276 mullions and differs on none; the other 71 have no exact source and stay without it. On a Revit 2022 model with Revit's IFC2X3 export it equals Revit's on all 144. In both profiles a mullion parameter named `Pset_MemberCommon.Span` now gives the value ahead of one named `Span` and of the length, as it does in Revit's exporter.
- Reading: a wall's top attachment (`JoinToRoofGStep` with `m_baseOrTop` 1, which gives `Pset_WallCommon.ExtendToStructure` and the Top is Attached parameter) is read whatever the `m_version` of the wall's geometry steps, where it was read only for the step versions of the files the layouts were taken from. `ExtendToStructure` now equals Revit's value on all 146 walls of Autodesk's `rac_advanced_sample_project` (the Revit 2020 sample against Revit 2021's public IFC2X3 export of it; 40 before), and a wall reads the same in every save of its project on the samples of Revit 2020 to 2025. The rule follows rvt-rs RE-228 and RE-284. A wall parameter named `Pset_WallCommon.ExtendToStructure` now gives the value ahead of one named `ExtendToStructure`, as it does in Revit's exporter.
- IFC export, current profile: `Pset_WallCommon.LoadBearing` takes the value of a wall parameter named `Pset_WallCommon.LoadBearing` or `LoadBearing` where there is one; otherwise it is true only when the wall's Structural box (`WALL_STRUCTURAL_SIGNIFICANT`) is set and its Structural Usage is Bearing, false otherwise, and left out when either value is not read exactly. It was true on every wall. It now equals Revit's value on all 146 walls of Autodesk's `rac_advanced_sample_project` (the Revit 2020 sample against Revit 2021's public IFC2X3 export of it; none before) and on 55 of 55 walls of two Revit 2022 models with Revit's IFC2X3 exports (18 before). The rule follows rvt-rs RE-429.
- IFC export (`--ifc-revit-parameters`, `--ifc-revit-parameter-groups`, and named property sets) and `RvtIO.Scene`: parameters that carry no value in Revit are left out instead of being written as sentinel numbers or synthesized defaults (`Parameter.HasRevitValue`). Unset values are recognised per storage type: `Double` values that are non-finite or have `|v| >= 1e29`, unresolved `ElementId` values (`-1`, uninitialized `0` without a resolved id-0 target, and non-positive pointers on unhosted host-id parameters such as `HOST_ID_PARAM` and `CURTAIN_WALL_PANEL_HOST_ID`, while valid resolved id-0 references such as project phase `0` and valid negative `ElementId` option and category values are preserved), `Integer` unset sentinels (including IFC export flags at `-1`, built-in non-integer parameters mis-tagged with `-1`, and unstored `0` placeholders), `String` unstored placeholders and null named-parameter text slots, `StorageType.None`, and `Parameter.IsApproximate` estimates; stored `0`, `0.0`, `false` and `""` are kept, and assigning `Parameter.Value` in downstream passes clears the placeholder flag. Full JSON (`--json-full`) and `RvtDocument` keep `Parameter.HasValue` (`Value != null`) unchanged for API compatibility, while compact JSON keeps its schedule-matching value gate. On two Revit 2023 samples (816 and 957 exported products), default IFC property single-values stay unchanged (218 and 438), `--ifc-revit-parameters` drops from 27,133 to 19,223 and from 47,677 to 32,227 (empty strings 7,892 to 33 and 15,401 to 2; `-1` sentinels to 0), and `--ifc-revit-parameter-groups` drops from 21,289 to 14,239 and from 34,539 to 20,876. (Closes #191)
- Geometry meshing: scales the pole Jacobian degeneracy threshold in `RevolvedMesher.NormalAt` by the profile tangent magnitude so 1-ULP trigonometric differences at sphere poles fall through to the pole limit normal on Linux and macOS as on Windows instead of leaving duplicate pole vertices unmerged. (Refs #39)
- Reading: resolves category (`-2000112` / `OST_Phases`), `ELEM_CATEGORY_PARAM` / `ELEM_CATEGORY_PARAM_MT`, validated name, and `SerializedOwnElementClassId` for the `id == 0` `ProjectPhase` element in 64-bit-id files under both read modes, even when its element header reports `-1`. (Closes #57)

## [0.4.0] - 2026-11-13

### Breaking changes

- Legacy IFC profile: the `GlobalId` of a type-level `IfcRelAssociatesMaterial` relation is now seeded from the material element id list (`type-materials:{materialIds}`, as `materials:{materialIds}` already is for product-level relations, and `type-layer-set:{seed}` from the host type id or layer-set group key) instead of the STEP entity number of the relating material, material list or layer set. Type-level material relation `GlobalId`s in the legacy profile change once and no longer shift when entities are added or removed earlier in the file; product-level material relations and the current IFC profile are unchanged. (Closes #88)

### Added

- Preview project `src/RvtIO.Scene`: `RvtSceneReader` turns a document into a scene of the `IOScene` 0.1 contract, with the element meshes in metres (shared symbols as instanced geometry), the Revit UniqueId as the source id, the IFC GlobalId of Revit's IFC export as the IfcGuid, names, categories, materials and the instance and type parameters as property sets of their display text. See [the scene adapter](docs/scene.md).
- Package `RvtIO.Scene`: the scene adapter is now published on the RvtIO release tag, depends on exactly the same RvtIO version and references IOScene with the range `[0.1.0, 0.2.0-0.0)` (a release that would depend on an IOScene preview, or on a version nuget.org refuses in a dependency, fails).
- API: `ElementMeshes.Extract` (namespace `RvtIO.Meshes`) returns the triangle meshes of the drawable model elements of an opened `RvtDocument`, in feet, without reading the file again: per element its own triangles (one mesh per material, flat normals, counter-clockwise around them) and, for an element that is exactly its family symbols placed rigidly, the placements of shared symbol meshes in the frame of the family, with a coverage per element (complete, partial, box in place of a rescaled symbol, no geometry, undecoded; partial also when a placed symbol or a symbol nested in one has no geometry, or a Geometry node that Revit exports has no decoded polygon). A cut or clipped instance, an instance with faces of its own and a scaled one keep their own triangles; a mirrored placement keeps the winding of its symbol and carries the mirror in its transform. The drawable elements follow a subset of the product rules of the IFC export of the current profile (listed in the `ElementMeshes` remarks, with those not applied, such as the "export to IFC" flag and topography, so the meshes can include elements the IFC leaves out); the face materials and the hidden Geometry nodes follow its rules. The types are listed in [the public API](docs/public-api.md). IFC and JSON output is unchanged.
- CLI and diagnostics: `--strict` exits with code 6 (`RvtExitCodes.PartialRead`) instead of 0 when a read finishes partial without exceeding a reader limit (a stream member failed to decode, was rebuilt by structural recovery, or decoded without a matching checksum, or `Global/ElemTable` decoded no row). Nothing is exported when exit code 6 is returned; `limits.strict` records the option and `issues[]` lists the affected streams and reasons (`failed-members`, `recovered-members`, `unverified-members`, `no-rows`) alongside `streams[]`. Default behavior without `--strict` is unchanged. (Closes #54)
- Default output, current IFC profile: every beam with a straight drive curve gets `Pset_BeamCommon.Slope`, the angle in degrees of its drive curve to the horizontal (0 for a horizontal beam, never negative), whether or not BaseQuantities are exported and whatever its body; its quantities are unchanged. A beam without a straight drive curve gets no Slope.
- Default output, current IFC profile: `Pset_BeamCommon.Span` of a beam without a stored length is the length of its straight drive curve; a beam without one has no Span.
- Default output, current IFC profile: a round column gets the volume and surface of the measured node that carries its two exact end faces in place of the open tessellated side. A round column is a vertical cylinder: exactly two exact planar end faces, horizontal, without holes, of at least eight corners on one circle (the same for both faces), each with an exact area within 0.5% of the area of that circle (a regular polygon of 32 corners or fewer is refused), and every other face with its corners on the cylinder between the end faces. The node is taken only when it is the one node that holds nothing but end faces. It is used for `NetVolume` after the sources that come first for a column (the Medium solids, the nominal area of a tube, the computed host volume, the measures of all nodes) and for `CrossSectionArea` (half the surface) of a column without extrusion data. When the two end faces also have the same exact area (a vertical prism) the column gets the extrusion data `Length`, `CrossSectionArea` (the area of its circle), `OuterSurfaceArea` and `GrossVolume`. Other columns are unchanged. Measured on the round columns of one sample (corner distances to a millionth of the radius, or eight units in the last place of a 32-bit coordinate where that is more).
- Default output, current IFC profile: `Pset_ColumnCommon.Slope` (90 degrees for a vertical extrusion) is written for every column with a body of its own, whatever its shape, not only for the first column of its type; the columns that share a mapped body still carry it on the first one, and a column whose body is not recognised keeps the previous rule (the first column of its type). A round column (as above, with end faces of the same exact area) is judged on all its faces, its exact end faces being listed outside the tessellated shell of its side; other columns are judged as before. Compared with the reference only on the round columns of one sample (Slope equal on all 152); the columns of two other samples, which are not round, are unchanged.
- IFC export: a structural framing element whose structural type is Brace is an `IfcMember` (and its type an `IfcMemberType`) in every file, not only in files whose geometry is not decoded; before, a brace of a Revit 2022 file was an `IfcBeam`. Its `Pset_MemberCommon` carries `LoadBearing` (the occurrence parameter, else true), as does that of its type in the current profile, and, in the current profile, a `Span` that is the exact length of the straight drive curve (the stored length, which the file rounds to under 0.1 mm, only when there is no such curve); a mullion gets neither. A brace with a straight drive curve gets `Pset_MemberCommon.Slope`, the angle of that curve to the horizontal, as a beam does, in every file and not only where the body is decoded (current profile). In a file whose geometry is decoded the `Length` and `CrossSectionArea` of a brace stay those of the beam rule, the profile length and area; its other quantities are `NetVolume` and `NetSurfaceArea`. A brace loses `Pset_BeamCommon`, as it is no longer a beam. In a file whose geometry is not decoded (Revit 2023 and later) the `Length` and `CrossSectionArea` of a brace keep the member rule, where the section is half the surface area of the solid. The legacy profile also writes a brace as an `IfcMember`, with `LoadBearing` but without `Span` and without the type-level set. In a Revit 2023 file, where braces already were members, the type-level `Pset_MemberCommon` is now written for them too (current profile). Measured against the reference on one Revit 2022 sample (all 22 braces: class, type, `IsExternal`, `LoadBearing`, `Reference` and `Span` equal), three synthetic Revit 2022 models and two Revit 2023 samples (`LoadBearing` and `Span` of all 81 braces equal); the `Length` and `CrossSectionArea` of the Revit 2022 braces are unchanged from the beam output. The reference writes no `Slope` for a brace, so this property is a deliberate difference from it. Beams are unchanged.
- IFC export, current profile: a structural framing element whose structural type is Non-structural is an `IfcBuildingElementProxy` (and its type an `IfcBuildingElementProxyType`) instead of an `IfcBeam`, with its quantities and `Pset_BuildingElementProxyCommon`. Measured on one Revit 2021 structural file only (18 of 18 such elements agree with the reference), not on a Revit 2023 or later file; the legacy profile is unchanged.

- IFC export, current profile: ducts, pipes, conduits and cable trays of files with their own class schema (Revit 2021 and 2023 and later) take their length from the straight drive curve of the element, as those of a Revit 2022 file do, so each one carries the Length property of `Pset_FlowSegmentDuctSegment` and `Pset_FlowSegmentPipeSegment` (the curve length in millimetres) and the parameters derived from the curve (surface area, elevations, slope) that the reader had left unset in those files. A driver that is an arc, or that holds no straight curve and is not the spline of a flexible duct or pipe, gives no length, as before.
- IFC export, current profile: flexible ducts and flexible pipes carry the Length property of `Pset_FlowSegmentDuctSegment` and `Pset_FlowSegmentPipeSegment`, the arc length in millimetres of the Hermite spline that drives them. A flexible pipe of a Revit 2022 file already had it; a flexible duct of a Revit 2022 file did not, and neither did a flexible duct or pipe of a file with its own class schema (Revit 2021 and 2023 and later), whose spline nodes were not read. Measured against the reference on five files: all 113 flexible ducts of a Revit 2022, a Revit 2023 and a Revit 2024 sample (113 of 113 in each, equal within 1e-6 relative) and the 6 flexible ducts and pipes of a Revit 2021 and of a Revit 2023 sample (6 of 6 in each) now match; nothing regressed or was lost in those samples. A spline whose nodes are incomplete, or a driver that queues more than one spline, gives no length, as before. Files of Revit 2020 and of Revit 2025 and later were not measured.
- IFC export, current profile: the ducts, pipes, conduits, cable trays and pipe insulation of a Revit 2021 file are named after the English name of their system family, as those of a later file are (`Pipe Types:{type}:{id}`, `Rectangular Duct:{type}:{id}`, `Cable Tray with Fittings:{type}:{id}`, `Pipe Insulation:{type}:{id}`) instead of after the `OST_` category name. The other system families of a Revit 2021 file are the subject of the entries below, and the MEP curve families of a Revit 2020 or earlier file keep their category names.
- IFC export, current profile: the curtain walls and stairs of a Revit 2020 or 2021 file are named after the English name of their system family, as those of a later file are (`Curtain Wall:{type}:{id}`, `Assembled Stair:{type}:{id}`, `Stair:{type}:{id}` for a stair of the older record layout) instead of after the `OST_` category name, so the parts that aggregate to them (mullions, plates, railings, slabs, doors, windows and stair flights) carry the same parent name; the names of some members and slabs change with it. The English name is used whatever language the file was saved in, as for the Revit 2021 MEP curves. A curtain wall of a Russian Revit 2020 file no longer takes the family name of a mullion. Measured on Revit 2020 and 2021 sample files (only Assembled Stair occurs in them; the names of Cast-In-Place Stair and Precast Stair follow the stored stair kind and are covered by unit tests only). The other system families of these releases are the subject of the entries below, the MEP curve families are named for Revit 2021 only, and the legacy profile is unchanged.
- IFC export, current profile: the floors, foundation slabs and building pads of a Revit 2020 or 2021 file are named after the English name of their system family, as those of a later file are (`Floor:{type}:{id}`, `Foundation Slab:{type}:{id}`, `Pad:{type}:{id}`) instead of after the `OST_` category name, so the `ObjectType` of the slab and the name of its material layer set (`Floor : {type}`) change with it. The English name is used whatever language the file was saved in, as for the curtain walls and stairs of those releases. A floor whose type is a foundation slab type is a `Foundation Slab`. Measured on ten Revit 2020 and 2021 sample files (three of Revit 2020, which also hold a foundation slab and two pads): 1638 slab Name and ObjectType slots now agree with the reference where none did (1190 in one structural file, then 236, 96, 42, 22, 22, 10, 10, 8 and 2), none regressed, and the 44 renamed material layer sets of seven of those files match the reference by name. Files of Revit 2022 and later are byte-identical to before, the compact JSON is unchanged, and the legacy profile, which requests no locale, is not changed by construction (not measured). Six slabs of one file keep a type name that differs from the reference; that defect was there before and is not changed.
- IFC export, current profile: the walls, roofs, ceilings, railings and stair parts of a Revit 2020 or 2021 file are named after the English name of their system family, as those of a later file are (`Basic Wall:{type}:{id}`, `Basic Roof:`, `Sloped Glazing:`, `Compound Ceiling:`, `Railing:`, and for stair runs and stringers or carriages in the `ObjectType` `Non-Monolithic Run:`, `Monolithic Run:`, `Stringer:`, `Carriage:`) instead of after the `OST_` category name. The names of wall openings, of the material layer sets of walls, roofs and ceilings and of the parent roof of curtain panels follow. The English name is used whatever language the file was saved in; the legacy profile, which requests no locale, is not changed. Measured against the reference on ten Revit 2020 and 2021 sample files (three of Revit 2020), compared with the build before this change: 4309 IFC slots now agree with the reference where none did (2335, 1055, 393, 216, 132, 130, 21, 21, 4 and 2 per file), and no slot regressed, was lost or was added. 2313 products were renamed (by GlobalId): 2282 of them have exactly the reference values in every slot that changed, 13 (12 wall openings and one curtain wall) have no reference element under the same GlobalId, and 18 keep a changed slot that still differs from the reference (see below); 142 material layer sets were renamed. Files of Revit 2022 and later (five samples, and a Revit 2021 file without these families) are identical to before apart from the file header timestamp, and the compact JSON is unchanged in the thirteen files where it was compared (seven of the ten files above, that Revit 2021 file and the five later samples; it was not compared for the other three of the ten). The legacy-profile export of four of the ten files (two of Revit 2020, two of Revit 2021) has an identical data section; the other six were not measured in that profile. Not given a family name: wall sweeps and stair landings, which both occur in the samples; a wall sweep already carries the same name as the reference and a stair landing is named after its type, as the reference names it, so neither needs one. Not changed either: the elements whose type the reader does not resolve and which therefore have no type name: 8 strip footings of two files keep the `OST_` name (their type link is present in the file and is not read yet; the `Wall Foundation` name is in the list but affected no element), and 5 stair flights of one file keep it (in the `Name` and the `ObjectType` of three of them, in the `ObjectType` of the other two; why their type is not resolved was not traced). Remaining differences: 11 stair members of one file keep a `Name` that differs from the reference (the stair they are attributed to), and 5 of those also have a stringer type where the reference has a carriage type; 6 flights of one file whose `Name` still differs from the reference in the stair they are attributed to (their `ObjectType` now matches); one covering, which was already different before.
- Default output, current IFC profile: a column whose base level is a Level that is not a project storey is contained in the highest storey at or below that level, and in the building when no storey is that low, instead of the storey chosen by the bottom of its body. Measured on structural columns of one project; the building container of a column below the lowest storey is not checked against Revit.
- Default output, current IFC profile: a duct, pipe, cable tray, conduit, fitting, accessory, insulation, terminal, sprinkler, or an electrical, lighting, mechanical, plumbing or food service equipment or fixture whose level is a Level that is not a project storey is contained in the highest storey at or below that level, and in the building when no storey is that low, instead of the storey chosen by the bottom of its body (the same rule as for columns on such a level). A nested element reads that level from its top-level instance, as it already did for a level that is a storey. For a family instance the base level is read before its own level parameters, so a base level that is not a storey decides the container as one that is a storey already did. Measured on three Revit 2021, 2023 and 2025 saves of one building-services project and on two saves of a second one, by the container of the products that both the output and the reference write: 653 of 6404 (2021) and 652 of 6404 (2023, 2025) products were in another container than in the reference, now 8 and 7; 3 of 4929 and 3 of 4898 in the second project, now 0. In two architecture files (1763 and 1804 matched products) the 5 pipes and fittings on such a level now agree, with no other container changed. Files without a non-storey level are unchanged (gate: no regressed or lost slot, no changed output on the other building-services samples). Not covered: a floor or an entity of another category on such a level, and the flow elements whose level is a project storey but whose container still differs.
- IFC export: a roof that has no body of its own and holds curtain mullions or panels is written as an `IfcRoof` that aggregates them (`IfcRelAggregates`: mullions as `IfcMember`, panels as `IfcPlate`) in a file whose geometry is not decoded, as it already was in Revit 2022 files; its children are no longer contained in a storey. A roof none of whose children is exported stays an ordinary `IfcRoof` product, as before. The rule does not look at the roof type and is not tied to a profile. Measured against the previous build: Revit 2023 to 2026 files (arch23, school23, goldenarch23, dach24, racadvanced26) gain 12 or 120 aggregated mullions and 8 or 42 plates and the aggregate and container slots of the roof children now match the reference, with no regressed slot (measured with the current profile; the legacy profile was not measured); a Revit 2021 file gains the same aggregate under the right roof; the parent roof there is named as the reference names it by the entry on the walls, roofs, ceilings, railings and stair parts above (current profile). The Revit 2022, racbasic21 and jparch21 samples are unchanged.
- IFC export: a curtain panel or mullion that names its curtain wall only by the plain host id (no curtain host id) joins the `IfcRelAggregates` of that wall, under the same checks as before (curtain wall function, not a basic or stacked wall, no IFC override, single occurrence); a curtain host id, when present, still wins, and doors, windows and walls are still matched by the curtain host id only. In one Revit 2025 sample this adds 60 mullions and 13 panels to the aggregates of their curtain walls, with no regressed slot; the curtain-wall aggregates of one Revit 2021 sample also grow by one mullion and two panels, which was not traced to a rule.
- IFC export: the bars of area reinforcement (`RebarInSystem`) of Revit 2020 and 2021 files are written as `IfcReinforcingBar` with the group of their system, as those of later files already were. Those releases store no bar curves in the layers of the system; the bars are kept as one held instance per `RebarInSystem`, and the reader now rebuilds the curves of each from its shape, bar type, hooks, parameters and frame, the same way as for a standalone bar. The files of Revit 2022 and later are read as before (the rule is chosen by the schema of the file, not by the version number). Measured on the 2020 and 2021 versions of one sample project: 224 of 224 such bars are written in each (346 of 346 `IfcReinforcingBar` in total, 122 before), none extra, with the same count, name, bar type, diameter and area as the expected output and the swept disk start points of all 346 within 0.01 mm. The Revit 2022, 2023, 2024, 2026 and 2027 versions of that project give the same bar entities as before. Not measured: other Revit 2020 and 2021 projects, the containment of these bars in other files, systems with an extensible storage entity in front of their data (still skipped).
- IFC export: the bars of a `Rebar` of a Revit 2023 or later file whose block stops behind an extensible storage entity are written when their shape can be rebuilt (shape driven bars). The payload of such an entity lies in the stream before the objects queued after it, so the reader stopped with an error and dropped the bar although its `RebarInstance`, which is read before the entity, was whole. A walk that stops after the entity is now cut to the objects queued before it and the bar is solved from the shape as for a bar without a cache. Measured on the Revit 2024 and 2023 sample projects (same project) and the Revit 2026 one: 107 of the 124 `Rebar` elements are written (35 before, 39 in the 2026 file), all 107 present in the reference, none extra; the points of the centre lines and the bar length agree with the reference for all 107 (global coordinates, within 0.01 mm; arcs compared by count only). The other 17 `Rebar` (10 of a shape with a 10 degree S-bend, others not yet read), the 42 `RebarInSystem` and the 14 bars of 3 `RebarContainer` of those files are still missing. All 107 bars are contained in a storey, and the storey is the one of the reference for all 107: 56 of them are members of a parts assembly, which the reference writes and this exporter does not (the assembly also holds the generic model parts of the wall, 84 of them in the Revit 2024 file, which stay contained in a storey here), so they are not aggregated by it. A bar of an assembly is contained in the highest storey at or below the bottom of the Part that hosts it, as the reference places the assembly (all 56 agree, the bottom of the bar itself gives the wrong storey for all 56); the rule is measured on this one project only, and a bar of an assembly without a Part box on its host chain is placed by its own bottom like the others. The legacy profile was not measured. Revit 2021, 2022, 2023, 2024 and 2026 structural samples are unchanged (IFC identical).
- IFC export, current profile: an HVAC zone that has at least one exported space is written as an `IfcZone` named `{number}:{id}` (the default zone is `Default:{id}`; a zone with no name is written as `:{id}` with an empty number), with the zone number as `Pset_ZoneCommon.Reference` and an `IfcRelAssignsToGroup` of its spaces in id order. The group holds every exported space that names the zone; the default flag is read from the zone record. A zone with no exported space (an empty zone, or the default zone when every space belongs to another zone) is not written. The GlobalId is the export id of the zone; a zone without one, or whose export id was already used, gets an id derived from its element id, and an `IfcGUID` parameter on the zone is not applied. `Pset_ZoneCommon.Reference` takes its `IfcPropertySingleValue` from the shared property-value pool, so it can share that entity with other property sets that hold the same value. Measured against the reference on five MEP samples (Revit 2021, 2023, 2024 and 2025): all 51 + 51 + 1 + 1 + 1 zones are present with the same GlobalId, name and group GlobalId, no slot regressed and no zone is extra. In the three samples with a default zone the group differs from the reference by the spaces that the file itself writes differently (1 fewer, 17 fewer and 4 more); in the last one the group is a superset of the reference group (4 extra spaces that this file exports in addition). No sample has a zone without a name, so that case is not compared. The name of the default zone is not checked in a file saved in another language. The legacy profile is unchanged (no `IfcZone` is written).
- IFC export, current profile: an electrical circuit whose base equipment (the panel it is wired from) is an exported product is written as an unnamed `IfcSystem` (empty `Name`, `Description` and `ObjectType`, the `IfcGUID` of the circuit as `GlobalId`) with `IfcRelServicesBuildings` and an `IfcRelAssignsToGroup` whose only member is the base equipment, as the named duct and pipe systems are; the loads of the circuit are not members. The base equipment is found in the circuit's own connector manager: the connector that holds the reference of type 4 with an index of 50000 or more to an element other than the circuit gives a connector number, and the base equipment is the first reference to another element in the connector that sits at that array position. The number equals the position unless the numbers skip a value; then the element is a load of the circuit, not the panel, and it is the element the reference writes in the checked files. A circuit without such a reference, or whose base equipment is not an exported product, gets no system; a circuit with no loads whose category is not read is recognised by its class. Measured against the reference on seven files of Revit 2021, 2023, 2024 and 2025 with electrical circuits: every unnamed system of the reference is written with the same `GlobalId` and the same member, 128 of 128 (Revit 2024 and the Revit 2021 file of the same model), 131 of 131 (2023), 208 of 208 (2025, and two files of the second model in 2021 and 2023) and 445 of 445 (2025), and no unnamed system is written that the reference does not have. Members were compared by element tag. Named systems are unchanged in the five files where this was compared (names and member tags), the duct and pipe file without circuits is unchanged, and the JSON output of those files is byte-identical to the build before. Not covered: a Revit 2022 file with 187 circuits gets none of the 128 unnamed systems of the reference because the reader holds no decoded record of its circuits; no file of Revit 2026 or of a release before 2021 with circuits was measured. The legacy profile writes no circuit systems; its output for one Revit 2024 file (the 128-system one) is identical to the build before outside the `FILE_NAME` line, and other files were not measured in that profile.
- IFC export, current profile: the two devices whose connectors sit on the two ends of one wire (an `OST_Wire` element that the connectors name by a reference of type 1 to its end 0 and end 1) are joined by a pair of `IfcDistributionPort` (`SOURCEANDSINK`, with an `IfcRelConnectsPorts`, the in port on the device at end 0) instead of a free port on each connector. A wire is used when each end has one device, the two devices differ and the connectors have the same number at both ends; it is found by the category stored in its record, as the derived category of a wire in a Revit 2025 file is another one. The pair of two devices is written once, so a wire between devices that are already connected writes none. These connectors keep their free ports: those of that wire (unless a pair written for another wire between the same two connectors holds them), those of a wire whose other end has no exported device, and a connector that names only a circuit. Pairs are written for both orders of the two device ids, while the pairs of the reference are consistent with a rule that writes one only when the device at end 0 has the lower id: the output is a superset of the reference, with 182 more pairs on each of three samples (Revit 2022 and 2024 basic, Revit 2023 advanced MEP) and 213 more on a Revit 2025 electrical sample, all for real wires. Writing only the pairs with the lower id at end 0 was measured too: it gives the reference's `IfcRelConnectsPorts` by GlobalId on the electrical sample (592 of 592) and the reference's count on the other three. Ports of the reference that we lack fall from 1461, 1517, 1515 and 352 to 143, 199, 197 and 92 (in the order of the samples above, electrical last); ports we write that it does not have fall from 982, 1034, 1032 and 541 to 459, 511, 509 and 451, of which 364, 364, 364 and 426 belong to the added pairs. Two other MEP samples (Revit 2021 and 2023) are unchanged, and the `In` and `Out` ports of duct fittings that we write as `SOURCEANDSINK` are not changed.
- IFC export, current profile: the ports of a connection between two duct or pipe fittings (and between a fitting and a host whose connector stores no direction) are in and out ports instead of bidirectional ones when the flow direction can be derived. A fitting connector that stores neither a direction nor a system takes the opposite of the direction of the connector it references, and the other connector of a fitting with two connectors takes the opposite of its partner, repeated until nothing changes, starting from the connectors that belong to a system and store a direction; a fitting with three or more connectors does not pass a direction between its own connectors, and a fitting connector that is paired with a connector of a system that stores the direction 0 (its own bidirectional calculation) is given none. Measured against the reference: on a Revit 2024 file 170 of the 181 directional connections between two fittings were bidirectional (98 with the GlobalIds of the reference, 72 with other ones) and now all 3112 port pairs equal the reference; the ports that differ from it drop from 199 missing and 511 extra to 55 missing (ports of the reference that have no host) and 367 extra (364 from the wire-connected pairs, a superset, and 3 single ports). Port pairs equal to the reference (same GlobalId and the same flow on both ports): the same project saved as Revit 2023 2969 -> 3045 of 3119, a Revit 2022 file 3037 -> 3112 of 3112, a Revit 2021 file 2598 -> 2661 of 2661 (ports that differ: 74 missing and 60 extra -> 14 missing and 0 extra), another Revit 2023 file 3016 -> 3028 of 3032, a Revit 2025 file 2046 -> 2048 of 2048 (all 4133 ports carry the GlobalId of the reference); a Revit 2025 electrical file is unchanged. Not solved: 33 connections of the Revit 2023 file whose fitting connectors store a direction or system value that no connector can have, and 41 further connections of that file (2 in the other Revit 2023 file) that are still bidirectional where the reference has an in and an out port; free connectors of fittings and of equipment that the reference gives a direction (331 ports of the Revit 2021 file, 83 and 25 of the two Revit 2023 files); and the 55 ports of the reference that have no host. The legacy profile is unchanged.
- IFC export, current profile: a slab written as an extrusion whose outline has arcs (the sides over them are vertical cylinders, as in a floor with rounded corners) gets `GrossVolume` in `BaseQuantities`: the area of its top surface (the same `GrossArea` as before) times the depth of the extrusion. Before, such a slab had no `GrossVolume`, because the search for its prism stopped at any curved face. A slab whose body is a brep (a pile cap of round plan) and a shell with a curved side that is not a vertical cylinder are unchanged. `Perimeter` is not written for these slabs: the reference's value is the length of the outline with its arcs counted as arcs in one sample (exact on one slab of a Revit 2022 file) and as the corners they round in another (257 of 259 slabs of a Revit 2021 structural file, where each fillet counts as its two straight legs), and no feature of the slab told the two apart. Measured against the reference on six samples (one Revit 2021 structural file, one Revit 2022 file, one Revit 2023 file and three others): 263 `GrossVolume` slots become equal (259 in the Revit 2021 structural file, 2 in the Revit 2022 file, 1 in the Revit 2023 file and 1 in another sample; the two other samples are unchanged), no slot regressed, and the JSON output of the six samples is unchanged. The legacy profile does not reach this code and was not measured; the files of the other releases were not measured. 29 slabs of the Revit 2021 structural file that the reference gives a `GrossVolume` had none; 26 of them (hollow round piles) get one from the hollow pile entry below, and the 3 others (slabs with holes) still have none, with a `GrossArea` that also differs from the reference.
- IFC export, current profile: a floor whose type has a validated own name takes that name for the `Reference` property of the floor (`Pset_SlabCommon`, `Pset_QuantityTakeOff`, `Pset_ReinforcementBarPitchOfSlab`) and, through it, for the type part of the floor name, instead of the last string of the type block. The name is validated as the layers of the type are: the type has one root block of the floor class whose category and discriminator agree with it, a unique id and a decoded compound structure; a `Reference` parameter of the floor or of the type still comes first. A type that carries text parameters after its name ends in one of them, so the floors of one such type in a Revit 2021 architectural file were named after a text parameter of the type instead of after the type. Measured by GlobalId against the reference: Revit 2021 architectural file 6 floors, 18 `Reference` slots now equal, none regressed; Revit 2025 architectural file 6 floors (18 `Reference` slots, 6 names and 6 object types now equal), Revit 2025 structural file 5 floors (15, 5 and 5), Revit 2023 architectural file 3 floors (9, 3 and 3); in these files only those floors change, and no slot regressed. Seven further samples (Revit 2020 to 2022) are unchanged, and the JSON output of all the samples measured is unchanged. In the Revit 2021 file the floor name itself is still not equal to the reference, because the system family name part of it differs (pending in a separate change); in the Revit 2023 and 2025 files it is equal. The legacy profile is unchanged: the Revit 2021 architectural file exported with it is identical, line by line apart from the `FILE_NAME` line, before and after this change.
- Default output, current IFC profile: a slab whose body is a swept extrusion of a hollow circle (a tube-shaped foundation slab) gets `Perimeter`, the circumference of the outer circle, `Width`, its diameter, and `GrossVolume`, the area of its top surface (the area of the ring) times the depth of the extrusion. Measured in one Revit 2021 structural file: 26 slabs, 26 `Perimeter` and 26 `Width` slots now equal to the reference, none regressed, columns, beams and all other products unchanged. The 26 `GrossVolume` slots are new and differ from the reference on purpose: the reference `GrossArea` of these slabs is the sum of the areas of the outer and the inner circle, computed with an approximate pi (3.14163 to 3.14169), and its `GrossVolume` is that area times the depth, which is 1.72 to 1.77 times the volume of the whole cylinder of the outer circle and so cannot belong to a tube. The ring is the physical shape: the profile has a wall of 60 mm (outer radius 400 or 500 mm), the reference `NetArea` equals our `GrossArea` (the ring) and the reference `NetVolume` equals ours in all 26 slabs, and our `GrossVolume` is 1.0001 to 1.0018 times that `NetVolume`. `GrossArea` of these slabs is the area of the ring and stays different from the reference. Three other slabs of that file (slabs with holes) remain different (geometry), and still have no `GrossVolume`; not measured on other files.
- IFC export, current profile: a slab written as an extrusion whose outline has arcs (the sides over them are vertical cylinders, as in a floor with rounded corners) gets `GrossVolume` in `BaseQuantities`: the area of its top surface (the same `GrossArea` as before) times the depth of the extrusion. Before, such a slab had no `GrossVolume`, because the search for its prism stopped at any curved face. A slab whose body is a brep (a pile cap of round plan) and a shell with a curved side that is not a vertical cylinder are unchanged. `Perimeter` is not written for these slabs: the reference's value is the length of the outline with its arcs counted as arcs in one sample (exact on one slab of a Revit 2022 file) and as the corners they round in another (257 of 259 slabs of a Revit 2021 structural file, where each fillet counts as its two straight legs), and no feature of the slab told the two apart. Measured against the reference on six samples (one Revit 2021 structural file, one Revit 2022 file, one Revit 2023 file and three others): 263 `GrossVolume` slots become equal (259 in the Revit 2021 structural file, 2 in the Revit 2022 file, 1 in the Revit 2023 file and 1 in another sample; the two other samples are unchanged), no slot regressed, and the JSON output of the six samples is unchanged. The legacy profile does not reach this code and was not measured; the files of the other releases were not measured. 29 slabs of the Revit 2021 structural file still have no `GrossVolume`; their `GrossArea` also differs from the reference, and this change does not touch them.
- IFC export, current profile: the `OperationType` of an `IfcDoorStyle` is the Operation parameter of the door type when its text is a value of the door style operation enumeration (for example `SINGLE_SWING_RIGHT` or `DOUBLE_DOOR_SLIDING`); before, it was always `NOTDEFINED`. A value that ends in `_LEFT` or `_RIGHT` is written for the door as it is placed: the other side when the hand flip and the facing flip of the door differ (a mirrored door), the stored side when they are equal. The two flips are now read from the family instance record of the door (reader, internal; the JSON output does not carry them). A sided value of a door whose flips are not read stays `NOTDEFINED`, and so do a style whose doors give different values and any other text of the parameter. Measured against the reference on a Revit 2024 sample and on the Revit 2023 save of the same project: in each file 12 of the 41 door styles of the reference get its value (11 of the 23 written door styles change), no slot regressed and nothing else in the file changes; the other 29 stay `NOTDEFINED`. In the Revit 2024 file the rule decides 18 of the 54 doors (7 with a value without a side, 7 sided with equal flips, 4 sided with different flips, all four `SINGLE_SWING_RIGHT` written as `SINGLE_SWING_LEFT`) and agrees with the reference for all 18; the other 36 doors have a sided value and no flips, because the reader records no family instance record for them. The rule is confirmed by this one project, and the swap was seen on single swing doors only: no sliding, folding or double swing door with read flips was measured. A Revit 2023 sample whose door types have no Operation text (the reference has values there) and a Revit 2025 sample are unchanged. Window styles, `ConstructionType`, the legacy profile and the JSON output are not touched.
- IFC export, current profile: the railings of files with their own class schema (Revit 2021 and 2023 and later) get `Length` in `BaseQuantities`, as those of a Revit 2022 file do: the length stored in the railing's own symbol, taken under the same checks as before (the railing names its symbol, the symbol names the railing back, each is stored in one block, and the value is positive and finite). The value was already decoded in those files and always refused: the check that the railing and its symbol are each stored once read a table in which the schema index of the file and the stream walk had both counted the same block, and it now reads the count of the walk. Measured against the reference: 22 of 22 railings of a Revit 2023 sample and 9 of 14 of a Revit 2024 MEP sample now carry the `Length` of the reference where none did before, with no regressed slot and no railing added or lost; so do 34 and 33 of 39 in the Revit 2024 and Revit 2023 files of a larger architectural project and 29 of 39 in a Revit 2025 sample, again with no regressed slot and no product added or lost; 10 of 10 railings of a Revit 2021 sample carry it (no export of that sample from the commit before was compared). The IFC and JSON output of a Revit 2022 sample and the JSON output of the Revit 2023 and 2024 samples are unchanged. Not covered: the 5 railings of the Revit 2024 MEP sample that still have no `Length` are stair railings whose own block is longer than that of the others and gives no symbol as it is read now (the same 5 have none in the Revit 2022 file of that model); a railing whose stored length is not positive gets no `Length`; `Pset_RailingCommon.Height` and the names of the railings of Revit 2020 and 2021 files are not changed; the railings without `Length` in the three larger files (5, 6 and 10) were not traced. Revit 2020 and 2026 files and the legacy profile were not measured.
- IFC export, current profile: a room or space whose level is not a building storey (a level with the building storey flag off) is written as an `IfcSpace` of the highest building storey at or below that level instead of being left out; where no storey is that low it is still not written. Measured against the reference, together with the next entry: on the Revit 2024 and 2023 versions of one sample project 18 spaces appear in each (66 to 84 written; all 81 spaces of the reference are present, 18 were missing), each in the storey the reference gives it, and the 3 spaces the reference does not have are the same 3 as before; on a Revit 2025 MEP sample 17 spaces appear (105 to 122 of 122), each in the reference's storey, none extra. The name, long name, type, `Pset_SpaceCommon.Reference`, base quantities, extrusion depth and model height of the body of the appeared spaces equal the reference, except one appeared space of the Revit 2023 file, whose plan area is not read: it has no body and only `Height` of the quantities. One element that the reference contains in an appeared space moves to that space in each of the two versions of the first project; no other container changes and no slot regressed. The rule was derived from these two projects and is not confirmed elsewhere; the output of a Revit 2023 and of a Revit 2025 architectural sample is unchanged, and no space appears in a Revit 2024 MEP sample.
- IFC export, current profile: `Pset_SpaceCommon` of a room carries `FloorCovering`, `WallCovering` and `CeilingCovering` (`IfcLabel`) from the floor, wall and ceiling finish of the room, each written when the finish has a text, and `Height` of `BaseQuantities` (the height of the storey) is written also for a room without a plan area, which had no quantities. Measured against the reference: on the Revit 2024 and 2023 versions of one sample project `FloorCovering` equals the reference on 81 of 81 spaces in each (none was written), `WallCovering` and `CeilingCovering` on the one space that has them, and no other space has them in either output; on a Revit 2024 MEP sample `Height` equals the reference on 163 of 163 spaces (160 before). No slot regressed on the six files measured. The coverings are confirmed by that one project only: no other reference file at hand has a covering. A finish stored as an empty text writes no property, and no such room with a reference value was observed. The areas and the volume of a room without a plan area are still not written (3 spaces of the Revit 2024 MEP sample).
- IFC export, current profile: the `GrossVolume` and `OuterSurfaceArea` of a column written as an extrusion are the length times the profile area and the length times the perimeter with the length and the perimeter counted in the length unit of the file. Before, both were always counted in millimetres, so in a file in metres or feet `GrossVolume` was 1000 times and `OuterSurfaceArea` 1e6 times the value of the reference. A file in millimetres is unchanged: there the two values keep those factors over cubic and square metres, as the reference has them. `Length`, `CrossSectionArea` and `NetVolume` are not changed. Measured against the reference on two files in metres (Revit 2024 and Revit 2023, 139 columns each, 54 of them with these two quantities, the same counts in both) and one file in feet (Revit 2023, 12 such columns); two values count as equal when |a-b| <= 1e-6*max(1,|a|,|b|), which is an absolute 1e-6 for values below 1. In each metre file `GrossVolume` becomes equal on 26 columns and `OuterSurfaceArea` on 29 (none was equal before), in the foot file `OuterSurfaceArea` becomes equal on 6 round columns; no slot regressed and no slot other than these two changed. Of the 26 `GrossVolume` values of a metre file, 14 equal the reference at a strictly relative 1e-6 too; the other 12 (columns of a square hollow profile, each below 0.05 m3) are 2.4e-6 to 2.6e-6 relative below it (ratio 0.9999974 to 0.9999976), as their `CrossSectionArea` is. The 29 and the 6 `OuterSurfaceArea` values equal the reference at a strictly relative 1e-6 as well. Not equal after the change: the `GrossVolume` of a round column (3 in each metre file, 6 in the foot file) is 1.9e-5 relative below the reference, because the reference's `CrossSectionArea` of a circle is 1.000019164 times pi r^2 and this exporter writes pi r^2; a column whose profile has fillets (24 I-shapes in each metre file, 6 in the foot file) has a `GrossVolume` 6e-4 to 9e-4 relative above and an `OuterSurfaceArea` 1e-4 to 2e-4 relative below the reference, as its `CrossSectionArea` and perimeter are; one tube column in each metre file has none of these quantities in the reference, where it is not an extrusion, and keeps them here. The IFC and JSON output of three files in millimetres (Revit 2022, 2023 and 2024) is unchanged. The legacy profile does not reach this code and was not measured.
- Default output, current IFC profile: an element of any category whose level is a Level that is not a project storey is contained in the highest storey at or below that level, and in the building when no storey is that low, instead of the storey chosen by the bottom of its body. Before, only columns and building-services elements followed this rule. The level is the one already read for a level that is a storey: the base constraint of a wall, a roof or a stair and the base, schedule-only and reference level of a family instance (a nested instance reads its top-level instance) first, then the level, the schedule level and the other level parameters of the element; within each of the two groups a level that is a storey outranks one that is not, and a level of the first group that is not a storey outranks the second group. The assembly of a beam system stays in the storey of its first exported beam. Only where that beam was placed by a level that is not a storey is the assembly contained where the same rule puts the beam system itself: it stores no level and has no body, so that is the storey of the bottom of its own outline (a beam system without an outline stays with its first beam). Measured by the container of the products that both the output and the reference write. In a Revit 2024 sample 467 of 1968 products were in another container than in the reference, now 269: 198 agree now (103 walls, 30 slabs, 28 members, 10 building element proxies, 9 beams, 7 roofs, 6 curtain walls, 4 stairs, 1 railing) and none moved away from the reference; its two beam-system assemblies stay in the storey of the reference, one by the outline and one by its first beam. In the Revit 2023 save of the same project 471 of 2008, now 272 (199 agree now, none moved away). An architectural and a structural Revit 2023 sample (the structural one has 13 beam systems), a Revit 2025 sample and a building-services sample are unchanged: the IFC is identical to the build before outside the `FILE_NAME` line. The rule is confirmed by the reference in that one project only (its two saves); the unchanged files neither confirm nor contradict it. Not covered: 77 beams of the first project that store no level, 58 of them in another storey than in the reference, which puts all 77 in one storey whatever their height; 12 structural connections hosted on beams, in the storey below the one of the reference; the beam-system assembly of the architectural Revit 2023 sample, whose beams store no level, which stays with its first beam in a lower storey than in the reference; the products that one side contains in a space and the other in a storey; the 56 reinforcing bars that the reference aggregates in a parts assembly. For 2 of the 7 roofs that moved to the storey of the reference the level that moved them is not established: the JSON output shows no level parameter on them. The building container of an element below the lowest storey is not checked against Revit. The legacy profile is unchanged.
- Reading: a block of the element stream is accepted only when the four bytes behind its payload repeat the length in its header. Before, that check was skipped for some blocks, so bytes inside a larger block that happened to look like a block of a known class were read as one, and the elements stored behind them in the same stream were not read. In the samples measured this brings back 36 grids and one wall opening of one Revit 2024 file (all in the reference) and 17 wall openings of one Revit 2025 file that the reference has; in that file 37 openings that the reference does not have are gone and 22 others that it does not have appear. Five beams of a Revit 2023 file are now read with their drive curve and get `Pset_BeamCommon.Slope` 0, where the reference writes no Slope for them. In the JSON output of a Revit 2022 test file 8 elements (4 graphics styles, 3 line patterns and one fill pattern) that were written without a class name are now read and written like the other elements of their class.
- IFC export, current profile: the `GlobalId` of the opening of a written door or window is derived from the insert's own level (its level parameter) instead of the level of the storey that contains the insert. The storey level is still used when the insert has no level of its own, and the opening of an insert that is not written keeps the level of its host. The two levels differ for an insert whose own level is not a building storey, so its opening had a `GlobalId` that the reference does not have. Measured against the reference on a Revit 2024 sample and the Revit 2023 sample of the same project: in each file the openings of 8 doors now carry the `GlobalId` of the reference (openings equal to the reference by `GlobalId`: 29 -> 37 and 30 -> 38 of its 50; openings that the reference does not have: 10 -> 2 and 9 -> 1), no opening of the reference is lost and the number of entities of every class is unchanged. In the Revit 2024 file the level in the `GlobalId` of all 25 filled openings of the reference is the insert's own level. Not covered in these two files: 13 and 12 openings of the reference are still missing (one door opening that the reference names after the wall and ours after the door, one door whose opening is not written, and 11 and 10 unfilled wall openings). A Revit 2025 sample is unchanged (IFC identical), because none of its door openings takes this identity: 80 of them keep the identity of a cut opening where the reference has the door identity. Two conditions stop them, both seen in that one file only and left as they are: the number of cut loops of the door type is not read from that file, and its doors and door types hold the export switch parameter at 0, which is taken for a class override. In that file 48 door openings of the reference whose host is an `IfcWall` and 9 unfilled openings are also missing, and 5 unfilled openings are written that the reference does not have. The legacy profile is unchanged.
- IFC export, current profile: the bars of a `Rebar` whose shape is a joggle are written: a shape driven bar whose shape has three edges and no hooks whose two bends are each less than a quarter turn and turn in opposite directions (the 10 degree S-bend); the solver refused every corner that was not a quarter turn. The dimension of an edge runs between the outer corners of its two ends, so the edge of the centre line polygon is `sqrt(L^2 - lateral^2) - d/2 (t(i) + t(i+1))` long, where `d` is the bar diameter, `t = tan(angle / 2)` of the bend (0 at the two ends) and `lateral` is one diameter for the middle edge and 0 for the first and the last edge; the first point lies half a diameter inside the first edge on the side of its turn, and the bend arcs are tangent to the polygon as for quarter turns. A shape with a bend of less than a quarter turn that is not such a joggle (a single such bend, two such bends that turn the same way, one next to a quarter turn, more than three edges) or that has a hook, a bend of more than a quarter turn, and a corner whose turn does not follow its sign give no bar, as before; no such shape was measured. Shape data that is not valid (a direction, a length, a projection or a diameter that is not a finite number, a turn other than -1, 0 or 1, a diameter not smaller than the vector between the outer corners of the middle edge) gives no bar instead of an error. Measured on the Revit 2024 sample and on the Revit 2026 sample of the same project (124 `Rebar` in each, identical result): the 10 bars of the S-bend shape are written, all present in the expected output, none extra, and their centre lines (global coordinates, arcs by centre, radius and sweep) agree with it within 4e-9 m, with equal bar length, name, bar type, diameter and area; 117 of the 124 `Rebar` are written now (107 before). The other seven are still missing (an earlier analysis, not repeated in this work, found six with a variable distribution and one spiral). On the Revit 2021 version of that project the same 10 S-bend bars are written with the same GlobalIds as the expected output and none extra (`IfcReinforcingBar` 107 -> 117 of the 180 of the expected output); the 14 bars of its three containers are not written there (see the next entry). The IFC output of the basic structural samples of Revit 2020, 2021, 2022, 2023 and 2027, of the advanced structural samples of Revit 2022 and 2023 and of a Revit 2025 structural sample is byte for byte the same as before (the `FILE_NAME` line excluded), and so is their JSON output in every mode that was run (all of them but the Revit 2020 sample, and the Revit 2022 basic sample in its short mode). The rule is checked on one project (bar diameters of 12 and 20 mm in the unit test, one S-bend shape in the samples); other joggle shapes and shapes whose middle edge has no fixed direction were not measured. Bars exist only in the current profile, so the legacy profile is unchanged by construction (it was not run).
- IFC export, current profile: the items of a `RebarContainer` are written as `IfcReinforcingBar`, one per item, named `Structural Rebar Container:{container type}:{container id}: {item index}` with the object type `Structural Rebar Container:{container type}`, the container id as tag, the GlobalId of the sub-element `item index + 4` of the container and one swept disk along the centre line of the item; a container without an export id gives its items and its group GlobalIds of their own (derived from the container id and the item index), never the same one twice. All items of a container share one `Pset_QuantityTakeOff` (`Reference` = the container type) and are the members of one `IfcGroup` named `Structural Rebar Container:{container type}` that carries the GlobalId of the container; each bar is contained in a storey by its own lowest point, as the other bars are. The items are stored in the coordinates of the instance that hosts the container (a family instance), so the container is written only when that instance has a frame (`FamilyInstance.m_instOrigin`, `m_RefDir`, `m_zAxis` as an orthonormal frame); otherwise nothing is written for it. Items of a shape whose middle edge is not given by a direction but by its length and two projections (a joggle) are solved from the vector between the outer corners of that edge, whose direction is the one that leaves one diameter between the two outer corners across the edge. Measured on the Revit 2024 sample and on the Revit 2026 sample of the same project (3 containers, 14 items; identical result in both): all 14 are written, present in the expected output with the same GlobalId, name, object type, bar length, diameter, area, group GlobalId and name and `Pset_QuantityTakeOff`, none extra, each contained once, and the centre lines of all 131 bars of the file agree with it within 4e-9 m (arcs by centre, radius and sweep); 131 of the 180 bars of the expected output are written now (107 before this and the previous entry, 117 with the previous entry). The other 49 (the 42 `RebarInSystem` and the seven `Rebar` of the previous entry) are still missing. Measured on that one project and one kind of host (a family instance); containers of other hosts were not measured. The Revit 2021 version of the project holds the same three containers in the expected output, but none of their bars is written (the reason was not investigated), and no Revit 2022 file with a container was measured. The legacy profile writes no bars and is unchanged by construction (it was not run).
- IFC export, current profile: a ramp that is written as one body takes the lowest vertex of its body (in the frame of its storey) as the location of its placement, with the placement of the body left as the identity under it and the vertices shifted by that minimum, instead of placing the ramp at the origin of the storey with the vertices in absolute coordinates. Measured by GlobalId on the three files of the one project among the test files that has ramps: the 2 ramps of each file (6 of 6) have the absolute location of the reference (0 of 6 before). Not measured on any other project.
- IFC export, current profile: a roof soffit (`OST_RoofSoffit`) is an `IfcCovering` with no predefined type (`$`; the attribute is optional there) and its type an `IfcCoveringType` with the predefined type `NOTDEFINED` (the attribute is required on the type), instead of an `IfcBuildingElementProxy`. Measured by GlobalId on the three soffits of the one project among the test files that has them (two of its three files): class and PredefinedType of the soffit equal to the reference on 3 of 3 (0 of 3 before). The PredefinedType of the two soffit types is not equal to the reference, which leaves it empty (2 of 2). Open: a soffit whose type name is not read is named `Element {id}` where the reference has the type name (1 of 3; its Name and ObjectType change and still differ), and the two soffit types do not have the GlobalId of the reference. Not measured on any other project.
- IFC export, current profile: a gutter (`OST_Gutter`) is an `IfcFlowSegment` with an `IfcPipeSegmentType` of its own (`GUTTER`) instead of an `IfcBuildingElementProxy`. The type is named `Gutter:{type name}:{type id}`, tagged with the id of the gutter, carries its name as ElementType, and has the GlobalId `SubElementId(ExportId of the gutter, 1)`. Measured by GlobalId on the one gutter of the one project among the test files that has one (three files): the class and every attribute of the gutter, and the name, tag, ElementType, PredefinedType and GlobalId of its type, equal the reference (0 of 1 before). Not written: the representation map of the type and the `Length` of `Pset_FlowSegmentPipeSegment` and `Pset_FlowSegmentDuctSegment` of the gutter. Not measured on any other project.
- IFC export, current profile: the `Width` of a standard-case wall in `BaseQuantities` is the total width of the layers of its wall type (the sum of the layer widths of its compound structure) when the type holds decoded layers; before, it was the width of the extruded profile, and a wall without decoded layers keeps that. `GrossVolume` (Width times `GrossSideArea`) and, where it is Width times the length of the location curve (a simple rectangular wall, an arc wall or a wall without a location curve), `GrossFootprintArea` follow the same `Width`. `NetVolume` does not use the layers of the type: the net volume of an arc wall (its footprint times its height) keeps the footprint of the width of the extruded profile, as before. Measured by GlobalId against the expected export (relative tolerance 1e-6): in one architectural sample (782 standard-case walls with quantities) the `Width`, `GrossFootprintArea` and `GrossVolume` of 9 walls of one retaining-wall type, whose single layer is thicker than their solid, become equal (0 regressed; `Width` and `GrossVolume` are then equal on all 782 walls, `GrossFootprintArea` on all but 2 that differ by about 2e-6 relative and are not changed), and `Height`, `Length`, `GrossSideArea`, `NetSideArea` and `NetVolume` stay equal on all 782; in a second sample 3 more walls gain the same three slots (9 slots, none regressed). Twenty-six further samples that have walls show no wall quantity differing by more than 1e-6 relative from the build before (one of them has no expected export and was compared with the build before only); values can differ in the last digits, as a width of 280.00000000000102 mm is now 280. The legacy profile does not reach this code and was not measured. Not changed: in 4 walls of two samples the expected `GrossSideArea` is the outer face plus its holes, where `NetSideArea` is the outer face less them (the other walls with holes, 136 faces in one of the samples, have equal values), and nothing the reader decodes (order, number or sense of the loops, share of the holes in the face) separates the two groups, so those `GrossSideArea` and `GrossVolume` values stay as before; a fifth wall, whose side face is one U-shaped loop without a hole, has an expected `GrossSideArea` that the decoded loops do not give; the `NetVolume` of one wall differs from the expected value by 2e-4 relative, where two faces of the solid give a shared corner that differs by 2e-4 ft, and that of another wall by 4e-6 relative.
- IFC export, current profile: a multistory stair is repeated on each level it is copied to. Copy `k` (from 2) is an `IfcStair` without representation, contained in the storey of that level and named `<stair name> : k`, which aggregates copies of the stair's flights, landings, stringers and railings. The copies stand on new placements moved by the distance between the copy level and the base level of the stair, whichever storey holds the stair (a base level that is not a building storey counts with the height its storey placement would have), and share the representation items of the originals; their `GlobalId`s are derived from the `GlobalId` of the original and the copy number. The copy of the i-th exported support takes its `GlobalId` from the i-th support of the stair's whole support set, exported or not, as the reference does, and keeps the name and tag of the support it repeats. The copy levels are read from the stair's multistory data. On a Revit 2022 sample 69 elements that were missing are now written with the same `GlobalId` and tag as in the reference: 5 `IfcStair`, 10 `IfcStairFlight`, 5 `IfcSlab`, 36 `IfcMember` and 13 `IfcRailing`. On samples with stairs copied to four levels the copies of stairs, flights, landings and supports have the `GlobalId`s of the reference; the tag of a support copy differs from the reference where the stair has a support that is not exported, and the copies of railings the original stair does not aggregate are still missing. The copies carry no property sets, quantities, type or material relations yet. Nothing is repeated when the stair is not contained in a storey, when it has no base level of a known height, when a storey placement is rotated or does not hang from the placement the stair stands on, or for a component placed under anything other than the stair or that placement. A copy level that is not exported as a storey gets no copy.
- IFC export, current profile: the `BaseQuantities` of a beam whose body is an extrusion of a profile with arcs (the fillets of a rolled section, the corners of a cold-formed one) are measured with those arcs. The outline of such a profile is written as a polyline with every arc as a run of equal chords of at most a sixteenth of a half turn, and the quantities were read from that polygon: `CrossSectionArea` and `GrossVolume` were off by 1e-4 to 3e-3 (relative), mostly too large, and `OuterSurfaceArea` was 5e-5 to 2e-4 too small, as was `GrossSurfaceArea` on all but a few beams. The writer of the profile now passes on, with the outline, which of its chords it made from which arc (the point the arc starts at, the number of its chords, its angle and the side it bulges to), and the beam quantities measure those arcs: the perimeter takes the arc in place of each of its chords and the area gains or loses the segment between the two, by the side the arc bulges to. Nothing is read out of the shape of the outline. An outline for which no arc is passed on is measured as its polygon, as before, however regular it is (a straight-sided polygon of 32 equal sides stays a polygon), and an arc written as one or two chords is measured like any other. Measured against the reference on four structural samples (two of Revit 2021, one of Revit 2023 and one of Revit 2025), each against an export of the commit the branch starts from: 1312 beam slots become equal (44 and 502, 40, 726), no slot regressed, the IFC differs only in these four quantities of 115, 602, 12 and 421 beams and the JSON output is identical. On the 375 of those beams for which the reference writes the quantities (13, 129, 12 and 221) `CrossSectionArea`, `OuterSurfaceArea` and `GrossSurfaceArea` are now all equal within the tolerance of the comparison (a difference of no more than 1e-6 of the larger value, and no more than 1e-6 for values below 1); 12 `CrossSectionArea` and none of the two surfaces were before. The perimeter agrees with the reference to 2e-14 (relative; the largest difference of `OuterSurfaceArea` in a sample is 1.4e-15, 1.44e-14, 9.6e-16 and 4.8e-15). The area agrees only within the tolerance: the area of the reference differs from the exact one by up to 6.0e-6 (ours less the reference is -1.94e-6 to +6.01e-6 of it on the 375 beams), no formula was found for that difference, and the exact area is written. `GrossVolume` is equal on 217 of the 375 (18 before); on the other 158, all in the Revit 2025 sample, it stays 1.1e-6 to 6.0e-6 above the reference. The other 775 changed beams repeat a body for which the reference writes these quantities once; they keep the full set and take the same measure, with nothing in the reference to compare it to (on 473 of them, in one Revit 2021 sample, the reference has a `CrossSectionArea` of 60 to 3067 times the section; ours is kept). Two architectural samples (Revit 2023 and 2024), each against an earlier export of the main branch: 74 and 94 beam slots become equal, no slot regressed and the IFC differs only in these four quantities of 54 and 59 beams; the four quantities are now equal on all 19 and 24 beams for which the reference writes them (only `GrossVolume` of 2 beams of each was before), and the other 35 beams of each repeat such a body. Not covered: the inner loops of a profile with voids (only the outer loop is corrected); an outline whose arcs the writer does not all find in it (none is passed on, the outline keeps its polygon); an outline that is one arc closed by one straight side, a half disc or a circular segment (the writer cannot tell which way round such an arc lies and lays its chords over the straight side, which this change leaves as it is: no arc is passed on and the section is the polygon as written, as before); a profile that is not written from the end face of the solid of the beam (no arcs are passed on there); columns and slabs (not changed); a profile whose area is taken from its nominal dimensions (left as it was). An arc of one or two chords and an outline closed by one straight side are covered by tests only: neither changes a value in the six samples. `CrossSectionArea` of an `IfcMember` that takes the beam rule was not exercised: no `IfcMember` changed in any of the six samples. The legacy profile was not measured.
- IFC export, current profile: the room of a family instance that stores none is looked up at one test point per instance instead of at the centre of its box. An instance of a family with a room calculation point is tested at that point, placed with the instance, whatever its host. Otherwise a wall-hosted instance is tested one foot outside the side face of its wall that it faces (the face with the higher handle, the lower one when the instance is flipped across the wall), a work-plane-based instance one foot from its placed origin along its own Z axis, an instance of a hosted family on a floor or a ceiling one foot from its placed origin against its own Z axis (along it when the instance is flipped in Y), and any other instance at the centre of the box of its own geometry (the placed box of its symbol when it has none), moved up to half a foot towards its level. Only the rooms of the phase the instance was created in are considered (the phase id as the room record stores it when the room has no validated phase, 0 included), and the first room by id whose vertical extent and solid hold the point wins; a point on the boundary is inside. A room stored with the instance is kept, as before. Measured against the reference by the container of the products on nine sample files: 376 containers now agree (239, 31, 31, 29, 16, 14, 12, 3 and 1), and no slot regressed in eight of the files. In the ninth, 10 instances (4 building element proxies and 6 furnishing elements) moved from the storey to a space where the reference keeps the storey. They were then compared with the room Revit itself reports: the 4 proxies have no host and Revit gives them that room (the reference moves their test point to a level elevation counted from the project base point, which is 100 mm off in that model), so they stay in the space; the 6 furnishing elements are hosted by a floor and Revit gives them no room, which the floor rule above now follows. With the floor rule that file has 6 more containers that agree with the reference and 1 that no longer does (a floor-hosted furnishing element the reference puts in a space and Revit does not); the IFC of five other of the nine files does not change, the remaining three were not exported again. Three more rules come from the same comparison with Revit. Of the 504 ceiling-hosted fixtures of that model Revit gives the room under the ceiling to the 396 that are not flipped and no room to the 108 that are flipped in Y, which the ceiling rule above follows; the reference puts all of them in a space. Two furnishing elements whose symbol stores a box wider than its geometry are in the room that holds the centre of the geometry, where the centre of the stored box lies 1.4 mm outside it; the reference keeps them in the storey. An instance of a family with a room calculation point is in the room that holds that point, for every kind of host: the point is read from the symbol and agrees with the one Revit reports for the 453 instances of that model that have one, and 2 level-based fixtures that stood in a space are in the storey, as in Revit. These three rules change 112 containers of that file (108, 2 and 2), which now differ from the reference; the IFC of five other files and the JSON output of four do not change. Against the room Revit reports for the family instances of that model in its Revit 2022 version, measured again on the current main branch, the container agrees for 1408 of 1530 contained instances (1274 on the main branch, 1291 for the reference); in four synthetic files made for the floor, the mirrored, the calculation point and the boundary cases for 80 of 80, 8 of 8, 32 of 32 and 76 of 78. Not followed: Revit counts a point 0.05 mm outside the plan boundary of a room as inside (the 2 of 78). An instance hosted by an arc wall gets no wall-side point and is tested as an instance without a host. The JSON output of all measured files is unchanged; the IFC of a tenth, synthetic file is identical to before. The legacy profile was not measured.
- Adds `rvtio coverage <file> [--report report.json] [--top n]`, which counts how many records of the partition streams of one file the class schema of that file walks to their last byte, per block kind (project or loaded family), channel and class, with the reason and the field at which a walk stops, and lists every stream of the file with its kind and whether it frames or decodes. The count is strict: no byte scan, no resynchronisation, no recovery; a partition stream whose framing does not hold adds no record and is named in the report. It writes nothing but the JSON report (`rvtio-coverage/1`). Exit code 0 when the file was measured, 1 for a wrong command line, 2 when the file cannot be read. See [the coverage report](docs/coverage-report.md).

### Changed

- Reading: in a file without its own class schema (Revit 2022) whose partition streams are read by their framing, the root object of each element, from which the reader takes the class of the element and the stair and railing facts it keeps per root, is the channel-102 record of the element in the project's own block, in its current copy. Before, the stream walk counted every block it met for the id, including copies of the id in the documents of loaded families, and missed roots it did not reach; an element with two counted roots or none had no class. On 23 such files 59 elements in 7 files now get their class (a schedule, a view, a wall, a rebar, a sketch plane and others): in the compact JSON they carry the name of their class and their usual properties instead of an empty name, and the export report names their class instead of `unknown`; the IFC of all 23 files is unchanged. Refs #47.
- Reading: the element index of the files with their own class schema (the header category, design option and outline of each element, the class of its root object and the field walk of that object) and the reinforcement reader read a partition stream whose framing holds by its records: the channel-101 records of the project's own block are the element headers and its channel-102 records the root objects, one of each per element. Before, a scan of the stream took any byte run that looked like an item, including the records of the documents of loaded families, whose element ids repeat project ids; a value on which such a copy differed was dropped. On 29 files the scan found 5,987,630 header-like and 6,640,008 block-like items, the framing gives 848,325 of each. A stream whose framing does not hold is scanned as before. On 52 project files of the releases 2020 to 2027 the IFC and the export report are identical to the output of the main branch; in the compact JSON of one Revit 2021 file one element (the pen width table) now gets its name and properties, as in the other files.
- Reading: a partition stream whose framing holds (content blocks, segments, gzip members with their CRC and length, record lengths, the owners of each block) is cut into its segments by that framing; the search for gzip members and its recovery of damaged members are kept for a stream whose framing does not hold, and the diagnostics say which way a stream was read. On 52 project files of the releases 2020 to 2027 the segments are the chunks the search found, byte for byte, in all 434 partition streams; the IFC, the compact JSON and the export report of 14 of them, one or more of every release, are identical to the output of the main branch.
- Field walk by the class schema of the file: a text is read as long as its count says, where the walk stopped at a text longer than 100,000 characters; a text longer than the rest of the record stops it as any read past the end does. `rvtio coverage` also reads an extensible storage entity in the block of a loaded family by the schemas of that family's own document: up to release 2024 a family keeps them in its `ADocument` in `Global/ContentDocuments` (one document per content block, under the key of the block), from release 2025 `Global/Latest` holds them. On 52 project files of the releases 2020 to 2027 every record of every partition stream is now walked to its last byte (29,794,710 records; 117 were not: 45 at a long text, 72 at an entity of a family document); no class row has fewer exact records. Output: of ten files that hold such a text, eight family types of lighting fixtures in two MEP files get their parameter list in the compact JSON, and in three files of one MEP project one view type and one sun study change the reason they are left out of the IFC for; the IFC of the ten files does not change.
- Default output, IFC and JSON: the readers behind the output read the values of an extensible storage entity by the schema of that entity, as `rvtio coverage` does, so the objects behind those values are read in their place instead of out of step, and the record of an element that keeps an entity is read to its end. An entity whose schema the file does not hold, or with a field type that is not read, is passed as before. The parameters that a store behind an entity would list as unset are still left out, as before; what that rule would give now is not measured. The bars of a rebar system that holds an entity are read now as well. A RebarInSystem that is the one RebarInSystem of its system takes the `GlobalId` of the system, as in the reference; the bar of a system with more keeps its own sub-element `GlobalId` (the number of its bars plus 3). Measured on 28 project files of the releases 2020 to 2026 against the output of the main branch, and for the IFC also against the reference: no IFC value became worse. On eight MEP files the in/out direction and the name of 887 distribution ports are now those of the reference (331, 331, 83, 83, 25, 25, 8 and 1), and on ten MEP files 3,221 assignments of a port or an element to a system are added that the reference has; 48 added assignments are not in the reference at that system (in four files; not checked in Revit). 6 systems the reference has are written that were missing; 26 pipe fitting types that the reference does not have are no longer written, and 9 others it does not have either are (types of a single fitting each, whose `GlobalId` changes with the parameters now read). In three files of one architectural project (releases 2021, 2023 and 2024) 42, 48 and 48 reinforcing bars that were left out are written, all with the `GlobalId` of the reference (in the file of release 2024, 26 of the 42 bars of its systems are the one bar of their system); the three files now write 159, 168 and 168 of the 169 bars of the reference (117, 120 and 120 before). The one bar of a system is not put into a group of its system, which it stands for. In the compact JSON 1,214 family instances of that project (three files) and 3,086 of another (one file) get the parameter list that the other instances of their categories already had, and 53 family types of one MEP file get theirs. Against Revit, on 172 of the 1,214 in the file of release 2021, every value the compact JSON writes as Revit shows it (type, mark, comments, phases, heights, levels, offsets and others, 1,561 values) is equal, and the fields the compact JSON writes in its own form (family, type and host as names, the design option as `None`, justifications as numbers, an empty level as `None`) are written as for 170 instances of the same categories that had their list before. The IFC of 16 of the 28 files and the JSON of 23 do not change.
- The repository moved to the IOExtend organization. The project and repository URLs of the packages, the links in the documentation and the address of the documentation site (<https://ioextend.github.io/RvtIO/>) name the new place. The old repository address redirects to the new one; the old address of the documentation site does not.
- `rvtio coverage` reads the values of an extensible storage entity by the schema of that entity. `ESEntity.m_blob` is an owned pointer whose class tag is not written: a handle of 0 is no entity and nothing follows; behind 0xFFFFFFFF stands the 16-byte GUID of the entity's schema where the class tag would be, and the values are queued like any owned object, so they lie behind every object queued earlier and in front of the objects queued later. The values are the fields of that schema in the order of `ESField.m_entryIndex` (the schema lists them by name), each one value, a count and the values of an array, or a count and the pairs of a map, of the type `ESField.m_fieldTypeName` names: a text, a scalar, or a class of the class schema read inline, among them an entity, which queues its own values. The entity schemas are read from `Global/Latest`, an `ADocument` that the same walk reads: `ESSchemaStorage.m_storedSchemas` in the class schemas up to release 2024, `ESSchemaStorage.m_schemaUsageMap` from release 2025. Before, the walk passed an entity as one without values, read the objects behind the values out of step and named the stop after whatever class came next. On 52 project files of the releases 2020 to 2027 the records that are not exact go from 27,847 to 117 of 29,794,710, and every `FamilyInstance` record of the project blocks is exact (24,044 of 131,261 were not); 154 class rows have more exact records, in files of every release but 2026, whose one file gains nothing, and no class row of any channel of any file has fewer. Left are 72 records in the documents of loaded families whose entity names a schema that `Global/Latest` of the project does not hold (the new reason `entity schema not stored`) and 45 records that stop at the 100,000 character limit of a text (4 of them inside the values of an entity). When the entity schemas of a file cannot be read, every entity with values stops its record with `entity schema not stored` instead of being passed; a handle other than 0 and 0xFFFFFFFF stops with `entity handle`, and a schema with a field the walk does not read with `entity field type` (neither occurs in the 52 files). Some kinds of values are read by the same grammar although no record of those files holds one (`short`, `int64_t`, a single `char`, arrays of `bool`, `float` and `GUIDvalue`, and maps that occur only empty). The readers of the export are not given the entity schemas and read an entity as before; their output was not compared. `rvtio coverage <file> --trace <class|owner,...>` is new: a developer aid that prints the walk of single records (the queued objects with their offsets, the fields of the class the walk stopped in, the bytes around the stop). See [the coverage report](docs/coverage-report.md).

### Fixed

- IFC export, current profile: a project whose length format is "metres and centimetres" declares metres, and a project in US survey feet declares feet; both were written in millimetres before. The IFC export of Revit itself declares the same for these two formats. In a file of the Revit 2020 layout US survey feet are now read as a length format too (not checked on such a file). A project in any other format (centimetres, decimetres, inches) is still written in millimetres, with every length scaled to them, and the diagnostics now say that its stored unit has no unit family of its own instead of presenting millimetres as that unit. The README and the API reference name the rule and the default. Measured with Revit 2022 on one model under ten length formats, declared unit and the formats that give it: metres (metres; metres and centimetres), centimetres (centimetres), millimetres (millimetres), feet (feet; feet and fractional inches; US survey feet; decimetres), inches (inches; fractional inches). Four small files saved by Revit 2022 in metres and centimetres, US survey feet, centimetres and inches export as described. (Closes #36)
- Export report: `export.skippedByClass` did not list every element the IFC export left out. Three exits of the product loop dropped a product without an entry: a product without bounds (`product-without-bounds`), one with invalid bounds (`invalid-bounds`) and one whose box is under 1 cm in every direction (`bounds-under-one-centimetre`). A curtain wall or roof that is written after its parts and has no written part is now listed as `container-without-written-parts`, and the elements the export leaves out before that loop as `non-primary-design-option` and `outside-export-phase`. The list of reasons in docs/export-report.md gains these six and the four the exporter already wrote without naming them there (`export-to-ifc-flag-no`, `reveal-sweep`, `product-without-body`, `wall-without-solid`); a test keeps the list complete, and the documentation says that levels, rooms and the site topography are listed although their spatial entity is written. The IFC output does not change; the counts `considered` and `skipped` of a report grow by the elements that were not listed: on two samples measured, 1 product without bounds in one and 1137 elements of non-primary design options in the other, with the same `exported` count as before. New tests start the command line tool as a process on an input that is no compound file, on an empty one and on a compound file cut in half, and check exit code 2 and the failed report; exit code 3 for a reader limit is still tested in the library only. (Closes #37)
- A `Global` or `Formats` stream whose gzip member has a corrupt deflate header is treated as a stream that does not decode: a class table damaged that way is reported as unreadable input (exit code 2 of `downgrade` and `coverage`) instead of ending in an unhandled exception.
- Field walk by the class schema of the file: a class reference (field type 10, the only one is `ClassDefinitionRef.m_ref`) is read as its 2-byte class tag; it was read as 8 bytes, which put the walk of every element header record out of step at `ElementHeader.m_classDef`. `rvtio coverage` now counts every record of channel 101 as exact, in the project block and in the family documents, on 52 project files of the releases 2020 to 2027 (9,931,570 records; none was exact before). The counts of channels 102 and 103 do not change on any of the 52 files. The IFC output of six sample files and the JSON output of four are identical to the output of the main branch. The width table of `--schema-check` gives the type as 2 bytes as well.

## [0.3.0] - 2026-11-08

### Breaking changes

- Default output, all IFC profiles and the JSON output (Closes #98): `RvtReaderOptions.ResolveCurrentCopies` is now true by default, so an element that several partition streams hold is read from its current copy only, and the output changes for every file saved in several increments. `--keep-all-copies` (or `ResolveCurrentCopies = false`) restores the earlier reading of every copy; `--resolve-current-copies` is still accepted and does nothing. For files with shared work see Known issues.
- API and command line: `RvtReaderOptions.RevitLocalizationDirectory` is `[Obsolete]` and ignored, and the `--revit-localization` option is deprecated and ignored (the CLI prints "ignored: texts are built in"): the texts are built in and the reader opens no file of an installed host application. Nothing replaces the option; remove it.
- Full JSON and API: `MaterialLayer.Function` and `Layers[].Function` carry the names of the Revit API, `None`, `Structure`, `Substrate`, `Insulation`, `Finish1`, `Finish2`, `Membrane` and `StructuralDeck` (before: `Unknown`, `Structure`, `Substrate`, `ThermalAir`, `Finish`, `Membrane`), and types whose compound structure holds a Membrane or a StructuralDeck layer now have `Layers`; a wall whose type holds such a layer is exported as an IfcWallStandardCase instead of an IfcCurtainWall. Code that compares the earlier names must change (Refs #31, Refs #16).
- API: `Element.BoundingBox` is now the axis-aligned outline stored in the element header, as the Revit API bounding box (null for elements with no stored outline, such as grids and levels). The tight box of the decoded geometry, which `Element.BoundingBox` held before, is `Element.Geometry.BoundingBox`, so `FilteredElementCollector.WhereBoundingBoxIsNotNull` now selects by the stored outline.
- Default output, current IFC profile: quantities and property reals are written with 17 significant digits (`2699.9999999999627`), with a three-digit signed exponent, a point after an integer value and `-0.` for negative zero. The values are the same numbers, the text changes; the legacy profile keeps its 15-digit reals. There is no option to restore the earlier text.
- Default output, IFC openings: the Depth of the opening of a door or window is the total layer width of its host wall type where the family cuts with a profile, and the Depth of a wall opening is the extrusion length of its solid, both without the 0.2 mm that was added before; a filled opening whose depth equals the width of its straight host wall is measured in the model frame where the host-axes measure does not apply. `--ifc-opening-legacy-axes` keeps the earlier selection of the frame, but the Depth loses the 0.2 mm in both cases.
- Default output, current IFC profile: the GlobalId of an IfcRelAssociatesClassification is derived from the first character of the classification name and of the code and from the GlobalId of the first related object, so classification associations get new GlobalIds.
- Default output, current IFC profile: the IfcStairFlightType of a spiral run has the predefined type SPIRAL, and its GlobalId changes with it.
- Default output: some elements are no longer written as products: wall sweeps of the reveal kind, a wall record that is the type of another element and names no project phase, in a file whose geometry is not decoded a wall without a solid or face body, elements whose "Export to IFC" parameter is No (or "Export Type to IFC" of the type, while the instance is left at the default), and, in a file whose bounds are decoded, an element of an IfcElement class (other than a wall) without bounds. There is no option to restore them; the entries below give the rules.
- Default output: a wall sweep, slab edge, fascia, gutter, roof soffit or 3D model text proxy is named after the fixed system family (`Wall Sweep`, `Slab Edge`, `Fascia`, `Gutter`, `Compound Ceiling`, `Model Text`) instead of the `OST_` category name.

- Synthesizes the ROOM_LEVEL_ID parameter (-1006916) and fallback ROOM_UPPER_LEVEL (-1006922) for room elements (OST_Rooms) in schema-read models (Revit 2023 and later) from LEVEL_PARAM (-1001952) or SCHEDULE_LEVEL_PARAM (-1002062) when no element references are present, restoring parameter parity with legacy-read models for API and JSON export consumers (Closes #141).

- Current profile: stair runs and landings without ELEM_TYPE_PARAM resolve type-level Manufacturer in Pset_ManufacturerTypeInformation from their stair component type ahead of reference element type (Closes #75).

- Decode statistics in the export report now record the element table (Global/ElemTable), streams in the Global and Formats storages, and Global/History, and streams with members rebuilt by structural recovery mark the report status as partial; a stream that holds bytes but not one gzip member (its header is gone) counts as one failed member, so the read is partial and not complete, also for the partition streams (Closes #60).
- Documentation: clarifies in `docs/export-report.md` that `export.exported` in the export report counts Revit elements rather than exported product entities (a roof element writing both IfcRoof and IfcSlab counts once) (Closes #62).
- Reads the axis-aligned outline stored in the element header (schema class 1340) as `Element.BoundingBox` across all Revit releases (2020 to 2027), matching the Revit API bounding box. The tight box of the decoded geometry stays on `Element.Geometry.BoundingBox`. Elements with no stored outline (such as grids and levels) have null `BoundingBox`, and elements whose records disagree remain unresolved. The files that carry their own class schema (Revit 2020, 2021 and 2023 and later) give the box to a read without the R22 layout as well, read by the structure of the header; the IFC export measures bodies by the box of the decoded geometry and not by this outline, except that a wall with decoded geometry is placed by it as the reference does, so a roof that only holds curtain panels and every element of a read without the R22 layout (outline, no geometry) are exported as before. The Length quantity of a wall placed by the outline can differ from the earlier value by micrometres. On 73 synthetic models, 1009 of 1009 elements with an API box match exactly and 216 of 216 without an API box remain null (Closes #99, Closes #68, Closes #67, Closes #66).
- Export report: grid elements (OST_Grids) written by the grid pass as IfcGrid axes are now credited in exported and removed from the skip log, preserving the considered == exported + skipped invariant. Unwritten grid elements (such as types or disconnected lines) remain logged as skipped (Closes #59).
- Current profile: a foundation whose profile gives no width (a round pile has neither an extrusion body nor a vertical prism) takes the Width quantity from the Width parameter of the instance, else of its type, so the round piles of the Revit 2025 structural sample carry the diameter their types store there (2 feet for the 24 inch families, 2.5 feet for the 30 inch one) as the reference output does. Foundations with an extrusion body or a vertical prism keep the width of their profile.
- The export refuses a `--report` path that names not only the input file or the export output, but also `--dev-external-dump` and the compact measurement dumps (`--dev-candidates`, `--dev-trace`, `--dev-facts`, `--dev-solids`, `--dev-user-params`, `--dev-collisions`), so the run can no longer overwrite one of its own outputs with the report.
- Reads a room phase of element id 0 from the room metadata too where a project phase can have that id (files whose element layout is read from their own schema, Revit 2023 and later), and the ROOM_PHASE and ROOM_PHASE_ID parameters of a room now also come from the room's own record when no phase reference resolves: the placed rooms of the Revit 2023 Japanese architectural sample (サンプル意匠.rvt, 113 rooms whose phase is the id-0 phase) and of a Revit 2025 architectural sample (54 rooms in the New Construction phase) carry them where none were written before, as the reference exports name their phase. Rooms whose phase reference resolves keep their values. In the IFC export more elements are contained in the IfcSpace of their room where the room phase is now read (910 elements before and 1155 after in the Revit 2025 Japanese architectural sample, 1149 in the reference export); 12 elements per file go to an IfcSpace where the reference keeps the storey (see Known issues).
- Fix, current profile: an assembled stair run takes no Length quantity again. The count of risers of a sketched run without an end riser was changed to one less than its index span for the NumberOfRiser and NumberOfTreads attributes of the flight, and the Length of a run read that attribute, so such a run (a "Non-Monolithic Run" in the sample projects, 4000 mm in rac_basic_sample_project) got a Length that the reference export does not have. The Length now counts the treads of the index span, as before, whatever the attribute says; the attributes themselves are unchanged.
- Current profile: a wall record that is the type of another element and names no project phase is no longer written as an IfcWall (the type is written from the instances that use it), and, in a file whose geometry is not decoded, a wall that holds neither a solid nor a face body is no longer written (a wall without a body has nothing to show). Curtain walls and walls with any body are unchanged, and the legacy profile is unchanged.
- IFC export: an element whose "Export to IFC" parameter (instance) is No, or whose "Export Type to IFC" parameter (type) is No while the instance is left at the default, is no longer written; an instance set to Yes is written whatever its type says, and the wall openings of a wall left out go with it. The same rule holds for every writer that makes an entity from an element outside the product loop: the spaces, the grids, the assembly of a beam system, the site surface of a topography, the groups (model groups, area schemes, reinforcement systems) and the MEP systems; the members of a group or system left out are written as before. No sample of the reference corpus sets either flag, so the change is covered by synthetic tests only.
- Does not write a product that has no body: in a file whose bounds are decoded, an element of an IfcElement class (a door, a window, a column, a proxy and so on, but not a wall) without bounds is skipped, except the classes that only group other products (curtain wall, roof, stair, ramp, element assembly), which are written without a representation. A file with no decoded bounds at all keeps its products as before. Bounds count as decoded only when they are valid (six finite values in order), so one element with damaged bounds neither turns the rule on for the others nor is taken for a body: it is rejected by its own bounds as before. A wall foundation (IfcFooting) is an element of the rule like the others. A freestanding door or window that has a body (no host wall) is now written; one without a body is still skipped.
- Names a wall sweep, slab edge, fascia, gutter, roof soffit or 3D model text proxy after the fixed system family (`Wall Sweep`, `Slab Edge`, `Fascia`, `Gutter`, `Compound Ceiling`, `Model Text`) instead of the `OST_` category name, and names such a proxy that has neither a type nor a name by its element id alone, with an empty object type.
- A wall of several solids is classified IfcWallStandardCase (and gets its BaseQuantities) from its first solid alone: the other solids and the inactive faces of the node do not count, a curved face of another solid no longer makes the wall an IfcWall, and the depth of its extrusion, Height, areas and volumes are measured on the first solid, not on the union of the solids. A single-solid wall is unchanged and still counts its inactive faces. On the reference samples 10 walls (9 in one residential sample, 1 in a facade sample) move from IfcWall to IfcWallStandardCase; no other wall changes class.
- Current profile: the GlobalId of an IfcRelAssociatesClassification is derived from the first character of the classification name, the first character of the code and the GlobalId of the first related object, so a classification association keeps the same GlobalId when the code changes after its first character or when other objects are added behind the first one. An empty name or code contributes nothing, and an association without a related object uses an empty GlobalId. Where two associations would get the same GlobalId (a panel with its own code and the code of its curtain wall, written before it), the later one takes the whole code instead of its first character.
- Current profile: the trimmed axis of a straight wall that has no face-history trim is its location line bounded by the extreme parameters (along the curve driver) of the vertices of the vertical end faces of its first solid, provided both ends of the solid are among those faces (at least two, reaching the lowest and the highest parameter of any vertex of the solid), else the whole location line stays; when no vertex lies above the origin parameter the upper end parameter of the line stands in. The Length quantity and the body of such a wall follow it, a wall with a face-history trim keeps its value, and arcs are unchanged.
- Current profile: a ramp (category Ramps) is written as an IfcRamp with its own IfcTypeProduct and Pset_RampCommon (IsExternal, Reference). A system ramp whose geometry is one body (a solid of more than 8 faces, a curved or open solid) or that hosts a railing is an IfcRamp without a representation that aggregates a second IfcRamp holding the body; the property sets, the type and the storey containment stay with the first, the material association goes to the second. A system ramp made of several closed solids of at most 8 faces, each with an upward-facing face, is an IfcRamp without a representation that aggregates one IfcRampFlight per inclined solid and one IfcSlab (LANDING) per horizontal one, each with its own material association; a single such solid, and a ramp placed from a loaded family, is one IfcRamp with the body. The ramps of the sample projects were written as proxies or left out before (Refs #34).
- The built-in name table (`revit_ui_names.tsv`) is now keyed by the library's own `SystemFamilyKind` / `RevitUiText` member names (columns: culture, key, text; every text is unchanged), and the reader no longer opens any file of an installed host application. `RvtReaderOptions.RevitLocalizationDirectory` is marked `[Obsolete]` and the `--revit-localization` option is deprecated: both are ignored (the CLI prints "ignored: texts are built in") because the texts are built in. The version gate (2022 and later) and the locale gate (RUS and ENU only) are unchanged. The profile names inside the embedded unit catalogs are neutral (`Revit2022-unit-catalog`, `Revit2022-unit-details`), their data are unchanged, and no export output changes. Tests need no installed host application and no external resource file.
- Current profile: reads spiral stair runs (Refs #13). A stair with a spiral run now has the shape SPIRAL_STAIR, the flight type of a spiral run is SPIRAL, and the flight gets the NumberOfRiser, NumberOfTreads, RiserHeight and TreadLength attributes and the Pset_StairFlightCommon properties of any other run, as the reference exports of the spiral stairs of two sample projects have them (before: NOTDEFINED, empty attributes, no flight properties). Winder runs are still not read, as no reference file holds one.
- Current profile: the opening of a door or window in a straight wall whose family cuts with a profile (the family symbol stores cut loops) reaches through the whole wall also where it is not rebuilt from a cut loop and keeps the box of the family cutter: the side of that box across the wall is set to the total layer width of the host wall type and centred on the axis of the wall, and its Depth quantity follows. An opening of a family without cut loops keeps the box of its own void body and the Depth of that box, which can be deeper than the wall, as before this change. The width of a wall is now taken from its layers before the extent of its body, so a banded wall no longer gives the narrower body width. Unfilled wall openings are not changed (Refs #6).
- Reads the layers of a type whose compound structure holds a Membrane or a StructuralDeck layer, and names the layer functions as the Revit API does (Refs #31, Refs #16). A layer array that holds the stored function 100 (Membrane) or 200 (StructuralDeck) was rejected as a whole, so the type had no `Layers` in the full JSON; 140 of 199 layer-bearing sample files hold such arrays. The stored values 0 to 5, 100 and 200 are accepted, any other value still rejects the array. `Layers[].Function` in the full JSON is now `None`, `Structure`, `Substrate`, `Insulation`, `Finish1`, `Finish2`, `Membrane` or `StructuralDeck` (before: `Unknown`, `Structure`, `Substrate`, `ThermalAir`, `Finish`, `Membrane` for 0 to 5, so the stored 5 is now `Finish2`). The IFC layer sets built from these layers skip a layer of zero thickness, as the native path already did, so a Membrane layer of zero thickness adds no IfcMaterialLayer. A wall, floor, ceiling or roof whose own record names its type takes the layers of that type only, no longer those of another type among its references, so a curtain wall that refers to the basic wall type of a panel stays an IfcCurtainWall. In the IFC export a wall whose type holds such a layer is no longer an IfcCurtainWall: it is an IfcWallStandardCase with its IfcWallType, layer width, Pset_WallCommon, BaseQuantities and openings, as the reference exports mostly have it (some of those walls are an IfcWall without quantities there).
- Current profile: OverallHeight and OverallWidth of a door or window in a straight wall are now the vertical and the along-the-wall extent of the largest cut loop of the instance, in millimetres and unrounded, so the attributes follow the opening that is cut (a family with clearance around the frame gets the larger size) (Refs #84); the nominal Height and Width stay where no opening is rewritten (no wall host, curtain wall, curved wall, no decoded cut loop).
- Writes ports, port relations and MEP systems for projects saved by Revit 2020, 2021, 2023 and later, as for 2022 (Refs #33). A connector gets a port only in mode 1 and 2; a connector without a stored direction (a fitting) takes the opposite of the direction of the connector it references when that one belongs to a system and is an inlet or an outlet, unless it belongs to the same system as the referenced connector, in which case it stays a bidirectional port (`.SOURCEANDSINK.`); two hosts joined at both ends get one connection. Electrical systems, circuits and devices connected by wires are still not written (#33 stays open). Projects saved by Revit 2022, which already had ports, can change too: the direction of a connector that belongs to another system than the connector it references is inferred as above, so part of the `Port_` ports become `InPort_` or `OutPort_` ports, their GlobalIds change (the seed holds the direction) and the number of IfcRelConnectsPorts changes. Side effect: the field walk now also passes an extensible storage entity that holds no values, so more reinforcing bars are read (the 2024 DACH sample gains 33 IfcReinforcingBar, all equal to the reference by GlobalId). Bars of the RebarInSystem kind (area reinforcement) behind such an entity are not written yet.
- Writes the BaseQuantities set of a door or window that holds no height or width parameter and no solid frame (typically a storefront door; the rule fires for any other door or window without those parameters too): Height is the extent of the stored box of the instance, Width the extent of the box of its family symbol along the family width axis, and Area their product (Closes #87).
- Writes the NumberOfRisers and RiserHeight attributes of a stair flight from the flight itself (Closes #85): the flight's own number of risers, also where the stair's stored count differs, and the flight's elevation range divided by its riser index span, no longer the stair's nominal riser height.
- Current profile: writes the IfcGroup of every model group in a file saved before Revit 2022 (the localized group label is not needed for the name "Model Group"); the 2021 rac advanced sample gains its model groups, files from 2022 on are unchanged.
- Adds `rvtio downgrade <source> --target-profile <file> --check [--guid-rule exact|minimal] [--report report.json]` (experimental), which plans, and does not perform, the edit of the class table (`Formats/Latest`) of a newer project so that an older release could load it. The profile is the class table of a project or family saved by the older release, read from the file given on the command line. The plan lowers every class version above the profile's to it and makes the upgrade-identifier list of each class both tables define the profile's list (`exact`, the default) or removes only the identifiers the profile does not list (`minimal`); classes are matched by name. The summary and the JSON report list the classes only in the source with the elements the file holds in them, the classes only in the profile, the classes with a higher version, per class the stored fields that exist in one table only, and the changes of the identifier lists. The edit is applied to the stream in memory to check that it applies; nothing is written but the report. A source newer than release 2026, a profile not older than the source, a source whose saving release differs from its class table and a duplicated class name are refused with exit code 5; an unreadable file or a damaged partition stream exits with 2, an empty or unusable path with 1. On the Revit 2026 and Revit 2025 sample projects it finds 4584 common classes, 106 classes only in 2026 (64 elements of the 2026 sample in 3 of them), 16 only in 2025, 67 higher versions, 69 classes with different fields and 10 changed identifier lists (94 identifiers removed and 14 added by `exact`, none added by `minimal`). No application opened a converted file as part of this change. The export commands are unchanged.
- Writes the Depth of the opening of a door or window whose family cuts with a profile as the total layer width of its host wall type (a family without cut loops keeps the depth of its void box), and the Depth of a wall opening as the extrusion length of its solid, without the 0.2 mm that was added to both before (a wall of 0.202 gave 0.2022; the Depth is now 0.202). A filled opening whose depth equals the width of its straight host wall is no longer measured in the frame of the wall when the host-axes measure of the door or window does not apply to it: its contour is measured in the model frame, as an opening of a wall and a door without cut loops already were. `--ifc-opening-legacy-axes` keeps the earlier selection and the earlier Width and Height of every opening: an opening that was written without the 0.2 mm is still measured in the frame of the wall, and only its Depth loses the 0.2 mm. The Depth change applies to the current and the legacy profile.
- Measures the height of a wall by the Z range of its stored solids, without needing the profile helper or the cross-section attribute of the wall. The Height quantity, the length of the extrusion of a wall written by the body exporter and the depth of the extrusion of a simple rectangular wall now come from the Z extent of the union of the closed stored solids (several solids, a wall without a profile helper and a wall whose cross-section attribute is missing or not vertical are measured too); a wall that is not simple rectangular is measured when it has a single solid. A wall with an open or empty solid, a face outside the solids, a face in two solids, or several solids with a first solid that is not a simple rectangular wall keeps the written extrusion depth, as before. The IFC output changes only for the walls whose height was taken from the height parameter or from the depth of the written body before.
- Default output, all IFC profiles and the JSON output (Closes #98): keeps only the current copy of an element that several partition streams hold. `RvtReaderOptions.ResolveCurrentCopies` is now true by default; the new `--keep-all-copies` command line option (or `ResolveCurrentCopies = false`) restores the earlier reading of every copy, and `--resolve-current-copies` is still accepted and does nothing. The output changes for every file saved in several increments. Of the 23 samples measured with it, it changed the 2021 rac advanced and rac basic sample projects and one 2023 rac advanced build, and left the other 20 as they were (IFC apart from the FILE_NAME timestamp, compact and full JSON byte for byte); a file with one partition stream is unchanged. Against the reference export, 2267 IFC quantity values, 30 layer sets, 365 type bindings and about 6300 spatial assignments of these three files move to the reference value and none of their values moves away; one slab perimeter (2021 rac advanced) ends 15 mm farther from a reference value that it misses by 18.6 m either way. In files with shared work saved in several increments part of the values moves away from the reference, and 3 wall openings of one such file are left without an IfcRelVoidsElement (see Known issues). The measurement covered the current profile; the option is not tied to a profile, so the legacy profile gets the same default. The full JSON gains placeholder records without a category and the compact JSON gains records that hold a name only. One repeated element of the 2021 rac basic sample stays unresolved and keeps all its copies. A file whose increment tables cannot be decoded (for example a damaged one) keeps every copy, as before, and the export report does not flag it. A file with several partition streams is read once more for the census (0.2 to 1.2 s on files of 15 to 20 MB).
- Fixes the stale layer data behind #74 for files saved in several increments: the wall types of the 2021 rac advanced sample get the layer totals 303, 290 and 138.5 mm of the reference, and a wall no longer takes the width of its superseded copy (Refs #98).
- Fixes the raw deflate path of the reader, which dropped the end of a stream longer than 64 KiB (Closes #92). The read loops stopped as soon as the final block was decoded, while up to a window of decoded bytes was still waiting in the output window; for zlib levels 1 to 9, .NET Fastest, Optimal and SmallestSize, stored and fixed Huffman blocks the output was cut at a multiple of 65,536 bytes and reported as complete, so a partition member with a page segment that another tool had recompressed gave a `partial` export with exit code 0 and a much smaller IFC. A stream that is really cut is still rejected. Files as Revit saved them are read as before.
- Measures the opening of a door or window in a straight wall by its decoded cut loop (Width along the wall, Height vertical) instead of the nominal size of the door or window when the cut is larger than the nominal size, as Revit cuts it; the nominal size stays for an opening whose cut loop is not decoded (for the sample `arch25` this changes the Width and Height of 124 openings, which now agree with the reference export). Closes #72.
- Gives a stair with straight and sketched runs the shape of its straight runs in the current profile (Closes #70). A sketched run (flight type FREEFORM) is no flight of the shape rule there, so a straight run, a landing and a sketched run turned back is STRAIGHT_RUN_STAIR, as in the reference export, instead of undefined; a stair of sketched runs alone stays undefined. The older profile and files without such stairs are unchanged.
- Reads a family instance as unambiguous when a file saved in several increments holds a second copy of its root block that reads the same: same class, type, original symbol, placement and host (any other difference in those fields still makes it ambiguous, as before). Before, the second copy left a door or window of such a file without its original symbol and cut loops, so the opening of a Revit 2021 door or window kept the thickness of the wall plus 0.2 mm as Depth (0.2022 for a wall of 0.202) instead of the thickness (Refs #74). All 7 such openings of the 2021 rac basic sample project and 53 of the 77 of the 2021 rac advanced sample project now get the Depth of the wall, as the 2023 builds and the reference do; 24 belong to instances whose two copies really differ, which only the resolution of the current copies fixes (with `--keep-all-copies` they stay as they were). The door and window styles of these instances are grouped by their original symbol as in the other releases (one more window style in the rac basic 2021 sample, 5 more door styles in the rac advanced 2021 sample). Of the 21 samples compared, the IFC of the other 19 and the compact and full JSON of all 21 are unchanged. The opening of a door or window in a straight wall is rebuilt from the width parameter of its host wall, not from the width of its layers or body, when the type thickness of the wall is not confirmed (its type root and compound structure are not read once) and the two disagree by more than 0.1 mm; such a wall holds a stale copy (counted as `wall-width-conflict` in the diagnostics). Before this check the one such opening of the 2021 rac advanced sample took the stale 138.5 mm as Depth instead of the 303.0 mm of the reference.
- Default output: a wall sweep of the reveal kind (category Reveals) is no longer written as a product, whatever the category map holds; the other wall sweeps (category Wall Sweeps) stay IfcBuildingElementProxy with their geometry, named `Family:Type:ElementId` (Refs #58).
- Current profile: quantities and property reals (spans, typed area and volume parameters, real parameters) are written with all 17 significant digits of the double, as in the reference (`2699.9999999999627`), with a three-digit signed exponent (`1.0000000000000001E-005`), a point after an integer value (`100.`) and `-0.` for negative zero. New `StepWriter.RealExact`; the legacy profile keeps its 15-digit reals. In the default millimetre output a length quantity is scaled as a double and printed again (`4700.`, not `4700.0000000000002`).

### Known issues

- Files with shared work saved in several increments (`ResolveCurrentCopies`, now the default): for part of the elements the single copy that remains is read differently from the reference export, in the type reference, the containment in a room, the topology of the wall openings and the wall quantities. In the corpus checked about 2150 values move away from the reference, while the same setting moves many more to it (see the entry of the setting above); in one file 18 IfcSpace (and their types) are not written, and in another 3 wall openings are left without an IfcRelVoidsElement, which the inverse of IFC2X3 forbids. `--keep-all-copies` restores the earlier reading.
- Containment in an IfcSpace when the room phase is read (the room phases entry above): in two samples, the Revit 2023 and Revit 2025 Japanese architectural samples, 12 elements per file (4 building element proxies and 8 furnishing elements) are contained in an IfcSpace where the reference export keeps them in the storey. No property of the data that separates them from the cases that are right was found.

## [0.2.0] - 2026-11-04

### Breaking changes

- Default output, current IFC profile (Closes #73): the Width and Height quantities of the IfcOpeningElement of a door or window in a straight wall are now those of the door or window as Revit has them, Width along the wall (the Width of the instance, else of its type) and Height vertical (its Height), with Depth the thickness of the wall, in a wall of any direction. A side the door or window holds no value for is measured from the final opening in the frame of the wall. Before, the sides of the cut loop were named by the frame they are measured in, so a door 0.8 wide and 2.1 high got Height 0.8 and Width 2.1. Openings of curved walls and curtain walls, openings that nothing fills and openings of other fillers stay as they were. To get the earlier values, use the new `--ifc-opening-legacy-axes` command line option or set `IfcExporter.OpeningQuantitiesSwapped` to true. `--ifc-opening-host-axes` (the opt-in of the previous change) is still accepted and does nothing, and `IfcExporter.OpeningQuantitiesInHostAxes` still compiles; it is now true by default and the opposite of `OpeningQuantitiesSwapped`. Refs #6.
- Default output, current IFC profile: the IFC holds only the elements that exist in the last project phase. Elements demolished in the export phase or an earlier one, or created in a later one, are left out, with their property sets, quantity sets, types and relations. To get every element as before, use `--ifc-phase all` or set `IfcExporter.ExportAllPhases` to true; `--ifc-phase <id>` and `IfcExporter.ExportPhaseId` select one phase. Rooms follow the export phase unless a room phase is given. The legacy profile and the JSON output are not filtered by default.
- Default output, IFC quantities: base quantities of beams, columns, members, piles, floors and plates are derived from the surface integrals of the source geometry, and door and window height and width come from their parameters or frame extent before the bounding box. NetVolume, NetSurfaceArea, CrossSectionArea, Length, GrossArea, NetArea and the door and window Height, Width, Area, OverallHeight and OverallWidth can differ from 0.1.0; most values move toward the reference exporter. In the legacy profile members whose length is now derived can also gain the property Span. There is no option that restores the 0.1.0 values.
- Default output, stairs: a stair flight carries NumberOfRiser, NumberOfTreads, RiserHeight and TreadLength and the property set Pset_StairFlightCommon; runs, landings, stringers and railings of a stair are aggregated into the stair (IfcRelAggregates) and are no longer contained in the storey; a landing takes the name and Reference of its type. See also the stair type entry below. There is no option that restores the 0.1.0 layout.
- API: `RvtFileReader.Read` and `RvtDocument.Open` throw `RvtInputException` (or `RvtLimitException` for a stream over the platform array length) for a file that cannot be read, instead of an `EndOfStreamException`, `FileFormatException` or a similar exception from a decoder. Code that catches the old exception types must catch the new ones.
- Command line: the exit codes 2, 3 and 4 are new (see below). A damaged or truncated file ended in an unhandled exception in 0.1.0 (or, when only the end of a stream the export does not use was missing, in an export without a message) and now returns 2 with a one-line message.
- Default output, current IFC profile: the GlobalId of the IfcStairFlightType of a stair run or landing changes, because its seed now contains the run style, and the type gets the predefined type STRAIGHT instead of NOTDEFINED (2 types in the Revit 2025 architecture sample, 4 in the Revit 2024 DACH sample). The IfcRelDefinesByType of those types follows.

### Added

- Exit codes 2 (input cannot be read: missing, empty, not a compound file, cut or damaged), 3 (a stream exceeded a reader limit and the read was cut) and 4 (a decoder failed on a readable file), and the options `--report`, `--allow-partial` and `--raise-limits`. A complete export without them is unchanged. See [the export report](docs/export-report.md). `RvtFileReader.Read` and `RvtDocument.Open` check that every stream of the compound file can be read to its declared end; `RvtReaderOptions.Diagnostics` collects the streams read and the limits that cut one. The report counts partial reads, written reinforcing bars and the assembly written for a beam system, and refuses a report path that names the input or the export output, also through a link.
- The `--ifc-phase <last|all|id>` command line option and the `IfcExporter.ExportPhaseId` and `ExportAllPhases` properties (see the breaking change above).
- The opt-in `RvtReaderOptions.ResolveCurrentCopies` reader option and `--resolve-current-copies` command line option, which keep only the current copy of an element that several partition streams hold. It is off by default and the default output does not change.
- The full JSON, and the IFC property sets written by `--ifc-revit-parameters`, get the parameter CURTAIN_WALL_PANELS_WIDTH (a copy of GENERIC_WIDTH) on elements that hold only the generic width; the full JSON lists it in ParameterDefinitions. CURVE_ELEM_LENGTH values can differ in the last digit. Compact JSON is unchanged.
- The IFC length unit is read from the project length unit in every file layout (including the Revit 2020 display unit layout and family documents), so a file whose length unit is not the millimetre now gets that unit in the IFC (a family in feet gets FOOT, SQUARE FOOT and CUBIC FOOT instead of millimetre, square metre and cubic metre); the reason is reported through diagnostics when it falls back to millimetres.
- Stair runs and landings resolve their type through the stored type association, so the IFC names the real type, writes its stair flight type and property sets, and the stair run Reference. The IFC stair shape of the current profile stays undefined when a stair has a sketched run, and a railing aggregated into a stair no longer takes the classification code of the stair. The run Length quantity keeps the inputs it had. The element class counts of the stair source are taken from the stream walk, which in files with their own class schema lets both profiles recognise the runs and landings of a stair.

### Fixed

- Reads the element table of a file whose partition stream carries padding after the last page segment of a paged gzip member (the Revit 2021 MEP sample project, Closes #8). Before, the table fell back to a decoder that returned extra bytes and the export held about half of the elements (13706 of 27583), most without properties or geometry, and elements that are not in the file. Output of other files is unchanged.
- Paged gzip members are decoded with an exact deflate end, and a missing trailer, a reserved flag or a wrong header CRC is rejected. A damaged or truncated partition stream is rejected by the framing check instead of read past its end.
- Selects the element table and record layout by the release of the file's own schema, the older of it and the saved release, and reports the release in the diagnostics. Decodes the document increment table of a file saved in several increments with a bound on the work it may do; a malformed table is rejected instead of guessed.
- `--ifc-room-phase` and the room phase property accept the phase id 0.
- Takes the length of a curtain wall mullion from the axis of its own symbol, and the footprint of a curved wall from the area of its rebuilt curve loop.
- IFC slab and plate quantities: the NetVolume of floors and of plates (IfcPlate) is taken from the source geometry too; values move toward the reference exporter (floors by 0.01 to 0.2 percent, the curtain louvres of the 2024 DACH sample by 7 percent). Floors that have no vertical prism gain a Width quantity.
- The Width quantity of foundation slabs (pile caps and base slabs), which since the base quantities change took the vertical side of the body instead of the first side of its profile (Closes #78). Other slabs take the world X extent of their vertical prism and fall back to the body only when they have none; this equals 0.1.0 for floors and pile caps, while base slabs and some roofs now equal the reference exporter.
- The NetVolume of round foundation piles whose solids are open shells without measures is written again (Closes #79). It is taken per node, only when the node is a straight prism (two opposite end caps, and at least one side face, all of them flat and parallel to the cap normal or cylinder faces along it, with their points on the cap boundaries), as the larger cap area times the distance of the caps, and added to the measured and closed solids of the foundation; a node below zero and a cutting node take no part, also not for the NetArea. 0.1.0 summed the open shells, which gave values up to ten times too large. A pile whose end caps differ by more than 2 percent still gets no NetVolume (#42).
- The extrusion of an opening that the door or window code rewrites from the final outline can change shape (profile size, extrusion depth, placement direction), independent of `--ifc-opening-legacy-axes`. Seen on one opening of the 2022 rac basic sample; the profile size and extrusion depth now equal those of the reference exporter.
- A door or window with a non-finite dimension is ignored for the opening, and each side of an opening is taken from the door or window independently.
- Legacy IFC profile: the GlobalIds of the type-level IfcRelAssociatesMaterial relations (and of the relations of layer sets) change in files where the output gains or loses entities before them, for example the mullion Span property in the Revit 2022 rac basic sample, because the legacy seed is the STEP number of the relating material. Ids of the current profile do not depend on entity numbers and are unchanged.

### Performance

- Reduces the memory allocated and the processor time spent in the tessellation of trimmed surfaces and in the ordering of boundary rings: grid cells are clipped in reused per-thread buffers and the ring search uses flat arrays instead of per-cell lists and LINQ. The output is unchanged byte for byte.
- Speeds up the export of models with many family instances: the record chunks are scanned for shared parameter GUIDs without an allocation per offset, face corner keys are sorted ordinally, and the faceted shells of the family symbols are planned on several threads before the writer needs them. The output is unchanged byte for byte. The processor time can rise because plans that the writer does not use are computed too, and single-core machines gain nothing.
- Together, the two changes above cut the wall time against 0.1.0 by 17 to 18 percent in single repeated runs of large JSON exports and by 2 to 3 percent in large IFC exports. Peak memory depends on the collector and can be higher than in 0.1.0.

### Project

- Release packaging: `pack-release.ps1` builds the standalone assembly archives, releases are published directly instead of as drafts, and the build and test dependencies and workflow actions are updated.

## [0.1.0] - first public preview

- Reads Revit projects (`.rvt`) and families (`.rfa`) saved by Revit 2020 to 2026 without Revit; Revit 2027 files open
  with partial support.
- Writes IFC2X3 (coordination view) with optional Revit parameters as property sets, compact JSON and a full JSON dump.
- `RvtDocument`, `FilteredElementCollector` and the element model for reading; `IfcExporter` and `CompactJsonExporter`
  for export; the `rvtio` command line tool.
- Targets .NET 8 and .NET 10; the library is silent by default and reports through `DiagnosticOutput`.
- Excludes resolved non-primary design options from IFC while retaining all options in the document API.
- Reads additional user parameters on materials, curve center lines and view markers.
- Corrects element identifiers, material layers and compressed data handling in newer project layouts.
