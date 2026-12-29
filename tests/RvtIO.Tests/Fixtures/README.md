# Unfilled wall opening regression (#6)

`issue6-unfilled-opening.json` contains the 36 STEP records needed to reproduce
one incorrectly measured opening from Autodesk's public Revit 2022 architectural
basic sample. The source URL, file SHA-256, host id, cutter id and opening GlobalId
are recorded in the fixture. No Revit model or vendor binary is included.

This is the secondary cut of door 906937 in adjacent wall 422243, with no
`IfcRelFillsElement` for this opening. It must be measured as its own final solid,
without borrowing the nominal dimensions of the door or its type. In the wall
frame its extent along the wall is 0.202 m, its vertical extent is 2.134 m and its
extent across the wall is 1.73 m. The original quantities are Height 0.202 m,
Width 2.134 m and Depth 1.73 m: Width and Height name the wrong sides.

The capture retains the opening profile, extrusion direction, solid placement,
opening placement, host placement and host Axis representation. Lengths were
converted from millimetres to metres (the quantity pass's working unit), names
and ownership were removed, the unrelated host Body was removed, the site
transform was excluded and entity ids were renumbered. The JSON records are
quantity-pass input, not a complete IFC exchange file.

Run the regression without downloading the model:

```sh
dotnet test tests/RvtIO.Tests/RvtIO.Tests.csproj --filter FullyQualifiedName~IfcUnfilledOpeningRegressionTests
```

It checks the same capture under four rotations and three output unit families,
and verifies that measuring it does not rewrite the existing geometry or
relationships. The fixture is intentionally anonymous: dimensions come from the
solid and the host frame, not element names or a type-name size.

This covers unfilled extruded openings in straight walls. Curved hosts, curtain
hosts and the separately cached quantities of certified cut-pair bodies are not
covered by this fixture.

# Hosted opening quantities regression (#6)

`issue6-hosted-openings.json` is a reduced, synthetic model for the incorrect Width of hosted openings: four walls and twelve
openings. It was written by hand from the modelling inputs below. It holds no Revit file, no capture of one and no project
data, so it can be shared and attached to reports freely. Every side an opening has to measure is written down in the file
(`expected`, with a `basis` sentence) from those inputs: the dimension of the family instance, else of its type, else of the cut,
and the thickness of the wall. Nothing is computed from the exporter's output.

| Wall | IFC class | Material, thickness | Axis representation | Direction |
|---|---|---|---|---|
| `brick-37` | `IfcWallStandardCase` | Brick, 0.20 m | yes | 37 degrees |
| `concrete-217` | `IfcWallStandardCase` | Concrete, 0.30 m | yes | 217 degrees (drawn from right to left) |
| `masonry-129` | plain `IfcWall` | Masonry, 0.25 m | **no** (direction from the Revit location line) | 129 degrees |
| `timber-arc` | `IfcWallStandardCase` | Timber, 0.15 m | circle | arc of radius 4 m, 90 degrees, turning left |

| Opening | Wall | Filler (type material) | Where the sides come from | Width x Height x Depth (m) |
|---|---|---|---|---|
| `brick-door` | brick-37 | door, Flush 900 x 2100 (Timber) | type, mm | 0.9 x 2.1 x 0.20 |
| `brick-door-wide` | brick-37 | same type | instance Width 1.0 m over the type | 1.0 x 2.1 x 0.20 |
| `brick-window-tall` | brick-37 | window, Fixed 1200 x 1200 (Aluminium) | instance Height 1.5 m over the type; cutter extruded up | 1.2 x 1.5 x 0.20 |
| `brick-door-cut-only` | brick-37 | door, Frameless pivot (Glass), no dimension parameters | the cut itself, 1000 mm x 2.2 m | 1.0 x 2.2 x 0.20 |
| `brick-void` | brick-37 | none | the cut, 0.5 x 0.6 m at a sill of 0.9 m | 0.5 x 0.6 x 0.20 |
| `concrete-door-flipped` | concrete-217 | door, Imperial 3-0 x 7-0 (Steel), flipped | type, feet | 0.9144 x 2.1336 x 0.30 |
| `masonry-door-narrow` | masonry-129 | door, Flush 900 x 2100 | instance Width 800 mm over the type | 0.8 x 2.1 x 0.25 |
| `masonry-window` | masonry-129 | window, Casement 5-0 x 4-0 (Timber) | type, feet; cutter extruded up | 1.524 x 1.2192 x 0.25 |
| `masonry-door-cut-only` | masonry-129 | door, Frameless pivot | the cut | 1.0 x 2.2 x 0.25 |
| `masonry-void` | masonry-129 | none | the cut | 0.5 x 0.6 x 0.25 |
| `arc-door` | timber-arc | door, Flush 900 x 2100 | instance Width 850 mm over the type | 0.85 x 2.1 x 0.15 |
| `arc-window` | timber-arc | window, Fixed 1200 x 1200 | type, mm; cutter extruded up | 1.2 x 1.2 x 0.15 |

Each opening also records the position of its placement (on the wall axis at the sill, in the model frame, metres) and the
direction of its width axis, and the type name, type material and host material it has to keep. Width is the side along the wall
(the tangent of the arc at the opening), Height the vertical side, Depth the side across the wall.

`IfcHostedOpeningRegressionTests` writes the IFC records and Revit elements the quantity pass reads from the file
(`HostedOpeningFixture.cs`: local placements, the cutter as an extruded rectangle, `IfcRelVoidsElement`, `IfcRelFillsElement`,
the types with their materials, the wall layer, and the `Element` objects with dimensions in feet and the location curve),
runs `ApplyCurrentBaseQuantities`, converts to metres, millimetres and feet like the export, and compares:

- `StraightWallWithAxis_`, `StraightWallWithoutAxis_` and `CurvedWall_OpeningQuantitiesMatchTheModellingInputs`: Width, Height
  and Depth of each `IfcOpeningElement` alongside its composed placement, void/fill links, type and material associations in
  all three output units. The quantity pass adds records without rewriting the input records.
- `DoorOrWindow_CarriesTheDimensionsOfItsInstanceElseItsType`: the Height and Width the door or window itself carries.
- Additional curved-wall cases change the opening, solid and profile placement origins without moving the cut, under a translated
  and rotated site placement. They also introduce a conflicting nominal size to verify the cut remains authoritative. Separate
  tests check the approximate box writer's tangent and the explicit legacy-axis mode.
- `ExpectedValues_FollowFromTheModellingInputs` and `Fixture_CoversTheVariationsOfTheIssue`: the written values agree with the
  inputs, and the fixture still covers the variations it claims (door and window, several materials of fillers and hosts, rotated,
  reversed, flipped, plain and curved hosts, instance against type dimensions, millimetres, metres and feet).

```sh
dotnet test tests/RvtIO.Tests/RvtIO.Tests.csproj --filter FullyQualifiedName~IfcHostedOpeningRegressionTests
```

State at b4dbeb6 (net10.0, 83 cases, 65 pass, 18 fail): the six openings of the walls with an Axis representation, and the
filler dimensions, placement and association checks of all twelve, pass; they pin what already works. The failures are the
bug:

| Wall | Failing opening | What the pass writes instead |
|---|---|---|
| `masonry-129` (no Axis representation) | `masonry-door-cut-only`, `masonry-void` | Width 0.824 and 0.509 for 1.0 and 0.5 m; Depth 0.934 and 0.546 for 0.25 m |
| `masonry-129` | `masonry-door-narrow`, `masonry-window` | Width and Height are the door's own, but Depth is 0.779 and 1.342 for 0.25 m |
| `timber-arc` | `arc-door`, `arc-window` | Width 0.638 and 1.208, Height 0.562 and 0.236, Depth 1.2 for the window |

The plain wall failed because the pass applied the host placement to a Revit location line already in model coordinates.
The curved wall fell back to the model X/Y and sweep length. The default pass now uses the location line as-is and measures
supported swept cuts in a horizontal arc wall along the local tangent, vertically and radially. The curved-wall expectations
describe the synthetic prismatic cut, not an arc length or a comparison with a reference exporter.

`IfcCurvedFallbackOpeningExportTests` also runs the full IFC exporter on a synthetic closed arc wall and a rotated, reflected door.
It checks the emitted cutter against the wall body across the full opening span, verifies absolute placement and the void, fill,
type and material links, and checks Width, Height and Depth together. The fallback cut stays 4 ft wide in both schemas, even
when an unrelated hardware dimension is 3 ft. The host keeps its gross quantities but omits unmeasured net values.
The legacy axes option keeps the old model-axis quantities without shortening or rotating the new through-cutter.

Not covered: curtain walls, openings that a cut loop of the family symbol rebuilds (`ApplyCurrentDoorWindowOpenings`), a door
whose width comes from the extent of its own solid, and the depth of banded walls.

# Schema release selection regression (#31)

`SchemaReleaseTests.SyntheticFilesKeepTheDeclaredTableAndRoutingWidths` builds
small compound files with paged schema and element-table streams. It covers
both directions of a saving/schema year mismatch across the 32/64-bit ID
boundary, matching years, an unknown schema release and a missing saving year.
It requires no downloaded files.

`SchemaReleaseExportTests` additionally reads public Autodesk samples and copies
whose labelled `BasicFileInfo` `Format` year is changed. Only that saving-year
field is normalized when comparing the full model, IFC and compact JSON with
properties; all remaining content must match. The 2024 sample is tested both
with the native wide-schema reader and with `R22Layout` geometry decoding.
The tests are skipped unless the following variables name downloaded files:

| Variable | Public sample | SHA-256 |
| --- | --- | --- |
| `RVTIO_SCHEMA_SAMPLE_2022` | [Revit 2022 structural basic sample](https://revit.downloads.autodesk.com/download/2022RVT_RTM/Docs/InProd/rstbasicsampleproject.rvt) | `054a6e5803098dece0f7aa8d5248a74915696daed1a56492b95ce54d0f1de1de` |
| `RVTIO_SCHEMA_SAMPLE_2024` | [Snowdon Towers Sample Site](https://revit.downloads.autodesk.com/download/2024RVT_RTM/Docs/InProd/Samples/Snowdon%20Towers%20Sample%20Site.rvt) | `6bf4e490959c687e9ee851662c2f0f202ef486b00bf95d61c05f3fee34a2ebe5` |

The repository contains no Revit files. To run these checks in PowerShell after
downloading the samples outside the checkout:

```powershell
$env:RVTIO_SCHEMA_SAMPLE_2022 = 'C:\Samples\rstbasicsampleproject.rvt'
$env:RVTIO_SCHEMA_SAMPLE_2024 = 'C:\Samples\Snowdon Towers Sample Site.rvt'
dotnet test tests/RvtIO.Tests/RvtIO.Tests.csproj --filter 'FullyQualifiedName~SchemaRelease'
```
